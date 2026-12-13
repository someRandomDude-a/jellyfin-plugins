using System.Text.Json;
using AccountHub.Core;
using AccountHub.Core.Seerr;
using Jellyfin.Plugin.UserManager.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AccountHub.Tests;

public sealed class ProfileInvitationTests
{
    private sealed class Directory : IInvitationDirectory
    {
        public readonly Dictionary<Guid, InvitationNativeUser> Users = [];
        public InvitationNativeUser? Find(Guid id) => Users.GetValueOrDefault(id);
    }
    private sealed class DiscordState : IInvitationDiscordState { public string Value = "ready"; public string State => Value; }
    private sealed class Native : IInviteNativeProvisioner
    {
        public Task ValidatePolicyAsync(string json, CancellationToken ct) { _ = AccountHub.Api.ManagedPolicy.Apply(new MediaBrowser.Model.Users.UserPolicy(), JsonSerializer.Deserialize<JsonElement>(json)); return Task.CompletedTask; }
        public int Creates, Enables;
        public Action? BeforeEnable;
        public Task CreateDisabledAsync(Guid id, string name, CancellationToken ct) { Creates++; return Task.CompletedTask; }
        public Task SetChosenPasswordAsync(Guid id, string password, CancellationToken ct) => Task.CompletedTask;
        public Task ApplyPolicyAsync(Guid id, string json, string? group, CancellationToken ct) { BeforeEnable?.Invoke(); return Task.CompletedTask; }
        public Task EnableAsync(Guid id, CancellationToken ct) { Enables++; return Task.CompletedTask; }
        public Task<bool> IsReadyAsync(Guid id, CancellationToken ct) => Task.FromResult(Enables > 0);
        public Task<bool> IsIncompleteAsync(Guid id, string name, CancellationToken ct) => Task.FromResult(Creates > 0 && Enables == 0);
    }
    private sealed class Setup : IAsyncDisposable
    {
        public readonly StoreFixture Fixture = new();
        public readonly Directory Directory = new();
        public readonly Guid Owner = Guid.NewGuid(), Admin = Guid.NewGuid(), User = Guid.NewGuid();
        public readonly InvitationProfile Profile = new(Guid.NewGuid(), "Standard", null, MaxUses: 3, MaxExpiryMinutes: 120, DefaultExpiryMinutes: 60);
        public InvitationPolicyService Policy = null!;
        public ProfileInvitationService Invites = null!;
        public InvitationPolicy Settings => new(DefaultAllowed: true, DefaultProfileId: Profile.Id, DefaultApproval: false) { Profiles = [Profile] };
        public async Task InitializeAsync(InvitationPolicy? settings = null)
        {
            await Fixture.InitializeAsync();
            Directory.Users[Owner] = new(Owner, true, true); Directory.Users[Admin] = new(Admin, true, true); Directory.Users[User] = new(User, true, false);
            var gate = new CommandGate(Fixture.Store, Fixture.Clock);
            var owners = new InvitationOwnerService(Fixture.Store, gate, Fixture.Clock);
            await owners.ClaimAsync(Owner, Guid.NewGuid(), 0, Allow);
            Policy = new(Fixture.Store, gate, owners, Directory, Fixture.Clock);
            Invites = new(Fixture.Store, gate, Policy, Fixture.Clock);
            await Policy.SaveAsync(Owner, Guid.NewGuid(), 1, settings ?? Settings, Allow);
        }
        public Task<long> Revision() => Fixture.Store.ReadAsync((db, ct) => db.State.Select(s => s.Revision).SingleAsync(ct));
        public async Task<InviteIssuance> Issue(Guid? actor = null, Guid? selected = null, int? uses = null)
            => await Invites.CreateAsync(actor ?? User, Guid.NewGuid(), await Revision(), selected, uses, null, "{}", null, "", Allow);
        public ValueTask DisposeAsync()
        {
            using var pooled = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Fixture.Paths.Database, Mode = SqliteOpenMode.ReadWrite, Cache = SqliteCacheMode.Shared, Pooling = true, DefaultTimeout = 10 }.ToString());
            SqliteConnection.ClearPool(pooled);
            return Fixture.DisposeAsync();
        }
    }
    private static Task Allow(CancellationToken _) => Task.CompletedTask;
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public async Task OrdinaryIssuanceUsesAssignedLimitsAndNeverReplaysCredential()
    {
        await using var s = new Setup(); await s.InitializeAsync();
        await Assert.ThrowsAsync<HubException>(() => s.Issue(selected: s.Profile.Id));
        await Assert.ThrowsAsync<HubException>(() => s.Issue(uses: 4));
        var command = Guid.NewGuid(); var revision = await s.Revision();
        var issued = await s.Invites.CreateAsync(s.User, command, revision, null, 2, 90, "{}", null, "", Allow);
        Assert.NotNull(issued.Token);
        var replay = await s.Invites.CreateAsync(s.User, command, revision, null, 2, 90, "{}", null, "", _ => throw new Exception("No second proof"));
        Assert.Null(replay.Token);
        var row = await s.Fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct));
        Assert.Equal("active", row.Status); Assert.Equal(2, row.MaxUses);
        Assert.Equal(s.Owner, InvitationAdmission.Snapshot(row.ProfileJson)!.Profile.AuthorizedBy);
        Assert.DoesNotContain(issued.Token!, await s.Fixture.Store.ReadAsync((db, ct) => db.Commands.Where(c => c.Operation == "invite.profile.created").Select(c => c.ResultJson).SingleAsync(ct)));
        await Assert.ThrowsAsync<HubException>(() => s.Invites.RequireOwnAsync(s.Admin, row.Id, default));
        s.Directory.Users[s.User] = new(s.User, false, false);
        await Assert.ThrowsAsync<HubException>(() => s.Issue());
    }

    [Fact]
    public async Task AdministratorPermissionOverrideIsOwnerOnlyEvenThroughWholeDocumentSave()
    {
        await using var s = new Setup(); await s.InitializeAsync();
        var settings = s.Settings with { Users = [new(s.Admin, false)] };
        var denied = await Assert.ThrowsAsync<HubException>(() => s.Policy.SaveAsync(s.Admin, Guid.NewGuid(), 2, settings, Allow));
        Assert.Equal("forbidden", denied.Code);
        await s.Policy.SaveAsync(s.Owner, Guid.NewGuid(), 2, settings, Allow);
        Assert.False((await s.Policy.EffectiveAsync(s.Admin))!.Allowed);
        await Assert.ThrowsAsync<HubException>(() => s.Policy.SaveAsync(s.Admin, Guid.NewGuid(), 3, s.Settings, Allow));
        await s.Policy.SaveAsync(s.Admin, Guid.NewGuid(), 3, settings with { DefaultAllowed = false }, Allow);
        Assert.True((await s.Policy.EffectiveAsync(s.Owner))!.Allowed);
        Assert.False((await s.Policy.EffectiveAsync(s.User))!.Allowed);
    }

    [Fact]
    public async Task MandatoryApprovalQueuesStableNotificationAndApprovesSeparately()
    {
        await using var s = new Setup(); await s.InitializeAsync(s.Settings with { MandatoryApproval = true, Profiles = [s.Profile with { Approval = false }] });
        var requested = await s.Issue(); Assert.Null(requested.Token);
        var row = await s.Fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct));
        Assert.Equal("pending_approval", row.Status); Assert.Null(row.TokenHash);
        Assert.Equal(60, row.UnstartedLifetimeMinutes);
        var reviewedRevision = await s.Revision();
        var snapshot = InviteOnboardingService.ApprovalSnapshot(row);
        s.Fixture.Clock.Now += TimeSpan.FromDays(2);
        // Unrelated policy writes do not change this already reviewed request.
        await s.Policy.SaveAsync(s.Owner, Guid.NewGuid(), reviewedRevision, s.Settings, Allow);
        await Assert.ThrowsAsync<IOException>(() => s.Invites.PublishApprovalAsync((_, _) => throw new IOException("Provider unavailable"), default));
        Assert.True(await s.Fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.Where(i => i.Id == row.Id).Select(i => i.ApprovalNoticePending).SingleAsync(ct)));
        Guid? notice = null; await s.Invites.PublishApprovalAsync((id, _) => { notice = id; return Task.CompletedTask; }, default);
        Assert.Equal(row.Id, notice);
        var onboarding = new InviteOnboardingService(s.Fixture.Store, new CommandGate(s.Fixture.Store, s.Fixture.Clock), s.Fixture.Clock, new Native());
        var approved = await onboarding.ChangeAsync(s.Admin, Guid.NewGuid(), reviewedRevision, row.Id, "approve", Allow, approvalSnapshot: snapshot);
        Assert.Null(approved.Token);
        Assert.Equal(s.User, Assert.Single(await onboarding.PendingInboxLinksAsync(default)).RecipientUserId);
        s.Fixture.Clock.Now += TimeSpan.FromDays(2);
        Assert.Null((await s.Fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct))).TokenHash);
        await Assert.ThrowsAsync<HubException>(() => onboarding.RevealOwnLinkAsync(s.Admin, row.Id, Allow, default));
        var token = await onboarding.RevealOwnLinkAsync(s.User, row.Id, Allow, default);
        var expires = s.Fixture.Clock.Now.AddHours(1).ToUnixTimeMilliseconds();
        Assert.Equal(expires, Json(await onboarding.LookupAsync(token)).GetProperty("expiresAt").GetInt64());
        s.Fixture.Clock.Now += TimeSpan.FromMinutes(15);
        await onboarding.ChangeAsync(s.User, Guid.NewGuid(), await s.Revision(), row.Id, "resend", Allow);
        var replacement = await onboarding.RevealOwnLinkAsync(s.User, row.Id, Allow, default);
        Assert.Equal(expires, Json(await onboarding.LookupAsync(replacement)).GetProperty("expiresAt").GetInt64());
        Assert.False(Json(await onboarding.LookupAsync(token)).GetProperty("valid").GetBoolean());
        s.Fixture.Clock.Now += TimeSpan.FromMinutes(45);
        Assert.False(Json(await onboarding.LookupAsync(replacement)).GetProperty("valid").GetBoolean());
        Assert.Equal(s.Admin, (await s.Fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct))).ApprovedBy);
    }

    [Fact]
    public async Task PolicyRejectsUnknownFieldsPrivilegeEscalationAndMissingSavedState()
    {
        await using var s = new Setup(); await s.InitializeAsync();
        Assert.Throws<JsonException>(() => InvitationPolicyService.Parse(Json(new { version = 1, unsupportedPermissions = true })));
        var dangerous = s.Settings with { Profiles = [s.Profile with { Seerr = new(2, new(null, null), new(null, null)) }] };
        await Assert.ThrowsAsync<HubException>(() => s.Policy.SaveAsync(s.Owner, Guid.NewGuid(), 2, dangerous, Allow));
        await s.Fixture.ExecuteSqlAsync("DELETE FROM integration_secrets WHERE Name = 'invites.policy.v1'");
        var failure = await Assert.ThrowsAsync<HubException>(() => s.Policy.ReadAsync()); Assert.Equal("invite_policy_invalid", failure.Code);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("disabled")]
    public async Task DiscordAbsentOrDisabledDoesNotBlockSignupAndKeepsSavedRequirement(string state)
    {
        await using var s = new Setup(); await s.InitializeAsync(s.Settings with { Profiles = [s.Profile with { RequireDiscord = true }] });
        var issue = await s.Issue(); var native = new Native();
        var admission = new InvitationAdmission(s.Fixture.Store, new DiscordState { Value = state }, s.Fixture.Clock);
        var service = new InviteOnboardingService(s.Fixture.Store, new CommandGate(s.Fixture.Store, s.Fixture.Clock), s.Fixture.Clock, native, admission);
        await service.RedeemAsync(issue.Token!, Guid.NewGuid(), "new-user", "chosen-password");
        Assert.Equal(1, native.Enables);
        Assert.True(InvitationAdmission.Snapshot((await s.Fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct))).ProfileJson)!.Profile.RequireDiscord);
    }

    [Fact]
    public async Task TemporaryDiscordFailureBlocksBeforeReservation()
    {
        await using var s = new Setup(); await s.InitializeAsync(s.Settings with { Profiles = [s.Profile with { RequireDiscord = true }] });
        var issue = await s.Issue(); var native = new Native();
        var admission = new InvitationAdmission(s.Fixture.Store, new DiscordState { Value = "unavailable" }, s.Fixture.Clock);
        var service = new InviteOnboardingService(s.Fixture.Store, new CommandGate(s.Fixture.Store, s.Fixture.Clock), s.Fixture.Clock, native, admission);
        var failure = await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(issue.Token!, Guid.NewGuid(), "new-user", "chosen-password"));
        Assert.Equal("discord_verification_unavailable", failure.Code); Assert.Equal(0, native.Creates);
        Assert.Equal(0, await s.Fixture.Store.ReadAsync((db, ct) => db.InviteProvisioning.CountAsync(ct)));
    }

    [Fact]
    public async Task DiscordProofIsClaimBoundOneUseAndLinksOnlyTheReservedNativeIdentity()
    {
        await using var s = new Setup(); await s.InitializeAsync(s.Settings with { Profiles = [s.Profile with { RequireDiscord = true }] });
        var lifecycle = new PluginStore(s.Fixture.Paths.DataDirectory, "account-hub.db"); await lifecycle.InitializeAsync();
        var issue = await s.Issue(); var native = new Native(); var state = new DiscordState();
        var admission = new InvitationAdmission(s.Fixture.Store, state, s.Fixture.Clock);
        var service = new InviteOnboardingService(s.Fixture.Store, new CommandGate(s.Fixture.Store, s.Fixture.Clock), s.Fixture.Clock, native, admission);
        var claim = Guid.NewGuid();
        var prepared = Json(await admission.PrepareAsync(issue.Token!, claim, default)); var code = prepared.GetProperty("code").GetString()!;
        await admission.VerifyAsync(code, "123456789012345678", default);
        await Assert.ThrowsAsync<HubException>(() => admission.VerifyAsync(code, "123456789012345679", default));
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(issue.Token!, Guid.NewGuid(), "wrong-claim", "chosen-password"));
        await service.RedeemAsync(issue.Token!, claim, "new-user", "chosen-password");
        Assert.Equal(1, native.Enables);
        var row = await s.Fixture.Store.ReadAsync((db, ct) => db.InviteProvisioning.SingleAsync(ct));
        var link = await lifecycle.GetLinkByDiscordUserIdAsync("123456789012345678", default);
        Assert.Equal(row.UserId.ToString("N"), link!.JellyfinUserId);
    }

    [Fact]
    public async Task DiscordOutageBeforeEnableLeavesAccountDisabledAndSlotClaimed()
    {
        await using var s = new Setup(); await s.InitializeAsync(s.Settings with { Profiles = [s.Profile with { RequireDiscord = true }] });
        var lifecycle = new PluginStore(s.Fixture.Paths.DataDirectory, "account-hub.db"); await lifecycle.InitializeAsync();
        var issue = await s.Issue(); var state = new DiscordState(); var native = new Native { BeforeEnable = () => state.Value = "unavailable" };
        var admission = new InvitationAdmission(s.Fixture.Store, state, s.Fixture.Clock);
        var claim = Guid.NewGuid(); var code = Json(await admission.PrepareAsync(issue.Token!, claim, default)).GetProperty("code").GetString()!;
        await admission.VerifyAsync(code, "123456789012345678", default);
        var service = new InviteOnboardingService(s.Fixture.Store, new CommandGate(s.Fixture.Store, s.Fixture.Clock), s.Fixture.Clock, native, admission);
        await Assert.ThrowsAsync<HubException>(() => service.RedeemAsync(issue.Token!, claim, "new-user", "chosen-password"));
        Assert.Equal(0, native.Enables); Assert.Equal(1, native.Creates);
        Assert.Equal(1, (await s.Fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(ct))).ReservedUses);
    }

    [Fact]
    public async Task CompletedSignupRetainsSeerrIntentAcrossRestartWithoutRecreatingNativeAccount()
    {
        await using var s = new Setup(); await s.InitializeAsync(s.Settings with { Profiles = [s.Profile with { Seerr = new(32, new(5, 7), new(10, 7)) }] });
        var issue = await s.Issue(); var native = new Native();
        var service = new InviteOnboardingService(s.Fixture.Store, new CommandGate(s.Fixture.Store, s.Fixture.Clock), s.Fixture.Clock, native);
        await service.RedeemAsync(issue.Token!, Guid.NewGuid(), "new-user", "chosen-password");
        using var reopened = s.Fixture.Reopen(); await reopened.InitializeAsync();
        var handoff = await reopened.ReadAsync((db, ct) => db.InviteSeerrHandoffs.SingleAsync(ct));
        Assert.Equal("pending", handoff.State); Assert.Equal(s.Owner, handoff.ActorId);
        Assert.Equal(new SeerrDesired(32, new(5, 7), new(10, 7)), JsonSerializer.Deserialize<SeerrDesired>(handoff.DesiredJson));
        Assert.Equal(1, native.Creates); Assert.Equal(1, native.Enables);
    }
}
