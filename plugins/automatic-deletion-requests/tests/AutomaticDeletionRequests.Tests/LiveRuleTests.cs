using System.Reflection;
using System.Text.Json;
using AccountHub.Api;
using DeletionQueue.Core;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.AutomaticDeletionRequests;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Tasks;
using MediaBrowser.Model.Users;
using Microsoft.Extensions.DependencyInjection;

namespace AutomaticDeletionRequests.Tests;

public sealed class LiveRuleTests
{
    [Fact]
    public void MixedMovieAndSeasonTargetsNeverSelectWholeSeries()
    {
        Assert.Equal(new[] { BaseItemKind.Movie, BaseItemKind.Season }, RuleTargets.Kinds("movie-season"));
        Assert.Equal(new[] { BaseItemKind.Movie, BaseItemKind.Series }, RuleTargets.Kinds(null));
        Assert.Throws<InvalidOperationException>(() => RuleTargets.Kinds("mixed"));
    }
    public class Proxy : DispatchProxy {
        public Func<MethodInfo, object?[], object?> Call = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args ?? []);
    }
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class { var value = DispatchProxy.Create<T, Proxy>(); ((Proxy)(object)value).Call = call; return value; }
    [Fact] public void SaveBindsAuthorizationToNativeSessionAndKeepsLibrariesOnFilterCards() {
        var root=Path.Combine(Path.GetTempPath(),"automatic-session-"+Guid.NewGuid().ToString("N"));
        using var provider=new ServiceCollection().BuildServiceProvider();
        try {
            var store=new RuleStore(Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?root:throw new NotSupportedException()));
            var actor=new User("fixture","auth","reset"){Id=Guid.NewGuid()};
            var users=Fake<IUserManager>((m,_)=>m.Name switch {"GetUserById"=>actor,"GetUserDto"=>new UserDto{Id=actor.Id,Policy=new UserPolicy{IsAdministrator=true}},_=>throw new NotSupportedException()});
            var context=new Microsoft.AspNetCore.Http.DefaultHttpContext();
            context.User=new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([
                new("Jellyfin-UserId",actor.Id.ToString()),new("Jellyfin-IsApiKey","false")],"fixture"));
            var controller=new RuleController(store,null!,users,new(provider),null!){ControllerContext=new(){HttpContext=context}};
            var filter=new LibraryFilter("scope","Movies",Guid.NewGuid(),new("all","All",false,"all",[new("title","contains",JsonSerializer.SerializeToElement(""))]),[]);
            controller.Save(new(new(0,false,Guid.NewGuid(),Guid.NewGuid(),24,[]){Filters=[filter]},false));
            var saved=store.Read(s=>s.Configuration);
            Assert.Equal(actor.Id,saved.ActorId); Assert.Equal(Guid.Empty,saved.LibraryId);
            Assert.Equal(filter.LibraryId,Assert.Single(saved.Filters!).LibraryId);
            Assert.Equal("RevisionChanged", Assert.Throws<QueueException>(()=>controller.Save(new(saved with{Revision=0},false))).Code);
            Assert.Equal(saved.Revision, store.Read(s => s.Configuration.Revision));
            context.User=new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([
                new("Jellyfin-UserId",actor.Id.ToString()),new("Jellyfin-IsApiKey","true")],"fixture"));
            Assert.Throws<UnauthorizedAccessException>(()=>controller.Save(new(saved,false)));
        } finally { if(Directory.Exists(root))Directory.Delete(root,true); }
    }
    [Fact] public async Task LiveRuleChecksRejectChangedMetadataDisabledRulesAndOutOfScopeItems() {
        var root = Path.Combine(Path.GetTempPath(), "automatic-live-rule-" + Guid.NewGuid().ToString("N"));
        using var provider = new ServiceCollection().BuildServiceProvider();
        try {
            var paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException());
            var store = new RuleStore(paths); var actor = new User("fixture", "auth", "reset") { Id = Guid.NewGuid() };
            var movie = new Movie { Id = Guid.NewGuid(), Name = "Old movie", ProductionYear = 1990 }; var inScope = true;
            var enabled = true; var administrator = true;
            var users = Fake<IUserManager>((m, _) => m.Name switch { "GetUserById" => actor, "GetUserDto" => new UserDto { Id = actor.Id, Policy = new UserPolicy { IsAdministrator = administrator, IsDisabled = !enabled } }, _ => throw new NotSupportedException() });
            var library = Fake<ILibraryManager>((m, _) => m.Name == "GetVirtualFolders" ? VirtualFolders(m,store.Read(s=>s.Configuration.LibraryId)) : m.Name == "GetItemList" ? inScope ? new BaseItem[] { movie } : Array.Empty<BaseItem>() : throw new NotSupportedException());
            var rule = new Rule("old", "Old movies", true, "all", [new("year", "less", JsonSerializer.SerializeToElement(2000))]);
            store.Write(s => { s.Configuration = new(1, true, actor.Id, Guid.NewGuid(), 24, [rule]); return true; });
            var runner = new RuleRunner(store, library, users, new(provider)); var check = Contract.Serialize(new AutomaticRuleCheck(actor.Id, movie.Id, rule.Id));
            async Task<bool> Matches() { using var result = JsonDocument.Parse(await runner.ValidateAsync(check, default)); return result.RootElement.GetProperty("matches").GetBoolean(); }
            Assert.True(await Matches()); movie.ProductionYear = 2026; Assert.False(await Matches()); movie.ProductionYear = 1990;
            enabled = false; Assert.False(await Matches()); enabled = true;
            administrator = false; Assert.False(await Matches()); administrator = true;
            using (var forged = JsonDocument.Parse(await runner.ValidateAsync(Contract.Serialize(new AutomaticRuleCheck(Guid.NewGuid(), movie.Id, rule.Id)), default))) Assert.False(forged.RootElement.GetProperty("matches").GetBoolean());
            inScope = false; Assert.False(await Matches()); inScope = true;
            store.Write(s => { s.Configuration = s.Configuration with { Revision = 2, Rules = [rule with { Enabled = false }] }; return true; }); Assert.False(await Matches());
            store.Write(s => { s.Configuration = s.Configuration with { Revision = 3, Enabled = false, Rules = [rule] }; return true; }); Assert.False(await Matches());
        } finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public void ConsolidatedJobOwnsRuleIntakeAndRequestProgressionBeforeArtwork() {
        var task = new Jellyfin.Plugin.DeletionQueue.RemovalMaintenanceTask(new(null!, null!, null!, TimeProvider.System));
        var trigger = Assert.Single(task.GetDefaultTriggers());
        Assert.Equal(TaskTriggerInfoType.DailyTrigger, trigger.Type); Assert.Equal(TimeSpan.FromHours(3).Ticks, trigger.TimeOfDayTicks);
        Assert.Equal(typeof(RuleRunner).Assembly,typeof(Jellyfin.Plugin.DeletionQueue.Plugin).Assembly);
        Assert.DoesNotContain(typeof(RuleRunner).Assembly.GetTypes(),t=>t.Name=="RuleMaintenanceTask");
    }
    [Fact]
    public async Task SeasonRuleRecheckRequiresTheSameSeasonItemAndLibrary()
    {
        var root = Path.Combine(Path.GetTempPath(), "automatic-season-" + Guid.NewGuid().ToString("N"));
        using var provider = new ServiceCollection().BuildServiceProvider();
        try
        {
            var store = new RuleStore(Fake<IApplicationPaths>((method, _) =>
                method.Name == "get_DataPath" ? root : throw new NotSupportedException()));
            var actor = new User("fixture", "auth", "reset") { Id = Guid.NewGuid() };
            var users = Fake<IUserManager>((method, _) => method.Name switch
            {
                "GetUserById" => actor,
                "GetUserDto" => new UserDto { Id = actor.Id, Policy = new UserPolicy { IsAdministrator = true } },
                _ => throw new NotSupportedException()
            });
            var series = new Series { Id = Guid.NewGuid(), Name = "Synthetic series" };
            var season = new Season { Id = Guid.NewGuid(), SeriesId = series.Id, IndexNumber = 2, Name = "Season 2" };
            var other = new Season { Id = Guid.NewGuid(), SeriesId = series.Id, IndexNumber = 1, Name = "Season 1" };
            var libraryId = Guid.NewGuid();
            var rule = new Rule("season", "Season 2", true, "all",
                [new("jellyfin.seasonNumber", "equals", JsonSerializer.SerializeToElement(2))]) { TargetScope = "season" };
            store.Write(state => { state.Configuration = new(1, true, actor.Id, libraryId, 24, [rule]); return true; });
            var library = Fake<ILibraryManager>((method, args) => method.Name switch
            {
                "GetVirtualFolders" => VirtualFolders(method, libraryId),
                "GetItemById" when args[0] is Guid id && id == series.Id => series,
                "GetItemList" when args[0] is InternalItemsQuery query => Query(query),
                _ => throw new NotSupportedException()
            });
            BaseItem[] Query(InternalItemsQuery query)
            {
                Assert.Equal(libraryId, query.ParentId);
                Assert.Equal(BaseItemKind.Season, Assert.Single(query.IncludeItemTypes));
                return new BaseItem[] { season, other }.Where(item => query.ItemIds.Contains(item.Id)).ToArray();
            }
            var runner = new RuleRunner(store, library, users, new(provider));
            async Task<bool> Matches(Guid itemId)
            {
                using var result = JsonDocument.Parse(await runner.ValidateAsync(
                    Contract.Serialize(new AutomaticRuleCheck(actor.Id, itemId, rule.Id)), default));
                return result.RootElement.GetProperty("matches").GetBoolean();
            }
            Assert.True(await Matches(season.Id));
            Assert.False(await Matches(other.Id));
            Assert.False(await Matches(series.Id));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public async Task LiveLifecycleSeparatesUnknownNoMatchAndIndependentTrueBranchesAndRejectsChangedAuthority()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", "automatic-lifecycle-" + Guid.NewGuid().ToString("N"));
        using var provider = new ServiceCollection().BuildServiceProvider();
        try
        {
            var store = new RuleStore(Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException()));
            var actor = new User("fixture", "auth", "reset") { Id = Guid.NewGuid() };
            var administrator = true; var inScope = true; var changeRevision = false; var demote = false;
            var movie = new Movie { Id = Guid.NewGuid(), Name = "Fixture", ProductionYear = 1990 };
            var users = Fake<IUserManager>((m, _) => m.Name switch {
                "GetUserById" => actor,
                "GetUserDto" => new UserDto { Id = actor.Id, Policy = new UserPolicy { IsAdministrator = administrator } },
                _ => throw new NotSupportedException()
            });
            var library = Fake<ILibraryManager>((m, _) => {
                if (m.Name == "GetVirtualFolders") return VirtualFolders(m, store.Read(s => s.Configuration.LibraryId));
                if (m.Name != "GetItemList") throw new NotSupportedException();
                if (changeRevision) { store.Write(s => { s.Configuration = s.Configuration with { Revision = s.Configuration.Revision + 1 }; return true; }); changeRevision = false; }
                if (demote) { administrator = false; demote = false; }
                return inScope ? new BaseItem[] { movie } : [];
            });
            var known = new Condition("year", "less", JsonSerializer.SerializeToElement(2000));
            var unknown = new Condition("seerr.ownRequest", "equals", JsonSerializer.SerializeToElement(true));
            var rule = new Rule("lifecycle", "Lifecycle", true, "all", [unknown]);
            store.Write(s => { s.Configuration = new(1, true, actor.Id, Guid.NewGuid(), 24, [rule]); return true; });
            var runner = new RuleRunner(store, library, users, new(provider));
            async Task Check(bool? expected)
            {
                using var result = JsonDocument.Parse(await runner.ValidateAsync(Contract.Serialize(new AutomaticRuleCheck(actor.Id, movie.Id, rule.Id)), default));
                var evaluation = result.RootElement.GetProperty("evaluation");
                Assert.Equal(expected, evaluation.ValueKind == JsonValueKind.Null ? (bool?)null : evaluation.GetBoolean());
                Assert.Equal(expected == true, result.RootElement.GetProperty("matches").GetBoolean());
            }
            void Set(string match, params Condition[] conditions) => store.Write(s => {
                s.Configuration = s.Configuration with { Revision = s.Configuration.Revision + 1, Rules = [rule with { Match = match, Conditions = conditions }] }; return true;
            });
            await Check(null); // Missing optional metadata is not a negative match.
            Set("any", known, unknown); await Check(true);
            movie.ProductionYear = 2026; await Check(null);
            Set("all", known, unknown); await Check(false); // A known false AND branch is sufficient.
            Set("all", known); movie.ProductionYear = 1990;
            changeRevision = true; await Check(null);
            demote = true; await Check(null); administrator = true;
            inScope = false; await Check(false); inScope = true;
            store.Write(s => { s.Configuration = s.Configuration with { Enabled = false }; return true; });
            await Check(null); // Explicit withdrawal is handled separately, not inferred from match failure.
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public async Task MultipleFilterInputsUnionItemsAndLiveChecksRevalidateFilters() {
        var root=Path.Combine(Path.GetTempPath(),"automatic-routing-"+Guid.NewGuid().ToString("N"));
        using var provider=new ServiceCollection().BuildServiceProvider();
        try {
            var store=new RuleStore(Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?root:throw new NotSupportedException()));
            var actor=new User("fixture","auth","reset"){Id=Guid.NewGuid()};var scope=Guid.NewGuid();
            var movie=new Movie{Id=Guid.NewGuid(),Name="Fixture",ProductionYear=1990};
            var users=Fake<IUserManager>((m,_)=>m.Name switch {"GetUserById"=>actor,"GetUserDto"=>new UserDto{Id=actor.Id,Policy=new UserPolicy{IsAdministrator=true}},_=>throw new NotSupportedException()});
            var rootExists=true;var queryCount=0;
            var library=Fake<ILibraryManager>((m,a)=>{if(m.Name=="GetVirtualFolders")return VirtualFolders(m,rootExists?scope:Guid.Empty);if(m.Name!="GetItemList")throw new NotSupportedException();queryCount++;return ((InternalItemsQuery)a[0]!).ParentId==scope?new BaseItem[]{movie}:Array.Empty<BaseItem>();});
            var rule=new Rule("r","Rule",true,"all",[new("year","less",JsonSerializer.SerializeToElement(2000))]);
            var filter=new LibraryFilter("a","Filter",scope,rule with{Id="predicate"},[rule.Id]);
            store.Write(s=>{s.Configuration=new(1,true,actor.Id,Guid.Empty,24,[rule]){Filters=[filter,filter with{Id="b"}]};return true;});
            var runner=new RuleRunner(store,library,users,new(provider));
            var preview=JsonSerializer.SerializeToElement(await runner.RunAsync(true,default));Assert.Single(preview.GetProperty("matches").EnumerateArray());
            var request=Contract.Serialize(new AutomaticRuleCheck(actor.Id,movie.Id,rule.Id));
            using(var result=JsonDocument.Parse(await runner.ValidateAsync(request,default)))Assert.True(result.RootElement.GetProperty("matches").GetBoolean());
            var candidates=JsonSerializer.SerializeToElement(await runner.TestableAsync(filter,"Fixture",default));Assert.Single(candidates.GetProperty("items").EnumerateArray());
            movie.ProductionYear=2026;
            using(var result=JsonDocument.Parse(await runner.ValidateAsync(request,default)))Assert.False(result.RootElement.GetProperty("matches").GetBoolean());
            candidates=JsonSerializer.SerializeToElement(await runner.TestableAsync(filter,"Fixture",default));Assert.Empty(candidates.GetProperty("items").EnumerateArray());
            movie.ProductionYear=1990;
            rootExists=false;var before=queryCount;
            await Assert.ThrowsAsync<InvalidOperationException>(()=>runner.ValidateAsync(request,default));Assert.Equal(before,queryCount);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>runner.TestableAsync(filter,"Fixture",default));Assert.Equal(before,queryCount);
            rootExists=true;
            store.Write(s=>{s.Configuration=s.Configuration with{Revision=2,Filters=[]};return true;});
            using(var result=JsonDocument.Parse(await runner.ValidateAsync(request,default)))Assert.False(result.RootElement.GetProperty("matches").GetBoolean());
        } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public async Task PagedTraversalRejectsAMovedBoundaryAndCanRestartWithoutSkippingTheLastPage()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", "automatic-page-" + Guid.NewGuid().ToString("N"));
        using var provider = new ServiceCollection().BuildServiceProvider();
        try
        {
            var store = new RuleStore(Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException()));
            var scope = Guid.NewGuid();
            var items = Enumerable.Range(0, 401).Select(i => new Movie { Id = Guid.NewGuid(), Name = "Fixture " + i, ProductionYear = 1990 }).ToArray();
            var offsets = new List<int>();
            var drift = true;
            var library = Fake<ILibraryManager>((m, args) =>
            {
                if (m.Name == "GetVirtualFolders") return VirtualFolders(m, scope);
                var query = Assert.IsType<InternalItemsQuery>(args[0]);
                Assert.Equal(scope, query.ParentId);
                var offset = query.StartIndex!.Value;
                offsets.Add(offset);
                Assert.InRange(query.Limit!.Value, 200, 201);
                return items.Skip(offset + (drift && offset != 0 ? 1 : 0)).Take(query.Limit.Value).Cast<BaseItem>().ToArray();
            });
            var rule = new Rule("paged", "Paged", true, "all", [new("year", "less", JsonSerializer.SerializeToElement(2000))]);
            store.Write(s => { s.Configuration = new(1, false, Guid.Empty, scope, 24, [rule]); return true; });
            var runner = new RuleRunner(store, library, null!, new(provider));
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(true, default));
            Assert.Equal([0, 199], offsets);
            drift = false;
            offsets.Clear();
            var report = JsonSerializer.SerializeToElement(await runner.RunAsync(true, default));
            Assert.Equal([0, 199, 399], offsets);
            Assert.Equal(401, report.GetProperty("matched").GetInt32());
            Assert.Equal(401, report.GetProperty("scanned").GetInt32());
            Assert.Null(store.Read(s => s.LastRun));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public async Task CollectionTestScopeRetainsLibraryAndPredicateAndRejectsMissingCollections() {
        var root=Path.Combine(Path.GetTempPath(),"automatic-collection-"+Guid.NewGuid().ToString("N"));
        using var provider=new ServiceCollection().BuildServiceProvider();
        try {
            var scope=Guid.NewGuid();var collection=new BoxSet{Id=Guid.NewGuid()};var movie=new Movie{Id=Guid.NewGuid(),ProductionYear=1990};InternalItemsQuery? observed=null;
            var library=Fake<ILibraryManager>((m,a)=>m.Name switch {
                "GetVirtualFolders"=>VirtualFolders(m,scope),
                "GetItemById"=>(Guid)a[0]! == collection.Id ? collection : null,
                "GetItemList"=>Capture((InternalItemsQuery)a[0]!),
                _=>throw new NotSupportedException() });
            BaseItem[] Capture(InternalItemsQuery query){observed=query;return [movie];}
            var store=new RuleStore(Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?root:throw new NotSupportedException()));
            var runner=new RuleRunner(store,library,null!,new(provider));
            var filter=new LibraryFilter("filter","Test library",scope,new("predicate","Old",false,"all",[new("year","less",JsonSerializer.SerializeToElement(2000))]),[]);
            var result=JsonSerializer.SerializeToElement(await runner.TestableAsync(filter,"",default,collectionId:collection.Id));
            Assert.Single(result.GetProperty("items").EnumerateArray());Assert.Equal(scope,Assert.Single(observed!.AncestorIds));Assert.Equal(collection.Id,observed.DescendantOfId);Assert.Equal(51,observed.Limit);
            movie.ProductionYear=2026;result=JsonSerializer.SerializeToElement(await runner.TestableAsync(filter,"",default,collectionId:collection.Id));Assert.Empty(result.GetProperty("items").EnumerateArray());
            observed=null;await Assert.ThrowsAsync<InvalidOperationException>(()=>runner.TestableAsync(filter,"",default,collectionId:Guid.NewGuid()));Assert.Null(observed);
        }finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    private static object VirtualFolders(MethodInfo method,Guid id) {
        var folders=new List<MediaBrowser.Model.Entities.VirtualFolderInfo>{new(){ItemId=id.ToString()}};
        return method.ReturnType.IsArray?folders.ToArray():folders;
    }
}
