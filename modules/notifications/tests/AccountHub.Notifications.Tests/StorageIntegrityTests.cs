using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AccountHub.Notifications.Tests;

public sealed class StorageIntegrityTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"opencode","notification-integrity-"+Guid.NewGuid().ToString("N"));
    [Fact] public async Task HubAuditRemainsAvailableWithoutResolvingTheInbox()
    {
        var owner = new FakeHost();
        var attempts = 0;
        NotificationService Offline() { attempts++; throw new InvalidOperationException(); }
        Task<string> Send(string operation, object payload) => NotificationService.DispatchHubAsync(
            AccountHub.Api.Contract.Serialize(new { apiVersion = "1", operation, requestId = Guid.NewGuid(), payload }),
            default, owner, Offline);
        var audit = new AccountHub.Api.AuditEvent(1, Guid.NewGuid(), "private-syncplay", "syncplay.policy.changed", "success", DateTimeOffset.UtcNow);
        Fixture.Ok(await Send("audit.publish", audit));
        Fixture.Ok(await Send("audit.publish", audit));
        Fixture.Ok(await Send("audit.publish", audit with { EventId = Guid.NewGuid(), Source = "unknown" }), false);
        Assert.Single(owner.Audit);
        Assert.Equal(0, attempts);
        Fixture.Ok(await Send("notifications.publish", new { }), false);
        Assert.Equal(1, attempts);
    }
    [Fact] public async Task DeduplicationSurvivesRestartWithoutASecondMessageArchive()
    {
        var fixture = new Fixture();
        var entry = fixture.Event();
        await fixture.Publish(entry);
        Assert.Equal(0, fixture.Host.LinkReads);
        var store = new NotificationStore(fixture.Options, fixture.Protection, fixture.Clock);
        using var db = new SqliteConnection("Pooling=False;Data Source=" + fixture.Options.DatabasePath);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM nh_event_content";
        Assert.Equal(0L, command.ExecuteScalar());
        using var blocker = db.BeginTransaction(deferred: false);
        Assert.Equal("duplicate", store.TryDuplicate(entry, Fixture.Hash(entry))?.Status);
        Assert.Throws<NotificationException>(() => store.TryDuplicate(entry, "different"));
        Assert.Single(store.Inbox(fixture.Host.Alice, 0, 25, null, false));
    }
    [Fact] public async Task HealthTracksMissingAndRestoredOriginalStorageWithoutCreatingReplacement()
    {
        Directory.CreateDirectory(root);var path=Path.Combine(root,"notifications.db");var saved=Path.Combine(root,"original.db");
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root,"keys")));var options=new NotificationOptions{DatabasePath=path};
        var store=new NotificationStore(options,protection,TimeProvider.System);var service=new NotificationService(store,new FakeHost(),options);
        async Task<bool> Health(){var reply=await service.DispatchAsync(AccountHub.Api.Contract.Serialize(new{apiVersion="1",operation="health",requestId=Guid.NewGuid(),payload=new{}}),default);using var json=System.Text.Json.JsonDocument.Parse(reply);return json.RootElement.GetProperty("data").GetProperty("ready").GetBoolean();}
        Assert.True(await Health());SqliteConnection.ClearAllPools();File.Move(path,saved);
        Assert.False(await Health());Assert.False(File.Exists(path));
        File.Move(saved,path);Assert.True(await Health());
        using var db=new SqliteConnection("Pooling=False;Data Source="+path);db.Open();using var cmd=db.CreateCommand();cmd.CommandText="DROP TABLE nh_inbox";cmd.ExecuteNonQuery();
        Assert.False(await Health());cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE name='nh_inbox'";Assert.Equal(0L,cmd.ExecuteScalar());
    }
    [Theory]
    [InlineData("nh_schema")] [InlineData("nh_events")] [InlineData("nh_event_content")]
    [InlineData("nh_logical")] [InlineData("nh_inbox")] [InlineData("nh_deliveries")]
    [InlineData("nh_preferences")] [InlineData("nh_settings")] [InlineData("nh_tokens")]
    [InlineData("nh_receipts")] [InlineData("nh_push_settings")] [InlineData("nh_push_subscriptions")]
    [InlineData("nh_push_jobs")] [InlineData("nh_suppressed")]
    public void EstablishedMissingTableIsNeverRecreated(string table)
    {
        Directory.CreateDirectory(root);var path=Path.Combine(root,"notifications.db");
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root,"keys")));
        NotificationStore Open()=>new(new(){DatabasePath=path},protection,TimeProvider.System);
        Assert.True(Open().Ready);
        using var db=new SqliteConnection("Pooling=False;Data Source="+path);db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText=$"DROP TABLE {table}";cmd.ExecuteNonQuery();
        var reopened=Open();Assert.False(reopened.Ready);
        Assert.Throws<NotificationException>(()=>reopened.Claim());
        cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$name";cmd.Parameters.AddWithValue("$name",table);
        Assert.Equal(0L,cmd.ExecuteScalar());
    }
    [Theory] [InlineData("DELETE FROM nh_schema")] [InlineData("INSERT INTO nh_schema VALUES(2)")]
    public void DamagedSchemaSingletonIsNotSeededOrCollapsed(string damage)
    {
        Directory.CreateDirectory(root);var path=Path.Combine(root,"notifications.db");
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root,"keys")));
        NotificationStore Open()=>new(new(){DatabasePath=path},protection,TimeProvider.System);
        Assert.True(Open().Ready);
        using var db=new SqliteConnection("Pooling=False;Data Source="+path);db.Open();using var cmd=db.CreateCommand();cmd.CommandText=damage;cmd.ExecuteNonQuery();
        Assert.False(Open().Ready);cmd.CommandText="SELECT count(*) FROM nh_schema";Assert.Equal(damage.StartsWith("DELETE",StringComparison.Ordinal)?0L:2L,cmd.ExecuteScalar());
    }
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
}
