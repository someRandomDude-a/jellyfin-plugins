using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using DeletionQueue.Infrastructure;

namespace DeletionQueue.Tests;

public sealed class RequestContributionTests
{
    private static readonly DateTimeOffset Now = QueueRulesTests.Now;
    private static WorkflowGraph Graph(WorkflowNodeKind terminal = WorkflowNodeKind.Wait) => new(1,
        [new("start", WorkflowNodeKind.Start), new("end", terminal)], [new("start", "out", "end", "in")]);
    private static (QueueState State, Proposal Proposal) Fixture()
    {
        var state = QueueRulesTests.State();
        state.RequestWorkflows = new() { Handlers = [new("manual", "Manual", true, Graph()), new("automatic", "Automatic", true, Graph(WorkflowNodeKind.Cancel))] };
        var p = new Proposal { OwnerId = QueueRulesTests.Owner.Id, CreatedAt = Now, Target = QueueRulesTests.Target };
        state.Proposals.Add(p); RequestWorkflowRules.Bind(state, p, "manual", "default", Now);
        return (state, p);
    }
    private static RequestContribution Manual(Proposal p, string handler = "manual") => new("manual-" + p.OwnerId.ToString("N"),
        RequestContributionKind.Manual, p.OwnerId, handler, Now) { EntryPointId = "default" };
    private static RequestContribution Automatic(Proposal p, string rule = "rule", string handler = "automatic") => new("automatic-" + rule,
        RequestContributionKind.Automatic, p.OwnerId, handler, Now) { RuleId = rule };
    private static WorkflowContext Context(Proposal p, DateTimeOffset? now = null) => new(p.Id, p.Target.Fingerprint, now ?? Now);
    private static void Evaluate(QueueState s, Proposal p)
    {
        QueueRules.Evaluate(s, p, QueueRulesTests.Good with
        {
            WorkflowContributionId = RequestContributions.AuthorityKey(RequestContributions.Selection(s, p).Origin),
            AutomaticRuleVerified = true
        }, Now);
        RequestWorkflowRules.Evaluate(s, p, Context(p));
    }

    [Fact]
    public void ManualFirstDefaultsRetainBothOriginsAndLowerCancelDoesNotCloseRequest()
    {
        var (s, p) = Fixture();
        RequestContributions.Add(s, p, Automatic(p)); RequestContributions.Add(s, p, Manual(p));
        Evaluate(s, p);
        Assert.Equal("manual", p.Workflow!.HandlerId); Assert.False(p.Terminal);
        Assert.Equal(2, p.Contributions.Count); Assert.Equal(WorkflowOutcome.Pending, p.Workflow.Outcome);
        RequestWorkflowRules.Validate(p);
    }

    [Fact]
    public void HigherPriorityAutomaticHandlerCanGovernButConflictingTiesCannot()
    {
        var (s, p) = Fixture();
        RequestContributions.Add(s, p, Manual(p)); RequestContributions.Add(s, p, Automatic(p));
        s.RequestWorkflows!.Handlers[1] = s.RequestWorkflows.Handlers[1] with { AutomaticPriority = 100 };
        Evaluate(s, p);
        Assert.False(p.Terminal); Assert.Equal("WorkflowHandlerPriorityConflict", p.Reason);
        s.RequestWorkflows.Handlers[1] = s.RequestWorkflows.Handlers[1] with { AutomaticPriority = 101 };
        Evaluate(s, p);
        Assert.Equal("automatic", p.Workflow!.HandlerId); Assert.Equal(ProposalStatus.Cancelled, p.Status);
        Assert.Equal("HandlerCancelled", p.Reason);
    }

    [Fact]
    public void MultipleOriginsUsingTheSameHighestHandlerAreNotAConflict()
    {
        var (s, p) = Fixture();
        RequestContributions.Add(s, p, Automatic(p, "one", "manual"));
        RequestContributions.Add(s, p, Automatic(p, "two", "manual"));
        Assert.Null(RequestContributions.Selection(s, p).Problem);
        Evaluate(s, p); Assert.False(p.Terminal); Assert.Equal("manual", p.Workflow!.HandlerId);
    }

    [Fact]
    public void RemovingRulesCannotEraseSurvivingManualOriginAndKeepsTheirInactiveRecords()
    {
        var (s, p) = Fixture();
        RequestContributions.Add(s, p, Manual(p)); RequestContributions.Add(s, p, Automatic(p));
        RequestContributions.RemoveDisabledRules(s, p, p.OwnerId, new HashSet<string>(), Now.AddMinutes(1));
        Assert.Equal(2, p.Contributions.Count);
        Assert.True(p.Contributions.Single(c => c.Kind == RequestContributionKind.Manual).Active);
        Assert.False(p.Contributions.Single(c => c.Kind == RequestContributionKind.Automatic).Active);
        Assert.Equal("manual", p.Workflow!.HandlerId); Assert.False(p.Terminal);
        RequestWorkflowRules.Validate(p);
    }

    [Fact]
    public void NoRemainingOriginsBlockWithoutInventingConsentCancellationOrAClaim()
    {
        var (s, p) = Fixture();
        var manual = Manual(p); RequestContributions.Add(s, p, manual);
        RequestContributions.Remove(s, p, manual.Id, Now);
        Evaluate(s, p);
        Assert.Equal("WorkflowNoActiveContributions", p.Reason); Assert.False(p.Terminal);
        Assert.Empty(p.Consents); Assert.Null(p.Claim);
    }

    [Fact]
    public void ConfirmedMissPersistsAcrossReloadAndOnlyFreshConfirmedEvidenceCanExpireIt()
    {
        var (state, p) = Fixture();
        RequestContributions.Add(state, p, Automatic(p));
        var missed = new Dictionary<string, (bool, int)> { ["rule"] = (false, 30) };
        RequestContributions.ObserveRules(state, p, p.Revision, 7, missed, Now);
        Assert.Equal("AutomaticRuleVerificationRequired", p.Reason);
        Assert.Equal(Now, Assert.Single(p.Contributions).NoMatchSince);
        state = System.Text.Json.JsonSerializer.Deserialize<QueueState>(System.Text.Json.JsonSerializer.Serialize(state))!;
        p = Assert.Single(state.Proposals);
        RequestWorkflowRules.Validate(p);
        var revision = p.Revision;
        RequestContributions.ObserveRules(state, p, revision, 7, new Dictionary<string, (bool, int)>(), Now.AddDays(31));
        Assert.False(p.Terminal);
        Assert.Throws<QueueException>(() => RequestContributions.ObserveRules(state, p, revision - 1, 7, missed, Now.AddDays(31)));
        Assert.False(RequestContributions.CanReplaceReceipt(p, "rule"));
        RequestContributions.ObserveRules(state, p, revision, 7, missed, Now.AddDays(31));
        Assert.Equal(ProposalStatus.Expired, p.Status);
        Assert.Null(p.Claim);
        Assert.True(RequestContributions.CanReplaceReceipt(p, "rule"));
        Assert.False(RequestContributions.CanReplaceReceipt(p, "another-rule"));
        Assert.False(RequestContributions.CanReplaceReceipt(null, "rule"));
        var fresh = QueueRules.ProposeAutomatically(state, QueueRulesTests.Owner, p.Target, Now.AddDays(32));
        Assert.NotEqual(p.Id, fresh.Id);
        Assert.Empty(fresh.Consents);
        Assert.Null(fresh.AdministratorApproval);
        RequestWorkflowRules.Validate(p);
    }

    [Fact]
    public void ARecoveredMatchResetsTheWindowAndExpiryDoesNotConsumeAnIndependentOrigin()
    {
        var (state, p) = Fixture();
        RequestContributions.Add(state, p, Manual(p));
        RequestContributions.Add(state, p, Automatic(p));
        void Observe(bool match, int days, long version = 1) =>
            RequestContributions.ObserveRules(state, p, p.Revision, version,
                new Dictionary<string, (bool, int)> { ["rule"] = (match, 2) }, Now.AddDays(days));
        Observe(false, 0);
        Observe(true, 1);
        Observe(false, 3);
        Assert.Equal(Now.AddDays(3), p.Contributions.Single(c => c.RuleId == "rule").NoMatchSince);
        Observe(false, 5, version: 2);
        Assert.True(p.Contributions.Single(c => c.RuleId == "rule").Active);
        Observe(false, 7, version: 2);
        Assert.False(p.Contributions.Single(c => c.RuleId == "rule").Active);
        Assert.False(p.Terminal);
        Assert.Equal(RequestContributionKind.Manual, RequestContributions.Selection(state, p).Origin!.Kind);
        Assert.False(RequestContributions.CanReplaceReceipt(p, "rule"));
    }

    [Fact]
    public void MissingOrDisabledSelectedHandlerCannotFallBackToLowerRemove()
    {
        var (s, p) = Fixture();
        s.RequestWorkflows!.Handlers[1] = s.RequestWorkflows.Handlers[1] with { Graph = Graph(WorkflowNodeKind.Remove) };
        RequestContributions.Add(s, p, Manual(p)); RequestContributions.Add(s, p, Automatic(p));
        s.RequestWorkflows.Handlers[0] = s.RequestWorkflows.Handlers[0] with { Enabled = false };
        Evaluate(s, p); Assert.Equal("WorkflowHandlerUnavailable", p.Reason); Assert.False(p.Terminal);
        s.RequestWorkflows.Handlers = [s.RequestWorkflows.Handlers[1]];
        Evaluate(s, p); Assert.Equal("WorkflowHandlerUnavailable", p.Reason); Assert.False(p.Terminal);
    }

    [Fact]
    public void SwitchingHandlersRetainsStateButRestartsTimersAndPulsesOnReturn()
    {
        var (s, p) = Fixture();
        RequestContributions.Add(s, p, Manual(p)); RequestContributions.Add(s, p, Automatic(p));
        p.Workflow!.Runtime.DelayStarts["delay"] = Now;
        p.Workflow.Runtime.PulseLatches.Add("pulse");
        var original = p.Workflow;
        s.RequestWorkflows!.Handlers[1] = s.RequestWorkflows.Handlers[1] with { AutomaticPriority = 200 };
        RequestContributions.Select(s, p, Now.AddMinutes(1));
        Assert.Same(original, p.RetainedHandlers["manual"]);
        s.RequestWorkflows.Handlers[1] = s.RequestWorkflows.Handlers[1] with { AutomaticPriority = 0 };
        RequestContributions.Select(s, p, Now.AddMinutes(2));
        Assert.Same(original, p.Workflow);
        Assert.Empty(p.Workflow!.Runtime.DelayStarts); Assert.Empty(p.Workflow.Runtime.PulseLatches);
        Assert.True(p.RetainedHandlers.ContainsKey("automatic")); RequestWorkflowRules.Validate(p);
    }

    [Fact]
    public void SameNodeIdsInDifferentHandlersCannotShareNotificationIdsOrConsent()
    {
        var (s, p) = Fixture();
        var graph = new WorkflowGraph(1, [new("start", WorkflowNodeKind.Start),
            new("users", WorkflowNodeKind.Users) { Users = [p.OwnerId] }, new("consent", WorkflowNodeKind.Consent)],
            [new("start", "out", "consent", "request"), new("users", "users", "consent", "users")]);
        s.RequestWorkflows!.Handlers = s.RequestWorkflows.Handlers.Select(h => h with { Graph = graph }).ToArray();
        RequestContributions.Add(s, p, Manual(p)); RequestContributions.Add(s, p, Automatic(p));
        Evaluate(s, p);
        var first = Assert.Single(p.Workflow!.Runtime.Notifications.Values);
        p.Workflow.Runtime.Consents["consent"].Recipients[p.OwnerId].Answer = Answer.Yes;
        s.RequestWorkflows.Handlers[1] = s.RequestWorkflows.Handlers[1] with { AutomaticPriority = 200 };
        Evaluate(s, p);
        var second = Assert.Single(p.Workflow!.Runtime.Notifications.Values);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Null(p.Workflow.Runtime.Consents["consent"].Recipients[p.OwnerId].Answer);
        Assert.Equal(Answer.Yes, p.RetainedHandlers["manual"].Runtime.Consents["consent"].Recipients[p.OwnerId].Answer);
        RequestWorkflowRules.Validate(p);
    }

    [Fact]
    public void ClaimedOrUncertainOriginsCannotBeEditedOrRemoved()
    {
        var (s, p) = Fixture(); RequestContributions.Add(s, p, Manual(p));
        p.Claim = new(Guid.NewGuid(), Now, p.Target.Fingerprint, p.Revision); p.Status = ProposalStatus.Uncertain;
        Assert.Throws<QueueException>(() => RequestContributions.Add(s, p, Automatic(p)));
        Assert.Throws<QueueException>(() => RequestContributions.Remove(s, p, Manual(p).Id, Now));
        Assert.Single(p.Contributions);
    }

    [Fact]
    public void UnknownOriginVersionsAndPriorityOverflowRejectBeforeUse()
    {
        var (s, p) = Fixture(); p.Contributions.Add(Manual(p) with { Version = 99 });
        Assert.Throws<QueueException>(() => RequestWorkflowRules.Validate(p));
        s.RequestWorkflows!.Handlers[0] = s.RequestWorkflows.Handlers[0] with { ManualPriority = int.MaxValue };
        Assert.Throws<QueueException>(() => WorkflowGraphRules.Validate(s.RequestWorkflows));
    }

    [Fact]
    public void OriginEditsAndDeactivationRetainOriginalSnapshotsAcrossAuthenticatedRestart()
    {
        var (s, p) = Fixture(); var manual = Manual(p);
        RequestContributions.Add(s, p, manual);
        RequestContributions.Add(s, p, manual with { HandlerId = "automatic", AddedAt = Now.AddMinutes(1) });
        RequestContributions.Remove(s, p, manual.Id, Now.AddMinutes(2));
        Assert.Equal(Now, p.Contributions[0].AddedAt);
        Assert.Equal("manual", p.ContributionHistory[0].Previous.HandlerId);
        var directory = Path.Combine(Path.GetTempPath(), "opencode", "contribution-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var store = new AuthenticatedStore(directory))
                store.Write(Guid.NewGuid(), "fixture", "Origins", state =>
                { state.RequestWorkflows = s.RequestWorkflows; state.Proposals.Add(p); return true; });
            using var restarted = new AuthenticatedStore(directory);
            var loaded = Assert.Single(restarted.Read().Proposals);
            Assert.Equal(2, loaded.ContributionHistory.Count); Assert.False(loaded.Contributions[0].Active);
            Assert.Equal("manual", loaded.ContributionHistory[0].Previous.HandlerId);
            Assert.Equal("automatic", loaded.ContributionHistory[1].Previous.HandlerId);
            Assert.Throws<QueueException>(() => restarted.Write(Guid.NewGuid(), "fixture", "FutureFormat", state =>
            {
                state.Proposals[0].ContributionHistory[0] = state.Proposals[0].ContributionHistory[0] with { Version = 99 }; return true;
            }));
            Assert.Equal(1, restarted.Read().Proposals[0].ContributionHistory[0].Version);
        }
        finally { Directory.Delete(directory, true); }
    }
}
