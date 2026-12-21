namespace DeletionQueue.Core.Workflows;

public static class RequestWorkflowRules
{
    public static DateTimeOffset? NextDelay(QueueState state, Proposal proposal, DateTimeOffset now)
    {
        if (proposal.Terminal || proposal.Claim is not null || proposal.Workflow is not { } workflow ||
            workflow.Runtime.DelayStarts.Count == 0) return null;
        var handler = Resolve(state, workflow.HandlerId, RequestContributions.Selection(state, proposal).Origin);
        if (handler is not { Enabled: true } ||
            WorkflowGraphRules.ExecutionFingerprint(handler.Graph) != workflow.Runtime.ExecutionFingerprint) return null;
        return handler.Graph.Nodes.Where(n => n.Kind == WorkflowNodeKind.Delay && workflow.Runtime.DelayStarts.ContainsKey(n.Id))
            .Select(n => (DateTimeOffset?)workflow.Runtime.DelayStarts[n.Id].AddSeconds(n.DelaySeconds))
            .Where(end => end > now).Min();
    }

    public static long? ConfigurationRevision(QueueState state) => state.RuleWorkflows?.Revision ?? state.RequestWorkflows?.Revision;

    public static RequestHandler? Resolve(QueueState state, string workflowId, RequestContribution? origin)
    {
        if (state.RuleWorkflows is { } rules && origin is not null)
            return origin.HandlerId == workflowId ? rules.Resolve(origin, state.RequestWorkflows) : null;
        return state.RequestWorkflows?.Handlers.SingleOrDefault(workflow => workflow.Id == workflowId);
    }

    public static string? SafetyFailure(QueueState state, Proposal proposal, EvaluationEvidence evidence, DateTimeOffset now) =>
        !state.ClockHealthy ? "ClockUnverified" :
        state.Policy.Suspended ? "Suspended" :
        !evidence.OwnerAuthorized ? "OwnerNotAuthorized" :
        !evidence.TargetVerified ? "TargetVerificationRequired" :
        proposal.Contributions.Count > 0 && (RequestContributions.Selection(state, proposal).Problem is not null ||
            RequestContributions.AuthorityKey(RequestContributions.Selection(state, proposal).Origin) != evidence.WorkflowContributionId) ? "WorkflowContributionVerificationRequired" :
        RequestContributions.RequiresRule(state, proposal) && !evidence.AutomaticRuleVerified ? "AutomaticRuleVerificationRequired" :
        state.Activity.Any(a => a.Key == proposal.Target.ActivityKey && a.Sessions.Count > 0) ? "PlaybackActive" :
        !state.CoverageHealthy || state.LastHeartbeat is null || state.LastHeartbeat < now.AddMinutes(-2) ||
            !evidence.NativeHistoryVerified || !evidence.CompleteActivityScan ? "ActivityCoverageIncomplete" :
        !evidence.LocalCheckpointVerified ? "LocalCheckpointRequired" :
        !evidence.SeerrDelegationVerified ? "SeerrDelegationRequired" : null;

    // Called inside the authenticated request transaction. A stored Remove result
    // alone is never a grant; claim uses the current graph and current host facts.
    public static void Evaluate(QueueState state, Proposal proposal, WorkflowContext context, bool preparingClaim = false)
    {
        if (proposal.Workflow is not { } binding || !context.ActiveAndUnclaimed ||
            context.Preview || context.RequestId != proposal.Id || context.TargetFingerprint != proposal.Target.Fingerprint ||
            proposal.Terminal || proposal.Claim is not null || proposal.FilesDeletedAt is not null)
            throw new QueueException("WorkflowNotMutable");
        var selection = RequestContributions.Select(state, proposal, context.Now);
        if (selection.Problem is not null) return;
        binding = proposal.Workflow!;
        var handler = Resolve(state, binding.HandlerId, selection.Origin);
        var contribution = RequestContributions.AuthorityKey(selection.Origin);
        if (selection.Origin?.Kind == RequestContributionKind.Automatic && proposal.Contributions.Any(c => c.NoMatchSince is not null) &&
            (proposal.LastCheckedAt is not { } verifiedAt || verifiedAt > context.Now || verifiedAt < context.Now.AddMinutes(-2) ||
             proposal.LastCheckEvidence is not { AutomaticRuleVerified: true } verified || verified.WorkflowContributionId != contribution))
        {
            binding.Problem = "WorkflowEvidenceUnavailable";
            binding.Outcome = WorkflowOutcome.Pending;
            binding.PresentationNodes = null;
            binding.ArtworkValues = null;
            binding.RemovePulses = []; binding.PulseContribution = null;
            proposal.Status = ProposalStatus.Blocked;
            proposal.Reason = binding.Problem;
            return;
        }
        var replay = preparingClaim && binding.Outcome == WorkflowOutcome.Remove && binding.PulseContribution == contribution &&
            binding.EvaluatedAt is { } evaluated && evaluated <= context.Now && evaluated >= context.Now.AddMinutes(-2)
            ? binding.RemovePulses.ToHashSet(StringComparer.Ordinal) : null;
        binding.EvaluatedAt = context.Now;
        if (handler is not { Enabled: true })
        {
            binding.Problem = "WorkflowHandlerUnavailable"; binding.Outcome = WorkflowOutcome.Pending;
            binding.PresentationNodes = null;
            binding.ArtworkValues = null;
            binding.RemovePulses = []; binding.PulseContribution = null;
            proposal.Status = ProposalStatus.Blocked; proposal.Reason = binding.Problem;
            return;
        }
        var result = WorkflowEvaluator.Evaluate(handler.Graph, binding.Runtime, context, replay, false);
        foreach (var notice in result.NewNotifications)
            result.State.Notifications[notice.Id.ToString("D")] = notice with { Title = proposal.Target.Title[..Math.Min(200, proposal.Target.Title.Length)] };
        binding.Runtime = result.State; binding.Outcome = result.Outcome;
        binding.PresentationNodes = result.PresentationActions.Length > 0 && !state.Policy.Suspended &&
            proposal.LastCheckEvidence is { OwnerAuthorized: true, TargetVerified: true } presentationEvidence &&
            proposal.LastCheckedAt is { } presentationCheckedAt && presentationCheckedAt <= context.Now && presentationCheckedAt >= context.Now.AddMinutes(-2) &&
            (selection.Origin is null || presentationEvidence.WorkflowContributionId == contribution) &&
            (!RequestContributions.RequiresRule(state, proposal) || presentationEvidence.AutomaticRuleVerified)
            ? result.PresentationActions.Select(action => action.NodeId).ToArray() : null;
        var artwork = result.PresentationActions.Where(action => action.ArtworkValues is not null).ToArray();
        binding.ArtworkValues = binding.PresentationNodes is null || artwork.Length == 0 ? null :
            artwork.ToDictionary(action => action.NodeId, action => action.ArtworkValues!);
        binding.RemovePulses = result.Outcome == WorkflowOutcome.Remove ? result.EmittedPulses : [];
        binding.PulseContribution = binding.RemovePulses.Length > 0 ? contribution : null;
        binding.ConfigurationRevision = ConfigurationRevision(state)!.Value;
        binding.Problem = result.Trace.Any(t => t.Outputs.Values.Any(v => v.UnavailableReason?.StartsWith("Consent scope changed.", StringComparison.Ordinal) == true))
            ? "WorkflowConsentScopeChanged" : null;
        if (binding.Outcome == WorkflowOutcome.Cancel) { Cancel(proposal, context.Now); return; }
        var reason = proposal.LastCheckedAt is not { } checkedAt || checkedAt > context.Now || checkedAt < context.Now.AddMinutes(-2) || proposal.LastCheckEvidence is not { } evidence
            ? "WorkflowEvidenceUnavailable" : SafetyFailure(state, proposal, evidence, context.Now);
        // Unused unavailable branches do not veto an independently satisfied branch.
        proposal.Status = reason is null && binding.Outcome == WorkflowOutcome.Remove ? ProposalStatus.Ready : ProposalStatus.Blocked;
        proposal.Reason = reason ?? (proposal.Status == ProposalStatus.Ready ? "Ready" : "WorkflowPending");
    }

    // A semantic fingerprint match proves the limited equivalence we support:
    // cosmetic edits, reordering nodes/wires and reordering explicit user sets.
    // Other edits fail closed rather than being guessed equivalent.
    public static bool CanContinue(QueueState state, Proposal proposal, WorkflowContext context)
    {
        if (proposal.Claim?.Workflow is not { Version: 1 } proof || proposal.Workflow is not { } binding ||
            proposal.Status != ProposalStatus.Claimed || proposal.FilesDeletedAt is not null ||
            proof.HandlerId != binding.HandlerId || context.RequestId != proposal.Id ||
            context.TargetFingerprint != proposal.Target.Fingerprint || context.Now < proposal.Claim.At ||
            proposal.LastCheckedAt is not { } checkedAt || checkedAt > context.Now || checkedAt < context.Now.AddMinutes(-2) ||
            proposal.LastCheckEvidence is not { } evidence || SafetyFailure(state, proposal, evidence, context.Now) is not null) return false;
        var selection = RequestContributions.Selection(state, proposal);
        var handler = Resolve(state, proof.HandlerId, selection.Origin);
        if (selection.Problem is not null || selection.Origin is { } origin && origin.HandlerId != proof.HandlerId ||
            RequestContributions.AuthorityKey(selection.Origin) != proof.Contribution) return false;
        if (handler is not { Enabled: true } || binding.Runtime.ExecutionFingerprint != proof.ExecutionFingerprint ||
            WorkflowGraphRules.ExecutionFingerprint(handler.Graph) != proof.ExecutionFingerprint) return false;
        // Pure evaluation: never send notices, consume a pulse, reset a durable
        // timer or alter answers while checking an already-claimed operation.
        return WorkflowEvaluator.Evaluate(handler.Graph, binding.Runtime, context with { Preview = true, ActiveAndUnclaimed = true },
            proof.RemovePulses.ToHashSet(StringComparer.Ordinal), true).Outcome == WorkflowOutcome.Remove;
    }
    public static ManualEntryPoint? ManualEntry(QueueState state, Account caller)
    {
        if (state.RuleWorkflows is { } rules)
        {
            var rule = rules.SelectManual(caller, new HashSet<string>(StringComparer.Ordinal));
            if (rule is null || rule.Authority == ProposalAuthority.Denied) throw new QueueException("ManualEntryPointRequired");
            return new(rule.Id, RuleWorkflows.BindingId(RequestContributionKind.Manual, rule.Id), rule.Kind, rule.Priority)
            {
                Authority = rule.Authority, Enabled = rule.Enabled, Name = rule.Name, Description = rule.Description,
                Property = rule.Property, Users = rule.Users
            };
        }
        if (state.RequestWorkflows is null) return null;
        var entry = WorkflowGraphRules.SelectEntryPoint(state.RequestWorkflows, caller, new HashSet<string>(StringComparer.Ordinal));
        if (entry is null || entry.Authority == ProposalAuthority.Denied) throw new QueueException("ManualEntryPointRequired");
        return entry;
    }

    public static void Bind(QueueState state, Proposal proposal, string handlerId, string? entryPointId, DateTimeOffset now,
        RequestContribution? origin = null)
    {
        if (proposal.Workflow is not null || proposal.Claim is not null || proposal.Terminal) throw new QueueException("WorkflowAlreadyBound");
        if (Resolve(state, handlerId, origin) is not { Enabled: true }) throw new QueueException("WorkflowHandlerUnavailable");
        proposal.Workflow = RequestContributions.NewBinding(state, proposal, handlerId, entryPointId, now);
    }

    public static bool ManualAllowed(QueueState state, Account caller)
    {
        try { return ConfigurationRevision(state) is null || ManualEntry(state, caller) is not null; }
        catch (QueueException e) when (e.Code == "ManualEntryPointRequired") { return false; }
    }

    // Cancellation closes only unclaimed workflow work. It never clears proof,
    // notices, effect claims or an uncertain outcome, and never removes media.
    public static void Cancel(Proposal proposal, DateTimeOffset now)
    {
        if (proposal.Workflow is not { Outcome: WorkflowOutcome.Cancel } binding || binding.EvaluatedAt != now || binding.Problem == "WorkflowHandlerUnavailable" ||
            proposal.Terminal || proposal.Claim is not null || proposal.FilesDeletedAt is not null ||
            proposal.Status is not (ProposalStatus.Blocked or ProposalStatus.Waiting or ProposalStatus.Ready))
            throw new QueueException("WorkflowNotMutable");
        proposal.Status = ProposalStatus.Cancelled;
        proposal.Reason = "HandlerCancelled";
        proposal.ClosedCheckpoint = "workflow";
        proposal.ClosedAt = now;
        proposal.EligibleSince = null;
        proposal.NotBefore = null;
        proposal.Revision++;
    }

    public static void Validate(Proposal proposal)
    {
        RequestContributions.Validate(proposal);
        if (proposal.Claim?.Workflow is { } proof &&
            (proof.Version != 1 || proposal.Workflow is null || proof.HandlerId != proposal.Workflow.HandlerId ||
             !WorkflowGraphRules.Identifier(proof.HandlerId) || proof.ExecutionFingerprint is not { Length: 64 } ||
             !proof.ExecutionFingerprint.All(Uri.IsHexDigit) || proof.Contribution?.Length > 300 ||
             !PulsesValid(proof.RemovePulses, proposal.Workflow.Runtime))) throw new QueueException("InvalidWorkflowExecutionProof");
        foreach (var retained in proposal.RetainedHandlers.Values) ValidateBinding(proposal, retained);
        if (proposal.Workflow is { } active) ValidateBinding(proposal, active);
    }

    private static void ValidateBinding(Proposal proposal, RequestWorkflowState binding)
    {
        if (binding.Version != 1 || binding.Runtime is null || binding.Runtime.RequestId != proposal.Id || binding.Runtime.TargetFingerprint != proposal.Target.Fingerprint || !WorkflowGraphRules.Identifier(binding.HandlerId) ||
            binding.EntryPointId is not null && !WorkflowGraphRules.Identifier(binding.EntryPointId) || binding.ConfigurationRevision < 0 ||
            binding.Runtime.NoticeNamespace != "" && binding.Runtime.NoticeNamespace != binding.HandlerId ||
             !Enum.IsDefined(binding.Outcome) || binding.PulseContribution?.Length > 300 || !PulsesValid(binding.RemovePulses, binding.Runtime) ||
             binding.PresentationNodes is { } presentation && (presentation.Length > WorkflowGraphRules.MaximumNodes ||
                 presentation.Any(id => !WorkflowGraphRules.Identifier(id)) || presentation.Distinct(StringComparer.Ordinal).Count() != presentation.Length) ||
             binding.Problem is not (null or "WorkflowHandlerUnavailable" or "WorkflowEvidenceUnavailable" or "WorkflowConsentScopeChanged" or
                 "WorkflowNoActiveContributions" or "WorkflowHandlerPriorityConflict" or "AutomaticRuleVerificationRequired"))
            throw new QueueException("InvalidRequestWorkflowState");
        WorkflowEvaluator.ValidateState(binding.Runtime, new(proposal.Id, proposal.Target.Fingerprint, binding.BoundAt));
    }

    private static bool PulsesValid(string[] pulses, WorkflowRuntimeState runtime) =>
        pulses is not null && runtime?.PulseLatches is { } latches && pulses.Length <= latches.Count &&
        pulses.All(p => p is not null && latches.Contains(p)) && pulses.Distinct(StringComparer.Ordinal).Count() == pulses.Length;
}
