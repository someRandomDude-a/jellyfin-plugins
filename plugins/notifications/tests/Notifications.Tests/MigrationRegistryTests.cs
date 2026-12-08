using AccountHub.Api;
using AccountHub.Notifications;
using Jellyfin.Plugin.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Notifications.Tests;

public sealed class MigrationRegistryTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"opencode","notification-registry-migration-"+Guid.NewGuid().ToString("N"));
    private readonly Guid user=Guid.NewGuid();
    private string Source=>Path.Combine(root,"AccountHub","account-hub.db");
    private NotificationStore Seed()
    {
        var legacy=Path.GetDirectoryName(Source)!;Directory.CreateDirectory(legacy);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(legacy,"keys")),b=>b.SetApplicationName("AccountHub"));
        _=protection.CreateProtector("owned-fixture").Protect("initialize fixture keys");
        var store=new NotificationStore(new(){DatabasePath=Source},protection,TimeProvider.System);
        store.RegisterTypes(new("deletion-queue","1",[new("proposal.updated","Proposal","A proposal changes","explicit-users",new(),[])]){Grouping=new("groupId","Proposal","groupLabel")});
        store.SaveNotificationLayout(new("deletion-queue","proposal.updated",1,new(){Canvas=new(180,[new("title","title",0,0,100,50,FontFamily:"serif")])}));
        store.SaveNotificationDefaults(new("deletion-queue","proposal.updated",2,new(false,false,"low")));
        store.SaveNotificationGrouping(new("deletion-queue",3,false));
        store.SetGroupingPreference(user,new("deletion-queue",false));
        StorageTests.UsePublishedHubSchema(Source);
        Sql(Source,"CREATE TABLE unrelated_hub(value INTEGER); INSERT INTO unrelated_hub VALUES(123)");
        return store;
    }
    private static object? Sql(string path,string sql)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;return cmd.ExecuteScalar();
    }
    private NotificationStore Open()
    {
        var path=NotificationsMigration.Initialize(root);var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root,"Notifications","keys")),b=>b.SetApplicationName("Notifications"));
        return new(new(){DatabasePath=path,RequireExistingDatabase=true},protection,TimeProvider.System);
    }
    private void AssertPreserved(NotificationStore store)
    {
        Assert.True(store.Ready);var catalog=Assert.Single(store.NotificationTypes());Assert.Equal(4,catalog.Revision);
        var type=Assert.Single(catalog.Types);Assert.Equal("serif",Assert.Single(type.Layout.Canvas!.Layers!).FontFamily);
        Assert.False(type.Defaults!.InApp);Assert.Equal("low",type.Defaults.Importance);Assert.False(catalog.Grouping!.DefaultEnabled);
        Assert.False(Assert.Single(store.GroupingPreferences(user)).Enabled);Assert.Empty(store.GroupingPreferences(Guid.NewGuid()));
    }
    [Theory][InlineData("complete")][InlineData("staged")][InlineData("cutover")][InlineData("retired")]
    public void OwnedRegistryOverridesAndGroupingSurviveCutoverAndRestart(string phase)
    {
        Seed();
        if(phase=="complete")NotificationsMigration.Initialize(root);
        else Assert.Throws<IOException>(()=>NotificationsMigration.Initialize(root,point=>{if(point==phase)throw new IOException("owned fixture interruption");}));
        AssertPreserved(Open());AssertPreserved(Open());Assert.Equal(123L,Sql(Source,"SELECT value FROM unrelated_hub"));
        Assert.Equal(0L,Sql(Source,"SELECT count(*) FROM sqlite_master WHERE name GLOB 'notification_*'"));Assert.Equal(1L,Sql(Source,"SELECT count(*) FROM nh_moved"));
    }
    [Theory]
    [InlineData("notification_registrations","staged")][InlineData("notification_layouts","staged")][InlineData("notification_defaults","staged")][InlineData("notification_grouping","staged")][InlineData("notification_grouping_preferences","staged")]
    [InlineData("notification_registrations","cutover")][InlineData("notification_layouts","cutover")][InlineData("notification_defaults","cutover")][InlineData("notification_grouping","cutover")][InlineData("notification_grouping_preferences","cutover")]
    public void ChangesToEveryOwnedRegistryTableBlockSourceRetirement(string table,string phase)
    {
        Seed();Assert.Throws<InvalidDataException>(()=>NotificationsMigration.Initialize(root,point=>{if(point==phase)Sql(Source,"DELETE FROM "+table);}));
        Assert.Equal(1L,Sql(Source,"SELECT count(*) FROM sqlite_master WHERE name='nh_inbox'"));Assert.Equal(0L,Sql(Source,"SELECT count(*) FROM sqlite_master WHERE name='nh_moved'"));
        Assert.False(File.Exists(Path.Combine(root,"Notifications","storage-v1.complete")));Assert.Equal(0L,Sql(Source,"SELECT count(*) FROM "+table));
    }
    [Theory]
    [InlineData("DROP TABLE notification_registrations")][InlineData("DROP TABLE notification_layouts")]
    [InlineData("ALTER TABLE notification_defaults ADD COLUMN future TEXT")][InlineData("CREATE TABLE notification_future(value TEXT)")]
    public void IncompleteOrUnknownSettingsNeverCutOver(string damage)
    {
        Seed();Sql(Source,damage);Assert.Throws<InvalidDataException>(()=>NotificationsMigration.Initialize(root));
        Assert.False(File.Exists(Path.Combine(root,"Notifications","notifications.db")));Assert.Equal(1L,Sql(Source,"SELECT count(*) FROM sqlite_master WHERE name='nh_inbox'"));
    }
    [Fact] public void NewUnknownOwnedTableDuringCutoverDoesNotEscapeFingerprintChecks()
    {
        Seed();Assert.Throws<InvalidDataException>(()=>NotificationsMigration.Initialize(root,point=>{if(point=="cutover")Sql(Source,"CREATE TABLE notification_future(value TEXT)");}));
        Assert.Equal(1L,Sql(Source,"SELECT count(*) FROM sqlite_master WHERE name='nh_inbox'"));Assert.False(File.Exists(Path.Combine(root,"Notifications","storage-v1.complete")));
    }
    [Fact] public void HistoricalLazyOptionalTablesNeedNotExist()
    {
        Seed();Sql(Source,"DROP TABLE notification_defaults; DROP TABLE notification_grouping; DROP TABLE notification_grouping_preferences");
        var store=Open();Assert.Single(store.NotificationTypes());Assert.Equal("serif",store.NotificationTypes()[0].Types[0].Layout.Canvas!.Layers![0].FontFamily);Assert.Empty(store.GroupingPreferences(user));
    }
    [Fact] public void PersonalGroupingWithoutRegistryIsAValidHistoricalLazyState()
    {
        Seed();Sql(Source,"DROP TABLE notification_registrations; DROP TABLE notification_layouts; DROP TABLE notification_defaults; DROP TABLE notification_grouping");
        var store=Open();Assert.Empty(store.NotificationTypes());Assert.False(Assert.Single(store.GroupingPreferences(user)).Enabled);
    }
    // Published migration-v1 fingerprint covers nh_* only. It cannot establish
    // what the registry contained when an older incomplete copy was made.
    private string PublishedCoreFingerprint()
    {
        var tables=new[]{"nh_schema","nh_events","nh_event_content","nh_logical","nh_inbox","nh_deliveries","nh_preferences","nh_settings","nh_tokens","nh_receipts","nh_push_settings","nh_push_subscriptions","nh_push_jobs","nh_suppressed"};
        using var db=new SqliteConnection("Pooling=False;Data Source="+Source);db.Open();using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var table in tables){hash.AppendData(Encoding.UTF8.GetBytes(table));using var cmd=db.CreateCommand();cmd.CommandText="SELECT * FROM "+table+" ORDER BY rowid";using var rows=cmd.ExecuteReader();while(rows.Read()){var values=new object[rows.FieldCount];rows.GetValues(values);hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(values));}}
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void PublishedIncompleteCutoverCannotSilentlyFinalizeOrMergeSettings(bool sourceAlreadyRetired)
    {
        Seed();var historicalHash=PublishedCoreFingerprint();var destination=Path.Combine(root,"Notifications","notifications.db");
        Assert.Throws<IOException>(()=>NotificationsMigration.Initialize(root,point=>{
            if(point!="cutover")return;
            Sql(destination,"DROP TABLE notification_registrations; DROP TABLE notification_layouts; DROP TABLE notification_defaults; DROP TABLE notification_grouping; DROP TABLE notification_grouping_preferences; UPDATE notifications_storage_migration SET hash='"+historicalHash+"'");
            if(sourceAlreadyRetired)Sql(Source,"DROP TABLE nh_schema; DROP TABLE nh_events; DROP TABLE nh_event_content; DROP TABLE nh_logical; DROP TABLE nh_inbox; DROP TABLE nh_deliveries; DROP TABLE nh_preferences; DROP TABLE nh_settings; DROP TABLE nh_tokens; DROP TABLE nh_receipts; DROP TABLE nh_push_settings; DROP TABLE nh_push_subscriptions; DROP TABLE nh_push_jobs; DROP TABLE nh_suppressed; CREATE TABLE nh_moved(id INTEGER PRIMARY KEY CHECK(id=1),hash TEXT NOT NULL); INSERT INTO nh_moved VALUES(1,'"+historicalHash+"')");
            throw new IOException("published incomplete copy fixture");
        }));
        var error=Assert.Throws<InvalidDataException>(()=>NotificationsMigration.Initialize(root));Assert.Contains("preserve both stopped databases and keys",error.Message);
        Assert.Equal(1L,Sql(Source,"SELECT count(*) FROM notification_layouts"));Assert.Equal(0L,Sql(destination,"SELECT count(*) FROM sqlite_master WHERE name='notification_layouts'"));
        Assert.Equal("copied",Sql(destination,"SELECT status FROM notifications_storage_migration"));Assert.False(File.Exists(Path.Combine(root,"Notifications","storage-v1.complete")));
    }
    [Fact] public void CompletedStorageDoesNotMergeStrandedSettingsFromAnotherHistory()
    {
        Seed();AssertPreserved(Open());
        Sql(Source,"CREATE TABLE notification_grouping_preferences(user_id TEXT PRIMARY KEY,json TEXT NOT NULL); INSERT INTO notification_grouping_preferences VALUES('stranded','[]')");
        AssertPreserved(Open());Assert.Equal("[]",Sql(Source,"SELECT json FROM notification_grouping_preferences WHERE user_id='stranded'"));
    }
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
}
