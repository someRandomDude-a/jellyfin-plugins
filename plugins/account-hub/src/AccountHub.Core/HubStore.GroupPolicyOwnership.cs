using System.Text.Json;
using AccountHub.Core.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core;

public sealed record GroupPolicyOwnership(int Version, bool Established);

public sealed partial class HubStore
{
    private const string GroupOwnershipName = "internal.groupPolicyOwnership";
    private static GroupPolicyOwnership ParseGroupOwnership(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var revision) || revision != 1 ||
                !root.TryGetProperty("established", out var established) || established.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new JsonException();
            return new(1, established.GetBoolean());
        }
        catch (JsonException) { throw new HubException("group_storage_recovery_required", "Group ownership format is unsupported; restore matching original storage and binaries", true); }
    }

    public async Task<GroupPolicyOwnership?> ReadGroupPolicyOwnershipAsync(CancellationToken ct = default)
    {
        var text = await ReadSecretAsync(GroupOwnershipName, ct);
        return text is null ? null : ParseGroupOwnership(text);
    }

    // This witness lives outside the group's tables/history. A committed first-use
    // reservation may resume an empty migration; an established witness may never do so.
    public Task RecordGroupPolicyOwnershipAsync(bool established, CancellationToken ct = default) => WriteAsync(async (db, token) =>
    {
        var old = await db.Secrets.FindAsync([GroupOwnershipName], token);
        if (old is not null && ParseGroupOwnership(Protector(GroupOwnershipName).Unprotect(old.Ciphertext)).Established)
            return true; // Never downgrade the witness.
        if (old is null)
        {
            old = new IntegrationSecret { Name = GroupOwnershipName };
            db.Secrets.Add(old);
        }
        old.Ciphertext = Protector(GroupOwnershipName).Protect(CanonicalJson.Serialize(new GroupPolicyOwnership(1, established)));
        old.UpdatedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        return true;
    }, ct);

    public Task<bool> HasGroupPolicyEvidenceAsync(CancellationToken ct = default) => ReadAsync(async (db, token) =>
        await db.Commands.AnyAsync(x => x.Operation.StartsWith("group-policy."), token) ||
        await db.Audit.AnyAsync(x => x.EventJson.Contains("\"eventType\":\"user.policy.") || x.EventJson.Contains("\"eventType\":\"group-policy."), token) ||
        await db.OnboardingInvites.AnyAsync(x => x.GroupId != null, token), ct);

    public Task<bool> InvitationUsesTemplateAsync(Guid id, CancellationToken ct = default) => ReadAsync(async (db, token) =>
    {
        var key = id.ToString("D");
        if (await db.OnboardingInvites.AnyAsync(invite => invite.GroupId == key &&
            (invite.Status == "active" || invite.Status == "pending_approval"), token)) return true;
        var policy = await db.Secrets.FindAsync([InvitationPolicyService.Key], token);
        if (policy is not null)
        {
            var settings = JsonSerializer.Deserialize<InvitationPolicy>(Protector(policy.Name).Unprotect(policy.Ciphertext), InvitationPolicyService.Json)
                ?? throw new HubException("invite_policy_invalid", "Invitation policy is unreadable");
            InvitationPolicyService.Validate(settings);
            if (settings.Profiles.Any(profile => profile.GroupId == id)) return true;
        }
        var defaults = await db.Secrets.FindAsync([InviteDefaultsService.Key], token);
        return defaults is not null && JsonSerializer.Deserialize<InviteDefaults>(Protector(defaults.Name).Unprotect(defaults.Ciphertext))?.DefaultGroupId == id;
    }, ct);
}
