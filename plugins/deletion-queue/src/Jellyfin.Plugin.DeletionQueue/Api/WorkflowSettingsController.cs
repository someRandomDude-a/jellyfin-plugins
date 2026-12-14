using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DeletionQueue.Api;

public sealed record SaveRuleWorkflows(Guid CommandId, long Revision, ManualRule[] Manual, AutomaticRuleWorkflow[] Automatic,
    string[] RemoveManual, string[] RemoveAutomatic, bool ConfirmChanges);
public sealed record PreviewWorkflow(WorkflowGraph Graph, Guid? ProposalId);
public sealed record ImportWorkflow(string Document);
public sealed record ExportWorkflow(RequestHandler Handler, bool External);
public sealed record HandlerDocument(int Version, string Format, RequestHandler[] Handlers);
public sealed record EntryDocument(int Version, string Format, ManualEntryPoint[] EntryPoints);
public sealed record CreateWorkflowCollection(string Name);

[ApiController, Authorize, Route("DeletionQueue/admin/workflows"), RequestSizeLimit(262144)]
[TypeFilter(typeof(QueueApiFilter), Arguments = new object[] { 262144 })]
public sealed class WorkflowSettingsController(QueueRuntime runtime, LiveIdentity identity, IUserManager users, TargetResolver targets, TimeProvider clock,
    RequestWorkflowService? workflows = null, MediaPresentationService? presentation = null) : ControllerBase
{
    [HttpGet]
    public IActionResult Get()
    {
        var caller = identity.Caller(User, administrator: true);
        var state = runtime.Read();
        var owned = state.RuleWorkflows ?? throw new QueueException("RuleMigrationPending");
        var templates = Enum.GetValues<WorkflowNodeKind>().Select(kind =>
        {
            var node = new WorkflowNode("template", kind);
            return new { kind, inputs = WorkflowGraphRules.Inputs(node), outputs = WorkflowGraphRules.Outputs(node) };
        });
        var collections = presentation?.CollectionChoices();
        return Ok(new
        {
            ruleWorkflows = owned.WithGraphs(state.RequestWorkflows),
            standardGraph = WorkflowPresets.FromPolicy(state.Policy).Handlers[0].Graph,
            facts = WorkflowFactCatalog.Fields, templates,
            comparisons = Enum.GetValues<WorkflowValueKind>().Select(type => new { type, operators = WorkflowConditions.Operators(type) }),
            users = users.GetUsers().Take(1000).Select(u => new { u.Id, name = u.Username, enabled = identity.Account(u.Id).Enabled }),
            requests = state.Proposals.Where(RequestWorkflowService.Mutable).OrderByDescending(p => p.CreatedAt)
                .Where(p => targets.Accessible(caller.Id, p)).Take(100).Select(p => new { p.Id, title = p.Target.Title }),
            collections = collections?.Items ?? [], collectionsTruncated = collections?.Truncated ?? false,
            artworkPresets = state.Presentation.Settings.ArtworkPresets?.Select(p => new { p.Id, p.Name, p.Inputs }),
            collectionPresets = state.Presentation.Settings.CollectionPresets,
            executionIntegrated = QueueRuntime.DirectArrExecutionIntegrated,
            requestStateIntegrated = true,
            status = QueueRuntime.DirectArrExecutionIntegrated ? "" : "Automatic removal is unavailable."
        });
    }

    [HttpPut("rules")]
    public IActionResult SaveRules(SaveRuleWorkflows body)
    {
        var caller = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        if (body is null || !body.ConfirmChanges || body.CommandId == Guid.Empty)
            throw new QueueException("WorkflowConfirmationRequired");
        if (body.Manual is not { Length: <= 100 } || body.Automatic is not { Length: <= 50 } ||
            body.RemoveManual is not { Length: <= 100 } || body.RemoveAutomatic is not { Length: <= 50 } ||
            body.Manual.Any(rule => rule?.Graph is null) || body.Automatic.Any(rule => rule?.Graph is null) ||
            body.RemoveManual.Concat(body.RemoveAutomatic).Any(id => !WorkflowGraphRules.Identifier(id)))
            throw new QueueException("InvalidRuleWorkflows");
        var saved = runtime.Write(body.CommandId, caller.Id.ToString("D"), "RequestWorkflowsChanged", state =>
        {
            _ = identity.Caller(User, administrator: true);
            if (state.RuleWorkflows is null) throw new QueueException("RuleMigrationPending");
            if (state.RuleWorkflows.Revision != body.Revision) throw new QueueException("RevisionChanged");
            var manualIds = body.Manual.Select(rule => rule.Id).Concat(body.RemoveManual).ToHashSet(StringComparer.Ordinal);
            var automaticIds = body.Automatic.Select(rule => rule.RuleId).Concat(body.RemoveAutomatic).ToHashSet(StringComparer.Ordinal);
            var configuration = new RuleWorkflows(checked(body.Revision + 1),
                state.RuleWorkflows.Manual.Where(rule => !manualIds.Contains(rule.Id)).Concat(body.Manual).ToArray(),
                state.RuleWorkflows.Automatic.Where(rule => !automaticIds.Contains(rule.RuleId)).Concat(body.Automatic).ToArray())
                .RetainPublishedReferences(state.RuleWorkflows, state.RequestWorkflows);
            configuration.Validate(state.RequestWorkflows);
            var active = body.Manual.Where(rule => rule.Enabled && rule.Authority != ProposalAuthority.Denied).Select(rule => rule.Graph!)
                .Concat(body.Automatic.Where(rule => rule.Enabled).Select(rule => rule.Graph!)).ToArray();
            foreach (var graph in active) WorkflowFactCatalog.ValidateFields(graph);
            ValidatePresentation(state.Presentation.Settings, active);
            var oldSize = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state).Length;
            state.RuleWorkflows = configuration;
            if (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state).Length > Math.Max(oldSize, 3 * 1024 * 1024))
                throw new QueueException("RuleWorkflowStorageLimit");
            return configuration.WithGraphs(state.RequestWorkflows);
        });
        return Ok(new { configuration = saved });
    }

    private void ValidatePresentation(MediaPresentationSettings settings, IEnumerable<WorkflowGraph> graphs)
    {
        foreach (var node in graphs.SelectMany(graph => graph.Nodes))
        {
            if (node.CollectionId is { } id && presentation?.CollectionExists(id) != true)
                throw new QueueException("CollectionUnavailable");
            if (node.ActionKind == WorkflowActionKind.UpdateArtwork && !settings.MatchesArtwork(node.PresetId, node.ArtworkInputs))
                throw new QueueException("ArtworkInputsChanged");
            if (node.ActionKind is WorkflowActionKind.AddToCollection or WorkflowActionKind.RemoveFromCollection &&
                node.PresetId is not null && !settings.MatchesCollection(node.PresetId))
                throw new QueueException("CollectionUnavailable");
        }
    }

    [HttpPost("collections")]
    public async Task<IActionResult> CreateCollection(CreateWorkflowCollection body, CancellationToken ct)
    {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        if (presentation is null) throw new QueueException("CollectionUnavailable");
        return Ok(await presentation.CreateCollectionAsync(body.Name,
            () => { _ = identity.Caller(User, administrator: true); }, ct));
    }

    [HttpGet("collections")]
    public IActionResult FindCollections([FromQuery] string? search = null, [FromQuery] int skip = 0)
    {
        _ = identity.Caller(User, administrator: true);
        if (presentation is null) throw new QueueException("CollectionUnavailable");
        if (search is { Length: > 100 } || skip is < 0 or > 10000) throw new QueueException("InvalidRequest");
        var results = presentation.CollectionChoices(search, skip, 50);
        return Ok(new { items = results.Items, more = results.Truncated });
    }

    [HttpPost("import")]
    public IActionResult Import(ImportWorkflow body)
    {
        _ = identity.Caller(User, administrator: true); LiveIdentity.RequireSameOrigin(Request);
        return Ok(new { handler = WorkflowDocuments.Import(body.Document, Guid.NewGuid().ToString("N")), persisted = false, enabled = false });
    }

    [HttpPost("import-handlers")]
    public IActionResult ImportHandlers(ImportWorkflow body)
    {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        var document = WorkflowDocuments.Decode<HandlerDocument>(WorkflowDocuments.Read(body.Document));
        if (document is not { Version: 1, Format: "deletion-requests-handlers", Handlers.Length: > 0 } ||
            document.Handlers.Any(handler => handler is null)) throw new QueueException("InvalidWorkflowDocument");
        var handlers = document.Handlers.Select(handler => handler with { Enabled = false }).ToArray();
        WorkflowDocuments.ValidateHandlers(handlers);
        return Ok(new { handlers = handlers.Select(handler => handler with { Id = Guid.NewGuid().ToString("N") }) });
    }

    [HttpPost("import-entries")]
    public IActionResult ImportEntries(ImportWorkflow body)
    {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        var document = WorkflowDocuments.Decode<EntryDocument>(WorkflowDocuments.Read(body.Document));
        if (document is not { Version: 1, Format: "deletion-requests-manual", EntryPoints.Length: > 0 and <= 100 } ||
            document.EntryPoints.Any(entry => entry is null || !WorkflowGraphRules.Identifier(entry.HandlerId) ||
                entry.Kind == EntryPointKind.Property && entry.Property is not ("administrator" or "non-administrator")))
            throw new QueueException("InvalidWorkflowDocument");
        // Drafts can refer to a handler being edited alongside them. The combined
        // configuration must still resolve every reference at Save.
        var references = document.EntryPoints.Select(entry => entry.HandlerId).Distinct()
            .Select(id => new RequestHandler(id, id, false, WorkflowPresets.EmptyHandler())).ToArray();
        WorkflowGraphRules.Validate(new() { Handlers = references, EntryPoints = document.EntryPoints });
        return Ok(new { entryPoints = document.EntryPoints.Select(entry => entry with { Id = Guid.NewGuid().ToString("N"), Enabled = false }) });
    }

    [HttpPost("import-blocks")]
    public IActionResult ImportBlocks(ImportWorkflow body)
    {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        var graph = WorkflowDocuments.Decode<WorkflowGraph>(WorkflowDocuments.Read(body.Document));
        WorkflowGraphRules.Validate(graph, executable: false);
        WorkflowFactCatalog.ValidateFields(graph);
        if (graph.Nodes.Any(node => node.Kind == WorkflowNodeKind.Unsupported)) throw new QueueException("UnresolvedWorkflowBlock");
        return Ok(graph);
    }

    [HttpPost("export")]
    public IActionResult Export(ExportWorkflow body)
    {
        _ = identity.Caller(User, administrator: true); LiveIdentity.RequireSameOrigin(Request);
        if (body.Handler is null) throw new QueueException("InvalidWorkflowDocument");
        return Ok(WorkflowDocuments.Export(body.Handler, body.External));
    }

    [HttpPost("preview")]
    public IActionResult Preview(PreviewWorkflow body)
    {
        var caller = identity.Caller(User, administrator: true); LiveIdentity.RequireSameOrigin(Request);
        WorkflowGraphRules.Validate(body.Graph);
        WorkflowFactCatalog.ValidateFields(body.Graph);
        var state = runtime.Read(); var now = clock.GetUtcNow();
        Proposal? proposal = null;
        if (body.ProposalId is { } id)
        {
            proposal = QueueRules.Find(state, id);
            if (!targets.Accessible(caller.Id, proposal)) throw new QueueException("TargetUnavailable");
        }
        var context = proposal is not null && workflows is not null ? workflows.Context(state, proposal, preview: true, body.Graph) :
            new WorkflowContext(proposal?.Id ?? Guid.NewGuid(), proposal?.Target.Fingerprint ?? "preview-no-target", now)
            { Preview = true, Facts = Facts(state, proposal, caller, now) };
        if (!context.ActiveAndUnclaimed) throw new QueueException("WorkflowNotMutable");
        var result = WorkflowEvaluator.Evaluate(body.Graph, proposal?.Workflow?.Runtime ?? new(), context);
        var report = new { previewOnly = true, noEffects = true, simulation = proposal is null, evaluatedAt = now,
            evidenceAt = proposal?.LastCheckedAt, outcome = result.Outcome, presentationActions = result.PresentationActions, facts = context.Facts, trace = result.Trace };
        return Ok(new { report, yaml = WorkflowDocuments.Yaml(report) });
    }

    private Dictionary<string, WorkflowValue> Facts(QueueState state, Proposal? proposal, Account caller, DateTimeOffset now)
    {
        var owner = proposal is null ? caller : identity.Account(proposal.OwnerId);
        var facts = new Dictionary<string, WorkflowValue>
        {
            ["request.creator"] = WorkflowValue.UserList(owner.Enabled ? [owner.Id] : []),
            ["request.requester"] = WorkflowValue.UserList([]) with { UnknownIdentity = true, UnavailableReason = "No verified requester in this preview" },
            ["request.creatorIsAdministrator"] = WorkflowValue.Bool(owner.Enabled && owner.Administrator),
            ["server.now"] = new(WorkflowValueKind.Date) { Date = now },
            ["approval.satisfied"] = RequestWorkflowService.ApprovalSignal(state, proposal, identity, targets)
        };
        if (proposal is null) return facts;
        facts["request.createdAt"] = new(WorkflowValueKind.Date) { Date = proposal.CreatedAt };
        facts["media.title"] = new(WorkflowValueKind.Text) { Text = proposal.Target.Title };
        facts["media.kind"] = new(WorkflowValueKind.Text) { Text = proposal.Target.Kind.ToString() };
        // These are explicitly timestamped cached observations, not a fresh provider
        // scan or evidence for execution. Old/incomplete evidence remains unavailable.
        if (proposal.LastCheckedAt < now.AddMinutes(-2) || proposal.LastCheckedAt is null || proposal.LastCheckEvidence is not { CompleteActivityScan: true, NativeHistoryVerified: true }) return facts;
        var viewers = state.Activity.Where(a => a.Key == proposal.Target.ActivityKey && (a.Sessions.Count > 0 || a.At >= now.AddDays(-QueueRules.ActivityDays(state, a.UserId))))
            .Where(a => identity.Account(a.UserId).Enabled && targets.Accessible(a.UserId, proposal.Target)).ToArray();
        facts["request.requiredUsers"] = WorkflowValue.UserList(viewers.Select(v => v.UserId));
        facts["activity.inactive"] = WorkflowValue.Bool(viewers.Length == 0);
        facts["activity.playbackClear"] = WorkflowValue.Bool(viewers.All(v => v.Sessions.Count == 0));
        facts["consent.satisfied"] = WorkflowValue.Bool(viewers.All(v => proposal.Consents.TryGetValue(v.UserId, out var consent) && consent.Answer == Answer.Yes && consent.Snapshot == QueueRules.Snapshot(state, proposal.Target, v.UserId)));
        return facts;
    }
}
