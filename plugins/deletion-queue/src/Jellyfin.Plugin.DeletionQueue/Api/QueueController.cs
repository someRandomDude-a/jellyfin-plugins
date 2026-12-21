using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using DeletionQueue.Core.Workflows;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DeletionQueue.Api;

[ApiController]
[Authorize]
[Route("DeletionQueue")]
[TypeFilter(typeof(QueueApiFilter))]
[RequestSizeLimit(32768)]
public sealed class QueueController(QueueRuntime runtime, LiveIdentity identity, TargetResolver targets,
    IUserManager users, IServerApplicationHost host, TimeProvider clock,
    EnhancedConnection enhanced, SeerrRequesterConnections? requesterConnections = null) : ControllerBase
{
    [AllowAnonymous, HttpGet("assets/{name}")]
    public IActionResult Asset(string name) => name switch
    {
        "admin.css" => Resource("admin.css", "text/css"),
        "integrated.js" => Resource("integrated.js", "application/javascript"),
        "timeline.js" => Resource("timeline.js", "application/javascript"),
        "timeline.css" => Resource("timeline.css", "text/css"),
        "integrated.css" => Resource("integrated.css", "text/css"),
        _ => NotFound()
    };

    [HttpGet("proposals")]
    public IActionResult List([FromQuery] int skip = 0, [FromQuery] int take = 50, [FromQuery] string view = "all",[FromQuery]string scope="visible")
    {
        var caller = identity.Caller(User, administrator: scope == "all-users");
        if(scope is not ("visible" or "all-users"))throw new QueueException("InvalidPagination");
        if (skip < 0 || take is < 1 or > 100) throw new QueueException("InvalidPagination");
        if (view is not ("all" or "active" or "history")) throw new QueueException("InvalidPagination");
        var state = runtime.ReadForEvaluation();
        var now = clock.GetUtcNow();
        foreach (var proposal in state.Proposals) QueueRules.Expire(state, proposal, now);
        return Ok(state.Proposals
            .Where(p => view == "all" || (view == "history" ? p.Terminal : !p.Terminal))
            .Where(p => scope == "all-users" || QueueRules.VotingEligible(state, p, caller.Id, now) ||
                p.OwnerId == caller.Id && QueueRules.HistoricalMediaNeedsReview(p))
            .OrderByDescending(p => view == "history" ? p.ClosedAt ?? p.CreatedAt : p.CreatedAt)
            .Where(p => targets.Accessible(caller.Id, p)).Skip(skip).Take(take)
            .Select(p => {var projected=QueueRules.Project(state,p,caller.Id,now,QueueRuntime.DirectArrExecutionIntegrated);return scope=="all-users"?projected with{RequesterLabel=p.RequiresAutomaticRuleValidation&&p.RequesterId is null?"Automation · requester unknown":users.GetUserById(p.RequesterId??p.OwnerId)?.Username??"Requester unavailable"}:projected;}).ToArray());
    }

    [HttpGet("proposals/{id:guid}")]
    [HttpGet("proposals/{id:guid}/status")]
    public IActionResult Detail(Guid id)
    {
        var caller = identity.Caller(User);
        var state = runtime.ReadForEvaluation();
        var p = Visible(state, id, caller.Id);
        return Ok(QueueRules.Project(state, p, caller.Id, clock.GetUtcNow(), QueueRuntime.DirectArrExecutionIntegrated));
    }

    [HttpGet("admin/approvals")]
    public IActionResult Approvals([FromQuery]int skip=0,[FromQuery]int take=50){
        var caller=identity.Caller(User,administrator:true);if(skip<0||take is <1 or >100)throw new QueueException("InvalidPagination");var state=runtime.ReadForEvaluation();var now=clock.GetUtcNow();
        foreach(var p in state.Proposals)QueueRules.Expire(state,p,now);
        return Ok(state.Proposals.Where(p => !p.Terminal && p.Claim is null && !QueueRules.HistoricalMediaNeedsReview(p) &&
                QueueRules.AdministratorApprovalConfigured(state, p) &&
                (p.Workflow is null ? p.Reason == "AdministratorApprovalRequired" : p.Reason == "WorkflowPending") &&
                !CurrentApproval(p)).OrderBy(p=>p.ApprovalDeadline).ThenBy(p=>p.CreatedAt)
            .Where(p => targets.Accessible(caller.Id, p)).Skip(skip).Take(take)
            .Select(p=>QueueRules.Project(state,p,caller.Id,now,QueueRuntime.DirectArrExecutionIntegrated) with{CanApprove=true,CanConsent=false,CanUndo=false,AdministratorApprovalSnapshot=QueueRules.AdministratorSnapshot(state,p),RequesterLabel=p.RequiresAutomaticRuleValidation&&p.RequesterId is null?"Automation · requester unknown":users.GetUserById(p.RequesterId??p.OwnerId)?.Username??"Requester unavailable"}).ToArray());

        bool CurrentApproval(Proposal p) => QueueRules.AdministratorApprovalCurrent(state, p) &&
            p.AdministratorApproval is { } approval && identity.Account(approval.UserId) is { Enabled: true, Administrator: true } &&
            targets.Accessible(approval.UserId, p.Target);
    }

    [HttpPost("targets/preview")]
    public async Task<IActionResult> Preview(TargetSelection selection, CancellationToken ct)
    {
        var caller = identity.Caller(User);
        _ = RequestWorkflowRules.ManualEntry(runtime.ReadForEvaluation(), caller);
        var target = await targets.ResolveForIntakeAsync(caller, selection, ct);
        var state = runtime.ReadForEvaluation();
        var entry = RequireManualIntake(state, identity.Caller(User), target);
        QueueRules.RequireHistoricalIntake(state, target, clock.GetUtcNow());
        return Ok(new { target.Title, target.Fingerprint, Snapshot = QueueRules.Snapshot(state, target, caller.Id),
            target.Kind, target.Is4K, Selection = selection, target.RequestOnly, SeasonNumber = target.ArrTarget?.SeasonNumber,
            HandlerName = entry is null ? null : state.RuleWorkflows?.Manual.SingleOrDefault(rule => rule.Id == entry.Id)?.Name ??
                state.RequestWorkflows?.Handlers.SingleOrDefault(handler => handler.Id == entry.HandlerId)?.Name,
            ExecutionAvailable = QueueRuntime.DirectArrExecutionIntegrated && ArrRemovalRules.ExecutionEnabled(state, target) });
    }

    [HttpPost("targets/items/{id:guid}/preview")]
    public Task<IActionResult> PreviewItem(Guid id, CancellationToken ct) => Preview(new(id, null, false), ct);

    [HttpGet("targets/items/{id:guid}/capabilities")]
    public IActionResult Capabilities(Guid id)
    {
        var caller = identity.Caller(User);
        var state = runtime.Read();
        return Ok(new { CanPropose = targets.Accessible(caller.Id, id) && QueueRules.Authority(state, caller.Id) != ProposalAuthority.Denied && RequestWorkflowRules.ManualAllowed(state, caller) });
    }

    [HttpGet("targets/items/{id:guid}/removal")]
    public async Task<IActionResult> ItemRemoval(Guid id)
    {
        var caller = identity.Caller(User);
        var selectedId = id;
        id = targets.ContextItem(caller.Id, id, out var television);
        if (!targets.Accessible(caller.Id, id)) throw new QueueException("TargetUnavailable");
        var state = runtime.Read(); var now = clock.GetUtcNow();
        var matching = state.Proposals.Where(p => p.Target.JellyfinItemId == id && targets.Accessible(caller.Id, p)).ToArray();
        foreach (var p in matching) QueueRules.Expire(state, p, now);
        var authority = QueueRules.Authority(state, caller.Id);
        var canPropose = authority != ProposalAuthority.Denied && RequestWorkflowRules.ManualAllowed(state, caller);
        string? reason = canPropose ? null : "ProposalNotPermitted";
        if (matching.Any(p => !p.Terminal) && !matching.Any(p => !p.Terminal && QueueRules.VotingEligible(state, p, caller.Id, now))) {
            canPropose = false; reason = "ConsentNotPermitted";
        }
        var chooseScope = television && authority != ProposalAuthority.Denied && RequestWorkflowRules.ManualAllowed(state, caller);
        if (!television && canPropose && !matching.Any(p => !p.Terminal)) {
            try {
                VerifiedTarget target;
                target = await targets.ResolveForIntakeAsync(caller, new(id, null, false), HttpContext.RequestAborted);
                var currentState = runtime.Read();
                RequireManualIntake(currentState, identity.Caller(User), target);
                QueueRules.RequireHistoricalIntake(currentState, target, now);
            } catch (QueueException e) { canPropose = false; reason = e.Code; }
        }
        return Ok(new {
            CanPropose = !television && canPropose, ChooseScope = chooseScope, Reason = reason, TargetItemId=id, WholeSeries=selectedId!=id,
            Proposals = matching.Where(p => !p.Terminal && (QueueRules.VotingEligible(state, p, caller.Id, now) ||
                p.OwnerId == caller.Id && QueueRules.HistoricalMediaNeedsReview(p))).OrderByDescending(p => p.CreatedAt)
                .Select(p => QueueRules.Project(state, p, caller.Id, now, QueueRuntime.DirectArrExecutionIntegrated)).ToArray()
        });
    }

    [HttpGet("targets/items/{id:guid}/removal-choices")]
    public IActionResult ItemRemovalChoices(Guid id)
    {
        var caller = identity.Caller(User);
        var state = runtime.Read();
        if (QueueRules.Authority(state, caller.Id) == ProposalAuthority.Denied || !RequestWorkflowRules.ManualAllowed(state, caller))
            throw new QueueException("ProposalNotPermitted");
        var (title, seasons, seriesId) = targets.TelevisionChoices(caller.Id, id);
        var itemIds = seasons.Select(season => season.Id).Append(seriesId).ToHashSet();
        var now = clock.GetUtcNow();
        var existing = new Dictionary<Guid, Guid>();
        foreach (var p in state.Proposals.Where(p => !p.Terminal && itemIds.Contains(p.Target.JellyfinItemId)).OrderByDescending(p => p.CreatedAt))
        {
            if (existing.ContainsKey(p.Target.JellyfinItemId)) continue;
            QueueRules.Expire(state, p, now);
            if (!p.Terminal && (QueueRules.VotingEligible(state, p, caller.Id, now) ||
                p.OwnerId == caller.Id && QueueRules.HistoricalMediaNeedsReview(p)) && targets.Accessible(caller.Id, p))
                existing.Add(p.Target.JellyfinItemId, p.Id);
        }
        var choices = seasons.Select(season => Choice(season.Id, season.IndexNumber,
            season.HasImage(ImageType.Thumb, 0) ? "Thumb" : season.HasImage(ImageType.Primary, 0) ? "Primary" : null))
            .Append(Choice(seriesId, null, null));
        return Ok(new { Title = title, Choices = choices.ToArray() });

        object Choice(Guid itemId, int? seasonNumber, string? imageType) => new
        {
            ItemId = itemId,
            SeasonNumber = seasonNumber,
            ImageType = imageType,
            ProposalId = existing.TryGetValue(itemId, out var proposalId) ? (Guid?)proposalId : null
        };
    }

    [HttpPost("proposals")]
    public async Task<IActionResult> Propose(ProposeBody body, CancellationToken ct, [FromServices] RequestWorkflowService? workflows = null)
    {
        var caller = identity.Caller(User);
        if (body.CommandId == Guid.Empty) throw new QueueException("CommandIdRequired");
        _ = RequestWorkflowRules.ManualEntry(runtime.ReadForEvaluation(), caller);
        var target = await targets.ResolveForIntakeAsync(caller, body.Selection, ct);
        if (body.Fingerprint != target.Fingerprint) throw new QueueException("TargetChanged");
        var id = runtime.Write(body.CommandId, caller.Id.ToString(), "ProposalCreatedOrJoined", state =>
        {
            var liveCaller = identity.Caller(User);
            var entry = RequireManualIntake(state, liveCaller, target);
            var prior = state.Proposals.Select(p => p.Id).ToHashSet();
            var proposal = QueueRules.Propose(state, liveCaller, target, true, body.Snapshot, clock.GetUtcNow(), handlerBound: entry is not null);
            if (entry is not null)
            {
                var now = clock.GetUtcNow();
                var savedOrigin = state.RuleWorkflows is null ? null : proposal.Contributions.SingleOrDefault(origin =>
                    origin.Active && origin.Kind == RequestContributionKind.Manual && origin.UserId == liveCaller.Id && origin.EntryPointId == entry.Id);
                var origin = new RequestContribution("manual-" + caller.Id.ToString("N"), RequestContributionKind.Manual,
                    caller.Id, savedOrigin?.HandlerId ?? entry.HandlerId, now) { EntryPointId = entry.Id };
                if (!prior.Contains(proposal.Id)) RequestWorkflowRules.Bind(state, proposal, entry.HandlerId, entry.Id, now, origin);
                if (prior.Contains(proposal.Id) && proposal.Contributions.Count == 0) throw new QueueException("WorkflowOriginReviewRequired");
                RequestContributions.Add(state, proposal, origin);
            }
            workflows?.Evaluate(state, proposal);
            return proposal.Id;
        });
        return Detail(id);
    }

    private ManualEntryPoint? RequireManualIntake(QueueState state, Account caller, VerifiedTarget target)
    {
        var entry = RequestWorkflowRules.ManualEntry(state, caller);
        QueueRules.RequireProposalAuthority(state, caller, target, targets.Accessible(caller.Id, target));
        if (entry?.Authority == ProposalAuthority.OwnRequests && !target.OwnRequestVerified)
            throw new QueueException("ProposalNotPermitted");
        return entry;
    }

    [HttpPost("proposals/{id:guid}/consent")]
    public IActionResult Consent(Guid id, ConsentBody body)
    {
        if (!Enum.IsDefined(body.Answer)) throw new QueueException("InvalidAnswer");
        var caller = identity.Caller(User);
        runtime.Write(body.CommandId, caller.Id.ToString(), "ConsentChanged", state =>
        {
            var p = Visible(state, id, caller.Id);
            QueueRules.Consent(state, id, identity.Caller(User), body.Revision, body.Snapshot,
                body.Answer, targets.Accessible(caller.Id, p.Target), clock.GetUtcNow());
            return true;
        });
        return Detail(id);
    }

    [HttpPost("proposals/{id:guid}/undo")]
    public IActionResult Undo(Guid id, RevisionBody body)
    {
        var caller = identity.Caller(User);
        runtime.Write(body.CommandId, caller.Id.ToString(), "OwnerUndo", state =>
        { _ = Visible(state, id, caller.Id); _ = identity.Caller(User); QueueRules.Undo(state, id, caller.Id, body.Revision, clock.GetUtcNow()); return true; });
        return NoContent();
    }

    [HttpGet("me/preferences")]
    public IActionResult Preferences()
    {
        var caller = identity.Caller(User);
        return Ok(runtime.PreferencesFor(caller.Id));
    }

    [HttpPatch("me/preferences")]
    public IActionResult Preferences(PreferencesBody body)
    {
        var caller = identity.Caller(User);
        runtime.Write(body.CommandId, caller.Id.ToString(), "PreferencesChanged", state =>
        { _ = identity.Caller(User); QueueRules.UpdatePreferences(state, caller.Id, body.Revision, body.DelayHours, body.Notifications);
            QueueRules.UpdatePersonalTimelines(state, caller.Id, body.ActivityDays ?? state.Preferences[caller.Id].ActivityDays, body.AdministratorApprovalDays ?? state.Preferences[caller.Id].AdministratorApprovalDays,body.RecentHistoryDays); return true; });
        return Preferences();
    }

    [HttpPost("proposals/{id:guid}/subscription"), HttpDelete("proposals/{id:guid}/subscription")]
    public IActionResult Subscribe(Guid id, RevisionBody body)
    {
        var caller = identity.Caller(User);
        runtime.Write(body.CommandId, caller.Id.ToString(), "SubscriptionChanged", state =>
        {
            _ = Visible(state, id, caller.Id);
            _ = identity.Caller(User);
            QueueRules.Subscription(state, id, caller.Id, body.Revision, Request.Method == "POST");
            return true;
        });
        return NoContent();
    }

    [HttpGet("me/notices")]
    public IActionResult Notices()
    {
        var caller = identity.Caller(User);
        var state = runtime.Read();
        if (state.NoticeDeliveryIncomplete) Response.Headers["X-DeletionQueue-Notice-Delivery"] = "incomplete";
        var notices = state.Notices.AsEnumerable().Reverse().Where(n => n.UserId == caller.Id && n.Delivery == "local").ToArray();
        if (notices.Length == 0) return Ok(Array.Empty<object>());
        var proposals = state.Proposals.ToDictionary(p => p.Id);
        var visibility = new Dictionary<Guid, bool>();
        bool CanRead(Guid proposalId)
        {
            if (!visibility.TryGetValue(proposalId, out var accessible))
                visibility[proposalId] = accessible = proposals.TryGetValue(proposalId, out var proposal) && targets.Accessible(caller.Id, proposal);
            return accessible;
        }
        return Ok(notices.OrderBy(n => n.ReadAt.HasValue).Where(n => CanRead(n.ProposalId)).Take(100)
            .Select(n => new { n.Id, n.ProposalId, n.Text, IsRead = n.ReadAt.HasValue }).ToArray());
    }

    [HttpGet("me/integration")]
    public IActionResult IntegrationState([FromServices] HubAvailability hub)
    {
        var caller = identity.Caller(User);
        var state = runtime.ReadForEvaluation();
        return Ok(new { ApiVersion = "1", HubAvailable = hub.Ready,
            IsAdministrator=caller.Administrator,RecentHistoryDays=state.Preferences.GetValueOrDefault(caller.Id)?.RecentHistoryDays is >0 and var days?days:state.Policy.RecentHistoryDays,
            DeviceBell = state.Hub.DeviceBell, EnhancedRequestsEnabled = enhanced.RequestsPageEnabled });
    }

    [HttpPost("me/notices/{id:guid}/read")]
    public IActionResult ReadNotice(Guid id, NoticeReadBody body)
    {
        var caller = identity.Caller(User);
        runtime.Write(body.CommandId, caller.Id.ToString(), "NoticeMarkedRead", state =>
        {
            _ = identity.Caller(User);
            var notice = state.Notices.SingleOrDefault(n => n.Id == id && n.UserId == caller.Id) ?? throw new QueueException("NotFound");
            _ = Visible(state, notice.ProposalId, caller.Id);
            NoticeRules.MarkRead(state, id, caller.Id, clock.GetUtcNow());
            return true;
        });
        return NoContent();
    }

    [HttpGet("admin/status")]
    public async Task<IActionResult> AdminStatus(CancellationToken ct, [FromQuery] bool includeDiagnostics = true,
        [FromQuery] bool includeRequests = true, [FromQuery] bool storageOnly = false)
    {
        var caller = identity.Caller(User, administrator: true);
        if (storageOnly)
        {
            if (!runtime.Available) return Ok(new { StorageAvailable = false });
            _ = runtime.Read();
            _ = identity.Caller(User, administrator: true);
            return Ok(new { StorageAvailable = true });
        }
        if (!runtime.Available) return Ok(new { StorageAvailable = false, ExecutionAvailable = false, Mode = QueueRuntime.ReleaseMode });
        var state = runtime.Read();
        var notificationsReady = await new AccountHub.Api.NotificationsClient(HttpContext.RequestServices).ReadyForRegisteredTypesAsync(ct);
        using var sharedSeerr = requesterConnections is null ? null : await requesterConnections.FindHubAsync(state.Seerr, ct);
        _ = identity.Caller(User, administrator: true);
        var now = clock.GetUtcNow();
        foreach (var proposal in state.Proposals) QueueRules.Expire(state, proposal, now);
        var proposals = includeRequests ? state.Proposals.TakeLast(200).ToArray() : [];
        return Ok(new
        {
            StorageAvailable = true, ExecutionAvailable = QueueRuntime.DirectArrExecutionIntegrated,
             ActiveCount = state.Proposals.Count(p => !p.Terminal),
             ArrRemovalConfigured = state.Arr.Radarr.EffectsEnabled || state.Arr.Sonarr.EffectsEnabled,
             RadarrRemovalConfigured = state.Arr.Radarr.EffectsEnabled,
             SonarrRemovalConfigured = state.Arr.Sonarr.EffectsEnabled,
            ExecutionBlockReason = QueueRuntime.DirectArrExecutionIntegrated ? null : "Automatic removal is unavailable. You can still review requests.",
            Mode = QueueRuntime.ReleaseMode, NotificationsReady = notificationsReady,
            state.Policy, state.CoverageSince, state.LastHeartbeat, state.CoverageHealthy, state.ClockHealthy,
             state.CoverageProblem, CollectorHealthy = runtime.CollectorHealthy,CollectorRunning=runtime.CollectorRunning, LocalIntegrityVerified = true, IndependentRollbackProtection = false,
            ActivitySource = "Jellyfin native history and live playback",
            PerProposalInventoryChecksEnabled = true, SeerrDelegationTrusted = true,
            state.NoticeDeliveryIncomplete,
             Integration = new { Pending = state.Outbox.Count(e => e.Status is "pending" or "delivering"),
                DeadLetters = state.Outbox.Count(e => e.Status == "dead_letter"), LocalFallbacks = state.Outbox.Count(e => e.Status == "local_fallback"),
                 state.HubDeliveryMetadataRolledOff },
             ReevaluationPending=runtime.ReevaluationPending,
              Seerr = new { state.Seerr.BaseUrl, state.Seerr.Revision, KeyConfigured = state.Seerr.ApiKey.Length > 0, JellyfinServerId = host.SystemId,
                  RequesterSource = sharedSeerr is not null ? "account-hub" : SeerrRequesterConnections.HasLocal(state.Seerr) ? "local" : null,
                  SharedBaseUrl = sharedSeerr?.BaseUrl },
             Enhanced = new { ConnectionAvailable = enhanced.Discover() is not null },
             Accounts = users.GetUsers().OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Take(500).Select(u => new { u.Id, u.Username, EffectiveAuthority = QueueRules.Authority(state, u.Id), Account = includeDiagnostics ? identity.Account(u.Id) : null,
                  PreferencesRevision = state.Preferences.GetValueOrDefault(u.Id)?.Revision ?? 0 }).ToArray(),
              Proposals = proposals, ActivityEvidence = includeDiagnostics ? state.Activity.TakeLast(500).ToArray() : null,
               ProposalProgress = proposals.ToDictionary(p => p.Id, p => QueueRules.Project(state, p, caller.Id, now, QueueRuntime.DirectArrExecutionIntegrated)
                   with { CanApprove = QueueRules.AdministratorApprovalConfigured(state, p), CanRemoveNow = CanRemoveNow(state,p) }),
             AdministratorApprovalSnapshots = proposals.Where(p => includeDiagnostics || !p.Terminal && p.Claim is null)
                 .ToDictionary(p => p.Id, p => QueueRules.AdministratorSnapshot(state, p)),
            MonitoringLimits = new { Accounts = 500, Proposals = 200, Activity = 500 },
             Journal = includeDiagnostics ? runtime.History() : null,
            HistoryAuthentication = "The latest 200 queue history entries are authenticated."
        });
    }

    [HttpGet("admin/requests")]
    public IActionResult AdminRequests([FromQuery] string view = "active", [FromQuery] int skip = 0, [FromQuery] int take = 25,
        [FromQuery] string source = "all")
    {
        var caller = identity.Caller(User, administrator: true);
        if (view is not ("active" or "closed" or "all") || source is not ("all" or "manual" or "automatic") ||
            skip < 0 || take is < 1 or > 50)
            throw new QueueException("InvalidPagination");
        var state = runtime.ReadForEvaluation();
        var now = clock.GetUtcNow();
        foreach (var proposal in state.Proposals) QueueRules.Expire(state, proposal, now);
        var matches = state.Proposals.Where(p => view == "all" || p.Terminal == (view == "closed"))
            .Where(p => source == "all" || (p.Contributions.Count == 0
                ? p.RequiresAutomaticRuleValidation == (source == "automatic")
                : p.Contributions.Any(c => (p.Terminal || c.Active) &&
                    (c.Kind == RequestContributionKind.Automatic) == (source == "automatic"))))
            .OrderByDescending(p => view == "closed" ? p.ClosedAt ?? p.CreatedAt : p.CreatedAt).ThenBy(p => p.Id)
            .Skip(skip).Take(take + 1).ToArray();
        var proposals = matches.Take(take).ToArray();
        return Ok(new
        {
            Proposals = proposals,
            More = matches.Length > take,
            ProposalProgress = proposals.ToDictionary(p => p.Id, p => QueueRules.Project(state, p, caller.Id, now, QueueRuntime.DirectArrExecutionIntegrated)
                with { CanApprove = QueueRules.AdministratorApprovalConfigured(state, p), CanRemoveNow = CanRemoveNow(state,p),
                    NextDelay = RequestWorkflowRules.NextDelay(state, p, now) }),
            AdministratorApprovalSnapshots = proposals.Where(p => !p.Terminal && p.Claim is null && targets.Accessible(caller.Id, p))
                .ToDictionary(p => p.Id, p => QueueRules.AdministratorSnapshot(state, p))
        });
    }

    [HttpPatch("admin/removal-pause")]
    public IActionResult RemovalPause(RemovalPauseBody body)
    {
        var caller = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        if (body.Paused is not { } paused) throw new QueueException("InvalidPolicy");
        runtime.Write(body.CommandId, caller.Id.ToString("D"), "AdministratorPolicyChanged", state =>
        {
            _ = identity.Caller(User, administrator: true);
            QueueRules.SetRemovalPaused(state, paused, body.Revision);
            return true;
        });
        return NoContent();
    }

    [HttpGet("admin/request-journal")]
    public IActionResult RequestJournal()
    {
        _ = identity.Caller(User, administrator: true);
        return Ok(runtime.History());
    }

    [HttpPatch("admin/policy")]
    public IActionResult Policy(PolicyBody body)
    {
        var caller = identity.Caller(User, administrator: true);
        runtime.Write(body.CommandId, caller.Id.ToString(), "AdministratorPolicyChanged", state =>
        {
            _ = identity.Caller(User, administrator: true);
            if (body.Policy.AutomaticDeletion && !state.Policy.AutomaticDeletion ||
                body.Policy.SeerrManagedDeletionAcknowledged && !state.Policy.SeerrManagedDeletionAcknowledged)
                throw new QueueException("SeerrExecutionNotSupported");
            QueueRules.UpdatePolicy(state, body.Policy, body.Revision);
            return true;
        });
        return NoContent();
    }

    public sealed record ManualPermissionsBody(Guid CommandId, long Revision, ProposalAuthority? DefaultAuthority,
        Dictionary<Guid, ProposalAuthority>? Accounts);

    [HttpPatch("admin/manual-permissions")]
    public IActionResult ManualPermissions(ManualPermissionsBody body)
    {
        var caller = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        if (body.DefaultAuthority is not { } authority || body.Accounts is not { } accounts)
            throw new QueueException("InvalidPolicy");
        runtime.Write(body.CommandId, caller.Id.ToString(), "AdministratorPolicyChanged", state =>
        {
            _ = identity.Caller(User, administrator: true);
            QueueRules.UpdateManualPermissions(state, authority, accounts, body.Revision);
            return true;
        });
        return NoContent();
    }

    [HttpPatch("admin/seerr")]
    public Task<IActionResult> Integration(IntegrationBody body, [FromServices] ISeerrClientFactory clients, CancellationToken ct) =>
        SaveSeerr(body, "SeerrConfigurationChanged", clients, ct);

    [HttpDelete("admin/seerr")]
    public IActionResult RemoveSeerr(RevisionBody body)
    {
        var caller = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        runtime.Write(body.CommandId, caller.Id.ToString("D"), "SeerrConfigurationChanged", state =>
        {
            _ = identity.Caller(User, administrator: true);
            if (body.Revision != state.Seerr.Revision) throw new QueueException("RevisionChanged");
            if (state.Seerr.BaseUrl.Length == 0 && state.Seerr.ApiKey.Length == 0) throw new QueueException("SeerrNotConfigured");
            state.Seerr = new SeerrSettings { Revision = checked(body.Revision + 1) };
            return true;
        });
        return NoContent();
    }

    [HttpPost("admin/seerr/enhanced")]
    public Task<IActionResult> ImportEnhanced(RevisionBody body, [FromServices] ISeerrClientFactory clients, CancellationToken ct)
    {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        var connection = enhanced.Discover() ?? throw new QueueException("EnhancedConnectionUnavailable");
        return SaveSeerr(new IntegrationBody(body.CommandId, body.Revision, connection.Url, connection.Key),
            "EnhancedSeerrConnectionImported", clients, ct);
    }

    private async Task<IActionResult> SaveSeerr(IntegrationBody body, string kind, ISeerrClientFactory clients, CancellationToken ct)
    {
        var caller = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        var saved = runtime.Requester();
        if (body.Revision != saved.Revision) throw new QueueException("RevisionChanged");
        var endpoint = string.IsNullOrWhiteSpace(body.BaseUrl) ? saved.BaseUrl : body.BaseUrl.Trim();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 || endpoint.Length > 2048 || body.ApiKey?.Length > 512)
            throw new QueueException("InvalidSeerrSettings");
        if (body.ApiKey?.Any(c => c < 33 || c > 126) == true) throw new QueueException("InvalidSeerrSettings");
        if (body.ApiKey is null && !EndpointSafety.SameEndpoint(saved.BaseUrl, url))
            throw new QueueException("SeerrNewEndpointNeedsKey");
        var candidate = new SeerrSettings { BaseUrl = url.AbsoluteUri.TrimEnd('/'), ApiKey = body.ApiKey ?? saved.ApiKey, JellyfinServerId = host.SystemId };
        if (candidate.ApiKey.Length == 0) throw new QueueException("SeerrNewEndpointNeedsKey");
        try
        {
            using var client = clients.Create(candidate);
            if (!SeerrMatches(await client.JellyfinSettingsAsync(ct))) throw new QueueException("ConnectionVerificationFailed");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw new QueueException("ConnectionVerificationFailed"); }
        ct.ThrowIfCancellationRequested();
        runtime.Write(body.CommandId, caller.Id.ToString(), kind, state =>
        {
            _ = identity.Caller(User, administrator: true);
            if (body.Revision != state.Seerr.Revision) throw new QueueException("RevisionChanged");
            state.Seerr.BaseUrl = candidate.BaseUrl;
            state.Seerr.ApiKey = candidate.ApiKey;
            state.Seerr.JellyfinServerId = candidate.JellyfinServerId;
            state.Seerr.Revision++;
            return true;
        });
        return NoContent();
    }

    [HttpPost("admin/seerr/test")]
    public async Task<IActionResult> TestSeerr([FromServices] ISeerrClientFactory clients, CancellationToken ct)
    {
        _ = identity.Caller(User, administrator: true); Response.Headers.CacheControl = "no-store";
        var settings = runtime.Requester();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(35));
        try {
            using ISeerrRequesterReader? client = SeerrRequesterConnections.HasLocal(settings) ? clients.Create(settings) :
                requesterConnections is null ? null : await requesterConnections.FindHubAsync(settings, budget.Token);
            if (client is null) return Ok(new { working = false, message = "Configure Seerr in Account Hub or save a connection here.", version = (string?)null });
            var matches = string.Equals(await client.ServerIdAsync(budget.Token), host.SystemId, StringComparison.OrdinalIgnoreCase);
            string? version = null;
            if (matches) try { var status = await client.StatusAsync(budget.Token); if (status.TryGetProperty("version", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String && v.GetString() is { Length: > 0 and <= 80 } text && System.Text.RegularExpressions.Regex.IsMatch(text, @"^v?\d+\.\d+(?:\.\d+)?(?:[-+][A-Za-z0-9.-]+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)) version = text; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* Version discovery is optional; authenticated identity verification is not. */ }
            _ = identity.Caller(User, administrator: true);
            if (runtime.Requester().Revision != settings.Revision) throw new QueueException("RevisionChanged");
            return Ok(new { working = matches, version, message = matches ? "Authenticated Seerr connection and Jellyfin server identity verified. No media or requests changed." : "Seerr authenticated, but its Jellyfin server identity does not match this server." });
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (QueueException) { throw; }
        catch { return Ok(new { working = false, version = (string?)null, message = "Could not verify Seerr. Check the connection settings and network access." }); }
    }

    private bool SeerrMatches(System.Text.Json.JsonElement connection) =>
        connection.TryGetProperty("serverId", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.String &&
        string.Equals(id.GetString(), host.SystemId, StringComparison.OrdinalIgnoreCase);

    [HttpPost("admin/users/{id:guid}/reset")]
    public IActionResult ResetUser(Guid id, UserResetBody body)
    {
        var caller = identity.Caller(User, administrator: true);
        runtime.Write(body.CommandId, caller.Id.ToString(), "UserPolicyAndPreferencesReset", state =>
        {
            _ = identity.Caller(User, administrator: true);
            if (users.GetUserById(id) is null) throw new QueueException("NotFound");
            QueueRules.ResetUser(state, id, body.Revision, body.PreferencesRevision);
            return true;
        });
        return NoContent();
    }
    [HttpPost("admin/users/reset-permissions")]
    public IActionResult ResetAllUserPermissions(RevisionBody body)
    {
        var caller = identity.Caller(User, administrator: true);
        var count = runtime.Write(body.CommandId, caller.Id.ToString(), "AllUserPermissionsReset", state => {
            _ = identity.Caller(User, administrator: true);
            return QueueRules.ResetAllUserPermissions(state, body.Revision);
        });
        return Ok(new { ResetCount = count });
    }

    public sealed record RemoveNowBody(Guid CommandId, long Revision, string Snapshot, bool ConfirmRemoval);

    private static bool CanRemoveNow(QueueState state, Proposal p) =>
        QueueRuntime.DirectArrExecutionIntegrated && p.Status == ProposalStatus.Ready && p.Claim is null &&
        p.Target.ArrTarget is not null && ArrRemovalRules.ExecutionEnabled(state, p.Target);

    public sealed record AdvanceBody(Guid CommandId, long Revision, string Snapshot, bool ConfirmAdvance);

    [HttpPost("admin/proposals/{id:guid}/advance")]
    public async Task<IActionResult> Advance(Guid id, AdvanceBody body, [FromServices] SeerrExecutionGateway gateway,
        [FromServices] RequestWorkflowService workflows, CancellationToken ct)
    {
        var caller = identity.Caller(User, administrator: true);
        if (!body.ConfirmAdvance || body.CommandId == Guid.Empty) throw new QueueException("ConfirmationRequired");
        Proposal Reviewed(QueueState state)
        {
            var p = QueueRules.Find(state, id);
            if (identity.Caller(User, administrator: true).Id != caller.Id || !targets.Accessible(caller.Id, p))
                throw new QueueException("NotFound");
            if (p.Terminal || p.Claim is not null || p.Status is ProposalStatus.Ready or ProposalStatus.Uncertain ||
                p.Revision != body.Revision || QueueRules.AdministratorSnapshot(state, p) != body.Snapshot ||
                QueueRules.HistoricalMediaNeedsReview(p)) throw new QueueException("RevisionChanged");
            return p;
        }
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(45));
        var preflight = await gateway.PreflightAsync(Reviewed(runtime.ReadForEvaluation()), budget.Token);
        if (preflight.ProposalRevision != body.Revision) throw new QueueException("RevisionChanged");
        runtime.Write(body.CommandId, caller.Id.ToString(), "AdministratorEvaluation", state =>
        {
            budget.Token.ThrowIfCancellationRequested();
            var current = Reviewed(state);
            QueueRules.Evaluate(state, current, preflight.Evidence, clock.GetUtcNow());
            workflows.Evaluate(state, current);
            current.Revision++;
            return true;
        });
        return NoContent();
    }

    [HttpPost("admin/proposals/{id:guid}/remove-now")]
    public async Task<IActionResult> RemoveNow(Guid id, RemoveNowBody body, [FromServices] SeerrExecutionGateway gateway, CancellationToken ct)
    {
        var caller = identity.Caller(User, administrator: true);
        if (!body.ConfirmRemoval || !QueueRuntime.DirectArrExecutionIntegrated) throw new QueueException("ConfirmationRequired");
        void RequireAccess(Proposal p)
        {
            if (identity.Caller(User, administrator: true).Id != caller.Id || !targets.Accessible(caller.Id, p))
                throw new QueueException("NotFound");
        }
        await new ExecutionCoordinator(runtime, gateway, clock).ExecuteReviewedAsync(id,
            new(body.CommandId, caller.Id, body.Revision, body.Snapshot, RequireAccess), ct);
        return NoContent();
    }

    [HttpPost("admin/proposals/{id:guid}/reconcile")]
    public async Task<IActionResult> Reconcile(Guid id, RevisionBody body, [FromServices] SeerrExecutionGateway gateway, CancellationToken ct)
    {
        var caller = identity.Caller(User, administrator: true);
        runtime.Write(body.CommandId, caller.Id.ToString(), "ReadOnlyReconciliationRequested", state =>
        {
            _ = identity.Caller(User, administrator: true);
            var p = QueueRules.Find(state, id);
            if (p.Revision != body.Revision || p.Status != ProposalStatus.Uncertain) throw new QueueException("RevisionChanged");
            return true;
        });
        await new ExecutionCoordinator(runtime, gateway, clock).ReconcileAsync(id, ct);
        return NoContent();
    }

    [HttpPost("admin/proposals/{id:guid}/approval")]
    public IActionResult AdministratorDecision(Guid id, AdministratorApprovalBody body)
    {
        var caller = identity.Caller(User, administrator: true);
        runtime.Write(body.CommandId, caller.Id.ToString(), "AdministratorApprovalChanged", state =>
        {
            var p = Visible(state, id, caller.Id);
            QueueRules.AdministratorDecision(state, id, identity.Caller(User, administrator: true), body.Revision,
                body.Snapshot, body.Approved, targets.Accessible(caller.Id, p.Target), clock.GetUtcNow());
            return true;
        });
        return NoContent();
    }

    private Proposal Visible(QueueState state, Guid id, Guid caller)
    {
        var p = QueueRules.Find(state, id);
        if (!targets.Accessible(caller, p)) throw new QueueException("NotFound");
        return p;
    }
    [HttpPost("admin/proposals/{id:guid}/deny")]
    public IActionResult Deny(Guid id, AdministratorApprovalBody body)
    {
        var caller = identity.Caller(User, administrator: true);
        runtime.Write(body.CommandId, caller.Id.ToString(), "AdministratorRequestDenied", state => {
            var p = QueueRules.Find(state, id);
            QueueRules.Deny(state, id, identity.Caller(User, administrator: true), body.Revision, body.Snapshot,
                targets.Accessible(caller.Id, p.Target) || p.Target.RequestId > 0, clock.GetUtcNow());
            return true;
        });
        return NoContent();
    }

    private IActionResult Resource(string name, string contentType)
    {
        var stream = typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Web." + name);
        return stream is null ? NotFound() : File(stream, contentType);
    }
}
