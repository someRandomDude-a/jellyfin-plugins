using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DeletionQueue.Api;

public sealed record SaveWorkflows(Guid CommandId, WorkflowConfiguration Configuration, bool ConfirmChanges);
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
        var configuration = state.RequestWorkflows ?? WorkflowPresets.FromPolicy(state.Policy);
        WorkflowGraphRules.Validate(configuration);
        var templates = Enum.GetValues<WorkflowNodeKind>().Select(kind =>
        {
            var node = new WorkflowNode("template", kind);
            return new { kind, inputs = WorkflowGraphRules.Inputs(node), outputs = WorkflowGraphRules.Outputs(node) };
        });
        var collections = presentation?.CollectionChoices();
        return Ok(new
        {
            configuration, starterGraph = WorkflowPresets.EmptyHandler(), facts = WorkflowFactCatalog.Fields, templates,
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

    [HttpPut]
    public IActionResult Save(SaveWorkflows body)
    {
        var caller = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        if (body is null || !body.ConfirmChanges || body.CommandId == Guid.Empty) throw new QueueException("WorkflowConfirmationRequired");
        WorkflowGraphRules.Validate(body.Configuration);
        WorkflowGraphRules.ValidateUniquePriorities(body.Configuration);
        foreach (var handler in body.Configuration.Handlers) WorkflowFactCatalog.ValidateFields(handler.Graph);
        var saved = runtime.Write(body.CommandId, caller.Id.ToString("D"), "RequestWorkflowsChanged", state =>
        {
            _ = identity.Caller(User, administrator: true);
            if ((state.RequestWorkflows?.Revision ?? 0) != body.Configuration.Revision) throw new QueueException("RevisionChanged");
            foreach (var id in body.Configuration.Handlers.Where(h => h.Enabled).SelectMany(h => h.Graph.Nodes)
                         .Where(n => n.CollectionId is not null).Select(n => n.CollectionId!.Value).Distinct())
                if (presentation?.CollectionExists(id) != true) throw new QueueException("CollectionUnavailable");
            var settings = state.Presentation.Settings;
            foreach (var node in body.Configuration.Handlers.Where(h => h.Enabled).SelectMany(h => h.Graph.Nodes))
            {
                if (node.ActionKind == WorkflowActionKind.UpdateArtwork && !settings.MatchesArtwork(node.PresetId, node.ArtworkInputs))
                    throw new QueueException("ArtworkInputsChanged");
                if (node.ActionKind is WorkflowActionKind.AddToCollection or WorkflowActionKind.RemoveFromCollection &&
                    node.PresetId is not null && !settings.MatchesCollection(node.PresetId))
                    throw new QueueException("CollectionUnavailable");
            }
            if (settings.HandlerArtwork is { } profiles) {
                var retained = profiles.Where(profile => body.Configuration.Handlers.Any(h => h.Id == profile.Key)).ToDictionary();
                if (retained.Count != profiles.Count)
                    state.Presentation.UpdateSettings(settings with { Revision = checked(settings.Revision + 1), HandlerArtwork = retained.Count == 0 ? null : retained });
            }
            body.Configuration.Revision = checked(body.Configuration.Revision + 1);
            state.RequestWorkflows = body.Configuration;
            return state.RequestWorkflows;
        });
        return Ok(new { configuration = saved, executionIntegrated = QueueRuntime.DirectArrExecutionIntegrated, requestStateIntegrated = workflows is not null });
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
