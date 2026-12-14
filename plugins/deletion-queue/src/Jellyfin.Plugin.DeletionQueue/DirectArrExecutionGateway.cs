using AccountHub.Api;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Jellyfin.Plugin.AutomaticDeletionRequests;
using DeletionQueue.Core.Workflows;

namespace Jellyfin.Plugin.DeletionQueue;

// The transport bridge preserves the existing policy for unbound requests.
// Neither this bridge nor its presence in DI enables the scheduled dispatch fence.
public sealed class DirectArrExecutionGateway(QueueRuntime runtime, ArrTargetResolver targets, LiveIdentity identity,
    ActivityInventory inventory, ActivityFence fence, TimeProvider clock, IArrClientFactory clients,
    AutomaticRuleValidationClient automaticRules, RuleStore rules, TargetResolver? intake = null, RequestWorkflowService? workflows = null) : IExecutionGateway
{
    private RequestWorkflowService? Workflows => workflows ?? (intake is null ? null : new(identity, intake, clock));
    public WorkflowContext? ClaimContext(QueueState state, Proposal proposal, DateTimeOffset now) =>
        proposal.Workflow is not null && Workflows is { } workflows ? workflows.Context(state, proposal) with { Now = now } : null;

    public async Task VerifyEffectContractAsync(Proposal proposal, CancellationToken ct)
    {
        var target = proposal.Target.ArrTarget ?? throw new QueueException("ArrNativeMappingUnverified");
        using var client = clients.Create(target.Source, runtime.Read().Arr.Get(target.Source));
        await client.RequireReviewedEffectContractAsync(ct);
    }

    public async Task<ExecutionPreflight> PreflightAsync(Proposal proposal, CancellationToken ct)
    {
        var generation = fence.Generation;
        var owner = identity.Account(proposal.OwnerId);
        var resolved = await targets.ResolveAsync(owner.Id, proposal.Target.JellyfinItemId, ct);
        var state = runtime.Read();
        var authorized = OwnerCurrent(state, proposal) && targets.Accessible(owner.Id, resolved) && await OwnershipCurrentAsync(state, proposal, ct);
        var scanned = fence.Quiet && inventory.Scan(resolved, state, fence, generation) && fence.Quiet && generation == fence.Generation && runtime.CollectorHealthy;
        var latest = runtime.Read();
        scanned &= SamePolicyAndPreferences(state, latest);
        var current = QueueRules.Find(latest, proposal.Id);
        var matches = await AutomaticRuleCurrentAsync(current, ct, state);
        authorized &= SameManualRoute(state, latest, current) && OwnerCurrent(latest, current);
        var creator = current.Workflow is null && !current.CreatorAutoApprovalDisabled && current.AdministratorRequestedBy == current.OwnerId && !current.RequiresAutomaticRuleValidation &&
            identity.Account(current.OwnerId) is { Enabled: true, Administrator: true } && targets.Accessible(current.OwnerId, current.Target);
        var differences = MediaIdentity.Differences(proposal.Target, resolved);
        scanned &= fence.Quiet && generation == fence.Generation;
        return new(new EvaluationEvidence(authorized, differences.Count == 0, scanned, runtime.Available, true, ApprovalCurrent(latest, current) || creator)
        {
            TargetDifferences = differences, AutomaticRuleVerified = matches, AdministratorCreatorAuthorized = creator,
            WorkflowContributionId = RequestContributions.AuthorityKey(RequestContributions.Selection(state, proposal).Origin),
            NativeHistoryVerified = scanned && latest.CoverageHealthy && latest.LastHeartbeat >= clock.GetUtcNow().AddMinutes(-2)
        }, current.Revision) { ActivityGeneration = generation };
    }

    public Task<bool> AnchorClaimAsync(ExecutionClaim claim, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(claim.ActivityGeneration is { } generation && Quiet(generation) &&
            runtime.Read().Proposals.Any(p => p.Claim == claim && p.Status == ProposalStatus.Claimed && p.Target.ArrTarget is not null));
    }

    public async Task<bool> RecheckBeforeDispatchAsync(Proposal proposal, CancellationToken ct)
    {
        if (proposal.Claim?.ActivityGeneration is not { } generation || !Quiet(generation)) return false;
        var preflight = await PreflightAsync(proposal, ct);
        var state = runtime.Read(); var current = QueueRules.Find(state, proposal.Id);
        if (current.Claim != proposal.Claim || current.Status != ProposalStatus.Claimed ||
            current.Revision != proposal.Revision || preflight.ProposalRevision != current.Revision) return false;
        var now = clock.GetUtcNow();
        bool ready;
        if (current.Workflow is not null)
            ready = RequestWorkflowRules.SafetyFailure(state, current, preflight.Evidence, now) is null &&
                Workflows is { } workflows && RequestWorkflowRules.CanContinue(state, current, workflows.Context(state, current));
        else
        {
            current.Claim = null; // Detached evaluation only; never clear the stored claim.
            QueueRules.Evaluate(state, current, preflight.Evidence, now);
            ready = current.Status == ProposalStatus.Ready;
        }
        return ready && ArrRemovalRules.ExecutionEnabled(state, current.Target) &&
            preflight.ActivityGeneration == generation && Quiet(generation);
    }

    public async Task DeleteOnceAsync(Proposal proposal, CancellationToken ct)
    {
        var generation = proposal.Claim?.ActivityGeneration ?? throw new QueueException("DispatchVerificationFailed");
        var snapshot = runtime.Read(); var selected = QueueRules.Find(snapshot, proposal.Id);
        var target = selected.Target.ArrTarget ?? throw new QueueException("ArrNativeMappingUnverified");
        long? ruleRevision = RequestContributions.RequiresRule(snapshot, selected)
            ? rules.ReadForQueue(s => s.Configuration.Revision) : null;
        if (!await AutomaticRuleCurrentAsync(selected, ct, snapshot)) throw new QueueException("AutomaticRuleVerificationRequired");
        ArrConnectionSettings? observedConnection = null;
        ArrClient? client = null;
        async Task<IArrExecutionClient> SelectClient(QueueState state, Proposal current, CancellationToken token)
        {
            var connection = state.Arr.Get(target.Source);
            if (!connection.EffectsEnabled) throw new QueueException("ArrRemovalNotEnabled");
            if (client is not null && ArrRemovalRules.SameTransport(observedConnection!, connection)) return client;

            var replacement = clients.Create(target.Source, connection);
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                await replacement.RequireReviewedEffectContractAsync(deadline.Token);
                await replacement.VerifyMappingAsync(target, deadline.Token);
                if (current.ArrExecution is { } progress)
                {
                    // An equivalent endpoint also has to show the confirmed prefix.
                    // It cannot reintroduce a deleted file or redirect the rest of the plan.
                    var removed = progress.Effects.Where(e => e.Kind == ArrEffectKind.DeleteFile && e.Status == ArrEffectStatus.Confirmed)
                        .Select(e => e.FileId!.Value).ToHashSet();
                    await replacement.VerifyTargetAsync(target with { Files = target.Files.Where(f => !removed.Contains(f.Id)).ToArray() }, deadline.Token);
                    if (!await replacement.IsUnmonitoredAsync(target, deadline.Token)) throw new QueueException("ArrOutcomeUnverified");
                }
            }
            catch { replacement.Dispose(); throw; }
            client?.Dispose();
            client = replacement;
            observedConnection = connection;
            return replacement;
        }
        // The complete source match is checked before the first effect. Afterwards
        // our own unmonitor/deletions may change rule metadata; pin the saved rule
        // revision rather than treating those changes as a fresh authorizing match.
        async Task Authorize(Proposal observed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!await OwnershipCurrentAsync(snapshot, observed, token)) throw new QueueException("OwnerNotAuthorized");
            var live = runtime.Read(); var current = QueueRules.Find(live, proposal.Id);
            RequireCurrent(live, current, observed);
            targets.RecheckRemainingNative(current, token);
        }
        void RequireCurrent(QueueState live, Proposal current, Proposal observed)
        {
            if (current.Claim?.Id != proposal.Claim!.Id || current.Status != ProposalStatus.Claimed || current.Revision != selected.Revision ||
                observed.Claim?.Id != current.Claim.Id || observed.Revision != current.Revision ||
                !SamePolicyAndPreferences(snapshot, live) || !SameManualRoute(snapshot, live, current) || !ArrRemovalRules.ExecutionEnabled(live, current.Target) ||
                !OwnerCurrent(live, current) || current.Workflow is null && live.Policy.RequireAdministratorApproval && !ApprovalCurrent(live, current) ||
                !Quiet(generation) || RequestContributions.RequiresRule(live, current) &&
                    (ruleRevision is null || rules.ReadForQueue(s => s.Configuration.Revision) != ruleRevision))
                throw new QueueException("DispatchVerificationFailed");
            if (current.Workflow is not null &&
                (current.LastCheckEvidence is not { } evidence ||
                 RequestWorkflowRules.SafetyFailure(live, current, evidence, clock.GetUtcNow()) is not null ||
                 Workflows is not { } workflows || !RequestWorkflowRules.CanContinue(live, current, workflows.Context(live, current))))
                throw new QueueException("WorkflowAuthorityChanged");
        }
        try
        {
            await new ArrExecutionCoordinator(runtime, SelectClient, clock).ExecuteAsync(proposal.Id, Authorize, ct,
                (state, current) =>
                {
                    RequireCurrent(state, current, current);
                    var connection = state.Arr.Get(target.Source);
                    if (!ArrRemovalRules.SameTransport(observedConnection!, connection))
                        throw new QueueException(ArrExecutionCoordinator.TransportObservationChanged);
                    targets.RecheckRemainingNative(current, ct, connection.PathMappings);
                    if (!inventory.LivePlaybackClear(current.Target) || !Quiet(generation))
                        throw new QueueException("DispatchVerificationFailed");
                });
        }
        finally { client?.Dispose(); }
    }

    public async Task<DeletionProof?> InspectOutcomeAsync(Proposal proposal, CancellationToken ct)
    {
        var snapshot = runtime.Read();
        var current = QueueRules.Find(snapshot, proposal.Id);
        if (current.Claim?.Id != proposal.Claim?.Id || current.Target.ArrTarget is not { } target || current.ArrExecution is null) return null;
        var complete = ArrExecutionRules.Complete(current);
        if (!complete && (current.Status != ProposalStatus.Uncertain || current.ArrExecution.Effects.LastOrDefault()?.Kind == ArrEffectKind.DeleteRecord)) return null;
        if (!complete || target.Scope == ArrScope.Season)
        {
            using var client = clients.Create(target.Source, snapshot.Arr.Get(target.Source));
            await client.RequireReviewedEffectContractAsync(ct);
            await client.VerifyMappingAsync(target, ct);
            if (!complete && !await new ArrExecutionCoordinator(runtime, client, clock).ReconcileAsync(current.Id, ct)) return null;
            if (target.Scope == ArrScope.Season &&
                (!await client.IsUnmonitoredAsync(target, ct) || !await client.AreClaimedFilesAbsentAsync(target, ct))) return null;
        }
        current = QueueRules.Find(runtime.Read(), proposal.Id);
        if (!ArrExecutionRules.Complete(current)) return null;
        // For a removed record, use the sealed read-back from its original
        // execution. Unlike a season, there is no surviving parent to recheck.
        return new(current.Target.Fingerprint, "Arr confirmed the individually claimed effects; physical-file absence is not independently verified. Seerr history was not changed.");
    }

    private bool Quiet(long generation) => runtime.Available && runtime.CollectorHealthy && fence.Quiet && fence.Generation == generation;
    private bool OwnerCurrent(QueueState state, Proposal proposal)
    {
        var owner = identity.Account(proposal.OwnerId);
        var authority = QueueRules.Authority(state, owner.Id);
        var selection = RequestContributions.Selection(state, proposal);
        if (selection.Problem is not null) return false;
        if (selection.Origin is { } origin)
        {
            var contributor = identity.Account(origin.UserId);
            var contributorAuthority = QueueRules.Authority(state, contributor.Id);
            if (!contributor.Enabled || !targets.Accessible(contributor.Id, proposal.Target) || contributorAuthority == ProposalAuthority.Denied ||
                origin.Kind == RequestContributionKind.Automatic && !contributor.Administrator ||
                origin is { Kind: RequestContributionKind.Manual, EntryPointId: not null } && CurrentManualEntry(state, origin) is null)
                return false;
        }
        return owner.Enabled && targets.Accessible(owner.Id, proposal.Target) && authority != ProposalAuthority.Denied &&
            (authority == ProposalAuthority.AnyAccessibleItem || proposal.Target.OwnRequestVerified) &&
            (selection.Origin is not null || proposal.AutomaticAuthorizerId is not { } id ||
                identity.Account(id) is { Enabled: true, Administrator: true } && QueueRules.Authority(state, id) != ProposalAuthority.Denied);
    }

    private ManualEntryPoint? CurrentManualEntry(QueueState state, RequestContribution origin)
    {
        if (state.RuleWorkflows is not null)
        {
            var caller = identity.Account(origin.UserId);
            if (!RequestWorkflowRules.ManualAllowed(state, caller)) return null;
            var rule = RequestWorkflowRules.ManualEntry(state, caller);
            return rule?.Id == origin.EntryPointId ? rule : null;
        }
        if (state.RequestWorkflows is null) return null;
        var selected = WorkflowGraphRules.SelectEntryPoint(state.RequestWorkflows, identity.Account(origin.UserId), new HashSet<string>(StringComparer.Ordinal));
        return selected is not null && selected.Authority != ProposalAuthority.Denied &&
            selected.Id == origin.EntryPointId && selected.HandlerId == origin.HandlerId ? selected : null;
    }

    private bool SameManualRoute(QueueState before, QueueState after, Proposal proposal) =>
        RequestContributions.Selection(before, proposal).Origin is not { Kind: RequestContributionKind.Manual, EntryPointId: not null } origin ||
        CurrentManualEntry(before, origin)?.Authority == CurrentManualEntry(after, origin)?.Authority;

    private async Task<bool> OwnershipCurrentAsync(QueueState state, Proposal proposal, CancellationToken ct)
    {
        var origin = RequestContributions.Selection(state, proposal).Origin;
        var contributorNeedsProof = origin?.Kind == RequestContributionKind.Manual &&
            (QueueRules.Authority(state, origin.UserId) == ProposalAuthority.OwnRequests || CurrentManualEntry(state, origin)?.Authority == ProposalAuthority.OwnRequests);
        var ownerNeedsProof = QueueRules.Authority(state, proposal.OwnerId) == ProposalAuthority.OwnRequests ||
            contributorNeedsProof && origin!.UserId == proposal.OwnerId;
        if ((ownerNeedsProof || proposal.RequesterId is not null) &&
            (intake is null || !await intake.OwnershipCurrentAsync(proposal, proposal.OwnerId, ownerNeedsProof, proposal.RequesterId, ct))) return false;
        return !contributorNeedsProof || origin!.UserId == proposal.OwnerId ||
            intake is not null && await intake.OwnershipCurrentAsync(proposal, origin.UserId, true, null, ct);
    }
    private bool ApprovalCurrent(QueueState state, Proposal proposal) => QueueRules.AdministratorApprovalCurrent(state, proposal) &&
        proposal.AdministratorApproval is { } approval && identity.Account(approval.UserId) is { Enabled: true, Administrator: true } && targets.Accessible(approval.UserId, proposal.Target);
    private Task<bool> AutomaticRuleCurrentAsync(Proposal proposal, CancellationToken ct, QueueState? snapshot = null)
    {
        var state = snapshot ?? runtime.Read();
        var selection = RequestContributions.Selection(state, proposal);
        if (selection.Problem is not null) return Task.FromResult(false);
        if (selection.Origin is { } origin)
        {
            if (origin.Kind == RequestContributionKind.Manual) return Task.FromResult(true);
            var config = rules.ReadForQueue(s => s.Configuration);
            if (!config.Enabled || config.ActorId != origin.UserId || !config.Rules.Any(r => r.Enabled && r.Id == origin.RuleId &&
                (state.RuleWorkflows is not null || r.HandlerId == origin.HandlerId)))
                return Task.FromResult(false);
            return automaticRules.MatchesAsync(new(origin.UserId, proposal.Target.JellyfinItemId, origin.RuleId!), ct);
        }
        return !proposal.RequiresAutomaticRuleValidation ? Task.FromResult(true) : string.IsNullOrEmpty(proposal.AutomaticRuleId) ? Task.FromResult(false) :
            automaticRules.MatchesAsync(new(proposal.AutomaticAuthorizerId ?? proposal.OwnerId, proposal.Target.JellyfinItemId, proposal.AutomaticRuleId), ct);
    }
    private static bool SamePolicyAndPreferences(QueueState left, QueueState right) => left.Policy.Revision == right.Policy.Revision &&
        left.Preferences.Count == right.Preferences.Count && left.Preferences.All(pair => right.Preferences.TryGetValue(pair.Key, out var current) && current.Revision == pair.Value.Revision);
}
