using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using AccountHub.Api;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.AutomaticDeletionRequests;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class RemovalMaintenanceService(QueueRuntime runtime, SeerrExecutionGateway gateway, MediaPresentationService presentation, TimeProvider clock,
    Jellyfin.Plugin.AutomaticDeletionRequests.RuleRunner? rules = null, Jellyfin.Plugin.AutomaticDeletionRequests.RuleStore? ruleStore = null,
    ILogger<RemovalMaintenanceService>? logger = null, RequestWorkflowService? workflows = null,
    AutomaticRuleValidationClient? ruleChecks = null, LiveIdentity? identity = null)
{
    private readonly SemaphoreSlim gate = new(1);
    private string? lastPresentationCheck;
    public Task RunAsync(IProgress<double> progress,CancellationToken ct)=>RunCoreAsync(progress,ct,true);
    public Task<bool> ReevaluateAsync(CancellationToken ct) => ReevaluateAsync(ct, null);
    internal Task<bool> ReevaluateAsync(CancellationToken ct, IReadOnlyDictionary<Guid, MetadataChange>? changes) =>
        RunCoreAsync(null, ct, false, changes);
    private async Task<bool> RunCoreAsync(IProgress<double>? progress, CancellationToken ct,bool executeRemovals,
        IReadOnlyDictionary<Guid, MetadataChange>? changes = null) {
        await gate.WaitAsync(ct);
        try {
            // The single Jellyfin maintenance task owns rule intake and request progression.
            // Re-evaluation events must not turn into another library-wide intake schedule.
            if (executeRemovals && rules is not null && ruleStore is not null)
                try { if (ruleStore.Read(s => s.Configuration.Enabled)) await rules.RunAsync(false, ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { logger?.LogWarning("Rule intake failed safely. Existing requests continue independent verification; no rule match is manufactured."); }
            var coordinator = executeRemovals && QueueRuntime.DirectArrExecutionIntegrated ? new ExecutionCoordinator(runtime, gateway, clock) : null;
             var initial = runtime.ReadForEvaluation();
             var pending = initial.Proposals.Where(p => NeedsReevaluation(p) &&
                 (changes is null || changes.ContainsKey(p.Target.JellyfinItemId)))
                 .Take(changes is null ? int.MaxValue : 32).Select(p => p.Id).ToArray();
             var configuration = changes is null ? null : ruleStore?.ReadForQueue(s => s.Configuration);
             var configuredRules = configuration?.Rules.ToDictionary(rule => rule.Id, StringComparer.Ordinal);
             var dependencies = new Dictionary<(string, MetadataChange, bool), bool>();
             bool DependsOnChange(string? id, MetadataChange change, bool effects = false)
             {
                 if (configuration is null || id is null || configuredRules is null || !configuredRules.TryGetValue(id, out var rule)) return false;
                 var key = (id, change, effects);
                 if (!dependencies.TryGetValue(key, out var depends))
                     dependencies[key] = depends = RuleRunner.DependsOnMetadata(configuration, rule, change, effects);
                 return depends;
             }
             var scopedIntents = changes is null ? null : presentation.RuleIntentsForRecheck(initial)
                 .Where(intent => changes.TryGetValue(intent.ItemId, out var change) &&
                     DependsOnChange(intent.RuleId, change, effects: true)).ToArray();
             if (changes is not null && pending.Length == 0 && scopedIntents!.Length == 0) return false;
             HashSet<Guid>? presentationTargets = changes is null ? null : [];
            progress?.Report(0);
            for (var i = 0; i < pending.Length; i++) {
                ct.ThrowIfCancellationRequested();
                 var snapshot = runtime.ReadForEvaluation();
                 var proposal = QueueRules.Find(snapshot, pending[i]);
                  if (!NeedsReevaluation(proposal)) continue;
                  var change = changes?.GetValueOrDefault(proposal.Target.JellyfinItemId) ?? MetadataChange.None;
                  var legacyRuleChanged = proposal.Contributions.Count == 0 && proposal.RequiresAutomaticRuleValidation &&
                      DependsOnChange(proposal.AutomaticRuleId, change);
                   if (changes is not null && workflows?.DependsOnMetadata(snapshot, proposal, change) != true && !legacyRuleChanged &&
                       !proposal.Contributions.Any(origin => origin.Active && DependsOnChange(origin.RuleId, change))) continue;
                   try {
                     var checkedRules = new HashSet<string>(StringComparer.Ordinal);
                    if (ruleStore is not null && proposal.Contributions.Any(c => c.Active && c.Kind == RequestContributionKind.Automatic))
                    {
                         var config = ruleStore.ReadForQueue(s => s.Configuration);
                         if (changes is not null && config.Revision != configuration?.Revision) continue;
                         var enabled = (config.Enabled ? config.Rules.Where(r => r.Enabled).Select(r => r.Id) : []).ToHashSet(StringComparer.Ordinal);
                          if (changes is null && proposal.Contributions.Any(c => c.Active && c.Kind == RequestContributionKind.Automatic &&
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
                             proposal = QueueRules.Find(runtime.ReadForEvaluation(), proposal.Id);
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
                                     if (rule is null || origin.UserId != config.ActorId ||
                                         changes is not null && !DependsOnChange(rule.Id, change)) continue;
                                try
                                {
                                    var check = new AutomaticRuleCheck(origin.UserId, proposal.Target.JellyfinItemId, rule.Id)
                                    { ConfigurationRevision = config.Revision };
                                     var result = changes is not null && rules is not null
                                         ? await rules.RecheckMatchAsync(check, change, budget.Token)
                                         : await ruleChecks.EvaluateAsync(check, budget.Token);
                                     if (result is not null) checkedRules.Add(rule.Id);
                                     if (result is { } matched &&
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
                                       presentationTargets?.Add(proposal.Target.JellyfinItemId);
                                      snapshot = runtime.ReadForEvaluation();
                                      proposal = QueueRules.Find(snapshot, proposal.Id);
                                      if (!RequestWorkflowService.Mutable(proposal)) continue;
                                  }
                        }
                    }
                     if (changes is not null &&
                         (proposal.Workflow is not null
                             ? workflows?.DependsOnMetadata(snapshot, proposal, change) != true
                             : !legacyRuleChanged && !(proposal.AutomaticRuleId is { } selected && checkedRules.Contains(selected))))
                         continue;
                     // Eligibility always uses a new native playback/session scan, target resolution,
                    // live rule check, current consent and administrator/policy evidence.
                    using var verificationBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    verificationBudget.CancelAfter(TimeSpan.FromSeconds(45));
                     var connection = proposal.Target.ArrTarget is null ? runtime.Requester() : null;
                     if (connection is not null &&
                         await gateway.InspectExternalChangeAsync(proposal, verificationBudget.Token, connection) is { } external)
                     {
                         runtime.Write(Guid.NewGuid(),"upstream-observation","ExternalTargetChange",state=>{
                             // A different transport requires a new read. A settings
                             // save with the same transport doesn't discard the evidence.
                             if (!connection.UsesSameTransportAs(state.Seerr)) throw new QueueException("RevisionChanged");
                             QueueRules.CloseExternalChange(state,proposal.Id,proposal.Revision,proposal.Target.Fingerprint,external,clock.GetUtcNow());return true;
                         });
                         presentationTargets?.Add(proposal.Target.JellyfinItemId);
                         continue;
                    }
                    var preflight = await gateway.PreflightAsync(proposal, verificationBudget.Token);
                    runtime.Observe("scheduled-task", "EligibilityEvaluated", state => {
                        var current = QueueRules.Find(state, proposal.Id);
                         if (current.Revision != preflight.ProposalRevision || current.Revision != proposal.Revision ||
                             current.Claim is not null || changes is not null &&
                             ruleStore?.ReadForQueue(s => s.Configuration.Revision) != configuration?.Revision)
                             throw new QueueException("RevisionChanged");
                        var before = (current.Status, current.Reason, current.NotBefore, current.EligibleSince, current.DelayFloorHours);
                         QueueRules.Evaluate(state, current, preflight.Evidence, clock.GetUtcNow());
                          workflows?.Evaluate(state, current);
                        if (before != (current.Status, current.Reason, current.NotBefore, current.EligibleSince, current.DelayFloorHours)) current.Revision++;
                        return true;
                     });
                     presentationTargets?.Add(proposal.Target.JellyfinItemId);
                     // Arr opt-in does not authorize a Seerr mutation. The coordinator
                     // obtains another preflight before claiming and rechecks before dispatch.
                     if (coordinator is not null)
                     {
                          var state = runtime.ReadForEvaluation();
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
                     var currentSnapshot = runtime.ReadForEvaluation();
                     var observed = QueueRules.Find(currentSnapshot, proposal.Id);
                     var now = clock.GetUtcNow();
                     // Still probe live evidence on fallback, but an unchanged block
                     // without an expiring deadline doesn't need another journal entry.
                     if (observed.Revision != proposal.Revision || !NeedsReevaluation(observed) ||
                         !QueueRules.NeedsVerificationFailureUpdate(currentSnapshot, observed, now, failure)) continue;
                     try
                     {
                         runtime.Write(Guid.NewGuid(), "scheduled-task", "VerificationUnavailable", state =>
                         {
                             var current = QueueRules.Find(state, proposal.Id);
                             if (current.Revision != proposal.Revision || current.Terminal || current.Claim is not null)
                                 throw new QueueException("RevisionChanged");
                             QueueRules.VerificationUnavailable(state, current, clock.GetUtcNow(), failure);
                              if (changes is null || workflows?.DependsOnMetadata(state, current, change) == true)
                                  workflows?.Evaluate(state, current);
                             current.Revision++;
                             return true;
                          });
                          presentationTargets?.Add(proposal.Target.JellyfinItemId);
                     }
                     catch (QueueException e) when (e.Code == "RevisionChanged") { /* Keep newer evidence and continue the batch. */ }
                 }
                 progress?.Report(90d * (i + 1) / pending.Length);
            }
             var latest = runtime.ReadForEvaluation();
              foreach (var p in latest.Proposals.Where(p => changes is null && p.Status == ProposalStatus.FilesDeleted))
                  runtime.Write(Guid.NewGuid(), "recovery", "CompletedAfterFilesDeletedCheckpoint", state => { QueueRules.Complete(state, p.Id, clock.GetUtcNow()); return true; });
               var pendingPresentation = await RecheckPresentationAsync(latest, ct, scopedIntents, changes, presentationTargets);
               try
               {
                   if (presentationTargets is null) await presentation.SyncAsync(ct);
                   else if (presentationTargets.Count > 0) await presentation.SyncScopedAsync(ct, presentationTargets);
               }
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

    private async Task<bool> RecheckPresentationAsync(QueueState snapshot, CancellationToken ct, RulePresentationIntent[]? scoped,
        IReadOnlyDictionary<Guid, MetadataChange>? changes, HashSet<Guid>? presentationTargets)
    {
        if (rules is null) return false;
        var active = scoped ?? presentation.RuleIntentsForRecheck(snapshot);
        if (active.Length == 0)
        {
            if (scoped is null) lastPresentationCheck = null;
            return false;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        static string Key(RulePresentationIntent intent) => $"{intent.RuleId}:{intent.ItemId:N}";
        // Rotate across existing effects only. The scheduled intake scan still owns discovery.
        foreach (var intent in active.OrderBy(intent => string.CompareOrdinal(Key(intent), lastPresentationCheck) <= 0)
            .ThenBy(Key, StringComparer.Ordinal).Take(scoped is null ? 50 : 16).ToArray())
        {
            if (budget.IsCancellationRequested) break;
            if (scoped is null) lastPresentationCheck = Key(intent);
            try
            {
                if (await rules.RecheckPresentationAsync(intent, snapshot.Presentation.Settings, budget.Token,
                    changes?.GetValueOrDefault(intent.ItemId) ?? MetadataChange.None) is { } actions &&
                    presentation.RefreshRulePresentation(intent, actions))
                    presentationTargets?.Add(intent.ItemId);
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

public sealed class RemovalMaintenanceTask(RemovalMaintenanceService? service = null) : IScheduledTask, IConfigurableScheduledTask
{
    public bool IsEnabled => service is not null;
    public bool IsHidden => !IsEnabled;
    public bool IsLogged => true;
    public string Name => "Evaluate deletion rules and process requests";
    public string Key => "DeletionQueue.RemovalMaintenance";
    public string Description => "Freshly verify playback, rules, target, permissions, consent and delay before progressing requests. Remove due media only with explicit administrator opt-in and another pre-dispatch verification. Refresh collections afterward.";
    public string Category => "Deletion Requests";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => IsEnabled ? [new() { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks }] : [];
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken ct) =>
        (service ?? throw new InvalidOperationException("Deletion requests are off.")).RunAsync(progress, ct);
}

public sealed class OverlayGenerationTask(MediaPresentationService? presentation = null) : IScheduledTask, IConfigurableScheduledTask
{
    public bool IsEnabled => presentation is not null;
    public bool IsHidden => !IsEnabled;
    public bool IsLogged => true;
    public string Name => "Generate and restore removal artwork overlays";
    public string Key => "DeletionQueue.OverlayGeneration";
    public string Description => "Generate bounded portrait/landscape overlays for pending requests, or restore owned image pointers for closed/disabled requests. Preserve original files and administrator edits. Does not advance or delete requests.";
    public string Category => "Deletion Requests";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => IsEnabled ? [new() { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(4).Ticks }] : [];
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken ct) {
        if (presentation is null) throw new InvalidOperationException("Deletion requests are off.");
        progress.Report(0); await presentation.SyncAsync(ct, syncCollections: false, maximumChanges: 1000); progress.Report(100);
    }
}
