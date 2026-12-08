using System.Security.Cryptography;
using System.Text.Json;
using AccountHub.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core;

public interface IInvitationDiscordState { string State { get; } }
public interface IInviteAdmission
{
    Task RequireAsync(Guid inviteId, string claimHash, Guid? userId, CancellationToken ct);
}

public sealed class InvitationAdmission(HubStore store, IInvitationDiscordState discord, TimeProvider clock) : IInviteAdmission
{
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    public static InvitationSnapshot? Snapshot(string? json)
    {
        if (json is null) return null;
        var snapshot = JsonSerializer.Deserialize<InvitationSnapshot>(json, InvitationPolicyService.Json);
        if (snapshot is null || snapshot.Version != 1) throw new HubException("invite_profile_invalid", "Invitation profile format requires a compatible plugin");
        InvitationPolicyService.Validate(new InvitationPolicy { Profiles = [snapshot.Profile] });
        return snapshot;
    }
    private bool Required(OnboardingInvite invite)
    {
        if (Snapshot(invite.ProfileJson)?.Profile.RequireDiscord != true) return false;
        return discord.State switch
        {
            "missing" or "disabled" => false,
            "ready" => true,
            _ => throw new HubException("discord_verification_unavailable", "Discord verification is temporarily unavailable; wait and try again", true)
        };
    }
    public Task<object> PrepareAsync(string raw, Guid claimId, CancellationToken ct)
    {
        InviteOnboardingService.ValidateToken(raw);
        if (claimId == Guid.Empty) throw new HubException("invalid_request", "Signup correlation required");
        return store.WriteAsync<object>(async (db, token) =>
        {
            var invite = await db.OnboardingInvites.SingleOrDefaultAsync(i => i.TokenHash == InviteOnboardingService.Hash(raw), token);
            if (invite is null || invite.Status != "active" || invite.ExpiresAt <= Now) throw new HubException("invite_unavailable", "Invitation unavailable");
            if (!Required(invite)) return new { required = false };
            var hash = InviteOnboardingService.Hash(raw + ":" + claimId.ToString("N"));
            var previous = await db.InviteDiscordProofs.SingleOrDefaultAsync(p => p.ClaimHash == hash, token);
            if (previous is { DiscordId: not null } && (previous.ExpiresAt > Now || previous.BoundUserId is not null))
                return new { required = true, verified = true, discordId = previous.DiscordId };
            if (previous is not null) db.InviteDiscordProofs.Remove(previous);
            // Challenge intent has no external effect; expire only unused challenges, never bound identity evidence.
            await db.InviteDiscordProofs.Where(p => p.ExpiresAt <= Now && p.BoundUserId == null && p.ClaimHash != hash).ExecuteDeleteAsync(token);
            if (await db.InviteDiscordProofs.CountAsync(token) >= 10000) throw new HubException("unavailable", "Discord proof capacity reached", true);
            var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            db.InviteDiscordProofs.Add(new() { TokenHash = InviteOnboardingService.Hash(code), InviteId = invite.Id, ClaimHash = hash, ExpiresAt = Math.Min(invite.ExpiresAt, Now + 300000) });
            return new { required = true, verified = false, code };
        }, ct);
    }
    public Task<bool> VerifyAsync(string code, string discordId, CancellationToken ct)
    {
        InviteOnboardingService.ValidateToken(code);
        if (!ulong.TryParse(discordId, out var id) || id == 0) throw new HubException("invalid_request", "Invalid Discord identity");
        return store.WriteAsync(async (db, token) =>
        {
            var proof = await db.InviteDiscordProofs.FindAsync([InviteOnboardingService.Hash(code)], token);
            if (proof is null || proof.ExpiresAt <= Now || proof.DiscordId is not null || proof.BoundUserId is not null)
                throw new HubException("rejected", "Signup verification expired or already used");
            var invite = await db.OnboardingInvites.SingleAsync(i => i.Id == proof.InviteId, token);
            if (invite.Status != "active" || invite.ExpiresAt <= Now || !Required(invite)) throw new HubException("invite_unavailable", "Invitation unavailable");
            if (await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM linked_accounts WHERE DiscordUserId = {discordId}").SingleAsync(token) != 0)
                throw new HubException("rejected", "This Discord account is already linked");
            proof.DiscordId = discordId;
            return true;
        }, ct);
    }
    public Task<object> StatusAsync(string raw, Guid claimId, CancellationToken ct)
    {
        InviteOnboardingService.ValidateToken(raw);
        if (claimId == Guid.Empty) throw new HubException("invalid_request", "Signup correlation required");
        return store.ReadAsync<object>(async (db, token) =>
        {
            var invite = await db.OnboardingInvites.AsNoTracking().SingleOrDefaultAsync(i => i.TokenHash == InviteOnboardingService.Hash(raw), token);
            if (invite is null || invite.Status != "active" || invite.ExpiresAt <= Now) throw new HubException("invite_unavailable", "Invitation unavailable");
            if (!Required(invite)) return new { required = false, verified = false };
            var hash = InviteOnboardingService.Hash(raw + ":" + claimId.ToString("N"));
            var proof = await db.InviteDiscordProofs.AsNoTracking().SingleOrDefaultAsync(p => p.ClaimHash == hash && p.InviteId == invite.Id, token);
            var verified = proof?.DiscordId is not null && (proof.ExpiresAt > Now || proof.BoundUserId is not null);
            return new { required = true, verified, discordId = verified ? proof!.DiscordId : null };
        }, ct);
    }
    public Task RequireAsync(Guid inviteId, string claimHash, Guid? userId, CancellationToken ct) => store.WriteAsync(async (db, token) =>
    {
        var invite = await db.OnboardingInvites.SingleAsync(i => i.Id == inviteId, token);
        var required = Required(invite);
        var proof = await db.InviteDiscordProofs.SingleOrDefaultAsync(p => p.ClaimHash == claimHash && p.InviteId == inviteId, token);
        if (!required && proof?.BoundUserId is null) return true;
        if (proof?.DiscordId is null || proof.BoundUserId is null && proof.ExpiresAt <= Now || userId is not null && proof.BoundUserId is { } bound && bound != userId)
            throw new HubException("discord_verification_required", "Verify your Discord account for this signup first");
        if (userId is { } native)
        {
            var user = native.ToString("N"); var identity = proof.DiscordId;
            var links = await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM linked_accounts WHERE JellyfinUserId = {user} AND DiscordUserId = {identity}").SingleAsync(token);
            if (proof.BoundUserId is not null && links != 1) throw new HubException("discord_link_changed", "The verified Discord link changed; ask an administrator to review");
            if (proof.BoundUserId is null)
            {
                if (await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM linked_accounts WHERE JellyfinUserId = {user} OR DiscordUserId = {identity}").SingleAsync(token) != 0)
                    throw new HubException("rejected", "Discord identity is already linked");
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO linked_accounts(JellyfinUserId,DiscordUserId,DiscordUsername,LinkedAt) VALUES({user},{identity},{identity},{Now})", token);
                proof.BoundUserId = native;
                await AuditLedger.AppendAsync(db, new AccountHub.Api.Contracts.AuditEvent
                {
                    EventId = Guid.NewGuid(), Source = "account-hub", EventType = "discord.linked", SubjectType = "user", SubjectId = native.ToString("D"), OccurredAt = clock.GetUtcNow()
                }, clock, token);
            }
        }
        return true;
    }, ct);
}
