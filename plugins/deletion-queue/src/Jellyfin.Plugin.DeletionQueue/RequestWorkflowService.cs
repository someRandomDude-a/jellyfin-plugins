using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;

namespace Jellyfin.Plugin.DeletionQueue;

// Host adapter for current native identities and timestamped read-only observations.
// Evaluation/state/intents commit in the caller's authenticated request transaction.
// Claims re-evaluate these host-owned facts in the durable claim transaction.
public sealed class RequestWorkflowService(LiveIdentity identity, TargetResolver targets, TimeProvider clock, WorkflowPlaybackMetadata? playback = null)
{
    public static bool Mutable(Proposal proposal) => !proposal.Terminal && proposal.Claim is null && proposal.FilesDeletedAt is null &&
        proposal.Status is ProposalStatus.Blocked or ProposalStatus.Waiting or ProposalStatus.Ready;

    internal static WorkflowValue ApprovalSignal(QueueState state, Proposal? proposal, LiveIdentity identity, TargetResolver targets) =>
        WorkflowValue.Bool(proposal is not null && QueueRules.AdministratorApprovalCurrent(state, proposal) &&
            proposal.AdministratorApproval is { } approval && identity.Account(approval.UserId) is { Enabled: true, Administrator: true } &&
            targets.Accessible(approval.UserId, proposal.Target));

    public WorkflowContext Context(QueueState state, Proposal proposal, bool preview = false, WorkflowGraph? graph = null)
    {
        var now = clock.GetUtcNow(); var owner = identity.Account(proposal.OwnerId);
        var facts = new Dictionary<string, WorkflowValue>
        {
            ["request.creator"] = WorkflowValue.UserList(owner.Enabled ? [owner.Id] : []),
            ["request.requester"] = proposal.RequesterId is { } requester && identity.Account(requester).Enabled &&
                targets.Accessible(requester, proposal.Target)
                ? WorkflowValue.UserList([requester])
                : WorkflowValue.UserList([]) with { UnavailableReason = "No verified requester for this media" },
            ["request.creatorIsAdministrator"] = WorkflowValue.Bool(owner.Enabled && owner.Administrator),
            ["server.now"] = new(WorkflowValueKind.Date) { Date = now },
            ["request.createdAt"] = new(WorkflowValueKind.Date) { Date = proposal.CreatedAt },
            ["media.title"] = new(WorkflowValueKind.Text) { Text = proposal.Target.Title },
            ["media.kind"] = new(WorkflowValueKind.Text) { Text = proposal.Target.Kind.ToString() },
            ["approval.satisfied"] = ApprovalSignal(state, proposal, identity, targets)
        };
        var activity = state.Activity.Where(a => a.Key == proposal.Target.ActivityKey).ToArray();
        var playing = activity.Any(a => a.Sessions.Count > 0);
        if (playing) facts["activity.playbackClear"] = WorkflowValue.Bool(false);
        if (proposal.LastCheckedAt >= now.AddMinutes(-2) && proposal.LastCheckedAt <= now &&
            proposal.LastCheckEvidence is { CompleteActivityScan: true, NativeHistoryVerified: true })
        {
            // Loss of account access is not proof of inactivity or consent. Keep
            // every protective viewer, including disabled/hidden/missing accounts.
            var viewers = activity.Where(a => a.Sessions.Count > 0 || a.At >= now.AddDays(-QueueRules.ActivityDays(state, a.UserId))).ToArray();
            var eligibleViewers = viewers.Where(v => identity.Account(v.UserId).Enabled && targets.Accessible(v.UserId, proposal.Target)).Select(v => v.UserId).ToHashSet();
            facts["request.requiredUsers"] = WorkflowValue.UserList(viewers.Select(v => v.UserId)) with
            { UnavailableReason = eligibleViewers.Count == viewers.Length ? null : "Some protective viewers are unavailable; their protection is retained." };
            facts["activity.inactive"] = WorkflowValue.Bool(viewers.Length == 0);
            facts["activity.playbackClear"] = WorkflowValue.Bool(!playing);
            facts["consent.satisfied"] = WorkflowValue.Bool(viewers.All(v => eligibleViewers.Contains(v.UserId) && proposal.Consents.TryGetValue(v.UserId, out var answer) && answer.Answer == Answer.Yes && answer.Snapshot == QueueRules.Snapshot(state, proposal.Target, v.UserId)));
        }
        var activeGraph = graph ?? Handler(state, proposal)?.Graph;
        WorkflowNode[] activeNodes = activeGraph is null ? [] : preview ? activeGraph.Nodes.ToArray() : ConnectedNodes(activeGraph).ToArray();
        if (playback is not null)
            foreach (var (field, value) in playback.ReadUserLists(proposal.Target.JellyfinItemId,
                activeNodes.Where(n => n.Kind == WorkflowNodeKind.Fact && n.FactType == WorkflowValueKind.Users).Select(n => n.Field)))
                facts[field] = value;
        var eligible = activeNodes.Where(n => n.Kind == WorkflowNodeKind.Users).SelectMany(n => n.Users).Distinct()
            .Where(u => identity.Account(u).Enabled && targets.Accessible(u, proposal.Target)).ToHashSet();
        var context = new WorkflowContext(proposal.Id, proposal.Target.Fingerprint, now)
        { Preview = preview, Facts = facts, ActiveAndUnclaimed = Mutable(proposal), EligibleRecipients = eligible };
        if (playback is null || !activeNodes.Any(WorkflowConditions.IsMediaLastPlayed)) return context;
        var candidates = eligible.Concat(activeNodes.Where(n => n.Kind == WorkflowNodeKind.Fact && n.FactType == WorkflowValueKind.Users)
            .SelectMany(n => facts.GetValueOrDefault(n.Field ?? "")?.Users ?? []));
        return context with { MediaLastPlayed = playback.Read(proposal.Target.JellyfinItemId, candidates, now) };
    }

    public RequestHandler? Handler(QueueState state, Proposal proposal) => proposal.Workflow is { } binding &&
        RequestWorkflowRules.Resolve(state, binding.HandlerId, RequestContributions.Selection(state, proposal).Origin) is { Enabled: true } workflow
            ? workflow : null;

    internal bool DependsOnMetadata(QueueState state, Proposal proposal, MetadataChange change) =>
        Handler(state, proposal) is { } workflow && DependsOnMetadata(workflow.Graph, change);

    internal static bool DependsOnMetadata(WorkflowGraph graph, MetadataChange change) =>
        ConnectedNodes(graph).Any(node =>
            (change & MetadataChange.Playback) != 0 &&
                (WorkflowConditions.IsMediaLastPlayed(node) || node.Kind == WorkflowNodeKind.Fact &&
                    node.Field is "activity.playbackClear" or "activity.inactive" or "request.requiredUsers" or "consent.satisfied" or
                        "media.anyEpisodeSeenBy" or "media.allEpisodesSeenBy") ||
            (change & MetadataChange.UserRating) != 0 && node.Kind == WorkflowNodeKind.Fact &&
                node.Field is "media.favoritedBy" or "media.watchlistedBy" ||
            (change & MetadataChange.EpisodeStructure) != 0 &&
                (WorkflowConditions.IsMediaLastPlayed(node) || node.Kind == WorkflowNodeKind.Fact &&
                    node.Field is "media.anyEpisodeSeenBy" or "media.allEpisodesSeenBy"));

    private static IEnumerable<WorkflowNode> ConnectedNodes(WorkflowGraph graph)
    {
        var inputs = graph.Wires.ToLookup(wire => wire.To, wire => wire.From, StringComparer.Ordinal);
        var nodes = graph.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(graph.Nodes.Where(node => node.Kind is WorkflowNodeKind.Consent or WorkflowNodeKind.Notification or
            WorkflowNodeKind.Remove or WorkflowNodeKind.Cancel or WorkflowNodeKind.Wait or WorkflowNodeKind.Action).Select(node => node.Id));
        while (pending.TryPop(out var id))
        {
            if (!seen.Add(id) || !nodes.TryGetValue(id, out var node)) continue;
            yield return node;
            foreach (var input in inputs[id]) pending.Push(input);
        }
    }

    public void Evaluate(QueueState state, Proposal proposal)
    {
        if (proposal.Workflow is null || !Mutable(proposal)) return;
        if (RequestContributions.Select(state, proposal, clock.GetUtcNow()).Problem is not null) return;
        RequestWorkflowRules.Evaluate(state, proposal, Context(state, proposal));
    }

    public bool RecipientCurrent(QueueState state, Proposal proposal, WorkflowNotificationIntent intent)
    {
        if (!Mutable(proposal) || !identity.Account(intent.UserId).Enabled || !targets.Accessible(intent.UserId, proposal.Target)) return false;
        var selection = RequestContributions.Selection(state, proposal);
        if (selection.Problem is not null || selection.Origin is { } origin && origin.HandlerId != proposal.Workflow?.HandlerId) return false;
        var handler = Handler(state, proposal);
        var node = handler?.Graph.Nodes.SingleOrDefault(n => n.Id == intent.NodeId);
        if (node is null || node.Kind is not (WorkflowNodeKind.Consent or WorkflowNodeKind.Notification) ||
            intent.Kind != (node.Kind == WorkflowNodeKind.Consent ? WorkflowNoticeKind.Consent : node.NoticeKind) ||
            intent.ConsentBlockId != (node.Kind == WorkflowNodeKind.Consent ? node.Id : node.NoticeKind == WorkflowNoticeKind.Consent ? node.ConsentBlockId : null)) return false;
        var preview = WorkflowEvaluator.Evaluate(handler!.Graph, proposal.Workflow!.Runtime, Context(state, proposal, preview: true));
        // A pulse's downstream intent was atomically committed when its users
        // qualified. Requiring that transient signal to fire again would consume
        // the pulse without ever delivering its effect. Current native access is
        // still mandatory; pending effects require the same execution graph.
        if (preview.Outcome == WorkflowOutcome.Cancel) return false;
        if (intent.InboxCreatedAt is null || intent.Kind == WorkflowNoticeKind.Information)
            return intent.ExecutionFingerprint == WorkflowGraphRules.ExecutionFingerprint(handler.Graph);
        // Adding an unrelated reminder must not revoke Allow/Keep on the original
        // notice. A changed consent/user-selection scope, however, is not equivalent.
        return intent.ConsentScopeFingerprint == WorkflowGraphRules.ConsentScopeFingerprint(handler.Graph, intent.ConsentBlockId!);
    }
}
