using AccountHub.Api;
using AccountHub.Notifications;
using Jellyfin.Plugin.Notifications;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Moq;
using System.Text.Json;
using Xunit;

namespace Notifications.Tests;

public sealed class StorageTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"opencode","notifications-tests-"+Guid.NewGuid().ToString("N"));
    private Storage Create(){var paths=new Mock<IApplicationPaths>();paths.SetupGet(p=>p.PluginConfigurationsPath).Returns(root);return new(paths.Object);}
    private static NotificationStore Open(Storage storage)=>new(new(){DatabasePath=storage.Database},storage.Protection(),TimeProvider.System);
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Current = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    [Fact]
    public async Task DeliveryWakeObservesCommittedWorkAndRecoversExpiredClaimsWithoutResending()
    {
        var storage = Create(); var clock = new Clock();
        NotificationStore Reopen() => new(new() { DatabasePath = storage.Database }, storage.Protection(), clock);
        var store = Reopen(); var user = Guid.NewGuid(); var maintenance = clock.Current.AddDays(1);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var idle = store.WaitForWorkAsync(maintenance, deadline.Token);
        Assert.False(idle.IsCompleted);
        var audit = new AuditEvent(1, Guid.NewGuid(), "jellyfin-security", "security.lockout", "success", clock.Current);
        Assert.True(store.Receipt("quarantined", null, audit, true));
        Assert.False(idle.IsCompleted);
        Assert.True(store.Receipt("pending", null, audit, false));
        await idle;
        Assert.Equal("pending", Assert.Single(store.PendingReceipts()).Hash);
        store.AcknowledgeReceipt("pending", audit: true);

        var waiting = store.WaitForWorkAsync(maintenance, deadline.Token);
        Assert.False(waiting.IsCompleted);
        var entry = new NotificationEvent(1, Guid.NewGuid(), "deletion-queue", "proposal.updated", "info", "Fixture", "Body", [user], false, clock.Current);
        store.Accept(entry, "synthetic-hash", [(user, false, [new Route("fixture", "*", "*", "discord", "12345")], null)]);
        await waiting;
        var claim = store.Claim();
        Assert.NotNull(claim);

        var restarted = Reopen();
        using (var stop = new CancellationTokenSource())
        {
            var lease = restarted.WaitForWorkAsync(maintenance, stop.Token);
            Assert.False(lease.IsCompleted);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lease);
        }
        clock.Current = clock.Current.AddMinutes(3);
        await restarted.WaitForWorkAsync(maintenance, deadline.Token);
        Assert.Null(restarted.Claim());
        Assert.False(restarted.Retry(claim.Id));
    }
    // Historical DDL, not a current store with columns dropped. Reviewed immutable
    // Store.cs blobs: 360b016 (pre-Push), 8ae0f20 (Push), 7431f36 (suppression).
    private const string PublishedFoundation = """
        CREATE TABLE nh_schema(version INTEGER NOT NULL); INSERT INTO nh_schema VALUES(1);
        CREATE TABLE nh_events(source TEXT NOT NULL,event_id TEXT NOT NULL,hash TEXT NOT NULL,logical_key TEXT NOT NULL,result TEXT NOT NULL,created INTEGER NOT NULL,PRIMARY KEY(source,event_id));
        CREATE TABLE nh_event_content(source TEXT NOT NULL,event_id TEXT NOT NULL,event TEXT NOT NULL,created INTEGER NOT NULL,PRIMARY KEY(source,event_id));
        CREATE TABLE nh_logical(source TEXT NOT NULL,logical_key TEXT NOT NULL,result TEXT NOT NULL,created INTEGER NOT NULL,PRIMARY KEY(source,logical_key));
        CREATE TABLE nh_inbox(id TEXT PRIMARY KEY,user_id TEXT NOT NULL,event TEXT NOT NULL,is_read INTEGER NOT NULL DEFAULT 0,dismissed INTEGER NOT NULL DEFAULT 0,created INTEGER NOT NULL);
        CREATE INDEX nh_inbox_user ON nh_inbox(user_id,created);
        CREATE TABLE nh_deliveries(id TEXT PRIMARY KEY,user_id TEXT NOT NULL,admin_only INTEGER NOT NULL,event TEXT NOT NULL,route TEXT NOT NULL,body TEXT NOT NULL,discord_link TEXT,status TEXT NOT NULL,attempts INTEGER NOT NULL DEFAULT 0,lease TEXT,lease_until INTEGER,next_at INTEGER NOT NULL,error TEXT,message_id TEXT,created INTEGER NOT NULL,terminal INTEGER);
        CREATE INDEX nh_due ON nh_deliveries(status,next_at);
        CREATE TABLE nh_preferences(user_id TEXT PRIMARY KEY,json TEXT NOT NULL);
        CREATE TABLE nh_settings(id INTEGER PRIMARY KEY CHECK(id=1),revision INTEGER NOT NULL,json TEXT NOT NULL);
        CREATE TABLE nh_tokens(hash TEXT PRIMARY KEY,source TEXT NOT NULL,scopes TEXT NOT NULL,revoked INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE nh_receipts(hash TEXT PRIMARY KEY,event TEXT,audit TEXT NOT NULL,status TEXT NOT NULL,created INTEGER NOT NULL);
        """;
    private const string PublishedPush = """
        CREATE TABLE nh_push_settings(id INTEGER PRIMARY KEY CHECK(id=1),json TEXT NOT NULL);
        CREATE TABLE nh_push_subscriptions(id TEXT PRIMARY KEY,user_id TEXT NOT NULL,json TEXT NOT NULL);
        CREATE TABLE nh_push_jobs(id TEXT PRIMARY KEY,user_id TEXT NOT NULL,notification_id TEXT NOT NULL,event_id TEXT NOT NULL,attempts INTEGER NOT NULL DEFAULT 0,next_at INTEGER NOT NULL);
        """;
    [Theory]
    [InlineData("pending",0,null,false,true)]
    [InlineData("pending",0,"transport_transient",false,false)]
    [InlineData("pending",0,"transport_denied",false,false)]
    [InlineData("pending",2,null,false,false)]
    [InlineData("pending",0,null,true,false)]
    [InlineData("failed",1,"transport_transient",false,false)]
    [InlineData("dead_letter",6,"transport_transient",false,false)]
    [InlineData("dead_letter",1,"transport_denied",false,false)]
    [InlineData("dead_letter",1,null,false,false)]
    [InlineData("sent",1,null,false,false)]
    public void PublishedDeliveryEvidenceCannotBeResetIntoFreshDispatch(string status,int attempts,string? error,bool leaseHistory,bool claimable)
    {
        var directory=Path.Combine(root,"Notifications");Directory.CreateDirectory(directory);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(directory,"keys")),b=>b.SetApplicationName("Notifications"));
        var protector=protection.CreateProtector("AccountHub.Notifications.v1");var path=Path.Combine(directory,"notifications.db");
        var user=Guid.NewGuid();var id=Guid.NewGuid();var entry=new NotificationEvent(1,Guid.NewGuid(),"deletion-queue","proposal.updated","info","Historical","Original body",[],true,DateTimeOffset.UtcNow);
        using(var db=new SqliteConnection("Pooling=False;Data Source="+path)){
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=PublishedFoundation+PublishedPush+"CREATE TABLE nh_suppressed(id TEXT PRIMARY KEY,user_id TEXT NOT NULL);";cmd.ExecuteNonQuery();
            cmd.CommandText="INSERT INTO nh_deliveries(id,user_id,admin_only,event,route,body,status,attempts,error,lease_until,next_at,created,terminal) VALUES($id,$user,1,$event,$route,'original-body',$status,$attempts,$error,$lease,1,1,$terminal)";
            cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$user",user);cmd.Parameters.AddWithValue("$event",Contract.Serialize(entry));cmd.Parameters.AddWithValue("$route",protector.Protect(Contract.Serialize(new Route("old","*","*","discord","12345"))));
            cmd.Parameters.AddWithValue("$status",status);cmd.Parameters.AddWithValue("$attempts",attempts);cmd.Parameters.AddWithValue("$error",(object?)error??DBNull.Value);cmd.Parameters.AddWithValue("$lease",leaseHistory?2L:DBNull.Value);cmd.Parameters.AddWithValue("$terminal",status is "dead_letter" or "sent"?3L:DBNull.Value);cmd.ExecuteNonQuery();
        }
        var current=Open(Create());Assert.True(current.Ready);
        using(var db=new SqliteConnection("Pooling=False;Data Source="+path)){
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT attempts,body,terminal,error FROM nh_deliveries";using var row=cmd.ExecuteReader();Assert.True(row.Read());Assert.Equal(attempts,row.GetInt32(0));Assert.Equal("original-body",row.GetString(1));
            if(status is "dead_letter" or "sent")Assert.Equal(3L,row.GetInt64(2));
            if(!claimable&&status!="sent")Assert.Equal("delivery_uncertain",row.GetString(3));
        }
        Assert.Equal(claimable,current.Claim() is not null);var reopened=Open(Create());Assert.False(reopened.Retry(id));Assert.Null(reopened.Claim());
    }
    [Theory]
    [InlineData(0,"complete")] [InlineData(0,"staged")] [InlineData(0,"cutover")] [InlineData(0,"retired")]
    [InlineData(1,"complete")] [InlineData(1,"staged")] [InlineData(1,"cutover")] [InlineData(1,"retired")]
    [InlineData(2,"complete")] [InlineData(2,"staged")] [InlineData(2,"cutover")] [InlineData(2,"retired")]
    public void HistoricalLayoutExtractionPreservesProtectedDataAndNeverRequeuesUncertainEffects(int family,string phase)
    {
        var legacy=Path.Combine(root,"AccountHub");Directory.CreateDirectory(legacy);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(legacy,"keys")),b=>b.SetApplicationName("AccountHub"));
        var protector=protection.CreateProtector("AccountHub.Notifications.v1");
        var route=new Route("historical","*","*","webhook","https://example.invalid",Secret:"owned-synthetic-secret");
        var cipher=protector.Protect(Contract.Serialize(new Settings(7,[route])));
        var user=Guid.NewGuid();var notice=Guid.NewGuid();var delivery=Guid.NewGuid();var push=Guid.NewGuid();
        var entry=new NotificationEvent(1,Guid.NewGuid(),"deletion-queue","proposal.created","info","Historical","Retain snapshot",[user],false,DateTimeOffset.UtcNow);
        var securityEvent=new NotificationEvent(1,Guid.NewGuid(),"jellyfin-security","security.lockout","high","Historical security","Review",[],true,DateTimeOffset.UtcNow);
        var securityAudit=new AuditEvent(1,securityEvent.EventId,"jellyfin-security","security.lockout","success",securityEvent.OccurredAt);
        var quarantineAudit=new AuditEvent(1,Guid.NewGuid(),"jellyfin-security","security.webhook.quarantined","denied",securityEvent.OccurredAt);
        var pendingHash=new string('a',64);var quarantineHash=new string('b',64);
        var path=Path.Combine(legacy,"account-hub.db");
        using(var db=new SqliteConnection("Pooling=False;Data Source="+path))
        {
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=PublishedFoundation+(family>0?PublishedPush:"")+(family==2?"CREATE TABLE nh_suppressed(id TEXT PRIMARY KEY,user_id TEXT NOT NULL); CREATE INDEX nh_suppressed_user ON nh_suppressed(user_id);":"");cmd.ExecuteNonQuery();
            cmd.CommandText="""
                INSERT INTO nh_settings VALUES(1,7,$cipher);
                INSERT INTO nh_preferences VALUES($user,'[{"source":"*","kind":"*","channel":"in-app","enabled":false}]');
                INSERT INTO nh_inbox(id,user_id,event,created) VALUES($notice,$user,$event,1);
                INSERT INTO nh_deliveries(id,user_id,admin_only,event,route,body,status,attempts,next_at,created)
                VALUES($delivery,$user,0,$event,$route,'original-body','failed',2,1,1);
                INSERT INTO nh_receipts VALUES($pending,$securityEvent,$securityAudit,'pending',1);
                INSERT INTO nh_receipts VALUES($quarantine,NULL,$quarantineAudit,'quarantine',1);
                """;
            cmd.Parameters.AddWithValue("$cipher",cipher);cmd.Parameters.AddWithValue("$user",user);cmd.Parameters.AddWithValue("$notice",notice.ToString());
            cmd.Parameters.AddWithValue("$event",Contract.Serialize(entry));cmd.Parameters.AddWithValue("$delivery",delivery.ToString());cmd.Parameters.AddWithValue("$route",protector.Protect(Contract.Serialize(route)));
            cmd.Parameters.AddWithValue("$pending",pendingHash);cmd.Parameters.AddWithValue("$securityEvent",Contract.Serialize(securityEvent));cmd.Parameters.AddWithValue("$securityAudit",Contract.Serialize(securityAudit));cmd.Parameters.AddWithValue("$quarantine",quarantineHash);cmd.Parameters.AddWithValue("$quarantineAudit",Contract.Serialize(quarantineAudit));cmd.ExecuteNonQuery();
            if(family>0)
            {
                cmd.CommandText="INSERT INTO nh_push_jobs VALUES($push,$user,$notice,$eventId,2,1)";
                cmd.Parameters.AddWithValue("$push",push.ToString());cmd.Parameters.AddWithValue("$eventId",entry.EventId.ToString());cmd.ExecuteNonQuery();
            }
        }
        if(phase=="complete")NotificationsMigration.Initialize(root);
        else Assert.Throws<IOException>(()=>NotificationsMigration.Initialize(root,point=>{if(point==phase)throw new IOException("owned historical extraction interruption");}));
        var current=Open(Create());Assert.True(current.Ready);Assert.True(current.Healthy());Assert.Equal(notice,current.Inbox(user,0,25,null,false).Single().Id);
        var opened=current.InboxItemForOpen(user,notice,false);Assert.NotNull(opened);Assert.Equal(entry.EventId,opened.Value.Row.Event.EventId);Assert.False(opened.Value.Blocked);
        Assert.False(current.Preferences(user).Single().Enabled);Assert.Equal("owned-synthetic-secret",current.Settings(false).Routes.Single().Secret);
        Assert.Null(current.Claim());Assert.Empty(current.PushJobs());
        using(var db=new SqliteConnection("Pooling=False;Data Source="+Create().Database))
        {
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT status,error,attempts,body FROM nh_deliveries WHERE id=$id";cmd.Parameters.AddWithValue("$id",delivery.ToString());
            using(var row=cmd.ExecuteReader()){Assert.True(row.Read());Assert.Equal("dead_letter",row.GetString(0));Assert.Equal("delivery_uncertain",row.GetString(1));Assert.Equal(2,row.GetInt32(2));Assert.Equal("original-body",row.GetString(3));}
            // Extraction deliberately re-protects with the standalone owner's keys.
            cmd.CommandText="SELECT revision FROM nh_settings WHERE id=1";Assert.Equal(7L,cmd.ExecuteScalar());
            cmd.CommandText="SELECT version FROM nh_schema";Assert.Equal(3L,cmd.ExecuteScalar());
            cmd.CommandText="SELECT count(*) FROM nh_push_jobs";Assert.Equal(family>0?1L:0L,cmd.ExecuteScalar());
            if(family>0){cmd.CommandText="SELECT state||':'||error||':'||attempts FROM nh_push_jobs WHERE id=$push";cmd.Parameters.AddWithValue("$push",push.ToString());Assert.Equal("uncertain:delivery_uncertain:2",cmd.ExecuteScalar());}
        }
        var restarted=Open(Create());Assert.True(restarted.Ready);Assert.Null(restarted.Claim());Assert.Empty(restarted.PushJobs());
        var pending=Assert.Single(restarted.PendingReceipts());Assert.Equal(pendingHash,pending.Hash);Assert.Equal(securityEvent.EventId,pending.Event!.EventId);Assert.Equal(securityAudit.EventId,pending.Audit!.EventId);
        Assert.False(restarted.Receipt(quarantineHash,securityEvent,securityAudit,false));Assert.False(restarted.Receipt(pendingHash,securityEvent,securityAudit,false));
        restarted.AcknowledgeReceipt(pendingHash,audit:false);var again=Open(Create());var remaining=Assert.Single(again.PendingReceipts());Assert.Null(remaining.Event);Assert.Equal(securityAudit.EventId,remaining.Audit!.EventId);
        using var check=new SqliteConnection("Pooling=False;Data Source="+Create().Database);check.Open();using var verify=check.CreateCommand();verify.CommandText="SELECT status FROM nh_receipts WHERE hash=$hash";verify.Parameters.AddWithValue("$hash",quarantineHash);Assert.Equal("quarantine",verify.ExecuteScalar());
    }
    [Theory]
    [InlineData(1,"staged")] [InlineData(1,"cutover")] [InlineData(1,"retired")]
    [InlineData(2,"unsupported")] [InlineData(3,"unsupported")] [InlineData(999,"unsupported")]
    public void PublishedPushExtractionResumesButUnpublishedFormatsRemainUntouched(int revision,string phase)
    {
        var legacy=Path.Combine(root,"AccountHub");Directory.CreateDirectory(legacy);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(legacy,"keys")),b=>b.SetApplicationName("AccountHub"));_=protection.CreateProtector("test").Protect("initialize");
        var sourcePath=Path.Combine(legacy,"account-hub.db");var source=new NotificationStore(new(){DatabasePath=sourcePath},protection,TimeProvider.System);
        var user=Guid.NewGuid();source.ConfigurePush(0,true,"https://example.test/");var publicKey=source.PushSettings().PublicKey;
        using var ec=System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);var p=ec.ExportParameters(false);
        source.SavePush(user,new("https://fcm.googleapis.com/disposable",WebPush.Encode([4,..p.Q.X!,..p.Q.Y!]),WebPush.Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))));
        var entry=new NotificationEvent(1,Guid.NewGuid(),"deletion-queue","proposal.updated","info","Notice","Body",[user],false,DateTimeOffset.UtcNow);
        source.Accept(entry,"synthetic-hash",[(user,true,Array.Empty<Route>(),null)]);var job=Assert.Single(source.PushJobs());
        using(var db=new SqliteConnection("Pooling=False;Data Source="+sourcePath))
        {
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="ALTER TABLE nh_push_jobs DROP COLUMN error; ALTER TABLE nh_push_jobs DROP COLUMN state; DROP TABLE nh_viewed_expiry; UPDATE nh_schema SET version="+revision;cmd.ExecuteNonQuery();
        }
        if(revision!=1)
        {
            var checkpoints=new List<string>();Assert.Throws<InvalidDataException>(()=>NotificationsMigration.Initialize(root,checkpoints.Add));Assert.Empty(checkpoints);
            Assert.False(File.Exists(Path.Combine(root,"Notifications","notifications.db")));
            using var original=new SqliteConnection("Pooling=False;Data Source="+sourcePath);original.Open();using var retained=original.CreateCommand();retained.CommandText="SELECT id FROM nh_push_jobs";Assert.Equal(job.Id,retained.ExecuteScalar());
            retained.CommandText="SELECT version FROM nh_schema";Assert.Equal((long)revision,retained.ExecuteScalar());return;
        }
        Assert.Throws<IOException>(()=>NotificationsMigration.Initialize(root,point=>{if(point==phase)throw new IOException("synthetic extraction interruption");}));
        var current=Open(Create());Assert.True(current.Ready);Assert.Empty(current.PushJobs());Assert.Equal(publicKey,current.PushSettings().PublicKey);
        Assert.Equal(1,System.Text.Json.JsonSerializer.SerializeToElement(current.PushHealth()).GetProperty("claimedOrNeedsReview").GetInt64());
        using var check=new SqliteConnection("Pooling=False;Data Source="+Create().Database);check.Open();using var query=check.CreateCommand();query.CommandText="SELECT id,state FROM nh_push_jobs";
        using(var row=query.ExecuteReader()){Assert.True(row.Read());Assert.Equal(job.Id,row.GetString(0));Assert.Equal("uncertain",row.GetString(1));}
        query.CommandText="SELECT version FROM nh_schema";Assert.Equal(3L,query.ExecuteScalar());
        Assert.Empty(Open(Create()).PushJobs());Assert.Single(current.PushTargets(user));
    }
    [Fact] public void StandaloneStoreDoesNotRequireHubAndSurvivesRestart()
    {
        var storage=Create();var store=Open(storage);var user=Guid.NewGuid();
        store.Preferences(user,[new("*","*","in-app",false)]);
        Assert.Contains(Path.Combine("Notifications","notifications.db"),storage.Database);
        Assert.False(Open(Create()).Preferences(user).Single().Enabled);
    }
    [Fact] public void PublishedRevisionTwoPreservesTheInboxAndResumesAnInterruptedViewedExpiryMigration()
    {
        var storage = Create();
        var user = Guid.NewGuid();
        var store = Open(storage);
        var entry = new NotificationEvent(1, Guid.NewGuid(), "deletion-queue", "proposal.created",
            "info", "Existing notice", "Keep existing view", [user], false, DateTimeOffset.UtcNow)
            { Layout = new() { ExpireAfterViewHours = 168 } };
        store.Accept(entry, "synthetic-hash", [(user, true, [], null)]);
        var row = Assert.Single(store.Inbox(user, 0, 25, null, false));
        Assert.True(store.Mark(user, row.Id, false));
        var viewedAt = Assert.Single(store.Inbox(user, 0, 25, null, false)).Event.FirstViewedAt;
        using var db = new SqliteConnection("Pooling=False;Data Source=" + storage.Database);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            DROP TABLE nh_viewed_expiry; UPDATE nh_schema SET version=2;
            CREATE TRIGGER fail_revision BEFORE UPDATE ON nh_schema BEGIN SELECT RAISE(ABORT,'synthetic interruption'); END;
            """;
        command.ExecuteNonQuery();
        Assert.False(Open(Create()).Ready);
        command.CommandText = "SELECT version FROM nh_schema";
        Assert.Equal(2L, command.ExecuteScalar());
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE name='nh_viewed_expiry'";
        Assert.Equal(0L, command.ExecuteScalar());
        command.CommandText = "DROP TRIGGER fail_revision";
        command.ExecuteNonQuery();
        var upgraded = Open(Create());
        Assert.True(upgraded.Healthy());
        Assert.Null(upgraded.ViewedExpiryDays(user));
        Assert.Equal(viewedAt, Assert.Single(upgraded.Inbox(user, 0, 25, null, false)).Event.FirstViewedAt);
        upgraded.SetViewedExpiryDays(user, 2);
        Assert.Equal(2, Open(Create()).ViewedExpiryDays(user));
    }
    [Fact] public void LegacyInboxIdsPreferencesAndEncryptedRoutesMigrateToIndependentStableStorage()
    {
        var legacy=Path.Combine(root,"AccountHub");Directory.CreateDirectory(legacy);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(legacy,"keys")),b=>b.SetApplicationName("AccountHub"));
        _=protection.CreateProtector("test").Protect("initialize");
        var database=Path.Combine(legacy,"account-hub.db");
        var old=new NotificationStore(new(){DatabasePath=database},protection,TimeProvider.System);
        var user=Guid.NewGuid();var entry=new NotificationEvent(1,Guid.NewGuid(),"deletion-queue","proposal.created","info","Existing notice","Preserve me",[user],false,DateTimeOffset.UtcNow);
        old.ConfigurePush(0,true,"mailto:test@example.test");var pushKey=old.PushSettings().PublicKey;
        using var device=System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);var point=device.ExportParameters(false);
        var subscription=new PushSubscription("https://fcm.googleapis.com/disposable",WebPush.Encode([4,..point.Q.X!,..point.Q.Y!]),WebPush.Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)));
        var deviceId=old.SavePush(user,subscription);
        var route=new Route("old","*","*","webhook","https://example.invalid",Secret:"preserve-encrypted-secret");
        old.Accept(entry,"hash",[(user,true,new[]{route},null)]);
        var blockedUser=Guid.NewGuid();old.Accept(entry with{EventId=Guid.NewGuid(),Audience=[blockedUser]},"blocked-hash",[(blockedUser,false,[],null)]);var blockedId=old.Inbox(blockedUser,0,25,null,false,blocked:true).Single().Id;
        var leased=old.Claim();Assert.NotNull(leased);
        old.Preferences(user,[new("*","*","in-app",false)]);
        old.SaveSettings(new(0,[route]));
        var id=old.Inbox(user,0,25,null,false).Single().Id;
        UsePublishedHubSchema(database);
        var storage=Create();var current=Open(storage);
        Assert.NotEqual(database,storage.Database);
        Assert.Contains(Path.Combine("Notifications","notifications.db"),storage.Database);
        Assert.Equal(id,current.Inbox(user,0,25,null,false).Single().Id);
        Assert.Empty(current.Inbox(blockedUser,0,25,null,false));Assert.Equal(blockedId,current.Inbox(blockedUser,0,25,null,false,blocked:true).Single().Id);
        Assert.False(current.Preferences(user).Single().Enabled);
        Assert.Equal("preserve-encrypted-secret",current.Settings(false).Routes.Single().Secret);
        Assert.Equal(pushKey,current.PushSettings().PublicKey);Assert.Equal(subscription,current.PushTargets(user).Single().Subscription);Assert.Equal(deviceId,current.PushTargets(user).Single().Id);Assert.Empty(current.PushJobs());
        Assert.Equal(1L,JsonSerializer.SerializeToElement(current.PushHealth()).GetProperty("claimedOrNeedsReview").GetInt64());
        Assert.Null(current.Claim()); // Migration must not reset an in-flight delivery lease.
        using(var pending=System.Text.Json.JsonDocument.Parse(Contract.Serialize(current.Deliveries(0,25)))){
            Assert.Equal(leased.Id,pending.RootElement[0].GetProperty("id").GetGuid());
            Assert.Equal("delivering",pending.RootElement[0].GetProperty("status").GetString());
            Assert.Equal(1,pending.RootElement[0].GetProperty("attempts").GetInt32());
        }
        Assert.True(File.Exists(database));
        using(var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadOnly}.ToString())){
            source.Open();using var command=source.CreateCommand();command.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='nh_inbox'";Assert.Equal(0L,command.ExecuteScalar());
            command.CommandText="SELECT count(*) FROM nh_moved";Assert.Equal(1L,command.ExecuteScalar());
        }
        SqliteConnection.ClearAllPools();Directory.Delete(legacy,true);
        var restarted=Open(Create());
        Assert.Equal(id,restarted.Inbox(user,0,25,null,false).Single().Id);
        Assert.Equal("preserve-encrypted-secret",restarted.Settings(false).Routes.Single().Secret);
        Assert.False(File.Exists(Path.Combine(storage.DirectoryPath,"migration.intent")));
    }
    [Fact] public void LaterHubInstallationCannotRedirectAnExistingStandaloneStore()
    {
        var storage=Create();_=Open(storage);var original=storage.Database;
        Directory.CreateDirectory(Path.Combine(root,"AccountHub"));File.WriteAllText(Path.Combine(root,"AccountHub","account-hub.db"),"not the notification store");
        Assert.Equal(original,Create().Database);
    }
    [Fact]public void PrePushLegacySchemaMigratesWithoutInventingSubscriptions(){
        var legacy=Path.Combine(root,"AccountHub");Directory.CreateDirectory(legacy);var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(legacy,"keys")),b=>b.SetApplicationName("AccountHub"));_=protection.CreateProtector("test").Protect("initialize");
        var database=Path.Combine(legacy,"account-hub.db");var old=new NotificationStore(new(){DatabasePath=database},protection,TimeProvider.System);var user=Guid.NewGuid();old.Preferences(user,[new("*","*","in-app",false)]);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database}.ToString())){db.Open();using var cmd=db.CreateCommand();cmd.CommandText="DROP TABLE nh_push_jobs; DROP TABLE nh_push_subscriptions; DROP TABLE nh_push_settings; DROP TABLE nh_suppressed; DROP TABLE nh_viewed_expiry; UPDATE nh_schema SET version=1";cmd.ExecuteNonQuery();}
        var current=Open(Create());Assert.False(current.Preferences(user).Single().Enabled);Assert.False(current.PushSettings().Enabled);Assert.Empty(current.PushTargets(user));
    }
    [Fact] public void MissingBoundDatabaseIsNeverRecreated()
    {
        var storage=Create();_=Open(storage);SqliteConnection.ClearAllPools();File.Delete(storage.Database);
        Assert.Throws<InvalidDataException>(()=>Create().Database);
        Assert.False(File.Exists(storage.Database));
    }
    [Fact] public void MissingOriginalKeysFailClosed()
    {
        var storage=Create();_=Open(storage);Directory.Delete(Path.Combine(storage.DirectoryPath,"keys"),true);
        Assert.Throws<InvalidOperationException>(()=>Create().Protection());
    }
    [Theory]
    [InlineData("staged")]
    [InlineData("cutover")]
    [InlineData("retired")]
    public void InterruptedMigrationConvergesWithoutDuplicatingOrLosingSourceData(string phase)
    {
        var legacy=Path.Combine(root,"AccountHub");Directory.CreateDirectory(legacy);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(legacy,"keys")),b=>b.SetApplicationName("AccountHub"));
        _=protection.CreateProtector("test").Protect("initialize");
        var oldDb=Path.Combine(legacy,"account-hub.db");
        var source=new NotificationStore(new(){DatabasePath=oldDb},protection,TimeProvider.System);
        var user=Guid.NewGuid();source.Preferences(user,[new("*","*","in-app",false)]);
        UsePublishedHubSchema(oldDb);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=oldDb}.ToString())){
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="CREATE TABLE unrelated_hub_data(value INTEGER); INSERT INTO unrelated_hub_data VALUES(123);";cmd.ExecuteNonQuery();
        }
        Assert.Throws<IOException>(()=>NotificationsMigration.Initialize(root,point=>{if(point==phase)throw new IOException("simulated interruption");}));
        var current=Open(Create());Assert.False(current.Preferences(user).Single().Enabled);
        Assert.Equal(Path.Combine(root,"Notifications","notifications.db"),NotificationsMigration.Initialize(root));
        Assert.False(File.Exists(Path.Combine(root,"Notifications","migration.intent")));
        Assert.False(File.Exists(Path.Combine(root,"Notifications","notifications.migrating.db")));
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=oldDb}.ToString())){
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT value FROM unrelated_hub_data";Assert.Equal(123L,cmd.ExecuteScalar());
        }
        var retired=new NotificationStore(new(){DatabasePath=oldDb},protection,TimeProvider.System);
        Assert.False(retired.Ready); // Old hosts cannot silently recreate notification tables.
    }
    [Theory]
    [InlineData("staged")]
    [InlineData("cutover")]
    public void ChangedSourceFailsClosedWithoutRetiringLegacyData(string phase)
    {
        var legacy=Path.Combine(root,"AccountHub");Directory.CreateDirectory(legacy);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(legacy,"keys")),b=>b.SetApplicationName("AccountHub"));
        _=protection.CreateProtector("test").Protect("initialize");
        var database=Path.Combine(legacy,"account-hub.db");
        var source=new NotificationStore(new(){DatabasePath=database},protection,TimeProvider.System);
        var user=Guid.NewGuid();source.Preferences(user,[new("*","*","in-app",false)]);
        UsePublishedHubSchema(database);
        Assert.Throws<InvalidDataException>(()=>NotificationsMigration.Initialize(root,point=>{
            if(point==phase)
            {
                using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());
                db.Open();
                using var cmd=db.CreateCommand();
                cmd.CommandText="UPDATE nh_preferences SET json=$json WHERE user_id=$user";
                cmd.Parameters.AddWithValue("$json",Contract.Serialize(new Preference[] { new("*","*","in-app",true) }));
                cmd.Parameters.AddWithValue("$user",user);
                Assert.Equal(1,cmd.ExecuteNonQuery());
            }
        }));
        Assert.Throws<InvalidDataException>(()=>NotificationsMigration.Initialize(root));
        Assert.False(File.Exists(Path.Combine(root,"Notifications","storage-v1.complete")));
        Assert.True(new NotificationStore(new(){DatabasePath=database},protection,TimeProvider.System).Ready);
        Assert.True(source.Preferences(user).Single().Enabled);
    }
    [Theory]
    [InlineData("UPDATE nh_settings SET json='invalid-ciphertext'")]
    [InlineData("UPDATE nh_schema SET version=99")]
    [InlineData("DROP TABLE nh_schema")]
    [InlineData("DROP TABLE nh_push_subscriptions")]
    [InlineData("DELETE FROM nh_schema")]
    [InlineData("INSERT INTO nh_schema VALUES(2)")]
    [InlineData(null)]
    public void InvalidOrNonPublishedHubSourceIsNotCutOverOrRetired(string? corruption)
    {
        var legacy=Path.Combine(root,"AccountHub");Directory.CreateDirectory(legacy);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(legacy,"keys")),b=>b.SetApplicationName("AccountHub"));
        _=protection.CreateProtector("test").Protect("initialize");
        var database=Path.Combine(legacy,"account-hub.db");
        var source=new NotificationStore(new(){DatabasePath=database},protection,TimeProvider.System);
        source.SaveSettings(new(0,[]));
        if(corruption is not null)
        {
            UsePublishedHubSchema(database);
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database}.ToString());
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=corruption;cmd.ExecuteNonQuery();
        }
        Assert.ThrowsAny<Exception>(()=>NotificationsMigration.Initialize(root));
        Assert.False(File.Exists(Path.Combine(root,"Notifications","notifications.db")));
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database}.ToString())){
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='nh_inbox'";Assert.Equal(1L,cmd.ExecuteScalar());
            cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='nh_moved'";Assert.Equal(0L,cmd.ExecuteScalar());
        }
    }
    [Fact] public void CompletedStartupRemovesInterruptedCleanupWithoutReadingLegacyStorage()
    {
        var storage=Create();_=Open(storage);
        File.WriteAllText(Path.Combine(storage.DirectoryPath,"migration.intent"),"fresh");
        File.WriteAllText(Path.Combine(storage.DirectoryPath,"notifications.migrating.db"),"abandoned staging");
        File.WriteAllText(Path.Combine(storage.DirectoryPath,"storage-owner.txt"),"own");
        Directory.CreateDirectory(Path.Combine(root,"AccountHub"));File.WriteAllText(Path.Combine(root,"AccountHub","account-hub.db"),"unreadable legacy database");
        Assert.Equal(storage.Database,Create().Database);
        foreach(var name in new[]{"migration.intent","notifications.migrating.db","storage-owner.txt"})
            Assert.False(File.Exists(Path.Combine(storage.DirectoryPath,name)));
    }
    internal static void UsePublishedHubSchema(string database)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="ALTER TABLE nh_push_jobs DROP COLUMN error; ALTER TABLE nh_push_jobs DROP COLUMN state; DROP TABLE nh_viewed_expiry; UPDATE nh_schema SET version=1";
        cmd.ExecuteNonQuery();
    }
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
}
