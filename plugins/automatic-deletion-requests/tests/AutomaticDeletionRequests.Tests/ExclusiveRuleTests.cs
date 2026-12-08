using System.Text.Json;
using Jellyfin.Plugin.AutomaticDeletionRequests;

namespace AutomaticDeletionRequests.Tests;

public sealed class ExclusiveRuleTests
{
    [Fact]
    public void ScopedLastPlayedRequiresEveryUserAndDoesNotUseUnscopedActivity()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var now = DateTimeOffset.Parse("2026-11-19T12:00:00Z"); var old = now.AddDays(-20);
        var check = new Condition("jellyfin.lastPlayedAt", "older-days", JsonSerializer.SerializeToElement(10)) { UsersField = "seerr.requesters" };
        var evidence = new Dictionary<string, JsonElement>
        {
            ["seerr.requesters"] = JsonSerializer.SerializeToElement(new[] { a, b }),
            ["jellyfin.lastPlayedAt"] = JsonSerializer.SerializeToElement(old),
            [MetadataEvidence.PlaybackDates] = JsonSerializer.SerializeToElement(new Dictionary<Guid, DateTimeOffset?> { [a] = old, [b] = now })
        };
        Assert.False(RuleEngine.TestCondition(check, evidence, now));
        evidence[MetadataEvidence.PlaybackDates] = JsonSerializer.SerializeToElement(new Dictionary<Guid, DateTimeOffset?> { [a] = old });
        Assert.Null(RuleEngine.TestCondition(check, evidence, now));
        evidence["seerr.requesterId"] = JsonSerializer.SerializeToElement(a);
        Assert.True(RuleEngine.TestCondition(check with { UsersField = "seerr.requesterId" }, evidence, now));
        evidence["seerr.requesters"] = JsonSerializer.SerializeToElement(Array.Empty<Guid>());
        Assert.False(RuleEngine.TestCondition(check, evidence, now));
        evidence["seerr.requesterId"] = JsonSerializer.SerializeToElement("Unknown");
        Assert.Null(RuleEngine.TestCondition(check with { UsersField = "seerr.requesterId" }, evidence, now));
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(null, true, false, null)]
    [InlineData(null, true, true, false)]
    public void ExclusiveGateUsesAllInputs(bool? first, bool second, bool third, bool? expected)
    {
        var comparisons = new Dictionary<string, bool?> { ["title"] = first, ["kind"] = second, ["year"] = third };
        var graph = new RuleCircuit(2,
            [new("metadata", "metadata", 0, 0, []) { Source = "jellyfin" },
             new("a", "condition", 0, 0, ["metadata"]) { Condition = new("title", "equals", JsonSerializer.SerializeToElement("Fixture")) },
             new("b", "condition", 0, 0, ["metadata"]) { Condition = new("kind", "equals", JsonSerializer.SerializeToElement("movie")) },
             new("c", "condition", 0, 0, ["metadata"]) { Condition = new("year", "equals", JsonSerializer.SerializeToElement(2026)) },
             new("xor", "xor", 0, 0, ["a", "b", "c"]), new("output", "delete", 0, 0, ["xor"])]);
        CircuitRules.Validate(graph);
        Assert.Equal(expected, CircuitRules.Trace(graph, condition => comparisons[condition.Field])["output"]);
        graph.Nodes[4] = graph.Nodes[4] with { Inputs = ["a", "a"] };
        Assert.Throws<InvalidOperationException>(() => CircuitRules.Validate(graph));
    }

    [Theory]
    [InlineData("added", "2026-11-19T00:00:00Z", "jellyfin.lastPlayedAt")]
    [InlineData("seerr.requesterId", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", null)]
    public void ExplicitAbsenceRequiresAConfirmedRead(string field, string real, string? reference)
    {
        var now = DateTimeOffset.UnixEpoch;
        var unknown = new Condition(field, "is-unknown", JsonSerializer.SerializeToElement<string?>(null));
        var equals = new Condition(field, "equals", JsonSerializer.SerializeToElement(real));
        var evidence = new Dictionary<string, JsonElement>();
        RuleEngine.Validate(new(0, false, Guid.Empty, Guid.Empty, 24, [new("unknown", "Unknown", false, "all", [unknown])]));
        Assert.Null(RuleEngine.TestCondition(unknown, evidence, now));
        evidence[field] = JsonSerializer.SerializeToElement<string?>(null);
        Assert.Null(RuleEngine.TestCondition(unknown, evidence, now));
        evidence[field] = MetadataEvidence.Absent;
        Assert.True(RuleEngine.TestCondition(unknown, evidence, now));
        Assert.NotEqual(true, RuleEngine.TestCondition(equals, evidence, now));
        Assert.NotEqual(true, RuleEngine.TestCondition(equals with { Operator = "not-equals" }, evidence, now));
        if (reference is not null)
        {
            evidence[reference] = MetadataEvidence.Absent;
            Assert.NotEqual(true, RuleEngine.TestCondition(equals with { ReferenceField = reference }, evidence, now));
        }
        evidence[field] = JsonSerializer.SerializeToElement(real);
        Assert.False(RuleEngine.TestCondition(unknown, evidence, now));
        Assert.True(RuleEngine.TestCondition(equals, evidence, now));
    }
}
