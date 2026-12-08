namespace DeletionQueue.Core.Workflows;

public static class WorkflowNotifications
{
    // Invoke only after an idempotent producer confirms durable inbox creation;
    // inbox and push delivery adapters do not mutate consent independently.
    public static bool InboxCreated(WorkflowRuntimeState state, WorkflowContext context, Guid notificationId)
    {
        WorkflowEvaluator.ValidateState(state, context);
        if (!context.ActiveAndUnclaimed) throw new QueueException("WorkflowNotMutable");
        if (!state.Notifications.TryGetValue(notificationId.ToString("D"), out var notification)) throw new QueueException("WorkflowNotificationUnavailable");
        if (notification.InboxCreatedAt is not null) return false;
        notification.InboxCreatedAt = context.Now;
        notification.NextAttemptAt = null;
        return true;
    }

    // Caller identity/access must be verified natively by the host before this
    // domain operation. Notification IDs themselves are not bearer authorization.
    public static void Respond(WorkflowRuntimeState state, WorkflowContext context, Guid notificationId, Guid caller, Answer answer)
    {
        var recipient = RequireRecipient(state, context, notificationId, caller);
        if (!Enum.IsDefined(answer)) throw new QueueException("InvalidAnswer");
        recipient.Answer = answer;
        recipient.AnsweredAt = context.Now;
        state.Notifications[notificationId.ToString("D")].SeenAt ??= context.Now;
    }

    public static void Seen(WorkflowRuntimeState state, WorkflowContext context, Guid notificationId, Guid caller)
    {
        _ = RequireRecipient(state, context, notificationId, caller);
        state.Notifications[notificationId.ToString("D")].SeenAt ??= context.Now;
    }

    public static void ObserveInbox(WorkflowRuntimeState state, WorkflowContext context, Guid id, DateTimeOffset createdAt, DateTimeOffset? seenAt)
    {
        // Trusted Notifications receipt only, never browser-supplied timestamps.
        WorkflowEvaluator.ValidateState(state, context);
        if (!context.ActiveAndUnclaimed) throw new QueueException("WorkflowNotMutable");
        if (!state.Notifications.TryGetValue(id.ToString("D"), out var notice)) throw new QueueException("WorkflowNotificationUnavailable");
        InboxCreated(state, context, id);
        notice.InboxCreatedAt = createdAt;
        if (seenAt is { } observed) notice.SeenAt ??= observed;
        notice.NextReceiptAt = seenAt is null ? context.Now.AddMinutes(1) : null;
    }

    internal static Dictionary<(string Block, Guid User, string Scope), (int Count, DateTimeOffset? SeenAt)> ConsentReceipts(WorkflowRuntimeState state) =>
        state.Notifications.Values.Where(n => n.Kind == WorkflowNoticeKind.Consent && n.InboxCreatedAt is not null)
            .GroupBy(n => (n.ConsentBlockId!, n.UserId, n.ConsentScopeFingerprint))
            .ToDictionary(g => g.Key, g => (g.Count(), g.Min(n => n.SeenAt)));

    private static WorkflowRecipientState RequireRecipient(WorkflowRuntimeState state, WorkflowContext context, Guid id, Guid caller)
    {
        WorkflowEvaluator.ValidateState(state, context);
        if (!context.ActiveAndUnclaimed) throw new QueueException("WorkflowNotMutable");
        if (caller == Guid.Empty || !state.Notifications.TryGetValue(id.ToString("D"), out var notification) ||
            notification.UserId != caller || notification.Kind != WorkflowNoticeKind.Consent || notification.InboxCreatedAt is null)
            throw new QueueException("WorkflowNotificationUnavailable");
        return state.Consents[notification.ConsentBlockId!].Recipients[caller];
    }

    public static void RetryLater(WorkflowRuntimeState state, WorkflowContext context, Guid id, double jitter, TimeSpan? retryAfter = null)
    {
        WorkflowEvaluator.ValidateState(state, context);
        if (!context.ActiveAndUnclaimed) throw new QueueException("WorkflowNotMutable");
        if (!double.IsFinite(jitter) || jitter is < 0 or > 1 || !state.Notifications.TryGetValue(id.ToString("D"), out var notification))
            throw new QueueException("InvalidWorkflowRetry");
        if (notification.InboxCreatedAt is not null) return;
        notification.Attempts = Math.Min(1000000, notification.Attempts + 1);
        var seconds = Math.Min(3600, 5 * Math.Pow(2, Math.Min(notification.Attempts - 1, 10))) * (0.75 + 0.25 * jitter);
        if (retryAfter is { } delay) seconds = Math.Max(seconds, Math.Clamp(delay.TotalSeconds, 0, 86400));
        notification.NextAttemptAt = context.Now.AddSeconds(seconds);
    }

    public static WorkflowNotificationIntent[] Due(WorkflowRuntimeState state, WorkflowContext context, int take = 20)
    {
        WorkflowEvaluator.ValidateState(state, context);
        if (take is < 1 or > 100) throw new QueueException("InvalidWorkflowRetry");
        if (!context.ActiveAndUnclaimed) return [];
        return state.Notifications.Values.Where(n => n.InboxCreatedAt is null && (n.NextAttemptAt is null || n.NextAttemptAt <= context.Now))
            .OrderBy(n => n.NextAttemptAt ?? n.CreatedAt).ThenBy(n => n.Id).Take(take).ToArray();
    }
}
