namespace DeletionQueue.Core;

public static class QueueMigrations
{
    // 1.0 upgrade from published state schema 2.
    // Store.Write commits the complete step atomically before advancing the seal.
    public static void UpgradeToV3(QueueState state)
    {
        if (state.Schema != 2) throw new QueueException("InvalidSchemaTransition");
        foreach (var p in state.Proposals.Where(p => p.Claim is null && p.FilesDeletedAt is null))
        {
            // The published Seerr target does not prove an exact native file or season
            // scope. Retain the old request for withdrawal/history, not for dispatch.
            if (!p.Terminal && p.Target.ArrTarget is null && !p.Target.RequestOnly)
                p.HistoricalMediaReviewVersion = 1;
            foreach (var (user, consent) in p.Consents.ToArray())
                if (consent.Answer == Answer.No && consent.RejectionUntil is null)
                    p.Consents[user] = consent with { RejectionUntil = consent.At.AddDays(state.Policy.RejectionDays) };
        }
        // Preserve answers, snapshots, existing floors, approvals, identity and claims.
        // Validate the independently versioned connections. Metadata credentials
        // from the published rules store confer no destructive opt-in.
        _ = state.Arr.Get(ArrSource.Radarr);
        _ = state.Arr.Get(ArrSource.Sonarr);
        state.RequestWorkflows ??= Workflows.WorkflowPresets.FromPolicy(state.Policy);
        Workflows.WorkflowGraphRules.Validate(state.RequestWorkflows);
        state.Schema = 3;
    }

    // The automatic rule inventory must be read from its published store before
    // this authenticated write. No rule-store change is needed for this step.
    public static void UpgradeToV4(QueueState state, IEnumerable<(string RuleId, string HandlerId)> automatic)
    {
        if (state.Schema != 3 || state.RuleWorkflows is not null) throw new QueueException("InvalidSchemaTransition");
        var published = state.RequestWorkflows ?? Workflows.WorkflowPresets.FromPolicy(state.Policy);
        var owned = Workflows.RuleWorkflows.FromPublished(published, automatic);
        foreach (var proposal in state.Proposals.Where(proposal => !proposal.Terminal && proposal.Claim is null &&
                     proposal.FilesDeletedAt is null && proposal.Contributions.Count > 0 && proposal.Workflow is not null))
        {
            var selected = Workflows.RequestContributions.Selection(state, proposal).Origin;
            var matches = proposal.Contributions.Where(origin => origin.Active && origin.HandlerId == proposal.Workflow!.HandlerId).ToArray();
            var previousOwner = selected is not null && selected.HandlerId == proposal.Workflow!.HandlerId
                ? selected : matches.Length == 1 ? matches[0] : null;
            var retainedOwners = proposal.Contributions.Where(origin => origin.Active && proposal.RetainedHandlers.ContainsKey(origin.HandlerId))
                .GroupBy(origin => origin.HandlerId)
                .Where(group => group.Count() == 1)
                .Select(group => group.Single()).ToHashSet();
            for (var i = 0; i < proposal.Contributions.Count; i++)
            {
                var origin = proposal.Contributions[i];
                if (!origin.Active || origin == previousOwner || (origin.EntryPointId ?? origin.RuleId) is not { } ruleId ||
                    owned.PublishedGroup(origin) != origin.HandlerId || retainedOwners.Contains(origin)) continue;
                proposal.Contributions[i] = origin with { HandlerId = Workflows.RuleWorkflows.BindingId(origin.Kind, ruleId) };
            }
        }
        foreach (var review in state.AutomaticSubmissionReviews.Where(review => review.Status == "pending"))
        {
            var rule = owned.Automatic.SingleOrDefault(rule => rule.RuleId == review.RuleId);
            if (rule is { Enabled: true } && rule.PublishedWorkflowId == review.HandlerId)
            {
                var graph = published.Handlers.Single(workflow => workflow.Id == review.HandlerId).Graph;
                review.HandlerId = Workflows.RuleWorkflows.BindingId(Workflows.RequestContributionKind.Automatic, review.RuleId);
                review.WorkflowExecutionFingerprint = Workflows.WorkflowGraphRules.ExecutionFingerprint(graph);
                review.Version = 2;
            }
            else
                review.Status = "superseded";
            review.Revision++;
        }
        state.RequestWorkflows = published;
        state.RuleWorkflows = owned;
        state.Schema = 4;
    }
}
