using System.Text;
using System.Text.Json;
using AccountHub.Core;
using AccountHub.Core.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AccountHub.Tests;

public sealed class InviteOnboardingTests
{
    private sealed class Native : IInviteNativeProvisioner
    {
        public Task ValidatePolicyAsync(string json, CancellationToken ct) { _ = AccountHub.Api.ManagedPolicy.Apply(new MediaBrowser.Model.Users.UserPolicy(), JsonSerializer.Deserialize<JsonElement>(json)); return Task.CompletedTask; }
        public int Creates;
        public string? Fail;
        public Func<Task>? BeforePolicy;
        public readonly HashSet<Guid> Disabled = [];
        public readonly HashSet<Guid> Passwords = [];
        public readonly HashSet<Guid> Enabled = [];
        public Task CreateDisabledAsync(Guid id, string name, CancellationToken ct)
        {
            Interlocked.Increment(ref Creates); Disabled.Add(id);
            if (Fail == "create") throw new IOException("lost response after native commit");
            return Task.CompletedTask;
        }
        public Task SetChosenPasswordAsync(Guid id, string password, CancellationToken ct)
        {
            Assert.Contains(id, Disabled); Assert.NotEmpty(password); Passwords.Add(id);
            if (Fail == "password") throw new IOException("lost response after password commit");
            return Task.CompletedTask;
        }
        public async Task ApplyPolicyAsync(Guid id, string policy, string? group, CancellationToken ct)
        {
            Assert.Contains(id, Disabled); Assert.Contains(id, Passwords);
            if (BeforePolicy is not null) await BeforePolicy();
            if (Fail == "policy") throw new IOException("policy failed");
        }
        public Task EnableAsync(Guid id, CancellationToken ct)
        {
            Assert.Contains(id, Passwords); Enabled.Add(id);
            if (Fail == "enable") throw new IOException("lost response after enable commit");
            return Task.CompletedTask;
        }
        public Task<bool> IsReadyAsync(Guid id, CancellationToken ct) => Task.FromResult(Enabled.Contains(id));
        public Task<bool> IsIncompleteAsync(Guid id, string username, CancellationToken ct) => Task.FromResult(Disabled.Contains(id) && !Enabled.Contains(id));
    }
    private static InviteOnboardingService Service(HubStore store, Native native) => new(store, new CommandGate(store, TimeProvider.System), TimeProvider.System, native);
    private static Task Allow(CancellationToken _) => Task.CompletedTask;
    [Fact]
    public async Task DashboardPagingLocatesAnInvitationWithinItsOwnDisjointList()
    {
        await using var f = new StoreFixture();
        await f.InitializeAsync();
        var clock = f.Clock;
        var service = new InviteOnboardingService(f.Store, new CommandGate(f.Store, clock), clock, new Native());
        var actor = Guid.NewGuid();
        long revision = 0;
        async Task<Guid> Create() => (await service.CreateAsync(actor, Guid.NewGuid(), revision++, new(), Allow)).GetProperty("id").GetGuid();
        async Task Change(Guid id, string action) => await service.ChangeAsync(actor, Guid.NewGuid(), revision++, id, action, Allow);
        var archived = await Create(); await Change(archived, "archive");
        var denied = await Create(); await Change(denied, "deny");
        var pending = await Create();
        var earlier = await Create(); await Change(earlier, "approve");
        var later = await Create(); await Change(later, "approve");
        var expired = await Create();
        await f.ExecuteSqlAsync($"UPDATE onboarding_invites SET ExpiresAt=0 WHERE lower(Id)='{expired:D}'");
        var first = new[] { earlier, later }.Order().First();
        var second = first == earlier ? later : earlier;
        foreach (var (scope, id, offset, total) in new[]
        {
            ("current", second, 1, 2), ("archived", archived, 0, 1), ("pending", pending, 0, 1), ("closed", denied, -1, 2)
        })
        {
            var page = JsonSerializer.SerializeToElement(await service.ListAsync(0, 1, scope: "current", focus: id));
            Assert.Equal(scope, page.GetProperty("scope").GetString());
            Assert.Equal(total, page.GetProperty("total").GetInt32());
            Assert.Equal(id, page.GetProperty("focused").GetGuid());
            Assert.Equal(id, page.GetProperty("items")[0].GetProperty("Id").GetGuid());
            if (offset >= 0) Assert.Equal(offset, page.GetProperty("skip").GetInt32());
        }
    }

    [Fact]
    public async Task ArchiveRetentionStartsAtArchiveAndPreservesUnresolvedEffects()
    {
        await using var f = new StoreFixture();
        await f.InitializeAsync();
        var clock = f.Clock;
        var native = new Native { Fail = "create" };
        var service = new InviteOnboardingService(f.Store, new CommandGate(f.Store, clock), clock, native);
        var actor = Guid.NewGuid();
        long revision = 0;
        async Task<Guid> Create() => (await service.CreateAsync(actor, Guid.NewGuid(), revision++, new(), Allow)).GetProperty("id").GetGuid();
        async Task Archive(Guid id) => await service.ChangeAsync(actor, Guid.NewGuid(), revision++, id, "archive", Allow);
        var clean = await Create();
        var uncertain = await Create();
        await service.ChangeAsync(actor, Guid.NewGuid(), revision++, uncertain, "approve", Allow);
        var issued = await Reveal(f.Store, service, uncertain);
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(issued, Guid.NewGuid(), "uncertain-user", "synthetic-password"));
        var pending = await Create();
        clock.Now = clock.Now.AddDays(100);
        await Archive(clean);
        await Archive(uncertain);
        await service.PruneArchivedAsync(default);
        Assert.Equal(3, await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.CountAsync(ct)));
        clock.Now = clock.Now.AddDays(91);
        await service.PruneArchivedAsync(default);
        var remaining = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.Select(i => i.Id).ToListAsync(ct));
        Assert.Equal(2, remaining.Count);
        Assert.Contains(uncertain, remaining);
        Assert.Contains(pending, remaining);
        Assert.Equal(1, await f.Store.ReadAsync((db, ct) => db.InviteProvisioning.CountAsync(ct)));
    }

    [Fact]
    public async Task NotificationDecisionCannotApproveEditedDetailsOrRevealTheLinkTwice()
    {
        await using var f = new StoreFixture();
        await f.InitializeAsync();
        var clock = f.Clock;
        var service = new InviteOnboardingService(f.Store, new CommandGate(f.Store, clock), clock, new Native());
        var actor = Guid.NewGuid(); var requester = Guid.NewGuid();
        var id = (await service.CreateAsync(requester, Guid.NewGuid(), 0, new(), Allow)).GetProperty("id").GetGuid();
        async Task<string> Snapshot() => InviteOnboardingService.ApprovalSnapshot(
            await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct)));
        var stale = await Snapshot();
        await service.EditAsync(actor, Guid.NewGuid(), 1, id, new("Edited", 1, clock.Now.AddHours(1).ToUnixTimeMilliseconds()), Allow);
        var rejection = await Assert.ThrowsAsync<HubException>(() =>
            service.ChangeAsync(actor, Guid.NewGuid(), 2, id, "approve", Allow, approvalSnapshot: stale));
        Assert.Equal("revision_changed", rejection.Code);
        var current = await Snapshot();
        var command = Guid.NewGuid();
        var approved = await service.ChangeAsync(actor, command, 2, id, "approve", Allow, approvalSnapshot: current);
        Assert.Null(approved.Token);
        Assert.True(approved.Result.GetProperty("linkInNotifications").GetBoolean());
        Assert.Null((await service.ChangeAsync(actor, command, 2, id, "approve", Allow, approvalSnapshot: current)).Token);
        var notice = Assert.Single(await service.PendingInboxLinksAsync(default));
        Assert.Equal(requester, notice.RecipientUserId);
        Assert.False(await service.CanRevealLinkAsync(actor, notice.Id, default));
        await Assert.ThrowsAsync<HubException>(() => service.RevealLinkAsync(actor, notice.Id, Allow, default));
        Assert.True(await service.CanRevealLinkAsync(requester, notice.Id, default));
        async Task<string?> View()
        {
            try { return await service.RevealLinkAsync(requester, notice.Id, Allow, default); }
            catch (HubException e) when (e.Code == "invite_link_unavailable") { return null; }
        }
        var attempts = await Task.WhenAll(View(), View());
        var raw = Assert.Single(attempts.OfType<string>());
        Assert.NotEmpty(raw);
        Assert.DoesNotContain(raw, approved.Result.GetRawText());
        Assert.False(await service.CanRevealLinkAsync(requester, notice.Id, default));
        using var reopened = f.Reopen(); await reopened.InitializeAsync();
        var restarted = new InviteOnboardingService(reopened, new CommandGate(reopened, clock), clock, new Native());
        await Assert.ThrowsAsync<HubException>(() => restarted.RevealLinkAsync(requester, notice.Id, Allow, default));
        var saved = await f.Store.ReadAsync((db, ct) => db.InviteSecretDeliveries.SingleAsync(ct));
        Assert.Equal("viewed", saved.State); Assert.Null(saved.Ciphertext);
        await Assert.ThrowsAsync<HubException>(() =>
            service.ChangeAsync(actor, Guid.NewGuid(), 3, id, "deny", Allow, approvalSnapshot: current));
    }
    [Fact]
    public async Task ReenableIssuesOneNewCredentialPreservesApprovalAndNeverRepeatsUncertainNativeEffects()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native { Fail = "create" };
        var service = Service(f.Store, native); var invite = await Issue(f.Store, service, 2); var claim = Guid.NewGuid();
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, claim, "uncertain-user", "synthetic-password"));
        var before = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        var reservation = await f.Store.ReadAsync((db, ct) => db.InviteProvisioning.AsNoTracking().SingleAsync(ct));
        var actor = Guid.NewGuid();
        async Task<long> Revision() => await f.Store.ReadAsync((db, ct) => db.State.Select(x => x.Revision).SingleAsync(ct));
        await service.ChangeAsync(actor, Guid.NewGuid(), await Revision(), invite.Id, "revoke", Allow);
        service = Service(f.Store, native); var command = Guid.NewGuid(); var revision = await Revision(); var authorizations = 0;
        Task Authorize(CancellationToken _) { authorizations++; return Task.CompletedTask; }
        var enabled = await service.ChangeAsync(actor, command, revision, invite.Id, "enable", Authorize);
        var replay = await service.ChangeAsync(actor, command, revision, invite.Id, "enable", Authorize);
        Assert.Equal(1, authorizations); Assert.Null(enabled.Token); Assert.Null(replay.Token);
        var replacement = await Reveal(f.Store, service, invite.Id);
        Assert.NotEqual(invite.Raw, replacement);
        Assert.Equal(enabled.Result.GetRawText(), replay.Result.GetRawText());
        Assert.False(JsonSerializer.SerializeToElement(await service.LookupAsync(invite.Raw)).GetProperty("valid").GetBoolean());
        Assert.True(JsonSerializer.SerializeToElement(await service.LookupAsync(replacement)).GetProperty("valid").GetBoolean());
        var after = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        Assert.Equal("active", after.Status); Assert.Equal(before.ApprovedBy, after.ApprovedBy);
        Assert.Equal(before.PolicyJson, after.PolicyJson); Assert.Equal(before.ProfileJson, after.ProfileJson);
        Assert.Equal(before.ExpiresAt, after.ExpiresAt); Assert.Equal(before.MaxUses, after.MaxUses); Assert.Equal(before.ReservedUses, after.ReservedUses);
        Assert.Equal(JsonSerializer.Serialize(reservation), JsonSerializer.Serialize(await f.Store.ReadAsync((db, ct) => db.InviteProvisioning.AsNoTracking().SingleAsync(ct))));
        Assert.Equal(1, native.Creates); Assert.Empty(native.Enabled);
    }
    [Fact]
    public async Task EnablingUnapprovedDisabledInvitationReturnsToSeparateApprovalWithoutCredential()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f.Store, native); var actor = Guid.NewGuid();
        var revision = await f.Store.ReadAsync((db, ct) => db.State.Select(x => x.Revision).SingleAsync(ct));
        var created = await service.CreateAsync(actor, Guid.NewGuid(), revision, new InviteRequest(), Allow); var id = created.GetProperty("id").GetGuid();
        await service.ChangeAsync(actor, Guid.NewGuid(), revision + 1, id, "revoke", Allow);
        var enabled = await service.ChangeAsync(actor, Guid.NewGuid(), revision + 2, id, "enable", Allow);
        Assert.Null(enabled.Token); Assert.Equal("pending_approval", enabled.Result.GetProperty("status").GetString());
        var row = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        Assert.Null(row.ApprovedBy); Assert.Null(row.TokenHash); Assert.Equal(0, native.Creates);
    }
    [Theory]
    [InlineData("active")]
    [InlineData("archived")]
    [InlineData("expired")]
    [InlineData("completed")]
    [InlineData("denied")]
    public async Task UnsafeReenableRejectsWithoutChangingDisabledHistory(string scenario)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f.Store, native);
        var invite = await Issue(f.Store, service);
        if (scenario != "active") await f.ExecuteSqlAsync("UPDATE onboarding_invites SET Status='revoked', TokenHash=NULL");
        if (scenario == "archived") await f.ExecuteSqlAsync("UPDATE onboarding_invites SET Status='archived'");
        if (scenario == "expired") await f.ExecuteSqlAsync("UPDATE onboarding_invites SET ExpiresAt=0");
        if (scenario == "completed") await f.ExecuteSqlAsync("UPDATE onboarding_invites SET CompletedUses=MaxUses, ReservedUses=MaxUses");
        var before = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        var revision = await f.Store.ReadAsync((db, ct) => db.State.Select(x => x.Revision).SingleAsync(ct));
        Task Authorize(CancellationToken _) => scenario == "denied" ? throw new HubException("forbidden", "Denied") : Task.CompletedTask;
        await Assert.ThrowsAsync<HubException>(() => service.ChangeAsync(Guid.NewGuid(), Guid.NewGuid(), revision, invite.Id, "enable", Authorize));
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct))));
        Assert.Equal(0, native.Creates);
    }
    [Fact]
    public async Task EditRetainsReservationsAndTemplateAndReplaysOnlyIdenticalIntent()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native { Fail = "create" }; var service = Service(f.Store, native);
        var invite = await Issue(f.Store, service, 3);
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, Guid.NewGuid(), "reserved-user", "synthetic-password"));
        var before = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        var revision = await f.Store.ReadAsync((db, ct) => db.State.Select(x => x.Revision).SingleAsync(ct));
        var actor = Guid.NewGuid(); var command = Guid.NewGuid(); var proofs = 0;
        Task Authorize(CancellationToken _) { proofs++; return Task.CompletedTask; }
        var edit = new InviteEditRequest("Updated note", 2, before.ExpiresAt - 60000);
        var first = await service.EditAsync(actor, command, revision, invite.Id, edit, Authorize);
        var replay = await service.EditAsync(actor, command, revision, invite.Id, edit, Authorize);
        Assert.Equal(first.GetRawText(), replay.GetRawText()); Assert.Equal(1, proofs);
        var conflict = await Assert.ThrowsAsync<HubException>(() => service.EditAsync(actor, command, revision, invite.Id, edit with { Note = "Changed replay" }, Authorize));
        Assert.Equal("command_conflict", conflict.Code);
        var after = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        Assert.Equal(before.PolicyJson, after.PolicyJson); Assert.Equal(before.ProfileJson, after.ProfileJson);
        Assert.Equal(before.TokenHash, after.TokenHash); Assert.Equal(before.ReservedUses, after.ReservedUses);
        Assert.Equal(2, after.MaxUses); Assert.Equal("Updated note", after.Note);
        Assert.Equal(1, await f.Store.ReadAsync((db, ct) => db.InviteProvisioning.CountAsync(ct)));
        Assert.Equal(1, native.Creates);
    }

    [Theory]
    [InlineData("authorization")]
    [InlineData("reserved-floor")]
    [InlineData("use-expansion")]
    [InlineData("expiry-expansion")]
    [InlineData("minimum-expiry")]
    [InlineData("maximum-expiry")]
    [InlineData("future-profile")]
    [InlineData("missing-profile")]
    [InlineData("malformed-profile")]
    public async Task EditRejectsUnsafeChangesWithoutChangingInvitation(string scenario)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var service = Service(f.Store, new Native()); var invite = await Issue(f.Store, service, 3);
        var profileJson = scenario switch
        {
            "future-profile" => "{\"Version\":99,\"Profile\":null}",
            "missing-profile" => "{\"Version\":1,\"Profile\":null}",
            "malformed-profile" => "{",
            _ => JsonSerializer.Serialize(new InvitationSnapshot(1, new InvitationProfile(Guid.NewGuid(), "Saved template", null, MaxUses: 5, MaxExpiryMinutes: 10080)))
        };
        await f.ExecuteSqlAsync("UPDATE onboarding_invites SET ReservedUses=2, ProfileJson='" + profileJson.Replace("'", "''", StringComparison.Ordinal) + "'");
        var before = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        var revision = await f.Store.ReadAsync((db, ct) => db.State.Select(x => x.Revision).SingleAsync(ct));
        var edit = new InviteEditRequest("Draft", scenario == "reserved-floor" ? 1 : scenario == "use-expansion" ? 4 : 3,
            scenario == "minimum-expiry" ? before.CreatedAt + 60000 : scenario == "maximum-expiry" ? before.CreatedAt + 43201L * 60000 : before.ExpiresAt + (scenario == "expiry-expansion" ? 60000 : -60000));
        Task Authorize(CancellationToken _) => scenario == "authorization" ? throw new HubException("forbidden", "Denied") : Task.CompletedTask;
        await Assert.ThrowsAsync<HubException>(() => service.EditAsync(Guid.NewGuid(), Guid.NewGuid(), revision, invite.Id, edit, Authorize));
        var after = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
        Assert.Equal(revision, await f.Store.ReadAsync((db, ct) => db.State.Select(x => x.Revision).SingleAsync(ct)));
    }

    [Fact]
    public async Task ArchiveRevokesTokenButRetainsUncertainClaimsHistoryAndReplayReceipt()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native { Fail = "create" }; var service = Service(f.Store, native);
        var invite = await Issue(f.Store, service); var claim = Guid.NewGuid();
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, claim, "uncertain-user", "synthetic-password"));
        var reservation = await f.Store.ReadAsync((db, ct) => db.InviteProvisioning.AsNoTracking().SingleAsync(ct));
        var revision = await f.Store.ReadAsync((db, ct) => db.State.Select(x => x.Revision).SingleAsync(ct));
        var actor = Guid.NewGuid(); var command = Guid.NewGuid();
        await Assert.ThrowsAsync<HubException>(() => service.ChangeAsync(actor, command, revision, invite.Id, "archive", _ => throw new HubException("forbidden", "Denied")));
        var archived = await service.ChangeAsync(actor, command, revision, invite.Id, "archive", Allow);
        var replay = await service.ChangeAsync(actor, command, revision, invite.Id, "archive", _ => throw new InvalidOperationException("Replay must not reauthorize"));
        Assert.Equal(archived.Result.GetRawText(), replay.Result.GetRawText());
        var row = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        Assert.Equal("archived", row.Status); Assert.Null(row.TokenHash); Assert.Equal(1, row.ReservedUses);
        var unchanged = await f.Store.ReadAsync((db, ct) => db.InviteProvisioning.AsNoTracking().SingleAsync(ct));
        Assert.Equal(JsonSerializer.Serialize(reservation), JsonSerializer.Serialize(unchanged));
        Assert.Empty(JsonSerializer.SerializeToElement(await service.ListAsync(0, 100)).GetProperty("items").EnumerateArray());
        Assert.Single(JsonSerializer.SerializeToElement(await service.ListAsync(0, 100, includeArchived: true)).GetProperty("items").EnumerateArray());
        Assert.False(JsonSerializer.SerializeToElement(await service.LookupAsync(invite.Raw)).GetProperty("valid").GetBoolean());
        Assert.NotNull(await service.DetailAsync(invite.Id));
        await service.RedeemAsync(invite.Raw, claim, "uncertain-user", "synthetic-password");
        Assert.Equal(1, native.Creates); Assert.Empty(native.Enabled);
    }
    private static async Task<(Guid Id, string Raw)> Issue(HubStore store, InviteOnboardingService service, int uses = 1, string policyJson = "{}")
    {
        var actor = Guid.NewGuid();
        var revision = await store.ReadAsync((db, ct) => db.State.Select(x => x.Revision).SingleAsync(ct));
        var created = await service.CreateAsync(actor, Guid.NewGuid(), revision, new InviteRequest(MaxUses: uses, PolicyJson: policyJson), Allow);
        var id = created.GetProperty("id").GetGuid();
        var approved = await service.ChangeAsync(actor, Guid.NewGuid(), revision + 1, id, "approve", Allow);
        Assert.Null(approved.Token);
        return (id, await Reveal(store, service, id));
    }
    private static async Task<string> Reveal(HubStore store, InviteOnboardingService service, Guid invite)
    {
        var delivery = await store.ReadAsync((db, ct) => db.InviteSecretDeliveries.SingleAsync(d =>
            d.InviteId == invite && d.State == "inbox_pending", ct));
        return await service.RevealLinkAsync(delivery.RecipientUserId!.Value, delivery.Id, Allow, default);
    }
    private static async Task<(Guid Id, string Raw)> SeedPublishedDiscordCapsule(StoreFixture fixture, InviteOnboardingService service)
    {
        // A shipped build could have queued a Discord capsule before upgrading.
        var invite = await Issue(fixture.Store, service);
        var options = new DbContextOptionsBuilder<AccountHubDbContext>().UseSqlite("Pooling=False;Data Source=" + fixture.Paths.Database).Options;
        await using var db = new AccountHubDbContext(options);
        var privateDelivery = await db.InviteSecretDeliveries.SingleAsync(d => d.InviteId == invite.Id);
        db.InviteSecretDeliveries.Remove(privateDelivery);
        db.InviteSecretDeliveries.Add(new InviteSecretDelivery
        {
            Id = Guid.NewGuid(), InviteId = invite.Id, Destination = "123456789012345678",
            ExpiresAt = fixture.Clock.Now.AddMinutes(5).ToUnixTimeMilliseconds(),
            Ciphertext = fixture.Store.Protection.CreateProtector("AccountHub.InviteDelivery.v1").Protect(invite.Raw)
        });
        await db.SaveChangesAsync();
        return invite;
    }
    [Theory]
    [InlineData("{\"MaxParentalRating\":17}")]
    [InlineData("{\"$policyVersion\":99,\"EnableRemoteAccess\":false}")]
    public async Task HistoricalUnknownOrFuturePolicyIsRejectedBeforeReservationOrNativeEffects(string policyJson)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f.Store, native);
        var invite = await Issue(f.Store, service, policyJson: policyJson);
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, Guid.NewGuid(), "synthetic-user", "synthetic-password"));
        Assert.Equal(0, native.Creates); Assert.Empty(native.Enabled);
        Assert.Equal(0, await f.Store.ReadAsync((db, ct) => db.InviteProvisioning.CountAsync(ct)));
        var row = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.AsNoTracking().SingleAsync(ct));
        Assert.Equal(0, row.ReservedUses); Assert.Equal(policyJson, row.PolicyJson); Assert.Equal("active", row.Status);
    }
    [Theory] [InlineData(true)] [InlineData(false)] [InlineData(null)]
    public async Task DiscordInvitationDeliveryClaimsBeforeSendingErasesSecretAndNeverReplays(bool? delivered)
    {
        await using var f=new StoreFixture();await f.InitializeAsync();var service=new InviteOnboardingService(f.Store,new CommandGate(f.Store,f.Clock),f.Clock,new Native());
        var invite=await SeedPublishedDiscordCapsule(f,service);var before=await f.Store.ReadAsync((db,ct)=>db.InviteSecretDeliveries.AsNoTracking().SingleAsync(ct));
        Assert.Equal("queued",before.State);Assert.NotNull(before.Ciphertext);Assert.DoesNotContain(invite.Raw,before.Ciphertext);var calls=0;
        await service.DeliverWithOutcomeAsync(async (destination,raw,ct)=>{
            calls++;Assert.Equal("123456789012345678",destination);Assert.Equal(invite.Raw,raw);
            var claimed=await f.Store.ReadAsync((db,token)=>db.InviteSecretDeliveries.AsNoTracking().SingleAsync(token));
            Assert.Equal("sending",claimed.State);Assert.NotNull(claimed.Ciphertext);return delivered;
        });
        var after=await f.Store.ReadAsync((db,ct)=>db.InviteSecretDeliveries.AsNoTracking().SingleAsync(ct));
        Assert.Equal(delivered switch { true=>"delivered",false=>"failed",null=>"uncertain" },after.State);Assert.Null(after.Ciphertext);
        using var reopened=f.Reopen();await reopened.InitializeAsync();var restarted=new InviteOnboardingService(reopened,new CommandGate(reopened,f.Clock),f.Clock,new Native());
        await restarted.DeliverPendingAsync((_,_,_)=>{calls++;return Task.FromResult(true);});Assert.Equal(1,calls);
    }
    [Fact]
    public async Task IdleInboxWaitWakesWithADurableCapsuleAndThenReturnsToWaiting()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var service = new InviteOnboardingService(f.Store, new CommandGate(f.Store, f.Clock), f.Clock, new Native());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var idle = service.WaitForInboxLinkChangeAsync(null, deadline.Token);
        Assert.False(idle.IsCompleted);
        var actor = Guid.NewGuid();
        var id = (await service.CreateAsync(actor, Guid.NewGuid(), 0, new(), Allow)).GetProperty("id").GetGuid();
        await service.ChangeAsync(actor, Guid.NewGuid(), 1, id, "approve", Allow);
        await idle;
        var notice = Assert.Single(await service.PendingInboxLinksAsync(deadline.Token));
        await service.MarkInboxLinkPublishedAsync(notice.Id, deadline.Token);
        var state = await f.Store.ReadAsync((db, ct) => db.InviteSecretDeliveries.Select(row => row.State).SingleAsync(ct));
        Assert.Equal("inbox_available", state);
        var waiting = service.WaitForInboxLinkChangeAsync(null, deadline.Token);
        Assert.False(waiting.IsCompleted);
        deadline.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task ExpiredUnopenedInboxLinkCannotBeViewedAndItsCapsuleIsErased()
    {
        await using var fixture = new StoreFixture(); await fixture.InitializeAsync();
        var clock = fixture.Clock;
        var service = new InviteOnboardingService(fixture.Store, new CommandGate(fixture.Store, clock), clock, new Native());
        var creator = Guid.NewGuid();
        var id = (await service.CreateAsync(creator, Guid.NewGuid(), 0, new(ExpiresInMinutes: 15), Allow)).GetProperty("id").GetGuid();
        await service.ChangeAsync(Guid.NewGuid(), Guid.NewGuid(), 1, id, "approve", Allow);
        var notice = Assert.Single(await service.PendingInboxLinksAsync(default));
        await service.MarkInboxLinkPublishedAsync(notice.Id, default);
        clock.Now = clock.Now.AddMinutes(15);
        Assert.False(await service.CanRevealLinkAsync(creator, notice.Id, default));
        await Assert.ThrowsAsync<HubException>(() => service.RevealLinkAsync(creator, notice.Id, Allow, default));
        Assert.Null(await service.ExpireInboxLinksAsync(default));
        var expired = await fixture.Store.ReadAsync((db, ct) => db.InviteSecretDeliveries.SingleAsync(ct));
        Assert.Equal("expired", expired.State); Assert.Null(expired.Ciphertext);
    }

    [Fact] public async Task DiscordInvitationExpiryAndRevocationEraseQueuedSecretsWithoutSending()
    {
        await using var f=new StoreFixture();await f.InitializeAsync();var service=new InviteOnboardingService(f.Store,new CommandGate(f.Store,f.Clock),f.Clock,new Native());
        var first=await SeedPublishedDiscordCapsule(f,service);f.Clock.Now=f.Clock.Now.AddMinutes(6);var calls=0;
        await service.DeliverPendingAsync((_,_,_)=>{calls++;return Task.FromResult(true);});
        var expired=await f.Store.ReadAsync((db,ct)=>db.InviteSecretDeliveries.AsNoTracking().SingleAsync(x=>x.InviteId==first.Id,ct));Assert.Equal("expired",expired.State);Assert.Null(expired.Ciphertext);
        var second=await SeedPublishedDiscordCapsule(f,service);var revision=await f.Store.ReadAsync((db,ct)=>db.State.Select(x=>x.Revision).SingleAsync(ct));
        await service.ChangeAsync(Guid.NewGuid(),Guid.NewGuid(),revision,second.Id,"revoke",Allow);
        await service.DeliverPendingAsync((_,_,_)=>{calls++;return Task.FromResult(true);});
        var revoked=await f.Store.ReadAsync((db,ct)=>db.InviteSecretDeliveries.AsNoTracking().SingleAsync(x=>x.InviteId==second.Id,ct));Assert.Equal("invalidated",revoked.State);Assert.Null(revoked.Ciphertext);Assert.Equal(0,calls);
    }
    [Fact] public async Task InterruptedClaimIsNotAutomaticallyResentAfterRestart()
    {
        await using var f=new StoreFixture();await f.InitializeAsync();var service=new InviteOnboardingService(f.Store,new CommandGate(f.Store,f.Clock),f.Clock,new Native());
        await SeedPublishedDiscordCapsule(f,service);await f.ExecuteSqlAsync("UPDATE invite_secret_deliveries SET State='sending'");
        using var reopened=f.Reopen();await reopened.InitializeAsync();var restarted=new InviteOnboardingService(reopened,new CommandGate(reopened,f.Clock),f.Clock,new Native());var calls=0;
        await restarted.DeliverPendingAsync((_,_,_)=>{calls++;return Task.FromResult(true);});Assert.Equal(0,calls);
        f.Clock.Now=f.Clock.Now.AddMinutes(6);await restarted.DeliverPendingAsync((_,_,_)=>{calls++;return Task.FromResult(true);});
        var row=await reopened.ReadAsync((db,ct)=>db.InviteSecretDeliveries.AsNoTracking().SingleAsync(ct));Assert.Equal("uncertain",row.State);Assert.Null(row.Ciphertext);Assert.Equal(0,calls);
    }
    [Fact] public async Task CancellationDuringDiscordSendErasesCapsuleAndPreservesUncertainty()
    {
        await using var f=new StoreFixture();await f.InitializeAsync();var service=new InviteOnboardingService(f.Store,new CommandGate(f.Store,f.Clock),f.Clock,new Native());await SeedPublishedDiscordCapsule(f,service);
        using var cancel=new CancellationTokenSource();var calls=0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.DeliverPendingAsync((_,_,_)=>{calls++;cancel.Cancel();return Task.FromCanceled<bool>(cancel.Token);},cancel.Token));
        var row=await f.Store.ReadAsync((db,ct)=>db.InviteSecretDeliveries.AsNoTracking().SingleAsync(ct));Assert.Equal("uncertain",row.State);Assert.Null(row.Ciphertext);
        await service.DeliverPendingAsync((_,_,_)=>{calls++;return Task.FromResult(true);});Assert.Equal(1,calls);
    }
    [Theory]
    [InlineData("..")]
    [InlineData("bad/name")]
    [InlineData("<invalid>")]
    [InlineData("bad\nname")]
    public async Task InvalidUsernameIsRejectedBeforeReservationOrNativeEffectsAndSuccessfulSignupDefersAuthenticationToNativeLogin(string username)
    {
        await using var f=new StoreFixture();await f.InitializeAsync();var native=new Native();var service=Service(f.Store,native);var invite=await Issue(f.Store,service);var claim=Guid.NewGuid();
        var error=await Assert.ThrowsAsync<HubException>(()=>service.RedeemAsync(invite.Raw,claim,username,"chosen-password"));Assert.Equal("invalid_username",error.Code);Assert.Equal(0,native.Creates);
        Assert.Equal(0,await f.Store.ReadAsync((db,ct)=>db.OnboardingInvites.Select(value=>value.ReservedUses).SingleAsync(ct)));
        var result=JsonSerializer.Serialize(await service.RedeemAsync(invite.Raw,claim,"valid-user","chosen-password"));Assert.Contains("Continue to Jellyfin sign-in",result);Assert.DoesNotContain("2FA",result);Assert.DoesNotContain("chosen-password",result);
    }
    [Fact]
    public async Task MigrationAndConcurrentSingleSlotAreDurable()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native(); var service = Service(f.Store, native); var invite = await Issue(f.Store, service);
        var tasks = Enumerable.Range(0, 12).Select(async i =>
        {
            try { await service.RedeemAsync(invite.Raw, Guid.NewGuid(), "user" + i, "chosen-only"); return true; }
            catch (HubException) { return false; }
        });
        Assert.Single(await Task.WhenAll(tasks), x => x); Assert.Equal(1, native.Creates);
        using var reopened = f.Reopen(); await reopened.InitializeAsync();
        var row = await reopened.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct));
        Assert.Equal(1, row.ReservedUses); Assert.Equal(1, row.CompletedUses); Assert.Equal("redeemed", row.Status);
        Assert.True((await reopened.VerifyAuditAsync()).Valid);
    }
    [Fact]
    public async Task MultiUseDoesNotOverbookAndHashesHaveNoReadback()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native(); var service = Service(f.Store, native); var invite = await Issue(f.Store, service, 3);
        for (var i = 0; i < 3; i++) await service.RedeemAsync(invite.Raw, Guid.NewGuid(), "user" + i, "do-not-store-me");
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, Guid.NewGuid(), "fourth", "do-not-store-me"));
        Assert.Equal(3, native.Creates);
        var projections = JsonSerializer.Serialize(await service.ListAsync(0, 100)) + JsonSerializer.Serialize(await service.DetailAsync(invite.Id));
        Assert.DoesNotContain(invite.Raw, projections); Assert.DoesNotContain("TokenHash", projections);
        var commandAndAudit = await f.Store.ReadAsync(async (db, ct) => string.Join("", await db.Commands.Select(x => x.ResultJson).ToArrayAsync(ct)) + string.Join("", await db.Audit.Select(x => x.EventJson).ToArrayAsync(ct)));
        Assert.DoesNotContain(invite.Raw, commandAndAudit); Assert.DoesNotContain("do-not-store-me", commandAndAudit);
    }
    [Theory]
    [InlineData("create")]
    [InlineData("password")]
    [InlineData("policy")]
    [InlineData("enable")]
    public async Task FaultAndRestartNeverRecreatesOrReleasesReservation(string fail)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native { Fail = fail }; var service = Service(f.Store, native); var invite = await Issue(f.Store, service); var claim = Guid.NewGuid();
        var error = await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, claim, "alice", "private-password")); Assert.Equal("remediation_pending", error.Code);
        using var reopened = f.Reopen(); await reopened.InitializeAsync();
        var restarted = Service(reopened, native);
        await restarted.RedeemAsync(invite.Raw, claim, "alice", "private-password");
        await Assert.ThrowsAsync<HubException>(() => restarted.RedeemAsync(invite.Raw, Guid.NewGuid(), "bob", "private-password"));
        Assert.Equal(1, native.Creates);
        var row = await reopened.ReadAsync((db, ct) => db.InviteProvisioning.SingleAsync(ct));
        await restarted.ReconcileAsync(row.Id);
        var final = await reopened.ReadAsync((db, ct) => db.InviteProvisioning.SingleAsync(ct));
        Assert.Equal(fail == "enable" ? "completed" : row.State, final.State);
        Assert.DoesNotContain("private-password", JsonSerializer.Serialize(final));
    }
    [Fact]
    public async Task RotationRevocationAndCommandRetriesNeverDiscloseStoredSecrets()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native(); var service = Service(f.Store, native); var invite = await Issue(f.Store, service);
        var actor = Guid.NewGuid(); var command = Guid.NewGuid();
        var rotated = await service.ChangeAsync(actor, command, 2, invite.Id, "resend", Allow);
        Assert.Null(rotated.Token);
        var replacement = await Reveal(f.Store, service, invite.Id);
        var retry = await service.ChangeAsync(actor, command, 2, invite.Id, "resend", _ => throw new Exception("must not consume proof twice"));
        Assert.Null(retry.Token);
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, Guid.NewGuid(), "alice", "chosen"));
        await service.ChangeAsync(actor, Guid.NewGuid(), 3, invite.Id, "revoke", Allow);
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(replacement, Guid.NewGuid(), "alice", "chosen"));
        Assert.Equal(0, native.Creates);
    }
    [Fact]
    public async Task ReservedSlotLookupResumesOnlyMatchingClaimWithoutIdentityReadback()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native { Fail = "create" }; var service = Service(f.Store, native);
        var invite = await Issue(f.Store, service); var claim = Guid.NewGuid();
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, claim, "private-alice", "private-password"));
        using var reopened = f.Reopen(); await reopened.InitializeAsync();
        var restarted = Service(reopened, native);
        foreach (var other in new Guid?[] { null, Guid.Empty, Guid.NewGuid() })
        {
            var lookup = JsonSerializer.SerializeToElement(await restarted.LookupAsync(invite.Raw, claimId: other));
            Assert.False(lookup.GetProperty("valid").GetBoolean()); Assert.False(lookup.GetProperty("resumable").GetBoolean());
        }
        var matching = JsonSerializer.SerializeToElement(await restarted.LookupAsync(invite.Raw, claimId: claim));
        Assert.True(matching.GetProperty("valid").GetBoolean()); Assert.True(matching.GetProperty("resumable").GetBoolean());
        Assert.Equal(new[] { "expiresAt", "resumable", "valid" }, matching.EnumerateObject().Select(x => x.Name).Order().ToArray());
        native.Fail = null;
        await restarted.ResumeAsync(invite.Raw, claim, "private-alice", "private-password");
        var completed = JsonSerializer.SerializeToElement(await restarted.LookupAsync(invite.Raw, claimId: claim));
        Assert.False(completed.GetProperty("valid").GetBoolean()); Assert.False(completed.GetProperty("resumable").GetBoolean());
        Assert.Equal(1, native.Creates);
    }
    [Fact]
    public async Task ExplicitResumeRecoversAHostTerminatedDuringRecoveryWithoutRecreatingAccount()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native { Fail = "password" }; var service = Service(f.Store, native);
        var invite = await Issue(f.Store, service); var claim = Guid.NewGuid();
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, claim, "alice", "chosen-first"));
        await f.ExecuteSqlAsync("UPDATE invite_provisioning SET State = 'recovering'");
        using var reopened = f.Reopen(); await reopened.InitializeAsync(); native.Fail = null;
        var result = JsonSerializer.SerializeToElement(await Service(reopened, native).ResumeAsync(invite.Raw, claim, "alice", "freshly-chosen"));
        Assert.Equal("completed", result.GetProperty("status").GetString()); Assert.Equal(1, native.Creates);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommittedRevocationPreventsFinalEnableDuringRedemptionAndResume(bool resume)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native(); var service = Service(f.Store, native); var invite = await Issue(f.Store, service); var claim = Guid.NewGuid();
        if (resume)
        {
            native.Fail = "password";
            await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(invite.Raw, claim, "alice", "chosen")); native.Fail = null;
        }
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        native.BeforePolicy = async () => { reached.SetResult(); await release.Task; };
        var effect = resume ? service.ResumeAsync(invite.Raw, claim, "alice", "chosen") : service.RedeemAsync(invite.Raw, claim, "alice", "chosen");
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await service.ChangeAsync(Guid.NewGuid(), Guid.NewGuid(), 2, invite.Id, "revoke", Allow);
        }
        finally { release.TrySetResult(); }
        var result = JsonSerializer.SerializeToElement(await effect);
        Assert.Equal("remediation_pending", result.GetProperty("status").GetString()); Assert.Empty(native.Enabled);
        var row = await f.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct));
        Assert.Equal("revoked", row.Status); Assert.Equal(0, row.CompletedUses); Assert.Equal(1, native.Creates);
    }
    [Fact]
    public async Task ApprovalRequiredAndValidationAreEnforced()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var service = Service(f.Store, new Native());
        await Assert.ThrowsAsync<HubException>(() => service.CreateAsync(Guid.NewGuid(), Guid.NewGuid(), 0, new InviteRequest(MaxUses: 101), Allow));
        await Assert.ThrowsAsync<HubException>(() => service.LookupAsync("query-secret"));
        var created = await service.CreateAsync(Guid.NewGuid(), Guid.NewGuid(), 0, new InviteRequest(), Allow);
        await Assert.ThrowsAsync<HubException>(() => service.ChangeAsync(Guid.NewGuid(), Guid.NewGuid(), 1, created.GetProperty("id").GetGuid(), "resend", Allow));
    }
}
