using DeletionQueue.Core;

namespace DeletionQueue.Infrastructure;

public interface IArrExecutionClient
{
    Task VerifyTargetAsync(ArrRemovalTarget target, CancellationToken ct);
    Task UnmonitorOnceAsync(ArrRemovalTarget target, Func<ArrEffect, CancellationToken, Task> claim, CancellationToken ct);
    Task DeleteFileOnceAsync(ArrRemovalTarget target, int fileId, Func<ArrEffect, CancellationToken, Task> claim, CancellationToken ct);
    Task DeleteRecordOnceAsync(ArrRemovalTarget target, bool deleteFiles, Func<ArrEffect, CancellationToken, Task> claim, CancellationToken ct);
    Task<bool> IsUnmonitoredAsync(ArrRemovalTarget target, CancellationToken ct);
    Task<bool> IsFileAbsentAsync(ArrRemovalTarget target, int fileId, CancellationToken ct);
    Task<bool> IsRecordAbsentAsync(ArrRemovalTarget target, CancellationToken ct);
}

// Host authorization is deliberately separate from Arr HTTP. It must recheck live
// native identity, exact mapping, handler/policy, opt-in and activity where required.
// This component cannot turn a stored request or an HTTP receipt into authority.
public sealed class ArrExecutionCoordinator(IStateStore store,
    Func<QueueState, Proposal, CancellationToken, Task<IArrExecutionClient>> selectClient, TimeProvider clock)
{
    public const string TransportObservationChanged = "ArrTransportObservationChanged";

    public ArrExecutionCoordinator(IStateStore store, IArrExecutionClient client, TimeProvider clock)
        : this(store, (_, _, _) => Task.FromResult(client), clock) { }

    public async Task ExecuteAsync(Guid id, Func<Proposal, CancellationToken, Task> authorize, CancellationToken ct,
        Action<QueueState, Proposal>? verifyClaim = null)
    {
        ArgumentNullException.ThrowIfNull(authorize);
        var initial = QueueRules.Find(store.Read(), id);
        ArrExecutionRules.Validate(initial);
        if (initial.Status != ProposalStatus.Claimed || initial.Claim is not { } execution || initial.ArrExecution is not null ||
            initial.Target.ArrTarget is not { } target || execution.TargetFingerprint != initial.Target.Fingerprint)
            throw new QueueException("ArrExecutionAlreadyStartedOrUnclaimed");
        try { await ExecutePlanAsync(id, initial, execution, target, authorize, ct, verifyClaim); }
        catch
        {
            // No provider mutation is allowed before the first effect claim.
            store.Write(Guid.NewGuid(), "arr-executor", "ArrExecutionStopped", state =>
            {
                var current = QueueRules.Find(state, id);
                if (current.Claim?.Id == execution.Id && current.Status == ProposalStatus.Claimed)
                {
                    if (current.ArrExecution is null) QueueRules.StopBeforeDispatch(current, clock.GetUtcNow());
                    else QueueRules.Uncertain(state, id);
                }
                return true;
            });
            throw;
        }
    }

    private async Task ExecutePlanAsync(Guid id, Proposal initial, ExecutionClaim execution, ArrRemovalTarget target,
        Func<Proposal, CancellationToken, Task> authorize, CancellationToken ct, Action<QueueState, Proposal>? verifyClaim)
    {
        await authorize(initial, ct);
        var client = await selectClient(store.Read(), initial, ct);
        await client.VerifyTargetAsync(target, ct);
        foreach (var effect in ArrExecutionRules.Plan(target))
        {
            ArrEffectClaim? claimed = null;
            async Task Claim(ArrEffect actual, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (actual.Kind != effect.Kind || actual.FileId != effect.FileId || ArrRemovalRules.Fingerprint(actual.Target) != ArrRemovalRules.Fingerprint(target))
                    throw new QueueException("ArrTargetMismatch");
                var live = QueueRules.Find(store.Read(), id);
                await authorize(live, token);
                token.ThrowIfCancellationRequested();
                claimed = store.Write(Guid.NewGuid(), "arr-executor", "ArrEffectClaimed", state =>
                {
                    var current = QueueRules.Find(state, id);
                    if (current.Revision != live.Revision) throw new QueueException("RevisionChanged");
                    verifyClaim?.Invoke(state, current);
                    return ArrExecutionRules.Claim(current, execution.Id, actual, clock.GetUtcNow());
                });
            }
            // A transport edit can stale the reads for an effect while they are in
            // flight. Re-read on the current transport only before a claim exists.
            for (var attempt = 1; ; attempt++)
            {
                var state = store.Read();
                client = await selectClient(state, QueueRules.Find(state, id), ct);
                try
                {
                    switch (effect.Kind)
                    {
                        case ArrEffectKind.Unmonitor: await client.UnmonitorOnceAsync(target, Claim, ct); break;
                        case ArrEffectKind.DeleteFile: await client.DeleteFileOnceAsync(target, effect.FileId!.Value, Claim, ct); break;
                        case ArrEffectKind.DeleteRecord: await client.DeleteRecordOnceAsync(target, false, Claim, ct); break;
                        default: throw new QueueException("InvalidArrExecution");
                    }
                    break;
                }
                catch (QueueException ex) when (ex.Code == TransportObservationChanged && claimed is null && attempt < 3)
                {
                    // No effect was claimed or sent, so only the verification reads repeat.
                }
            }
            if (claimed is null || !await InspectAsync(client, effect, ct)) throw new QueueException("ArrOutcomeUnverified");
            store.Write(Guid.NewGuid(), "arr-executor", "ArrEffectConfirmed", state =>
            {
                ArrExecutionRules.Confirm(QueueRules.Find(state, id), execution.Id, claimed.Id, clock.GetUtcNow());
                return true;
            });
        }
    }

    // Explicit read-only reconciliation. Even a confirmed prefix does NOT resume
    // dispatch. Missing later claims stay missing; an operator cannot replay them.
    public async Task<bool> ReconcileAsync(Guid id, CancellationToken ct)
    {
        var state = store.Read();
        var proposal = QueueRules.Find(state, id);
        ArrExecutionRules.Validate(proposal);
        if (proposal.Status != ProposalStatus.Uncertain || proposal.ArrExecution is not { } execution || proposal.Target.ArrTarget is not { } target)
            throw new QueueException("NotUncertain");
        if (execution.Effects.LastOrDefault() is { Status: ArrEffectStatus.Claimed } pending)
        {
            // The reviewed status endpoints do not identify a provider's durable
            // installation. Unlike a file/monitoring check, this lookup has no
            // surviving parent record to anchor it. A different empty instance
            // can report the same 404 and empty result after a lost reply.
            if (pending.Kind == ArrEffectKind.DeleteRecord) return false;
            var client = await selectClient(state, proposal, ct);
            if (!await InspectAsync(client, new(pending.Kind, target, pending.FileId), ct)) return false;
            store.Write(Guid.NewGuid(), "arr-reconciliation", "ArrEffectConfirmed", current =>
            {
                var live = QueueRules.Find(current, id);
                ArrExecutionRules.Confirm(live, execution.ExecutionClaimId, pending.Id, clock.GetUtcNow());
                if (!ArrExecutionRules.Complete(live)) QueueRules.Uncertain(current, id);
                return true;
            });
        }
        return ArrExecutionRules.Complete(QueueRules.Find(store.Read(), id));
    }

    private static Task<bool> InspectAsync(IArrExecutionClient client, ArrEffect effect, CancellationToken ct) => effect.Kind switch
    {
        ArrEffectKind.Unmonitor => client.IsUnmonitoredAsync(effect.Target, ct),
        ArrEffectKind.DeleteFile => client.IsFileAbsentAsync(effect.Target, effect.FileId!.Value, ct),
        ArrEffectKind.DeleteRecord => client.IsRecordAbsentAsync(effect.Target, ct),
        _ => throw new QueueException("InvalidArrExecution")
    };
}
