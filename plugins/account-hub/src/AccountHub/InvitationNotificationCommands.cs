using System.Text.Json;
using AccountHub.Api;
using AccountHub.Core;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;

namespace AccountHub;

public sealed class InvitationNotificationCommands(HubStore store, IUserManager users, TimeProvider clock, InviteOnboardingService invites)
{
    public const string NotificationType = "account.invite.requested";
    public const string LinkType = "account.invite.link";

    public async Task<string> ProjectAsync(Guid userId, string eventJson, string? commandJson, CancellationToken ct)
    {
        // Decisions require the real native browser session and Hub's proof flow.
        if (commandJson is not null) throw new HubException("forbidden", "Decide through Account Hub");
        var entry = JsonSerializer.Deserialize<NotificationEvent>(eventJson, Contract.Json);
        var user = users.GetUserById(userId);
        if (entry is not { Source: "account-hub" } || user is null || user.HasPermission(PermissionKind.IsDisabled)) return "[]";
        if (entry is { Type: LinkType, AdminOnly: false })
        {
            if (!await invites.CanRevealLinkAsync(userId, entry.EventId, ct)) return "[]";
            return Contract.Serialize(new NotificationCommand[]
            {
                new("reveal", "View link once", 0, entry.EventId.ToString("D")) { Interactive = true }
            });
        }
        if (entry is not { Type: NotificationType, AdminOnly: true } ||
            entry.Metadata?.GetValueOrDefault("approvalSnapshot") is not { } snapshot ||
            !user.HasPermission(PermissionKind.IsAdministrator))
            return "[]";
        var invite = await store.ReadAsync((db, token) => db.OnboardingInvites.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == entry.EventId && i.Status == "pending_approval", token), ct);
        if (invite is null || invite.ExpiresAt <= clock.GetUtcNow().ToUnixTimeMilliseconds() ||
            snapshot != InviteOnboardingService.ApprovalSnapshot(invite)) return "[]";
        return Contract.Serialize(new NotificationCommand[]
        {
            new("approve", "Accept", 0, snapshot) { Interactive = true },
            new("deny", "Reject", 0, snapshot) { Interactive = true }
        });
    }
}
