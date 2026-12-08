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
}
