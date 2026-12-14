using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeletionQueue.Core.Workflows;

public sealed record ManualRule(string Id, string Name, bool Enabled, EntryPointKind Kind, int Priority,
    ProposalAuthority Authority, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkflowGraph? Graph)
{
    public string? Description { get; init; }
    public Guid[] Users { get; init; } = [];
    public string? Property { get; init; }
    public int RequestPriority { get; init; } = 100;
    public string? PublishedWorkflowId { get; init; }
}

public sealed record AutomaticRuleWorkflow(string RuleId, bool Enabled, int Priority,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkflowGraph? Graph)
{
    public string? PublishedWorkflowId { get; init; }
}

public sealed record RuleWorkflows(long Revision, ManualRule[] Manual, AutomaticRuleWorkflow[] Automatic)
{
    public int Version { get; init; } = 1;

    public static string BindingId(RequestContributionKind kind, string ruleId) =>
        (kind == RequestContributionKind.Manual ? "manual-" : "automatic-") +
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ruleId)));

    internal RequestHandler? Resolve(RequestContribution origin, WorkflowConfiguration? published)
    {
        if (origin.Kind == RequestContributionKind.Manual)
        {
            var rule = Manual.SingleOrDefault(rule => rule.Id == origin.EntryPointId);
            if (rule is null || !OwnsBinding(origin, rule.Id, rule.PublishedWorkflowId)) return null;
            return new(origin.HandlerId, rule.Name, rule.Enabled && rule.Authority != ProposalAuthority.Denied,
                ResolveGraph(rule.Graph, rule.PublishedWorkflowId, published)) { ManualPriority = rule.RequestPriority };
        }
        var automatic = Automatic.SingleOrDefault(rule => rule.RuleId == origin.RuleId);
        if (automatic is null || !OwnsBinding(origin, automatic.RuleId, automatic.PublishedWorkflowId)) return null;
        var name = published?.Handlers.SingleOrDefault(handler => handler.Id == automatic.PublishedWorkflowId)?.Name ?? "Automatic rule";
        return new(origin.HandlerId, name, automatic.Enabled, ResolveGraph(automatic.Graph, automatic.PublishedWorkflowId, published))
            { AutomaticPriority = automatic.Priority };
    }

    private static bool OwnsBinding(RequestContribution origin, string ruleId, string? publishedId) =>
        origin.HandlerId == publishedId || origin.HandlerId == BindingId(origin.Kind, ruleId);

    public string? PublishedGroup(RequestContribution origin) => origin.Kind == RequestContributionKind.Manual
        ? Manual.SingleOrDefault(rule => rule.Id == origin.EntryPointId)?.PublishedWorkflowId
        : Automatic.SingleOrDefault(rule => rule.RuleId == origin.RuleId)?.PublishedWorkflowId;

    public RuleWorkflows WithGraphs(WorkflowConfiguration? published) => this with
    {
        Manual = Manual.Select(rule => rule with
        {
            Graph = ResolveGraph(rule.Graph, rule.PublishedWorkflowId, published)
        }).ToArray(),
        Automatic = Automatic.Select(rule => rule with
        {
            Graph = ResolveGraph(rule.Graph, rule.PublishedWorkflowId, published)
        }).ToArray()
    };

    // The published graph is immutable. A rule's first edit stores its own graph.
    public RuleWorkflows RetainPublishedReferences(RuleWorkflows previous, WorkflowConfiguration? published) => this with
    {
        Manual = Manual.Select(rule =>
        {
            var source = previous.Manual.SingleOrDefault(old => old.Id == rule.Id)?.PublishedWorkflowId;
            return rule with { PublishedWorkflowId = source, Graph = StoreGraph(rule.Graph, source, published) };
        }).ToArray(),
        Automatic = Automatic.Select(rule =>
        {
            var source = previous.Automatic.SingleOrDefault(old => old.RuleId == rule.RuleId)?.PublishedWorkflowId;
            return rule with { PublishedWorkflowId = source, Graph = StoreGraph(rule.Graph, source, published) };
        }).ToArray()
    };

    private static WorkflowGraph? PublishedGraph(string? id, WorkflowConfiguration? published) =>
        id is null ? null : published?.Handlers.SingleOrDefault(handler => handler.Id == id)?.Graph;

    private static WorkflowGraph ResolveGraph(WorkflowGraph? graph, string? id, WorkflowConfiguration? published) =>
        graph ?? PublishedGraph(id, published) ?? throw new QueueException("InvalidRuleWorkflows");

    private static WorkflowGraph? StoreGraph(WorkflowGraph? graph, string? id, WorkflowConfiguration? published)
    {
        var baseline = PublishedGraph(id, published);
        return graph is not null && baseline is not null &&
            JsonSerializer.SerializeToUtf8Bytes(graph).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(baseline))
            ? null : graph;
    }

    // The old route and its shared graph were independently enabled. A disabled
    // workflow still shadows lower-priority routes when its enabled selector
    // matches; collapsing the two flags would otherwise grant fallback access.
    public static ManualRule[] UpgradeManual(WorkflowConfiguration published) =>
        published.EntryPoints.Select(entry =>
        {
            var workflow = published.Handlers.Single(handler => handler.Id == entry.HandlerId);
            var name = string.IsNullOrWhiteSpace(entry.Name) ? workflow.Name : entry.Name;
            if (workflow.Id == WorkflowPresets.DefaultHandlerId && name == "Default manual handler")
                name = "Default manual rule";
            return new ManualRule(entry.Id, name, entry.Enabled, entry.Kind, entry.Priority,
                workflow.Enabled ? entry.Authority : ProposalAuthority.Denied, null)
            {
                Description = entry.Description ?? workflow.Description,
                Users = entry.Users,
                Property = entry.Property,
                RequestPriority = workflow.ManualPriority,
                PublishedWorkflowId = workflow.Id
            };
        }).ToArray();

    public ManualRule? SelectManual(Account user, IReadOnlySet<string> nativeProperties) =>
        ManualRoute.Select(Manual.Where(rule => rule.Enabled), user, nativeProperties,
            rule => rule.Id, rule => rule.Kind, rule => rule.Priority, rule => rule.Users, rule => rule.Property);

    public static RuleWorkflows FromPublished(WorkflowConfiguration published,
        IEnumerable<(string RuleId, string HandlerId)> automatic)
    {
        WorkflowGraphRules.Validate(published);
        var old = published.Handlers.ToDictionary(handler => handler.Id, StringComparer.Ordinal);
        var automaticWorkflows = automatic.Select(rule =>
        {
            var source = old.GetValueOrDefault(rule.HandlerId);
            return new AutomaticRuleWorkflow(rule.RuleId, source?.Enabled == true, source?.AutomaticPriority ?? 0,
                source is null ? WorkflowPresets.EmptyHandler() : null) { PublishedWorkflowId = source?.Id };
        }).ToArray();
        var result = new RuleWorkflows(published.Revision, UpgradeManual(published), automaticWorkflows);
        result.Validate(published);
        return result;
    }

    public void Validate(WorkflowConfiguration? published = null)
    {
        if (Version != 1 || Revision < 0 || Manual is not { Length: <= 100 } || Automatic is not { Length: <= 50 } ||
            Manual.Any(rule => rule is null || !WorkflowGraphRules.Identifier(rule.Id) ||
                rule.Name is not { Length: > 0 and <= 100 } || rule.Description?.Length > 1000 ||
                !Enum.IsDefined(rule.Authority) || !Enum.IsDefined(rule.Kind) ||
                !ValidPriority(rule.Priority) || !ValidPriority(rule.RequestPriority) ||
                rule.Users is not { Length: <= WorkflowGraphRules.MaximumRecipients } || rule.Users.Contains(Guid.Empty) ||
                rule.PublishedWorkflowId is { } legacy && !WorkflowGraphRules.Identifier(legacy) ||
                rule.Property?.Length > 100 || rule.Kind == EntryPointKind.Property && string.IsNullOrWhiteSpace(rule.Property)) ||
            Automatic.Any(rule => rule is null || !WorkflowGraphRules.Identifier(rule.RuleId) || !ValidPriority(rule.Priority) ||
                rule.PublishedWorkflowId is { } legacy && !WorkflowGraphRules.Identifier(legacy)) ||
            Manual.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() != Manual.Length ||
            Automatic.Select(rule => rule.RuleId).Distinct(StringComparer.Ordinal).Count() != Automatic.Length)
            throw new QueueException("InvalidRuleWorkflows");

        var graphs = Manual.Select(rule => (Graph: ResolveGraph(rule.Graph, rule.PublishedWorkflowId, published),
                Executable: rule.Enabled && rule.Authority != ProposalAuthority.Denied))
            .Concat(Automatic.Select(rule => (Graph: ResolveGraph(rule.Graph, rule.PublishedWorkflowId, published), Executable: rule.Enabled)));
        foreach (var (graph, executable) in graphs.Distinct())
            WorkflowGraphRules.Validate(graph, executable);
    }

    private static bool ValidPriority(int priority) => priority is >= -1000000 and <= 1000000;
}

internal static class ManualRoute
{
    internal static T? Select<T>(IEnumerable<T> routes, Account user, IReadOnlySet<string> nativeProperties,
        Func<T, string> id, Func<T, EntryPointKind> kind, Func<T, int> priority, Func<T, Guid[]> users, Func<T, string?> property)
        where T : class
    {
        if (!user.Enabled) return null;
        return routes.Where(route => kind(route) switch
            {
                EntryPointKind.Default => true,
                EntryPointKind.Users => users(route).Contains(user.Id),
                EntryPointKind.Property => property(route) switch
                {
                    "administrator" => user.Administrator,
                    "non-administrator" => !user.Administrator,
                    { } name => nativeProperties.Contains(name),
                    _ => false
                },
                _ => false
            })
            .OrderByDescending(kind).ThenByDescending(priority).ThenBy(id, StringComparer.Ordinal).FirstOrDefault();
    }
}
