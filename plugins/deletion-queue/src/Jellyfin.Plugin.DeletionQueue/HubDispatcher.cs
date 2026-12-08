using AccountHub.Api;
using DeletionQueue.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class HubDispatcher(QueueRuntime runtime, AccountHubClient client, HubAvailability availability,
    TimeProvider clock, ILogger<HubDispatcher> logger, NotificationsClient notifications, WorkflowInboxDispatcher? workflows = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var healthAt = DateTimeOffset.MinValue;
        var workAt = DateTimeOffset.MinValue;
        var integrationEnabled = false;
        var receiptsReady = false;
        var warned = false;
        try
        {
            while (!stoppingToken.IsCancellationRequested && runtime.Available)
            {
                try
                {
                    var now = clock.GetUtcNow();
                    var changed = runtime.HubChanges.TryRead(out _);
                    var state = changed || now >= workAt ? runtime.Read() : null;
                    var enabled = state?.Hub.HubIntegrationEnabled ?? integrationEnabled;
                    if (enabled != integrationEnabled || now >= healthAt)
                    {
                        var ready = enabled && await notifications.ReadyForRegisteredTypesAsync(requireUpsert: true, ct: stoppingToken);
                        var receipts = ready && workflows is not null && notifications.InboxReceiptsAvailable;
                        if (receipts != receiptsReady) state ??= runtime.Read();
                        availability.Set(ready);
                        receiptsReady = receipts;
                        integrationEnabled = enabled;
                        // Dependency health is independent of the outbox. A steady
                        // health check does not reopen the authenticated store.
                        healthAt = clock.GetUtcNow().AddMinutes(1);
                    }
                    if (state is not null)
                    {
                        now = clock.GetUtcNow();
                        var due = state.Outbox.Where(e => DueAt(e) <= now).Take(10).Select(e => e.EventId).ToHashSet();
                        if (due.Count > 0) await DeliverAsync(due, now, stoppingToken);
                        var inboxAt = receiptsReady ? await workflows!.DeliverAsync(stoppingToken, state) : null;
                        var outboxAt = due.Count > 0 ? clock.GetUtcNow().AddSeconds(5) : state.Outbox.Min(DueAt);
                        workAt = Earlier(outboxAt ?? DateTimeOffset.MaxValue, inboxAt ?? DateTimeOffset.MaxValue);
                    }
                    warned = false;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    availability.Set(false);
                    receiptsReady = false;
                    if (!warned) logger.LogWarning("Request notification or audit processing was interrupted. Pending work remains in the queue.");
                    warned = true;
                    healthAt = workAt = clock.GetUtcNow().AddMinutes(1);
                }

                if (!runtime.Available) break;
                var delay = Earlier(healthAt, workAt) - clock.GetUtcNow();
                if (delay <= TimeSpan.Zero) continue;
                using var timer = new CancellationTokenSource(delay, clock);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timer.Token);
                try { if (!await runtime.HubChanges.WaitToReadAsync(wait.Token)) break; }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { availability.Set(false); }
    }

    private static DateTimeOffset Earlier(DateTimeOffset first, DateTimeOffset second) => first < second ? first : second;

    private static DateTimeOffset? DueAt(IntegrationEvent entry) => entry.Status switch
    {
        "pending" => entry.NextAttemptAt,
        "delivering" => entry.LeaseUntil,
        _ => null
    };

    private async Task DeliverAsync(HashSet<Guid> due, DateTimeOffset now, CancellationToken ct)
    {
        var lease = Guid.NewGuid();
        var (settings, batch) = runtime.Write(Guid.NewGuid(), "hub-delivery", "HubDeliveryLeased", state =>
        {
            var entries = state.Outbox.Where(e => due.Contains(e.EventId) && DueAt(e) <= now).ToArray();
            foreach (var entry in entries)
            {
                entry.Status = "delivering"; entry.LeaseId = lease; entry.LeaseUntil = now.AddMinutes(5);
            }
            return (state.Hub, entries);
        });
        if (batch.Length == 0) return;

        var results = new List<(Guid Id, string Result)>();
        try
        {
            foreach (var entry in batch)
            {
                ct.ThrowIfCancellationRequested();
                var audit = entry.Kind == "audit";
                var enabled = settings.HubIntegrationEnabled && (audit ? settings.PublishAudit :
                    settings.NotificationMode is NotificationMode.Auto or NotificationMode.Hub);
                var result = !enabled && !audit ? "rejected" : "unavailable";
                // Audit has its own acknowledgment path, independent of inbox health.
                if (enabled && (audit || availability.Ready))
                {
                    var upsert = false;
                    if (!audit)
                    {
                        using var payload = JsonDocument.Parse(entry.PayloadJson);
                        upsert = payload.RootElement.TryGetProperty("adminOnly", out var adminOnly) &&
                            (!adminOnly.GetBoolean() || payload.RootElement.TryGetProperty("type", out var type) &&
                                type.GetString() == "proposal.approval_required");
                    }
                    result = await client.PublishWithUpdateAsync(entry.Kind, entry.PayloadJson, ct, upsert);
                }
                results.Add((entry.EventId, result));
            }
        }
        finally
        {
            // Keep completed acknowledgments even if shutdown interrupts the
            // remaining batch. Unobserved entries retain their existing lease.
            if (results.Count > 0)
                runtime.Write(Guid.NewGuid(), "hub-delivery", "HubDeliveryAcknowledged", state =>
                {
                    var acknowledgedAt = clock.GetUtcNow();
                    foreach (var (id, result) in results) HubIntegration.Complete(state, id, lease, result, acknowledgedAt);
                    return true;
                });
        }
    }
}
