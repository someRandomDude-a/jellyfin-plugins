using System.Text.Json;
using AccountHub.Api;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class AutomaticRequests(QueueRuntime runtime, TargetResolver targets, LiveIdentity identity, HubAvailability notifications, TimeProvider clock, RequestWorkflowService? workflows = null,
    Jellyfin.Plugin.AutomaticDeletionRequests.RuleStore? rules = null, AutomaticRuleValidationClient? checks = null)
{
    public Task<string> SubmitAsync(string json, CancellationToken ct) => SubmitCoreAsync(json, ct, null);

    private sealed record ReviewedSubmission(Guid Id, long Revision, string Snapshot, Guid Reviewer);
    private async Task<string> SubmitCoreAsync(string json, CancellationToken ct, ReviewedSubmission? reviewed)
    {
        Jellyfin.Plugin.AutomaticDeletionRequests.AutomationOwnership.RequireSingleOwner();
        if (json.Length > 4096) throw new QueueException("InvalidRequest");
        var request = JsonSerializer.Deserialize<AutomaticRemovalSubmission>(json, Contract.Json) ?? throw new QueueException("InvalidRequest");
        if (request.CommandId == Guid.Empty || request.ItemId == Guid.Empty || request.RuleId is not { Length: > 0 and <= 100 }) throw new QueueException("InvalidRequest");
        var actor = identity.Account(request.ActorId);
        if (!actor.Enabled || !actor.Administrator) throw new QueueException("AccessDenied");
        if (!request.PreviewOnly && !notifications.Ready) throw new QueueException("NotificationsRequired");
        (string Handler, bool Review, string? Scope) Selection()
        {
            if (rules is null) return (WorkflowPresets.DefaultHandlerId, false, null);
            var configuration = rules.ReadForQueue(s => s.Configuration);
            var rule = configuration.Rules.SingleOrDefault(r => r.Id == request.RuleId && r.Enabled);
            if (!configuration.Enabled || configuration.Revision != request.ConfigurationRevision || configuration.ActorId != request.ActorId || rule is null)
                throw new QueueException("AutomaticRuleVerificationRequired");
            return (rule.HandlerId, rule.ReviewBeforeSubmission, rule.TargetScope);
        }
        var selection = request.PreviewOnly ? (WorkflowPresets.DefaultHandlerId, false, (string?)null) : Selection();
        var selectedHandler = selection.Item1;
        VerifiedTarget target;
        var metadata = new Dictionary<string, object?>();
        target = await targets.ResolveForIntakeAsync(actor, new(request.ItemId, null, false), ct, metadata);
        if (request.PreviewOnly) return Contract.Serialize(metadata!);
        var expectedScope = selection.Item3 switch
        {
            "season" => ArrScope.Season,
            "series" => ArrScope.Series,
            "movie" => ArrScope.Movie,
            _ => (ArrScope?)null
        };
        if (expectedScope is { } scope ? target.ArrTarget?.Scope != scope : target.ArrTarget?.Scope == ArrScope.Season)
            throw new QueueException("AutomaticRuleVerificationRequired");
        Guid? requesterId=metadata.TryGetValue("seerr.requesterId",out var mapped)&&mapped is string value&&Guid.TryParse(value,out var verified)?verified:null;
        var owner=actor;
        if(requesterId is {} known) {
            owner=identity.Account(known);
            if(!owner.Enabled)throw new QueueException("OwnerNotAuthorized");
            // Re-resolve under the real requester's current native visibility and
            // own-request permissions; the administrator is not impersonated.
            target=await targets.ResolveForIntakeAsync(owner,new(request.ItemId,null,target.Is4K),ct);
            if (expectedScope is { } requesterScope && target.ArrTarget?.Scope != requesterScope)
                throw new QueueException("AutomaticRuleVerificationRequired");
        }
        if (reviewed is not null && (checks is null || !await checks.MatchesAsync(new(request.ActorId, request.ItemId, request.RuleId), ct)))
            throw new QueueException("AutomaticRuleVerificationRequired");
        var result = runtime.Write(request.CommandId, "automatic-rule:" + request.RuleId, "AutomaticRemovalRequested", state => {
            actor = identity.Account(request.ActorId);
            if (!actor.Enabled || !actor.Administrator || QueueRules.Authority(state, actor.Id) == ProposalAuthority.Denied || !notifications.Ready) throw new QueueException("AccessDenied");
            if (Selection() != selection) throw new QueueException("AutomaticRuleVerificationRequired");
            if (state.RequestWorkflows is null && selectedHandler != WorkflowPresets.DefaultHandlerId || state.RequestWorkflows is { } configured && !configured.Handlers.Any(h => h.Id == selectedHandler && h.Enabled))
                throw new QueueException("WorkflowHandlerUnavailable");
            if(!targets.Accessible(actor.Id,target))throw new QueueException("AccessDenied");
            owner=identity.Account(requesterId??request.ActorId);
            QueueRules.RequireProposalAuthority(state,owner,target,targets.Accessible(owner.Id,target));
            QueueRules.RequireAutomaticIntake(state, target, clock.GetUtcNow());
            var latest = RequestContributions.LatestForRule(state, request.ItemId, request.RuleId);
            // A current, explicitly changed handler may rebind the same active
            // origin. That is not a replay, replacement request, or reuse of a
            // prior submission review.
            var rebind = reviewed is null && !selection.Item2 && latest is not null && RequestWorkflowService.Mutable(latest) &&
                latest.OwnerId == owner.Id && latest.Target.Key == target.Key && latest.Target.Fingerprint == target.Fingerprint &&
                latest.Contributions.Any(c => c.Active && c.NoMatchSince is null && c.RuleId == request.RuleId &&
                    c.UserId == actor.Id && c.HandlerId != selectedHandler);
            if (!rebind && (latest is not null || rules?.ReadForQueue(s => s.Submitted.GetValueOrDefault(request.RuleId)?.Contains(request.ItemId) == true) == true))
            {
                if (!RequestContributions.CanReplaceReceipt(latest, request.RuleId) || latest!.Target.Fingerprint != target.Fingerprint ||
                    state.Proposals.Any(p => !p.Terminal && p.Target.Key == target.Key))
                {
                    if (reviewed is not null) throw new QueueException("SubmissionReviewClosed");
                    return new SubmissionResult(null, null) { Status = "already-submitted" };
                }
            }
            if (state.AutomaticSubmissionReviews.FirstOrDefault(r => r.Target.Key == target.Key && r.Status == "declined") is { } declined)
            {
                if (reviewed is not null) throw new QueueException("SubmissionReviewClosed");
                return new SubmissionResult(null, declined.Id) { Status = "declined" };
            }
            AutomaticSubmissionReview? approval = null;
            if (reviewed is not null)
            {
                approval = AutomaticSubmissionReviewRules.Require(state, reviewed.Id, reviewed.Revision, reviewed.Snapshot);
                if (!identity.Account(reviewed.Reviewer).Enabled || !identity.Account(reviewed.Reviewer).Administrator || !targets.Accessible(reviewed.Reviewer, target)) throw new QueueException("AccessDenied");
                if (!selection.Item2 || approval.RuleId != request.RuleId || approval.RuleRevision != request.ConfigurationRevision ||
                    approval.ActorId != actor.Id || approval.OwnerId != owner.Id || approval.RequesterId != requesterId || approval.HandlerId != selectedHandler ||
                    approval.Target.Fingerprint != target.Fingerprint) throw new QueueException("SubmissionReviewChanged");
            }
            else if (selection.Item2)
            {
                var submittedReview = state.AutomaticSubmissionReviews.LastOrDefault(r => r.RuleId == request.RuleId && r.Target.Key == target.Key && r.Status == "submitted");
                if (submittedReview?.ProposalId is { } submittedId && state.Proposals.SingleOrDefault(p => p.Id == submittedId) is { Terminal: false } submittedProposal)
                {
                    if (!RequestWorkflowService.Mutable(submittedProposal)) throw new QueueException("AlreadyClaimed");
                    if (submittedProposal.Target.Fingerprint != target.Fingerprint || submittedProposal.Contributions.Count > 0 &&
                        !submittedProposal.Contributions.Any(c => c.Active && c.RuleId == request.RuleId && c.HandlerId == selectedHandler)) throw new QueueException("WorkflowHandlerMismatch");
                    return new SubmissionResult(submittedId, submittedReview.Id);
                }
                var priorReview = state.AutomaticSubmissionReviews.LastOrDefault(r => r.RuleId == request.RuleId && r.Target.Key == target.Key && r.Status == "pending");
                if (priorReview is not null && priorReview.RuleRevision == request.ConfigurationRevision && priorReview.HandlerId == selectedHandler &&
                    priorReview.OwnerId == owner.Id && priorReview.RequesterId == requesterId && priorReview.Target.Fingerprint == target.Fingerprint)
                    return new SubmissionResult(null, priorReview.Id) { Status = "awaiting-review" };
                if (priorReview is not null) { priorReview.Status = "superseded"; priorReview.Revision++; }
                var review = new AutomaticSubmissionReview { RuleId = request.RuleId, RuleRevision = request.ConfigurationRevision!.Value,
                    HandlerId = selectedHandler, ActorId = actor.Id, OwnerId = owner.Id, RequesterId = requesterId, Target = target, CreatedAt = clock.GetUtcNow() };
                state.AutomaticSubmissionReviews.Add(review);
                return new SubmissionResult(null, review.Id) { Status = "awaiting-review" };
            }
            else foreach (var stale in state.AutomaticSubmissionReviews.Where(r => r.RuleId == request.RuleId && r.Target.Key == target.Key && r.Status == "pending"))
            { stale.Status = "superseded"; stale.Revision++; }
            var prior = state.Proposals.Select(p => p.Id).ToHashSet();
            var proposal = QueueRules.ProposeAutomatically(state, owner, target, clock.GetUtcNow(), handlerBound: state.RequestWorkflows is not null);
            if (!prior.Contains(proposal.Id)) {
                proposal.AutomaticRuleId = request.RuleId;proposal.AutomaticAuthorizerId=actor.Id;proposal.RequesterId=requesterId;
                if (state.RequestWorkflows is not null) RequestWorkflowRules.Bind(state, proposal, selectedHandler!, null, clock.GetUtcNow());
            }
            else if (!RequestWorkflowService.Mutable(proposal)) throw new QueueException("AlreadyClaimed");
            if (state.RequestWorkflows is not null)
            {
                if (prior.Contains(proposal.Id) && proposal.Contributions.Count == 0) throw new QueueException("WorkflowOriginReviewRequired");
                RequestContributions.Add(state, proposal, new("automatic-" + request.RuleId, RequestContributionKind.Automatic,
                    actor.Id, selectedHandler, clock.GetUtcNow()) { RuleId = request.RuleId });
            }
            workflows?.Evaluate(state, proposal);
            if (approval is not null) { approval.Status = "submitted"; approval.ProposalId = proposal.Id; approval.DecidedBy = reviewed!.Reviewer; approval.DecidedAt = clock.GetUtcNow(); approval.Revision++; }
            return new SubmissionResult(proposal.Id, approval?.Id);
        });
        return Contract.Serialize(result);
    }

    public sealed record SubmissionResult(Guid? ProposalId, Guid? ReviewId)
    {
        public string Status { get; init; } = "submitted";
    }

    public async Task<string> ReviewAsync(Guid id, Guid reviewer, Guid commandId, long revision, string snapshot, bool submit, CancellationToken ct)
    {
        if (commandId == Guid.Empty) throw new QueueException("CommandIdRequired");
        var caller = identity.Account(reviewer);
        if (!caller.Enabled || !caller.Administrator) throw new QueueException("AccessDenied");
        var review = AutomaticSubmissionReviewRules.Require(runtime.Read(), id, revision, snapshot);
        if (!targets.Accessible(caller.Id, review.Target)) throw new QueueException("TargetUnavailable");
        if (submit) return await SubmitCoreAsync(Contract.Serialize(new AutomaticRemovalSubmission(commandId, review.ActorId, review.Target.JellyfinItemId, review.RuleId)
            { ConfigurationRevision = review.RuleRevision }), ct, new(id, revision, snapshot, reviewer));
        runtime.Write(commandId, reviewer.ToString("D"), "AutomaticSubmissionDeclined", state =>
        {
            var current = AutomaticSubmissionReviewRules.Require(state, id, revision, snapshot);
            if (identity.Account(reviewer) is not { Enabled: true, Administrator: true } || !targets.Accessible(reviewer, current.Target)) throw new QueueException("AccessDenied");
            current.Status = "declined"; current.DecidedBy = reviewer; current.DecidedAt = clock.GetUtcNow(); current.Revision++; return true;
        });
        return Contract.Serialize(new { reviewId = id, status = "declined" });
    }
}
