using System.Security.Cryptography;
using System.Text.Json;
using AccountHub.Core.Data;
using AccountHub.Core.Seerr;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core;

public sealed record InvitationSnapshot(int Version, InvitationProfile Profile);
public sealed record InvitationTemplateSnapshot(bool CreatorAllowed, SeerrDesired? Seerr, Guid? SeerrAuthorizedBy);

public sealed class ProfileInvitationService(HubStore store, CommandGate commands, InvitationPolicyService policies, TimeProvider clock)
{
    public async Task<InviteIssuance> CreateAsync(Guid actor, Guid command, long revision, Guid? selectedProfile,
        int? uses, int? expiryMinutes, string policyJson, Guid? expectedGroup, string note,
        Func<CancellationToken, Task> authorize, CancellationToken ct = default, InvitationTemplateSnapshot? template = null)
    {
        if (note.Length > 500 || policyJson.Length > 16384) throw new HubException("invalid_request", "Invitation input is too large");
        string? raw = null;
        var queuedApproval = false;
        Guid? changedOwner = null;
        var result = await commands.ExecuteAsync(actor, "invite.profile.created", command, revision,
            new { selectedProfile, uses, expiryMinutes, policyJson, expectedGroup, note, template }, authorize, async (db, token) =>
        {
            var settings = await policies.ReadAsync(db, token) ?? throw new HubException("invite_setup_required", "Configure invitation profiles first");
            var effective = policies.Effective(actor, settings, template?.CreatorAllowed);
            if (!effective.Allowed) throw new HubException("forbidden", "Invitation creation is not allowed");
            var id = InvitationAuthority.EffectiveProfile(effective.Administrator, selectedProfile, effective.ProfileId, settings.DefaultProfileId);
            var profile = settings.Profiles.SingleOrDefault(p => p.Id == id) ?? throw new HubException("invite_profile_required", "Ask an administrator to assign an invitation profile");
            if (profile.GroupId != expectedGroup) throw new HubException("revision_changed", "Invitation profile changed; reload before retrying");
            if (template is not null)
                profile = profile with { Seerr = template.Seerr, AuthorizedBy = template.SeerrAuthorizedBy ?? profile.AuthorizedBy };
            var count = uses ?? profile.DefaultUses; var expiry = expiryMinutes ?? profile.DefaultExpiryMinutes;
            if (count < profile.MinUses || count > profile.MaxUses || expiry < profile.MinExpiryMinutes || expiry > profile.MaxExpiryMinutes)
                throw new HubException("invite_limits", "Invitation options exceed the assigned profile's limits");
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            if (await db.OnboardingInvites.CountAsync(i => i.CreatedBy == actor && i.CreatedAt >= now - 86400000, token) >= profile.DailyLimit)
                throw new HubException("rate_limited", "Daily invitation limit reached");
            if (await db.OnboardingInvites.CountAsync(token) >= 10000)
                throw new HubException("invite_capacity", "Invitation history is at its storage bound", true);
            var approval = InvitationAuthority.RequiresApproval(settings.MandatoryApproval, settings.DefaultApproval, profile.Approval);
            queuedApproval = approval;
            var invite = new OnboardingInvite
            {
                Id = Guid.NewGuid(), CreatedBy = actor, CreatedAt = now, MaxUses = count,
                ExpiresAt = approval ? OnboardingInvite.UnstartedExpiry : now + expiry * 60000L,
                UnstartedLifetimeMinutes = approval ? expiry : null,
                Note = note, PolicyJson = policyJson, GroupId = profile.GroupId?.ToString("D"), CopyLink = true,
                Status = approval ? "pending_approval" : "active", ApprovalNoticePending = approval,
                ProfileJson = JsonSerializer.Serialize(new InvitationSnapshot(1, profile), InvitationPolicyService.Json)
            };
            if (!approval)
            {
                raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                invite.TokenHash = InviteOnboardingService.Hash(raw);
            }
            db.OnboardingInvites.Add(invite);
            changedOwner = invite.CreatedBy;
            return JsonSerializer.SerializeToElement(new { id = invite.Id, status = invite.Status, credentialReadback = false });
        }, ct);
        if (changedOwner is { } owner) store.SignalInvitationsChanged(owner);
        if (queuedApproval) store.SignalInvitationWork();
        return new(result, raw);
    }

    public Task<object> ListOwnAsync(Guid actor, int skip, int limit, CancellationToken ct)
    {
        _ = policies.RequireNative(actor);
        if (skip < 0 || limit is < 1 or > 100) throw new HubException("invalid_request", "Invalid pagination");
        return store.ReadAsync<object>(async (db, token) =>
        {
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            var links = InviteOnboardingService.RevealableLinks(db, actor, now);
            var items = await db.OnboardingInvites.AsNoTracking().Where(i => i.CreatedBy == actor)
                .OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id).Skip(skip).Take(limit)
                .Select(i => new { i.Id, i.Status, i.CreatedAt, ExpiresAt = i.UnstartedLifetimeMinutes == null ? (long?)i.ExpiresAt : null,
                    ExpiresInMinutes = i.UnstartedLifetimeMinutes, i.MaxUses, i.ReservedUses, i.CompletedUses, i.DenialReason,
                    LinkReady = links.Any(d => d.InviteId == i.Id) }).ToArrayAsync(token);
            return new { items };
        }, ct);
    }

    public async Task RequireOwnAsync(Guid actor, Guid id, CancellationToken ct)
    {
        _ = policies.RequireNative(actor);
        if (!await store.ReadAsync((db, token) => db.OnboardingInvites.AnyAsync(i => i.Id == id && i.CreatedBy == actor, token), ct))
            throw new HubException("forbidden", "Invitation does not belong to this account");
    }

    public async Task<bool> PublishApprovalAsync(Func<Guid, CancellationToken, Task> publish, CancellationToken ct)
    {
        var ids = await store.ReadAsync((db, token) => db.OnboardingInvites.AsNoTracking().Where(i => i.ApprovalNoticePending && i.Status == "pending_approval")
            .OrderBy(i => i.CreatedAt).Select(i => i.Id).Take(10).ToArrayAsync(token), ct);
        foreach (var id in ids)
        {
            // Stable event ID makes post-commit delivery restart-idempotent; provider owns delivery claims.
            await publish(id, ct);
            await store.WriteAsync(async (db, token) =>
                await db.OnboardingInvites.Where(i => i.Id == id && i.ApprovalNoticePending)
                    .ExecuteUpdateAsync(set => set.SetProperty(i => i.ApprovalNoticePending, false), token), ct);
        }
        return ids.Length == 10;
    }

    public Task<string?> FreezeApprovalNoticeAsync(Guid id, string snapshot, string notice, CancellationToken ct) =>
        store.WriteAsync(async (db, token) =>
        {
            var invite = await db.OnboardingInvites.SingleOrDefaultAsync(i => i.Id == id && i.ApprovalNoticePending, token);
            if (invite is null || invite.Status != "pending_approval" || invite.ExpiresAt <= clock.GetUtcNow().ToUnixTimeMilliseconds()) return null;
            if (invite.ApprovalNoticeJson is not null) return invite.ApprovalNoticeJson;
            if (InviteOnboardingService.ApprovalSnapshot(invite) != snapshot)
                throw new HubException("revision_changed", "Invitation changed before its notice was saved", true);
            return invite.ApprovalNoticeJson = notice;
        }, ct);
}
