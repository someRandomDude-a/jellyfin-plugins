using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;

namespace DeletionQueue.Tests;

public sealed class WorkflowTests
{
    private static readonly Guid Alice = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Bob = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly WorkflowContext Context = new(Guid.Parse("20000000-0000-0000-0000-000000000001"), "verified-target", DateTimeOffset.Parse("2026-11-11T12:00:00Z"));
    private static WorkflowGraph ConsentGraph() => new(1,
        [new("start", WorkflowNodeKind.Start), new("users", WorkflowNodeKind.Users) { Users = [Alice, Bob] },
         new("consent", WorkflowNodeKind.Consent) { Text = "Allow or keep this media?" }, new("wait", WorkflowNodeKind.Wait)],
        [new("start", "out", "consent", "request"), new("users", "users", "consent", "users"), new("start", "out", "wait", "in")]);
    private static WorkflowGraph Extend(WorkflowGraph graph, WorkflowNode[] nodes, WorkflowWire[] wires) =>
        graph with { Nodes = [.. graph.Nodes, .. nodes], Wires = [.. graph.Wires, .. wires] };
    private static WorkflowRuntimeState RoundTrip(WorkflowRuntimeState state) => JsonSerializer.Deserialize<WorkflowRuntimeState>(JsonSerializer.Serialize(state))!;
    private static WorkflowValue Output(WorkflowEvaluation result, string node, string output) => result.Trace.Single(t => t.NodeId == node).Outputs[output];

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, false)]
    [InlineData(null, true, false, null)]
    [InlineData(null, true, true, false)]
    public void ExclusiveGateCountsExactlyOneAcrossAllInputs(bool? first, bool second, bool third, bool? expected)
    {
        var graph = new WorkflowGraph(1,
            [new("first", WorkflowNodeKind.Fact) { Field = "example", FactType = WorkflowValueKind.Boolean },
             new("second", WorkflowNodeKind.Boolean) { Value = second },
             new("third", WorkflowNodeKind.Boolean) { Value = third },
             new("xor", WorkflowNodeKind.Xor), new("remove", WorkflowNodeKind.Remove)],
            [new("first", "value", "xor", "in"), new("second", "out", "xor", "in"),
             new("third", "out", "xor", "in"), new("xor", "out", "remove", "in")]);
        var evaluation = WorkflowEvaluator.Evaluate(graph, new(), Context with
        { Facts = new Dictionary<string, WorkflowValue> { ["example"] = WorkflowValue.Bool(first) } });
        Assert.Equal(expected, Output(evaluation, "xor", "out").Boolean);
        Assert.Equal(expected == true ? WorkflowOutcome.Remove : WorkflowOutcome.Pending, evaluation.Outcome);
    }

    [Fact]
    public void UnknownDateMatchesOnlyAnExplicitHandlerCondition()
    {
        var graph = new WorkflowGraph(1,
            [new("date", WorkflowNodeKind.Fact) { FactType = WorkflowValueKind.Date, Field = "request.createdAt" },
             new("other", WorkflowNodeKind.Fact) { FactType = WorkflowValueKind.Date, Field = "server.now" },
             new("compare", WorkflowNodeKind.Condition) { InputType = WorkflowValueKind.Date, Operator = "is-unknown" }],
            [new("date", "value", "compare", "values")]);
        bool? Evaluate(WorkflowGraph g, WorkflowContext c) =>
            Output(WorkflowEvaluator.Evaluate(g, new(), c), "compare", "out").Boolean;
        Assert.Null(Evaluate(graph, Context));
        Assert.True(Evaluate(graph, Context with { Facts = new Dictionary<string, WorkflowValue>
        { ["request.createdAt"] = new(WorkflowValueKind.Date) } }));
        Assert.False(Evaluate(graph, Context with { Facts = new Dictionary<string, WorkflowValue>
        { ["request.createdAt"] = new(WorkflowValueKind.Date) { Date = Context.Now } } }));
        graph.Nodes[2] = graph.Nodes[2] with { Operator = "equals", CompareWithInput = true };
        Assert.Null(Evaluate(graph with { Wires = [.. graph.Wires, new("other", "value", "compare", "reference")] }, Context));
    }

    [Fact]
    public void UnknownRequesterCanBeTestedButCannotBecomeARecipientOrAnEmptyListMatch()
    {
        var graph = new WorkflowGraph(1,
            [new("start", WorkflowNodeKind.Start),
             new("requester", WorkflowNodeKind.Fact) { Field = "request.requester", FactType = WorkflowValueKind.Users },
             new("check", WorkflowNodeKind.Condition) { InputType = WorkflowValueKind.Users, Operator = "is-unknown" },
             new("consent", WorkflowNodeKind.Consent)],
            [new("requester", "value", "check", "values"), new("requester", "value", "consent", "users"),
             new("start", "out", "consent", "request")]);
        WorkflowEvaluation Run(WorkflowValue users) => WorkflowEvaluator.Evaluate(graph, new(), Context with
        { Facts = new Dictionary<string, WorkflowValue> { ["request.requester"] = users } });
        var unknown = WorkflowValue.UserList([]) with { UnknownIdentity = true };
        var result = Run(unknown);
        Assert.True(Output(result, "check", "out").Boolean);
        Assert.Empty(result.NewNotifications);
        Assert.Null(Output(Run(unknown with { UnavailableReason = "Native read failed" }), "check", "out").Boolean);
        Assert.False(Output(Run(WorkflowValue.UserList([])), "check", "out").Boolean);
        Assert.False(Output(Run(WorkflowValue.UserList([Alice])), "check", "out").Boolean);
        graph.Nodes[2] = graph.Nodes[2] with { Operator = "empty" };
        Assert.Null(Output(Run(unknown), "check", "out").Boolean);
    }

    [Fact]
    public void MediaLastPlayedRequiresAllSelectedUsersAndNeverTreatsMissingReadsAsUnplayed()
    {
        var graph = new WorkflowGraph(1,
            [new("people", WorkflowNodeKind.Users) { Users = [Alice, Bob] },
             new("compare", WorkflowNodeKind.Condition) { Field = WorkflowConditions.MediaLastPlayed, InputType = WorkflowValueKind.UserDates,
                 Operator = "older-days", Number = 10 }],
            [new("people", "users", "compare", "users")]);
        WorkflowEvaluation Run(Dictionary<Guid, DateTimeOffset?> dates) => WorkflowEvaluator.Evaluate(graph, new(), Context with { MediaLastPlayed = dates });
        var old = Context.Now.AddDays(-14);
        var mixed = Run(new() { [Alice] = old, [Bob] = Context.Now.AddDays(-1) });
        Assert.False(Output(mixed, "compare", "out").Boolean);
        Assert.Equal([Alice], Output(mixed, "compare", "users").Users);
        Assert.Equal([Bob], Output(mixed, "compare", "unmatchedUsers").Users);
        Assert.True(Output(Run(new() { [Alice] = old, [Bob] = old }), "compare", "out").Boolean);
        Assert.Null(Output(Run(new() { [Alice] = old }), "compare", "out").Boolean);
        graph.Nodes[0] = graph.Nodes[0] with { Users = [Alice] };
        Assert.True(Output(Run(new() { [Alice] = old, [Bob] = Context.Now }), "compare", "out").Boolean);
        graph.Nodes[1] = graph.Nodes[1] with { Operator = "is-unknown" };
        Assert.True(Output(Run(new() { [Alice] = null }), "compare", "out").Boolean);
        Assert.Null(Output(Run(new()), "compare", "out").Boolean);
        graph.Nodes[0] = graph.Nodes[0] with { Users = [] };
        Assert.False(Output(Run(new()), "compare", "out").Boolean);
    }

    [Fact]
    public void EvaluationCreatesDurableIntentsWithoutPretendingConsentWasRequestedOrAnswered()
    {
        var saved = new WorkflowRuntimeState();
        var result = WorkflowEvaluator.Evaluate(ConsentGraph(), saved, Context);
        Assert.Empty(saved.Notifications);
        Assert.Equal(2, result.NewNotifications.Length);
        Assert.False(Output(result, "consent", "requested").Boolean);
        Assert.Empty(Output(result, "consent", "allowedUsers").Users);
        Assert.Equal(new[] { Alice, Bob }, Output(result, "consent", "pendingUsers").Users);
        Assert.All(Output(result, "consent", "count").UserNumbers.Values, n => Assert.Equal(0d, n));
        Assert.Equal(WorkflowOutcome.Pending, result.Outcome);
    }

    [Fact]
    public void InboxConfirmationCountsOnceAndRepeatedRunsDoNotCreateNotifications()
    {
        var first = WorkflowEvaluator.Evaluate(ConsentGraph(), new(), Context);
        foreach (var notification in first.NewNotifications)
        {
            Assert.True(WorkflowNotifications.InboxCreated(first.State, Context, notification.Id));
            Assert.False(WorkflowNotifications.InboxCreated(first.State, Context, notification.Id));
        }
        var next = WorkflowEvaluator.Evaluate(ConsentGraph(), RoundTrip(first.State), Context);
        Assert.True(Output(next, "consent", "requested").Boolean);
        Assert.All(Output(next, "consent", "count").UserNumbers.Values, n => Assert.Equal(1d, n));
        Assert.All(Output(next, "consent", "seen").UserBooleans.Values, v => Assert.False(v));
        Assert.All(Output(next, "consent", "seenAt").UserDates.Values, Assert.Null);
        Assert.Empty(next.NewNotifications);
    }

    [Fact]
    public void ExplicitSecondNotificationTargetsOnlySelectedUserAndSharesAnswer()
    {
        var initial = WorkflowEvaluator.Evaluate(ConsentGraph(), new(), Context);
        foreach (var n in initial.NewNotifications) WorkflowNotifications.InboxCreated(initial.State, Context, n.Id);
        var aliceNotice = initial.NewNotifications.Single(n => n.UserId == Alice);
        WorkflowNotifications.Seen(initial.State, Context, aliceNotice.Id, Alice);
        var graph = Extend(ConsentGraph(),
            [new("reminder", WorkflowNodeKind.Notification) { NoticeKind = WorkflowNoticeKind.Consent, ConsentBlockId = "consent", Text = "Please review" }],
            [new("consent", "seenUsers", "reminder", "users"), new("start", "out", "reminder", "request")]);
        var reminder = WorkflowEvaluator.Evaluate(graph, initial.State, Context);
        var created = Assert.Single(reminder.NewNotifications);
        Assert.Equal(Alice, created.UserId);
        WorkflowNotifications.InboxCreated(reminder.State, Context, created.Id);
        WorkflowNotifications.Respond(reminder.State, Context, created.Id, Alice, Answer.No);
        var kept = WorkflowEvaluator.Evaluate(graph, reminder.State, Context);
        Assert.Equal(2d, Output(kept, "consent", "count").UserNumbers[Alice]);
        Assert.Equal(1d, Output(kept, "consent", "count").UserNumbers[Bob]);
        Assert.Equal(new[] { Alice }, Output(kept, "consent", "keptUsers").Users);
        Assert.Equal(WorkflowOutcome.Pending, kept.Outcome); // Keep itself is not cancellation.
        WorkflowNotifications.Respond(kept.State, Context, aliceNotice.Id, Alice, Answer.Yes);
        var allowed = WorkflowEvaluator.Evaluate(graph, kept.State, Context);
        Assert.Equal(new[] { Alice }, Output(allowed, "consent", "allowedUsers").Users);
        Assert.Empty(Output(allowed, "consent", "keptUsers").Users);
        Assert.Empty(allowed.NewNotifications);
    }

    [Fact]
    public void NoticeIdDoesNotAuthorizeAnotherRecipientOrAnotherRequestOrChangedTarget()
    {
        var result = WorkflowEvaluator.Evaluate(ConsentGraph(), new(), Context);
        var notification = result.NewNotifications.Single(n => n.UserId == Alice);
        WorkflowNotifications.InboxCreated(result.State, Context, notification.Id);
        var before = JsonSerializer.Serialize(result.State);
        Assert.Throws<QueueException>(() => WorkflowNotifications.Respond(result.State, Context, notification.Id, Bob, Answer.Yes));
        Assert.Throws<QueueException>(() => WorkflowNotifications.Respond(result.State, Context with { RequestId = Guid.NewGuid() }, notification.Id, Alice, Answer.Yes));
        Assert.Throws<QueueException>(() => WorkflowNotifications.Respond(result.State, Context with { TargetFingerprint = "different" }, notification.Id, Alice, Answer.Yes));
        Assert.Throws<QueueException>(() => WorkflowNotifications.Respond(result.State, Context with { ActiveAndUnclaimed = false }, notification.Id, Alice, Answer.Yes));
        Assert.Equal(before, JsonSerializer.Serialize(result.State));
    }

    [Fact]
    public void ChangedConsentScopePreservesOriginalAnswersButCannotReuseThemOrFireCounterLogic()
    {
        var graph = Extend(ConsentGraph(), [new("decoder", WorkflowNodeKind.Decoder) { Number = 1 }], [new("consent", "count", "decoder", "values")]);
        var first = WorkflowEvaluator.Evaluate(graph, new(), Context);
        foreach (var notice in first.NewNotifications) WorkflowNotifications.InboxCreated(first.State, Context, notice.Id);
        var aliceNotice = first.NewNotifications.Single(n => n.UserId == Alice);
        WorkflowNotifications.Respond(first.State, Context, aliceNotice.Id, Alice, Answer.Yes);
        var changed = graph with { Nodes = graph.Nodes.Select(n => n.Id == "users" ? n with { Users = [Alice] } : n).ToArray() };
        var result = WorkflowEvaluator.Evaluate(changed, first.State, Context);
        Assert.Equal(Answer.Yes, result.State.Consents["consent"].Recipients[Alice].Answer);
        Assert.Empty(Output(result, "consent", "allowedUsers").Users);
        Assert.Contains("replace this consent block", Output(result, "consent", "count").UnavailableReason);
        Assert.Null(Output(result, "decoder", "out").Boolean); Assert.Empty(result.NewNotifications);
    }

    [Theory]
    [InlineData(DecoderMode.Pulse, false)]
    [InlineData(DecoderMode.Step, true)]
    public void DecoderPulseLatchesAcrossRestartWhileStepRepeatsAtExactCount(DecoderMode mode, bool repeated)
    {
        var graph = Extend(ConsentGraph(),
            [new("decoder", WorkflowNodeKind.Decoder) { Number = 1, Mode = mode },
             new("reminder", WorkflowNodeKind.Notification) { NoticeKind = WorkflowNoticeKind.Consent, ConsentBlockId = "consent" }],
            [new("consent", "count", "decoder", "values"), new("start", "out", "reminder", "request"), new("users", "users", "reminder", "users")]);
        var first = WorkflowEvaluator.Evaluate(graph, new(), Context);
        foreach (var n in first.NewNotifications.Where(n => n.NodeId == "consent")) WorkflowNotifications.InboxCreated(first.State, Context, n.Id);
        var fired = WorkflowEvaluator.Evaluate(graph, first.State, Context);
        Assert.True(Output(fired, "decoder", "out").Boolean);
        var again = WorkflowEvaluator.Evaluate(graph, RoundTrip(fired.State), Context);
        Assert.Equal(repeated, Output(again, "decoder", "out").Boolean);
        foreach (var n in again.State.Notifications.Values.Where(n => n.NodeId == "reminder")) WorkflowNotifications.InboxCreated(again.State, Context, n.Id);
        Assert.False(Output(WorkflowEvaluator.Evaluate(graph, again.State, Context), "decoder", "out").Boolean);
    }

    [Fact]
    public void CosmeticChangesPreserveLatchesAndIntentsButSemanticChangesResetOnlyLatches()
    {
        var graph = Extend(ConsentGraph(), [new("decoder", WorkflowNodeKind.Decoder) { Number = 1 }], [new("consent", "count", "decoder", "values")]);
        var state = WorkflowEvaluator.Evaluate(graph, new(), Context).State;
        foreach (var n in state.Notifications.Values) WorkflowNotifications.InboxCreated(state, Context, n.Id);
        state = WorkflowEvaluator.Evaluate(graph, state, Context).State;
        var cosmetic = graph with { Nodes = graph.Nodes.Reverse().Select(n => n with { Name = "Renamed", Description = "New description", X = 42 }).ToArray(), Wires = graph.Wires.Reverse().ToArray() };
        Assert.False(Output(WorkflowEvaluator.Evaluate(cosmetic, state, Context), "decoder", "out").Boolean);
        var edited = graph with { Nodes = graph.Nodes.Select(n => n.Id == "decoder" ? n with { Mode = DecoderMode.Step } : n).ToArray() };
        var changed = WorkflowEvaluator.Evaluate(edited, state, Context);
        Assert.True(Output(changed, "decoder", "out").Boolean);
        Assert.Empty(changed.State.PulseLatches);
        Assert.Empty(changed.NewNotifications);
        Assert.Equal(2, changed.State.Notifications.Count);
    }

    [Theory]
    [InlineData("greater", 1)]
    [InlineData("equals", -1)]
    [InlineData("equals", 0.5)]
    public void DecoderRequiresAnExactNonnegativeIntegerCount(string comparison, double number)
    {
        var graph = Extend(ConsentGraph(), [new("decoder", WorkflowNodeKind.Decoder) { Operator = comparison, Number = number }], [new("consent", "count", "decoder", "values")]);
        Assert.Equal("InvalidWorkflowDecoder", Assert.Throws<QueueException>(() => WorkflowGraphRules.Validate(graph)).Code);
    }

    [Fact]
    public void PreviewDoesNotMutateSavedStateOrConsumePulseLatches()
    {
        var graph = Extend(ConsentGraph(), [new("decoder", WorkflowNodeKind.Decoder) { Number = 0 }], [new("consent", "count", "decoder", "values")]);
        var saved = new WorkflowRuntimeState(); var before = JsonSerializer.Serialize(saved);
        var preview = WorkflowEvaluator.Evaluate(graph, saved, Context with { Preview = true });
        Assert.True(Output(preview, "decoder", "out").Boolean);
        Assert.Empty(preview.NewNotifications);
        Assert.Equal(before, JsonSerializer.Serialize(preview.State));
        Assert.Equal(before, JsonSerializer.Serialize(saved));
        Assert.True(Output(WorkflowEvaluator.Evaluate(graph, saved, Context), "decoder", "out").Boolean);
    }

    [Fact]
    public void BooleanFanInIsOrWaitDoesNotVetoRemoveAndCancelWinsRegardlessOfNodeOrder()
    {
        var graph = new WorkflowGraph(1,
            [new("yes", WorkflowNodeKind.Boolean) { Value = true }, new("no", WorkflowNodeKind.Boolean),
             new("wait", WorkflowNodeKind.Wait), new("remove", WorkflowNodeKind.Remove)],
            [new("yes", "out", "wait", "in"), new("yes", "out", "remove", "in"), new("no", "out", "remove", "in")]);
        Assert.Equal(WorkflowOutcome.Remove, WorkflowEvaluator.Evaluate(graph, new(), Context).Outcome);
        graph = Extend(graph, [new("cancel", WorkflowNodeKind.Cancel)], [new("yes", "out", "cancel", "in")]);
        Assert.Equal(WorkflowOutcome.Cancel, WorkflowEvaluator.Evaluate(graph, new(), Context).Outcome);
        Assert.Equal(WorkflowOutcome.Cancel, WorkflowEvaluator.Evaluate(graph with { Nodes = graph.Nodes.Reverse().ToArray() }, new(), Context).Outcome);
    }

    [Fact]
    public void UnknownCannotQualifyThroughNotButIndependentTrueOrCanQualify()
    {
        var graph = new WorkflowGraph(1,
            [new("missing", WorkflowNodeKind.Fact) { Field = "provider.fact" }, new("not", WorkflowNodeKind.Not),
             new("yes", WorkflowNodeKind.Boolean) { Value = true }, new("remove", WorkflowNodeKind.Remove)],
            [new("missing", "value", "not", "in"), new("not", "out", "remove", "in")]);
        Assert.Equal(WorkflowOutcome.Pending, WorkflowEvaluator.Evaluate(graph, new(), Context).Outcome);
        graph = graph with { Wires = [.. graph.Wires, new("yes", "out", "remove", "in")] };
        Assert.Equal(WorkflowOutcome.Remove, WorkflowEvaluator.Evaluate(graph, new(), Context).Outcome);
    }

    [Fact]
    public void MissingPerUserMetadataCannotBecomeFalseThenTrueThroughNot()
    {
        var graph = new WorkflowGraph(1,
            [new("missing", WorkflowNodeKind.Fact) { Field = "provider.counts", FactType = WorkflowValueKind.UserNumbers },
             new("compare", WorkflowNodeKind.Condition) { Number = 0 }, new("not", WorkflowNodeKind.Not), new("remove", WorkflowNodeKind.Remove)],
            [new("missing", "value", "compare", "values"), new("compare", "out", "not", "in"), new("not", "out", "remove", "in")]);
        var result = WorkflowEvaluator.Evaluate(graph, new(), Context);
        Assert.Null(Output(result, "compare", "out").Boolean);
        Assert.Null(Output(result, "not", "out").Boolean);
        Assert.Equal(WorkflowOutcome.Pending, result.Outcome);
    }

    [Fact]
    public void DelayStartsOnAnyTrueAndResetsOnlyWhenAllFalse()
    {
        var graph = new WorkflowGraph(1,
            [new("a", WorkflowNodeKind.Fact) { Field = "a" }, new("b", WorkflowNodeKind.Fact) { Field = "b" }, new("delay", WorkflowNodeKind.Delay) { DelaySeconds = 60 }],
            [new("a", "value", "delay", "in"), new("b", "value", "delay", "in")]);
        WorkflowContext At(int seconds, bool? a, bool? b) => Context with { Now = Context.Now.AddSeconds(seconds), Facts = new Dictionary<string, WorkflowValue> { ["a"] = WorkflowValue.Bool(a), ["b"] = WorkflowValue.Bool(b) } };
        var started = WorkflowEvaluator.Evaluate(graph, new(), At(0, true, false));
        var halfway = WorkflowEvaluator.Evaluate(graph, RoundTrip(started.State), At(30, false, true));
        Assert.Equal(30d, Output(halfway, "delay", "elapsed").Number);
        Assert.Equal(30d, Output(halfway, "delay", "remaining").Number);
        var unknown = WorkflowEvaluator.Evaluate(graph, halfway.State, At(60, null, false));
        Assert.Null(Output(unknown, "delay", "out").Boolean);
        Assert.Single(unknown.State.DelayStarts);
        Assert.True(Output(WorkflowEvaluator.Evaluate(graph, unknown.State, At(61, false, true)), "delay", "out").Boolean);
        var reset = WorkflowEvaluator.Evaluate(graph, unknown.State, At(62, false, false));
        Assert.Empty(reset.State.DelayStarts);
    }

    [Fact]
    public void ArtworkRefreshUsesTheCommittedDelayWithoutStartingTimersOrPublishingNewActions()
    {
        var graph = new WorkflowGraph(1,
            [new("start", WorkflowNodeKind.Start), new("eligible", WorkflowNodeKind.Fact) { Field = "eligible" },
             new("delay", WorkflowNodeKind.Delay) { DelaySeconds = 60 }, new("remove", WorkflowNodeKind.Remove),
             new("poster", WorkflowNodeKind.Action) { ActionKind = WorkflowActionKind.UpdateArtwork, PresetId = "timer",
                 ArtworkInputs = [new("seconds", WorkflowValueKind.Number)] },
             new("other", WorkflowNodeKind.Action) { ActionKind = WorkflowActionKind.RestoreArtwork }],
            [new("eligible", "value", "delay", "in"), new("delay", "out", "remove", "in"),
             new("start", "out", "poster", "in"), new("delay", "remaining", "poster", "value-seconds"),
             new("start", "out", "other", "in")]);
        WorkflowContext At(int seconds, bool? eligible) => Context with
        {
            Now = Context.Now.AddSeconds(seconds),
            Facts = new Dictionary<string, WorkflowValue> { ["eligible"] = WorkflowValue.Bool(eligible) }
        };
        var committed = new HashSet<string> { "poster", "other" };
        var initial = new WorkflowRuntimeState();
        var withoutStart = WorkflowEvaluator.RefreshArtwork(graph, initial, At(20, true), committed);
        Assert.Empty(initial.DelayStarts);
        Assert.Empty(withoutStart.ActiveDelays);
        Assert.Equal("Unavailable", Assert.Single(withoutStart.Actions).ArtworkValues!["seconds"]);

        var saved = RoundTrip(WorkflowEvaluator.Evaluate(graph, initial, At(0, true)).State);
        var before = JsonSerializer.Serialize(saved);
        var halfway = WorkflowEvaluator.RefreshArtwork(graph, saved, At(30, true), committed);
        Assert.Equal(Context.Now.AddSeconds(60), halfway.ActiveDelays["delay"]);
        Assert.Equal("30", Assert.Single(halfway.Actions).ArtworkValues!["seconds"]);
        var unknown = WorkflowEvaluator.RefreshArtwork(graph, saved, At(45, null), committed);
        Assert.Empty(unknown.ActiveDelays);
        Assert.Equal("Unavailable", Assert.Single(unknown.Actions).ArtworkValues!["seconds"]);
        var finished = WorkflowEvaluator.RefreshArtwork(graph, saved, At(61, true), committed);
        Assert.Equal("0", Assert.Single(finished.Actions).ArtworkValues!["seconds"]);
        Assert.Equal(before, JsonSerializer.Serialize(saved));
    }

    [Fact]
    public void UserFanInUnionsWithoutDuplicates()
    {
        var graph = Extend(ConsentGraph(), [new("more", WorkflowNodeKind.Users) { Users = [Alice] }], [new("more", "users", "consent", "users")]);
        var result = WorkflowEvaluator.Evaluate(graph, new(), Context);
        Assert.Equal(2, result.NewNotifications.Length);
    }

    [Fact]
    public void ImmediateLoopsAndInvalidTypesAreRejectedWhileStateFeedbackIsAllowed()
    {
        var graph = Extend(ConsentGraph(), [new("decoder", WorkflowNodeKind.Decoder) { Number = 1 }],
            [new("consent", "count", "decoder", "values"), new("decoder", "out", "consent", "request")]);
        WorkflowGraphRules.Validate(graph);
        var loop = new WorkflowGraph(1, [new("a", WorkflowNodeKind.Or), new("b", WorkflowNodeKind.Or)],
            [new("a", "out", "b", "in"), new("b", "out", "a", "in")]);
        Assert.Equal("ImmediateWorkflowLoop", Assert.Throws<QueueException>(() => WorkflowGraphRules.Validate(loop)).Code);
        var invalid = graph with { Wires = [.. graph.Wires, new("consent", "seenAt", "decoder", "values")] };
        Assert.Equal("InvalidWorkflowWire", Assert.Throws<QueueException>(() => WorkflowGraphRules.Validate(invalid)).Code);
    }

    [Fact]
    public void UnsupportedImportsAreInspectableButCannotExecute()
    {
        var graph = new WorkflowGraph(1, [new("unsupported", WorkflowNodeKind.Unsupported) { UnsupportedPayload = "upstream-field" }], []);
        WorkflowGraphRules.Validate(graph, executable: false);
        Assert.Equal("UnresolvedWorkflowBlock", Assert.Throws<QueueException>(() => WorkflowEvaluator.Evaluate(graph, new(), Context)).Code);
    }

    [Fact]
    public void EntryPointsUseSpecificityThenGroupPriorityWithNoPermissiveFallback()
    {
        var config = new WorkflowConfiguration
        {
            Handlers = [new("handler", "Handler", true, ConsentGraph())],
            EntryPoints = [new("default", "handler", EntryPointKind.Default, 1000), new("admin", "handler", EntryPointKind.Property, 1) { Property = "administrator" },
                new("group", "handler", EntryPointKind.Property, 2) { Property = "group:staff" }, new("alice", "handler", EntryPointKind.Users, 0) { Users = [Alice] },
                new("member", "handler", EntryPointKind.Property, 3) { Property = "non-administrator" }]
        };
        Assert.Equal("alice", WorkflowGraphRules.SelectEntryPoint(config, new(Alice, true, true), new HashSet<string> { "group:staff" })!.Id);
        Assert.Equal("group", WorkflowGraphRules.SelectEntryPoint(config, new(Bob, true, true), new HashSet<string> { "group:staff" })!.Id);
        Assert.Equal("admin", WorkflowGraphRules.SelectEntryPoint(config, new(Bob, true, true), new HashSet<string>())!.Id);
        Assert.Equal("member", WorkflowGraphRules.SelectEntryPoint(config, new(Bob, true), new HashSet<string>())!.Id);
        Assert.Null(WorkflowGraphRules.SelectEntryPoint(config, new(Alice, false, true), new HashSet<string>()));
        config.EntryPoints = [];
        Assert.Null(WorkflowGraphRules.SelectEntryPoint(config, new(Alice, true, true), new HashSet<string>()));
    }

    [Fact]
    public void RetryBackoffIsBoundedSupportsRetryAfterAndDoesNotIncrementCounter()
    {
        var state = WorkflowEvaluator.Evaluate(ConsentGraph(), new(), Context).State;
        var id = state.Notifications.Values.First().Id;
        WorkflowNotifications.RetryLater(state, Context, id, 1);
        Assert.Equal(Context.Now.AddSeconds(5), state.Notifications[id.ToString("D")].NextAttemptAt);
        Assert.All(Output(WorkflowEvaluator.Evaluate(ConsentGraph(), state, Context), "consent", "count").UserNumbers.Values,
            count => Assert.Equal(0d, count));
        WorkflowNotifications.RetryLater(state, Context, id, 1, TimeSpan.FromSeconds(120));
        Assert.Equal(Context.Now.AddSeconds(120), state.Notifications[id.ToString("D")].NextAttemptAt);
        Assert.DoesNotContain(WorkflowNotifications.Due(state, Context), n => n.Id == id);
        Assert.Contains(WorkflowNotifications.Due(state, Context with { Now = Context.Now.AddMinutes(2) }), n => n.Id == id);
        WorkflowNotifications.InboxCreated(state, Context, id);
        WorkflowNotifications.RetryLater(state, Context, id, 1);
        Assert.Null(state.Notifications[id.ToString("D")].NextAttemptAt);
    }

    [Fact]
    public void OnlyConfirmedNoticeReceiptsSupplyCountAndSeenAcrossReload()
    {
        var graph = ConsentGraph();
        var saved = WorkflowEvaluator.Evaluate(graph, new(), Context).State;
        var obsolete = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(saved))!;
        var recipient = obsolete["Consents"]!["consent"]!["Recipients"]![Alice.ToString("D")]!;
        recipient["NotificationCount"] = 42;
        recipient["SeenAt"] = Context.Now.ToString("O");
        saved = JsonSerializer.Deserialize<WorkflowRuntimeState>(obsolete.ToJsonString())!;
        var pending = WorkflowEvaluator.Evaluate(graph, saved, Context);
        Assert.Equal(0d, Output(pending, "consent", "count").UserNumbers[Alice]);
        Assert.False(Output(pending, "consent", "seen").UserBooleans[Alice]);
        var notice = saved.Notifications.Values.Single(n => n.UserId == Alice);
        WorkflowNotifications.ObserveInbox(saved, Context, notice.Id, Context.Now, Context.Now);
        var confirmed = WorkflowEvaluator.Evaluate(graph, RoundTrip(saved), Context);
        Assert.Equal(1d, Output(confirmed, "consent", "count").UserNumbers[Alice]);
        Assert.Equal(Context.Now, Output(confirmed, "consent", "seenAt").UserDates[Alice]);
        Assert.Empty(Output(confirmed, "consent", "allowedUsers").Users);
    }
}
