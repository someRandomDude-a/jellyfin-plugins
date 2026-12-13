using System.Text.Json;
using AccountHub.Core.Data;
using AccountHub.Core.Seerr;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace AccountHub.Core;

public sealed record InvitationNativeUser(Guid Id, bool Enabled, bool Administrator);
public interface IInvitationDirectory { InvitationNativeUser? Find(Guid id); }
public sealed record InvitationProfile(Guid Id, string Name, Guid? GroupId, int MinUses = 1,
    int MaxUses = 1, int DefaultUses = 1, int MinExpiryMinutes = 15, int MaxExpiryMinutes = 10080,
    int DefaultExpiryMinutes = 10080, int DailyLimit = 5, bool? Approval = null,
    bool RequireDiscord = false, SeerrDesired? Seerr = null, Guid? AuthorizedBy = null);
public sealed record InvitationUserSetting(Guid UserId, bool? Allowed = null, Guid? ProfileId = null);
public sealed record InvitationPolicy(int Version = 1, bool DefaultAllowed = false,
    Guid? DefaultProfileId = null, bool DefaultApproval = true, bool MandatoryApproval = false)
{
    public InvitationProfile[] Profiles { get; init; } = [];
    public InvitationUserSetting[] Users { get; init; } = [];
}
public sealed record InvitationEffective(bool Allowed, bool Administrator, Guid? ProfileId);

/// <summary>Versioned protected policy. Mutations are audited and fenced by the Hub revision.</summary>
public sealed class InvitationPolicyService(HubStore store, CommandGate commands, InvitationOwnerService owners,
    IInvitationDirectory directory, TimeProvider clock)
{
    internal const string Key = "invites.policy.v1";
    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public static InvitationPolicy Parse(JsonElement json) => json.Deserialize<InvitationPolicy>(Json) ?? throw new HubException("invalid_request", "Missing invitation policy");

    public Task<InvitationPolicy?> ReadAsync(CancellationToken ct = default)
        => store.ReadAsync((db, token) => ReadAsync(db, token), ct);

    public Task<(InvitationPolicy? Settings, long Revision)> ReadSnapshotAsync(CancellationToken ct) =>
        store.ReadAsync(async (db, token) =>
        {
            var settings = await ReadAsync(db, token);
            var revision = await db.State.Select(state => state.Revision).SingleAsync(token);
            return (settings, revision);
        }, ct);

    internal async Task<InvitationPolicy?> ReadAsync(AccountHubDbContext db, CancellationToken ct)
    {
        var row = await db.Secrets.FindAsync([Key], ct);
        if (row is null)
        {
            if (await db.Commands.AnyAsync(x => x.Operation == "invites.policy.saved", ct))
                throw new HubException("invite_policy_invalid", "Restore the original invitation policy; do not reset it");
            return null; // Published configuration is still owned by InviteDefaultsService until explicit setup.
        }
        var value = JsonSerializer.Deserialize<InvitationPolicy>(store.Protection.CreateProtector("AccountHub.IntegrationSecret.v1", Key).Unprotect(row.Ciphertext), Json)
            ?? throw new HubException("invite_policy_invalid", "Invitation policy is unreadable");
        Validate(value);
        return value;
    }

    public static void Validate(InvitationPolicy value)
    {
        if (value.Version != 1 || value.Profiles is null || value.Users is null || value.Profiles.Length > 100 || value.Users.Length > 10000 ||
            value.Profiles.Any(p => p is null) || value.Users.Any(u => u is null) ||
            value.Profiles.Select(p => p.Id).Distinct().Count() != value.Profiles.Length ||
            value.Users.Select(u => u.UserId).Distinct().Count() != value.Users.Length)
            throw new HubException("invalid_request", "Unsupported or oversized invitation policy");
        var ids = value.Profiles.Select(p => p.Id).ToHashSet();
        if (value.DefaultProfileId is { } global && !ids.Contains(global) ||
            value.Users.Any(u => u.UserId == Guid.Empty || u.ProfileId is { } id && !ids.Contains(id)))
            throw new HubException("invalid_request", "Select an existing invitation profile");
        foreach (var p in value.Profiles)
        {
            if (p.Id == Guid.Empty || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 80 || p.Name.Any(char.IsControl) || p.GroupId == Guid.Empty ||
                p.MinUses < 1 || p.MaxUses > 100 || p.MinUses > p.DefaultUses || p.DefaultUses > p.MaxUses ||
                p.MinExpiryMinutes < 15 || p.MaxExpiryMinutes > 43200 || p.MinExpiryMinutes > p.DefaultExpiryMinutes || p.DefaultExpiryMinutes > p.MaxExpiryMinutes || p.DailyLimit is < 1 or > 20)
                throw new HubException("invalid_request", "Invalid invitation profile limits");
            if (p.Seerr is { } desired)
            {
                if (desired.MovieQuota is null || desired.TvQuota is null) throw new HubException("invalid_request", "Seerr quotas are required");
                SeerrLifecycle.Validate(desired);
            }
        }
    }

    public InvitationNativeUser RequireNative(Guid actor)
        => directory.Find(actor) is { Enabled: true } user ? user : throw new HubException("forbidden", "A current enabled native account is required");

    public InvitationEffective Effective(Guid actor, InvitationPolicy value, bool? templateAllowed = null)
    {
        var native = RequireNative(actor);
        var setting = value.Users.SingleOrDefault(u => u.UserId == actor);
        return new(InvitationAuthority.CanCreate(native.Enabled, native.Administrator, templateAllowed ?? value.DefaultAllowed, setting?.Allowed),
            native.Administrator, setting?.ProfileId ?? value.DefaultProfileId);
    }

    public async Task<InvitationEffective?> EffectiveAsync(Guid actor, CancellationToken ct = default)
    {
        var value = await ReadAsync(ct);
        return value is null ? null : Effective(actor, value);
    }

    public async Task<JsonElement> SaveAsync(Guid actor, Guid command, long revision, InvitationPolicy value,
        Func<CancellationToken, Task> authorize, CancellationToken ct = default)
    {
        Validate(value);
        var owner = await owners.ReadAsync(ct) ?? throw new HubException("owner_required", "Confirm the invitation owner first");
        return await commands.ExecuteAsync(actor, "invites.policy.saved", command, revision, value, authorize, async (db, token) =>
        {
            if (!RequireNative(actor).Administrator) throw new HubException("forbidden", "Native administrator required");
            var previous = await ReadAsync(db, token) ?? new InvitationPolicy();
            // The global ordinary-user default never changes an administrator's effective permission.
            // Explicit overrides for administrators, including one's own, are owner-only.
            foreach (var id in previous.Users.Select(u => u.UserId).Concat(value.Users.Select(u => u.UserId)).Distinct())
            {
                if (directory.Find(id) is null && value.Users.SingleOrDefault(u => u.UserId == id) != previous.Users.SingleOrDefault(u => u.UserId == id))
                    throw new HubException("invalid_request", "Select an existing native user");
                var before = previous.Users.SingleOrDefault(u => u.UserId == id)?.Allowed;
                var after = value.Users.SingleOrDefault(u => u.UserId == id)?.Allowed;
                if (before != after && !InvitationAuthority.CanChangePermission(actor, true, true, owner, id, directory.Find(id)?.Administrator == true))
                    throw new HubException("forbidden", "Only the owner may change administrator invitation permission");
            }
            var row = await db.Secrets.FindAsync([Key], token);
            if (row is null) { row = new IntegrationSecret { Name = Key }; db.Secrets.Add(row); }
            // Never trust a request-body authorizer. A current native administrator owns this policy commit.
            var saved = value with { Profiles = value.Profiles.Select(p => p with { AuthorizedBy = actor }).ToArray() };
            row.Ciphertext = store.Protect(Key, JsonSerializer.Serialize(saved, Json));
            row.UpdatedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
            return JsonSerializer.SerializeToElement(new { status = "saved" });
        }, ct);
    }
}
