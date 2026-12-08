using AccountHub.Api;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;

namespace Jellyfin.Plugin.DeletionQueue;

// Shares the existing notification worker. Inbox publication is idempotent under
// the persisted event ID; receipt reads never resend a provider delivery.
public sealed class WorkflowInboxDispatcher(QueueRuntime runtime, RequestWorkflowService workflows, NotificationsClient notifications,
    TimeProvider clock)
{
    public async Task<DateTimeOffset?> DeliverAsync(CancellationToken ct, QueueState? snapshot = null)
    {
        if (!notifications.InboxReceiptsAvailable) return null;
        var now = clock.GetUtcNow();
        var pending = (snapshot ?? runtime.Read()).Proposals.Where(p => RequestWorkflowService.Mutable(p) && p.Workflow is not null)
            .SelectMany(p => p.Workflow!.Runtime.Notifications.Values
                .Where(n => n.InboxCreatedAt is null || n.SeenAt is null)
                .Select(n => (Request: p.Id, Notice: n.Id, DueAt:
                    (n.InboxCreatedAt is null ? n.NextAttemptAt : n.NextReceiptAt) ?? DateTimeOffset.MinValue)))
            .OrderBy(n => n.DueAt).Take(20).ToArray();
        if (pending.Length == 0) return null;
        if (pending[0].DueAt > now) return pending[0].DueAt;
        foreach (var key in pending.TakeWhile(n => n.DueAt <= now))
        {
            ct.ThrowIfCancellationRequested();
            var state = runtime.Read();
            if (!state.Hub.HubIntegrationEnabled) return null;
            var proposal = QueueRules.Find(state, key.Request);
            if (proposal.Workflow?.Runtime.Notifications.GetValueOrDefault(key.Notice.ToString("D")) is not { } intent ||
                !RequestWorkflowService.Mutable(proposal)) continue;
            try
            {
                if (!workflows.RecipientCurrent(state, proposal, intent)) { Retry(key.Request, key.Notice); continue; }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(10));
                var query = new NotificationReceiptQuery(1, "deletion-queue", intent.Id, intent.UserId);
                var receipt = await notifications.InboxReceiptAsync(query, deadline.Token);
                if (receipt?.Status != "created" && intent.PublishedAt is null)
                {
                    var response = await notifications.PublishAsync(Event(proposal, intent), deadline.Token);
                    if (response is not { } envelope || !envelope.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                        throw new InvalidOperationException("Inbox publication was not acknowledged");
                    Update(key.Request, key.Notice, (p, n) => n.PublishedAt ??= clock.GetUtcNow());
                    receipt = await notifications.InboxReceiptAsync(query, deadline.Token);
                }
                if (receipt is { Status: "created", InboxCreatedAt: { } created })
                {
                    Update(key.Request, key.Notice, (p, n) =>
                    {
                        var before = (n.InboxCreatedAt, n.SeenAt);
                        WorkflowNotifications.ObserveInbox(p.Workflow!.Runtime, new(p.Id, p.Target.Fingerprint, clock.GetUtcNow()), n.Id, created, receipt.SeenAt);
                        if (before != (n.InboxCreatedAt, n.SeenAt)) p.Revision++;
                    });
                }
                else Retry(key.Request, key.Notice);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                if (!runtime.Available) throw;
                Retry(key.Request, key.Notice);
            }
        }
        return clock.GetUtcNow().AddSeconds(5);
    }

    private void Retry(Guid request, Guid notice) => runtime.Write(Guid.NewGuid(), "workflow-inbox", "WorkflowInboxDeferred", state =>
    {
        var p = QueueRules.Find(state, request);
        if (!RequestWorkflowService.Mutable(p) || p.Workflow?.Runtime.Notifications.GetValueOrDefault(notice.ToString("D")) is not { } n) return false;
        // Scheduling is not inbox creation, consent or delivery authority. Requiring
        // a currently available recipient here would pin invalid intents to the
        // front of every bounded batch and starve independent eligible recipients.
        var context = new WorkflowContext(p.Id, p.Target.Fingerprint, clock.GetUtcNow());
        if (n.InboxCreatedAt is null) WorkflowNotifications.RetryLater(p.Workflow!.Runtime, context, notice, Random.Shared.NextDouble());
        else n.NextReceiptAt = context.Now.AddMinutes(1);
        return true;
    });

    private void Update(Guid request, Guid notice, Action<Proposal, WorkflowNotificationIntent> update)
    {
        runtime.Write(Guid.NewGuid(), "workflow-inbox", "WorkflowInboxObserved", state =>
        {
            var proposal = QueueRules.Find(state, request);
            if (proposal.Workflow?.Runtime.Notifications.GetValueOrDefault(notice.ToString("D")) is not { } current || !workflows.RecipientCurrent(state, proposal, current)) return false;
            update(proposal, current); return true;
        });
    }

    internal static NotificationEvent Event(Proposal proposal, WorkflowNotificationIntent intent) => new(1, intent.Id, "deletion-queue", "proposal.workflow", "info",
        string.IsNullOrWhiteSpace(intent.Title) ? "Removal request" : intent.Title,
        string.IsNullOrWhiteSpace(intent.Text) ? "Review this removal request." : intent.Text, [intent.UserId], false, intent.CreatedAt,
        Link: "#/home?deletionQueueProposal=" + proposal.Id.ToString("D"), DedupeKey: "deletionqueue:workflow:" + intent.Id.ToString("D"), CorrelationId: proposal.Id,
        Metadata: new() { ["proposalId"] = proposal.Id.ToString("D"), ["workflowNotificationId"] = intent.Id.ToString("D"), ["imageItemId"] = proposal.Target.JellyfinItemId.ToString("D") });
}
