namespace DeletionQueue.Core.Workflows;

public static class WorkflowPresets
{
    public const string DefaultHandlerId = "default";
    public static WorkflowConfiguration FromPolicy(Policy policy)
    {
        var nodes = new WorkflowNode[]
        {
            new("inactive", WorkflowNodeKind.Fact) { Name = "All viewers inactive", Field = "activity.inactive", X = 20, Y = 20 },
            new("consent", WorkflowNodeKind.Fact) { Name = "Current viewer consent", Field = "consent.satisfied", X = 20, Y = 200 },
            new("eligibility", WorkflowNodeKind.Or) { Name = "Inactive OR consent", X = 320, Y = 100 },
            new("playback", WorkflowNodeKind.Fact) { Name = "No active playback", Field = "activity.playbackClear", X = 320, Y = 300 },
            new("approval", WorkflowNodeKind.Fact)
            { Name = "Administrator approved", Field = "approval.satisfied", X = 320, Y = 480 },
            new("checks", WorkflowNodeKind.And) { Name = "Configured checks", X = 620, Y = 160 },
            new("delay", WorkflowNodeKind.Delay) { Name = "Safety delay", DelaySeconds = checked(policy.DelayHours * 3600), X = 920, Y = 160 },
            new("remove", WorkflowNodeKind.Action) { Name = "Remove", ActionKind = WorkflowActionKind.RemoveMedia, X = 1220, Y = 160 }
        };
        WorkflowWire[] wires =
        [
            new("inactive", "value", "eligibility", "in"), new("consent", "value", "eligibility", "in"),
            new("eligibility", "out", "checks", "in"), new("playback", "value", "checks", "in"),
            .. (policy.RequireAdministratorApproval ? new WorkflowWire[] { new("approval", "value", "checks", "in") } : []),
            new("checks", "out", "delay", "in"), new("delay", "out", "remove", "in")
        ];
        return new()
        {
            Handlers = [new(DefaultHandlerId, "Default manual handler", true, new(1, nodes, wires))],
            EntryPoints = [new("default", DefaultHandlerId, EntryPointKind.Default, 0) { Authority = policy.DefaultAuthority },
                .. policy.Accounts.GroupBy(pair => pair.Value).OrderBy(group => group.Key).Select((group, index) =>
                    new ManualEntryPoint("account-permission-" + group.Key, DefaultHandlerId, EntryPointKind.Users, index + 1)
                    {
                        Name = group.Key switch
                        {
                            ProposalAuthority.Denied => "Denied accounts",
                            ProposalAuthority.OwnRequests => "Own requests only",
                            _ => "Any accessible media"
                        },
                        Users = group.Select(pair => pair.Key).Order().ToArray(),
                        Authority = group.Key
                    })]
        };
    }

    public static WorkflowGraph EmptyHandler() => new(1,
        [new("start", WorkflowNodeKind.Start) { Name = "Entry", X = 20, Y = 20 }, new("wait", WorkflowNodeKind.Wait) { Name = "Wait", X = 340, Y = 20 }],
        [new("start", "out", "wait", "in")]);
}

public sealed record WorkflowFactDefinition(string Id, string Label, WorkflowValueKind Type, string AbsentDefault, string FailureDefault, string Source);

public static class WorkflowFactCatalog
{
    public static readonly WorkflowFactDefinition[] Fields =
    [
        new("request.creator", "Request creator", WorkflowValueKind.Users, "[] (no enabled creator)", "Unavailable", "Current native account"),
        new("request.requester", "Verified requester", WorkflowValueKind.Users, "Unknown", "Unknown", "Verified request linkage and current native visibility"),
        new("request.creatorIsAdministrator", "Creator is administrator", WorkflowValueKind.Boolean, "false", "Unavailable", "Current native account"),
        new("request.createdAt", "Request created at", WorkflowValueKind.Date, "—", "Unavailable", "Persisted request"),
        new("request.requiredUsers", "Current relevant viewers", WorkflowValueKind.Users, "[] (verified no viewers)", "Unavailable; not an empty list", "Verified native activity snapshot"),
        new("media.title", "Media title", WorkflowValueKind.Text, "—", "Unavailable", "Verified request target"),
        new("media.kind", "Media kind", WorkflowValueKind.Text, "—", "Unavailable", "Verified request target"),
        new("media.favoritedBy", "Favourited by", WorkflowValueKind.Users, "[] (no favourites)", "Unavailable", "Jellyfin favourites on the request target"),
        new("media.watchlistedBy", "On watchlist of", WorkflowValueKind.Users, "[] (no watchlists)", "Unavailable", "Jellyfin Enhanced watchlist on the request target"),
        new("media.anyEpisodeSeenBy", "At least one episode watched by", WorkflowValueKind.Users, "[] (no completed episodes)", "Unavailable", "Jellyfin playback in the requested series or season"),
        new("media.allEpisodesSeenBy", "All episodes watched by", WorkflowValueKind.Users, "[] (no complete viewers)", "Unavailable", "Jellyfin playback in the requested series or season"),
        new("activity.inactive", "All viewers inactive", WorkflowValueKind.Boolean, "true only after successful absent-history verification", "Unavailable", "Verified native activity snapshot"),
        new("activity.playbackClear", "No active playback", WorkflowValueKind.Boolean, "true only after complete live-session verification", "Unavailable", "Verified native activity snapshot"),
        new("consent.satisfied", "Current viewer consent", WorkflowValueKind.Boolean, "false when a required answer is missing", "Unavailable", "Snapshot-bound native answers"),
        new("approval.satisfied", "Administrator approved", WorkflowValueKind.Boolean, "false until approved", "Unavailable", "Snapshot-bound native approval"),
        new("server.now", "Evaluation time", WorkflowValueKind.Date, "—", "Unavailable", "Server clock")
    ];

    public static void ValidateFields(WorkflowGraph graph)
    {
        foreach (var node in graph.Nodes.Where(n => n.Kind == WorkflowNodeKind.Fact))
            if (!Fields.Any(f => f.Id == node.Field && f.Type == node.FactType)) throw new QueueException("UnsupportedWorkflowFact");
    }
}
