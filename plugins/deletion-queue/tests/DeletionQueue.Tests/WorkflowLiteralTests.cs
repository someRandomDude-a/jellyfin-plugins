using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;

namespace DeletionQueue.Tests;

public sealed class WorkflowLiteralTests
{
    [Theory] [InlineData(WorkflowValueKind.Number)] [InlineData(WorkflowValueKind.Text)] [InlineData(WorkflowValueKind.Date)] [InlineData(WorkflowValueKind.Boolean)]
    public void LiteralInputsAreTypedAndActuallyUsedByThePureEvaluator(WorkflowValueKind type)
    {
        var now = DateTimeOffset.Parse("2026-11-12T12:00:00Z");
        var literal = new WorkflowNode("literal", WorkflowNodeKind.Literal) { FactType = type, Number = 42, Text = "film", Date = now, Value = true };
        var graph = new WorkflowGraph(1, [literal, literal with { Id = "other" }, new("compare", WorkflowNodeKind.Condition) { InputType = type, CompareWithInput = true }],
            [new("literal", "value", "compare", "values"), new("other", "value", "compare", "reference")]);
        graph = JsonSerializer.Deserialize<WorkflowGraph>(JsonSerializer.Serialize(graph))!;
        var result = WorkflowEvaluator.Evaluate(graph, new(), new(Guid.NewGuid(), "target", now));
        Assert.True(result.Trace.Single(t => t.NodeId == "compare").Outputs["out"].Boolean);
        Assert.Empty(result.NewNotifications);
        Assert.Equal(WorkflowOutcome.Pending, result.Outcome);
        var wrong = graph with { Nodes = graph.Nodes.Select(n => n.Id == "other" ? n with { FactType = type == WorkflowValueKind.Boolean ? WorkflowValueKind.Number : WorkflowValueKind.Boolean } : n).ToArray() };
        Assert.Equal("InvalidWorkflowWire", Assert.Throws<QueueException>(() => WorkflowGraphRules.Validate(wrong)).Code);
    }

    [Fact] public void WiredAgeThresholdUsesItsNumericValueAndUnavailableOrInvalidThresholdsDoNotMatch()
    {
        var now = DateTimeOffset.Parse("2026-11-12T12:00:00Z"); var node = new WorkflowNode("compare", WorkflowNodeKind.Condition) { InputType = WorkflowValueKind.Date, CompareWithInput = true, Operator = "older-days", Number = 9999 };
        var input = new WorkflowValue(WorkflowValueKind.Date) { Date = now.AddDays(-31) };
        Assert.True(WorkflowConditions.Evaluate(node, input, WorkflowValue.Numeric(30), now)["out"].Boolean);
        foreach (var threshold in new double?[] { null, -1, 36501 }) Assert.Null(WorkflowConditions.Evaluate(node, input, WorkflowValue.Numeric(threshold), now)["out"].Boolean);
        Assert.Equal(WorkflowValueKind.Number, WorkflowGraphRules.Inputs(node)["reference"]);
    }
}
