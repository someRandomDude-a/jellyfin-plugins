using AccountHub.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using AccountHub.Api;
using AccountHub.Groups;
using MediaBrowser.Controller.Library;

namespace AccountHub;

public sealed class InvitationWorkWorker(HubStore store, ProfileInvitationService profiles, InvitationSeerrQueue seerr,
    NotificationsClient notifications, IUserManager users, GroupPolicyService groups, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset? nextNotice = null, nextHandoff = null;
        var noticeFailures = 0;
        var handoffFailures = 0;
        var notificationsInstalled = notifications.Installed;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!store.Ready)
            {
                await store.WaitForInvitationWorkAsync(null, stoppingToken);
                continue;
            }
            if (notificationsInstalled && (nextNotice is null || clock.GetUtcNow() >= nextNotice))
            {
                try {
                    var fullBatch = await profiles.PublishApprovalAsync(PublishAsync, stoppingToken);
                    noticeFailures = 0;
                    nextNotice = fullBatch ? clock.GetUtcNow().AddSeconds(1) : null;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch { nextNotice = RetryAt(ref noticeFailures); }
            }
            // A committed signal can introduce an earlier handoff. Only a
            // failed storage/read cycle waits out its own backoff.
            if (handoffFailures == 0 || clock.GetUtcNow() >= nextHandoff)
            {
                try {
                    await seerr.TickAsync(stoppingToken);
                    var due = await seerr.NextDueAsync(stoppingToken);
                    nextHandoff = due is { } value ? DateTimeOffset.FromUnixTimeMilliseconds(value) : null;
                    handoffFailures = 0;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch { nextHandoff = RetryAt(ref handoffFailures); }
            }
            var next = nextNotice is null || nextHandoff < nextNotice ? nextHandoff : nextNotice;
            await store.WaitForInvitationWorkAsync(next is { } deadline
                ? TimeSpan.FromMilliseconds(Math.Max(1000, (deadline - clock.GetUtcNow()).TotalMilliseconds)) : null, stoppingToken);
        }

        DateTimeOffset RetryAt(ref int failures)
        {
            failures = Math.Min(failures + 1, 8);
            return clock.GetUtcNow().AddSeconds(Math.Min(3600, 15 * (1 << failures)) + Random.Shared.Next(1, 15));
        }
    }

    private async Task PublishAsync(Guid id, CancellationToken ct)
    {
        var invite = await store.ReadAsync((db, token) => db.OnboardingInvites.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == id && i.Status == "pending_approval", token), ct);
        if (invite is null || invite.ExpiresAt <= clock.GetUtcNow().ToUnixTimeMilliseconds()) return;
        var json = invite.ApprovalNoticeJson;
        if (json is null)
        {
            var snapshot = InviteOnboardingService.ApprovalSnapshot(invite);
            var creator = ShortLabel(users.GetUserById(invite.CreatedBy)?.Username ?? "Unknown user");
            var template = "Native defaults";
            if (Guid.TryParse(invite.GroupId, out var groupId))
            {
                try { template = ShortLabel((await groups.GroupAsync(groupId, ct)).Name); }
                catch (HubException) { template = "Saved access template"; }
            }
            var created = DateTimeOffset.FromUnixTimeMilliseconds(invite.CreatedAt);
            var expiry = invite.UnstartedLifetimeMinutes is { } lifetime
                ? $"{lifetime} min after opening the link" : $"{DateTimeOffset.FromUnixTimeMilliseconds(invite.ExpiresAt):u}";
            var details = $"Requested by: {creator}\nSignups: {invite.MaxUses}\nExpires: {expiry}\nAccess template: {template}";
            var entry = new NotificationEvent(1, id, "account-hub", InvitationNotificationCommands.NotificationType, "info",
                "Invitation request", "Awaiting approval", [], true, created,
                Link: $"web/index.html#/configurationpage?name=AccountHub&invite={id:D}",
                Metadata: new() { ["approvalSnapshot"] = snapshot }, Details: details);
            json = await profiles.FreezeApprovalNoticeAsync(id, snapshot, Contract.Serialize(entry), ct);
        }
        if (json is not null)
            await notifications.PublishRequiredAsync(JsonSerializer.Deserialize<NotificationEvent>(json, Contract.Json)!, ct);
    }

    private static string ShortLabel(string text) => new(text.Where(c => !char.IsControl(c)).Take(60).ToArray());
}
