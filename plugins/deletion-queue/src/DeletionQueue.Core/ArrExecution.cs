namespace DeletionQueue.Core;

public enum ArrEffectStatus { Claimed, Confirmed }

// A successful HTTP response is not outcome proof. Unconfirmed claims, including
// claims left by a process crash, can only be inspected, never dispatched again.
public sealed record ArrEffectClaim(Guid Id, ArrEffectKind Kind, int? FileId, DateTimeOffset At)
{
    public ArrEffectStatus Status { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
}

public sealed class ArrExecutionState
{
    public int Version { get; set; } = 1;
    public Guid ExecutionClaimId { get; set; }
    public string TargetFingerprint { get; set; } = "";
    public List<ArrEffectClaim> Effects { get; set; } = [];
}

public static class ArrExecutionRules
{
    public static ArrEffect[] Plan(ArrRemovalTarget target)
    {
        ArrRemovalRules.Validate(target);
        return [new(ArrEffectKind.Unmonitor, target),
            .. target.Files.OrderBy(f => f.Id).Select(f => new ArrEffect(ArrEffectKind.DeleteFile, target, f.Id)),
            .. target.Scope == ArrScope.Season ? Array.Empty<ArrEffect>() : [new ArrEffect(ArrEffectKind.DeleteRecord, target)]];
    }

    public static void Validate(Proposal proposal)
    {
        if (proposal.ArrExecution is not { } execution) return;
        if (execution.Version != 1 || proposal.Claim is null || proposal.Target.ArrTarget is not { } target ||
            execution.ExecutionClaimId != proposal.Claim.Id || proposal.Claim.TargetFingerprint != proposal.Target.Fingerprint ||
            proposal.Target.Fingerprint != MediaIdentity.Fingerprint(proposal.Target) ||
            execution.TargetFingerprint != ArrRemovalRules.Fingerprint(target) || execution.Effects is null)
            throw new QueueException("InvalidArrExecution");
        var plan = Plan(target);
        if (execution.Effects.Count > plan.Length) throw new QueueException("InvalidArrExecution");
        for (var i = 0; i < execution.Effects.Count; i++)
        {
            var effect = execution.Effects[i];
            if (effect is null || effect.Id == Guid.Empty || !Enum.IsDefined(effect.Status) ||
                effect.Kind != plan[i].Kind || effect.FileId != plan[i].FileId ||
                (effect.Status == ArrEffectStatus.Confirmed) != effect.ConfirmedAt.HasValue || effect.ConfirmedAt < effect.At ||
                i < execution.Effects.Count - 1 && effect.Status != ArrEffectStatus.Confirmed)
                throw new QueueException("InvalidArrExecution");
        }
        if (execution.Effects.Select(e => e.Id).Distinct().Count() != execution.Effects.Count)
            throw new QueueException("InvalidArrExecution");
    }

    public static ArrEffectClaim Claim(Proposal proposal, Guid executionClaimId, ArrEffect effect, DateTimeOffset now)
    {
        Validate(proposal);
        if (proposal.Status != ProposalStatus.Claimed || proposal.Claim?.Id != executionClaimId || proposal.Terminal ||
            proposal.FilesDeletedAt is not null || proposal.Target.ArrTarget is not { } target ||
            ArrRemovalRules.Fingerprint(target) != ArrRemovalRules.Fingerprint(effect.Target))
            throw new QueueException("ArrDispatchNotAuthorized");
        proposal.ArrExecution ??= new() { ExecutionClaimId = executionClaimId, TargetFingerprint = ArrRemovalRules.Fingerprint(target) };
        var execution = proposal.ArrExecution;
        var plan = Plan(target);
        if (execution.Effects.Any(e => e.Kind == effect.Kind && e.FileId == effect.FileId)) throw new QueueException("ArrEffectAlreadyClaimed");
        if (execution.Effects.Count >= plan.Length || execution.Effects.Any(e => e.Status != ArrEffectStatus.Confirmed) ||
            plan[execution.Effects.Count].Kind != effect.Kind || plan[execution.Effects.Count].FileId != effect.FileId)
            throw new QueueException("ArrEffectPrerequisiteRequired");
        var claim = new ArrEffectClaim(Guid.NewGuid(), effect.Kind, effect.FileId, now);
        execution.Effects.Add(claim);
        return claim;
    }

    public static void Confirm(Proposal proposal, Guid executionClaimId, Guid effectClaimId, DateTimeOffset now)
    {
        Validate(proposal);
        if (proposal.Claim?.Id != executionClaimId || proposal.Status is not (ProposalStatus.Claimed or ProposalStatus.Uncertain) ||
            proposal.ArrExecution?.Effects.LastOrDefault() is not { } effect || effect.Id != effectClaimId || now < effect.At)
            throw new QueueException("InvalidArrExecution");
        effect.Status = ArrEffectStatus.Confirmed;
        effect.ConfirmedAt ??= now;
    }

    public static bool Complete(Proposal proposal)
    {
        Validate(proposal);
        return proposal.ArrExecution is { } execution && proposal.Target.ArrTarget is { } target &&
            execution.Effects.Count == Plan(target).Length && execution.Effects.All(e => e.Status == ArrEffectStatus.Confirmed);
    }
}
