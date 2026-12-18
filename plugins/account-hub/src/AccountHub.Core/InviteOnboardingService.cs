using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccountHub.Api.Contracts;
using AccountHub.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;

namespace AccountHub.Core;

/// <summary>Adapter must create the reserved ID disabled atomically, never enabled/passwordless.</summary>
public interface IInviteNativeProvisioner
{
    Task ValidatePolicyAsync(string policyJson, CancellationToken ct);
    Task CreateDisabledAsync(Guid userId, string username, CancellationToken ct);
    Task SetChosenPasswordAsync(Guid userId, string password, CancellationToken ct);
    Task ApplyPolicyAsync(Guid userId, string policyJson, string? groupId, CancellationToken ct);
    Task EnableAsync(Guid userId, CancellationToken ct);
    Task<bool> IsReadyAsync(Guid userId, CancellationToken ct);
    Task<bool> IsIncompleteAsync(Guid userId, string username, CancellationToken ct);
}

public sealed record InviteRequest(int ExpiresInMinutes = 10080, int MaxUses = 1, string Note = "", string? GroupId = null, string PolicyJson = "{}", string? DiscordUserId = null, bool CopyLink = true);
public sealed record InviteIssuance(JsonElement Result, string? Token);
public sealed record InviteEditRequest(string Note, int MaxUses, long ExpiresAt, int? ExpiresInMinutes = null);
public sealed record InviteLinkNotice(Guid Id, Guid InviteId, Guid RecipientUserId, long CreatedAt);

/// <summary>Only non-secret intent is durable. A reservation is never returned to the pool after an uncertain effect.</summary>
public sealed class InviteOnboardingService(HubStore store, CommandGate commands, TimeProvider clock, IInviteNativeProvisioner native, IInviteAdmission? admission = null)
{
    private readonly SemaphoreSlim provisioning = new(1, 1);
    private readonly SemaphoreSlim finalization = new(1, 1);
    private readonly System.Threading.Channels.Channel<bool> inboxChanged = System.Threading.Channels.Channel.CreateBounded<bool>(
        new System.Threading.Channels.BoundedChannelOptions(1) { SingleReader = true, FullMode = System.Threading.Channels.BoundedChannelFullMode.DropWrite });
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static void ValidateToken(string token)
    {
        if (token.Length != 43 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) throw Invalid();
    }
    private static HubException Invalid() => new("invalid_request", "Invalid invite input");
    public static void ValidateUsername(string username)
    {
        if(username is null || username.Length is <1 or >64 || username is "." or ".." || !System.Text.RegularExpressions.Regex.IsMatch(username,@"^(?!\s)[\w\ \-'._@+]+(?<!\s)$",System.Text.RegularExpressions.RegexOptions.None,TimeSpan.FromMilliseconds(100)))
            throw new HubException("invalid_username","Invalid or unavailable username");
    }
    public async Task<JsonElement> CreateAsync(Guid actor, Guid commandId, long revision, InviteRequest request, Func<CancellationToken, Task> authorize, CancellationToken ct = default,
        bool startExpiryOnReveal = false)
    {
        if (request.ExpiresInMinutes is < 15 or > 43200 || request.MaxUses is < 1 or > 100 || request.Note.Length > 500 || request.GroupId?.Length > 64 || request.PolicyJson.Length > 16384) throw Invalid();
        if (request.DiscordUserId is { } discord && (discord.Length is < 17 or > 20 || discord.Any(c => !char.IsAsciiDigit(c))) || request.DiscordUserId is null && !request.CopyLink) throw Invalid();
        var created = false;
        var result = await commands.ExecuteAsync(actor, "invite.created", commandId, revision, request, authorize, (db, _) =>
        {
            var deferred = startExpiryOnReveal && request.DiscordUserId is null && request.CopyLink;
            var invite = new OnboardingInvite { Id = Guid.NewGuid(), CreatedBy = actor, CreatedAt = Now,
                ExpiresAt = deferred ? OnboardingInvite.UnstartedExpiry : Now + request.ExpiresInMinutes * 60000L,
                UnstartedLifetimeMinutes = deferred ? request.ExpiresInMinutes : null,
                MaxUses = request.MaxUses, Note = request.Note, GroupId = request.GroupId, PolicyJson = request.PolicyJson, DiscordUserId = request.DiscordUserId, CopyLink = request.CopyLink };
            db.OnboardingInvites.Add(invite);
            created = true;
            return Task.FromResult(JsonSerializer.SerializeToElement(new { id = invite.Id, status = invite.Status }));
        }, ct);
        if (created) store.SignalInvitationsChanged(actor);
        return result;
    }

    public async Task<InviteIssuance> ChangeAsync(Guid actor, Guid commandId, long revision, Guid id, string action, Func<CancellationToken, Task> authorize, CancellationToken ct = default, string? denialReason = null, string? approvalSnapshot = null)
    {
        // Revocation/rotation and the final enable decision have one ordered boundary.
        // Never hold a SQLite transaction open across the native account effect.
        await finalization.WaitAsync(ct);
        try { return await ChangeCoreAsync(actor, commandId, revision, id, action, authorize, ct, denialReason, approvalSnapshot); }
        finally { finalization.Release(); }
    }
    private async Task<InviteIssuance> ChangeCoreAsync(Guid actor, Guid commandId, long revision, Guid id, string action, Func<CancellationToken, Task> authorize, CancellationToken ct, string? denialReason, string? approvalSnapshot)
    {
        if (action is not ("approve" or "deny" or "resend" or "enable" or "revoke" or "expire" or "archive")) throw Invalid();
        if (denialReason is { Length: > 500 } || (denialReason is not null && action != "deny")) throw Invalid();
        if (approvalSnapshot is not null && (action is not ("approve" or "deny") ||
            approvalSnapshot.Length != 64 || approvalSnapshot.Any(c => !char.IsAsciiHexDigit(c)))) throw Invalid();
        var reason = string.IsNullOrWhiteSpace(denialReason) ? null : denialReason.Trim();
        string? raw = null;
        var inboxWorkChanged = false;
        var queuedApproval = false;
        Guid? changedOwner = null;
        object intent = approvalSnapshot is not null ? new { id, reason, approvalSnapshot } : action == "deny" ? new { id, reason } : new { id };
        var result = await commands.ExecuteAsync(actor, "invite." + action, commandId, revision, intent, authorize, async (db, token) =>
        {
            var invite = await db.OnboardingInvites.SingleOrDefaultAsync(x => x.Id == id, token) ?? throw Invalid();
            changedOwner = invite.CreatedBy;
            if (approvalSnapshot is not null && (invite.Status != "pending_approval" || invite.ExpiresAt <= Now || ApprovalSnapshot(invite) != approvalSnapshot))
                throw new HubException("revision_changed", "The invitation changed. Open it to review the current details");
            if (invite.Status == "archived") throw new HubException("invite_unavailable", "Archived invitations cannot be changed");
            if ((action == "deny" && invite.Status != "pending_approval") || (invite.Status == "denied" && action != "archive"))
                throw new HubException("invite_unavailable", "Only pending invitations can be denied; a denied invitation cannot be reopened");
            if (action == "enable")
            {
                if (invite.Status != "revoked" || invite.ExpiresAt <= Now || invite.CompletedUses >= invite.MaxUses)
                    throw new HubException("invite_unavailable", "Only current disabled invitations with remaining uses can be enabled");
                _ = SavedProfile(invite);
                // No approval may be manufactured from a disabled status. Historical
                // automatic issuance without an approval record returns to review.
                if (invite.ApprovedBy is null)
                {
                    invite.Status = "pending_approval"; invite.TokenHash = null;
                    invite.ApprovalNoticePending = queuedApproval = invite.ProfileJson is not null;
                    return JsonSerializer.SerializeToElement(new { id, status = invite.Status, credentialReadback = false });
                }
            }
            // Rotation/revocation also erase any old unsent capsule in the same commit.
            foreach (var old in await db.InviteSecretDeliveries.Where(x => x.InviteId == id && x.Ciphertext != null).ToArrayAsync(token))
            {
                old.Ciphertext = null;
                old.State = old.State == "sending" ? "uncertain" : "invalidated";
                inboxWorkChanged |= old.RecipientUserId is not null;
            }
            var linkInNotifications = false;
            if (action is "approve" or "resend" or "enable")
            {
                if (invite.ExpiresAt <= Now || (action == "enable" ? invite.CompletedUses >= invite.MaxUses : invite.ReservedUses >= invite.MaxUses) ||
                    (action == "approve" ? invite.Status != "pending_approval" : action == "enable" ? invite.Status != "revoked" : invite.Status != "active")) throw new HubException("invite_unavailable", "Invite cannot be issued");
                raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                invite.TokenHash = invite.UnstartedLifetimeMinutes is null ? Hash(raw) : null;
                invite.Status = "active";
                if (action == "approve") { invite.ApprovedBy = actor; invite.ApprovalNoticePending = false; }
                // An approval and every later replacement go to the original requester.
                // A different administrator cannot obtain a creator's link by rotating it.
                if (invite.UnstartedLifetimeMinutes is not null || invite.ApprovedBy is not null || invite.CreatedBy != actor)
                {
                    var delivery = new InviteSecretDelivery
                    {
                        Id = Guid.NewGuid(), InviteId = id, RecipientUserId = invite.CreatedBy,
                        CreatedAt = Now, ExpiresAt = invite.ExpiresAt, State = "inbox_pending"
                    };
                    delivery.Ciphertext = InboxProtector(delivery).Protect(raw);
                    db.InviteSecretDeliveries.Add(delivery);
                    raw = null;
                    linkInNotifications = inboxWorkChanged = true;
                }
                if (!invite.CopyLink) raw = null;
            }
            else
            {
                invite.Status = action switch { "archive" => "archived", "revoke" => "revoked", "deny" => "denied", _ => "expired" };
                if (action == "deny") invite.DenialReason = reason;
                if (action == "archive") invite.ArchivedAt = Now;
                invite.TokenHash = null; invite.ApprovalNoticePending = false;
            }
            // Never store the returned credential in command results. Completed retries do not disclose again.
            return JsonSerializer.SerializeToElement(new { id, status = invite.Status, credentialReadback = false, linkInNotifications });
        // Decisions with a reviewed snapshot are fenced by the exact invitation inside
        // this transaction. Unrelated Hub changes do not invalidate the decision.
        }, ct, requireRevision: approvalSnapshot is null);
        if (changedOwner is { } owner) store.SignalInvitationsChanged(owner);
        if (inboxWorkChanged) inboxChanged.Writer.TryWrite(true);
        if (queuedApproval) store.SignalInvitationWork();
        return new(result, raw);
    }

    public async Task<JsonElement> EditAsync(Guid actor, Guid commandId, long revision, Guid id, InviteEditRequest edit, Func<CancellationToken, Task> authorize, CancellationToken ct = default)
    {
        if (edit.Note is null || edit.Note.Length > 500 || edit.MaxUses is < 1 or > 100) throw Invalid();
        await finalization.WaitAsync(ct);
        try
        {
            var shortenedInboxLink = false;
            Guid? changedOwner = null;
            var intent = edit.ExpiresInMinutes is null
                ? (object)new { id, edit = new { edit.Note, edit.MaxUses, edit.ExpiresAt } }
                : new { id, edit };
            var result = await commands.ExecuteAsync(actor, "invite.edit", commandId, revision, intent, authorize, async (db, token) =>
            {
                var invite = await db.OnboardingInvites.SingleOrDefaultAsync(x => x.Id == id, token) ?? throw Invalid();
                if (invite.Status is not ("active" or "pending_approval") || invite.ExpiresAt <= Now) throw new HubException("invite_unavailable", "Only current invitations can be edited");
                var minUses = 1; var maxUses = 100; var minMinutes = 15; var maxMinutes = 43200;
                if (SavedProfile(invite) is { } profile)
                {
                    minUses = profile.MinUses; maxUses = profile.MaxUses;
                    minMinutes = profile.MinExpiryMinutes; maxMinutes = profile.MaxExpiryMinutes;
                }
                if (edit.MaxUses < Math.Max(minUses, invite.ReservedUses) || edit.MaxUses > maxUses)
                    throw new HubException("invite_limits", "Retain all reservations and keep use count and expiry within the saved profile limits");
                if (invite.UnstartedLifetimeMinutes is { } unstarted)
                {
                    var minutes = edit.ExpiresInMinutes ?? (edit.ExpiresAt - invite.CreatedAt) / 60000L;
                    if (minutes < minMinutes || minutes > maxMinutes ||
                        invite.Status == "active" && minutes > unstarted)
                        throw new HubException("invite_limits", "Keep the link lifetime within the approved limits");
                    invite.UnstartedLifetimeMinutes = (int)minutes;
                }
                else if (edit.ExpiresInMinutes is not null || edit.ExpiresAt <= Now ||
                    edit.ExpiresAt < invite.CreatedAt + minMinutes * 60000L ||
                    edit.ExpiresAt > (invite.Status == "active" ? invite.ExpiresAt : invite.CreatedAt + maxMinutes * 60000L))
                    throw new HubException("invite_limits", "Keep expiry within the saved limits");
                if (invite.Status == "active" && edit.MaxUses > invite.MaxUses)
                    throw new HubException("invite_limits", "Create a replacement invitation to expand approved limits");
                invite.Note = edit.Note; invite.MaxUses = edit.MaxUses;
                if (invite.UnstartedLifetimeMinutes is null) invite.ExpiresAt = edit.ExpiresAt;
                changedOwner = invite.CreatedBy;
                shortenedInboxLink = await db.InviteSecretDeliveries.Where(d => d.InviteId == id && d.RecipientUserId != null &&
                     d.Ciphertext != null && d.ExpiresAt > invite.ExpiresAt)
                     .ExecuteUpdateAsync(set => set.SetProperty(d => d.ExpiresAt, invite.ExpiresAt), token) > 0;
                return JsonSerializer.SerializeToElement(new { id, status = invite.Status });
            }, ct);
            if (changedOwner is { } owner) store.SignalInvitationsChanged(owner);
            if (shortenedInboxLink) inboxChanged.Writer.TryWrite(true);
            return result;
        }
        finally { finalization.Release(); }
    }

    public static InvitationProfile? SavedProfile(OnboardingInvite invite)
    {
        if (invite.ProfileJson is null) return null;
        try
        {
            return InvitationAdmission.Snapshot(invite.ProfileJson)!.Profile;
        }
        catch (Exception ex) when (ex is JsonException or HubException)
        {
            throw new HubException("invite_unavailable", "Saved invitation profile is unreadable or unsupported. Restore the original data or obtain compatibility review; do not reset it");
        }
    }
    public static string ApprovalSnapshot(OnboardingInvite invite)
    {
        var captured = CanonicalJson.Serialize(new
        {
            invite.Id, invite.CreatedBy, invite.CreatedAt, invite.ExpiresAt, invite.MaxUses, invite.ReservedUses,
            invite.Note, invite.GroupId, invite.PolicyJson, invite.ProfileJson
        });
        return CanonicalJson.Hash(invite.UnstartedLifetimeMinutes is { } lifetime
            ? CanonicalJson.Serialize(new { captured, lifetime }) : captured);
    }

    private static object Summary(OnboardingInvite x, Func<Guid, string?>? creatorName = null, int? dailyUsed = null)
    {
        var profile = SavedProfile(x);
        return new { x.Id, x.Status, x.CreatedBy, x.ApprovedBy, x.CreatedAt,
            ExpiresAt = x.UnstartedLifetimeMinutes is null ? (long?)x.ExpiresAt : null, ExpiresInMinutes = x.UnstartedLifetimeMinutes,
            x.MaxUses, x.ReservedUses, x.CompletedUses, x.Note, x.DenialReason, x.GroupId,
            DailyLimit = profile?.DailyLimit, DailyUsed = dailyUsed,
            ApprovalSnapshot = x.Status == "pending_approval" ? ApprovalSnapshot(x) : null,
            profileId = profile?.Id, profileName = profile?.Name, createdByName = creatorName?.Invoke(x.CreatedBy) };
    }
    public Task<object> ListAsync(int skip, int limit, CancellationToken ct = default, bool includeArchived = false, Func<Guid, string?>? creatorName = null, bool pendingOnly = false, string? scope = null, Guid? focus = null)
    {
        if (skip < 0 || limit is < 1 or > 100 || scope is not (null or "current" or "archived" or "pending" or "closed")) throw Invalid();
        return store.ReadAsync<object>(async (db, token) =>
        {
            var now = Now;
            var invites = db.OnboardingInvites.AsNoTracking();
            var found = focus is { } id ? await invites.SingleOrDefaultAsync(x => x.Id == id, token) : null;
            if (found is not null)
                scope = found.Status == "archived" ? "archived" :
                    found.ExpiresAt <= now ? "closed" :
                    found.Status == "pending_approval" ? "pending" :
                    found.Status == "active" && found.CompletedUses < found.MaxUses ? "current" : "closed";
            var filtered = scope switch
            {
                "current" => invites.Where(x => x.Status == "active" && x.ExpiresAt > now && x.CompletedUses < x.MaxUses),
                "archived" => invites.Where(x => x.Status == "archived"),
                "pending" => invites.Where(x => x.Status == "pending_approval" && x.ExpiresAt > now),
                "closed" => invites.Where(x => x.Status != "archived" &&
                    (x.ExpiresAt <= now || x.Status != "active" && x.Status != "pending_approval" ||
                     x.Status == "active" && x.CompletedUses >= x.MaxUses)),
                _ => invites.Where(x => pendingOnly ? x.Status == "pending_approval" && x.ExpiresAt > now : includeArchived || x.Status != "archived")
            };
            if (found is not null)
            {
                var newer = await filtered.CountAsync(x => x.CreatedAt > found.CreatedAt, token);
                var ties = await filtered.Where(x => x.CreatedAt == found.CreatedAt).OrderBy(x => x.Id).Select(x => x.Id).ToListAsync(token);
                skip = (newer + ties.IndexOf(found.Id)) / limit * limit;
            }
            var total = await filtered.CountAsync(token);
            if (scope is not null && skip >= total) skip = Math.Max(0, total - 1) / limit * limit;
            var rows = await filtered.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip(skip).Take(limit).ToArrayAsync(token);
            var quota = new Dictionary<Guid, int>();
            if (scope == "pending" || pendingOnly)
            {
                var owners = rows.Where(x => x.ProfileJson != null).Select(x => x.CreatedBy).Distinct().ToArray();
                if (owners.Length != 0)
                    quota = await invites.Where(x => owners.Contains(x.CreatedBy) && x.CreatedAt >= now - 86400000)
                        .GroupBy(x => x.CreatedBy).ToDictionaryAsync(g => g.Key, g => g.Count(), token);
            }
            return new { items = rows.Select(x => Summary(x, creatorName, quota.GetValueOrDefault(x.CreatedBy))).ToArray(), total, skip, scope, focused = found?.Id };
        }, ct);
    }

    public async Task PruneArchivedAsync(CancellationToken ct)
    {
        var now = Now;
        var cutoff = now - (long)TimeSpan.FromDays(90).TotalMilliseconds;
        static IQueryable<OnboardingInvite> Eligible(AccountHubDbContext db, long before) =>
            db.OnboardingInvites.Where(i => i.Status == "archived" && i.ArchivedAt <= before &&
                !db.InviteProvisioning.Any(r => r.InviteId == i.Id && r.State != "completed") &&
                !db.InviteSecretDeliveries.Any(d => d.InviteId == i.Id &&
                    (d.State == "sending" || d.State == "uncertain" || d.Ciphertext != null)));
        var due = await store.ReadAsync((db, token) => Eligible(db, cutoff).AnyAsync(token), ct);
        if (!due) return;
        await store.WriteAsync(async (db, token) =>
        {
            var ids = await Eligible(db, cutoff).Select(i => i.Id).ToArrayAsync(token);
            await db.InviteDiscordProofs.Where(p => ids.Contains(p.InviteId) && p.ExpiresAt <= now && p.BoundUserId == null).ExecuteDeleteAsync(token);
            return await db.OnboardingInvites.Where(i => ids.Contains(i.Id)).ExecuteDeleteAsync(token);
        }, ct);
    }
    public Task<object> DetailAsync(Guid id, CancellationToken ct = default, Func<Guid, string?>? creatorName = null) => store.ReadAsync<object>(async (db, token) =>
    {
        var x = await db.OnboardingInvites.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token) ?? throw Invalid();
        return new { invitation = Summary(x, creatorName), x.Id, x.Status, x.ExpiresAt, x.MaxUses, x.ReservedUses, x.CompletedUses, x.Note, x.GroupId,
            deliveries = await db.InviteSecretDeliveries.AsNoTracking().Where(d => d.InviteId == id).Select(d => new { d.Id, d.State, d.ExpiresAt }).ToArrayAsync(token),
            reservations = await db.InviteProvisioning.AsNoTracking().Where(r => r.InviteId == id).Select(r => new { r.Id, r.UserId, r.Username, r.State, r.CreatedAt, r.UpdatedAt }).ToArrayAsync(token) };
    }, ct);

    public Task<object> LookupAsync(string raw, CancellationToken ct = default, Guid? claimId = null)
    {
        ValidateToken(raw); var hash = Hash(raw);
        return store.ReadAsync<object>(async (db, token) =>
        {
            var x = await db.OnboardingInvites.AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == hash, token);
            var claimHash = claimId is { } claim && claim != Guid.Empty ? Hash(raw + ":" + claim.ToString("N")) : null;
            var resumable = x is not null && x.Status == "active" && x.ExpiresAt > Now && claimHash is not null && await db.InviteProvisioning.AnyAsync(r => r.InviteId == x.Id && r.ClaimHash == claimHash && r.State != "completed", token);
            var valid = x is not null && x.Status == "active" && x.ExpiresAt > Now && (x.ReservedUses < x.MaxUses || resumable);
            return new { valid, resumable, expiresAt = valid ? (long?)x!.ExpiresAt : null };
        }, ct);
    }

    public async Task<object> RedeemAsync(string raw, Guid claimId, string username, string password, CancellationToken ct = default)
    {
        await provisioning.WaitAsync(ct);
        try { return await RedeemCoreAsync(raw, claimId, username, password, ct); }
        finally { provisioning.Release(); }
    }
    private async Task<object> RedeemCoreAsync(string raw, Guid claimId, string username, string password, CancellationToken ct)
    {
        ValidateToken(raw);
        if (claimId == Guid.Empty || username.Length is < 1 or > 64 || username != username.Trim() || password.Length is < 1 or > 1024) throw Invalid();
        ValidateUsername(username);
        var tokenHash = Hash(raw);
        var claimHash = Hash(raw + ":" + claimId.ToString("N"));
        if (admission is not null)
        {
            var inviteId = await store.ReadAsync((db, token) => db.OnboardingInvites.Where(i => i.TokenHash == tokenHash).Select(i => (Guid?)i.Id).SingleOrDefaultAsync(token), ct)
                ?? throw new HubException("invite_unavailable", "Invitation unavailable");
            await admission.RequireAsync(inviteId, claimHash, null, ct);
        }
        var policyToValidate = await store.ReadAsync(async (db, token) =>
            await db.InviteProvisioning.AnyAsync(x => x.ClaimHash == claimHash, token) ? null :
            await db.OnboardingInvites.Where(x => x.TokenHash == tokenHash && x.Status == "active").Select(x => x.PolicyJson).SingleOrDefaultAsync(token), ct);
        if (policyToValidate is not null) await native.ValidatePolicyAsync(policyToValidate, ct);
        var reservation = await store.WriteAsync(async (db, token) =>
        {
            var previous = await db.InviteProvisioning.SingleOrDefaultAsync(x => x.ClaimHash == claimHash, token);
            if (previous is not null)
            {
                if (previous.Username != username) throw new HubException("command_conflict", "Redemption intent changed");
                return (Record: previous, Owner: (Guid?)null);
            }
            var invite = await db.OnboardingInvites.SingleOrDefaultAsync(x => x.TokenHash == tokenHash, token);
            if (invite is null || invite.Status != "active" || invite.ExpiresAt <= Now || invite.ReservedUses >= invite.MaxUses) throw new HubException("invite_unavailable", "Invalid or unavailable invite");
            invite.ReservedUses++;
            var record = new InviteProvisioning { Id = Guid.NewGuid(), InviteId = invite.Id, UserId = Guid.NewGuid(), Username = username, ClaimHash = claimHash, CreatedAt = Now, UpdatedAt = Now };
            db.InviteProvisioning.Add(record);
            await AuditAsync(db, record, "invite.slot.reserved", token);
            return (Record: record, Owner: (Guid?)invite.CreatedBy);
        }, ct);
        var row = reservation.Record;
        if (reservation.Owner is not { } owner) return PublicResult(row.State);
        store.SignalInvitationsChanged(owner);
        try
        {
            // Mark intent BEFORE each external call; interruption never restarts a call blindly.
            await StageAsync(row.Id, "creating", ct);
            await native.CreateDisabledAsync(row.UserId, username, ct);
            await StageAsync(row.Id, "password_pending", CancellationToken.None);
            await native.SetChosenPasswordAsync(row.UserId, password, ct);
            await StageAsync(row.Id, "policy_pending", CancellationToken.None);
            var invite = await store.ReadAsync((db, token) => db.OnboardingInvites.AsNoTracking().SingleAsync(x => x.Id == row.InviteId, token), ct);
            await native.ApplyPolicyAsync(row.UserId, invite.PolicyJson, invite.GroupId, ct);
            await StageAsync(row.Id, "ready_to_enable", CancellationToken.None);
            // Revocation prevents new reservations and stops an incomplete account from being enabled.
            return await EnableIfActiveAsync(row, ct);
        }
        catch
        {
            await store.AppendAuditAsync(new AuditEvent { EventId = Guid.NewGuid(), Source = "account-hub", EventType = "invite.provisioning.interrupted", Outcome = "failure", SubjectType = "redemption", SubjectId = row.Id.ToString("D"), OccurredAt = clock.GetUtcNow() }, CancellationToken.None);
            throw new HubException("remediation_pending", "Onboarding interrupted. The slot remains reserved; no account will be recreated.");
        }
    }
    private static object PublicResult(string state) => new { status = state == "completed" ? "completed" : "remediation_pending", message = state == "completed" ? "Account created. Continue to Jellyfin sign-in." : "Onboarding needs administrator review. Do not start another redemption." };
    private Task<bool> ActiveAsync(Guid id, CancellationToken ct) => store.ReadAsync((db, token) => db.OnboardingInvites.AnyAsync(x => x.Id == id && x.Status == "active" && x.ExpiresAt > Now, token), ct);
    private async Task<object> EnableIfActiveAsync(InviteProvisioning row, CancellationToken ct)
    {
        await finalization.WaitAsync(ct);
        try
        {
            if (!await ActiveAsync(row.InviteId, ct)) return PublicResult("remediation_pending");
            if (admission is not null) await admission.RequireAsync(row.InviteId, row.ClaimHash, row.UserId, ct);
            await native.EnableAsync(row.UserId, ct);
            await CompleteAsync(row.Id, CancellationToken.None);
            return new CompletedSignup(row.UserId);
        }
        finally { finalization.Release(); }
    }
    public sealed record CompletedSignup([property: System.Text.Json.Serialization.JsonIgnore] Guid AccountId)
    {
        public string status => "completed";
        public string message => "Account created. Continue to Jellyfin sign-in.";
    }
    private Task<bool> StageAsync(Guid id, string state, CancellationToken ct) => store.WriteAsync(async (db, token) =>
    {
        var row = await db.InviteProvisioning.SingleAsync(x => x.Id == id, token); row.State = state; row.UpdatedAt = Now;
        await AuditAsync(db, row, "invite.provisioning." + state, token); return true;
    }, ct);
    private async Task CompleteAsync(Guid id, CancellationToken ct)
    {
        Guid? changedOwner = null;
        var queuedHandoff = await store.WriteAsync(async (db, token) =>
        {
            var row = await db.InviteProvisioning.SingleAsync(x => x.Id == id, token);
            if (row.State == "completed") return false;
            row.State = "completed"; row.UpdatedAt = Now;
            var invite = await db.OnboardingInvites.SingleAsync(x => x.Id == row.InviteId, token);
            var profile = InvitationAdmission.Snapshot(invite.ProfileJson)?.Profile;
            var queued = profile?.Seerr is not null && !await db.InviteSeerrHandoffs.AnyAsync(h => h.Id == row.Id, token);
            if (queued)
            {
                var authorizer = invite.ApprovedBy ?? profile!.AuthorizedBy;
                if (authorizer is null || authorizer == Guid.Empty)
                    throw new HubException("invite_profile_invalid", "Seerr profile has no administrator authorization");
                if (await db.InviteSeerrHandoffs.CountAsync(token) >= 10000) throw new HubException("unavailable", "Seerr handoff capacity reached", true);
                db.InviteSeerrHandoffs.Add(new() { Id = row.Id, UserId = row.UserId, ActorId = authorizer.Value, DesiredJson = JsonSerializer.Serialize(profile!.Seerr), Due = Now });
            }
            invite.CompletedUses++; if (invite.CompletedUses == invite.MaxUses && invite.Status == "active") invite.Status = "redeemed";
            await AuditAsync(db, row, "invite.redeemed", token);
            changedOwner = invite.CreatedBy;
            return queued;
        }, ct);
        if (changedOwner is { } owner) store.SignalInvitationsChanged(owner);
        if (queuedHandoff) store.SignalInvitationWork();
    }
    // Only the final enable stage is safely reconcilable without a password. Earlier ambiguous stages stay disabled.
    public async Task<object> ReconcileAsync(Guid id, CancellationToken ct = default)
    {
        var row = await store.ReadAsync((db, token) => db.InviteProvisioning.AsNoTracking().SingleAsync(x => x.Id == id, token), ct);
        if (row.State == "ready_to_enable" && await native.IsReadyAsync(row.UserId, ct))
        {
            if (admission is not null) await admission.RequireAsync(row.InviteId, row.ClaimHash, row.UserId, ct);
            await CompleteAsync(id, ct);
        }
        return PublicResult((await store.ReadAsync((db, token) => db.InviteProvisioning.AsNoTracking().SingleAsync(x => x.Id == id, token), ct)).State);
    }
    /// <summary>Explicit user recovery: never create again and never silently replay a saved password.</summary>
    public async Task<object> ResumeAsync(string raw, Guid claimId, string username, string chosenPassword, CancellationToken ct = default)
    {
        await provisioning.WaitAsync(ct);
        try { return await ResumeCoreAsync(raw, claimId, username, chosenPassword, ct); }
        finally { provisioning.Release(); }
    }
    private async Task<object> ResumeCoreAsync(string raw, Guid claimId, string username, string chosenPassword, CancellationToken ct)
    {
        ValidateToken(raw);
        if (claimId == Guid.Empty || username.Length is < 1 or > 64 || chosenPassword.Length is < 1 or > 1024) throw Invalid();
        var claimHash = Hash(raw + ":" + claimId.ToString("N"));
        var row = await store.ReadAsync((db, token) => db.InviteProvisioning.AsNoTracking().SingleOrDefaultAsync(x => x.ClaimHash == claimHash, token), ct) ?? throw Invalid();
        if (row.Username != username) throw new HubException("command_conflict", "Redemption intent changed");
        if (row.State == "completed") return PublicResult(row.State);
        if (!await ActiveAsync(row.InviteId, ct) || !await native.IsIncompleteAsync(row.UserId, username, ct)) return PublicResult("remediation_pending");
        if (admission is not null) await admission.RequireAsync(row.InviteId, row.ClaimHash, null, ct);
        // Claim recovery atomically. A second caller cannot run password/policy effects concurrently.
        var claimed = await store.WriteAsync(async (db, token) =>
        {
            var current = await db.InviteProvisioning.SingleAsync(x => x.Id == row.Id, token);
            // This service is a host singleton: provisioning fences all live resumes.
            // A persisted recovering state may be left by a terminated host. An explicit
            // resume supplies a fresh password and rechecks the same disabled native ID;
            // it never creates an account or replays stored password material.
            if (current.State == "reserved") return false;
            current.State = "recovering"; current.UpdatedAt = Now;
            await AuditAsync(db, current, "invite.provisioning.recovery_requested", token); return true;
        }, ct);
        if (!claimed) return PublicResult("remediation_pending");
        try
        {
            await native.SetChosenPasswordAsync(row.UserId, chosenPassword, ct);
            var invite = await store.ReadAsync((db, token) => db.OnboardingInvites.AsNoTracking().SingleAsync(x => x.Id == row.InviteId, token), ct);
            await native.ApplyPolicyAsync(row.UserId, invite.PolicyJson, invite.GroupId, ct);
            await StageAsync(row.Id, "ready_to_enable", CancellationToken.None);
            return await EnableIfActiveAsync(row, ct);
        }
        catch { await StageAsync(row.Id, "recovery_interrupted", CancellationToken.None); throw new HubException("remediation_pending", "Recovery interrupted; no account was recreated"); }
    }

    public async Task WaitForDeliveryWorkAsync(CancellationToken ct)
    {
        // Legacy Discord capsules are no longer created; only previously queued work can remain.
        var now = Now;
        var next = await store.ReadAsync((db, token) => db.InviteSecretDeliveries
            .Where(x => x.RecipientUserId == null && (x.Ciphertext != null || x.State == "queued" && x.ExpiresAt > now))
            .MinAsync(x => x.State == "queued" ? (long?)0 : x.ExpiresAt, token), ct);
        if (next is null) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        else if (next.Value - Now is > 0 and var remaining)
            await Task.Delay(TimeSpan.FromMilliseconds(remaining), ct);
    }

    public Task<bool> DeliverPendingAsync(Func<string, string, CancellationToken, Task<bool>> send, CancellationToken ct = default) =>
        DeliverWithOutcomeAsync(async (destination, raw, token) => await send(destination, raw, token) ? true : null, ct);

    // True is acknowledged delivery, false is a proven rejection, null is a lost acknowledgment.
    public async Task<bool> DeliverWithOutcomeAsync(Func<string, string, CancellationToken, Task<bool?>> send, CancellationToken ct = default)
    {
        // Expiry also erases capsules left in sending after a process crash. Never retry uncertain sends.
        var delivery = await store.WriteAsync(async (db, token) =>
        {
            foreach (var expired in await db.InviteSecretDeliveries.Where(x => x.RecipientUserId == null && x.ExpiresAt <= Now && x.Ciphertext != null).ToArrayAsync(token))
            {
                expired.Ciphertext = null;
                expired.State = expired.State == "sending" ? "uncertain" : "expired";
            }
            var next = await db.InviteSecretDeliveries.Where(x => x.RecipientUserId == null && x.State == "queued" && x.ExpiresAt > Now).OrderBy(x => x.ExpiresAt).FirstOrDefaultAsync(token);
            if (next is not null) next.State = "sending";
            return next;
        }, ct);
        if (delivery is null) return false;
        bool? success = false;
        try
        {
            if (delivery.Ciphertext is not null && await ActiveAsync(delivery.InviteId, ct))
            {
                var raw = store.Protection.CreateProtector("AccountHub.InviteDelivery.v1").Unprotect(delivery.Ciphertext);
                ct.ThrowIfCancellationRequested();
                success = null;
                success = await send(delivery.Destination, raw, ct);
            }
        }
        finally
        {
            await store.WriteAsync(async (db, token) =>
            {
                var row = await db.InviteSecretDeliveries.SingleAsync(x => x.Id == delivery.Id, token);
                row.Ciphertext = null; row.State = success switch { true => "delivered", false => "failed", null => "uncertain" };
                await AuditLedger.AppendAsync(db, new AuditEvent { EventId = Guid.NewGuid(), Source = "account-hub", EventType = "invite.delivery." + row.State, Outcome = success == true ? "success" : "failure", SubjectType = "invite", SubjectId = delivery.InviteId.ToString("D"), OccurredAt = clock.GetUtcNow() }, clock, token);
                return true;
            }, CancellationToken.None);
        }
        return true;
    }

    private IDataProtector InboxProtector(InviteSecretDelivery delivery) =>
        store.Protection.CreateProtector("AccountHub.InviteInbox.v1", delivery.Id.ToString("D"), delivery.RecipientUserId!.Value.ToString("D"));

    internal static IQueryable<InviteSecretDelivery> RevealableLinks(AccountHubDbContext db, Guid user, long now) =>
        from delivery in db.InviteSecretDeliveries
        join invite in db.OnboardingInvites on delivery.InviteId equals invite.Id
        where delivery.RecipientUserId == user && invite.CreatedBy == user &&
            (delivery.State == "inbox_pending" || delivery.State == "inbox_available") && delivery.Ciphertext != null &&
            delivery.ExpiresAt > now && invite.ExpiresAt > now && invite.Status == "active" &&
            invite.ReservedUses < invite.MaxUses && (invite.TokenHash != null || invite.UnstartedLifetimeMinutes != null)
        select delivery;

    public Task<bool> CanRevealLinkAsync(Guid user, Guid deliveryId, CancellationToken ct) =>
        store.ReadAsync((db, token) => RevealableLinks(db, user, Now).AnyAsync(d => d.Id == deliveryId, token), ct);

    public Task<string> RevealLinkAsync(Guid user, Guid deliveryId, Func<CancellationToken, Task> requireRecipient, CancellationToken ct) =>
        ConsumeLinkAsync(user, deliveryId, null, requireRecipient, ct);

    public Task<string> RevealOwnLinkAsync(Guid user, Guid inviteId, Func<CancellationToken, Task> requireRecipient, CancellationToken ct) =>
        ConsumeLinkAsync(user, null, inviteId, requireRecipient, ct);

    private async Task<string> ConsumeLinkAsync(Guid user, Guid? deliveryId, Guid? inviteId, Func<CancellationToken, Task> requireRecipient, CancellationToken ct)
    {
        var link = await store.WriteAsync(async (db, token) =>
        {
            await requireRecipient(token);
            var delivery = await RevealableLinks(db, user, Now)
                .SingleOrDefaultAsync(d => d.Id == deliveryId || d.InviteId == inviteId, token) ??
                throw new HubException("invite_link_unavailable", "This link is no longer available to view");
            var raw = InboxProtector(delivery).Unprotect(delivery.Ciphertext!);
            var invite = await db.OnboardingInvites.SingleAsync(i => i.Id == delivery.InviteId, token);
            if (invite.UnstartedLifetimeMinutes is { } minutes)
            {
                invite.ExpiresAt = Now + minutes * 60000L;
                invite.UnstartedLifetimeMinutes = null;
                invite.TokenHash = Hash(raw);
                delivery.ExpiresAt = invite.ExpiresAt;
            }
            delivery.Ciphertext = null;
            delivery.State = "viewed";
            return raw;
        }, ct);
        store.SignalInvitationsChanged(user);
        return link;
    }

    public Task<InviteLinkNotice[]> PendingInboxLinksAsync(CancellationToken ct) =>
        store.ReadAsync((db, token) => db.InviteSecretDeliveries.AsNoTracking()
            .Where(d => d.RecipientUserId != null && d.State == "inbox_pending" && d.ExpiresAt > Now)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).Take(20)
            .Select(d => new InviteLinkNotice(d.Id, d.InviteId, d.RecipientUserId!.Value, d.CreatedAt)).ToArrayAsync(token), ct);

    public Task MarkInboxLinkPublishedAsync(Guid id, CancellationToken ct) =>
        store.WriteAsync((db, token) => db.InviteSecretDeliveries.Where(d => d.Id == id && d.State == "inbox_pending")
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.State, "inbox_available"), token), ct);

    public Task DiscardUndeliverableInboxLinkAsync(Guid id, CancellationToken ct) =>
        store.WriteAsync((db, token) => db.InviteSecretDeliveries.Where(d => d.Id == id && d.State == "inbox_pending")
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.State, "unavailable").SetProperty(d => d.Ciphertext, (string?)null), token), ct);

    public async Task<long?> ExpireInboxLinksAsync(CancellationToken ct)
    {
        var next = await store.ReadAsync((db, token) => db.InviteSecretDeliveries.Where(d => d.RecipientUserId != null && d.Ciphertext != null)
            .MinAsync(d => (long?)d.ExpiresAt, token), ct);
        var now = Now;
        if (next is null || next > now) return next;
        return await store.WriteAsync(async (db, token) =>
        {
            var links = db.InviteSecretDeliveries.Where(d => d.RecipientUserId != null && d.Ciphertext != null);
            await links.Where(d => d.ExpiresAt <= now).ExecuteUpdateAsync(set =>
                set.SetProperty(d => d.Ciphertext, (string?)null).SetProperty(d => d.State, "expired"), token);
            return await links.MinAsync(d => (long?)d.ExpiresAt, token);
        }, ct);
    }

    public async Task WaitForInboxLinkChangeAsync(TimeSpan? delay, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (delay is { } deadline) wait.CancelAfter(deadline);
        try { await inboxChanged.Reader.ReadAsync(wait.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }
    private Task<AuditAcceptance> AuditAsync(AccountHubDbContext db, InviteProvisioning row, string type, CancellationToken ct) => AuditLedger.AppendAsync(db,
        new AuditEvent { EventId = Guid.NewGuid(), Source = "account-hub", EventType = type, SubjectType = "redemption", SubjectId = row.Id.ToString("D"), OccurredAt = clock.GetUtcNow() }, clock, ct);
}
