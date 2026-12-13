using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccountHub.Api;
using Xunit;

namespace AccountHub.Notifications.Tests;

public sealed class WebPushTests
{
    private static long ReviewCount(NotificationStore store)=>JsonSerializer.SerializeToElement(store.PushHealth()).GetProperty("claimedOrNeedsReview").GetInt64();
    [Theory] [InlineData("state")] [InlineData("error")]
    public void MissingEstablishedPushClaimColumnsAreNotRebuilt(string column)
    {
        var f=new Fixture();using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+f.Options.DatabasePath);db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="ALTER TABLE nh_push_jobs DROP COLUMN "+column;cmd.ExecuteNonQuery();
        Assert.False(new NotificationStore(f.Options,f.Protection,f.Clock).Ready);
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('nh_push_jobs') WHERE name=$name";cmd.Parameters.AddWithValue("$name",column);Assert.Equal(0L,cmd.ExecuteScalar());
    }
    [Theory] [InlineData("push")] [InlineData("revision")]
    public async Task ConsolidatedPushMigrationRollsBackFormatAndRowsBeforeSuccessfulRestart(string phase)
    {
        var f=new Fixture();f.Store.SaveSettings(new(0,[new("old","*","*","discord","12345")]));f.Store.ConfigurePush(0,true,"https://example.test/");f.Store.SavePush(f.Host.Bob,Subscription());await f.Publish(f.Event(true));var job=Assert.Single(f.Store.PushJobs());
        var delivery=f.Store.Claim()!;f.Store.Complete(delivery,new(false,false,"synthetic lost acknowledgment"));
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+f.Options.DatabasePath);db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="ALTER TABLE nh_push_jobs DROP COLUMN error; ALTER TABLE nh_push_jobs DROP COLUMN state; DROP TABLE nh_viewed_expiry; UPDATE nh_schema SET version=1; CREATE TRIGGER deny_upgrade BEFORE UPDATE ON "+(phase=="push"?"nh_push_jobs":"nh_schema")+" BEGIN SELECT RAISE(ABORT,'synthetic migration failure'); END";cmd.ExecuteNonQuery();
        Assert.False(new NotificationStore(f.Options,f.Protection,f.Clock).Ready);
        cmd.CommandText="SELECT version FROM nh_schema";Assert.Equal(1L,cmd.ExecuteScalar());
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('nh_push_jobs') WHERE name IN ('state','error')";Assert.Equal(0L,cmd.ExecuteScalar());
        cmd.CommandText="SELECT id FROM nh_push_jobs";Assert.Equal(job.Id,cmd.ExecuteScalar());
        cmd.CommandText="SELECT status||':'||error FROM nh_deliveries";Assert.Equal("dead_letter:transport_denied",cmd.ExecuteScalar());
        cmd.CommandText="DROP TRIGGER deny_upgrade";cmd.ExecuteNonQuery();
        var reopened=new NotificationStore(f.Options,f.Protection,f.Clock);Assert.True(reopened.Ready);Assert.Equal(1,ReviewCount(reopened));Assert.Empty(reopened.PushJobs());
        Assert.False(reopened.Retry(delivery.Id));Assert.Null(reopened.Claim());
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task AmbiguousPushIsClaimedBeforePostAndNeverResentAcrossRestartOrDisable(bool serverFailure)
    {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");f.Store.SavePush(f.Host.Alice,Subscription());await f.Publish(f.Event());
        var job=Assert.Single(f.Store.PushJobs());
        string? claimState=null;var sender=new Transport{Handler=(_,_)=>{
            using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+f.Options.DatabasePath);db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT state FROM nh_push_jobs";claimState=cmd.ExecuteScalar() as string;
            return serverFailure?Task.FromResult(new PushResponse(System.Net.HttpStatusCode.ServiceUnavailable)):Task.FromException<PushResponse>(new IOException("synthetic unknown result"));
        }};
        await new WebPush(f.Store,f.Host,f.Clock,sender).ProcessAsync(default);
        Assert.Equal("claimed",claimState);
        var reopened=new NotificationStore(f.Options,f.Protection,f.Clock);Assert.True(reopened.Ready);
        for(var i=0;i<3;i++){f.Clock.Now=f.Clock.Now.AddHours(1);await new WebPush(reopened,f.Host,f.Clock,sender).ProcessAsync(default);}
        Assert.Single(sender.Sent);Assert.Empty(reopened.PushJobs());Assert.Equal(1,ReviewCount(reopened));
        Assert.False(reopened.CompletePush(job,PushOutcome.Complete));
        reopened.ConfigurePush(1,false);reopened.ConfigurePush(2,true);Assert.Equal(1,ReviewCount(reopened));
    }
    [Fact] public async Task PartiallyAcceptedDeviceBatchIsNotRetriedAsAWhole()
    {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");f.Store.SavePush(f.Host.Alice,Subscription());f.Store.SavePush(f.Host.Alice,Subscription("https://fcm.googleapis.com/fcm/send/second"));await f.Publish(f.Event());
        var calls=0;var sender=new Transport{Handler=(_,_)=>Task.FromResult(new PushResponse(++calls==1?System.Net.HttpStatusCode.Created:System.Net.HttpStatusCode.TooManyRequests))};
        var push=new WebPush(f.Store,f.Host,f.Clock,sender);await push.ProcessAsync(default);
        f.Clock.Now=f.Clock.Now.AddHours(1);await push.ProcessAsync(default);
        Assert.Equal(2,sender.Sent.Count);Assert.Empty(f.Store.PushJobs());Assert.Equal(1,ReviewCount(f.Store));
    }
    [Fact] public async Task ConcurrentWorkersCannotSendOneClaimTwice()
    {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");f.Store.SavePush(f.Host.Alice,Subscription());await f.Publish(f.Event());
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender=new Transport{Handler=async(_,_)=>{entered.TrySetResult();await release.Task;return new(System.Net.HttpStatusCode.Created);}};
        var first=new WebPush(f.Store,f.Host,f.Clock,sender).ProcessAsync(default);
        try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));var reopened=new NotificationStore(f.Options,f.Protection,f.Clock);await new WebPush(reopened,f.Host,f.Clock,sender).ProcessAsync(default);Assert.Single(sender.Sent);}
        finally{release.TrySetResult();await first;}
        Assert.Equal(0,ReviewCount(f.Store));
    }
    [Fact] public async Task CancellationAfterClaimPreservesUncertainty()
    {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");f.Store.SavePush(f.Host.Alice,Subscription());await f.Publish(f.Event());
        using var cancelled=new CancellationTokenSource();var sender=new Transport{Handler=(_,_)=>{cancelled.Cancel();return Task.FromCanceled<PushResponse>(cancelled.Token);}};
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new WebPush(f.Store,f.Host,f.Clock,sender).ProcessAsync(cancelled.Token));
        Assert.Equal(1,ReviewCount(f.Store));await new WebPush(f.Store,f.Host,f.Clock,sender).ProcessAsync(default);Assert.Single(sender.Sent);
    }
    [Theory] [InlineData(10)] [InlineData(120)]
    public async Task ExplicitRateLimitHonorsRetryAfterOrStopsOutsideBoundedWindow(int minutes)
    {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");f.Store.SavePush(f.Host.Alice,Subscription());await f.Publish(f.Event());
        var sender=new Transport{Handler=(_,_)=>Task.FromResult(new PushResponse(System.Net.HttpStatusCode.TooManyRequests,TimeSpan.FromMinutes(minutes)))};var push=new WebPush(f.Store,f.Host,f.Clock,sender);
        await push.ProcessAsync(default);f.Clock.Now=f.Clock.Now.AddMinutes(5);await push.ProcessAsync(default);Assert.Single(sender.Sent);
        f.Clock.Now=f.Clock.Now.AddMinutes(6);await push.ProcessAsync(default);Assert.Equal(minutes==10?2:1,sender.Sent.Count);
        if(minutes==120)Assert.Equal(1,JsonSerializer.SerializeToElement(f.Store.PushHealth()).GetProperty("failed").GetInt64());
    }
    [Fact] public async Task StalePushCompletionCannotEraseAClaimFromASafeRetry()
    {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");f.Store.SavePush(f.Host.Alice,Subscription());await f.Publish(f.Event());
        var old=Assert.Single(f.Store.PushJobs());Assert.True(f.Store.ClaimPush(old));Assert.True(f.Store.CompletePush(old,PushOutcome.RateLimited));
        f.Clock.Now=f.Clock.Now.AddMinutes(5);var current=Assert.Single(f.Store.PushJobs());Assert.True(f.Store.ClaimPush(current));
        Assert.False(f.Store.CompletePush(old,PushOutcome.Complete));f.Store.DiscardPush(old);Assert.Equal(1,ReviewCount(f.Store));Assert.True(f.Store.CompletePush(current,PushOutcome.Complete));
    }
    [Theory] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task PublishedUpgradeAndUnpublishedFormatRejectionPreservePushIdentity(int revision)
    {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");f.Store.SavePush(f.Host.Alice,Subscription());await f.Publish(f.Event());var original=Assert.Single(f.Store.PushJobs());
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+f.Options.DatabasePath);db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="ALTER TABLE nh_push_jobs DROP COLUMN error; ALTER TABLE nh_push_jobs DROP COLUMN state; DROP TABLE nh_viewed_expiry; UPDATE nh_schema SET version="+revision;cmd.ExecuteNonQuery();
        var reopened=new NotificationStore(f.Options,f.Protection,f.Clock);
        Assert.Equal(revision==1,reopened.Ready);
        if(revision==1){Assert.Empty(reopened.PushJobs());Assert.Equal(1,ReviewCount(reopened));}
        cmd.CommandText="SELECT id,event_id FROM nh_push_jobs";using(var row=cmd.ExecuteReader()){Assert.True(row.Read());Assert.Equal(original.Id,row.GetString(0));Assert.Equal(original.EventId,Guid.Parse(row.GetString(1)));}
        var sender=new Transport();
        if(revision==1){await new WebPush(reopened,f.Host,f.Clock,sender).ProcessAsync(default);cmd.CommandText="SELECT version FROM nh_schema";Assert.Equal(3L,cmd.ExecuteScalar());}
        else{await Assert.ThrowsAsync<NotificationException>(()=>new WebPush(reopened,f.Host,f.Clock,sender).ProcessAsync(default));cmd.CommandText="SELECT version FROM nh_schema";Assert.Equal((long)revision,cmd.ExecuteScalar());cmd.CommandText="SELECT count(*) FROM pragma_table_info('nh_push_jobs') WHERE name IN ('state','error')";Assert.Equal(0L,cmd.ExecuteScalar());}
        Assert.Empty(sender.Sent);
    }
    [Fact]public void DeviceDefaultIsConfigurableAndSurvivesOtherPushEdits(){
        var f=new Fixture();Assert.False(f.Store.PushSettings().DefaultOn);
        f.Store.ConfigurePush(0,true,"https://example.test/",true);Assert.True(f.Store.PushSettings().DefaultOn);
        f.Store.ConfigurePush(1,true);Assert.True(f.Store.PushSettings().DefaultOn);
        f.Store.ConfigurePush(2,true,defaultOn:false);Assert.False(f.Store.PushSettings().DefaultOn);
    }
    [Fact]public void ConsentMessageDefaultsForHistoricalRecordsAndPreservesKeysAcrossEdits(){
        var legacy=JsonSerializer.Deserialize<PushConfiguration>("{\"Revision\":4,\"Enabled\":true,\"PublicKey\":\"public\",\"PrivateKey\":\"private\"}")!;
        Assert.Equal(PushConfiguration.DefaultConsentMessage,legacy.ConsentMessage);
        var f=new Fixture();Assert.Equal(PushConfiguration.DefaultConsentMessage,f.Store.PushSettings().ConsentMessage);
        f.Store.ConfigurePush(0,true,"https://example.test/",consentMessage:"Custom <b>consent</b>?");var saved=f.Store.PushSettings();
        f.Store.ConfigurePush(1,true,defaultOn:true);var updated=f.Store.PushSettings();Assert.Equal(saved.ConsentMessage,updated.ConsentMessage);Assert.Equal(saved.PublicKey,updated.PublicKey);Assert.Equal(saved.PrivateKey,updated.PrivateKey);
        var reopened=new NotificationStore(f.Options,f.Protection,f.Clock);Assert.Equal(updated,reopened.PushSettings());
    }
    [Theory][InlineData("")][InlineData("   ")][InlineData("text\nnext")]
    public void InvalidConsentMessagesCannotChangeConfiguration(string message){
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");var before=f.Store.PushSettings();
        Assert.Throws<NotificationException>(()=>f.Store.ConfigurePush(1,true,consentMessage:message));Assert.Equal(before,f.Store.PushSettings());
        Assert.Throws<NotificationException>(()=>f.Store.ConfigurePush(1,true,consentMessage:new string('x',1001)));Assert.Equal(before,f.Store.PushSettings());
    }
    [Theory]
    [InlineData("https://public.example/jellyfin?token=secret", "http", "internal:8096", "https://public.example/")]
    [InlineData(null,"https","client.example:8443","https://client.example:8443/")]
    [InlineData(null,"http","localhost:8096","https://localhost:8096/")]
    [InlineData("http://internal:8096", "https", "client.example", "https://client.example/")]
    [InlineData("https://user:secret@wrong.example/path", "https", "client.example", "https://client.example/")]
    public void AutomaticSetupUsesNativePublicOriginThenClientHostWithoutSecrets(string? configured,string scheme,string host,string expected){
        var context=new Microsoft.AspNetCore.Http.DefaultHttpContext();context.Request.Scheme=scheme;context.Request.Host=new(host);
        Assert.Equal(expected,WebPush.AutomaticSubject(configured,context.Request));
    }
    private sealed class Transport:IWebPushTransport
    {
        public System.Net.HttpStatusCode Status=System.Net.HttpStatusCode.Created;
        public Func<string,CancellationToken,Task<PushResponse>>? Handler;
        public List<(string Endpoint,string Authorization,string Urgency)> Sent=[];
        public List<byte[]> Payloads { get; }=[];
        public Task<PushResponse> SendAsync(string endpoint,string authorization,CancellationToken ct,string urgency,byte[] payload){Payloads.Add(payload);Sent.Add((endpoint,authorization,urgency));return Handler?.Invoke(endpoint,ct)??Task.FromResult(new PushResponse(Status));}
    }
    private static byte[] Decode(string s)=>Convert.FromBase64String(s.Replace('-','+').Replace('_','/')+new string('=',(4-s.Length%4)%4));
    internal static PushSubscription Subscription(string endpoint="https://fcm.googleapis.com/fcm/send/disposable"){
        using var ec=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);var p=ec.ExportParameters(false);return new(endpoint,WebPush.Encode([4,..p.Q.X!,..p.Q.Y!]),WebPush.Encode(RandomNumberGenerator.GetBytes(16)));
    }
    [Fact]public void VapidUsesVerifiableP256SignatureAndExactPushServiceAudience(){
        var config=WebPush.Create(0,true) with{Subject="mailto:test@example.test"};var now=DateTimeOffset.UtcNow;var authorization=WebPush.Authorization(config,"https://fcm.googleapis.com/fcm/send/private-endpoint",now);
        var jwt=authorization.Split("t=")[1].Split(',')[0];var parts=jwt.Split('.');var key=Decode(config.PublicKey);
        using var verifier=ECDsa.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=key[1..33],Y=key[33..65]}});
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes(parts[0]+"."+parts[1]),Decode(parts[2]),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        using var claims=JsonDocument.Parse(Decode(parts[1]));Assert.Equal("https://fcm.googleapis.com",claims.RootElement.GetProperty("aud").GetString());Assert.Equal(now.AddHours(1).ToUnixTimeSeconds(),claims.RootElement.GetProperty("exp").GetInt64());
        Assert.DoesNotContain("private-endpoint",Encoding.UTF8.GetString(Decode(parts[1])));
    }
    [Theory]
    [InlineData("http://fcm.googleapis.com/push")]
    [InlineData("https://fcm.googleapis.com.evil.invalid/push")]
    [InlineData("https://127.0.0.1/push")]
    [InlineData("https://fcm.googleapis.com:444/push")]
    [InlineData("https://user@fcm.googleapis.com/push")]
    public void ArbitraryNetworkTargetsAreRejected(string endpoint)=>Assert.Throws<NotificationException>(()=>WebPush.Validate(Subscription(endpoint)));
    [Fact]public async Task PushIsOptInRecipientBoundProtectedAndRevocationDropsJobs(){
        var f=new Fixture();var subscription=Subscription();Assert.False(f.Store.PushSettings().Enabled);Assert.Throws<NotificationException>(()=>f.Store.SavePush(f.Host.Alice,subscription));
        f.Store.ConfigurePush(0,true,"mailto:test@example.test");var id=f.Store.SavePush(f.Host.Alice,subscription);
        Assert.Throws<NotificationException>(()=>f.Store.SavePush(f.Host.Bob,subscription));f.Store.RemovePush(f.Host.Bob,id);Assert.Single(f.Store.PushTargets(f.Host.Alice));
        var entry=f.Event();await f.Publish(entry);Assert.Single(f.Store.PushJobs());
        await f.Publish(entry);Assert.Single(f.Store.PushJobs());
        // Revocation is checked before any external request is attempted.
        f.Host.Deleted.Add(f.Host.Alice);await new WebPush(f.Store,f.Host,f.Clock).ProcessAsync(default);Assert.Empty(f.Store.PushJobs());
        f.Store.ConfigurePush(1,false);Assert.Empty(f.Store.PushTargets(f.Host.Alice));Assert.False(f.Store.PushSettings().Enabled);
        Assert.Throws<NotificationException>(()=>f.Store.ConfigurePush(0,true));
        using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=f.Options.DatabasePath}.ToString());db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT json FROM nh_push_settings WHERE id=1";var protectedJson=(string)cmd.ExecuteScalar()!;Assert.DoesNotContain("privateKey",protectedJson);
    }
    [Fact]public async Task RevokedMediaAndDismissedRowsNeverProducePushRequests(){
        var f=new Fixture();f.Store.ConfigurePush(0,true,"mailto:test@example.test");f.Store.SavePush(f.Host.Alice,Subscription());
        var accepted=await f.Publish(f.Event() with{Type="library.movie.added"});f.Host.LibraryDenied.Add(f.Host.Alice);
        await new WebPush(f.Store,f.Host,f.Clock).ProcessAsync(default);Assert.Empty(f.Store.PushJobs());
        f.Host.LibraryDenied.Clear();accepted=await f.Publish(f.Event());f.Store.Mark(f.Host.Alice,Assert.Single(accepted.NotificationIds),true);
        await new WebPush(f.Store,f.Host,f.Clock).ProcessAsync(default);Assert.Empty(f.Store.PushJobs());
    }
    [Fact]public async Task SuccessfulSignalsAreContentFreeGoneSubscriptionsAreRemovedAndRetriesAreBounded(){
        var f=new Fixture();f.Store.ConfigurePush(0,true,"mailto:test@example.test");f.Store.SavePush(f.Host.Alice,Subscription());var sender=new Transport();var push=new WebPush(f.Store,f.Host,f.Clock,sender);
        await f.Publish(f.Event() with{Title="Private title must not leave Jellyfin"});await push.ProcessAsync(default);Assert.Equal("normal",Assert.Single(sender.Sent).Urgency);Assert.Empty(f.Store.PushJobs());Assert.DoesNotContain("Private title",sender.Sent[0].Authorization);
        sender.Status=System.Net.HttpStatusCode.TooManyRequests;await f.Publish(f.Event());
        for(var i=0;i<3;i++){await push.ProcessAsync(default);f.Clock.Now=f.Clock.Now.AddMinutes(5);}Assert.Empty(f.Store.PushJobs());Assert.Equal(4,sender.Sent.Count);
        sender.Status=System.Net.HttpStatusCode.Gone;await f.Publish(f.Event());await push.ProcessAsync(default);Assert.Empty(f.Store.PushTargets(f.Host.Alice));Assert.Empty(f.Store.PushJobs());
    }
    [Fact]public async Task SilentAdministratorCategoriesSkipPushWhileHighUsesHighUrgency(){
        var f=new Fixture();f.Store.ConfigurePush(0,true,"mailto:test@example.test");f.Store.SavePush(f.Host.Bob,Subscription());var sender=new Transport();var push=new WebPush(f.Store,f.Host,f.Clock,sender);
        f.Store.Preferences(f.Host.Bob,[new("deletion-queue","*","in-app",true){Importance="silent"}]);await f.Publish(f.Event(true));await push.ProcessAsync(default);Assert.Empty(sender.Sent);
        f.Store.Preferences(f.Host.Bob,[new("deletion-queue","*","in-app",true){Importance="high"}]);await f.Publish(f.Event(true));await push.ProcessAsync(default);Assert.Equal("high",Assert.Single(sender.Sent).Urgency);
    }
    [Theory]
    [InlineData("silent")]
    [InlineData("low")]
    public async Task OrdinaryUsersCanSilencePushAndOptForImportantDelivery(string quiet) {
        var f = new Fixture(); f.Store.ConfigurePush(0, true, "https://example.test/"); f.Store.SavePush(f.Host.Alice, Subscription());
        var sender = new Transport(); var push = new WebPush(f.Store, f.Host, f.Clock, sender);
        f.Store.Preferences(f.Host.Alice, [new("deletion-queue", "*", "in-app", true) { Importance = quiet }]);
        await f.Publish(f.Event()); await push.ProcessAsync(default); Assert.Empty(sender.Sent);
        f.Store.Preferences(f.Host.Alice, [new("deletion-queue", "*", "in-app", true) { Importance = "high" }]);
        await f.Publish(f.Event()); await push.ProcessAsync(default); Assert.Equal("high", Assert.Single(sender.Sent).Urgency);
    }
    [Fact] public async Task CriticalPushStillRequiresAccessAndDeviceOptInButIgnoresPersonalMute() {
        var f = new Fixture(); f.Store.ConfigurePush(0, true, "https://example.test/"); f.Store.SavePush(f.Host.Alice, Subscription());
        var sender = new Transport(); var push = new WebPush(f.Store, f.Host, f.Clock, sender);
        f.Store.Preferences(f.Host.Alice, [new("*", "*", "in-app", false) { Importance = "silent" }]);
        await f.Publish(f.Event() with { Severity = "critical" }); await push.ProcessAsync(default); Assert.Equal("high", Assert.Single(sender.Sent).Urgency);
        f.Host.LibraryDenied.Add(f.Host.Alice); await f.Publish(f.Event() with { Type = "library.movie.added", Severity = "critical" });
        await push.ProcessAsync(default); Assert.Single(sender.Sent);
    }
}
