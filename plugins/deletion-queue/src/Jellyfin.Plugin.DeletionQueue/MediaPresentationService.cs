using System.Security.Cryptography;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Jellyfin.Plugin.AutomaticDeletionRequests;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class MediaPresentationService(QueueRuntime runtime, ILibraryManager library, ICollectionManager collections,
    IItemPersistenceService persistence, IApplicationPaths paths, ArtworkRenderer renderer, TimeProvider clock,
    TargetResolver? targets = null, LiveIdentity? identity = null, RuleStore? ruleStore = null, RequestWorkflowService? workflows = null)
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly Dictionary<string, (string Input, string Output)> renderedArtwork = [];
    private readonly string root = Path.Combine(paths.DataPath, "deletion-queue", "artwork");
    private static readonly ImageType[] Types = [ImageType.Primary, ImageType.Thumb, ImageType.Backdrop, ImageType.Banner];
    public string Status { get; private set; } = "idle";
    public sealed record CollectionChoice(Guid Id, string Name);
    public (CollectionChoice[] Items, bool Truncated) CollectionChoices(string? search = null, int skip = 0, int limit = 500) {
        var available = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true,
            SearchTerm = string.IsNullOrWhiteSpace(search) ? null : search.Trim(), StartIndex = skip, Limit = limit + 1,
            OrderBy = [(ItemSortBy.SortName, Jellyfin.Database.Implementations.Enums.SortOrder.Ascending)] });
        return (available.Take(limit).Select(item => new CollectionChoice(item.Id, item.Name)).ToArray(), available.Count > limit);
    }
    public bool CollectionExists(Guid id) => library.GetItemById(id) is BoxSet;
    public async Task<CollectionChoice> CreateCollectionAsync(string? name, Action authorize, CancellationToken ct)
    {
        name = name?.Trim();
        if (name is not { Length: > 0 and <= 100 } || name.Any(char.IsControl))
            throw new QueueException("InvalidCollectionName");
        await gate.WaitAsync(ct);
        try
        {
            authorize();
            var inventory = library.GetItemList(new InternalItemsQuery
                { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true, SearchTerm = name, Limit = 501 });
            if (inventory.Count > 500) throw new QueueException("CollectionInventoryIncomplete");
            if (inventory.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new QueueException("CollectionNameExists");
            ct.ThrowIfCancellationRequested();
            var created = await collections.CreateCollectionAsync(new CollectionCreationOptions { Name = name, ItemIdList = [] });
            return new(created.Id, created.Name);
        }
        finally { gate.Release(); }
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] ReadImage(string path) {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > ArtworkRenderer.MaxBytes) throw new QueueException("ArtworkCapacityExceeded");
        var result = new byte[checked((int)stream.Length)]; stream.ReadExactly(result); return result;
    }
    private void DurableFile(string path, byte[] bytes) {
        if (!OwnedPath(path) || !OwnedPath(path + ".pending")) throw new QueueException("ArtworkConflict");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) { if (Hash(ReadImage(path)) != Hash(bytes)) throw new QueueException("ArtworkConflict"); return; }
        var pending = path + ".pending";
        using (var file = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) { file.Write(bytes); file.Flush(true); }
        File.Move(pending, path, false);
    }
    private bool OwnedPath(string path) {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
        // Lexical containment alone does not exclude symlinks/junctions to another directory.
        for (var current = full; !Same(current, Path.GetFullPath(paths.DataPath)); current = Path.GetDirectoryName(current)!) {
            if (current is null) return false;
            try { if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false; }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return true;
    }
    private bool HasFileCapacity(string path, int bytes) {
        if (!OwnedPath(path)) throw new QueueException("ArtworkConflict");
        if (File.Exists(path)) return true;
        if (!Directory.Exists(root)) return true;
        long total = bytes; var count = 0;
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.TryPop(out var directory)) foreach (var entry in Directory.EnumerateFileSystemEntries(directory)) {
            if (++count > 10000) return false;
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new QueueException("ArtworkConflict");
            if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
            else { total += new FileInfo(entry).Length; if (total > 512L * 1024 * 1024) return false; }
        }
        return true;
    }
    private static bool Same(string a, string b) => string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private void Change(string kind, Action<MediaPresentationState> change, Action<QueueState>? verify = null) => runtime.Write(Guid.NewGuid(), "media-presentation", kind, state => {
        verify?.Invoke(state);
        change(state.Presentation);
        // Reserve room for domain state; presentation capacity must not freeze deletion authorization.
        if (kind is "ArtworkPrepared" or "CollectionMembershipPrepared" or "CollectionCreationPrepared" or "CollectionCreated" or "RulePresentationQueued" &&
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state).Length > 3 * 1024 * 1024) throw new QueueException("PresentationStorageLimit");
        return true;
    });
    public async Task<MediaPresentationSettings> SaveAsync(MediaPresentationSettings settings, Action authorize, CancellationToken ct)
    {
        settings.Validate(); await gate.WaitAsync(ct);
        try {
            authorize();
            return runtime.Write(Guid.NewGuid(), "administrator", "MediaPresentationConfigured", state => {
                authorize(); if (state.Presentation.Settings.Revision != settings.Revision) throw new QueueException("RevisionChanged");
                var old = state.Presentation.Settings;
                if (settings.CollectionEnabled && settings.CollectionId is { } id &&
                    (!old.CollectionEnabled || old.CollectionId != id) && !CollectionExists(id))
                    throw new QueueException("CollectionUnavailable");
                if (settings.CollectionPresets?.Any(preset => old.CollectionPresets?.Any(previous =>
                        previous.Id == preset.Id && previous.CollectionId == preset.CollectionId) != true && !CollectionExists(preset.CollectionId)) == true)
                    throw new QueueException("CollectionUnavailable");
                state.Presentation.UpdateSettings(settings with { Revision = checked(settings.Revision + 1), HandlerArtwork = old.HandlerArtwork,
                    ArtworkPresets = settings.ArtworkPresets ?? old.ArtworkPresets,
                    CollectionPresets = settings.CollectionPresets ?? old.CollectionPresets });
                if (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state).Length > 3 * 1024 * 1024)
                    throw new QueueException("PresentationStorageLimit");
                return state.Presentation.Settings;
            });
        } finally { gate.Release(); }
    }

    public async Task<MediaPresentationSettings> SavePresetAsync(string id, ArtworkPreset? previous, ArtworkPreset? preset,
        Action authorize, CancellationToken ct)
    {
        if (!WorkflowGraphRules.Identifier(id) || previous is null && preset is null ||
            previous is not null && previous.Id != id || preset is not null && preset.Id != id)
            throw new QueueException("InvalidArtworkPreset");
        preset?.Validate();
        await gate.WaitAsync(ct);
        try
        {
            return runtime.Write(Guid.NewGuid(), "administrator", "MediaPresentationConfigured", state =>
            {
                authorize();
                var current = state.Presentation.Settings;
                var presets = current.ArtworkPresets ?? [];
                var saved = presets.SingleOrDefault(p => p.Id == id);
                if (System.Text.Json.JsonSerializer.Serialize(saved) != System.Text.Json.JsonSerializer.Serialize(previous))
                    throw new QueueException("RevisionChanged");
                ArtworkPreset[] updated = saved is null ? [.. presets, preset!] : preset is null
                    ? presets.Where(p => p.Id != id).ToArray() : presets.Select(p => p.Id == id ? preset : p).ToArray();
                var next = current with { Revision = checked(current.Revision + 1), ArtworkPresets = updated };
                next.Validate();
                state.Presentation.UpdateSettings(next);
                if (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state).Length > 3 * 1024 * 1024)
                    throw new QueueException("PresentationStorageLimit");
                return next;
            });
        }
        finally { gate.Release(); }
    }

    private RequestHandler? ActiveHandler(QueueState state, Proposal proposal)
    {
        if (proposal.Workflow is not { } binding) return null;
        var selection = RequestContributions.Selection(state, proposal);
        return selection.Problem is null && (selection.Origin is null || selection.Origin.HandlerId == binding.HandlerId) &&
            RequestWorkflowRules.Resolve(state, binding.HandlerId, selection.Origin) is { Enabled: true } workflow
                ? workflow : null;
    }

    private WorkflowNode[] PresentationActions(QueueState state, Proposal proposal, RequestHandler? handler)
    {
        if (handler is null || state.Policy.Suspended || !RequestWorkflowService.Mutable(proposal) ||
            proposal.Workflow is not { PresentationNodes: { Length: > 0 } ids } binding ||
            binding.ConfigurationRevision != RequestWorkflowRules.ConfigurationRevision(state) ||
            binding.Runtime.ExecutionFingerprint != WorkflowGraphRules.ExecutionFingerprint(handler.Graph) ||
            QueueRules.HistoricalMediaNeedsReview(proposal) || !VisibleToOwner(proposal)) return [];
        return handler.Graph.Nodes.Where(n => n.Kind == WorkflowNodeKind.Action && ids.Contains(n.Id)).ToArray();
    }

    private bool VisibleToOwner(Proposal proposal) =>
        identity?.Account(proposal.OwnerId).Enabled == true && targets?.Accessible(proposal.OwnerId, proposal.Target) == true;

    private static DateTimeOffset? HandlerArtworkDeadline(QueueState state, Proposal proposal, WorkflowGraph graph,
        IReadOnlyDictionary<string, DateTimeOffset> activeDelays, DateTimeOffset now)
    {
        if (!ArrRemovalRules.ExecutionEnabled(state, proposal.Target) ||
            proposal.LastCheckedAt is not { } checkedAt || checkedAt > now || checkedAt < now.AddMinutes(-2) ||
            proposal.LastCheckEvidence is not { } evidence || RequestWorkflowRules.SafetyFailure(state, proposal, evidence, now) is not null)
            return null;

        // A generic workflow may have multiple branches with different delays.
        // Only show a date when a single running delay directly gates all removal.
        var removal = graph.Nodes.Where(node => node.Kind == WorkflowNodeKind.Remove || node.ActionKind == WorkflowActionKind.RemoveMedia)
            .Select(node => node.Id).ToHashSet();
        var gates = graph.Wires.Where(wire => removal.Contains(wire.To)).ToArray();
        return removal.Count == 1 && gates.Length == 1 && gates[0].Output == "out" &&
            activeDelays.TryGetValue(gates[0].From, out var deadline) ? deadline : null;
    }

    private static Rule? ConfiguredRule(RulePresentationIntent intent, Configuration? configuration) =>
        intent.Version == 1 && configuration is { Enabled: true } && configuration.ActorId == intent.ActorId &&
        configuration.Revision == intent.RuleRevision && intent.LibraryId != Guid.Empty
            ? configuration.Rules.SingleOrDefault(rule => rule.Id == intent.RuleId && rule.Enabled) : null;

    private bool CurrentRule(RulePresentationIntent intent, Configuration? configuration) =>
        ConfiguredRule(intent, configuration) is { } rule &&
        identity?.Account(intent.ActorId) is { Enabled: true, Administrator: true } &&
        targets?.Accessible(intent.ActorId, intent.ItemId) == true &&
        library.GetItemList(new InternalItemsQuery { ParentId = intent.LibraryId, Recursive = true, ItemIds = [intent.ItemId],
            IncludeItemTypes = RuleTargets.Kinds(rule.TargetScope), Limit = 2 }).Any(item => item.Id == intent.ItemId);

    private static bool RuleMatchWithdrawn(QueueState state, RulePresentationIntent intent) =>
        state.Proposals.Any(proposal => !proposal.Terminal && proposal.Target.JellyfinItemId == intent.ItemId &&
            proposal.Contributions.Any(origin => origin.Active && origin.RuleId == intent.RuleId && origin.UserId == intent.ActorId &&
                origin.NoMatchRuleRevision == intent.RuleRevision && origin.NoMatchSince is not null));

    public bool QueueRulePresentation(string ruleId, Guid item, Guid actor, Guid libraryId, long revision, long presetRevision, RulePresentationAction[] actions)
    {
        var key = $"{ruleId}:{item:N}";
        var observed = runtime.ReadForEvaluation();
        var prior = observed.Presentation.RulePresentation?.GetValueOrDefault(key);
        if (actions.Length == 0 && prior is null) return false;
        var intent = new RulePresentationIntent(ruleId, item, actor, libraryId, revision, presetRevision, actions);
        if (!CurrentRule(intent, ruleStore?.ReadForQueue(s => s.Configuration)) || observed.Presentation.Settings.Revision != presetRevision || observed.Policy.Suspended)
            throw new QueueException("PresentationChanged");
        if (prior is not null && System.Text.Json.JsonSerializer.Serialize(prior) == System.Text.Json.JsonSerializer.Serialize(intent))
            return false;
        Change("RulePresentationQueued", state =>
        {
            state.RulePresentation ??= [];
            foreach (var stale in state.RulePresentation.Where(pair => pair.Value.RuleRevision != revision ||
                pair.Value.PresetRevision != presetRevision).Select(pair => pair.Key).ToArray())
                state.RulePresentation.Remove(stale);
            if (actions.Length == 0) state.RulePresentation.Remove(key);
            else
            {
                if (state.RulePresentation.Count >= 500 && !state.RulePresentation.ContainsKey(key))
                    throw new QueueException("PresentationStorageLimit");
                state.RulePresentation[key] = intent;
            }
        }, state =>
        {
            if (state.Policy.Suspended || state.Presentation.Settings.Revision != presetRevision || actions.Length > 0 && RuleMatchWithdrawn(state, intent) ||
                !CurrentRule(intent, ruleStore?.ReadForQueue(s => s.Configuration)))
                throw new QueueException("PresentationChanged");
        });
        return true;
    }

    internal bool RefreshRulePresentation(RulePresentationIntent observed, RulePresentationAction[] actions)
    {
        var key = $"{observed.RuleId}:{observed.ItemId:N}";
        var updated = observed with { Actions = actions };
        if (actions.Length != 0 && SameRuleIntent(runtime.ReadForEvaluation(), updated)) return false;
        return runtime.Observe("media-presentation", "RulePresentationRechecked", state =>
        {
            if (!SameRuleIntent(state, observed) || state.Policy.Suspended ||
                state.Presentation.Settings.Revision != observed.PresetRevision ||
                !CurrentRule(observed, ruleStore?.ReadForQueue(s => s.Configuration)))
                throw new QueueException("PresentationChanged");
            if (actions.Length == 0) state.Presentation.RulePresentation!.Remove(key);
            else
            {
                state.Presentation.RulePresentation![key] = updated;
                if (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state).Length > 3 * 1024 * 1024)
                    throw new QueueException("PresentationStorageLimit");
            }
            return true;
        });
    }

    internal RulePresentationIntent[] ActiveRuleIntents(QueueState state)
    {
        if (state.Policy.Suspended || state.Presentation.RulePresentation is not { Count: > 0 } intents) return [];
        var configuration = ruleStore?.ReadForQueue(s => s.Configuration);
        return intents.Values.Where(intent => intent.PresetRevision == state.Presentation.Settings.Revision &&
            !RuleMatchWithdrawn(state, intent) && CurrentRule(intent, configuration)).ToArray();
    }

    internal RulePresentationIntent[] RuleIntentsForRecheck(QueueState state)
    {
        if (state.Policy.Suspended || state.Presentation.RulePresentation is not { Count: > 0 } intents) return [];
        var configuration = ruleStore?.ReadForQueue(s => s.Configuration);
        return intents.Values.Where(intent => intent.PresetRevision == state.Presentation.Settings.Revision &&
            ConfiguredRule(intent, configuration) is not null && !RuleMatchWithdrawn(state, intent)).ToArray();
    }

    private sealed record ArtworkPlan(OverlayTemplate Portrait, OverlayTemplate Landscape, DateTimeOffset? Date, bool Is4K,
        string Handler, string Status, Guid TargetId, Proposal[] Requests)
    {
        public IReadOnlyDictionary<string, string>? Values { get; init; }
        public RulePresentationIntent[] RuleIntents { get; init; } = [];
    }

    private void CheckArtworkScope(QueueState current, QueueState observed, ArtworkPlan plan)
    {
        var requests = current.Proposals.Where(p => p.Target.JellyfinItemId == plan.TargetId && VisibleInPresentation(current, p)).ToArray();
        if (current.Policy.Suspended || current.Policy.Revision != observed.Policy.Revision ||
            current.Presentation.Settings.Revision != observed.Presentation.Settings.Revision ||
            RequestWorkflowRules.ConfigurationRevision(current) != RequestWorkflowRules.ConfigurationRevision(observed) ||
            !SameRuleIntents(current, plan.TargetId, plan.RuleIntents) ||
            requests.Length != plan.Requests.Length || requests.Any(p => !VisibleToOwner(p) ||
                !plan.Requests.Any(old => old.Id == p.Id && old.Revision == p.Revision && old.Workflow?.EvaluatedAt == p.Workflow?.EvaluatedAt)))
            throw new QueueException("PresentationChanged");
    }

    private static bool SameRuleIntent(QueueState state, RulePresentationIntent intent)
    {
        var current = state.Presentation.RulePresentation?.GetValueOrDefault($"{intent.RuleId}:{intent.ItemId:N}");
        return current is not null && System.Text.Json.JsonSerializer.Serialize(current) == System.Text.Json.JsonSerializer.Serialize(intent);
    }

    private bool SameRuleIntents(QueueState state, Guid item, RulePresentationIntent[] expected)
    {
        if (state.Presentation.RulePresentation is not { Count: > 0 } intents) return expected.Length == 0;
        var candidates = intents.Values.Where(intent => intent.ItemId == item && intent.PresetRevision == state.Presentation.Settings.Revision).ToArray();
        if (candidates.Length == 0) return expected.Length == 0;
        var configuration = ruleStore?.ReadForQueue(s => s.Configuration);
        var current = candidates.Where(intent => !RuleMatchWithdrawn(state, intent) && CurrentRule(intent, configuration)).ToArray();
        return current.Length == expected.Length && expected.All(intent =>
            current.Any(candidate => candidate.RuleId == intent.RuleId) && SameRuleIntent(state, intent));
    }

    private static bool VisibleInPresentation(QueueState state, Proposal proposal) =>
        !proposal.Terminal && proposal.Target.JellyfinItemId != Guid.Empty &&
        !(proposal.Claim is null && proposal.Contributions.Any(origin => origin.Active && origin.NoMatchSince is not null) &&
          RequestContributions.Selection(state, proposal).Origin is null);

    public Task SyncAsync(CancellationToken ct, bool syncCollections = true, bool syncArtwork = true, int maximumChanges = 20, Action? authorize = null) =>
        SyncCoreAsync(ct, syncCollections, syncArtwork, maximumChanges, authorize, null);

    internal Task SyncScopedAsync(CancellationToken ct, IReadOnlySet<Guid> targets) =>
        SyncCoreAsync(ct, true, true, 20, null, targets);

    private async Task SyncCoreAsync(CancellationToken ct, bool syncCollections, bool syncArtwork, int maximumChanges,
        Action? authorize, IReadOnlySet<Guid>? targets)
    {
        if (maximumChanges is < 1 or > 1000) throw new QueueException("InvalidPresentationBudget");
        await gate.WaitAsync(ct);
        try {
            authorize?.Invoke();
            Status = "syncing";
            var state = runtime.ReadForEvaluation(); state.Presentation.Settings.Validate();
            var settings = state.Presentation.Settings;
            if (!settings.OverlaysEnabled && !settings.CollectionEnabled && settings.HandlerArtwork is null &&
                settings.ArtworkPresets is not { Length: > 0 } && state.Presentation.RulePresentation is not { Count: > 0 } &&
                state.Presentation.AddedMembers.Values.All(members => members.Count == 0) &&
                !state.Presentation.Artwork.Values.Any(receipt => receipt.Status is "prepared" or "applied" or "restoring") &&
                !state.Proposals.Any(proposal => RequestWorkflowService.Mutable(proposal) && proposal.Workflow?.PresentationNodes is { Length: > 0 }))
            {
                Status = "ready";
                return;
            }
            var ruleIntents = ActiveRuleIntents(state).Where(intent => targets is null || targets.Contains(intent.ItemId))
                .GroupBy(intent => intent.ItemId).ToDictionary(group => group.Key, group => group.ToArray());
            var visible = state.Proposals.Where(p => VisibleInPresentation(state, p)).ToArray();
            var allRequestItems = visible.Select(p => p.Target.JellyfinItemId).ToHashSet();
            var seriesRequests = targets is null ? null : visible.Where(p => p.Target.Kind == MediaKind.Series)
                .Select(p => p.Target.JellyfinItemId).ToHashSet();
            var requests = visible.Where(p => targets is null || targets.Contains(p.Target.JellyfinItemId))
                .GroupBy(p => p.Target.JellyfinItemId).ToDictionary(g => g.Key, g => g.ToArray());
            var presentation = requests.Values.SelectMany(group => group).ToDictionary(p => p.Id, p => {
                var handler = ActiveHandler(state, p);
                return (Handler: handler, Actions: PresentationActions(state, p, handler));
            });
            try { if (syncCollections) await SyncCollectionAsync(state, requests, presentation.ToDictionary(pair => pair.Key, pair => pair.Value.Actions), ruleIntents, ct, targets); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { Status = "Collection unavailable; artwork restoration remains active"; if (!syncArtwork) throw; }
            if (!syncArtwork) { if (Status == "syncing") Status = "ready"; return; }
            var wanted = new Dictionary<Guid, ArtworkPlan>();
            var defaultArtwork = new HandlerArtworkSettings(settings.OverlaysEnabled, settings.Portrait, settings.Landscape);
            var now = clock.GetUtcNow();
            var refreshed = new Dictionary<Guid, (WorkflowPresentationAction[] Actions, DateTimeOffset? Deadline)>();
            (WorkflowPresentationAction[] Actions, DateTimeOffset? Deadline) Refresh(Proposal proposal)
            {
                if (refreshed.TryGetValue(proposal.Id, out var snapshot)) return snapshot;
                var (handler, actions) = presentation[proposal.Id];
                if (handler is null || workflows is null || !state.ClockHealthy || !RequestWorkflowService.Mutable(proposal) ||
                    QueueRules.HistoricalMediaNeedsReview(proposal) || proposal.Workflow is not { Runtime: var binding } ||
                    binding.ExecutionFingerprint != WorkflowGraphRules.ExecutionFingerprint(handler.Graph))
                    return ([], proposal.Workflow is null ? QueueRules.Project(state, proposal, proposal.OwnerId, now).ScheduledFor : null);
                var committed = actions.Where(action => action.ActionKind == WorkflowActionKind.UpdateArtwork).Select(action => action.Id).ToHashSet();
                var context = workflows.Context(state, proposal, graph: handler.Graph) with { Now = now };
                var result = WorkflowEvaluator.RefreshArtwork(handler.Graph, binding, context, committed);
                return refreshed[proposal.Id] = (result.Actions, HandlerArtworkDeadline(state, proposal, handler.Graph, result.ActiveDelays, now));
            }

            DateTimeOffset? SharedDeadline(Proposal[] proposals)
            {
                var dates = proposals.Select(proposal => Refresh(proposal).Deadline).ToArray();
                return dates.All(date => date is not null) ? dates.Min() : null;
            }

            foreach (var id in state.Policy.Suspended ? [] : requests.Keys.Union(ruleIntents.Keys)) {
                ct.ThrowIfCancellationRequested();
                var proposals = requests.GetValueOrDefault(id) ?? [];
                if (proposals.Any(proposal => !VisibleToOwner(proposal))) continue;
                var rulePlans = ruleIntents.GetValueOrDefault(id) ?? [];
                var handlerBlocks = proposals.SelectMany(proposal => presentation[proposal.Id].Actions
                    .Where(action => action.ActionKind == WorkflowActionKind.UpdateArtwork)
                    .Select(action => (PresetId: action.PresetId, Values: Refresh(proposal).Actions.FirstOrDefault(value => value.NodeId == action.Id)?.ArtworkValues,
                         Inputs: (ArtworkInput[]?)(action.ArtworkInputs ?? []), Handler: presentation[proposal.Id].Handler?.Name)));
                var explicitBlocks = rulePlans.SelectMany(intent => intent.Actions.Where(action => action.Kind == WorkflowActionKind.UpdateArtwork)
                    .Select(action => (PresetId: (string?)action.PresetId, action.Values, Inputs: (ArtworkInput[]?)null, Handler: (string?)"Automatic rule")))
                    .Concat(handlerBlocks).ToArray();
                if (explicitBlocks.Length > 0)
                {
                    if (proposals.Any(proposal => presentation[proposal.Id].Actions.Any(action => action.ActionKind == WorkflowActionKind.RestoreArtwork))) continue;
                    var first = explicitBlocks[0];
                    var preset = settings.ArtworkPresets?.FirstOrDefault(p => p.Id == first.PresetId);
                    if (preset is null || explicitBlocks.Any(block => block.PresetId != first.PresetId ||
                        block.Inputs is not null && (block.Values is null || !settings.MatchesArtwork(block.PresetId, block.Inputs)) ||
                        !EqualValues(first.Values, block.Values))) continue;
                    var deadline = proposals.Length > 0 && explicitBlocks.All(block => block.Inputs is not null) ? SharedDeadline(proposals) : null;
                    wanted[id] = new(preset.Portrait, preset.Landscape, deadline, proposals.Length > 0 && proposals.All(p => p.Target.Is4K),
                        explicitBlocks.Select(block => block.Handler).Distinct().Count() == 1 ? first.Handler ?? "Handler" : "Multiple workflows",
                         "Matched", id, proposals) { Values = first.Values, RuleIntents = rulePlans };
                    continue;
                }
                if (proposals.Length == 0) continue;
                var styles = proposals.Select(proposal => {
                    var (handler, actions) = presentation[proposal.Id];
                    if (proposal.Workflow is not null && handler is null) return null;
                    if (actions.Any(a => a.ActionKind == WorkflowActionKind.RestoreArtwork) ||
                        handler?.Graph.Nodes.Any(n => n.ActionKind == WorkflowActionKind.ApplyArtwork) == true &&
                        !actions.Any(a => a.ActionKind == WorkflowActionKind.ApplyArtwork)) return null;
                    var origin = RequestContributions.Selection(state, proposal).Origin;
                    var profileId = origin is null ? handler?.Id : state.RuleWorkflows?.PublishedGroup(origin) ?? handler?.Id;
                    if (profileId is not null && settings.HandlerArtwork?.GetValueOrDefault(profileId) is { } profile)
                        return profile;
                    return defaultArtwork;
                }).Distinct().ToArray();
                // A shared image must never advertise one request's design for an item with conflicting requests.
                if (styles.Length != 1 || styles[0] is not { Enabled: true } style) continue;
                // A shared item never advertises a firm date while any edition is blocked.
                var date = SharedDeadline(proposals);
                var handlerNames = proposals.Select(p => presentation[p.Id].Handler?.Name ?? "Default").Distinct().ToArray();
                var status = proposals.Any(p => p.Status == ProposalStatus.Uncertain) ? "Outcome uncertain" :
                    proposals.Any(p => p.Reason == "RemovalIncomplete") ? "Removal incomplete" : date is null ? "Pending" : "Scheduled";
                var plan = new ArtworkPlan(style.Portrait, style.Landscape, date, proposals.All(p => p.Target.Is4K),
                    handlerNames.Length == 1 ? handlerNames[0] : "Multiple rules", status, id, proposals) { RuleIntents = rulePlans };
                wanted[id] = plan;
                if (targets is null && proposals.Any(p => p.Target.Kind == MediaKind.Series)) {
                    var children = library.GetItemList(new InternalItemsQuery { ParentId = id, Recursive = true, IncludeItemTypes = [BaseItemKind.Season, BaseItemKind.Episode], Limit = 1001 });
                    if (children.Count > 1000) { Status = "Series artwork scope exceeds 1000 items; no descendant artwork changed"; continue; }
                    foreach (var child in children) if (!allRequestItems.Contains(child.Id)) wanted.TryAdd(child.Id, plan);
                }
            }
            var changed = 0;
            foreach (var (key, receipt) in runtime.ReadForEvaluation().Presentation.Artwork) {
                ct.ThrowIfCancellationRequested();
                if (wanted.ContainsKey(receipt.ItemId) || receipt.Status is "restored" or "conflict" or "missing") continue;
                if (targets is not null)
                {
                    if (!targets.Contains(receipt.ItemId)) continue;
                    // A complete pass reconciles inherited series artwork when a
                    // child no longer has an independent presentation plan.
                    var series = library.GetItemById(receipt.ItemId) switch
                    {
                        Episode episode => episode.SeriesId,
                        Season season => season.SeriesId,
                        _ => Guid.Empty
                    };
                    if (seriesRequests!.Contains(series)) continue;
                }
                if (changed >= maximumChanges) { Status = "More artwork restoration pending"; break; }
                renderedArtwork.Remove(key);
                await RestoreSafelyAsync(key, receipt, ct); changed++;
            }
            foreach (var (id, schedule) in wanted) {
                var item = library.GetItemById(id); if (item is null) continue;
                foreach (var type in Types) for (var index = 0; index < item.ImageInfos.Count(i => i.Type == type); index++) {
                    ct.ThrowIfCancellationRequested();
                    if (changed >= maximumChanges) { Status = "More artwork pending"; return; }
                    try { if (await ApplyAsync(item, type, index, schedule, state, now, ct)) changed++; }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (QueueException ex) when (ex.Code == "PresentationChanged") { Status = "Presentation changed; sync again"; }
                    catch (Exception) {
                        var key = $"{item.Id:N}:{(int)type}:{index}";
                        var receipt = runtime.ReadForEvaluation().Presentation.Artwork.GetValueOrDefault(key);
                        if (receipt is not null && receipt.Status is not ("conflict" or "restored")) await RestoreSafelyAsync(key, receipt, ct);
                        Status = "Artwork unavailable; originals retained"; changed++;
                    }
                }
            }
            if (Status == "syncing") Status = "ready";
        } catch { Status = "Presentation unavailable; originals retained"; throw; }
        finally { gate.Release(); }
    }

    private static bool EqualValues(IReadOnlyDictionary<string, string>? a, IReadOnlyDictionary<string, string>? b) =>
        (a?.Count ?? 0) == (b?.Count ?? 0) && (a is null || a.All(pair => b?.GetValueOrDefault(pair.Key) == pair.Value));

    private static Guid? CollectionId(MediaPresentationSettings settings, string? preset) =>
        settings.CollectionPresets?.FirstOrDefault(p => p.Id == preset)?.CollectionId;

    private async Task SyncCollectionAsync(QueueState state, Dictionary<Guid, Proposal[]> requests, Dictionary<Guid, WorkflowNode[]> actionsByRequest,
        Dictionary<Guid, RulePresentationIntent[]> ruleIntents, CancellationToken ct, IReadOnlySet<Guid>? targets)
    {
        var settings = state.Presentation.Settings;
        Guid? selected = null;
        if (settings.CollectionEnabled && !state.Policy.Suspended) {
            var presentation = runtime.ReadForEvaluation().Presentation;
            selected = settings.CollectionId ?? presentation.CreatedCollectionId;
            if (selected is null && targets is null) {
                var token = presentation.CreationToken;
                if (token == Guid.Empty) { token = Guid.NewGuid(); Change("CollectionCreationPrepared", s => s.CreationToken = token); }
                var candidates = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true, Limit = 1001 });
                if (candidates.Count > 1000) throw new QueueException("CollectionInventoryIncomplete");
                var found = candidates.Where(c => c.ProviderIds.GetValueOrDefault("DeletionQueue") == token.ToString("N")).ToArray();
                if (found.Length > 1) throw new QueueException("CollectionIdentityAmbiguous");
                var created = found.SingleOrDefault() ?? await collections.CreateCollectionAsync(new CollectionCreationOptions { Name = settings.CollectionName, ProviderIds = new() { ["DeletionQueue"] = token.ToString("N") }, ItemIdList = [] });
                selected = created.Id; Change("CollectionCreated", s => s.CreatedCollectionId = created.Id);
            }
            if (selected is { } id && library.GetItemById(id) is not BoxSet) { Status = "Default collection unavailable"; selected = null; }
        }
        var wanted = new HashSet<(Guid Collection, Guid Item)>();
        if (selected is { } defaultId)
            foreach (var (item, proposals) in requests)
                if (proposals.Any(VisibleToOwner)) wanted.Add((defaultId, item));
        var removals = new HashSet<(Guid Collection, Guid Item)>();
        foreach (var (item, proposals) in requests) foreach (var proposal in proposals) {
            foreach (var action in actionsByRequest[proposal.Id]) {
                if ((action.CollectionId ?? CollectionId(settings, action.PresetId)) is not { } collection) continue;
                if (action.ActionKind == WorkflowActionKind.AddToCollection) wanted.Add((collection, item));
                else if (action.ActionKind == WorkflowActionKind.RemoveFromCollection) removals.Add((collection, item));
            }
        }
        foreach (var (item, intents) in ruleIntents)
            foreach (var action in intents.SelectMany(intent => intent.Actions))
            {
                if ((action.CollectionId ?? CollectionId(settings, action.PresetId)) is not { } collection) continue;
                if (action.Kind == WorkflowActionKind.AddToCollection) wanted.Add((collection, item));
                if (action.Kind == WorkflowActionKind.RemoveFromCollection) removals.Add((collection, item));
            }
        wanted.ExceptWith(removals);
        var changes = 0;
        var maximumChanges = targets is null ? 1000 : 20;
        foreach (var (collection, owned) in state.Presentation.AddedMembers) foreach (var id in owned.ToArray()) {
            ct.ThrowIfCancellationRequested();
            if (targets is not null && !targets.Contains(id)) continue;
            if (wanted.Contains((collection, id))) continue;
            if (changes++ >= maximumChanges) { Status = "More collection changes pending"; return; }
            if (library.GetItemById(collection) is BoxSet) await collections.RemoveFromCollectionAsync(collection, [id]);
            Change("CollectionMembershipRestored", s => s.AddedMembers[collection].Remove(id));
        }
        foreach (var (collection, id) in wanted.OrderBy(pair => pair.Collection).ThenBy(pair => pair.Item)) {
            ct.ThrowIfCancellationRequested();
            if (library.GetItemById(collection) is not BoxSet box) { Status = "A workflow collection is unavailable"; continue; }
            if (library.GetItemById(id) is null) continue;
            if (box.ContainsLinkedChildByItemId(id)) continue;
            if (changes++ >= maximumChanges) { Status = "More collection changes pending"; return; }
            // Durable intent precedes the native write; recovery only owns these additions.
            var pending = ruleIntents.GetValueOrDefault(id) ?? [];
            ChangeCollectionMembership(state, selected, collection, id, pending);
            if (!SameRuleIntents(runtime.ReadForEvaluation(), id, pending)) throw new QueueException("PresentationChanged");
            await collections.AddToCollectionAsync(collection, [id]);
        }
    }

    private void ChangeCollectionMembership(QueueState observed, Guid? defaultCollection, Guid collection, Guid item,
        RulePresentationIntent[] ruleIntents) =>
        runtime.Write(Guid.NewGuid(), "media-presentation", "CollectionMembershipPrepared", state => {
            var current = state.Proposals.Where(p => p.Target.JellyfinItemId == item && VisibleInPresentation(state, p)).ToArray();
            if (state.Policy.Suspended || observed.Presentation.Settings.Revision != state.Presentation.Settings.Revision ||
                 RequestWorkflowRules.ConfigurationRevision(observed) != RequestWorkflowRules.ConfigurationRevision(state) || !SameRuleIntents(state, item, ruleIntents))
                throw new QueueException("PresentationChanged");
            var settings = state.Presentation.Settings;
            var actions = current.SelectMany(p => PresentationActions(state, p, ActiveHandler(state, p)))
                .Where(n => (n.CollectionId ?? CollectionId(settings, n.PresetId)) == collection).Select(n => n.ActionKind)
                .Concat(ruleIntents.SelectMany(intent => intent.Actions).Where(a => (a.CollectionId ?? CollectionId(settings, a.PresetId)) == collection)
                    .Select(a => (WorkflowActionKind?)a.Kind)).ToArray();
            if (actions.Contains(WorkflowActionKind.RemoveFromCollection) ||
                !(collection == defaultCollection && current.Any(VisibleToOwner)) && !actions.Contains(WorkflowActionKind.AddToCollection))
                throw new QueueException("PresentationChanged");
            if (!state.Presentation.AddedMembers.TryGetValue(collection, out var members)) state.Presentation.AddedMembers[collection] = members = [];
            members.Add(item);
            if (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state).Length > 3 * 1024 * 1024)
                throw new QueueException("PresentationStorageLimit");
            return true;
        });

    private async Task<bool> ApplyAsync(BaseItem item, ImageType type, int index, ArtworkPlan plan, QueueState observed,
        DateTimeOffset now, CancellationToken ct)
    {
        var key = $"{item.Id:N}:{(int)type}:{index}";
        var info = item.GetImageInfo(type, index); if (info is null || !info.IsLocalFile || !File.Exists(info.Path)) return false;
        var variables = new OverlayVariables(item.Name, plan.Handler, plan.Status) { Inputs = plan.Values };
        string Signature(OverlayTemplate template) => Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
            Template = template,
            Text = template.Layers is { } layers
                ? layers.Where(layer => layer.Kind == "text").Select(layer => layer.Format(plan.Date, plan.Is4K, now, variables)).ToArray()
                : [template.Format(plan.Date, plan.Is4K, now, variables)]
        }));
        var stamp = Signature(plan.Portrait) + Signature(plan.Landscape);
        var known = observed.Presentation.Artwork.GetValueOrDefault(key);
        if (known is { Status: "applied" } && renderedArtwork.TryGetValue(key, out var rendered) &&
            rendered == (stamp, known.OverlayHash) && Same(info.Path, known.OverlayPath) &&
            MatchesReceipt(info.Path, known) && OwnedPath(known.BackupPath) && Hash(ReadImage(known.BackupPath)) == known.OriginalHash)
            return false;

        var current = runtime.ReadForEvaluation();
        CheckArtworkScope(current, observed, plan);
        var receipt = current.Presentation.Artwork.GetValueOrDefault(key);
        if (receipt is not null && receipt.Status is "conflict" or "missing") return false;
        byte[] original;
        if (receipt is null || receipt.Status == "restored") {
            original = ReadImage(info.Path);
            using var probeStream = new SkiaSharp.SKMemoryStream(original);
            using var probe = SkiaSharp.SKCodec.Create(probeStream) ?? throw new QueueException("UnsupportedArtwork");
            var extension = probe.EncodedFormat.ToString().ToLowerInvariant() switch { "jpeg" => ".jpg", "png" => ".png", "webp" => ".webp", "gif" => ".gif", "bmp" => ".bmp", _ => throw new QueueException("UnsupportedArtwork") };
            var hash = Hash(original); var backup = Path.Combine(root, "originals", hash + extension);
            if (current.Presentation.Artwork.Count >= 1000 && receipt is null) { Status = "Artwork receipt capacity exceeds limit"; return false; }
            if (!HasFileCapacity(backup, original.Length)) { Status = "Artwork storage exceeds limit"; return false; }
            DurableFile(backup, original);
            receipt = new() { ItemId = item.Id, ImageType = (int)type, Index = index, OriginalPath = info.Path, OriginalHash = hash, BackupPath = backup };
        } else {
            if (!OwnedPath(receipt.BackupPath)) throw new QueueException("ArtworkConflict");
            original = ReadImage(receipt.BackupPath); if (Hash(original) != receipt.OriginalHash) throw new QueueException("ArtworkConflict");
            if (!MatchesReceipt(info.Path, receipt)) { RecordProblem(key, receipt, "conflict"); return false; }
        }
        using var input = new SkiaSharp.SKMemoryStream(original);
        using var bitmap = SkiaSharp.SKCodec.Create(input) ?? throw new QueueException("UnsupportedArtwork");
        var template = bitmap.Info.Height >= bitmap.Info.Width ? plan.Portrait : plan.Landscape;
        var bytes = renderer.Render(original, template, template.Format(plan.Date, plan.Is4K, now, variables), plan.Date, plan.Is4K, now, variables);
        var renderedHash = Hash(bytes);
        var output = Path.Combine(root, "rendered", item.Id.ToString("N"), $"{(int)type}-{index}-{renderedHash}.png");
        if (Same(info.Path, output) && receipt.OverlayHash == renderedHash && Hash(ReadImage(output)) == renderedHash) {
            if (receipt.Status != "applied") {
                // A failed native save may have changed the cached object only.
                await persistence.SaveImagesAsync(item, ct);
                Change("ArtworkAppliedRecovered", s => s.Artwork[key].Status = "applied");
            }
            renderedArtwork[key] = (stamp, renderedHash);
            return false;
        }
        if (!HasFileCapacity(output, bytes.Length)) { Status = "Artwork storage exceeds limit"; return false; }
        DurableFile(output, bytes);
        if (!MatchesReceipt(info.Path, receipt)) return false;
        receipt.PreviousOverlayPath = OwnedPath(info.Path) && !Same(info.Path, receipt.BackupPath) ? info.Path : null;
        receipt.PreviousOverlayHash = receipt.PreviousOverlayPath is null ? null : Hash(ReadImage(info.Path));
        receipt.OverlayPath = output; receipt.OverlayHash = renderedHash; receipt.Status = "prepared";
        Change("ArtworkPrepared", s => s.Artwork[key] = receipt, state => CheckArtworkScope(state, observed, plan));
        CheckArtworkScope(runtime.ReadForEvaluation(), observed, plan);
        info.Path = output; info.DateModified = File.GetLastWriteTimeUtc(output); info.BlurHash = null!;
        await persistence.SaveImagesAsync(item, ct);
        Change("ArtworkApplied", s => s.Artwork[key].Status = "applied");
        renderedArtwork[key] = (stamp, renderedHash);
        return true;
    }
    private bool MatchesReceipt(string current, ArtworkReceipt receipt)
    {
        if (!File.Exists(current)) return false;
        var hash = Hash(ReadImage(current));
        return Same(current, receipt.OriginalPath) && hash == receipt.OriginalHash ||
            OwnedPath(current) && Same(current, receipt.BackupPath) && hash == receipt.OriginalHash ||
            OwnedPath(current) && (Same(current, receipt.OverlayPath) && hash == receipt.OverlayHash || Same(current, receipt.PreviousOverlayPath ?? "") && hash == receipt.PreviousOverlayHash);
    }
    private void RecordProblem(string key, ArtworkReceipt receipt, string status)
    {
        if (receipt.Status == status) return;
        Change(status == "missing" ? "ArtworkItemMissing" : "ArtworkConflict", s => s.Artwork[key].Status = status);
    }
    private async Task RestoreAsync(string key, ArtworkReceipt receipt, CancellationToken ct)
    {
        var item = library.GetItemById(receipt.ItemId);
        if (item is null) { RecordProblem(key, receipt, "missing"); return; }
        var info = item.GetImageInfo((ImageType)receipt.ImageType, receipt.Index);
        if (info is null || !MatchesReceipt(info.Path, receipt)) { RecordProblem(key, receipt, "conflict"); return; }
        if (!OwnedPath(receipt.BackupPath) || !File.Exists(receipt.BackupPath) || Hash(ReadImage(receipt.BackupPath)) != receipt.OriginalHash) throw new QueueException("ArtworkConflict");
        var exists = File.Exists(receipt.OriginalPath);
        if (exists && Hash(ReadImage(receipt.OriginalPath)) != receipt.OriginalHash) { RecordProblem(key, receipt, "conflict"); return; }
        var original = exists ? receipt.OriginalPath : receipt.BackupPath;
        Change("ArtworkRestorePrepared", s => s.Artwork[key].Status = "restoring");
        info.Path = original; info.DateModified = File.GetLastWriteTimeUtc(original); info.BlurHash = null!;
        await persistence.SaveImagesAsync(item, ct);
        Change("ArtworkRestored", s => s.Artwork[key].Status = "restored");
    }
    private async Task RestoreSafelyAsync(string key, ArtworkReceipt receipt, CancellationToken ct)
    {
        try { await RestoreAsync(key, receipt, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { Status = "Artwork restoration pending; originals retained"; }
    }
}
