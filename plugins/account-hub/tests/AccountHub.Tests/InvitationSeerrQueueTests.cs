using System.Text.Json;
using AccountHub.Core;
using AccountHub.Core.Data;
using AccountHub.Core.Seerr;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AccountHub.Tests;

public sealed class InvitationSeerrQueueTests
{
    private sealed class Directory(Guid actor, Guid user) : IInvitationDirectory, ISeerrDirectory
    {
        public bool Administrator = true;
        public InvitationNativeUser? Find(Guid id) => id == actor ? new(actor, true, Administrator) : id == user ? new(user, true, false) : null;
        SeerrNativeUser? ISeerrDirectory.Find(Guid id) => id == actor ? new(actor, "administrator", Administrator, false) : id == user ? new(user, "invitee", false, false) : null;
    }
    private sealed class Remote(Guid user) : ISeerrUpstream, ISeerrSession
    {
        public bool Offline = true;
        public int Imports;
        private SeerrAccount? account;
        private SeerrDesired desired = new(32, new(null, null), new(null, null));
        public SeerrCapabilities Capabilities => new("reviewed-fixture", "fixture", 32, new(null, null), new(null, null), "fixture");
        public Task<ISeerrSession> OpenAsync(CancellationToken ct) => Offline ? throw new IOException("Offline") : Task.FromResult<ISeerrSession>(this);
        public Task<SeerrAccount?> FindNativeAsync(Guid id, CancellationToken ct) => Task.FromResult(id == user ? account : null);
        public Task<SeerrAccount?> FindAsync(int id, CancellationToken ct) => Task.FromResult(account?.Id == id ? account : null);
        public Task ImportAsync(Guid id, CancellationToken ct) { Assert.Equal(user, id); Imports++; account = new(8, user, 32, "immutable-created-at"); return Task.CompletedTask; }
        public Task<SeerrDesired> ReadDesiredAsync(int id, CancellationToken ct) => Task.FromResult(desired);
        public Task ApplyAsync(int id, Guid native, string created, SeerrDesired value, CancellationToken ct) { desired = value; return Task.CompletedTask; }
        public Task DeleteAsync(int id, Guid native, string created, CancellationToken ct) => throw new InvalidOperationException("Invitation work cannot delete");
        public Task<JsonElement> RequestsAsync(int id, int skip, int limit, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class Events : ISeerrEvents { public Task PublishAsync(SeerrJobEvent entry, CancellationToken ct) => Task.CompletedTask; }
    private static async Task Seed(StoreFixture fixture, Guid id, Guid actor, Guid user, string desired, string state = "pending")
    {
        await using var connection = new SqliteConnection("Pooling=False;Data Source=" + fixture.Paths.Database); await connection.OpenAsync();
        using var command = connection.CreateCommand(); command.CommandText = "INSERT INTO invite_seerr_handoffs(Id,UserId,ActorId,DesiredJson,State,Attempts,Due) VALUES($id,$user,$actor,$desired,$state,0,0)";
        command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$user", user); command.Parameters.AddWithValue("$actor", actor); command.Parameters.AddWithValue("$desired", desired); command.Parameters.AddWithValue("$state", state);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task OfflineIntentWaitsThenTransfersOnceWithAdministratorAndExactPolicy()
    {
        await using var fixture = new StoreFixture(); await fixture.InitializeAsync();
        var actor = Guid.NewGuid(); var user = Guid.NewGuid(); var id = Guid.NewGuid(); var desired = new SeerrDesired(32, new(5, 7), new(10, 7));
        await Seed(fixture, id, actor, user, JsonSerializer.Serialize(desired));
        using var named = new SeerrStore(fixture.Paths); var remote = new Remote(user); var directory = new Directory(actor, user);
        var lifecycle = new SeerrLifecycle(named, remote, directory, new Events(), fixture.Clock);
        var queue = new InvitationSeerrQueue(fixture.Store, lifecycle, directory, fixture.Clock, new CommandGate(fixture.Store, fixture.Clock));
        await queue.TickAsync(default);
        Assert.Empty((await named.ReadAsync()).Jobs); Assert.Equal(0, remote.Imports);
        Assert.Equal("pending", (await fixture.Store.ReadAsync((db, ct) => db.InviteSeerrHandoffs.SingleAsync(ct))).State);
        fixture.Clock.Now += TimeSpan.FromHours(2); remote.Offline = false;
        await queue.TickAsync(default);
        var job = Assert.Single((await named.ReadAsync()).Jobs); Assert.Equal(id, job.Id); Assert.Equal(actor, job.ActorId); Assert.Equal(desired, job.Desired);
        await lifecycle.TickAsync(); await queue.TickAsync(default);
        Assert.Equal(1, remote.Imports); Assert.Equal("transferred", (await fixture.Store.ReadAsync((db, ct) => db.InviteSeerrHandoffs.SingleAsync(ct))).State);
    }

    [Fact]
    public async Task UnknownTransferIsBlockedWithoutCreatingAnotherJobAndCannotBeReauthorized()
    {
        await using var fixture = new StoreFixture(); await fixture.InitializeAsync();
        var actor = Guid.NewGuid(); var user = Guid.NewGuid(); var id = Guid.NewGuid();
        await Seed(fixture, id, actor, user, "{}", "dispatching");
        using var named = new SeerrStore(fixture.Paths); var remote = new Remote(user); var directory = new Directory(actor, user);
        var queue = new InvitationSeerrQueue(fixture.Store, new(named, remote, directory, new Events(), fixture.Clock), directory, fixture.Clock, new CommandGate(fixture.Store, fixture.Clock));
        await queue.TickAsync(default);
        Assert.Equal("handoff_reconciliation_required", (await fixture.Store.ReadAsync((db, ct) => db.InviteSeerrHandoffs.SingleAsync(ct))).Error);
        await Assert.ThrowsAsync<HubException>(() => queue.ReauthorizeAsync(actor, Guid.NewGuid(), 0, id, _ => Task.CompletedTask, default));
        Assert.Empty((await named.ReadAsync()).Jobs); Assert.Equal(0, remote.Imports);
    }
}
