using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeletionQueue.Core.Workflows;

public static class WorkflowGraphRules
{
    public const int MaximumNodes = 128;
    public const int MaximumWires = 512;
    public const int MaximumRecipients = 1000;

    public static void Validate(WorkflowGraph graph, bool executable = true)
    {
        if (graph is null || graph.Version != 1 || graph.Nodes is not { Length: > 0 and <= MaximumNodes } ||
            graph.Wires is null || graph.Wires.Length > MaximumWires || graph.Nodes.Any(n => n is null || !Identifier(n.Id)) ||
            graph.Nodes.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != graph.Nodes.Length ||
            graph.Nodes.Count(n => n.ActionKind == WorkflowActionKind.UpdateArtwork) > 16)
            throw new QueueException("InvalidWorkflowGraph");
        var nodes = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            if (!Enum.IsDefined(node.Kind) || !Enum.IsDefined(node.Mode) || !Enum.IsDefined(node.NoticeKind) || !Enum.IsDefined(node.FactType) || !Enum.IsDefined(node.InputType) ||
                node.Name is null || node.Name.Length > 100 || node.Description is null || node.Description.Length > 1000 ||
                !float.IsFinite(node.X) || !float.IsFinite(node.Y) || Math.Abs(node.X) > 10000 || Math.Abs(node.Y) > 10000 ||
                node.Users is null || node.Users.Length > MaximumRecipients || node.Users.Contains(Guid.Empty) ||
                node.Users.Distinct().Count() != node.Users.Length || !double.IsFinite(node.Number) ||
                node.DelaySeconds is < 0 or > 31536000 || node.Text is null || node.Text.Length > 2000 ||
                node.Field?.Length > 100 || node.UnsupportedPayload?.Length > 16000 ||
                node.Operator is not ("equals" or "not-equals" or "greater" or "less" or "before" or "after" or "contains" or "contains-all" or "empty" or "not-empty" or "older-days" or "newer-days" or "is-unknown"))
                throw new QueueException("InvalidWorkflowNode");
            if (executable && node.Kind == WorkflowNodeKind.Unsupported) throw new QueueException("UnresolvedWorkflowBlock");
            if (node.Kind == WorkflowNodeKind.Action
                ? node.ActionKind is not { } action || !Enum.IsDefined(action) || node.CollectionId == Guid.Empty ||
                  (action is WorkflowActionKind.AddToCollection or WorkflowActionKind.RemoveFromCollection
                      ? executable && (node.CollectionId is null) == (node.PresetId is null) || node.CollectionId is not null && node.PresetId is not null
                      : node.CollectionId is not null)
                : node.ActionKind is not null || node.CollectionId is not null)
                throw new QueueException("InvalidWorkflowAction");
            if (node is { Kind: WorkflowNodeKind.Action, ActionKind: WorkflowActionKind.UpdateArtwork })
            {
                if (executable && node.PresetId is null || node.PresetId is not null && !Identifier(node.PresetId))
                    throw new QueueException("InvalidArtworkPreset");
                ArtworkInput.Validate(node.ArtworkInputs ?? []);
            }
            else if (node.ArtworkInputs is not null || node.PresetId is not null &&
                (node.Kind != WorkflowNodeKind.Action || node.ActionKind is not (WorkflowActionKind.AddToCollection or WorkflowActionKind.RemoveFromCollection) || !Identifier(node.PresetId)))
                throw new QueueException("InvalidWorkflowAction");
            if (node.Kind == WorkflowNodeKind.Fact && string.IsNullOrWhiteSpace(node.Field)) throw new QueueException("InvalidWorkflowNode");
            if (node.Kind == WorkflowNodeKind.Literal && (node.FactType is not (WorkflowValueKind.Boolean or WorkflowValueKind.Number or WorkflowValueKind.Date or WorkflowValueKind.Text) || node.FactType == WorkflowValueKind.Date && node.Date is null))
                throw new QueueException("InvalidWorkflowLiteral");
            if (node.Kind == WorkflowNodeKind.Decoder && (node.Operator != "equals" || node.Number < 0 || node.Number > int.MaxValue || Math.Truncate(node.Number) != node.Number))
                throw new QueueException("InvalidWorkflowDecoder");
            if (node.Kind == WorkflowNodeKind.Condition && (!WorkflowConditions.Operators(node.InputType).Contains(node.Operator) ||
                WorkflowConditions.IsMediaLastPlayed(node) && (node.InputType != WorkflowValueKind.UserDates || node.CompareWithInput) ||
                node.Operator == "is-unknown" && node.CompareWithInput ||
                node.Operator is "older-days" or "newer-days" && node.Number is < 0 or > 36500)) throw new QueueException("InvalidWorkflowCondition");
            if (node.Kind == WorkflowNodeKind.Notification && node.NoticeKind == WorkflowNoticeKind.Consent &&
                (node.ConsentBlockId is null || !nodes.TryGetValue(node.ConsentBlockId, out var consent) || consent.Kind != WorkflowNodeKind.Consent))
                throw new QueueException("InvalidConsentBlockReference");
        }
        if (graph.Wires.Any(w => w is null) || graph.Wires.Distinct().Count() != graph.Wires.Length) throw new QueueException("InvalidWorkflowWire");
        foreach (var wire in graph.Wires)
        {
            if (!nodes.TryGetValue(wire.From, out var source) || !nodes.TryGetValue(wire.To, out var destination) ||
                !Outputs(source).TryGetValue(wire.Output, out var sourceType) || !Inputs(destination).TryGetValue(wire.Input, out var destinationType) ||
                sourceType != destinationType)
                throw new QueueException("InvalidWorkflowWire");
        }
        foreach (var node in graph.Nodes)
        {
            var inputs = graph.Wires.Where(w => w.To == node.Id).ToArray();
            if (node.ActionKind == WorkflowActionKind.UpdateArtwork && inputs.GroupBy(w => w.Input).Any(group => group.Count() > 1))
                throw new QueueException("InvalidWorkflowWire");
            if (executable && RequiredInputs(node).Any(port => !inputs.Any(w => w.Input == port))) throw new QueueException("IncompleteWorkflowBlock");
            if (executable && node.Kind is (WorkflowNodeKind.And or WorkflowNodeKind.Xor) && inputs.Count(w => w.Input == "in") < 2) throw new QueueException("IncompleteWorkflowBlock");
        }
        // Consent/notification trigger edges only create persisted intents AFTER reading
        // outputs. These edges form event feedback, never recursive current-run evaluation.
        var visiting = new HashSet<string>();
        var complete = new HashSet<string>();
        void Visit(string id)
        {
            if (complete.Contains(id)) return;
            if (!visiting.Add(id)) throw new QueueException("ImmediateWorkflowLoop");
            foreach (var wire in graph.Wires.Where(w => w.To == id && !DeferredInput(nodes[id], w.Input))) Visit(wire.From);
            visiting.Remove(id); complete.Add(id);
        }
        foreach (var node in graph.Nodes) Visit(node.Id);
    }

    public static bool Identifier(string? id) => id is { Length: > 0 and <= 100 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    public static bool DeferredInput(WorkflowNode node, string port) =>
        port == "request" && node.Kind is WorkflowNodeKind.Consent or WorkflowNodeKind.Notification;

    public static Dictionary<string, WorkflowValueKind> Inputs(WorkflowNode node) => node.Kind switch
    {
        WorkflowNodeKind.Action when node.ActionKind == WorkflowActionKind.UpdateArtwork => ArtworkPorts(node),
        WorkflowNodeKind.And or WorkflowNodeKind.Or or WorkflowNodeKind.Xor or WorkflowNodeKind.Not or WorkflowNodeKind.Delay or
         WorkflowNodeKind.Remove or WorkflowNodeKind.Cancel or WorkflowNodeKind.Wait or WorkflowNodeKind.Action => new() { ["in"] = WorkflowValueKind.Boolean },
        WorkflowNodeKind.Consent or WorkflowNodeKind.Notification => new() { ["users"] = WorkflowValueKind.Users, ["request"] = WorkflowValueKind.Boolean },
        WorkflowNodeKind.Decoder => new() { ["values"] = WorkflowValueKind.UserNumbers },
        WorkflowNodeKind.Condition when WorkflowConditions.IsMediaLastPlayed(node) => new() { ["users"] = WorkflowValueKind.Users },
        WorkflowNodeKind.Condition => node.CompareWithInput
            ? new() { ["values"] = node.InputType, ["reference"] = node.Operator is "older-days" or "newer-days" ? WorkflowValueKind.Number : node.InputType }
            : new() { ["values"] = node.InputType },
        _ => []
    };

    private static Dictionary<string, WorkflowValueKind> ArtworkPorts(WorkflowNode node)
    {
        var ports = new Dictionary<string, WorkflowValueKind> { ["in"] = WorkflowValueKind.Boolean };
        foreach (var input in node.ArtworkInputs ?? []) ports.Add("value-" + input.Name, input.Type);
        return ports;
    }

    public static Dictionary<string, WorkflowValueKind> Outputs(WorkflowNode node) => node.Kind switch
    {
        WorkflowNodeKind.Users => new() { ["users"] = WorkflowValueKind.Users },
        WorkflowNodeKind.Fact or WorkflowNodeKind.Literal => new() { ["value"] = node.FactType },
        WorkflowNodeKind.Consent => new()
        {
            ["requested"] = WorkflowValueKind.Boolean, ["requestedUsers"] = WorkflowValueKind.Users,
            ["pendingUsers"] = WorkflowValueKind.Users, ["allowedUsers"] = WorkflowValueKind.Users,
            ["keptUsers"] = WorkflowValueKind.Users, ["seenUsers"] = WorkflowValueKind.Users,
            ["unseenUsers"] = WorkflowValueKind.Users, ["seen"] = WorkflowValueKind.UserBooleans,
            ["seenAt"] = WorkflowValueKind.UserDates, ["count"] = WorkflowValueKind.UserNumbers
        },
        WorkflowNodeKind.Decoder or WorkflowNodeKind.Condition => new()
        {
            ["out"] = WorkflowValueKind.Boolean, ["users"] = WorkflowValueKind.Users,
            ["unmatchedUsers"] = WorkflowValueKind.Users, ["values"] = WorkflowValueKind.UserBooleans
        },
        WorkflowNodeKind.Delay => new() { ["out"] = WorkflowValueKind.Boolean, ["elapsed"] = WorkflowValueKind.Number, ["remaining"] = WorkflowValueKind.Number },
        WorkflowNodeKind.Notification => new() { ["sent"] = WorkflowValueKind.Boolean },
        _ => new() { ["out"] = WorkflowValueKind.Boolean }
    };

    private static string[] RequiredInputs(WorkflowNode node) => node.Kind switch
    {
        WorkflowNodeKind.Consent or WorkflowNodeKind.Notification => ["users", "request"],
        WorkflowNodeKind.Decoder => ["values"],
        WorkflowNodeKind.Condition when WorkflowConditions.IsMediaLastPlayed(node) => ["users"],
        WorkflowNodeKind.Condition => node.CompareWithInput ? ["values", "reference"] : ["values"],
        WorkflowNodeKind.And or WorkflowNodeKind.Or or WorkflowNodeKind.Xor or WorkflowNodeKind.Not or WorkflowNodeKind.Delay or
         WorkflowNodeKind.Remove or WorkflowNodeKind.Cancel or WorkflowNodeKind.Wait or WorkflowNodeKind.Action => ["in"],
        _ => []
    };

    public static string ExecutionFingerprint(WorkflowGraph graph)
    {
        Validate(graph, executable: false);
        var semantic = new
        {
            graph.Version,
            nodes = graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => n with { Name = "", Description = "", X = 0, Y = 0, Users = n.Users.Order().ToArray() }),
            wires = graph.Wires.OrderBy(w => w.From, StringComparer.Ordinal).ThenBy(w => w.Output, StringComparer.Ordinal).ThenBy(w => w.To, StringComparer.Ordinal).ThenBy(w => w.Input, StringComparer.Ordinal)
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(semantic)));
    }

    public static ManualEntryPoint? SelectEntryPoint(WorkflowConfiguration configuration, Account user, IReadOnlySet<string> nativeProperties)
    {
        if (!user.Enabled) return null;
        Validate(configuration);
        var selected = configuration.EntryPoints.Where(e => e.Enabled)
            .Where(e => e.Kind switch
            {
                EntryPointKind.Default => true,
                EntryPointKind.Users => e.Users.Contains(user.Id),
                EntryPointKind.Property => e.Property switch
                {
                    "administrator" => user.Administrator,
                    "non-administrator" => !user.Administrator,
                    _ => nativeProperties.Contains(e.Property!)
                },
                _ => false
            })
            .OrderByDescending(e => e.Kind).ThenByDescending(e => e.Priority).ThenBy(e => e.Id, StringComparer.Ordinal).FirstOrDefault();
        return selected is not null && configuration.Handlers.Any(h => h.Id == selected.HandlerId && h.Enabled) ? selected : null;
    }

    public static string ConsentScopeFingerprint(WorkflowGraph graph, string blockId)
    {
        Validate(graph);
        var block = graph.Nodes.SingleOrDefault(n => n.Id == blockId && n.Kind == WorkflowNodeKind.Consent) ?? throw new QueueException("InvalidConsentBlockReference");
        var included = new HashSet<string>(StringComparer.Ordinal) { block.Id };
        void Visit(string id)
        {
            foreach (var wire in graph.Wires.Where(w => w.To == id && (id != block.Id || w.Input == "users") && !DeferredInput(graph.Nodes.Single(n => n.Id == id), w.Input)))
                if (included.Add(wire.From)) Visit(wire.From);
        }
        Visit(block.Id);
        var scope = new
        {
            graph.Version,
            nodes = graph.Nodes.Where(n => included.Contains(n.Id)).OrderBy(n => n.Id, StringComparer.Ordinal)
                .Select(n => n with { Name = "", Description = "", X = 0, Y = 0, Users = n.Users.Order().ToArray() }),
            wires = graph.Wires.Where(w => included.Contains(w.From) && included.Contains(w.To) && (w.To != block.Id || w.Input == "users") && !DeferredInput(graph.Nodes.Single(n => n.Id == w.To), w.Input))
                .OrderBy(w => w.From, StringComparer.Ordinal).ThenBy(w => w.Output, StringComparer.Ordinal).ThenBy(w => w.To, StringComparer.Ordinal).ThenBy(w => w.Input, StringComparer.Ordinal)
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope)));
    }

    public static void Validate(WorkflowConfiguration configuration)
    {
        if (configuration is null || configuration.Version != 1 || configuration.Revision < 0 ||
            configuration.Handlers is null || configuration.EntryPoints is null || configuration.Handlers.Length > 50 || configuration.EntryPoints.Length > 100 ||
            configuration.Handlers.Any(h => h is null || !Identifier(h.Id) || h.Name is not { Length: > 0 and <= 100 } ||
                 h.Description?.Length > 1000 || h.ManualPriority is < -1000000 or > 1000000 || h.AutomaticPriority is < -1000000 or > 1000000) ||
            configuration.Handlers.Select(h => h.Id).Distinct().Count() != configuration.Handlers.Length ||
            configuration.EntryPoints.Any(e => e is null || !Identifier(e.Id) || !Enum.IsDefined(e.Kind) || !Enum.IsDefined(e.Authority) || e.Users is null ||
                e.Users.Length > MaximumRecipients || e.Users.Contains(Guid.Empty) || e.Property?.Length > 100 ||
                e.Name?.Length > 100 || e.Description?.Length > 1000 || e.Priority is < -1000000 or > 1000000 ||
                e.Kind == EntryPointKind.Property && string.IsNullOrWhiteSpace(e.Property) ||
                !configuration.Handlers.Any(h => h.Id == e.HandlerId)) ||
            configuration.EntryPoints.Select(e => e.Id).Distinct().Count() != configuration.EntryPoints.Length)
            throw new QueueException("InvalidWorkflowConfiguration");
        foreach (var handler in configuration.Handlers) Validate(handler.Graph, handler.Enabled);
    }

    public static void ValidateUniquePriorities(WorkflowConfiguration configuration)
    {
        if (configuration.EntryPoints.Select(e => e.Priority).Distinct().Count() != configuration.EntryPoints.Length ||
            configuration.Handlers.SelectMany(h => new[] { h.ManualPriority, h.AutomaticPriority }).Distinct().Count() != configuration.Handlers.Length * 2)
            throw new QueueException("DuplicateWorkflowPriority");
    }

    internal static Guid NotificationId(Guid request, string node, Guid user, string noticeNamespace = "")
    {
        var input = $"deletion-requests-notice-v1\n{request:D}\n{node}\n{user:D}";
        if (noticeNamespace.Length > 0) input += "\nhandler:" + noticeNamespace;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return new Guid(bytes.AsSpan(0, 16));
    }
}
