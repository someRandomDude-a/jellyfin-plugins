using System.Security.Cryptography;
using AccountHub.Api;
using Xunit;

namespace AccountHub.Notifications.Tests;

public sealed class PushPresentationTests
{
    internal static PushSubscription Subscription() {
        using var receiver=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);var key=receiver.ExportParameters(false);
        return new("https://fcm.googleapis.com/"+Guid.NewGuid(),WebPush.Encode([4,..key.Q.X!,..key.Q.Y!]),WebPush.Encode(RandomNumberGenerator.GetBytes(16)));
    }
    private static PushContentRequest Request(Fixture f,PushSubscription subscription,Guid id) {
        var stamp=f.Clock.GetUtcNow().ToUnixTimeSeconds();return new(f.Store.SavePush(f.Host.Alice,subscription),id,stamp,PushPresentation.Proof(subscription,id,stamp));
    }
    [Theory]
    [InlineData("account-hub","account.created","Account Hub")]
    [InlineData("deletion-queue","proposal.updated","Deletion Requests")]
    [InlineData("private-syncplay","party.started","Private SyncPlay")]
    [InlineData("jellyfin-security","security.alert","Security")]
    [InlineData("discord-bridge","transport.unavailable","Discord Bridge")]
    [InlineData("notifications","notifications.delivery.failed","Jellyfin")]
    public async Task AllProducersKeepTheirUsefulTextAndInlineArtworkButNoCommandsOrLinks(string source,string type,string name) {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");
        var entry=f.Event() with{Source=source,Type=type,Title="A useful title",Body="What happened and what to do next.",Link="web/index.html#/home"};
        await f.Publish(entry);var row=Assert.Single(f.Store.Inbox(f.Host.Alice,0,25,null,false));
        f.Host.PushImage=(_,_)=>Task.FromResult<string?>("data:image/jpeg;base64,/9j/2Q==");
        var content=await new PushPresentation(f.Store,f.Host,f.Service,f.Clock).ReadAsync(Request(f,Subscription(),row.Id),default);
        Assert.Equal(name+" · A useful title",content.Title);Assert.Equal(entry.Body,content.Body);Assert.Equal("data:image/jpeg;base64,/9j/2Q==",content.Image);
        var json=Contract.Serialize(content);Assert.DoesNotContain("web/index",json);Assert.DoesNotContain(f.Host.Alice.ToString(),json);Assert.DoesNotContain("commands",json);
        Assert.False(Assert.Single(f.Store.Inbox(f.Host.Alice,0,25,null,false)).Read);Assert.Empty(f.Host.Audit);
    }
    [Fact] public async Task DeviceProofCannotCrossRowsAccountsOrTimeAndRevokesWithDevice() {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");await f.Publish(f.Event());
        var id=Assert.Single(f.Store.Inbox(f.Host.Alice,0,25,null,false)).Id;var subscription=Subscription();var request=Request(f,subscription,id);
        var presentation=new PushPresentation(f.Store,f.Host,f.Service,f.Clock);
        async Task Denied(PushContentRequest value)=>Assert.Equal(404,(await Assert.ThrowsAsync<NotificationException>(()=>presentation.ReadAsync(value,default))).Status);
        await Denied(request with{NotificationId=Guid.NewGuid()});await Denied(request with{Proof=new string('a',43)});
        var bob=Subscription();var bobId=f.Store.SavePush(f.Host.Bob,bob);
        await Denied(request with{DeviceId=bobId,Proof=PushPresentation.Proof(bob,id,request.Timestamp)});
        f.Clock.Now=f.Clock.Now.AddSeconds(91);await Denied(request);f.Clock.Now=f.Clock.Now.AddSeconds(-91);
        f.Store.RemovePush(f.Host.Alice,request.DeviceId);await Denied(request);
    }
    [Theory] [InlineData("access")] [InlineData("account")] [InlineData("dismiss")] [InlineData("preference")] [InlineData("importance")] [InlineData("admin")] [InlineData("disabled")]
    public async Task CurrentAuthorityAndPreferencesAreRequired(string change) {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");if(change=="admin")f.Host.Admins.Add(f.Host.Alice);
        await f.Publish(f.Event(change=="admin") with{Type="library.movie.added"});var id=Assert.Single(f.Store.Inbox(f.Host.Alice,0,25,null,false)).Id;
        var request=Request(f,Subscription(),id);
        switch(change){
            case "access":f.Host.LibraryDenied.Add(f.Host.Alice);break;
            case "account":f.Host.Deleted.Add(f.Host.Alice);break;
            case "dismiss":f.Store.Mark(f.Host.Alice,id,true);break;
            case "preference":f.Store.SetPreference(f.Host.Alice,new("*","*","in-app",false));break;
            case "importance":f.Store.SetPreference(f.Host.Alice,new("*","*","in-app",true){Importance="low"});break;
            case "admin":f.Host.Admins.Remove(f.Host.Alice);break;
            case "disabled":f.Store.ConfigurePush(1,false);break;
        }
        Assert.Equal(404,(await Assert.ThrowsAsync<NotificationException>(()=>new PushPresentation(f.Store,f.Host,f.Service,f.Clock).ReadAsync(request,default))).Status);
    }
    [Fact] public async Task RevocationDuringArtworkIsRecheckedAndBadArtworkNeverBecomesARemoteFetch() {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");await f.Publish(f.Event());var id=Assert.Single(f.Store.Inbox(f.Host.Alice,0,25,null,false)).Id;
        var request=Request(f,Subscription(),id);var presentation=new PushPresentation(f.Store,f.Host,f.Service,f.Clock);
        f.Host.PushImage=(_,_)=>Task.FromResult<string?>("https://evil.invalid/image?token=private");Assert.Null((await presentation.ReadAsync(request,default)).Image);
        f.Host.PushImage=(_,_)=>{f.Store.RemovePush(f.Host.Alice,request.DeviceId);return Task.FromResult<string?>(null);};
        Assert.Equal(404,(await Assert.ThrowsAsync<NotificationException>(()=>presentation.ReadAsync(request,default))).Status);
    }
    [Fact] public async Task PresentationHonorsRegisteredCopyAndBoundsSystemText() {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");f.Service.Register(new("deletion-queue","1",[new("proposal.updated","Proposal","Changes","explicit-users",new(){MessageTemplate="Review {media}"},[])]));
        await f.Publish(f.Event() with{Title=new string('x',200),Body="original"});var id=Assert.Single(f.Store.Inbox(f.Host.Alice,0,25,null,false)).Id;
        var result=await new PushPresentation(f.Store,f.Host,f.Service,f.Clock).ReadAsync(Request(f,Subscription(),id),default);
        Assert.Equal(160,result.Title.Length);Assert.EndsWith("…",result.Title);Assert.StartsWith("Review ",result.Body);Assert.DoesNotContain("original",result.Body);
    }
    [Fact]
    public async Task LibraryEpisodeUsesTheSameCompactCopyInInboxAndPush()
    {
        var f = new Fixture();
        f.Store.ConfigurePush(0, true, "https://example.test/");
        f.Store.SetPreference(f.Host.Alice, new("notifications", "category.library.requested", "in-app", true));
        var entry = f.Event() with { Source = "notifications", Type = "library.episode.added",
            Title = "New episode available", Body = "Fixture Series · Season 2, episode 7\nSecond act",
            Metadata = new() { ["itemId"] = Guid.NewGuid().ToString("D"), ["libraryCategories"] = "requested" } };
        await f.Service.PublishLibraryAsync(entry, default);
        var row = Assert.Single(f.Store.Inbox(f.Host.Alice, 0, 25, null, false));
        var inbox = await f.Service.PresentAsync(f.Host.Alice, row.Event, [], default);
        var push = await new PushPresentation(f.Store, f.Host, f.Service, f.Clock).ReadAsync(Request(f, Subscription(), row.Id), default);
        Assert.Equal("Fixture Series · S02E07", inbox.Title);
        Assert.Equal("Jellyfin · " + inbox.Title, push.Title);
        Assert.Equal("Second act", inbox.Body);
        Assert.Equal(inbox.Body, push.Body);
        Assert.Equal(entry.Body, row.Event.Body);
    }
    [Fact] public async Task ConcurrentRichReadsHaveAHardWorkLimitWithoutAnUnboundedWaitQueue() {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");await f.Publish(f.Event());var id=Assert.Single(f.Store.Inbox(f.Host.Alice,0,25,null,false)).Id;
        var request=Request(f,Subscription(),id);var presentation=new PushPresentation(f.Store,f.Host,f.Service,f.Clock);var release=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Host.PushImage=(_,_)=>release.Task;var pending=Enumerable.Range(0,4).Select(_=>presentation.ReadAsync(request,default)).ToArray();
        try{Assert.Equal(503,(await Assert.ThrowsAsync<NotificationException>(()=>presentation.ReadAsync(request,default))).Status);}
        finally{release.SetResult(null);await Task.WhenAll(pending);}
        Assert.NotNull(await presentation.ReadAsync(request,default));
    }
}
