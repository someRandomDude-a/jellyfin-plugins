using DeletionQueue.Core.Workflows;
using System.Security.Cryptography;
using System.Text;

namespace DeletionQueue.Core;

public static class QueueRules
{
    public static ProposalAuthority Authority(QueueState state, Guid user) =>
        state.Policy.Accounts.GetValueOrDefault(user, state.Policy.DefaultAuthority);

    public static void RequireProposalAuthority(QueueState state, Account caller, VerifiedTarget target, bool accessible)
    {
        if (target.ArrTarget is { } arr)
        {
            ArrRemovalRules.Validate(arr);
            if (!target.FilesPinned || target.RequestOnly || target.JellyfinItemId == Guid.Empty || target.RequestId is not null ||
                (target.Kind == MediaKind.Movie) != (arr.Scope == ArrScope.Movie) || target.Fingerprint != MediaIdentity.Fingerprint(target))
                throw new QueueException("ArrNativeMappingUnverified");
        }
        if (!caller.Enabled || !accessible || !target.MappingVerified || !Enum.IsDefined(target.Kind) ||
            target.ArrTarget is null && target.SeerrMediaId <= 0 || target.JellyfinItemId == Guid.Empty && !(target.RequestId > 0 && target.RequestOwnerId == caller.Id && target.OwnRequestVerified) || string.IsNullOrWhiteSpace(target.Key) ||
            string.IsNullOrWhiteSpace(target.Fingerprint) || string.IsNullOrWhiteSpace(target.ActivityKey))
            throw new QueueException("TargetUnavailable");
        var authority = Authority(state, caller.Id);
        if (authority == ProposalAuthority.Denied ||
            (authority == ProposalAuthority.OwnRequests && !target.OwnRequestVerified))
            throw new QueueException("ProposalNotPermitted");
    }

    public static Proposal Propose(QueueState state, Account caller, VerifiedTarget target,
        bool accessible, string expectedSnapshot, DateTimeOffset now, bool handlerBound = false)
    {
        RequireProposalAuthority(state, caller, target, accessible);
        foreach (var existing in state.Proposals) Expire(state, existing, now);
        RequireHistoricalIntake(state, target, now);
        RequireNoArrScopeConflict(state, target);
        var proposal = state.Proposals.SingleOrDefault(p => !p.Terminal && (p.Target.Key == target.Key ||
            (target.DestructiveScopeKey is not null && p.Target.DestructiveScopeKey == target.DestructiveScopeKey)));
        if (proposal?.Claim is not null) throw new QueueException("AlreadyClaimed");
        if (proposal is not null && HistoricalMediaNeedsReview(proposal)) throw new QueueException("HistoricalTargetReviewRequired");
        if (proposal is not null && proposal.Target.Fingerprint != target.Fingerprint)
            throw new QueueException("TargetChanged");
        if (proposal is not null && !VotingEligible(state, proposal, caller.Id, now)) throw new QueueException("ConsentNotPermitted");
        if (Snapshot(state, target, caller.Id) != expectedSnapshot) throw new QueueException("SnapshotChanged");
        if (!handlerBound && proposal is not null && proposal.Consents.TryGetValue(caller.Id, out var existingConsent) && existingConsent.Answer == Answer.Yes && existingConsent.Snapshot == expectedSnapshot &&
            (!caller.Administrator || !state.Policy.RequireAdministratorApproval || AdministratorApprovalCurrent(state, proposal))) return proposal;
        if (proposal is null)
        {
            proposal = new Proposal { OwnerId = caller.Id, Target = target, CreatedAt = now, AdministratorRequestedBy = !handlerBound && caller.Administrator ? caller.Id : null };
            state.Proposals.Add(proposal);
        }
        if (handlerBound) return proposal;
        if (proposal.Consents.Count >= 1000 && !proposal.Consents.ContainsKey(caller.Id)) throw new QueueException("ConsentCapacityReached");
        proposal.Consents[caller.Id] = new Consent(Answer.Yes, expectedSnapshot, now);
        if (caller.Administrator && state.Policy.RequireAdministratorApproval)
            proposal.AdministratorApproval = new(caller.Id, AdministratorSnapshot(state, proposal), now);
        ExtendDelay(state, proposal, caller.Id);
        ExtendDeadline(proposal);
        proposal.Revision++;
        return proposal;
    }

    public static Proposal ProposeAutomatically(QueueState state, Account actor, VerifiedTarget target, DateTimeOffset now, bool handlerBound = false)
    {
        RequireProposalAuthority(state, actor, target, true);
        foreach (var p in state.Proposals) Expire(state, p, now);
        RequireAutomaticIntake(state, target, now);
        var existing = state.Proposals.SingleOrDefault(p => !p.Terminal && (p.Target.Key == target.Key ||
            target.DestructiveScopeKey is not null && p.Target.DestructiveScopeKey == target.DestructiveScopeKey));
        if (existing is not null) {
            if (HistoricalMediaNeedsReview(existing)) throw new QueueException("HistoricalTargetReviewRequired");
            if (existing.Target.Fingerprint != target.Fingerprint) throw new QueueException("TargetChanged");
            return existing; // Matching again is not a user's consent, approval or renewed expiry.
        }
        var created = Propose(state, actor with { Administrator = false }, target, true, Snapshot(state, target, actor.Id), now, handlerBound);
        created.Consents.Remove(actor.Id); // An administrator enabling automation has not watched or voted.
        created.RequiresAutomaticRuleValidation = true;
        return created;
    }

    public static void RequireAutomaticIntake(QueueState state, VerifiedTarget target, DateTimeOffset now)
    {
        RequireHistoricalIntake(state, target, now, automated: true);
        RequireNoArrScopeConflict(state, target);
        if (state.Proposals.Any(p => (p.Target.Key == target.Key ||
            target.ArrTarget is not null && p.Target.ArrTarget is null && p.Target.ActivityKey == target.ActivityKey ||
            target.ArrTarget is { } candidate && p.Target.ArrTarget is { } previous && ArrRemovalRules.Overlaps(previous, candidate)) &&
            (p.Status is ProposalStatus.Cancelled or ProposalStatus.Uncertain || p.Claim is not null ||
             p.Reason == "AdministratorDenied" || p.Reason == "AutomaticRuleNoMatchExpired" &&
             (p.Consents.Values.Any(c => c.Answer == Answer.No) ||
              p.RetainedHandlers.Values.Concat(p.Workflow is { } active ? [active] : []).Any(h =>
                h.Runtime.Consents.Values.Any(b => b.Recipients.Values.Any(r => r.Answer == Answer.No)))))))
            throw new QueueException("PriorRemovalDeclined");
    }

    public static void Consent(QueueState state, Guid id, Account caller, long revision,
        string snapshot, Answer answer, bool accessible, DateTimeOffset now)
    {
        if (!caller.Enabled || !accessible) throw new QueueException("TargetUnavailable");
        var proposal = Find(state, id);
        Expire(state, proposal, now);
        RequireMutable(proposal, revision);
        if (HistoricalMediaNeedsReview(proposal)) throw new QueueException("HistoricalTargetReviewRequired");
        if (!VotingEligible(state, proposal, caller.Id, now)) throw new QueueException("ConsentNotPermitted");
        if (Snapshot(state, proposal.Target, caller.Id) != snapshot) throw new QueueException("SnapshotChanged");
        if (!Enum.IsDefined(answer)) throw new QueueException("InvalidAction");
        if (proposal.Consents.Count >= 1000 && !proposal.Consents.ContainsKey(caller.Id)) throw new QueueException("ConsentCapacityReached");
        proposal.Consents[caller.Id] = new Consent(answer, snapshot, now) {
            RejectionUntil = answer == Answer.No ? now.AddDays(state.Policy.RejectionDays) : null
        };
        if (caller.Id == proposal.OwnerId || IsRecent(state, proposal.Target, caller.Id, now)) ExtendDelay(state, proposal, caller.Id);
        // A rejection protects any accessible caller, independently of playback.
        if (answer == Answer.No) Block(proposal, "ConsentRequired");
        proposal.Revision++;
    }

    public static void Undo(QueueState state, Guid id, Guid caller, long revision)
        => Undo(state, id, caller, revision, null);
    public static void Undo(QueueState state, Guid id, Guid caller, long revision, DateTimeOffset? now)
    {
        var proposal = Find(state, id);
        if (proposal.OwnerId != caller) throw new QueueException("OwnerOnly");
        RequireMutable(proposal, revision);
        proposal.ClosedCheckpoint = UserProgress.Checkpoint(proposal);
        proposal.ClosedChecksAt = proposal.EligibleSince;
        proposal.Status = ProposalStatus.Cancelled;
        proposal.Reason = "Cancelled";
        proposal.EligibleSince = null;
        proposal.ClosedAt = now;
        proposal.Revision++;
    }

    public static string AdministratorSnapshot(QueueState state, Proposal proposal)
    {
        var activity = string.Join('|', state.Activity.Where(a => a.Key == proposal.Target.ActivityKey)
            .OrderBy(a => a.UserId).Select(a => $"{a.UserId:D}:{a.Revision}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{proposal.Id:D}|{proposal.Target.Fingerprint}|{state.Policy.Revision}|{activity}")));
    }

    public static bool AdministratorApprovalCurrent(QueueState state, Proposal proposal) =>
        proposal.AdministratorApproval is { } approval && approval.Snapshot == AdministratorSnapshot(state, proposal);

    public static void AdministratorDecision(QueueState state, Guid id, Account caller, long revision,
        string snapshot, bool approved, bool accessible, DateTimeOffset now)
    {
        if (!caller.Enabled || !caller.Administrator || !accessible) throw new QueueException("AccessDenied");
        var p = Find(state, id);
        if (!AdministratorApprovalConfigured(state, p)) throw new QueueException("AdministratorApprovalNotRequired");
        Expire(state, p, now);
        RequireMutable(p, revision);
        if (HistoricalMediaNeedsReview(p)) throw new QueueException("HistoricalTargetReviewRequired");
        if (snapshot != AdministratorSnapshot(state, p)) throw new QueueException("SnapshotChanged");
        p.AdministratorApproval = approved ? new(caller.Id, snapshot, now) : null;
        if(!approved)p.CreatorAutoApprovalDisabled=true;
        Block(p, approved ? "VerificationRequired" : "AdministratorApprovalRequired");
        p.Revision++;
    }
    public static bool AdministratorApprovalConfigured(QueueState state, Proposal proposal)
    {
        if (proposal.Workflow is null) return state.Policy.RequireAdministratorApproval;
        var selection = RequestContributions.Selection(state, proposal);
        var workflow = RequestWorkflowRules.Resolve(state, selection.Origin?.HandlerId ?? proposal.Workflow.HandlerId, selection.Origin);
        return selection.Problem is null && workflow is { Enabled: true } &&
            workflow.Graph.Nodes.Any(node => node.Kind == WorkflowNodeKind.Fact && node.Field == "approval.satisfied" &&
                workflow.Graph.Wires.Any(wire => wire.From == node.Id));
    }

    public static void Deny(QueueState state, Guid id, Account caller, long revision, string snapshot, bool accessible, DateTimeOffset now)
    {
        if (!caller.Enabled || !caller.Administrator || !accessible) throw new QueueException("AccessDenied");
        var p = Find(state, id); Expire(state, p, now); RequireMutable(p, revision);
        if (HistoricalMediaNeedsReview(p)) throw new QueueException("HistoricalTargetReviewRequired");
        if (snapshot != AdministratorSnapshot(state, p)) throw new QueueException("SnapshotChanged");
        p.ClosedCheckpoint = UserProgress.Checkpoint(p);
        p.ClosedChecksAt = p.EligibleSince;
        p.AdministratorApproval = null; p.Status = ProposalStatus.Expired; p.Reason = "AdministratorDenied"; p.EligibleSince = null; p.Revision++;
        p.ClosedAt = now;
    }

    public static void RecordActivity(QueueState state, Guid user, string key, string? session,
        bool stopped, DateTimeOffset now)
    {
        var activity = state.Activity.SingleOrDefault(a => a.UserId == user && a.Key == key);
        if (activity is null)
        {
            if (state.Activity.Count >= 10000) throw new QueueException("ActivityCapacityReached");
            activity = new Activity { UserId = user, Key = key };
            state.Activity.Add(activity);
        }
        activity.Revision++;
        activity.At = now;
        var newPlayback = !string.IsNullOrEmpty(session) && !stopped && !activity.Sessions.Contains(session);
        if (!string.IsNullOrEmpty(session))
        {
            if (stopped) activity.Sessions.Remove(session);
            else { if (activity.Sessions.Count >= 1024 && !activity.Sessions.Contains(session)) throw new QueueException("SessionCapacityReached"); activity.Sessions.Add(session); }
        }
        foreach (var p in state.Proposals.Where(p => !p.Terminal && p.Claim is null && !HistoricalMediaNeedsReview(p) && p.Target.ActivityKey == key))
        {
            Expire(state, p, now); if (p.Terminal) continue;
            Block(p, "ConsentRequired");
            if (newPlayback && p.OwnerId == user) {
                ExtendDelay(state, p, user);
                p.LastPlaybackResetAt = now;
                var deadline = now.AddHours(p.DelayFloorHours);
                if (p.NotBefore is null || deadline > p.NotBefore) p.NotBefore = deadline;
            }
            p.Revision++;
        }
    }

    public static string Snapshot(QueueState state, VerifiedTarget target, Guid user)
    {
        var activity = state.Activity.SingleOrDefault(a => a.UserId == user && a.Key == target.ActivityKey);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{target.Fingerprint}|{user:D}|{activity?.Revision ?? 0}")));
    }

    public static void Evaluate(QueueState state, Proposal proposal, EvaluationEvidence evidence, DateTimeOffset now)
    {
        Expire(state, proposal, now);
        if (proposal.Terminal || proposal.Claim is not null || HistoricalMediaNeedsReview(proposal)) return;
        proposal.LastCheckedAt = now;
        proposal.LastCheckEvidence = evidence;
        proposal.LastVerificationFailureCode = null;
        if (proposal.Workflow is not null)
        {
            // Handler graphs own consent, approval, inactivity and delay progression.
            // Native authority, exact targets, coverage and playback remain mandatory.
            var selection = Workflows.RequestContributions.Select(state, proposal, now);
            var failure = selection.Problem ?? Workflows.RequestWorkflowRules.SafetyFailure(state, proposal, evidence, now);
            proposal.Status = ProposalStatus.Blocked;
            proposal.Reason = failure ?? "WorkflowEvaluationRequired";
            proposal.EligibleSince = null;
            proposal.NotBefore = null;
            return;
        }
        var reason = !state.ClockHealthy ? "ClockUnverified"
            : state.Policy.Suspended ? "Suspended"
            : !evidence.OwnerAuthorized ? "OwnerNotAuthorized"
            : !evidence.TargetVerified ? "TargetVerificationRequired"
            : proposal.RequiresAutomaticRuleValidation && !evidence.AutomaticRuleVerified ? "AutomaticRuleVerificationRequired"
            : !state.CoverageHealthy || state.LastHeartbeat is null || state.LastHeartbeat < now.AddMinutes(-2) ||
                !evidence.NativeHistoryVerified || !evidence.CompleteActivityScan ? "ActivityCoverageIncomplete"
            : !evidence.LocalCheckpointVerified ? "LocalCheckpointRequired"
            : !evidence.SeerrDelegationVerified ? "SeerrDelegationRequired" : null;
        var viewers = state.Activity.Where(a => a.Key == proposal.Target.ActivityKey &&
            (a.At >= now.AddDays(-ActivityDays(state, a.UserId)) || a.Sessions.Count > 0)).ToList();
        foreach (var viewer in viewers) ExtendDelay(state, proposal, viewer.UserId);
        if (reason is null) { proposal.ActivityVerifiedAt ??= now; proposal.Inactive = viewers.Count == 0; }
        // Uninvolved voters do not import permanent personal delay floors.
        ExtendDelay(state, proposal, proposal.OwnerId);
        proposal.DelayFloorHours = Math.Max(proposal.DelayFloorHours, state.Policy.DelayHours);
        reason ??= viewers.Any(v => v.Sessions.Count > 0) ? "PlaybackActive" : null;
        reason ??= proposal.Consents.Any(c => RejectionActive(state, proposal, c.Key, c.Value, now)) ? "ConsentRequired" : null;
        reason ??= viewers.Any(v => !proposal.Consents.TryGetValue(v.UserId, out var consent) ||
            consent.Snapshot != Snapshot(state, proposal.Target, v.UserId) ||
            consent.Answer != Answer.Yes && (consent.RejectionUntil is null || now < consent.RejectionUntil))
             ? "ConsentRequired" : null;
        if(reason is null&&state.Policy.RequireAdministratorApproval&&!proposal.CreatorAutoApprovalDisabled&&proposal.AdministratorRequestedBy==proposal.OwnerId&&!proposal.RequiresAutomaticRuleValidation&&evidence.AdministratorCreatorAuthorized&&!AdministratorApprovalCurrent(state,proposal))
            proposal.AdministratorApproval=new(proposal.OwnerId,AdministratorSnapshot(state,proposal),now);
        reason ??= state.Policy.RequireAdministratorApproval &&
            (!AdministratorApprovalCurrent(state, proposal) || !evidence.AdministratorAuthorized)
            ? "AdministratorApprovalRequired" : null;
        if (reason == "AdministratorApprovalRequired") {
            // Older saved requests lack the review-start milestone. Preserve
            // their original expiry anchor rather than renew the clock on upgrade.
            proposal.ApprovalWaitingSince ??= proposal.Reason == "AdministratorApprovalRequired" ? proposal.LastPlaybackResetAt ?? proposal.CreatedAt : now;
            ExtendApprovalDeadline(state, proposal);
        }
        if (reason is not null) { Block(proposal, reason); return; }
        proposal.EligibleSince ??= now;
        var deadline = proposal.EligibleSince.Value.AddHours(proposal.DelayFloorHours);
        if (proposal.NotBefore is null || deadline > proposal.NotBefore) proposal.NotBefore = deadline;
        proposal.Status = now >= proposal.NotBefore ? ProposalStatus.Ready : ProposalStatus.Waiting;
        proposal.Reason = proposal.Status == ProposalStatus.Ready ? "Ready" : "DelayRequired";
    }
    internal static bool AdministratorReviewWaiting(QueueState state,Proposal proposal)=>state.Policy.RequireAdministratorApproval && proposal.ApprovalDeadline is not null &&
        (proposal.AdministratorApproval is null || !AdministratorApprovalCurrent(state,proposal) || proposal.Reason=="AdministratorApprovalRequired");
    public static DateTimeOffset? ExpirationDeadline(QueueState state, Proposal proposal) =>
        proposal.Status != ProposalStatus.Blocked || proposal.Workflow is not null ? null :
        AdministratorReviewWaiting(state,proposal) ? proposal.ApprovalDeadline :
        state.Policy.ActivityWaitTimeoutEnabled ? proposal.CreatedAt.AddDays(state.Policy.ActivityWaitTimeoutDays) : null;

    public static void Expire(QueueState state, Proposal proposal, DateTimeOffset now)
    {
        var deadline = ExpirationDeadline(state,proposal);
        if (deadline is {} expires && proposal.Claim is null && proposal.FilesDeletedAt is null && now >= expires) {
            var approval = AdministratorReviewWaiting(state,proposal);
            proposal.ClosedCheckpoint = approval ? "approval" : "activity-timeout";
            proposal.Status = ProposalStatus.Expired;
            proposal.Reason = approval ? "AdministratorApprovalExpired" : "ActivityWaitExpired";
            proposal.EligibleSince = null;
            proposal.ClosedAt = expires;
            proposal.Revision++;
        }
    }

    public static void VerificationUnavailable(QueueState state, Proposal proposal, DateTimeOffset now, string? failureCode = null)
    {
        Expire(state, proposal, now);
        if (!proposal.Terminal && proposal.Claim is null && !HistoricalMediaNeedsReview(proposal)) {
            proposal.LastCheckedAt = now;
            proposal.LastCheckEvidence = null;
            proposal.LastVerificationFailureCode = VerificationFailureCode(failureCode);
            Block(proposal, "VerificationUnavailable");
        }
    }

    public static bool NeedsVerificationFailureUpdate(QueueState state, Proposal proposal, DateTimeOffset now, string? failureCode) =>
        proposal.Workflow is not null || proposal.Status != ProposalStatus.Blocked || proposal.Reason != "VerificationUnavailable" ||
        proposal.LastCheckEvidence is not null || proposal.LastVerificationFailureCode != VerificationFailureCode(failureCode) ||
        ExpirationDeadline(state, proposal) is { } deadline && now >= deadline;

    private static string VerificationFailureCode(string? code) =>
        code is "SeerrNotConfigured" or "SeerrServerAssociationUnverified" or "TargetUnavailable" or "TargetEditionUnverified" or
            "SeerrTargetNotManaged" or "OwnershipScanIncomplete" or "ActivityTargetUnverified" or "ProposalNotPermitted" or
            "ArrEffectContractUnreviewed" ? code : "VerificationUnavailable";

    public static ExecutionClaim Claim(QueueState state, Guid id, long revision, EvaluationEvidence evidence, DateTimeOffset now,
        Workflows.WorkflowContext? workflowContext = null)
    {
        var proposal = Find(state, id);
        RequireMutable(proposal, revision);
        if (HistoricalMediaNeedsReview(proposal)) throw new QueueException("HistoricalTargetReviewRequired");
        Evaluate(state, proposal, evidence, now);
        Workflows.WorkflowExecutionProof? workflowProof = null;
        if (proposal.Workflow is not null)
        {
            // Only pinned native Arr plans support new handler authority. Historical
            // Seerr claims retain their old path until explicit equivalent adoption.
            if (proposal.Target.ArrTarget is null || workflowContext is null || workflowContext.Now != now) throw new QueueException("WorkflowExecutionNotReady");
            Workflows.RequestWorkflowRules.Evaluate(state, proposal, workflowContext, preparingClaim: true);
            workflowProof = new(proposal.Workflow.HandlerId, proposal.Workflow.Runtime.ExecutionFingerprint)
            {
                Contribution = Workflows.RequestContributions.AuthorityKey(Workflows.RequestContributions.Selection(state, proposal).Origin),
                RemovePulses = proposal.Workflow.RemovePulses.ToArray()
            };
        }
        if (!(proposal.Target.ArrTarget is not null ? ArrRemovalRules.ExecutionEnabled(state, proposal.Target) : state.Policy.AutomaticDeletion && state.Policy.SeerrManagedDeletionAcknowledged) || proposal.Status != ProposalStatus.Ready)
            throw new QueueException("ExecutionBlocked");
        proposal.Claim = new ExecutionClaim(Guid.NewGuid(), now, proposal.Target.Fingerprint, proposal.Revision) { Workflow = workflowProof };
        proposal.Status = ProposalStatus.Claimed;
        proposal.Reason = "Claimed";
        proposal.Revision++;
        return proposal.Claim;
    }

    public static bool HistoricalMediaNeedsReview(Proposal proposal) =>
        proposal.HistoricalMediaReviewVersion is not null && !proposal.Terminal;

    public static void RequireHistoricalIntake(QueueState state, VerifiedTarget target, DateTimeOffset now, bool automated = false)
    {
        if (target.ArrTarget is null) return;
        var historical = state.Proposals.Where(p => p.Target.ArrTarget is null &&
            (p.Target.ActivityKey == target.ActivityKey || p.Target.JellyfinItemId != Guid.Empty && p.Target.JellyfinItemId == target.JellyfinItemId)).ToArray();
        if (historical.Any(p => !p.Terminal))
            throw new QueueException("HistoricalTargetReviewRequired");
        var reviewed = historical.Where(p => p.HistoricalMediaReviewVersion is not null);
        // Withdrawal, changed activity or another caller must not shorten a recorded
        // Keep while the exact equivalence of the old and new target is unresolved.
        if (historical.Any(p => !p.Target.RequestOnly && p.Claim is null && p.FilesDeletedAt is null &&
            p.Consents.Values.Any(c => c.Answer == Answer.No && c.RejectionUntil > now)))
            throw new QueueException("HistoricalKeepActive");
        if (automated && reviewed.Any()) throw new QueueException("PriorRemovalDeclined");
    }

    private static void RequireNoArrScopeConflict(QueueState state, VerifiedTarget target)
    {
        if (target.ArrTarget is not { } candidate) return;
        if (state.Proposals.Any(p => !p.Terminal && p.Target.ArrTarget is { } existing && ArrRemovalRules.Overlaps(candidate, existing) &&
            (p.Target.Key != target.Key || p.Target.DestructiveScopeKey != target.DestructiveScopeKey))) throw new QueueException("ArrScopeConflict");
    }

    public static void StopBeforeDispatch(Proposal p, DateTimeOffset now)
    {
        if (p.Status != ProposalStatus.Claimed || p.Claim is null || p.ArrExecution is not null || p.FilesDeletedAt is not null)
            throw new QueueException("InvalidCheckpoint");
        p.Status = ProposalStatus.Cancelled;
        p.Reason = "DispatchStopped";
        p.ClosedAt = now;
        p.Revision++;
    }

    public static void Uncertain(QueueState state, Guid id)
    {
        var p = Find(state, id);
        if (p.Claim is null || p.Terminal || p.FilesDeletedAt is not null) throw new QueueException("InvalidCheckpoint");
        if (p.ArrExecution?.Effects.LastOrDefault()?.Status == ArrEffectStatus.Confirmed && !ArrExecutionRules.Complete(p))
        {
            // The entire dispatched prefix is proven. Preserve the overlap
            // block and the consumed claim, but don't report a missing reply.
            p.Status = ProposalStatus.Blocked;
            p.Reason = "RemovalIncomplete";
            p.NotBefore = null;
            p.Revision++;
            return;
        }
        p.Status = ProposalStatus.Uncertain;
        p.Reason = "OutcomeUncertain";
        p.Revision++;
    }

    public static void FilesDeleted(QueueState state, Guid id, string fingerprint, string evidence, DateTimeOffset now)
    {
        var p = Find(state, id);
        if (p.Claim is null || p.Terminal || p.Claim.TargetFingerprint != fingerprint || string.IsNullOrWhiteSpace(evidence))
            throw new QueueException("InvalidCheckpoint");
        if (p.Target.ArrTarget is not null && !ArrExecutionRules.Complete(p)) throw new QueueException("ArrOutcomeUnverified");
        if (p.FilesDeletedAt is not null) throw new QueueException("CheckpointAlreadyRecorded");
        p.FilesDeletedAt = now;
        p.DeletionEvidence = evidence;
        p.Status = ProposalStatus.FilesDeleted;
        p.Reason = "FilesDeleted";
        p.Revision++;
    }

    public static void Complete(QueueState state, Guid id)
        => Complete(state, id, null);
    public static void Complete(QueueState state, Guid id, DateTimeOffset? now)
    {
        var p = Find(state, id);
        if (p.FilesDeletedAt is null || p.Status != ProposalStatus.FilesDeleted) throw new QueueException("FilesDeletedCheckpointRequired");
        p.CleanupOutcome = p.Target.ArrTarget is { } arr ? arr.Scope == ArrScope.Season ? "ArrSeasonFilesRemovedRecordRetained" : "ArrRecordRemovedAfterFiles" : p.Target.RequestOnly ? "RequestDeclinedHistoryRetained" : "NotApplicableArrRecordRemovedBySeerr";
        p.Status = ProposalStatus.Completed;
        p.Reason = "Completed";
        p.ClosedAt = now;
        p.Revision++;
    }

    public static void CloseExternalChange(QueueState state, Guid id, long revision, string fingerprint, ExternalTargetChange change, DateTimeOffset now)
    {
        var p=Find(state,id);
        if (p.Revision != revision) throw new QueueException("RevisionChanged");
        if(p.Terminal||p.Claim is not null||p.FilesDeletedAt is not null||p.Target.Fingerprint!=fingerprint||
            change.Reason is not ("RemovedOutsideQueue" or "RequestClosedOutsideQueue" or "UpstreamTargetMissing"))throw new QueueException("InvalidCheckpoint");
        p.ClosedCheckpoint=UserProgress.Checkpoint(p);p.ClosedChecksAt=p.EligibleSince;
        p.Status=ProposalStatus.Cancelled;p.Reason=change.Reason;p.EligibleSince=null;p.ClosedAt=now;p.LastCheckedAt=now;p.Revision++;
        // No claim/FilesDeleted checkpoint: the queue did not perform removal.
    }

    public static void UpdatePolicy(QueueState state, Policy policy, long expectedRevision)
    {
        if (state.Policy.Revision != expectedRevision) throw new QueueException("RevisionChanged");
        if (policy is null || policy.Accounts is null || policy.Accounts.Count > 1000 || policy.Accounts.ContainsKey(Guid.Empty) ||
            policy.ActivityDays is < 1 or > 365 || policy.DelayHours is < 48 or > 8760 || policy.AdministratorApprovalDays is < 1 or > 365 || policy.ActivityWaitTimeoutDays is < 1 or > 365 || policy.RecentHistoryDays is <1 or >365 || policy.RejectionDays is <1 or >365 ||
            !Enum.IsDefined(policy.DefaultAuthority) || policy.Accounts.Values.Any(v => !Enum.IsDefined(v)))
            throw new QueueException("InvalidPolicy");
        var oldPolicy = state.Policy;
        var historyOnly=oldPolicy.RecentHistoryDays!=policy.RecentHistoryDays&&oldPolicy.FilterDisplayedRequestsByUserActivity==policy.FilterDisplayedRequestsByUserActivity&&oldPolicy.RejectionDays==policy.RejectionDays&&oldPolicy.DefaultAuthority==policy.DefaultAuthority&&oldPolicy.ActivityDays==policy.ActivityDays&&oldPolicy.DelayHours==policy.DelayHours&&oldPolicy.AdministratorApprovalDays==policy.AdministratorApprovalDays&&oldPolicy.ActivityWaitTimeoutEnabled==policy.ActivityWaitTimeoutEnabled&&oldPolicy.ActivityWaitTimeoutDays==policy.ActivityWaitTimeoutDays&&oldPolicy.AutomaticDeletion==policy.AutomaticDeletion&&oldPolicy.RequireAdministratorApproval==policy.RequireAdministratorApproval&&oldPolicy.SeerrManagedDeletionAcknowledged==policy.SeerrManagedDeletionAcknowledged&&oldPolicy.Suspended==policy.Suspended&&oldPolicy.Accounts.Count==policy.Accounts.Count&&oldPolicy.Accounts.All(pair=>policy.Accounts.TryGetValue(pair.Key,out var value)&&value==pair.Value);
        Dictionary<Guid,AdministratorApproval> preserved=historyOnly?state.Proposals.Where(p=>!p.Terminal&&p.Claim is null&&AdministratorApprovalCurrent(state,p)).ToDictionary(p=>p.Id,p=>p.AdministratorApproval!):[];
        var windowChanged = oldPolicy.ActivityDays != policy.ActivityDays;
        policy.Revision = expectedRevision + 1;
        state.Policy = policy;
        foreach (var p in state.Proposals.Where(p => !p.Terminal && p.Claim is null && !HistoricalMediaNeedsReview(p)))
        {
            ExtendApprovalDeadline(state, p);
            p.DelayFloorHours = Math.Max(p.DelayFloorHours, policy.DelayHours);
            var oldAuthority = oldPolicy.Accounts.GetValueOrDefault(p.OwnerId, oldPolicy.DefaultAuthority);
            if (historyOnly&&preserved.TryGetValue(p.Id,out var approval))p.AdministratorApproval=approval with{Snapshot=AdministratorSnapshot(state,p)};
            if (!historyOnly&&(windowChanged || policy.Suspended || policy.RequireAdministratorApproval || oldAuthority != Authority(state, p.OwnerId))) Block(p, "PolicyChanged");
            else ExtendDeadline(p);
            p.Revision++;
        }
    }

    public static void SetRemovalPaused(QueueState state, bool paused, long expectedRevision)
    {
        if (state.Policy.Revision != expectedRevision) throw new QueueException("RevisionChanged");
        if (state.Policy.Suspended == paused) throw new QueueException("RemovalPauseUnchanged");
        state.Policy.Suspended = paused;
        state.Policy.Revision++;
        foreach (var proposal in state.Proposals.Where(p => !p.Terminal && p.Claim is null && !HistoricalMediaNeedsReview(p)))
        {
            Block(proposal, paused ? "Suspended" : "PolicyChanged");
            proposal.Revision++;
        }
    }

    public static void UpdatePreferences(QueueState state, Guid user, long revision, int hours, bool notifications)
    {
        if (hours is < 48 or > 8760) throw new QueueException("InvalidDelay");
        var preferences = state.Preferences.GetValueOrDefault(user) ?? new Preferences();
        if (preferences.Revision != revision) throw new QueueException("RevisionChanged");
        preferences.DelayHours = hours;
        preferences.Notifications = notifications;
        preferences.Revision++;
        state.Preferences[user] = preferences;
        foreach (var p in state.Proposals.Where(p => !p.Terminal && p.Claim is null && !HistoricalMediaNeedsReview(p) &&
                     (p.OwnerId == user || p.Consents.ContainsKey(user) || state.Activity.Any(a => a.UserId == user && a.Key == p.Target.ActivityKey))))
        {
            if (p.OwnerId == user || state.Activity.Any(a => a.UserId == user && a.Key == p.Target.ActivityKey)) ExtendDelay(state, p, user);
            ExtendDeadline(p);
            p.Revision++;
        }
    }
    public static void UpdatePersonalTimelines(QueueState state, Guid user, int activityDays, int approvalDays,int? recentHistoryDays=null)
    {
        if (activityDays is < 0 or > 365 || approvalDays is < 0 or > 365 || recentHistoryDays is <0 or >365) throw new QueueException("InvalidDelay");
        var preferences = state.Preferences[user];
        if(recentHistoryDays is {} days)preferences.RecentHistoryDays=days;
        if (preferences.ActivityDays == activityDays && preferences.AdministratorApprovalDays == approvalDays) return;
        var activityChanged = preferences.ActivityDays != activityDays;
        preferences.ActivityDays = activityDays; preferences.AdministratorApprovalDays = approvalDays;
        foreach (var p in state.Proposals.Where(p => !p.Terminal && p.Claim is null && !HistoricalMediaNeedsReview(p) && (p.OwnerId == user || activityChanged && state.Activity.Any(a => a.UserId == user && a.Key == p.Target.ActivityKey)))) {
            ExtendApprovalDeadline(state, p);
            Block(p, "PolicyChanged"); p.AdministratorApproval = null; p.Revision++;
        }
    }

    public static void Subscription(QueueState state, Guid id, Guid user, long revision, bool subscribed)
    {
        _ = Find(state, id);
        var pref = state.Preferences.GetValueOrDefault(user) ?? new Preferences();
        if (pref.Revision != revision) throw new QueueException("RevisionChanged");
        if (subscribed && pref.Subscriptions.Count >= 1000 && !pref.Subscriptions.Contains(id)) throw new QueueException("SubscriptionCapacityReached");
        if (subscribed) pref.Subscriptions.Add(id); else pref.Subscriptions.Remove(id);
        pref.Revision++;
        state.Preferences[user] = pref;
    }

    public static void ResetUser(QueueState state, Guid user, long policyRevision, long preferencesRevision)
    {
        if (user == Guid.Empty) throw new QueueException("NotFound");
        if ((state.Preferences.GetValueOrDefault(user)?.Revision ?? 0) != preferencesRevision)
            throw new QueueException("RevisionChanged");
        var old = state.Policy;
        var accounts = new Dictionary<Guid, ProposalAuthority>(old.Accounts);
        accounts.Remove(user);
        UpdatePolicy(state, new Policy { Accounts = accounts, DefaultAuthority = old.DefaultAuthority,
            ActivityDays = old.ActivityDays, DelayHours = old.DelayHours, AdministratorApprovalDays = old.AdministratorApprovalDays,
            ActivityWaitTimeoutEnabled = old.ActivityWaitTimeoutEnabled, ActivityWaitTimeoutDays = old.ActivityWaitTimeoutDays,
            RecentHistoryDays=old.RecentHistoryDays,
             AutomaticDeletion = old.AutomaticDeletion, SeerrManagedDeletionAcknowledged = old.SeerrManagedDeletionAcknowledged,
             FilterDisplayedRequestsByUserActivity = old.FilterDisplayedRequestsByUserActivity, RejectionDays = old.RejectionDays,
            RequireAdministratorApproval = old.RequireAdministratorApproval,
            Suspended = old.Suspended }, policyRevision);
        UpdatePreferences(state, user, preferencesRevision, 48, true);
        UpdatePersonalTimelines(state, user, 0, 0,0);
        state.Preferences[user].Subscriptions.Clear();
    }
    public static int ResetAllUserPermissions(QueueState state, long policyRevision)
    {
        var count = state.Policy.Accounts.Count;
        UpdateManualPermissions(state, state.Policy.DefaultAuthority, [], policyRevision);
        return count;
    }

    public static void UpdateManualPermissions(QueueState state, ProposalAuthority authority,
        Dictionary<Guid, ProposalAuthority> accounts, long policyRevision)
    {
        var policy = state.Policy;
        UpdatePolicy(state, new Policy {
            Accounts = accounts, DefaultAuthority = authority, ActivityDays = policy.ActivityDays, AdministratorApprovalDays = policy.AdministratorApprovalDays,
            ActivityWaitTimeoutEnabled = policy.ActivityWaitTimeoutEnabled, ActivityWaitTimeoutDays = policy.ActivityWaitTimeoutDays,
            RecentHistoryDays=policy.RecentHistoryDays,
            DelayHours = policy.DelayHours, AutomaticDeletion = policy.AutomaticDeletion,
            FilterDisplayedRequestsByUserActivity = policy.FilterDisplayedRequestsByUserActivity, RejectionDays = policy.RejectionDays,
            SeerrManagedDeletionAcknowledged = policy.SeerrManagedDeletionAcknowledged,
            RequireAdministratorApproval = policy.RequireAdministratorApproval, Suspended = policy.Suspended
        }, policyRevision);
    }

    public static UserProposal Project(QueueState state, Proposal p, Guid caller, DateTimeOffset now, bool executionIntegrated = false)
    {
        Expire(state, p, now);
        var snapshot = Snapshot(state, p.Target, caller);
        p.Consents.TryGetValue(caller, out var consent);
        var answer = consent is not null && (consent.Answer == Answer.Yes && consent.Snapshot == snapshot || RejectionActive(state, p, caller, consent, now)) ? consent.Answer : (Answer?)null;
        var ownActivity = state.Activity.SingleOrDefault(a => a.UserId == caller && a.Key == p.Target.ActivityKey);
        var historicalReview = HistoricalMediaNeedsReview(p);
        var action = !historicalReview && !p.Terminal && p.Claim is null && VotingEligible(state, p, caller, now) && answer != Answer.Yes
            ? "ApproveCurrentSnapshot" : "None";
        var handlerAuthorityIntegrated = executionIntegrated && p.Workflow is not null && p.Target.ArrTarget is not null;
        var progress = UserProgress.For(state, p, handlerAuthorityIntegrated);
        return new UserProposal(p.Id, p.Target.Title, p.OwnerId == caller ? "Yours" : "Anonymous",
            historicalReview ? "Blocked" : p.Status.ToString(), historicalReview ? "HistoricalTargetReviewRequired" : UserProgress.PublicReason(p.Reason),
            p.Revision, historicalReview ? null : p.NotBefore, p.OwnerId == caller && !p.Terminal && p.Claim is null,
             snapshot, answer, ownActivity?.At is {} activityAt && activityAt != DateTimeOffset.MinValue ? activityAt : null, action) {
                CreatedAt = p.CreatedAt,
                StatusLabel = progress.Label,
                StatusHelp = progress.Help,
                ScheduledFor = progress.ScheduledFor,
                Timeline = progress.Timeline,
                EvaluatedAt = now,
                LastCheckedAt = p.LastCheckedAt,
                 CheckRefreshHelp = historicalReview || p.Terminal || p.Claim is not null ? "" : "Safety checks retry about every minute while the server is running, and after relevant changes. Slow checks may take longer. Rechecking does not execute removal.",
                ActivityWindowDays = state.Policy.ActivityDays,
                 SafetyDelayHours = p.Workflow is not null ? 0 : p.Terminal ? p.DelayFloorHours : Math.Max(state.Policy.DelayHours, p.DelayFloorHours),
                ClosedCheckpoint = p.ClosedCheckpoint is "checks" or "delay" or "approval" or "activity-timeout" ? p.ClosedCheckpoint : null,
                ClosureExplanation = p.Terminal && p.Status != ProposalStatus.Completed ? progress.Help : null,
                MediaKind = p.Target.Kind.ToString(),
                 CanConsent = !historicalReview && !p.Terminal && p.Claim is null && VotingEligible(state, p, caller, now),
                OwnRejectionUntil = consent is not null && RejectionActive(state, p, caller, consent, now) ? consent.RejectionUntil : null,
                ConsentStatus = answer==Answer.Yes?"Allowed":answer==Answer.No?"Kept":p.Inactive&&p.ActivityVerifiedAt is not null?"Not needed":IsRecent(state,p.Target,caller,now)?"Awaiting consent":"Not required",
                ActivityStatus = p.Reason switch
                {
                    "ActivityCoverageIncomplete" => "History incomplete",
                    "VerificationUnavailable" => "Verification unavailable",
                    "PlaybackActive" => "Playing",
                    _ when p.ActivityVerifiedAt is null => "Not verified",
                    _ => p.Inactive ? "Inactive" : "Recent activity"
                },
                RequesterLabel = p.RequiresAutomaticRuleValidation&&p.RequesterId is null?"Automation · requester unknown":p.OwnerId==caller?"You":"Another requester",
                ExpiresAt = ExpirationDeadline(state,p),
                  Stage = historicalReview ? "Safety checks" : p.Terminal ? "History" : p.Workflow is not null && p.Claim is null && p.FilesDeletedAt is null ? "Handler" : p.Status is ProposalStatus.Waiting or ProposalStatus.Ready ? "Queued" :
                    p.Status is ProposalStatus.Claimed or ProposalStatus.Uncertain or ProposalStatus.FilesDeleted ? "Processing" :
                    p.Reason == "AdministratorApprovalRequired" ? "Administrator review" : p.Reason == "ConsentRequired" ? "Consent" : "Safety checks",
                  HandlerName = p.Workflow is { } workflow ? RequestWorkflowRules.Resolve(state, workflow.HandlerId,
                      RequestContributions.Selection(state, p).Origin)?.Name ?? "Unavailable workflow" : null,
                 HandlerProblem = p.Workflow?.Problem,
                 HandlerOutcome = p.Workflow?.Outcome.ToString(),
                  HandlerAuthorityIntegrated = handlerAuthorityIntegrated
            };
    }

    public static Proposal Find(QueueState state, Guid id) => state.Proposals.SingleOrDefault(p => p.Id == id)
        ?? throw new QueueException("NotFound");

    public static void BreakCoverage(QueueState state, string reason, DateTimeOffset now)
    {
        state.CoverageSince = now;
        state.CoverageHealthy = false;
        state.CoverageProblem = reason;
        foreach (var p in state.Proposals.Where(p => !p.Terminal && p.Claim is null && !HistoricalMediaNeedsReview(p)))
        { Block(p, "ActivityCoverageIncomplete"); p.Revision++; }
    }

    public static int ActivityDays(QueueState state, Guid user) => Math.Max(state.Policy.ActivityDays, state.Preferences.GetValueOrDefault(user)?.ActivityDays ?? 0);
    public static bool VotingEligible(QueueState state, Proposal proposal, Guid user, DateTimeOffset now) =>
        !state.Policy.FilterDisplayedRequestsByUserActivity || IsRecent(state, proposal.Target, user, now);

    // Retain saved answers for history. A changed activity snapshot returns the user
    // to ordinary activity consent; expiry never supplies consent for newer activity.
    private static bool RejectionActive(QueueState state, Proposal proposal, Guid user, Consent consent, DateTimeOffset now) =>
        consent.Answer == Answer.No && !state.Activity.Any(a => a.UserId == user && a.Key == proposal.Target.ActivityKey && a.At > consent.At) &&
        (consent.RejectionUntil is null || now < consent.RejectionUntil);
    private static bool IsRecent(QueueState state, VerifiedTarget target, Guid user, DateTimeOffset now) =>
        state.Activity.Any(a => a.UserId == user && a.Key == target.ActivityKey &&
            (a.At >= now.AddDays(-ActivityDays(state, user)) || a.Sessions.Count > 0));

    private static void RequireMutable(Proposal p, long revision)
    {
        if (p.Revision != revision) throw new QueueException("RevisionChanged");
        if (p.Terminal || p.Claim is not null) throw new QueueException("AlreadyClaimedOrClosed");
    }

    private static void ExtendDelay(QueueState state, Proposal p, Guid user) => p.DelayFloorHours = Math.Max(
        p.DelayFloorHours, Math.Max(state.Policy.DelayHours, state.Preferences.GetValueOrDefault(user)?.DelayHours ?? 48));

    private static void ExtendApprovalDeadline(QueueState state, Proposal p)
    {
        if (p.ApprovalWaitingSince is not { } since) return;
        var days = Math.Max(state.Policy.AdministratorApprovalDays, state.Preferences.GetValueOrDefault(p.OwnerId)?.AdministratorApprovalDays ?? 0);
        var deadline = since.AddDays(days);
        if (p.ApprovalDeadline is null || deadline > p.ApprovalDeadline) p.ApprovalDeadline = deadline;
    }

    private static void ExtendDeadline(Proposal p)
    {
        if (p.EligibleSince is not { } since) return;
        var next = since.AddHours(p.DelayFloorHours);
        if (p.NotBefore is null || next > p.NotBefore) p.NotBefore = next;
    }

    private static void Block(Proposal p, string reason)
    { p.Status = ProposalStatus.Blocked; p.Reason = reason; p.EligibleSince = null;
        if (reason != "AdministratorApprovalRequired") p.Inactive = false;
    }
}
