using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Threading.Channels;

namespace Jellyfin.Plugin.DeletionQueue;

[Flags]
internal enum MetadataChange
{
    None = 0, Playback = 1, UserRating = 2, ResumePosition = 4, ItemDetails = 8, EpisodeDetails = 16, EpisodeStructure = 32
}

public sealed class QueueRuntime : IDisposable, IStateStore
{
    // Provider opt-in is separate and defaults off, including migrated connections.
    public static bool DirectArrExecutionIntegrated => true;
    private readonly AuthenticatedStore? store;
    private int failed;
    private long collectorFailures;
    private long collectorAcknowledged;
    private int collectorStarted;
    public bool Available => store is not null && Volatile.Read(ref failed) == 0;
    public bool CollectorHealthy => Volatile.Read(ref collectorStarted) == 1 && Volatile.Read(ref collectorFailures) == Volatile.Read(ref collectorAcknowledged);
    public bool CollectorRunning=>Volatile.Read(ref collectorStarted)==1;
    public long CollectorFailureGeneration=>Volatile.Read(ref collectorFailures);
    public void MarkCollectorStarted() => Interlocked.Exchange(ref collectorStarted, 1);
    public void MarkCollectorFailed() => Interlocked.Increment(ref collectorFailures);
    public void MarkCollectorStopped(){Interlocked.Exchange(ref collectorStarted,0);MarkCollectorFailed();}
    public void AcknowledgeCollectorGap(long generation)=>Interlocked.Exchange(ref collectorAcknowledged,generation);
    private readonly Channel<bool> reevaluations=Channel.CreateBounded<bool>(new BoundedChannelOptions(1){FullMode=BoundedChannelFullMode.DropWrite,SingleReader=true});
    private readonly object reevaluationLock = new();
    private const int MetadataCapacity = 512;
    private const int MetadataBatchSize = 32;
    private readonly Dictionary<Guid, MetadataChange> metadataChanges = [];
    private readonly Queue<Guid> metadataOrder = [];
    private bool fullReevaluation;
    internal ChannelReader<bool> Reevaluations=>reevaluations.Reader;
    public void RequestReevaluation()
    {
        lock (reevaluationLock)
        {
            fullReevaluation = true;
            metadataChanges.Clear();
            metadataOrder.Clear();
            reevaluations.Writer.TryWrite(true);
        }
    }
    internal void RequestMetadataReevaluation(IEnumerable<KeyValuePair<Guid, MetadataChange>> changes)
    {
        lock (reevaluationLock)
        {
            if (fullReevaluation) return;
            // Leave excess targets to the existing deadline fallback, without
            // converting a burst of metadata events into a full work pass.
            foreach (var (target, change) in changes)
            {
                if (target == Guid.Empty || change == MetadataChange.None) continue;
                if (metadataChanges.TryGetValue(target, out var previous)) metadataChanges[target] = previous | change;
                else if (metadataChanges.Count < MetadataCapacity)
                {
                    metadataChanges.Add(target, change);
                    metadataOrder.Enqueue(target);
                }
            }
            if (metadataChanges.Count > 0) reevaluations.Writer.TryWrite(true);
        }
    }
    internal Dictionary<Guid, MetadataChange>? TakeReevaluation()
    {
        lock (reevaluationLock)
        {
            reevaluations.Reader.TryRead(out _);
            if (!fullReevaluation && metadataChanges.Count > 0)
            {
                var targets = new Dictionary<Guid, MetadataChange>(MetadataBatchSize);
                while (targets.Count < MetadataBatchSize && metadataOrder.TryDequeue(out var target))
                {
                    metadataChanges.Remove(target, out var change);
                    targets.Add(target, change);
                }
                if (metadataChanges.Count > 0) reevaluations.Writer.TryWrite(true);
                return targets;
            }
            fullReevaluation = false;
            metadataChanges.Clear();
            metadataOrder.Clear();
            return null;
        }
    }
    public bool ReevaluationPending=>reevaluations.Reader.TryPeek(out _);
    private readonly Channel<bool> hubChanges = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    internal ChannelReader<bool> HubChanges => hubChanges.Reader;
    public const string ReleaseMode = "Radarr and Sonarr handle media removal. Seerr is not a removal provider.";

    private readonly TimeProvider clock;
    private readonly HubAvailability hub;
    private readonly ILogger<QueueRuntime> logger;
    public QueueRuntime(IApplicationPaths paths, ILogger<QueueRuntime> logger, TimeProvider clock, HubAvailability? hub = null,
        Jellyfin.Plugin.AutomaticDeletionRequests.RuleStore? rules = null)
    {
        this.clock = clock;
        this.hub = hub ?? new HubAvailability();
        this.logger = logger;
        try
        {
            store = new AuthenticatedStore(Path.Combine(paths.DataPath, "deletion-queue"));
            var current = store.Read();
            // Reclaim obsolete delivery copies before an upgrade needs space for
            // new fields. Use the authenticated journal without publishing events.
            if (HubIntegration.HasAcceptedCopies(current))
                current = store.Write(Guid.NewGuid(), "maintenance", "AcceptedDeliveryCopiesReleased", state =>
                {
                    HubIntegration.ReleaseAcceptedCopies(state);
                    return state;
                });
            if (current.Schema == 1)
                current = store.Write(Guid.NewGuid(), "migration", "AccountHubFormatV2", state => { state.Schema = 2; return state; });
            if (current.Schema == 2)
            {
                var metadata = new PublishedArrConnections(paths);
                var radarr = metadata.Read(ArrSource.Radarr);
                var sonarr = metadata.Read(ArrSource.Sonarr);
                current = store.Write(Guid.NewGuid(), "migration", "BoundedRejectionV3", state =>
                {
                    if (radarr is not null) state.Arr.Set(ArrSource.Radarr, radarr);
                    if (sonarr is not null) state.Arr.Set(ArrSource.Sonarr, sonarr);
                    QueueMigrations.UpgradeToV3(state);
                    return state;
                });
            }
            if (current.Schema == 3)
            {
                (string, string)[]? inventory = null;
                try
                {
                    inventory = (rules ?? new Jellyfin.Plugin.AutomaticDeletionRequests.RuleStore(paths)).ReadForQueue(state =>
                        state.Configuration.Rules.Select(rule => (rule.Id, rule.HandlerId)).ToArray());
                }
                catch (QueueException error) when (error.Code == "AutomaticRuleVerificationRequired")
                {
                    logger.LogWarning("Rule settings upgrade is waiting for the published automatic-rule store. Restore the matching stopped plugin data, then restart Jellyfin.");
                }
                if (inventory is not null)
                    current = store.Write(Guid.NewGuid(), "migration", "RuleOwnershipV4", state =>
                    {
                        QueueMigrations.UpgradeToV4(state, inventory);
                        return state;
                    });
            }
            if (current.Hub.NotificationMode != NotificationMode.Auto)
                store.Write(Guid.NewGuid(), "migration", "AutomaticNotificationRouting", state => {
                    state.Hub.NotificationMode = NotificationMode.Auto; state.Hub.Revision++; return true;
                });
            if (current.Schema == 4) store.EnsureIndexed();
        }
        catch (Exception error)
        {
            Freeze("Startup", error);
        }
    }

    public QueueState Read() => Guard(nameof(Read), () => RequireStore().Read());
    internal QueueState ReadForEvaluation() => Guard(nameof(Read), () => RequireStore().ReadForEvaluation());
    internal bool TryIdleHeartbeat(DateTimeOffset at) => Guard(nameof(Write), () => RequireStore().TryIdleHeartbeat(at));
    public Preferences PreferencesFor(Guid user) => Guard(nameof(Read), () => RequireStore().PreferencesFor(user));
    internal ArrConnectionSettings Connection(ArrSource source) => Guard(nameof(Read), () => RequireStore().Connection(source));
    internal SeerrSettings Requester() => Guard(nameof(Read), () => RequireStore().Requester());
    public IReadOnlyList<JournalEntry> History() => Guard(nameof(History), () => RequireStore().History());
    public T Write<T>(Guid command, string actor, string kind, Func<QueueState, T> update) =>
        Apply(command, actor, kind, update);

    internal T Observe<T>(string actor, string kind, Func<QueueState, T> update) =>
        Apply(null, actor, kind, update);

    private T Apply<T>(Guid? command, string actor, string kind, Func<QueueState, T> update) {
        var reevaluate = false;
        var wakeHub = false;
        var committed = Guard(nameof(Write), () => command is { } id
            ? RequireStore().Write(id, actor, kind, Update)
            : RequireStore().Observe(actor, kind, Update));
        T Update(QueueState state)
        {
            var policyRevision=state.Policy.Revision;var seerrRevision=state.Seerr.Revision;var coverageHealthy=state.CoverageHealthy;
            var hubRevision = state.Hub.Revision;
            var lastOutboxEvent = state.Outbox.LastOrDefault()?.EventId;
            var workflowNotices = state.Proposals.Where(p => p.Workflow is not null && RequestWorkflowService.Mutable(p))
                .ToDictionary(p => p.Id, p => (p.Workflow!.HandlerId, p.Workflow.Runtime.Notifications.Count));
            var revisions = state.Proposals.ToDictionary(p => p.Id, p => p.Revision);
            var notices = state.Notices.Select(n => n.Id).ToHashSet();
            var configurationBefore = HubIntegration.AuditsConfiguration(kind) ? HubIntegration.ConfigurationSummary(state) : null;
            var result = update(state);
            reevaluate=state.Policy.Revision!=policyRevision||state.Seerr.Revision!=seerrRevision||!coverageHealthy&&state.CoverageHealthy||
                kind is "PreferencesChanged" or "AdministratorApprovalChanged" or "ConsentChanged" or "AutomaticRemovalRequested" or
                     "ProposalCreatedOrJoined" or "NotificationAction" or "WorkflowNotificationAction" or
                     "RequestWorkflowsChanged" or "OwnerUndo" or "AdministratorRequestDenied" or
                       "ArrConnectionChanged" or "MediaPresentationConfigured" or "RulePresentationQueued" ||
                    kind == "WorkflowInboxObserved" &&
                        state.Proposals.Any(p => !revisions.TryGetValue(p.Id, out var revision) || p.Revision != revision);
            state.Hub.NotificationMode = NotificationMode.Auto;
            // Notices and proposal changes commit together, including policy/coverage/deadline changes.
            // Progress/stop events still invalidate consent and block execution,
            // but must not generate another inbox notice every playback tick.
            if (kind is not ("PlaybackProgressCaptured" or "PlaybackStoppedCaptured" or "WorkflowInboxObserved" or "WorkflowInboxDeferred" or "WorkflowNotificationAction"))
                NoticeRules.Publish(state, state.Proposals.Where(p => !revisions.TryGetValue(p.Id, out var revision) || p.Revision != revision), clock.GetUtcNow());
            object? summary = null;
            if (kind == "AccountHubPolicyReset" && result is string json)
            {
                using var document = JsonDocument.Parse(json);
                var data = document.RootElement.GetProperty("data");
                if (data.TryGetProperty("scope", out var scope) && data.TryGetProperty("skippedAdminCount", out var skipped))
                    summary = new { scope = scope.GetString(), skippedAdminCount = skipped.GetInt32() };
            }
            HubIntegration.Capture(state, revisions, notices, actor, kind, clock.GetUtcNow(), hub.Ready, configurationBefore, summary);
            wakeHub = state.Hub.Revision != hubRevision || state.Outbox.LastOrDefault()?.EventId != lastOutboxEvent ||
                state.Proposals.Any(p => p.Workflow is { } workflow && workflow.Runtime.Notifications.Count > 0 &&
                    RequestWorkflowService.Mutable(p) &&
                    (!workflowNotices.TryGetValue(p.Id, out var prior) || prior != (workflow.HandlerId, workflow.Runtime.Notifications.Count)));
            return result;
        }
        if (reevaluate) RequestReevaluation();
        if (wakeHub) hubChanges.Writer.TryWrite(true);
        return committed;
    }
    private AuthenticatedStore RequireStore() => Available ? store! : throw new IntegrityException("Storage unavailable; authorization frozen.");
    private T Guard<T>(string operation, Func<T> action)
    {
        try { return action(); }
        catch (QueueException e)
        {
            if (e.Code.EndsWith("CapacityReached", StringComparison.Ordinal)) Freeze(operation, e);
            throw;
        }
        catch (Exception error)
        {
            Freeze(operation, error);
            throw new IntegrityException("Plugin unavailable; original state preserved.");
        }
    }

    private void Freeze(string operation, Exception error)
    {
        if (Interlocked.Exchange(ref failed, 1) != 0) return;
        var integrity = error as IntegrityException;
        var stage = integrity?.Stage ?? (error switch
        {
            QueueException { Code: "QueueBusy" } => "StorageBusy",
            QueueException { Code: "StateCapacityReached" } => "StateCapacityReached",
            QueueException { Code: "CheckpointCapacityReached" } => "CheckpointCapacityReached",
            _ => "Operation"
        });
        // Exception messages and stack traces can contain paths or protected records.
        try
        {
            logger.LogError("Deletion queue storage stopped at {Operation}/{Stage}: {FailureType} (SQLite code {SqliteCode}). Original state preserved.",
                operation, stage, integrity?.FailureType ?? error.GetType().Name, integrity?.SqliteCode);
        }
        catch (Exception) { }
    }
    public void Dispose() { try { store?.Dispose(); } catch (Exception) { Interlocked.Exchange(ref failed, 1); } }
}
