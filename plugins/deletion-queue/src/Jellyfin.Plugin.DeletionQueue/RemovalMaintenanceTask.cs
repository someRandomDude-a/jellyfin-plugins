using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using AccountHub.Api;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class RemovalMaintenanceService(QueueRuntime runtime, SeerrExecutionGateway gateway, MediaPresentationService presentation, TimeProvider clock,
    Jellyfin.Plugin.AutomaticDeletionRequests.RuleRunner? rules = null, Jellyfin.Plugin.AutomaticDeletionRequests.RuleStore? ruleStore = null,
    ILogger<RemovalMaintenanceService>? logger = null, RequestWorkflowService? workflows = null,
    AutomaticRuleValidationClient? ruleChecks = null, LiveIdentity? identity = null)
{
    private readonly SemaphoreSlim gate = new(1);
    private string? lastPresentationCheck;
    public Task RunAsync(IProgress<double> progress,CancellationToken ct)=>RunCoreAsync(progress,ct,true);
    public Task<bool> ReevaluateAsync(CancellationToken ct)=>RunCoreAsync(null,ct,false);
    private async Task<bool> RunCoreAsync(IProgress<double>? progress, CancellationToken ct,bool executeRemovals) {
        await gate.WaitAsync(ct);
        try {
            // The single Jellyfin maintenance task owns rule intake and request progression.
            // Re-evaluation events must not turn into another library-wide intake schedule.
            if (executeRemovals && rules is not null && ruleStore is not null)
                try { if (ruleStore.Read(s => s.Configuration.Enabled)) await rules.RunAsync(false, ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { logger?.LogWarning("Rule intake failed safely. Existing requests continue independent verification; no rule match is manufactured."); }
            var coordinator = executeRemovals && QueueRuntime.DirectArrExecutionIntegrated ? new ExecutionCoordinator(runtime, gateway, clock) : null;
            var pending = runtime.Read().Proposals.Where(NeedsReevaluation).Select(p => p.Id).ToArray();
            progress?.Report(0);
            for (var i = 0; i < pending.Length; i++) {
                ct.ThrowIfCancellationRequested();
                var proposal = QueueRules.Find(runtime.Read(), pending[i]);
                 if (!NeedsReevaluation(proposal)) continue;
                 try {
                    if (ruleStore is not null && proposal.Contributions.Any(c => c.Active && c.Kind == RequestContributionKind.Automatic))
                    {
                         var config = ruleStore.ReadForQueue(s => s.Configuration);
                        var enabled = (config.Enabled ? config.Rules.Where(r => r.Enabled).Select(r => r.Id) : []).ToHashSet(StringComparer.Ordinal);
                         if (proposal.Contributions.Any(c => c.Active && c.Kind == RequestContributionKind.Automatic &&
                             (c.UserId != config.ActorId || !enabled.Contains(c.RuleId!))))
                         {
                             runtime.Write(Guid.NewGuid(), "scheduled-task", "RequestContributionsRemoved", state =>
                            {
                                var current = QueueRules.Find(state, proposal.Id);
                                if (current.Revision != proposal.Revision) throw new QueueException("RevisionChanged");
                                 if (ruleStore.ReadForQueue(s => s.Configuration.Revision) != config.Revision) throw new QueueException("RevisionChanged");
                                RequestContributions.RemoveDisabledRules(state, current, config.ActorId, enabled, clock.GetUtcNow());
                                return true;
                             });
                             proposal = QueueRules.Find(runtime.Read(), proposal.Id);
                         }
                        if (ruleChecks is not null && identity is not null && RequestWorkflowService.Mutable(proposal))
                        {
                            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            budget.CancelAfter(TimeSpan.FromSeconds(30));
                            var observations = new Dictionary<string, (bool, int)>(StringComparer.Ordinal);
                            foreach (var origin in proposal.Contributions.Where(c => c.Active && c.RuleId is not null))
                            {
                                if (budget.IsCancellationRequested) break;
                                var rule = config.Rules.SingleOrDefault(r => r.Id == origin.RuleId && r.Enabled);
                                if (rule is null || origin.UserId != config.ActorId) continue;
                                try
                                {
                                    var check = new AutomaticRuleCheck(origin.UserId, proposal.Target.JellyfinItemId, rule.Id)
                                    { ConfigurationRevision = config.Revision };
                                    if (await ruleChecks.EvaluateAsync(check, budget.Token) is { } matched &&
                                        (matched ? origin.NoMatchSince is not null :
                                            origin.NoMatchSince is not { } since || origin.NoMatchRuleRevision != config.Revision ||
                                            (clock.GetUtcNow() - since).TotalDays >= rule.NoMatchDays))
                                        observations.Add(rule.Id, (matched, rule.NoMatchDays));
                                }
                                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
                            }
                            ct.ThrowIfCancellationRequested();
                            if (observations.Count > 0)
                            {
                                runtime.Write(Guid.NewGuid(), "scheduled-task", "AutomaticRuleMatchObserved", state =>
                                {
                                     if (ruleStore.ReadForQueue(s => s.Configuration.Revision) != config.Revision ||
                                        identity.Account(config.ActorId) is not { Enabled: true, Administrator: true })
                                        throw new QueueException("RevisionChanged");
                                    RequestContributions.ObserveRules(state, QueueRules.Find(state, proposal.Id),
                                        proposal.Revision, config.Revision, observations, clock.GetUtcNow());
                                    return true;
                                });
                                proposal = QueueRules.Find(runtime.Read(), proposal.Id);
                                if (!RequestWorkflowService.Mutable(proposal)) continue;
                            }
                        }
                    }
                    // Every stage uses a new native playback/session scan, target resolution,
                    // live rule check, current consent and administrator/policy evidence.
                    using var verificationBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    verificationBudget.CancelAfter(TimeSpan.FromSeconds(45));
                     var connection = proposal.Target.ArrTarget is null ? runtime.Read().Seerr : null;
                     if (connection is not null &&
                         await gateway.InspectExternalChangeAsync(proposal, verificationBudget.Token, connection) is { } external)
                     {
                         runtime.Write(Guid.NewGuid(),"upstream-observation","ExternalTargetChange",state=>{
                             // A different transport requires a new read. A settings
                             // save with the same transport doesn't discard the evidence.
                             if (!connection.UsesSameTransportAs(state.Seerr)) throw new QueueException("RevisionChanged");
                             QueueRules.CloseExternalChange(state,proposal.Id,proposal.Revision,proposal.Target.Fingerprint,external,clock.GetUtcNow());return true;
                        });
                        continue;
                    }
                    var preflight = await gateway.PreflightAsync(proposal, verificationBudget.Token);
                    runtime.Write(Guid.NewGuid(), "scheduled-task", "EligibilityEvaluated", state => {
                        var current = QueueRules.Find(state, proposal.Id);
                        if (current.Revision != preflight.ProposalRevision || current.Claim is not null) throw new QueueException("RevisionChanged");
                        var before = (current.Status, current.Reason, current.NotBefore, current.EligibleSince, current.DelayFloorHours);
                         QueueRules.Evaluate(state, current, preflight.Evidence, clock.GetUtcNow());
                         workflows?.Evaluate(state, current);
                        if (before != (current.Status, current.Reason, current.NotBefore, current.EligibleSince, current.DelayFloorHours)) current.Revision++;
                        return true;
                    });
                     // Arr opt-in does not authorize a Seerr mutation. The coordinator
                     // obtains another preflight before claiming and rechecks before dispatch.
                     if (coordinator is not null)
                     {
                          var state = runtime.Read();
                          var current = QueueRules.Find(state, proposal.Id);
                          if (current.Status == ProposalStatus.Ready && ArrRemovalRules.ExecutionEnabled(state, current.Target))
                          {
                              proposal = current;
                              await coordinator.ExecuteAsync(current.Id, ct);
                          }
                     }
                } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (QueueException e) when (e.Code == "RevisionChanged") { /* A newer consent/activity write won. Next task retries fresh. */ }
                 catch (Exception error) {
                     if (!runtime.Available) throw;
                     var failure = (error as QueueException)?.Code;
                     var snapshot = runtime.Read();
                     var observed = QueueRules.Find(snapshot, proposal.Id);
                     var now = clock.GetUtcNow();
                     // Still probe live evidence on fallback, but an unchanged block
                     // without an expiring deadline doesn't need another journal entry.
                     if (observed.Revision != proposal.Revision || !NeedsReevaluation(observed) ||
                         !QueueRules.NeedsVerificationFailureUpdate(snapshot, observed, now, failure)) continue;
                     try
                     {
                         runtime.Write(Guid.NewGuid(), "scheduled-task", "VerificationUnavailable", state =>
                         {
                             var current = QueueRules.Find(state, proposal.Id);
                             if (current.Revision != proposal.Revision || current.Terminal || current.Claim is not null)
                                 throw new QueueException("RevisionChanged");
                             QueueRules.VerificationUnavailable(state, current, clock.GetUtcNow(), failure);
                             workflows?.Evaluate(state, current);
                             current.Revision++;
                             return true;
                         });
                     }
                     catch (QueueException e) when (e.Code == "RevisionChanged") { /* Keep newer evidence and continue the batch. */ }
                 }
                 progress?.Report(90d * (i + 1) / pending.Length);
            }
             var latest = runtime.Read();
             foreach (var p in latest.Proposals.Where(p => p.Status == ProposalStatus.FilesDeleted))
                 runtime.Write(Guid.NewGuid(), "recovery", "CompletedAfterFilesDeletedCheckpoint", state => { QueueRules.Complete(state, p.Id, clock.GetUtcNow()); return true; });
              var pendingPresentation = await RecheckPresentationAsync(latest, ct);
              try { await presentation.SyncAsync(ct); }
             catch (Exception) when (!executeRemovals && runtime.Available && !ct.IsCancellationRequested)
             {
                 logger?.LogWarning("Presentation refresh unavailable. Existing requests remain available.");
             }
             progress?.Report(100);
              return pendingPresentation || latest.Proposals.Any(NeedsReevaluation) ||
                  presentation.Status.StartsWith("More artwork", StringComparison.Ordinal) ||
                  presentation.Status == "More collection changes pending";
          } finally { gate.Release(); }
      }

    private async Task<bool> RecheckPresentationAsync(QueueState snapshot, CancellationToken ct)
    {
        if (rules is null) return false;
        var active = presentation.RuleIntentsForRecheck(snapshot);
        if (active.Length == 0)
        {
            lastPresentationCheck = null;
            return false;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        static string Key(RulePresentationIntent intent) => $"{intent.RuleId}:{intent.ItemId:N}";
        // Rotate across existing effects only. The scheduled intake scan still owns discovery.
        foreach (var intent in active.OrderBy(intent => string.CompareOrdinal(Key(intent), lastPresentationCheck) <= 0)
            .ThenBy(Key, StringComparer.Ordinal).Take(50).ToArray())
        {
            if (budget.IsCancellationRequested) break;
            lastPresentationCheck = Key(intent);
            try
            {
                if (await rules.RecheckPresentationAsync(intent, snapshot.Presentation.Settings, budget.Token) is { } actions)
                    presentation.RefreshRulePresentation(intent, actions);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
            catch (QueueException error) when (error.Code is "PresentationChanged" or "PresentationStorageLimit") { }
            catch (InvalidOperationException) when (runtime.Available) { /* A busy or unavailable evidence read cannot replace an intent. */ }
        }
        ct.ThrowIfCancellationRequested();
        return presentation.ActiveRuleIntents(runtime.Read()).Length > 0;
    }

    private static bool NeedsReevaluation(Proposal proposal) =>
        !proposal.Terminal && proposal.Claim is null && !QueueRules.HistoricalMediaNeedsReview(proposal);
}

public sealed class RemovalMaintenanceTask(RemovalMaintenanceService service) : IScheduledTask
{
    public string Name => "Evaluate deletion rules and process requests";
    public string Key => "DeletionQueue.RemovalMaintenance";
    public string Description => "Freshly verify playback, rules, target, permissions, consent and delay before progressing requests. Remove due media only with explicit administrator opt-in and another pre-dispatch verification. Refresh collections afterward.";
    public string Category => "Deletion Requests";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [new() { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks }];
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken ct) => service.RunAsync(progress, ct);
}

public sealed class OverlayGenerationTask(MediaPresentationService presentation) : IScheduledTask
{
    public string Name => "Generate and restore removal artwork overlays";
    public string Key => "DeletionQueue.OverlayGeneration";
    public string Description => "Generate bounded portrait/landscape overlays for pending requests, or restore owned image pointers for closed/disabled requests. Preserve original files and administrator edits. Does not advance or delete requests.";
    public string Category => "Deletion Requests";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [new() { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(4).Ticks }];
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken ct) {
        progress.Report(0); await presentation.SyncAsync(ct, syncCollections: false, maximumChanges: 1000); progress.Report(100);
    }
}
