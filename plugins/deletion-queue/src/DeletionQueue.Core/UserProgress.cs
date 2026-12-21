namespace DeletionQueue.Core;

// Shared operational milestones only. Never project identities, individual votes,
// viewer activity times, administrator identity, storage evidence or upstream data.
internal sealed record UserProgress(string Label, string Help, DateTimeOffset? ScheduledFor, RemovalCheckpoint[] Timeline)
{
    public static string Checkpoint(Proposal p) => p.Status is ProposalStatus.Waiting or ProposalStatus.Ready ? "delay" : p.Reason == "AdministratorApprovalRequired" ? "approval" : "checks";
    public static string PublicReason(string reason) => reason switch {
        "DispatchStopped" or "RemovalIncomplete" => reason,
        "ActivityCoverageIncomplete" or "ConsentRequired" or "AdministratorApprovalRequired" or "PlaybackActive" or "Suspended" or "PolicyChanged" or
        "ClockUnverified" or "OwnerNotAuthorized" or "TargetVerificationRequired" or "AutomaticRuleVerificationRequired" or "VerificationRequired" or "LocalCheckpointRequired" or "SeerrDelegationRequired" or
          "AdministratorApprovalExpired" or "ActivityWaitExpired" or "AutomaticRuleNoMatchExpired" or "VerificationUnavailable" or "DelayRequired" or "Ready" or "Claimed" or "OutcomeUncertain" or "FilesDeleted" or "Completed" or "Cancelled" or "HandlerCancelled" or "AdministratorDenied" or "RequestExpired" or "RemovedOutsideQueue" or "RequestClosedOutsideQueue" or "UpstreamTargetMissing" => reason,
        _ => "VerificationRequired"
    };
    public static UserProgress For(QueueState state, Proposal p, bool handlerAuthorityIntegrated = false)
    {
        if (p.Status == ProposalStatus.Blocked && p.Reason == "RemovalIncomplete")
            return new("Removal incomplete", "The provider confirmed earlier changes. Remaining steps were stopped. Ask an administrator to review monitoring and files in the provider.", null,
                [new("requested", "Requested", "complete", p.CreatedAt), new("removing", "Removal incomplete", "stopped")]);
        if (p.Status == ProposalStatus.Cancelled && p.Reason == "DispatchStopped")
            return new("Removal stopped", "Final checks did not complete. No removal command was sent. Review the request before submitting a new one.", null,
                [new("requested", "Requested", "complete", p.CreatedAt), new("closed", "Stopped before removal", "complete", p.ClosedAt)]);
        if (QueueRules.HistoricalMediaNeedsReview(p))
            return new("New request needed",
                "The old request did not verify the exact files. The owner can use Undo, then request removal again from the media page. Earlier approvals won’t carry over.",
                null, [new("requested", "Requested", "complete", p.CreatedAt), new("checks", "New request needed", "current")]);
        if (!p.Terminal && p.Claim is null && p.Reason == "TargetVerificationRequired" && p.LastCheckEvidence?.TargetDifferences.Count > 0)
            return new("Media needs review",
                "The saved target doesn’t match the current media. Ask an administrator to check the media connection and file mapping.",
                null, [new("requested", "Requested", "complete", p.CreatedAt), new("checks", "Media needs review", "current")]);
        if (p.Status == ProposalStatus.Expired && p.Reason == "AutomaticRuleNoMatchExpired")
            return new("Rule no longer matches", "The request expired without attempting removal.", null,
                [new("requested", "Requested", "complete", p.CreatedAt), new("closed", "Expired", "complete", p.ClosedAt)]);
        if (!p.Terminal && p.Claim is null && p.Workflow?.Problem == "AutomaticRuleVerificationRequired")
            return new("Waiting for a rule match", "A rule no longer matches. The request can expire if a later check confirms it still does not match.", null,
                [new("requested", "Requested", "complete", p.CreatedAt), new("workflow", "Waiting for a rule match", "current")]);
        if (p.Workflow is { } closedWorkflow && p.Status == ProposalStatus.Cancelled && p.Reason == "HandlerCancelled")
            return new("Cancelled by handler", "The configured handler cancelled this request. No media removal was authorized by this decision. Earlier answers and notices are retained.", null, [
                new("requested", "Requested", "complete", p.CreatedAt),
                new("workflow", "Handler cancelled request", "cancelled", closedWorkflow.EvaluatedAt),
                new("closed", "Cancelled", "complete", p.ClosedAt)
            ]);
        if (p.Workflow is { } workflow && !p.Terminal && p.Claim is null && p.FilesDeletedAt is null)
        {
            var enabled = handlerAuthorityIntegrated && ArrRemovalRules.ExecutionEnabled(state, p.Target);
            var workflowLabel = workflow.Problem is not null ? "Handler needs review" : workflow.Outcome switch
            {
                Workflows.WorkflowOutcome.Remove when !enabled => "Handler matched · removal unavailable",
                Workflows.WorkflowOutcome.Remove when p.Status == ProposalStatus.Ready => "Ready for removal",
                Workflows.WorkflowOutcome.Remove => CheckLabel(p.Reason),
                Workflows.WorkflowOutcome.Cancel => "Handler cancellation pending",
                _ when workflow.EvaluatedAt is null => "Awaiting first rule check",
                _ when p.Reason is "ActivityCoverageIncomplete" or "VerificationUnavailable" or "PlaybackActive" or "ConsentRequired" or "AdministratorApprovalRequired" => CheckLabel(p.Reason),
                _ => "Conditions not met"
            };
            var workflowHelp = workflow.Problem == "WorkflowConsentScopeChanged"
                ? "The handler's consent scope changed. Original answers and notices are retained, not reused as new consent. An administrator must replace the affected consent block to request fresh answers."
                : workflow.Problem == "WorkflowHandlerUnavailable" ? "The selected handler is missing or disabled. Existing answers and history are retained. An administrator must review the handler; no replacement is selected automatically."
                : workflow.Problem is not null ? "An administrator needs to review this request’s workflow before removal can continue."
                : workflow.Outcome == Workflows.WorkflowOutcome.Pending && workflow.EvaluatedAt is null ? "The scheduled task has not evaluated this request yet."
                : workflow.Outcome == Workflows.WorkflowOutcome.Pending && p.Reason == "WorkflowPending" ? "The last check did not authorize removal. Review the workflow conditions and any outstanding decisions."
                : !handlerAuthorityIntegrated ? "The handler result is not removal authority. Automatic removal is unavailable."
                : !enabled ? "Removal is paused or the provider is not enabled for removal."
                : p.Status == ProposalStatus.Ready ? "The handler is ready. The scheduled task will check again before attempting removal."
                : p.Reason == "WorkflowPending" ? "The configured handler is waiting for its conditions."
                : Reason(p.Reason);
            var handler = Workflows.RequestWorkflowRules.Resolve(state, workflow.HandlerId,
                Workflows.RequestContributions.Selection(state, p).Origin);
            return new(workflowLabel, workflowHelp, null, [
                new("requested", "Requested", "complete", p.CreatedAt),
                new("workflow", handler is null ? "Handler unavailable" : "Handler: " + handler.Name, "current", workflow.EvaluatedAt),
                new("removing", enabled ? "Removal" : "Removal unavailable", "pending")
            ]);
        }
        if (p.Workflow is not null)
        {
            var (handlerLabel, handlerHelp) = p.Status switch
            {
                ProposalStatus.Claimed => ("Removing", "A removal attempt has started. Its outcome is being checked."),
                ProposalStatus.Uncertain => ("Needs review", "The removal outcome could not be verified. No automatic repeat attempt will be made."),
                ProposalStatus.FilesDeleted or ProposalStatus.Completed => ("Provider confirmed removal", "The provider confirmed the recorded effects. This does not verify files on disk."),
                ProposalStatus.Expired when p.Reason == "AdministratorDenied" => ("Denied", "This request was denied and closed."),
                ProposalStatus.Expired => ("Expired", "The request closed without attempting removal."),
                _ => ("Cancelled", "This request closed without attempting removal.")
            };
            return new(handlerLabel, handlerHelp, null, [
                new("requested", "Requested", "complete", p.CreatedAt),
                new("removing", "Removal started", p.Claim is null ? "stopped" : p.FilesDeletedAt is null ? "current" : "complete", p.Claim?.At),
                new("confirmed", "Removal confirmed", p.FilesDeletedAt is null ? "pending" : "complete", p.FilesDeletedAt),
                new("closed", handlerLabel, p.Terminal ? "complete" : "pending", p.ClosedAt)
            ]);
        }
        var queued = p.Status is ProposalStatus.Waiting or ProposalStatus.Ready;
        var automatic = state.Policy.AutomaticDeletion && state.Policy.SeerrManagedDeletionAcknowledged && !state.Policy.Suspended;
        var scheduled = queued && automatic ? p.NotBefore : null;
        var (label, help) = p.Status switch {
            ProposalStatus.Blocked => (CheckLabel(p.Reason), Reason(p.Reason)),
            ProposalStatus.Waiting when !automatic => ("Removal paused", "Automatic removal is disabled or paused. The delay date is not a scheduled removal."),
            ProposalStatus.Waiting => ("Scheduled", "Removal can happen no earlier than the displayed date, after fresh safety checks. This is not a guaranteed execution time."),
            ProposalStatus.Ready when !automatic => ("Removal paused", "The delay has passed, but automatic removal is disabled or paused."),
            ProposalStatus.Ready => ("Ready for removal", "The delay has passed. Removal is waiting for the next successful safety check; no exact execution time is guaranteed."),
            ProposalStatus.Claimed => ("Removing", "A removal attempt has started. Its outcome is being checked."),
            ProposalStatus.Uncertain => ("Needs review", "The removal outcome could not be verified. No automatic repeat attempt will be made."),
            ProposalStatus.FilesDeleted when p.Target.ArrTarget is not null => ("Provider confirmed removal", "The provider confirmed the recorded effects. This does not verify files on disk."),
            ProposalStatus.FilesDeleted => ("Removal confirmed", "Seerr confirmed the removal. The queue is recording completion; request history is retained."),
            ProposalStatus.Completed => ("Completed", "The removal was confirmed and recorded. Request history is retained."),
            ProposalStatus.Cancelled when p.Reason=="RemovedOutsideQueue" => ("Removed outside the queue", "Seerr reports this media edition was deleted outside this queue. The pending removal was closed without sending another deletion. The queue did not perform the removal."),
            ProposalStatus.Cancelled when p.Reason=="RequestClosedOutsideQueue" => ("Closed in Seerr", "The upstream request was declined outside this queue. The pending removal was closed without changing Seerr or its request history."),
            ProposalStatus.Cancelled when p.Reason=="UpstreamTargetMissing" => ("Upstream record missing", "The verified Seerr association no longer returns this record. This queue request was closed without attempting removal; missing records are not proof that files were deleted."),
            ProposalStatus.Cancelled => ("Cancelled", "This removal request was withdrawn using Undo. It will not be executed."),
            ProposalStatus.Expired when p.Reason == "AdministratorDenied" => ("Denied", "This request was denied and closed. A new removal request can be submitted."),
            ProposalStatus.Expired when p.Reason == "AdministratorApprovalExpired" => ("Expired", "The administrator approval deadline passed. This request is closed."),
            ProposalStatus.Expired when p.Reason == "ActivityWaitExpired" => ("Expired", "The activity/consent waiting limit passed. This request is closed without removal."),
            ProposalStatus.Expired => ("Expired", "This request was not accepted within 30 days and is now closed."),
            _ => ("Pending checks", "The queue is checking this request. No removal time is confirmed.")
        };
        var closedWithoutRemoval = p.Terminal && p.Status != ProposalStatus.Completed;
        var started = p.Claim is not null;
        var removed = p.FilesDeletedAt is not null;
        var checksPassed = p.EligibleSince is not null || started || removed;
        var delayPassed = p.Status is ProposalStatus.Ready or ProposalStatus.Claimed or ProposalStatus.Uncertain or ProposalStatus.FilesDeleted or ProposalStatus.Completed;
        var steps = new RemovalCheckpoint[] {
            new("requested", "Requested", "complete", p.CreatedAt),
            new("checks", !checksPassed && !p.Terminal ? p.Reason == "ConsentRequired" ? "Awaiting consent" : p.Reason == "AdministratorApprovalRequired" ? "Administrator review" : "Safety checks" : "Checks & consent", closedWithoutRemoval ? "stopped" : checksPassed ? "complete" : "current", checksPassed ? p.EligibleSince : null),
            new("delay", "Safety delay", closedWithoutRemoval ? "stopped" : delayPassed ? "complete" : queued ? "current" : "pending", queued || started || removed ? p.NotBefore : null),
            new("removing", "Removal started", started ? removed ? "complete" : "current" : closedWithoutRemoval ? "stopped" : "pending", p.Claim?.At),
            new("confirmed", "Removal confirmed", removed ? "complete" : closedWithoutRemoval ? "stopped" : "pending", p.FilesDeletedAt),
            new("closed", p.Terminal ? label : "Completed", p.Terminal ? "current" : "pending", p.ClosedAt)
        };
        if (closedWithoutRemoval && p.ClosedCheckpoint is "checks" or "delay") {
            var index = Array.FindIndex(steps, step => step.Key == p.ClosedCheckpoint);
            steps[index] = steps[index] with { State = "cancelled", At = index == 2 ? p.NotBefore : p.ClosedAt,
                DateLabel = index == 2 && p.NotBefore is not null ? "Abandoned earliest date" : "Stopped at" };
            if (index > 1) steps[1] = steps[1] with { State = "complete", At = p.ClosedChecksAt };
            steps[^1] = steps[^1] with { State = "complete" };
        }
        steps[1] = steps[1] with { Label = p.Inactive && p.ActivityVerifiedAt is not null ? "Inactive" : "Consent and activity", At = steps[1].At ?? p.ActivityVerifiedAt };
        if (state.Policy.RequireAdministratorApproval || p.ApprovalWaitingSince is not null || p.AdministratorApproval is not null || p.Reason == "AdministratorDenied") {
            var approved = p.AdministratorApproval is not null && (p.Terminal || QueueRules.AdministratorApprovalCurrent(state, p));
            var denied = p.Reason == "AdministratorDenied";
            var expired = p.Reason == "AdministratorApprovalExpired";
            if ((denied || expired) && steps[1].State == "cancelled") steps[1] = steps[1] with { State = "stopped" };
            var approval = new RemovalCheckpoint("approval", "Administrator consent", denied || expired ? "cancelled" : approved ? "complete" : p.Reason == "AdministratorApprovalRequired" ? "current" : p.Terminal ? "stopped" : "pending",
                denied ? p.ClosedAt : approved ? null : p.ApprovalDeadline) { Decision = denied ? "denied" : approved ? "approved" : p.Reason == "AdministratorApprovalExpired" ? "expired" : "pending", DateLabel = !approved && !denied && p.ApprovalDeadline is not null ? "Decision deadline" : null };
            steps = steps.Take(2).Append(approval).Concat(steps.Skip(2)).ToArray();
        }
        // These are alternative eligibility routes, not separate mandatory waits:
        // no recent viewers OR current consent from every relevant recent viewer.
        // Both still require verified history, no active playback and all other gates.
        var checksComplete = checksPassed || p.Reason == "AdministratorApprovalRequired" || p.ClosedChecksAt is not null;
        var inactive = p.Inactive && p.ActivityVerifiedAt is not null;
        var lookback = state.Activity.Where(a=>a.Key==p.Target.ActivityKey).Select(a=>QueueRules.ActivityDays(state,a.UserId)).DefaultIfEmpty(state.Policy.ActivityDays).Max();
        steps[1] = steps[1] with { Paths = [
            new("activity", "All users inactive", inactive && checksComplete ? "complete" : checksComplete ? "skipped" : p.Terminal ? "stopped" : p.Reason == "ConsentRequired" ? "skipped" : "current") { DurationDays = lookback },
            new("consent", "Viewer decisions checked", checksComplete ? inactive ? "skipped" : "complete" : p.Terminal ? "stopped" : p.Reason == "ConsentRequired" ? "current" : "pending")
        ] };
        if(state.Policy.ActivityWaitTimeoutEnabled || p.Reason=="ActivityWaitExpired") {
            var expired=p.Reason=="ActivityWaitExpired";
            var limit=expired && p.ClosedAt is {} closed ? (closed-p.CreatedAt).TotalDays : state.Policy.ActivityWaitTimeoutDays;
            var deadline=expired?p.ClosedAt:p.Status==ProposalStatus.Blocked && !QueueRules.AdministratorReviewWaiting(state,p)?p.CreatedAt.AddDays(state.Policy.ActivityWaitTimeoutDays):(DateTimeOffset?)null;
            steps[1]=steps[1] with{Paths=steps[1].Paths.Append(new("activity-timeout","Activity/consent wait expired",expired?"cancelled":checksComplete||p.Terminal?"stopped":"pending",deadline){DurationDays=limit,DateLabel="Waiting deadline (from request creation)"}).ToArray()};
        }
        var delayIndex = Array.FindIndex(steps,s=>s.Key=="delay");
        steps[delayIndex] = steps[delayIndex] with { DurationHours = p.Terminal ? p.DelayFloorHours : Math.Max(p.DelayFloorHours,state.Policy.DelayHours) };
        var approvalIndex = Array.FindIndex(steps,s=>s.Key=="approval");
        if(approvalIndex>=0 && (state.Policy.RequireAdministratorApproval || p.Terminal || p.AdministratorApproval is not null)) {
            var approval=steps[approvalIndex];
            var limit=p.ApprovalDeadline is {} deadline && p.ApprovalWaitingSince is {} since
                ? (deadline-since).TotalDays : Math.Max(state.Policy.AdministratorApprovalDays,state.Preferences.GetValueOrDefault(p.OwnerId)?.AdministratorApprovalDays??0);
            steps[approvalIndex]=approval with { DurationDays=limit, Paths=[
                new("approved","Approved",approval.Decision=="approved"?"complete":closedWithoutRemoval?"stopped":"pending"),
                new("approval-timeout","Denied or timed out",approval.Decision is "denied" or "expired"?"cancelled":approval.Decision=="approved"?"skipped":p.Terminal?"stopped":"pending",approval.Decision=="denied"?p.ClosedAt:approval.Decision=="approved"?null:p.ApprovalDeadline){DurationDays=limit,DateLabel="Decision deadline"}
            ] };
        }
        return new(label, help, scheduled, steps);
    }
    private static string CheckLabel(string reason) => reason switch {
        "ConsentRequired" => "Awaiting consent",
        "AdministratorApprovalRequired" => "Awaiting administrator approval",
        "ActivityCoverageIncomplete" => "Waiting for verified history",
        "VerificationUnavailable" => "Verification unavailable · retrying",
        "PlaybackActive" => "Waiting for playback to stop",
        "Suspended" => "Removal paused",
        "ClockUnverified" => "Waiting for server timing checks",
        "OwnerNotAuthorized" => "Access review needed",
        "AutomaticRuleVerificationRequired" => "Waiting for automatic rule verification",
        "TargetVerificationRequired" => "Waiting for media verification",
        "LocalCheckpointRequired" => "Waiting for storage verification",
        "SeerrDelegationRequired" => "Waiting for removal-service verification",
        "ArrEffectContractUnreviewed" => "Provider API needs verification",
        _ => "Awaiting safety verification"
    };
    private static string Reason(string reason) => reason switch {
        "ActivityCoverageIncomplete" => "Jellyfin playback history could not be fully verified yet. Removal stays blocked until a complete media-history check and healthy activity collector are available.",
        "VerificationUnavailable" => "Fresh verification could not be completed. The queue will retry automatically; no removal is scheduled until checks succeed.",
        "ConsentRequired" => "Required viewer consent is missing or a temporary Keep block is active. Keep ends at its saved deadline or on that user's new activity; new activity then requires normal activity consent and safety-delay checks. Retrying alone does not supply consent or skip the activity window.",
        "AdministratorApprovalRequired" => "Administrator approval is required before this request can proceed.",
        "PlaybackActive" => "The media is currently in use. Removal will wait until safety checks can pass.",
        "Suspended" or "PolicyChanged" => "Removal is paused while the current policy and safety requirements are checked.",
        "ClockUnverified" => "The server clock could not be verified. Removal is paused until timing checks recover.",
        "OwnerNotAuthorized" => "This request no longer meets the required access or ownership checks.",
        "AutomaticRuleVerificationRequired" => "The originating automatic rule must still be enabled and match current evidence. Missing or changed conditions block progress.",
        "TargetVerificationRequired" or "VerificationRequired" => "The media target and current safety conditions still need verification.",
        "LocalCheckpointRequired" => "The queue's storage checkpoint could not be verified. Removal is paused.",
        "SeerrDelegationRequired" => "The configured removal service could not be verified. Removal is paused.",
        _ => "Removal is waiting for safety checks. No removal time is confirmed."
    };
}
