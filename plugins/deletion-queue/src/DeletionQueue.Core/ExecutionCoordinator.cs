namespace DeletionQueue.Core;

public sealed record ExecutionPreflight(EvaluationEvidence Evidence, long ProposalRevision)
{
    public long? ActivityGeneration { get; init; }
}
public sealed record DeletionProof(string Fingerprint, string Evidence);

public interface IExecutionGateway
{
    Workflows.WorkflowContext? ClaimContext(QueueState state, Proposal proposal, DateTimeOffset now) => null;
    Task VerifyEffectContractAsync(Proposal proposal, CancellationToken cancellationToken) => Task.CompletedTask;
    Task<ExecutionPreflight> PreflightAsync(Proposal proposal, CancellationToken cancellationToken);
    Task<bool> AnchorClaimAsync(ExecutionClaim claim, CancellationToken cancellationToken);
    Task<bool> RecheckBeforeDispatchAsync(Proposal proposal, CancellationToken cancellationToken);
    Task DeleteOnceAsync(Proposal proposal, CancellationToken cancellationToken);
    Task DeleteOnceAsync(Proposal proposal, Action starting, CancellationToken cancellationToken)
    {
        starting();
        return DeleteOnceAsync(proposal, cancellationToken);
    }
    Task<DeletionProof?> InspectOutcomeAsync(Proposal proposal, CancellationToken cancellationToken);
}

/// <summary>One durable claim per destructive attempt; uncertain outcomes are never resent.</summary>
public sealed class ExecutionCoordinator(IStateStore store, IExecutionGateway gateway, TimeProvider clock)
{
    public Task ExecuteAsync(Guid id, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(id, cancellationToken, null);

    public sealed record ReviewedExecution(Guid CommandId, Guid ActorId, long Revision, string Snapshot,
        Action<Proposal> RequireAccess);

    public Task ExecuteReviewedAsync(Guid id, ReviewedExecution review, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(id, cancellationToken, review ?? throw new ArgumentNullException(nameof(review)));

    private async Task ExecuteCoreAsync(Guid id, CancellationToken cancellationToken, ReviewedExecution? review)
    {
        void RequireReview(QueueState state, Proposal candidate)
        {
            if (review is null) return;
            if (review.CommandId == Guid.Empty || review.ActorId == Guid.Empty || candidate.Status != ProposalStatus.Ready ||
                candidate.Revision != review.Revision || QueueRules.AdministratorSnapshot(state,candidate) != review.Snapshot ||
                candidate.Target.ArrTarget is null || !ArrRemovalRules.ExecutionEnabled(state,candidate.Target))
                throw new QueueException("RevisionChanged");
            review.RequireAccess(candidate);
        }
        var snapshot = store.Read();
        var proposal = QueueRules.Find(snapshot, id);
        RequireReview(snapshot, proposal);
        if (proposal.Claim is not null) throw new QueueException("ClaimAlreadyConsumed");
        if (QueueRules.HistoricalMediaNeedsReview(proposal)) throw new QueueException("HistoricalTargetReviewRequired");
        await gateway.VerifyEffectContractAsync(proposal, cancellationToken);
        var preflight = await gateway.PreflightAsync(proposal, cancellationToken);
        if (preflight.ProposalRevision != proposal.Revision) throw new QueueException("RevisionChanged");
        var claim = store.Write(review?.CommandId ?? Guid.NewGuid(), review?.ActorId.ToString() ?? "scheduler", "ExecutionClaimed", state => {
            var now = clock.GetUtcNow();
            var candidate = QueueRules.Find(state, id);
            RequireReview(state, candidate);
            if (candidate.Revision != preflight.ProposalRevision) throw new QueueException("RevisionChanged");
            // Refresh observations before constructing host-owned workflow facts.
            QueueRules.Evaluate(state, candidate, preflight.Evidence, now);
            var context = gateway.ClaimContext(state, candidate, now);
            var current=QueueRules.Claim(state,id,preflight.ProposalRevision,preflight.Evidence,now,context) with { ActivityGeneration=preflight.ActivityGeneration };
            QueueRules.Find(state,id).Claim=current;return current;
        });
        var dispatchStarted = false;
        try
        {
            proposal = QueueRules.Find(store.Read(), id);
            if (!await gateway.AnchorClaimAsync(claim, cancellationToken) ||
                !await gateway.RecheckBeforeDispatchAsync(proposal, cancellationToken))
                throw new QueueException("DispatchVerificationFailed");
            cancellationToken.ThrowIfCancellationRequested();
            review?.RequireAccess(proposal);
            await gateway.DeleteOnceAsync(proposal, () => dispatchStarted = true, cancellationToken);
            var proof = await gateway.InspectOutcomeAsync(proposal, cancellationToken);
            if (proof is null) throw new QueueException("OutcomeUnverified");
            store.Write(Guid.NewGuid(), "executor", "FilesDeleted", state =>
            { QueueRules.FilesDeleted(state, id, proof.Fingerprint, proof.Evidence, clock.GetUtcNow()); return true; });
        }
        catch
        {
            // A storage/integrity failure here is allowed to propagate; the durable claim still forbids a retry.
            var current = QueueRules.Find(store.Read(), id);
            // Arr records a separate claim before each provider mutation. Seerr
            // has no such second boundary, so only trust the local preflight.
            if (current.Claim?.Id != claim.Id || current.Status != ProposalStatus.Claimed) return;
            var stopped = !dispatchStarted || (current.Target.ArrTarget is not null && current.ArrExecution is null);
            store.Write(Guid.NewGuid(), "executor", stopped ? "DispatchStopped" : "ExecutionUncertain", state =>
            {
                var live = QueueRules.Find(state, id);
                if (live.Claim?.Id != claim.Id || live.Status != ProposalStatus.Claimed) throw new QueueException("InvalidCheckpoint");
                if (stopped) QueueRules.StopBeforeDispatch(live, clock.GetUtcNow());
                else QueueRules.Uncertain(state, id);
                return true;
            });
            return;
        }
        store.Write(Guid.NewGuid(), "executor", "MonitoringCleanupNotApplicable", state =>
        { QueueRules.Complete(state, id, clock.GetUtcNow()); return true; });
    }

    public void RecoverClaims()
    {
        var pending = store.Read().Proposals.Where(p => p.Status == ProposalStatus.Claimed)
            .ToDictionary(p => p.Id, p => p.Claim?.Id);
        if (pending.Count == 0) return;
        store.Write(Guid.NewGuid(), "recovery", "ExecutionRecovered", state =>
        {
            foreach (var p in state.Proposals)
                if (p.Status == ProposalStatus.Claimed && pending.TryGetValue(p.Id, out var claim) && p.Claim?.Id == claim)
                {
                    if (p.Target.ArrTarget is not null && p.ArrExecution is null)
                        QueueRules.StopBeforeDispatch(p, clock.GetUtcNow());
                    else QueueRules.Uncertain(state, p.Id);
                }
            return true;
        });
    }

    // An explicit admin command, never a monitoring GET. It performs no deletion.
    public async Task ReconcileAsync(Guid id, CancellationToken cancellationToken)
    {
        var p = QueueRules.Find(store.Read(), id);
        if (p.Status != ProposalStatus.Uncertain) throw new QueueException("NotUncertain");
        var proof = await gateway.InspectOutcomeAsync(p, cancellationToken);
        if (proof is null)
        {
            var current = QueueRules.Find(store.Read(), id);
            if (current.Claim?.Id == p.Claim?.Id && current.Status == ProposalStatus.Blocked &&
                current.Reason == "RemovalIncomplete") return;
            throw new QueueException("OutcomeUnverified");
        }
        store.Write(Guid.NewGuid(), "reconciliation", "FilesDeleted", state =>
        { QueueRules.FilesDeleted(state, id, proof.Fingerprint, proof.Evidence, clock.GetUtcNow()); return true; });
    }
}
