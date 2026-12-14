using System.Text.Json;
using Jellyfin.Plugin.AutomaticDeletionRequests;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using DeletionQueue.Core;
using Jellyfin.Plugin.DeletionQueue;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutomaticDeletionRequests.Tests;

public sealed class MetadataTests
{
    [Fact]public void PreviewEvidenceIsReferencedTypedBoundedAndDoesNotInventMissingProof(){
        var fields=new[]{"year","missing","absent","large"};var conditions=fields.Select(field=>new Condition(field,"equals",V(1))).ToArray();
        var facts=new Dictionary<string,JsonElement>{{"year",V(1985)},{"absent",MetadataEvidence.Absent},{"large",V(new string('x',3000))},{"unrelated",V("must not be exposed")}};
        var preview=MetadataEvidence.Preview(conditions,facts);Assert.Equal(fields.Order(),preview.Keys.Order());Assert.Equal(1985,preview["year"].Value!.Value.GetInt32());Assert.Equal("unavailable",preview["missing"].State);Assert.Null(preview["missing"].Value);Assert.Equal("confirmed-absent",preview["absent"].State);Assert.True(preview["large"].Truncated);Assert.Null(preview["large"].Value);Assert.Equal("available",preview["large"].State);
        Assert.Equal(256,MetadataEvidence.Preview(Enumerable.Range(0,300).Select(i=>new Condition("field"+i,"equals",V(0))),facts).Count);
    }
    [Fact]public void EveryEpisodeFinishedByListCanContainTheVerifiedRequester(){
        var requester=Guid.NewGuid();var c=new Condition("jellyfin.allEpisodesSeenBy","contains",V(null)){ReferenceField="seerr.requesterId"};
        var rule=new Rule("finished","Requester finished the show",true,"all",[c]){Circuit=new(2,[new("j","metadata",0,0,[]){Source="jellyfin"},new("s","metadata",0,200,[]){Source="seerr"},new("c","condition",300,0,["j","s"]){Condition=c},new("n","not",600,0,["c"]),new("out","delete",900,0,["n"])])};
        RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule]));
        var facts=new Dictionary<string,JsonElement>{{c.Field,V(new[]{requester.ToString("N")})},{"seerr.requesterId",V(requester.ToString("D"))}};
        Assert.True(RuleEngine.TestCondition(c,facts,DateTimeOffset.UtcNow));
        Assert.False(RuleEngine.Matches(rule,facts,DateTimeOffset.UtcNow));
        facts.Remove("seerr.requesterId");Assert.Null(RuleEngine.TestCondition(c,facts,DateTimeOffset.UtcNow));Assert.False(RuleEngine.Matches(rule,facts,DateTimeOffset.UtcNow));
        Assert.Throws<InvalidOperationException>(()=>RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule with{Circuit=null,Conditions=[c with{ReferenceField="title"}]}])));
    }
    [Theory]
    [InlineData("title","text-number","12.5",12.5)]
    [InlineData("seerr.is4k","boolean-number",true,1)]
    [InlineData("seerr.is4k","boolean-number",false,0)]
    public void ScalarTypeConversionsAreExplicitAndValidated(string field,string conversion,object actual,double expected){
        var c=new Condition(field,"equals",V(expected)){Conversion=conversion};
        RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[new("convert","Convert",true,"all",[c])]));
        Assert.True(RuleEngine.TestCondition(c,new Dictionary<string,JsonElement>{{field,V(actual)}},DateTimeOffset.UtcNow));
    }
    [Theory]
    [InlineData("")][InlineData("NaN")][InlineData("1,234")][InlineData("12 days")]
    public void FailedTextConversionsStayUnknown(string text){
        var c=new Condition("title","not-equals",V(0)){Conversion="text-number"};
        Assert.Null(RuleEngine.TestCondition(c,new Dictionary<string,JsonElement>{{"title",V(text)}},DateTimeOffset.UtcNow));
    }
    [Fact]public void DateConversionsKeepFractionalSignedUnitsAndFetchBothSources(){
        var now=DateTimeOffset.Parse("2026-10-27T12:00:00Z");
        var c=new Condition("added","equals",V(1.5)){Conversion="difference-days",ReferenceField="radarr.added"};
        var rule=new Rule("delta","Date difference",true,"all",[c]);RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule]));
        var facts=new Dictionary<string,JsonElement>{{"added",V(now)},{"radarr.added",V(now.AddHours(-36))}};
        Assert.True(RuleEngine.Matches(rule,facts,now));Assert.Contains("radarr.added",MetadataEvidence.Fields([c]));
        Assert.True(RuleEngine.TestCondition(c with{Field="radarr.added",ReferenceField="added",Value=V(-1.5)},facts,now));
        Assert.True(RuleEngine.TestCondition(c with{Conversion="difference-hours",Value=V(36)},facts,now));
        Assert.True(RuleEngine.TestCondition(c with{Field="radarr.added",ReferenceField=null,Conversion="age-hours",Value=V(36)},facts,now));
        facts.Remove("radarr.added");Assert.Null(RuleEngine.TestCondition(c,facts,now));Assert.False(RuleEngine.Matches(rule,facts,now));
    }
    [Fact]public void ConvertedListsRequireRealEvidenceAndInvalidConversionsAreRejected(){
        var c=new Condition("jellyfin.genres","equals",V(2)){Conversion="count"};var rule=new Rule("count","List count",true,"all",[c]);
        RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule]));
        Assert.True(RuleEngine.Matches(rule,new Dictionary<string,JsonElement>{{c.Field,V(new[]{"Drama","Comedy"})}},DateTimeOffset.UtcNow));
        Assert.Null(RuleEngine.TestCondition(c,new Dictionary<string,JsonElement>{{c.Field,MetadataEvidence.Absent}},DateTimeOffset.UtcNow));
        foreach(var invalid in new[]{c with{Conversion="age-days"},c with{ReferenceField="added"},c with{Operator="contains"},c with{Value=V("2")}})
            Assert.Throws<InvalidOperationException>(()=>RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule with{Conditions=[invalid]}])));
    }
    [Fact]public void NativeWatchSummariesSeparatePlayedAndCompletedWithoutInventingHistory(){
        var user=new Jellyfin.Database.Implementations.Entities.User("viewer","auth","reset"){Id=Guid.NewGuid()};var movie=new Movie{Id=Guid.NewGuid(),DateCreated=DateTime.UtcNow.AddDays(-10)};var data=new UserItemData{Key="fixture",Played=false,PlayCount=1,LastPlayedDate=DateTime.UtcNow.AddDays(-1),PlaybackPositionTicks=TimeSpan.FromMinutes(5).Ticks};
        var native=new JellyfinMetadata(Fake<ILibraryManager>(_=>throw new NotSupportedException()),Fake<IUserManager>(m=>m.Name=="GetUsers"?new[]{user}:throw new NotSupportedException()),Fake<IUserDataManager>(m=>m.Name=="GetUserData"?data:throw new NotSupportedException()));
        var fields=new[]{"jellyfin.lastViewedAt","jellyfin.seenSinceAddedBy","jellyfin.completedWatchCount","jellyfin.lastPlayedAt"};var facts=native.Read(movie,fields,default);
        Assert.True(MetadataEvidence.IsAbsent(facts["jellyfin.lastViewedAt"]));Assert.Equal(0,facts["jellyfin.completedWatchCount"].GetInt64());Assert.Equal(data.LastPlayedDate,facts["jellyfin.lastPlayedAt"].GetDateTime());
        data.Played=true;facts=native.Read(movie,fields,default);Assert.Equal(1,facts["jellyfin.completedWatchCount"].GetInt64());Assert.Equal(user.Id.ToString("D"),facts["jellyfin.seenSinceAddedBy"][0].GetString());
        data.LastPlayedDate=null;facts=native.Read(movie,fields,default);Assert.False(facts.ContainsKey("jellyfin.lastViewedAt"));Assert.False(facts.ContainsKey("jellyfin.seenSinceAddedBy"));
    }
    [Fact]
    public void SeasonPlaybackAndWatchListsExcludeSiblingSeasonEvidence()
    {
        var viewer = new Jellyfin.Database.Implementations.Entities.User("viewer", "auth", "reset") { Id = Guid.NewGuid() };
        var season = new Season { Id = Guid.NewGuid(), SeriesId = Guid.NewGuid(), IndexNumber = 2 };
        var episode = new Episode { Id = Guid.NewGuid(), SeriesId = season.SeriesId, ParentIndexNumber = 2, DateCreated = DateTime.UtcNow.AddDays(-35) };
        var sibling = new Episode { Id = Guid.NewGuid(), SeriesId = season.SeriesId, ParentIndexNumber = 1, DateCreated = DateTime.UtcNow };
        BaseItem[] results = [episode];
        var played = DateTime.UtcNow.AddDays(-16);
        var replay = new SessionInfo(null!, NullLogger.Instance)
        {
            UserId = viewer.Id,
            LastPlaybackCheckIn = DateTime.UtcNow,
            FullNowPlayingItem = sibling,
            NowPlayingItem = new BaseItemDto { Id = sibling.Id }
        };
        var sessions = Fake<ISessionManager>(method => method.Name == "get_Sessions"
            ? new[] { replay } : throw new NotSupportedException(method.Name));
        var library = Fake<ILibraryManager>((method, args) => method.Name switch
        {
            "GetItemById" when (Guid)args[0]! == season.Id => season,
            "GetItemById" when (Guid)args[0]! == episode.Id => episode,
            "GetItemList" when ((InternalItemsQuery)args[0]!).ParentId == season.Id => results,
            _ => throw new NotSupportedException(method.Name)
        });
        var users = Fake<IUserManager>(method => method.Name switch
        {
            "GetUsers" => new[] { viewer },
            "GetUserById" => viewer,
            _ => throw new NotSupportedException(method.Name)
        });
        var data = Fake<IUserDataManager>((_, args) => args[1] == episode
            ? new UserItemData { Key = "episode", Played = true, LastPlayedDate = played }
            : new UserItemData { Key = "season" });
        var live = new LivePlaybackDates(sessions);
        var metadata = new JellyfinMetadata(
            library, users, data, livePlayback: live);
        var scoped = new WorkflowPlaybackMetadata(library, users, data, live);
        var now = DateTimeOffset.UtcNow;
        var fields = new[] { "jellyfin.lastPlayedAt", "jellyfin.lastEpisodeAdded", "jellyfin.seenBy", "jellyfin.watchers" };
        var inactive = new Condition("jellyfin.lastPlayedAt", "older-days", V(14));
        var facts = metadata.Read(season, fields, default);
        Assert.Equal(played, facts["jellyfin.lastPlayedAt"].GetDateTime());
        Assert.Equal(played, scoped.Read(season.Id, [viewer.Id], now)[viewer.Id]!.Value.UtcDateTime);
        Assert.True(RuleEngine.TestCondition(inactive, facts, now));
        Assert.Equal(episode.DateCreated, facts["jellyfin.lastEpisodeAdded"].GetDateTime());
        Assert.Equal(viewer.Id, facts["jellyfin.seenBy"][0].GetGuid());
        Assert.Equal(viewer.Id, facts["jellyfin.watchers"][0].GetGuid());

        replay.NowPlayingItem = new BaseItemDto { Id = episode.Id };
        Assert.True(RuleEngine.TestCondition(inactive, metadata.Read(season, fields, default), now));
        replay.FullNowPlayingItem = episode;
        facts = metadata.Read(season, fields, default);
        Assert.Equal(replay.LastPlaybackCheckIn, facts["jellyfin.lastPlayedAt"].GetDateTime());
        Assert.Equal(replay.LastPlaybackCheckIn, scoped.Read(season.Id, [viewer.Id], now)[viewer.Id]!.Value.UtcDateTime);
        Assert.False(RuleEngine.TestCondition(inactive, facts, now));

        // A short rewatch may stop without changing Jellyfin's saved history.
        replay.NowPlayingItem = null;
        Assert.True(RuleEngine.TestCondition(inactive, metadata.Read(season, fields, default), now));
        results = [episode, sibling];
        Assert.Throws<InvalidOperationException>(() => metadata.Read(season, fields, default));
    }

    [Fact]
    public void WatcherContainmentMatchesExactNativeIdentities()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var condition = new Condition("jellyfin.allEpisodesSeenBy", "contains-all", V(null)) { ReferenceField = "jellyfin.watchers" };
        var rule = new Rule("finished-season", "Finished season", false, "all", [condition]) { TargetScope = "season" };
        RuleEngine.Validate(new(0, false, Guid.Empty, Guid.Empty, 24, [rule]));
        var facts = new Dictionary<string, JsonElement>
        {
            [condition.Field] = V(new[] { first.ToString("N") }),
            ["jellyfin.watchers"] = V(new[] { first.ToString("D"), second.ToString("D") })
        };
        Assert.False(RuleEngine.Matches(rule, facts, DateTimeOffset.UtcNow));
        facts["jellyfin.watchers"] = V(new[] { first.ToString("D") });
        Assert.True(RuleEngine.Matches(rule, facts, DateTimeOffset.UtcNow));
        facts["jellyfin.watchers"] = V(new[] { "not-a-user" });
        Assert.Null(RuleEngine.TestCondition(condition, facts, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task SeasonRequesterEvidenceDoesNotBorrowSiblingRequests()
    {
        using var body = JsonDocument.Parse("""
            {"seasons":[{"seasonNumber":1,"status":5},{"seasonNumber":2,"status":5}],
             "requests":[{"id":1,"is4k":false,"status":2,"requestedBy":{"id":11},"seasons":[{"seasonNumber":1}]},
                         {"id":2,"is4k":false,"status":2,"requestedBy":{"id":22},"seasons":[{"seasonNumber":2}]}]}
            """);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Task<JsonElement> User(int id, CancellationToken _) => Task.FromResult(V(new { id, jellyfinUserId = id == 11 ? first : second }));
        var season = DeletionQueue.Infrastructure.SeerrOwnership.ForSeason(body.RootElement, false, 2)!.Value;
        Assert.Equal(new[] { second }, await DeletionQueue.Infrastructure.SeerrOwnership.RequesterIdsAsync(season, false, User, _ => true, default));
        Assert.False(await DeletionQueue.Infrastructure.SeerrOwnership.OwnsAsync(season, first, false, true, User, default));
        Assert.True(await DeletionQueue.Infrastructure.SeerrOwnership.OwnsAsync(season, second, false, true, User, default));
        Assert.Null(DeletionQueue.Infrastructure.SeerrOwnership.ForSeason(body.RootElement, false, 3));
    }

    [Fact]
    public void NativeWatchlistAndEpisodeCompletionUseDifferentEvidence()
    {
        var user = new Jellyfin.Database.Implementations.Entities.User("viewer", "auth", "reset") { Id = Guid.NewGuid() };
        var series = new Series { Id = Guid.NewGuid() };
        var first = new Episode { Id = Guid.NewGuid(), SeriesId = series.Id };
        var second = new Episode { Id = Guid.NewGuid(), SeriesId = series.Id };
        var items = new Dictionary<Guid, BaseItem> { [series.Id] = series, [first.Id] = first, [second.Id] = second };
        var media = new Dictionary<Guid, UserItemData>
        {
            [series.Id] = new() { Key = "series", Likes = true, IsFavorite = false },
            [first.Id] = new() { Key = "first", PlayCount = 1 },
            [second.Id] = new() { Key = "second" }
        };
        var hidden = Guid.Empty;
        var native = new JellyfinMetadata(
            Fake<ILibraryManager>((method, args) => method.Name switch
            {
                "GetItemById" => args[0] is Guid id && id != hidden ? items[id] : null,
                "GetItemList" => new BaseItem[] { first, second },
                _ => throw new NotSupportedException(method.Name)
            }),
            Fake<IUserManager>(method => method.Name == "GetUsers" ? new[] { user } : throw new NotSupportedException(method.Name)),
            Fake<IUserDataManager>((method, args) => method.Name == "GetUserData" && args[1] is BaseItem item
                ? media[item.Id] : throw new NotSupportedException(method.Name)));
        string[] fields = ["jellyfin.favoritedBy", "jellyfin.watchlistedBy", "jellyfin.anyEpisodeSeenBy",
            "jellyfin.allEpisodesSeenBy", "jellyfin.watchers"];
        var facts = native.Read(series, fields, default);
        Assert.Equal("user", MetadataCatalog.Find("jellyfin.watchlistedBy")!.ElementType);
        Assert.Equal("user", MetadataCatalog.Find("jellyfin.anyEpisodeSeenBy")!.ElementType);
        Assert.Equal(user.Id, facts["jellyfin.watchlistedBy"][0].GetGuid());
        var membership = new Condition("jellyfin.watchlistedBy", "contains", V(user.Id.ToString("N")));
        Assert.True(RuleEngine.TestCondition(membership, facts, DateTimeOffset.UtcNow));
        Assert.Null(RuleEngine.TestCondition(membership with { Operator = "not-contains", Value = V("invalid") }, facts, DateTimeOffset.UtcNow));
        Assert.Equal(user.Id, facts["jellyfin.watchers"][0].GetGuid());
        Assert.Equal(0, facts["jellyfin.favoritedBy"].GetArrayLength());
        Assert.Equal(0, facts["jellyfin.anyEpisodeSeenBy"].GetArrayLength());

        media[first.Id].Played = true;
        facts = native.Read(series, fields, default);
        Assert.Equal(user.Id, facts["jellyfin.anyEpisodeSeenBy"][0].GetGuid());
        Assert.Equal(0, facts["jellyfin.allEpisodesSeenBy"].GetArrayLength());

        hidden = second.Id;
        Assert.False(native.Read(series, fields, default).ContainsKey("jellyfin.anyEpisodeSeenBy"));
    }
    [Fact]public void RemovedSiblingContainersCannotBecomeEmptySuccessfulWatchEvidence(){
        var links=Fake<MediaBrowser.Controller.Persistence.ILinkedChildrenService>(m=>m.Name=="GetManualLinkedParentIds"?new List<Guid>{Guid.NewGuid()}:throw new InvalidOperationException("Children must not be queried"));
        var library=Fake<ILibraryManager>(m=>m.Name=="GetItemById"?null:throw new InvalidOperationException("No broad queries"));
        var native=new JellyfinMetadata(library,Fake<IUserManager>(_=>throw new NotSupportedException()),Fake<IUserDataManager>(_=>throw new NotSupportedException()),null,links);
        Assert.Throws<InvalidOperationException>(()=>native.Read(new Movie{Id=Guid.NewGuid()},["jellyfin.collectionSiblingLastPlayedAt"],default));
    }
    [Fact]public void NativeDetailsReadPeopleStreamsManualMembershipAndProviderAbsence(){
        var movie=new Movie{Id=Guid.NewGuid()};var collection=new MediaBrowser.Controller.Entities.Movies.BoxSet{Id=Guid.NewGuid(),Name="Synthetic collection"};
        var library=Fake<ILibraryManager>(m=>m.Name switch{
            "GetPeople"=>new List<PersonInfo>{new(){Name="Synthetic actor",Type=Jellyfin.Data.Enums.PersonKind.Actor}},
            "GetItemById"=>collection,_=>throw new NotSupportedException(m.Name)});
        var media=Fake<IMediaSourceManager>(m=>m.Name=="GetMediaStreams"?new List<MediaBrowser.Model.Entities.MediaStream>{new(){Type=MediaBrowser.Model.Entities.MediaStreamType.Video,Codec="hevc",Width=3840,Height=2160},new(){Type=MediaBrowser.Model.Entities.MediaStreamType.Audio,Codec="aac",Language="eng",Channels=6}}:throw new NotSupportedException());
        var links=Fake<MediaBrowser.Controller.Persistence.ILinkedChildrenService>(m=>m.Name=="GetManualLinkedParentIds"?new List<Guid>{collection.Id}:throw new NotSupportedException());
        var native=new JellyfinMetadata(library,Fake<IUserManager>(_=>throw new NotSupportedException()),Fake<IUserDataManager>(_=>throw new NotSupportedException()),media,links);
        var facts=native.Read(movie,["jellyfin.actors","jellyfin.videoCodecs","jellyfin.audioLanguages","jellyfin.maxVideoWidth","jellyfin.collections","jellyfin.imdbId"],default);
        Assert.Equal("Synthetic actor",facts["jellyfin.actors"][0].GetString());Assert.Equal("hevc",facts["jellyfin.videoCodecs"][0].GetString());Assert.Equal(3840,facts["jellyfin.maxVideoWidth"].GetInt32());Assert.Equal("Synthetic collection",facts["jellyfin.collections"][0].GetString());Assert.True(MetadataEvidence.IsAbsent(facts["jellyfin.imdbId"]));
        Assert.False(facts.ContainsKey("jellyfin.lastPlayedAt"));
    }
    [Fact]public void ConfirmedAbsenceIsDistinctFromMissingNullAndInvalidEvidence(){
        var c=new Condition("jellyfin.imdbId","not-exists",V(null));var rule=new Rule("absent","Absent",true,"all",[c]);RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule]));
        Assert.True(RuleEngine.Matches(rule,new Dictionary<string,JsonElement>{{c.Field,MetadataEvidence.Absent}},DateTimeOffset.UtcNow));
        Assert.Null(RuleEngine.TestCondition(c,new Dictionary<string,JsonElement>{{c.Field,V(null)}},DateTimeOffset.UtcNow));
        Assert.False(RuleEngine.Matches(rule,new Dictionary<string,JsonElement>(),DateTimeOffset.UtcNow));
        Assert.False(RuleEngine.Matches(rule,new Dictionary<string,JsonElement>{{c.Field,V("tt123")}},DateTimeOffset.UtcNow));
        var not=rule with{Circuit=new(2,[new("metadata","metadata",0,0,[]){Source="jellyfin"},new("test","condition",200,0,["metadata"]){Condition=c with{Operator="exists"}},new("not","not",400,0,["test"]),new("result","delete",600,0,["not"])])};
        Assert.False(RuleEngine.Matches(not,new Dictionary<string,JsonElement>(),DateTimeOffset.UtcNow));Assert.True(RuleEngine.Matches(not,new Dictionary<string,JsonElement>{{c.Field,MetadataEvidence.Absent}},DateTimeOffset.UtcNow));
    }
    [Fact]public void CrossSourceComparisonsRequireCompatibleTypedOperandsAndBothSources(){
        var c=new Condition("added","before",V(null)){ReferenceField="radarr.added"};var graph=new RuleCircuit(2,[new("native","metadata",0,0,[]){Source="jellyfin"},new("remote","metadata",0,200,[]){Source="radarr"},new("test","condition",300,0,["native","remote"]){Condition=c},new("result","delete",600,0,["test"])]);
        var rule=new Rule("compare","Compare",true,"all",[c]){Circuit=graph};RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule]));
        var facts=new Dictionary<string,JsonElement>{{"added",V(DateTimeOffset.UtcNow.AddDays(-2))},{"radarr.added",V(DateTimeOffset.UtcNow.AddDays(-1))}};Assert.True(RuleEngine.Matches(rule,facts,DateTimeOffset.UtcNow));facts.Remove("radarr.added");Assert.False(RuleEngine.Matches(rule,facts,DateTimeOffset.UtcNow));
        Assert.Throws<InvalidOperationException>(()=>RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule with{Circuit=null,Conditions=[c with{ReferenceField="radarr.sizeOnDisk"}]}])));
        Assert.Throws<InvalidOperationException>(()=>CircuitRules.Validate(graph with{Nodes=graph.Nodes.Select(n=>n.Id=="test"?n with{Inputs=["native","native"]}:n).ToArray()}));
    }
    public class Proxy:DispatchProxy {public Func<MethodInfo,object?[],object?> Call=null!;protected override object? Invoke(MethodInfo? method,object?[]? args)=>Call(method!,args??[]);}
    private static T Fake<T>(Func<MethodInfo,object?> call)where T:class => Fake<T>((method, _) => call(method));
    private static T Fake<T>(Func<MethodInfo,object?[],object?> call)where T:class{var value=DispatchProxy.Create<T,Proxy>();((Proxy)(object)value).Call=call;return value;}
    [Fact]public void NativeEpisodeMetadataRejectsRemovedParentsBeforeAnyBroadeningQuery(){
        var series=new Series{Id=Guid.NewGuid()};var exists=false;var queries=0;
        var library=Fake<ILibraryManager>(m=>m.Name switch{"GetItemById"=>exists?series:null,"GetItemList"=>Items(),_=>throw new NotSupportedException()});
        BaseItem[] Items(){queries++;return [new Episode{Id=Guid.NewGuid(),SeriesId=series.Id}];}
        var native=new JellyfinMetadata(library,Fake<IUserManager>(_=>throw new NotSupportedException()),Fake<IUserDataManager>(_=>throw new NotSupportedException()));
        Assert.Throws<InvalidOperationException>(()=>native.Read(series,["jellyfin.episodeCount"],default));Assert.Equal(0,queries);
        exists=true;Assert.Equal(1,native.Read(series,["jellyfin.episodeCount"],default)["jellyfin.episodeCount"].GetInt32());Assert.Equal(1,queries);
    }
    [Fact]public async Task ArrMetadataUsesReadOnlyExactProviderLookup(){
        var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();var port=((IPEndPoint)socket.LocalEndpoint).Port;socket.Stop();
        using var server=new HttpListener();server.Prefixes.Add($"http://127.0.0.1:{port}/");server.Start();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try{
            using var fixture = new ArrMetadataFixture();
            fixture.Connect(ArrSource.Radarr, $"http://127.0.0.1:{port}", "fixture-key");
            var response=Task.Run(async()=>{var request=await server.GetContextAsync().WaitAsync(deadline.Token);Assert.Equal("GET",request.Request.HttpMethod);Assert.Equal("fixture-key",request.Request.Headers["X-Api-Key"]);Assert.Equal("/api/v3/movie?tmdbId=42",request.Request.RawUrl);var bytes=System.Text.Encoding.UTF8.GetBytes("""[{"id":9,"tmdbId":999,"title":"Wrong movie"},{"id":10,"tmdbId":42,"title":"Correct movie","monitored":true,"sizeOnDisk":1048576}]""");request.Response.ContentType="application/json";await request.Response.OutputStream.WriteAsync(bytes,deadline.Token);request.Response.Close();},deadline.Token);
            var movie=new Movie{Id=Guid.NewGuid(),Name="Movie"};movie.ProviderIds["Tmdb"]="42";
            var facts=await fixture.Metadata.ReadAsync(movie,["radarr.title","radarr.monitored","radarr.sizeOnDisk"],deadline.Token);await response;
            Assert.Equal("Correct movie",facts["radarr.title"].GetString());Assert.True(facts["radarr.monitored"].GetBoolean());Assert.Equal(1,facts["radarr.sizeOnDisk"].GetDouble());
        }finally{server.Stop();}
    }
    [Theory]
    [InlineData("\"not-a-date\"",false)]
    [InlineData("42",false)]
    [InlineData("{}",false)]
    [InlineData("null",true)]
    public async Task SonarrMalformedDatesCannotSupplyAbsenceOrExtrema(string date,bool known){
        var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();var port=((IPEndPoint)socket.LocalEndpoint).Port;socket.Stop();
        using var server=new HttpListener();server.Prefixes.Add($"http://127.0.0.1:{port}/");server.Start();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try{
            using var fixture = new ArrMetadataFixture();
            fixture.Connect(ArrSource.Sonarr, $"http://127.0.0.1:{port}", "fixture-key");
            var response=Task.Run(async()=>{for(var i=0;i<2;i++){
                var request=await server.GetContextAsync().WaitAsync(deadline.Token);Assert.Equal("GET",request.Request.HttpMethod);
                var body=i==0?"[{\"id\":9,\"tvdbId\":42}]":"[{\"seriesId\":9,\"seasonNumber\":1,\"airDateUtc\":"+date+"}]";
                request.Response.ContentType="application/json";await request.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(body),deadline.Token);request.Response.Close();
            }},deadline.Token);
            var series=new Series{Id=Guid.NewGuid()};series.ProviderIds["Tvdb"]="42";
            var facts=await fixture.Metadata.ReadAsync(series,["sonarr.nextEpisodeAirs","sonarr.lastEpisodeAired"],deadline.Token);await response;
            foreach(var field in new[]{"sonarr.nextEpisodeAirs","sonarr.lastEpisodeAired"}){
                Assert.Equal(known,facts.ContainsKey(field));
                var condition=new Condition(field,"not-exists",V(null));
                Assert.Equal(known?(bool?)true:null,RuleEngine.TestCondition(condition,facts,DateTimeOffset.UtcNow));
                var graph=new RuleCircuit(2,[new("data","metadata",0,0,[]){Source="sonarr"},new("test","condition",200,0,["data"]){Condition=condition with{Operator="exists"}},new("not","not",400,0,["test"]),new("result","delete",600,0,["not"])]);
                Assert.Equal(known,RuleEngine.Matches(new("date","Date",true,"all",[condition]){Circuit=graph},facts,DateTimeOffset.UtcNow));
            }
        }finally{server.Stop();}
    }
    [Fact]
    public async Task SonarrSeasonMetadataUsesOnlyTheSelectedSeasonsFilesAndPlaybackSchedule()
    {
        var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        using var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var fixture = new ArrMetadataFixture();
        fixture.Connect(ArrSource.Sonarr, $"http://127.0.0.1:{port}", "fixture-key");
        var bodies = new (string Path, string Body)[]
        {
            ("/api/v3/series?tvdbId=42", """
                [{"id":9,"tvdbId":42,"monitored":true,"seasons":[{"seasonNumber":1,"monitored":true},
                 {"seasonNumber":2,"monitored":false,"statistics":{"episodeCount":1,"episodeFileCount":1,"totalEpisodeCount":1,"sizeOnDisk":1048576}}]}]
                """),
            ("/api/v3/episode?seriesId=9", """
                [{"seriesId":9,"seasonNumber":1,"episodeFileId":7,"airDateUtc":"2090-01-01T00:00:00Z"},
                 {"seriesId":9,"seasonNumber":2,"episodeFileId":8,"airDateUtc":"2000-01-01T00:00:00Z"}]
                """),
            ("/api/v3/episodefile?seriesId=9", """
                [{"id":7,"seriesId":9,"mediaInfo":{"videoCodec":"sibling-codec"},"dateAdded":"2020-01-01T00:00:00Z"},
                 {"id":8,"seriesId":9,"mediaInfo":{"videoCodec":"selected-codec"},"dateAdded":"2010-01-01T00:00:00Z"}]
                """)
        };
        var respond = Task.Run(async () =>
        {
            foreach (var (path, body) in bodies)
            {
                var request = await server.GetContextAsync().WaitAsync(deadline.Token);
                Assert.Equal("GET", request.Request.HttpMethod);
                Assert.Equal(path, request.Request.RawUrl);
                request.Response.ContentType = "application/json";
                await request.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(body), deadline.Token);
                request.Response.Close();
            }
        }, deadline.Token);
        var series = new Series { Id = Guid.NewGuid() };
        series.ProviderIds["Tvdb"] = "42";
        var season = new Season { Id = Guid.NewGuid(), SeriesId = series.Id, IndexNumber = 2 };
        var facts = await fixture.Metadata.ReadAsync(season,
            ["sonarr.monitored", "sonarr.sizeOnDisk", "sonarr.fileVideoCodecs", "sonarr.latestFileAdded", "sonarr.nextEpisodeAirs"],
            deadline.Token, series);
        await respond;
        Assert.False(facts["sonarr.monitored"].GetBoolean());
        Assert.Equal(1d, facts["sonarr.sizeOnDisk"].GetDouble());
        Assert.Equal("selected-codec", Assert.Single(facts["sonarr.fileVideoCodecs"].EnumerateArray()).GetString());
        Assert.Equal(2010, facts["sonarr.latestFileAdded"].GetDateTimeOffset().Year);
        Assert.True(MetadataEvidence.IsAbsent(facts["sonarr.nextEpisodeAirs"]));
    }
    private static JsonElement V(object? value)=>JsonSerializer.SerializeToElement(value);
    private static RuleCircuit Circuit(string source="jellyfin")=>new(2,[
        new("data","metadata",0,0,[]){Source=source},
        new("condition","condition",300,0,["data"]){Condition=new("title","contains",V("movie"))},
        new("result","delete",600,0,["condition"])
    ]);
    [Fact]public void VersionTwoUsesTypedMetadataWithoutAnExecutionStart(){
        var graph=Circuit();CircuitRules.Validate(graph);
        Assert.True(CircuitRules.Evaluate(graph,_=>true));Assert.False(CircuitRules.Evaluate(graph,_=>false));
        Assert.Null(CircuitRules.Trace(graph,_=>null)["result"]);
        Assert.Throws<InvalidOperationException>(()=>CircuitRules.Validate(Circuit("sonarr")));
        Assert.Throws<InvalidOperationException>(()=>CircuitRules.Validate(graph with{Nodes=[graph.Nodes[0],graph.Nodes[1] with{Inputs=[]},graph.Nodes[2]]}));
        Assert.Throws<InvalidOperationException>(()=>CircuitRules.Validate(graph with{Nodes=[graph.Nodes[0],graph.Nodes[1],graph.Nodes[2] with{Inputs=["data"]}]}));
    }
    [Theory][InlineData("contains","drama",true)][InlineData("not-contains","drama",false)][InlineData("count-greater",1,true)][InlineData("count-equals",2,true)]
    public void ListOperatorsUseTypedDataAndUnknownDoesNotBecomeTrue(string op,object target,bool expected){
        var condition=new Condition("jellyfin.genres",op,V(target));var rule=new Rule("genres","Genres",true,"all",[condition]);
        RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule]));
        Assert.Equal(expected,RuleEngine.Matches(rule,new Dictionary<string,JsonElement>{[condition.Field]=V(new[]{"Drama","Comedy"})},DateTimeOffset.UtcNow));
        Assert.False(RuleEngine.Matches(rule,new Dictionary<string,JsonElement>{[condition.Field]=V(null)},DateTimeOffset.UtcNow));
    }
    [Fact]public void CatalogHasUniqueTypedFieldsAndScopedOperators(){
        Assert.Equal(MetadataCatalog.Fields.Length,MetadataCatalog.Fields.Select(f=>f.Id).Distinct().Count());
        Assert.All(MetadataCatalog.Fields,f=>{Assert.Contains(f.Source,MetadataCatalog.Sources);Assert.NotEmpty(f.Operators);});
        Assert.DoesNotContain("contains",MetadataCatalog.Find("sonarr.monitored")!.Operators);
        Assert.DoesNotContain("greater",MetadataCatalog.Find("radarr.added")!.Operators);
    }
    [Theory]
    [InlineData("https://user:pass@host.invalid", "synthetic-key")]
    [InlineData("https://host.invalid?key=fixture", "synthetic-key")]
    [InlineData("https://host.invalid", "bad\nkey")]
    public void CurrentArrSettingsRejectUnsafeEndpointsAndKeys(string url, string key)
    {
        Assert.Throws<QueueException>(() => ArrRemovalRules.Change(new(), new(0, url, key, false)));
    }
}
