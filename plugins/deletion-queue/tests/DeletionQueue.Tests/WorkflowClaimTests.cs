using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;

namespace DeletionQueue.Tests;

public sealed class WorkflowClaimTests
{
    private static readonly DateTimeOffset Now = QueueRulesTests.Now;
    private static (QueueState State, Proposal Proposal, WorkflowContext Context) Fixture()
    {
        var state = QueueRulesTests.State();
        state.Policy.AutomaticDeletion = true;
        state.Arr.Radarr = new() { BaseUrl = "https://fixture.invalid", ApiKey = "synthetic", EffectsEnabled = true };
        var graph = new WorkflowGraph(1, [new("start", WorkflowNodeKind.Start), new("remove", WorkflowNodeKind.Remove)],
            [new("start", "out", "remove", "in")]);
        state.RequestWorkflows = new() { Handlers = [new("test", "Test", true, graph)] };
        var target = QueueRulesTests.Target with
        {
            ArrTarget = new(ArrSource.Radarr, ArrScope.Movie, 1, 1, "/movies/fixture") { Files = [new(1, "a.mkv", 123)] }
        };
        target = target with { Fingerprint = MediaIdentity.Fingerprint(target) };
        var p = new Proposal { OwnerId = QueueRulesTests.Owner.Id, Target = target, CreatedAt = Now };
        state.Proposals.Add(p); RequestWorkflowRules.Bind(state, p, "test", null, Now);
        return (state, p, new(p.Id, p.Target.Fingerprint, Now));
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("target")]
    [InlineData("scan")]
    [InlineData("history")]
    [InlineData("checkpoint")]
    [InlineData("rule")]
    [InlineData("clock")]
    [InlineData("coverage")]
    [InlineData("heartbeat")]
    [InlineData("suspended")]
    [InlineData("playback")]
    public void IndependentHandlerRemoveCannotBypassMandatorySafety(string failure)
    {
        var (s, p, context) = Fixture(); var evidence = QueueRulesTests.Good;
        switch (failure)
        {
            case "owner": evidence = evidence with { OwnerAuthorized = false }; break;
            case "target": evidence = evidence with { TargetVerified = false }; break;
            case "scan": evidence = evidence with { CompleteActivityScan = false }; break;
            case "history": evidence = evidence with { NativeHistoryVerified = false }; break;
            case "checkpoint": evidence = evidence with { LocalCheckpointVerified = false }; break;
            case "rule": p.RequiresAutomaticRuleValidation = true; break;
            case "clock": s.ClockHealthy = false; break;
            case "coverage": s.CoverageHealthy = false; break;
            case "heartbeat": s.LastHeartbeat = Now.AddMinutes(-3); break;
            case "suspended": s.Policy.Suspended = true; break;
            case "playback": s.Activity.Add(new() { Key = p.Target.ActivityKey, Sessions = ["synthetic-session"] }); break;
        }
        Assert.Throws<QueueException>(() => QueueRules.Claim(s, p.Id, p.Revision, evidence, Now, context));
        Assert.Null(p.Claim);
    }

    [Fact]
    public void NoHostContextAndPreviewContextCannotClaim()
    {
        var (s, p, context) = Fixture();
        Assert.Throws<QueueException>(() => QueueRules.Claim(s, p.Id, p.Revision, QueueRulesTests.Good, Now));
        Assert.Throws<QueueException>(() => QueueRules.Claim(s, p.Id, p.Revision, QueueRulesTests.Good, Now, context with { Preview = true }));
        Assert.Null(p.Claim);
    }

    [Fact]
    public void IndependentRemoveCannotContinueWithExpiredObservationsOrFutureClock()
    {
        var (s, p, context) = Fixture();
        QueueRules.Claim(s, p.Id, p.Revision, QueueRulesTests.Good, Now, context);
        Assert.True(RequestWorkflowRules.CanContinue(s, p, context));
        // A fresh collector heartbeat cannot renew the old complete-scan proof.
        s.LastHeartbeat = Now.AddMinutes(3);
        Assert.False(RequestWorkflowRules.CanContinue(s, p, context with { Now = Now.AddMinutes(3) }));
        Assert.False(RequestWorkflowRules.CanContinue(s, p, context with { Now = Now.AddSeconds(-1) }));
    }

    [Fact]
    public void SourceSelectionChangesInvalidatePreflightEvenWhenTheHandlerGraphIsIdentical()
    {
        var (s, p, context) = Fixture();
        RequestContributions.Add(s, p, new("automatic-rule", RequestContributionKind.Automatic, p.OwnerId, "test", Now) { RuleId = "rule" });
        var before = QueueRulesTests.Good with { AutomaticRuleVerified = true,
            WorkflowContributionId = RequestContributions.AuthorityKey(RequestContributions.Selection(s, p).Origin) };
        RequestContributions.Add(s, p, new("manual-" + p.OwnerId.ToString("N"), RequestContributionKind.Manual, p.OwnerId, "test", Now));
        Assert.Throws<QueueException>(() => QueueRules.Claim(s, p.Id, p.Revision, before, Now, context));
        Assert.Null(p.Claim);
        var current = before with { WorkflowContributionId = RequestContributions.AuthorityKey(RequestContributions.Selection(s, p).Origin) };
        QueueRules.Claim(s, p.Id, p.Revision, current, Now, context);
        Assert.True(RequestWorkflowRules.CanContinue(s, p, context));
        s.RequestWorkflows!.Handlers[0] = s.RequestWorkflows.Handlers[0] with { AutomaticPriority = 200 };
        Assert.False(RequestWorkflowRules.CanContinue(s, p, context)); Assert.NotNull(p.Claim);
    }

    [Fact]
    public void CurrentConsentAndDelayAreReevaluatedNotTakenFromStoredOutcome()
    {
        var (s, p, context) = Fixture();
        var graph = new WorkflowGraph(1,
            [new("fact", WorkflowNodeKind.Fact) { Field = "consent.satisfied" }, new("delay", WorkflowNodeKind.Delay) { DelaySeconds = 60 }, new("remove", WorkflowNodeKind.Remove)],
            [new("fact", "value", "delay", "in"), new("delay", "out", "remove", "in")]);
        s.RequestWorkflows!.Handlers = [new("test", "Test", true, graph)];
        p.Workflow!.Outcome = WorkflowOutcome.Remove;
        var yes = context with { Facts = new Dictionary<string, WorkflowValue> { ["consent.satisfied"] = WorkflowValue.Bool(true) } };
        QueueRules.Evaluate(s, p, QueueRulesTests.Good, Now); RequestWorkflowRules.Evaluate(s, p, yes);
        Assert.Equal(Now, p.Workflow.Runtime.DelayStarts["delay"]);
        Assert.Equal(Now.AddSeconds(60), RequestWorkflowRules.NextDelay(s, p, Now));
        Assert.Null(RequestWorkflowRules.NextDelay(s, p, Now.AddSeconds(60)));
        var no = yes with { Now = Now.AddSeconds(30), Facts = new Dictionary<string, WorkflowValue> { ["consent.satisfied"] = WorkflowValue.Bool(false) } };
        QueueRules.Evaluate(s, p, QueueRulesTests.Good, no.Now); RequestWorkflowRules.Evaluate(s, p, no);
        Assert.Empty(p.Workflow.Runtime.DelayStarts);
        Assert.Null(RequestWorkflowRules.NextDelay(s, p, no.Now));
        yes = yes with { Now = Now.AddSeconds(90) };
        QueueRules.Evaluate(s, p, QueueRulesTests.Good, yes.Now); RequestWorkflowRules.Evaluate(s, p, yes);
        Assert.Equal(ProposalStatus.Blocked, p.Status); Assert.Equal(yes.Now, p.Workflow.Runtime.DelayStarts["delay"]);
        var ready = yes with { Now = Now.AddSeconds(150) }; s.LastHeartbeat = ready.Now;
        var claim = QueueRules.Claim(s, p.Id, p.Revision, QueueRulesTests.Good, ready.Now, ready);
        Assert.NotNull(claim.Workflow);
        Assert.True(RequestWorkflowRules.CanContinue(s, p, ready));
        Assert.False(RequestWorkflowRules.CanContinue(s, p, no with { Now = ready.Now }));
    }

    [Fact]
    public void ClaimCanContinueTheSamePulseAfterReloadButCannotInventAnotherOrIgnoreMissingRecipients()
    {
        var (s, p, context) = Fixture();
        var owner = p.OwnerId;
        var graph = new WorkflowGraph(1,
            [new("start", WorkflowNodeKind.Start), new("users", WorkflowNodeKind.Users) { Users = [owner] },
             new("consent", WorkflowNodeKind.Consent) { Text = "Review request" },
             new("pulse", WorkflowNodeKind.Decoder) { Number = 1, Mode = DecoderMode.Pulse },
             new("remove", WorkflowNodeKind.Remove)],
            [new("start", "out", "consent", "request"), new("users", "users", "consent", "users"),
             new("consent", "count", "pulse", "values"), new("pulse", "out", "remove", "in")]);
        s.RequestWorkflows!.Handlers[0] = s.RequestWorkflows.Handlers[0] with { Graph = graph };
        QueueRules.Evaluate(s, p, QueueRulesTests.Good, Now);
        RequestWorkflowRules.Evaluate(s, p, context);
        var runtime = p.Workflow!.Runtime;
        WorkflowNotifications.InboxCreated(runtime, context, Assert.Single(runtime.Notifications.Values).Id);
        RequestWorkflowRules.Evaluate(s, p, context);
        Assert.Equal(WorkflowOutcome.Remove, p.Workflow.Outcome);
        Assert.Single(p.Workflow.RemovePulses);
        var claim = QueueRules.Claim(s, p.Id, p.Revision, QueueRulesTests.Good, Now, context);
        Assert.Single(claim.Workflow!.RemovePulses);
        s = System.Text.Json.JsonSerializer.Deserialize<QueueState>(System.Text.Json.JsonSerializer.Serialize(s))!;
        p = Assert.Single(s.Proposals);
        RequestWorkflowRules.Validate(p);
        Assert.True(RequestWorkflowRules.CanContinue(s, p, context));
        Assert.False(RequestWorkflowRules.CanContinue(s, p, context with { EligibleRecipients = new HashSet<Guid>() }));
        p.Claim = p.Claim! with { Workflow = p.Claim.Workflow! with { RemovePulses = [] } };
        Assert.False(RequestWorkflowRules.CanContinue(s, p, context));
    }
}
