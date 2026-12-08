using System.Text.Json;
using Jellyfin.Plugin.AutomaticDeletionRequests;

namespace AutomaticDeletionRequests.Tests;

public sealed class ValueNodeTests
{
    private static Rule Rule(Condition condition, string type, object value, string? unit = null) => new("rule", "Value rule", true, "all", [condition]) {
        Circuit = new(3, [new("metadata", "metadata", 0, 0, []) { Source = MetadataCatalog.Find(condition.Field)!.Source },
            new("literal", "value", 0, 100, []) { ValueType = type, ValueUnit = unit, Value = JsonSerializer.SerializeToElement(value) },
            new("compare", "condition", 250, 0, ["metadata", "literal"]) { Condition = condition, ValueInput = true },
            new("output", "delete", 500, 0, ["compare"])]) };
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-12T12:00:00Z");

    [Theory]
    [InlineData("year", "less", "number", "2000", "1999", null)]
    [InlineData("title", "contains", "text", "\"film\"", "\"A film\"", null)]
    [InlineData("seerr.is4k", "equals", "boolean", "true", "true", null)]
    [InlineData("added", "before", "date", "\"2026-01-01T00:00:00Z\"", "\"2025-01-01T00:00:00Z\"", null)]
    [InlineData("added", "older-days", "number", "30", "\"2025-01-01T00:00:00Z\"", "days")]
    [InlineData("radarr.tags", "contains", "text", "\"old\"", "[\"old\",\"other\"]", null)]
    public void TypedLiteralSurvivesRoundTripAndUsesTheConnectedValueRatherThanTheDuplicatedInlineThreshold(string field, string op, string type, string literal, string evidence, string? unit)
    {
        var condition = new Condition(field, op, JsonSerializer.Deserialize<JsonElement>(literal));
        var rule = Rule(condition, type, JsonSerializer.Deserialize<JsonElement>(literal), unit);
        rule = JsonSerializer.Deserialize<Rule>(JsonSerializer.Serialize(rule))!;
        CircuitRules.Validate(rule.Circuit!);
        Assert.True(RuleEngine.Evaluate(rule, new Dictionary<string, JsonElement> { [field] = JsonSerializer.Deserialize<JsonElement>(evidence) }, Now));
        Assert.Null(RuleEngine.Evaluate(rule, new Dictionary<string, JsonElement>(), Now));
        Assert.Equal(literal, CircuitRules.Conditions(rule.Circuit!).Single().Value.GetRawText());
    }

    [Theory] [InlineData("type")] [InlineData("unit")] [InlineData("missing")] [InlineData("legacy-version")] [InlineData("numeric-gate")] [InlineData("nonfinite")] [InlineData("exists")]
    public void UnusableLiteralConnectionsFailValidationRatherThanBecomingExecutable(string fault)
    {
        var rule = Rule(new("year", "less", JsonSerializer.SerializeToElement(1)), "number", 2000);
        var graph = rule.Circuit!; var nodes = graph.Nodes;
        if (fault == "type") nodes[1] = nodes[1] with { ValueType = "text", Value = JsonSerializer.SerializeToElement("2000") };
        if (fault == "unit") nodes[1] = nodes[1] with { ValueUnit = "hours" };
        if (fault == "missing") nodes[2] = nodes[2] with { Inputs = ["metadata", "missing"] };
        if (fault == "legacy-version") graph = graph with { Version = 2 };
        if (fault == "numeric-gate") nodes[3] = nodes[3] with { Inputs = ["literal"] };
        if (fault == "nonfinite") nodes[1] = nodes[1] with { Value = JsonSerializer.Deserialize<JsonElement>("1e999") };
        if (fault == "exists") nodes[2] = nodes[2] with { Condition = new("year", "exists", JsonSerializer.SerializeToElement<object?>(null)) };
        Assert.Throws<InvalidOperationException>(() => CircuitRules.Validate(graph));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void FixedSwitchCanDriveAnInverterAndAProposalSignal(bool value, bool expected)
    {
        var circuit = new RuleCircuit(3,
        [
            new("switch", "value", 0, 0, []) { ValueType = "boolean", Value = JsonSerializer.SerializeToElement(value) },
            new("invert", "not", 250, 0, ["switch"]),
            new("media", "metadata", 0, 150, []) { Source = "jellyfin" },
            new("match", "condition", 250, 150, ["media"]) { Condition = new("year", "greater", JsonSerializer.SerializeToElement(2000)) },
            new("checks", "and", 500, 0, ["invert", "match"]),
            new("output", "delete", 750, 0, ["checks"])
        ]);
        CircuitRules.Validate(circuit);
        var trace = CircuitRules.Trace(circuit, _ => true);
        Assert.Equal(value, trace["switch"]);
        Assert.Equal(expected, trace["output"]);
        Assert.Equal(expected, CircuitRules.Evaluate(circuit, _ => true));
        Assert.False(CircuitRules.Trace(circuit, _ => false)["output"]);
    }

    [Fact] public void ConversionThresholdIsTranslatedFromTheTypedValueNode()
    {
        var rule = Rule(new("added", "greater", JsonSerializer.SerializeToElement(9999)) { Conversion = "age-days" }, "number", 30, "days");
        CircuitRules.Validate(rule.Circuit!);
        Assert.Equal(30, CircuitRules.Conditions(rule.Circuit!).Single().Value.GetInt32());
        Assert.True(RuleEngine.Matches(rule, new Dictionary<string, JsonElement> { ["added"] = JsonSerializer.SerializeToElement(Now.AddDays(-31)) }, Now));
    }

    [Fact] public void DateDifferenceKeepsBothMetadataOperandsSeparateFromItsConnectedThreshold()
    {
        var condition = new Condition("added", "greater", JsonSerializer.SerializeToElement(9999)) { Conversion = "difference-days", ReferenceField = "radarr.added" };
        var rule = Rule(condition, "number", 5, "days");
        var nodes = rule.Circuit!.Nodes.Select(n => n.Id == "compare" ? n with { Inputs = ["metadata", "arr", "literal"] } : n).ToArray();
        rule = rule with { Circuit = rule.Circuit with { Nodes = [.. nodes, new("arr", "metadata", 0, 200, []) { Source = "radarr" }] } };
        CircuitRules.Validate(rule.Circuit!);
        Assert.True(RuleEngine.Matches(rule, new Dictionary<string, JsonElement> { ["added"] = JsonSerializer.SerializeToElement(Now), ["radarr.added"] = JsonSerializer.SerializeToElement(Now.AddDays(-6)) }, Now));
        Assert.Null(RuleEngine.Evaluate(rule, new Dictionary<string, JsonElement> { ["added"] = JsonSerializer.SerializeToElement(Now) }, Now));
    }
}
