using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;

namespace DeletionQueue.Tests;

public sealed class WorkflowDocumentsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PolicyPresetsAreExecutableAndPreserveEntryPointAuthority(bool approval)
    {
        var user = Guid.NewGuid();
        var policy = new Policy { RequireAdministratorApproval = approval, DefaultAuthority = ProposalAuthority.Denied };
        policy.Accounts[user] = ProposalAuthority.AnyAccessibleItem;
        for (var i = 0; i < 999; i++)
            policy.Accounts[Guid.NewGuid()] = i % 2 == 0 ? ProposalAuthority.Denied : ProposalAuthority.OwnRequests;
        var config = WorkflowPresets.FromPolicy(policy);
        WorkflowGraphRules.Validate(config);
        WorkflowGraphRules.ValidateUniquePriorities(config);
        WorkflowFactCatalog.ValidateFields(config.Handlers.Single().Graph);
        var graph = config.Handlers.Single().Graph;
        var approvalBlock = Assert.Single(graph.Nodes, node => node.Field == "approval.satisfied");
        Assert.Equal(WorkflowNodeKind.Fact, approvalBlock.Kind);
        Assert.Equal(approval, graph.Wires.Any(wire => wire.From == approvalBlock.Id && wire.Output == "value"));
        Assert.Equal(ProposalAuthority.Denied, config.EntryPoints.Single(e => e.Kind == EntryPointKind.Default).Authority);
        Assert.Equal(ProposalAuthority.AnyAccessibleItem, config.EntryPoints.Single(e => e.Users.Contains(user)).Authority);
        Assert.Equal(policy.Accounts.Count, config.EntryPoints.Sum(e => e.Users.Length));
        Assert.All(config.EntryPoints.SelectMany(e => e.Users.Select(id => (id, e.Authority))),
            entry => Assert.Equal(policy.Accounts[entry.id], entry.Authority));
        Assert.Equal(WorkflowOutcome.Pending, WorkflowEvaluator.Evaluate(graph, new(), new(Guid.NewGuid(), "target", QueueRulesTests.Now)).Outcome);
    }

    [Fact]
    public void NativeExchangeRoundTripsDisabledAndExternalExchangeIsRejected()
    {
        var original = WorkflowPresets.FromPolicy(new()).Handlers.Single();
        var document = WorkflowDocuments.Export(original, false);
        var restored = WorkflowDocuments.Import(JsonSerializer.Serialize(document), "restored");
        Assert.False(restored.Enabled);
        Assert.Equal("restored", restored.Id);
        Assert.Equal(JsonSerializer.Serialize(original.Graph), JsonSerializer.Serialize(restored.Graph));
        Assert.Empty(document.Warnings);
        Assert.Null(document.ExternalGraph);
        Assert.Equal("UnsupportedWorkflowDocumentVersion", Assert.Throws<QueueException>(() => WorkflowDocuments.Export(original, true)).Code);
        Assert.Equal("UnsupportedWorkflowDocumentVersion", Assert.Throws<QueueException>(() =>
            WorkflowDocuments.Import(JsonSerializer.Serialize(document with { Format = "maintainerr-exchange-draft" }), "restored")).Code);
    }

    [Fact]
    public void UnsupportedImportIsRetainedAndCannotExecuteEvenWhenEnabled()
    {
        const string raw = """{"rules":[{"unsupportedCondition":"new-upstream-field","not":true}]}""";
        var handler = WorkflowDocuments.Import(raw, "imported");
        Assert.False(handler.Enabled);
        Assert.Equal(raw, handler.Graph.Nodes.Single().UnsupportedPayload);
        WorkflowGraphRules.Validate(handler.Graph, false);
        Assert.Equal("UnresolvedWorkflowBlock", Assert.Throws<QueueException>(() => WorkflowGraphRules.Validate(handler.Graph)).Code);
    }

    [Theory]
    [InlineData("{\"Version\":1,\"version\":2}")]
    [InlineData("{\"rules\":[{\"apiKey\":\"synthetic-only\"}]}")]
    [InlineData("{\"Format\":\"deletion-requests\",\"Version\":99}")]
    public void AmbiguousConnectionAndFutureDocumentsAreRejected(string document) => Assert.Throws<QueueException>(() => WorkflowDocuments.Import(document, "new"));

    [Fact]
    public void DisabledSpecificHandlerCannotFallBackToBroaderEnabledHandler()
    {
        var user = new Account(Guid.NewGuid(), true, false);
        var config = WorkflowPresets.FromPolicy(new());
        config.Handlers = [.. config.Handlers, new("disabled", "Disabled", false, WorkflowPresets.EmptyHandler())];
        config.EntryPoints = [.. config.EntryPoints, new("specific", "disabled", EntryPointKind.Users, 0) { Users = [user.Id] }];
        Assert.Null(WorkflowGraphRules.SelectEntryPoint(config, user, new HashSet<string>()));
    }

    [Theory]
    [InlineData(WorkflowValueKind.Text, "not-equals")]
    [InlineData(WorkflowValueKind.Users, "empty")]
    [InlineData(WorkflowValueKind.Number, "less")]
    [InlineData(WorkflowValueKind.UserNumbers, "less")]
    public void FailedComparisonsCannotBecomeTrueViaNotButIndependentOrCanQualify(WorkflowValueKind type, string comparison)
    {
        var graph = new WorkflowGraph(1,
            [new("fact", WorkflowNodeKind.Fact) { Field = "unavailable", FactType = type },
             new("condition", WorkflowNodeKind.Condition) { InputType = type, Operator = comparison, Number = 10 },
             new("not", WorkflowNodeKind.Not), new("remove", WorkflowNodeKind.Remove)],
            [new("fact", "value", "condition", "values"), new("condition", "out", "not", "in"), new("not", "out", "remove", "in")]);
        var context = new WorkflowContext(Guid.NewGuid(), "target", QueueRulesTests.Now);
        var result = WorkflowEvaluator.Evaluate(graph, new(), context);
        Assert.Equal(WorkflowOutcome.Pending, result.Outcome);
        Assert.Null(result.Trace.Single(t => t.NodeId == "condition").Outputs["out"].Boolean);
        var independent = graph with { Nodes = [.. graph.Nodes, new("true", WorkflowNodeKind.Boolean) { Value = true }], Wires = [.. graph.Wires, new("true", "out", "remove", "in")] };
        Assert.Equal(WorkflowOutcome.Remove, WorkflowEvaluator.Evaluate(independent, new(), context).Outcome);
    }

    [Fact]
    public void CompleteAbsenceAndTypedDateAndReferenceComparisonsParticipateNormally()
    {
        var now = QueueRulesTests.Now;
        Assert.True(WorkflowConditions.Evaluate(new("c", WorkflowNodeKind.Condition) { InputType = WorkflowValueKind.Users, Operator = "empty" }, WorkflowValue.UserList([]), null, now)["out"].Boolean);
        Assert.True(WorkflowConditions.Evaluate(new("c", WorkflowNodeKind.Condition) { InputType = WorkflowValueKind.Date, Operator = "older-days", Number = 30 }, new(WorkflowValueKind.Date) { Date = now.AddDays(-31) }, null, now)["out"].Boolean);
        Assert.True(WorkflowConditions.Evaluate(new("c", WorkflowNodeKind.Condition) { InputType = WorkflowValueKind.Text, Operator = "contains", CompareWithInput = true }, new(WorkflowValueKind.Text) { Text = "Movie Title" }, new(WorkflowValueKind.Text) { Text = "title" }, now)["out"].Boolean);
    }
}
