using AccountHub.Api;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.Loader;
using System.Text.Json;
using Xunit;

namespace Jellyfin.Plugin.PrivateSyncPlay.Tests;

public sealed class HubOutboxTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "psp-hub-" + Guid.NewGuid().ToString("N"));
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private HubOutbox Store() { SQLitePCL.Batteries_V2.Init();return new(Path.Combine(_directory, "integration.db")); }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    private sealed class Clock(DateTimeOffset current) : TimeProvider
    {
        public DateTimeOffset Current = current;
        public TimeSpan? LastDelay;
        public override DateTimeOffset GetUtcNow() => Current;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            LastDelay = dueTime;
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }
    }

    [Fact] public async Task IdleOutboxWakesForNewCommittedWorkButNotADuplicate()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(_now.ToUnixTimeSeconds());
        var clock = new Clock(now);
        var checkAt = now.AddMinutes(1);
        var store = Store();
        var delivered = Guid.NewGuid();
        store.Enqueue(delivered, "audit", "{}", now, TimeSpan.FromDays(1));
        Assert.True(store.Complete(Assert.Single(store.Claim(now)), "accepted", now));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var wait = store.WaitForWorkAsync(checkAt, clock, stop.Token);
        Assert.Equal(TimeSpan.FromMinutes(1), clock.LastDelay);
        store.Enqueue(delivered, "audit", "{}", now, TimeSpan.FromDays(1));
        Assert.False(wait.IsCompleted);
        var added = Guid.NewGuid();
        store.Enqueue(added, "audit", "{}", now, TimeSpan.FromDays(1));
        await wait;
        Assert.Equal(added + ":audit", Assert.Single(Store().Claim(now)).Id);
    }

    [Theory]
    [InlineData("lease", 30)]
    [InlineData("retry", 10)]
    [InlineData("expiry", 3)]
    public async Task ReopenedOutboxWaitsForTheEarliestPersistedDeadline(string reason, int seconds)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(_now.ToUnixTimeSeconds());
        var clock = new Clock(now);
        var store = Store();
        store.Enqueue(Guid.NewGuid(), "audit", "{}", now, reason == "expiry" ? TimeSpan.FromSeconds(3) : TimeSpan.FromDays(1));
        var claim = Assert.Single(store.Claim(now));
        if (reason == "retry") Assert.True(store.Complete(claim, "unavailable", now));
        var reopened = Store();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var wait = reopened.WaitForWorkAsync(now.AddMinutes(1), clock, stop.Token);
        Assert.False(wait.IsCompleted);
        Assert.Equal(TimeSpan.FromSeconds(seconds), clock.LastDelay);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        clock.Current = now.AddSeconds(seconds);
        await reopened.WaitForWorkAsync(now.AddMinutes(1), clock, default);
        var due = reopened.Claim(clock.Current);
        if (reason == "expiry") Assert.Empty(due);
        else Assert.Equal(claim.Id, Assert.Single(due).Id);
    }
    [Fact] public void EmptyEventIdentityIsRejectedBeforeCreatingStorage()
    {
        Assert.Throws<InvalidDataException>(()=>Store().Enqueue(Guid.Empty,"audit","{}",_now,TimeSpan.FromDays(1)));
        Assert.False(File.Exists(Path.Combine(_directory,"integration.db")));
    }
    [Fact] public void DuplicateIdentityCannotSilentlyDiscardAChangedPayload()
    {
        var store=Store();var id=Guid.NewGuid();store.Enqueue(id,"audit","{\"value\":1}",_now,TimeSpan.FromDays(1));
        Assert.Throws<InvalidDataException>(()=>store.Enqueue(id,"audit","{\"value\":2}",_now,TimeSpan.FromDays(1)));
        var saved=Assert.Single(Store().Claim(_now));Assert.Equal("{\"value\":1}",saved.Payload);Assert.Equal(0,saved.Attempts);
    }
    [Fact] public void MatchingRetryAtCapacityDoesNotConsumeQuotaOrExtendOriginalExpiry()
    {
        var store=Store();var id=Guid.NewGuid();store.Enqueue(id,"audit","{}",_now,TimeSpan.FromDays(1));
        var original=Assert.Single(store.Claim(_now));Assert.True(store.Complete(original,"accepted",_now));
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+Path.Combine(_directory,"integration.db"));db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM n WHERE x<9999) INSERT INTO events(id,event_id,kind,payload,created,expires,next_attempt,status,terminal) SELECT printf('quota-%d:audit',x),printf('event-%d',x),'audit','{}',$now,$now+86400,$now,'delivered',$now FROM n";
        cmd.Parameters.AddWithValue("$now",_now.ToUnixTimeSeconds());cmd.ExecuteNonQuery();
        store.Enqueue(id,"audit","{}",_now.AddMinutes(1),TimeSpan.FromDays(30));
        Assert.Throws<IOException>(()=>store.Enqueue(Guid.NewGuid(),"audit","{}",_now,TimeSpan.FromDays(1)));
        cmd.CommandText="SELECT expires FROM events WHERE id=$id";cmd.Parameters.AddWithValue("$id",original.Id);Assert.Equal(_now.AddDays(1).ToUnixTimeSeconds(),cmd.ExecuteScalar());
        Assert.Equal(10000,store.Counts()["delivered"]);Assert.Empty(store.Claim(_now));
    }
    [Fact] public void AggregateQuotaUsesUtf8BytesAndIncludesTheIncomingPayload()
    {
        var store=Store();store.Counts();const long limit=32L*1024*1024;
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+Path.Combine(_directory,"integration.db"));db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO events(id,event_id,kind,payload,created,expires,next_attempt) VALUES('quota:audit','quota','audit',json_object('note',replace(hex(zeroblob($count)),'00','é')),$now,$now+86400,$now)";
        cmd.Parameters.AddWithValue("$count",(limit-12)/2);cmd.Parameters.AddWithValue("$now",_now.ToUnixTimeSeconds());cmd.ExecuteNonQuery();
        Assert.Throws<IOException>(()=>store.Enqueue(Guid.NewGuid(),"audit","{}",_now,TimeSpan.FromDays(1)));
        cmd.CommandText="SELECT sum(length(CAST(payload AS BLOB))) FROM events";Assert.Equal(limit-1,cmd.ExecuteScalar());Assert.Equal(1,store.Counts()["pending"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void ExpiredWorkerCannotOverwriteNewClaimOrAcknowledgment(bool newerCompleted)
    {
        var store = Store(); store.Enqueue(Guid.NewGuid(), "audit", "{}", _now, TimeSpan.FromDays(1));
        var stale = Assert.Single(store.Claim(_now));
        var current = Assert.Single(Store().Claim(_now.AddSeconds(31)));
        if (newerCompleted) Store().Complete(current, "accepted", _now.AddSeconds(32));
        Assert.False(store.Complete(stale, "rejected", _now.AddSeconds(33)));
        Assert.Equal(1, store.Counts()[newerCompleted ? "delivered" : "delivering"]);
        if (!newerCompleted) Store().Complete(current, "accepted", _now.AddSeconds(34));
        Assert.Equal(1, store.Counts()["delivered"]);
        Assert.False(store.Counts().ContainsKey("dead_letter"));
    }
    [Fact] public void ExpiredCompletionCannotAcknowledgeEvenBeforeReclaim()
    {
        var store = Store(); store.Enqueue(Guid.NewGuid(), "audit", "{}", _now, TimeSpan.FromDays(1));
        var stale = Assert.Single(store.Claim(_now));
        Assert.False(store.Complete(stale, "accepted", _now.AddSeconds(31)));
        Assert.False(store.Counts().ContainsKey("delivered"));
        Assert.Single(Store().Claim(_now.AddSeconds(31)));
    }
    [Theory] [InlineData(1)] [InlineData(2)]
    public void MissingEstablishedEventTableFailsClosedWithoutRecreatingIt(int version)
    {
        var store = Store(); store.Enqueue(Guid.NewGuid(), "audit", "{}", _now, TimeSpan.FromDays(1));
        using var db = new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source=" + Path.Combine(_directory, "integration.db")); db.Open();
        using var cmd = db.CreateCommand(); cmd.CommandText = "DROP TABLE events; PRAGMA user_version=" + version; cmd.ExecuteNonQuery();
        Assert.Throws<InvalidDataException>(() => Store().Counts());
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='events'";
        Assert.Equal(0L, cmd.ExecuteScalar());
        cmd.CommandText = "PRAGMA user_version"; Assert.Equal((long)version, cmd.ExecuteScalar());
    }
    [Fact] public void RetryIdsAndIndependentAcknowledgmentsSurviveRestartAndExpiredLeasesRecover()
    {
        var store = Store();var id = Guid.NewGuid();
        store.Enqueue(id, "notification", "{}", _now, TimeSpan.FromMinutes(2));store.Enqueue(id, "audit", "{}", _now, TimeSpan.FromDays(30));
        var rows = store.Claim(_now);Assert.Equal(2, rows.Length);Assert.Empty(Store().Claim(_now.AddSeconds(10)));
        var recovered = Store().Claim(_now.AddSeconds(31));Assert.Equal(rows.Select(r => r.Id), recovered.Select(r => r.Id));
        var notice = recovered.Single(r => r.Kind == "notification");store.Complete(notice, "duplicate", _now.AddSeconds(31));
        var audit = recovered.Single(r => r.Kind == "audit");store.Complete(audit, "unavailable", _now.AddSeconds(31));
        Assert.Single(store.Claim(_now.AddMinutes(1)));Assert.Equal(1, store.Counts()["delivered"]);
    }
    [Fact] public void StaleNotificationsAreNotReplayedButAuditRemainsPendingAndTerminalRowsPrune()
    {
        var store = Store();var id = Guid.NewGuid();store.Enqueue(id, "notification", "{}", _now, TimeSpan.FromSeconds(120));store.Enqueue(id, "audit", "{}", _now, TimeSpan.FromDays(30));
        var rows = store.Claim(_now.AddMinutes(3));Assert.Single(rows);Assert.Equal("audit", rows[0].Kind);Assert.Equal(1, store.Counts()["local_fallback"]);
        store.Complete(rows[0], "accepted", _now.AddMinutes(3));store.Claim(_now.AddDays(31));Assert.Empty(store.Counts());
    }
    [Fact] public void UnknownStoreSchemaAndOversizedEventsFailClosed()
    {
        var store = Store();Assert.Throws<InvalidDataException>(() => store.Enqueue(Guid.NewGuid(), "audit", new string('x', 65537), _now, TimeSpan.FromDays(1)));
        store.Counts();using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source=" + Path.Combine(_directory, "integration.db")))
        { db.Open();using var command = db.CreateCommand();command.CommandText = "PRAGMA user_version=999";command.ExecuteNonQuery(); }
        Assert.Throws<InvalidDataException>(() => store.Counts());
    }
    [Fact] public void VersionOneMigrationKeepsPendingEvents()
    {
        var store = Store();var id = Guid.NewGuid();store.Enqueue(id, "audit", "{}", _now, TimeSpan.FromDays(30));
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source=" + Path.Combine(_directory, "integration.db")))
        {
            db.Open();using var command = db.CreateCommand();command.CommandText = "ALTER TABLE events DROP COLUMN last_error; PRAGMA user_version=1";command.ExecuteNonQuery();
        }
        var row = Assert.Single(Store().Claim(_now));Assert.Equal(id + ":audit", row.Id);
        store.Complete(row, "accepted", _now);Assert.Equal(1, store.Counts()["delivered"]);
    }
    [Fact] public void UnversionedExistingEventsAreNotAdoptedAsAFreshStore()
    {
        var store=Store();var id=Guid.NewGuid();store.Enqueue(id,"audit","{}",_now,TimeSpan.FromDays(30));
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+Path.Combine(_directory,"integration.db"));db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA user_version=0";cmd.ExecuteNonQuery();
        Assert.Throws<InvalidDataException>(()=>Store().Counts());
        cmd.CommandText="PRAGMA user_version";Assert.Equal(0L,cmd.ExecuteScalar());
        cmd.CommandText="SELECT id FROM events";Assert.Equal(id+":audit",cmd.ExecuteScalar());
    }
    [Theory] [InlineData(1,"lease")] [InlineData(2,"last_error")] [InlineData(2,"attempts")]
    public void IncompleteEstablishedShapeFailsWithoutVersionAdvanceOrHistoryLoss(int version,string column)
    {
        var store=Store();var id=Guid.NewGuid();store.Enqueue(id,"audit","{}",_now,TimeSpan.FromDays(30));
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+Path.Combine(_directory,"integration.db"));db.Open();using var cmd=db.CreateCommand();
        cmd.CommandText=$"ALTER TABLE events DROP COLUMN {column}; PRAGMA user_version={version}";cmd.ExecuteNonQuery();
        Assert.Throws<InvalidDataException>(()=>Store().Counts());
        cmd.CommandText="PRAGMA user_version";Assert.Equal((long)version,cmd.ExecuteScalar());
        cmd.CommandText="SELECT id FROM events";Assert.Equal(id+":audit",cmd.ExecuteScalar());
    }
    [Fact] public async Task FrameworkOnlyKeyedClientWorksAcrossSeparateAssemblyContextsAndWithAbsentHost()
    {
        var context = new AssemblyLoadContext("hub-client-test", isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(typeof(AccountHubClient).Assembly.Location);
            var type = assembly.GetType(typeof(AccountHubClient).FullName!)!;
            using var absent = new ServiceCollection().BuildServiceProvider();
            var client = Activator.CreateInstance(type, absent)!;Assert.False((bool)type.GetProperty("IsAvailable")!.GetValue(client)!);
            var services = new ServiceCollection();var requests = new List<string>();
            services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>("AccountHub.Api.1", (_, _) => (json, _) =>
            { requests.Add(json);return Task.FromResult("{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"status\":\"duplicate\"}}"); });
            using var host = services.BuildServiceProvider();client = Activator.CreateInstance(type, host)!;
            var result = await (Task<JsonElement?>)type.GetMethod("InvokeAsync", [typeof(string), typeof(JsonElement), typeof(CancellationToken)])!.Invoke(client, ["audit.publish", JsonSerializer.SerializeToElement(new { eventId = Guid.NewGuid() }), CancellationToken.None])!;
            Assert.Equal("duplicate", result!.Value.GetProperty("data").GetProperty("status").GetString());
            Assert.Equal("1", JsonDocument.Parse(requests.Single()).RootElement.GetProperty("apiVersion").GetString());
        }
        finally { context.Unload(); }
    }
}
