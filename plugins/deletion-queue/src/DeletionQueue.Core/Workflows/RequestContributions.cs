namespace DeletionQueue.Core.Workflows;

public enum RequestContributionKind { Manual, Automatic }

// Origins are not consent or administrator approval. Inactive origins are kept
// for history and cannot silently consume another origin's independent request.
public sealed record RequestContribution(string Id, RequestContributionKind Kind, Guid UserId, string HandlerId, DateTimeOffset AddedAt)
{
    public int Version { get; init; } = 1;
    public string? RuleId { get; init; }
    public string? EntryPointId { get; init; }
    public bool Active { get; init; } = true;
    public DateTimeOffset? RemovedAt { get; init; }
    public DateTimeOffset? NoMatchSince { get; init; }
    public long? NoMatchRuleRevision { get; init; }
    public bool NoMatchExpired { get; init; }
}

public sealed record ContributionSelection(RequestContribution? Origin, string? Problem);
public sealed record ContributionChange(DateTimeOffset At, RequestContribution Previous)
{
    public int Version { get; init; } = 1;
}

public static class RequestContributions
{
    public static string? AuthorityKey(RequestContribution? origin) => origin is null ? null :
        $"{origin.Id}|{origin.Kind}|{origin.UserId:D}|{origin.HandlerId}";
    public static ContributionSelection Selection(QueueState state, Proposal proposal)
    {
        if (proposal.Contributions.Count == 0) return new(null, null); // Historical path, never guessed adopted.
        var active = proposal.Contributions.Where(c => c.Active && c.NoMatchSince is null).ToArray();
        if (active.Length == 0) return new(null, proposal.Contributions.Any(c => c.Active)
            ? "AutomaticRuleVerificationRequired" : "WorkflowNoActiveContributions");
        var handlers = active.ToDictionary(origin => origin.Id, origin => RequestWorkflowRules.Resolve(state, origin.HandlerId, origin));
        if (handlers.Values.Any(handler => handler is null)) return new(null, "WorkflowHandlerUnavailable");
        int Priority(RequestContribution c) => c.Kind == RequestContributionKind.Manual
            ? handlers[c.Id]!.ManualPriority : handlers[c.Id]!.AutomaticPriority;
        var maximum = active.Max(Priority);
        var winners = active.Where(c => Priority(c) == maximum).ToArray();
        var winner = winners.OrderBy(c => c.Kind).ThenBy(c => c.Id, StringComparer.Ordinal).First();
        if (winners.Select(c => c.HandlerId).Distinct().Count() > 1 &&
            !EquivalentPublishedWorkflows(state.RuleWorkflows, winners, handlers, winner))
            return new(null, "WorkflowHandlerPriorityConflict");
        return new(winner, handlers[winner.Id]!.Enabled ? null : "WorkflowHandlerUnavailable");
    }

    private static bool EquivalentPublishedWorkflows(RuleWorkflows? workflows, RequestContribution[] winners,
        Dictionary<string, RequestHandler?> resolved, RequestContribution first)
    {
        if (workflows?.PublishedGroup(first) is not { } group || winners.Any(origin => workflows.PublishedGroup(origin) != group))
            return false;
        var workflow = resolved[first.Id]!;
        var fingerprint = WorkflowGraphRules.ExecutionFingerprint(workflow.Graph);
        return winners.All(origin => resolved[origin.Id] is { } candidate && candidate.Enabled == workflow.Enabled &&
            WorkflowGraphRules.ExecutionFingerprint(candidate.Graph) == fingerprint);
    }
    public static bool RequiresRule(QueueState state, Proposal proposal) => proposal.Contributions.Count == 0
        ? proposal.RequiresAutomaticRuleValidation : Selection(state, proposal).Origin?.Kind == RequestContributionKind.Automatic;

    public static void Add(QueueState state, Proposal proposal, RequestContribution origin)
    {
        RequireMutable(proposal);
        var now = origin.AddedAt;
        if (RequestWorkflowRules.Resolve(state, origin.HandlerId, origin) is not { Enabled: true })
            throw new QueueException("WorkflowHandlerUnavailable");
        // Never reinterpret a historical request as a new native workflow merely
        // because another origin happens to match it.
        if (proposal.Workflow is null) throw new QueueException("HistoricalTargetReviewRequired");
        var previous = proposal.Contributions.SingleOrDefault(c => c.Id == origin.Id);
        if (previous == origin) return;
        if (previous is not null && previous.Active && previous.Kind == origin.Kind && previous.UserId == origin.UserId &&
            previous.HandlerId == origin.HandlerId && previous.RuleId == origin.RuleId && previous.EntryPointId == origin.EntryPointId) return;
        if (previous is null && proposal.Contributions.Count >= 1050) throw new QueueException("ContributionCapacityReached");
        if (previous is not null)
        {
            Remember(proposal, previous, origin.AddedAt);
            proposal.Contributions.Remove(previous);
            origin = origin with { AddedAt = previous.AddedAt };
        }
        proposal.Contributions.Add(origin);
        proposal.Revision++;
        Select(state, proposal, now);
    }

    public static void Remove(QueueState state, Proposal proposal, string id, DateTimeOffset now)
    {
        RequireMutable(proposal);
        var index = proposal.Contributions.FindIndex(c => c.Id == id && c.Active);
        if (index < 0) return;
        Remember(proposal, proposal.Contributions[index], now);
        proposal.Contributions[index] = proposal.Contributions[index] with { Active = false, RemovedAt = now };
        proposal.Revision++;
        Select(state, proposal, now);
    }

    public static void RemoveDisabledRules(QueueState state, Proposal proposal, Guid actor, IReadOnlySet<string> enabledRules, DateTimeOffset now)
    {
        RequireMutable(proposal);
        foreach (var origin in proposal.Contributions.Where(c => c.Active && c.Kind == RequestContributionKind.Automatic &&
            (c.UserId != actor || !enabledRules.Contains(c.RuleId!))).ToArray())
            Remove(state, proposal, origin.Id, now);
    }

    public static void ObserveRules(QueueState state, Proposal proposal, long expectedRevision, long ruleRevision,
        IReadOnlyDictionary<string, (bool Matches, int Days)> observations, DateTimeOffset now)
    {
        if (proposal.Revision != expectedRevision) throw new QueueException("RevisionChanged");
        RequireMutable(proposal);
        if (!state.ClockHealthy) return;
        var changed = false;
        for (var i = 0; i < proposal.Contributions.Count; i++)
        {
            var origin = proposal.Contributions[i];
            if (!origin.Active || origin.RuleId is not { } rule || !observations.TryGetValue(rule, out var observed)) continue;
            var since = origin.NoMatchRuleRevision == ruleRevision ? origin.NoMatchSince ?? now : now;
            if (since > now) continue;
            var next = observed.Matches
                ? origin with { NoMatchSince = null, NoMatchRuleRevision = null }
                : origin with { NoMatchSince = since, NoMatchRuleRevision = ruleRevision };
            if (!observed.Matches && (now - since).TotalDays >= observed.Days)
                next = next with { Active = false, RemovedAt = now, NoMatchExpired = true };
            if (next == origin) continue;
            if (next.Active != origin.Active) Remember(proposal, origin, now);
            proposal.Contributions[i] = next;
            if (!observed.Matches && state.Presentation.RulePresentation is { } intents)
            {
                var key = $"{rule}:{proposal.Target.JellyfinItemId:N}";
                if (intents.TryGetValue(key, out var intent) && intent.ActorId == origin.UserId && intent.RuleRevision == ruleRevision)
                    intents.Remove(key);
            }
            changed = true;
        }
        if (!changed) return;
        proposal.Revision++;
        if (proposal.Contributions.All(c => !c.Active))
        {
            proposal.Status = ProposalStatus.Expired;
            proposal.Reason = "AutomaticRuleNoMatchExpired";
            proposal.ClosedAt = now;
            proposal.ClosedCheckpoint = "workflow";
            proposal.NotBefore = null;
            proposal.EligibleSince = null;
        }
        else Select(state, proposal, now);
    }

    // Legacy receipts without matching queue history remain authoritative. A
    // receipt can be bypassed only for an explicitly expired origin; a new
    // proposal or reactivated origin immediately closes that exception.
    public static bool CanReplaceReceipt(Proposal? latest, string ruleId) =>
        latest is not null && latest.Claim is null && latest.FilesDeletedAt is null &&
        latest.Status == ProposalStatus.Expired && latest.Reason == "AutomaticRuleNoMatchExpired" &&
        latest.Contributions.Any(c => c.RuleId == ruleId && !c.Active && c.NoMatchSince is not null &&
            c.RemovedAt is not null && c.NoMatchRuleRevision is not null && c.NoMatchExpired);

    public static Proposal? LatestForRule(QueueState state, Guid itemId, string ruleId) =>
        state.Proposals.LastOrDefault(p => p.Target.JellyfinItemId == itemId &&
            (p.AutomaticRuleId == ruleId || p.Contributions.Any(c => c.RuleId == ruleId)));

    public static IEnumerable<string> SubmittedRules(Proposal proposal)
    {
        if (proposal.AutomaticRuleId is { } rule) yield return rule;
        foreach (var origin in proposal.Contributions)
            if (origin.RuleId is { } originRule && originRule != proposal.AutomaticRuleId)
                yield return originRule;
    }

    public static ContributionSelection Select(QueueState state, Proposal proposal, DateTimeOffset now)
    {
        var selected = Selection(state, proposal);
        if (proposal.Contributions.Count == 0 || proposal.Claim is not null || proposal.Terminal) return selected;
        if (selected.Problem is not null)
        {
            if (proposal.Workflow is { } blocked)
            {
                blocked.Problem = selected.Problem; blocked.Outcome = WorkflowOutcome.Pending; blocked.EvaluatedAt = now;
                blocked.RemovePulses = []; blocked.PulseContribution = null;
                if (selected.Problem == "AutomaticRuleVerificationRequired")
                {
                    blocked.Runtime.DelayStarts.Clear();
                    blocked.Runtime.PulseLatches.Clear();
                    blocked.PresentationNodes = null;
                    blocked.ArtworkValues = null;
                }
            }
            proposal.Status = ProposalStatus.Blocked; proposal.Reason = selected.Problem;
            proposal.NotBefore = null; proposal.EligibleSince = null;
            return selected;
        }
        var winner = selected.Origin!;
        if (proposal.Workflow?.HandlerId != winner.HandlerId)
        {
            if (proposal.Workflow is { } prior) proposal.RetainedHandlers[prior.HandlerId] = prior;
            if (proposal.RetainedHandlers.Remove(winner.HandlerId, out var retained))
            {
                // Answers and immutable inbox/history survive switching. Time and
                // transient pulse eligibility do not run while a handler is inactive.
                retained.Runtime.DelayStarts.Clear(); retained.Runtime.PulseLatches.Clear();
                retained.RemovePulses = []; retained.PulseContribution = null;
                retained.Outcome = WorkflowOutcome.Pending; retained.EvaluatedAt = null; retained.Problem = null;
                proposal.Workflow = retained;
            }
            else proposal.Workflow = NewBinding(state, proposal, winner.HandlerId, winner.EntryPointId, now);
            proposal.EligibleSince = null; proposal.NotBefore = null;
            proposal.Status = ProposalStatus.Blocked; proposal.Reason = "WorkflowEvaluationRequired";
        }
        return selected;
    }

    internal static RequestWorkflowState NewBinding(QueueState state, Proposal proposal, string handlerId, string? entryPointId, DateTimeOffset now) => new()
    {
        HandlerId = handlerId, EntryPointId = entryPointId, ConfigurationRevision = RequestWorkflowRules.ConfigurationRevision(state)!.Value, BoundAt = now,
        Runtime = new() { RequestId = proposal.Id, TargetFingerprint = proposal.Target.Fingerprint, NoticeNamespace = handlerId }
    };

    private static void RequireMutable(Proposal proposal)
    {
        if (proposal.Terminal || proposal.Claim is not null || proposal.FilesDeletedAt is not null ||
            proposal.Status is not (ProposalStatus.Blocked or ProposalStatus.Waiting or ProposalStatus.Ready))
            throw new QueueException("AlreadyClaimed");
    }

    private static void Remember(Proposal proposal, RequestContribution previous, DateTimeOffset now)
    {
        if (proposal.ContributionHistory.Count >= 10000) throw new QueueException("ContributionHistoryCapacityReached");
        proposal.ContributionHistory.Add(new(now, previous));
    }

    public static void Validate(Proposal proposal)
    {
        if (proposal.Contributions is null || proposal.RetainedHandlers is null || proposal.ContributionHistory is null ||
            proposal.ContributionHistory.Count > 10000 || proposal.Contributions.Count > 1050 ||
            proposal.RetainedHandlers.Count > 50 || proposal.Contributions.Any(c => c is null) ||
            proposal.Contributions.Select(c => c.Id).Distinct().Count() != proposal.Contributions.Count ||
            proposal.Contributions.Any(Invalid) ||
            proposal.ContributionHistory.Any(h => h is null || h.Version != 1 || h.Previous is null || Invalid(h.Previous) || h.At < h.Previous.AddedAt || h.At < h.Previous.RemovedAt) ||
            proposal.RetainedHandlers.Any(p => p.Value is null || p.Key != p.Value.HandlerId || p.Key == proposal.Workflow?.HandlerId))
            throw new QueueException("InvalidRequestContributions");
    }

    private static bool Invalid(RequestContribution c) => c.Version != 1 || !Enum.IsDefined(c.Kind) || c.UserId == Guid.Empty ||
                (c.NoMatchSince is null) != (c.NoMatchRuleRevision is null) || c.NoMatchRuleRevision < 0 ||
                c.NoMatchSince < c.AddedAt || c.NoMatchSince > c.RemovedAt ||
                c.NoMatchSince is not null && c.Kind != RequestContributionKind.Automatic ||
                c.NoMatchExpired && (c.Active || c.NoMatchSince is null) ||
                !WorkflowGraphRules.Identifier(c.HandlerId) || c.Kind == RequestContributionKind.Automatic &&
                    (!WorkflowGraphRules.Identifier(c.RuleId) || c.Id != "automatic-" + c.RuleId || c.EntryPointId is not null) ||
                c.Kind == RequestContributionKind.Manual &&
                    (c.RuleId is not null || c.Id != "manual-" + c.UserId.ToString("N") || c.EntryPointId is not null && !WorkflowGraphRules.Identifier(c.EntryPointId)) ||
                c.Active == (c.RemovedAt is not null) || c.RemovedAt < c.AddedAt;
}
