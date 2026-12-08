using AccountHub.Api;
using AccountHub.Core;
using Microsoft.Extensions.Hosting;

namespace AccountHub;

/// <summary>Publishes private, credential-free notices and erases unopened links on expiry.</summary>
public sealed class InviteInboxWorker(HubStore store, InviteOnboardingService invites, HubHost host,
    NotificationsClient notifications, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan? delay = null;
            try
            {
                if (!store.Ready)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    continue;
                }
                var expiresAt = await invites.ExpireInboxLinksAsync(stoppingToken);
                if (expiresAt is { } expiry)
                    delay = TimeSpan.FromMilliseconds(Math.Max(1, expiry - clock.GetUtcNow().ToUnixTimeMilliseconds()));
                // Provider installation changes only on restart. There is no idle probe.
                if (notifications.InboxReceiptsAvailable)
                {
                    var pending = await invites.PendingInboxLinksAsync(stoppingToken);
                    var failed = false;
                    foreach (var notice in pending)
                    {
                        try { await PublishAsync(notice, stoppingToken); }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                        catch { failed = true; }
                    }
                    failures = failed ? Math.Min(failures + 1, 6) : 0;
                    if (failed || pending.Length >= 20)
                    {
                        var retry = failed ? Backoff(failures) : TimeSpan.FromSeconds(1);
                        delay = delay is null || retry < delay ? retry : delay;
                    }
                }
                await invites.WaitForInboxLinkChangeAsync(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch
            {
                failures = Math.Min(failures + 1, 6);
                await Task.Delay(Backoff(failures), stoppingToken);
            }
        }
    }

    private async Task PublishAsync(InviteLinkNotice notice, CancellationToken ct)
    {
        if (!await host.UserExistsAsync(notice.RecipientUserId, ct))
        {
            await invites.DiscardUndeliverableInboxLinkAsync(notice.Id, ct);
            return;
        }
        var entry = new NotificationEvent(1, notice.Id, "account-hub", InvitationNotificationCommands.LinkType, "info",
            "Signup link ready", "Signup link for your invitation.",
            [notice.RecipientUserId], false, DateTimeOffset.FromUnixTimeMilliseconds(notice.CreatedAt),
            CorrelationId: notice.InviteId);
        await notifications.PublishRequiredAsync(entry, ct);
        await invites.MarkInboxLinkPublishedAsync(notice.Id, ct);
    }

    private static TimeSpan Backoff(int failures) => TimeSpan.FromSeconds(Math.Min(300, 5 * (1 << failures)) + Random.Shared.Next(1, 6));
}
