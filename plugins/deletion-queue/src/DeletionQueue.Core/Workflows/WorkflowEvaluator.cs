using System.Text.Json;

namespace DeletionQueue.Core.Workflows;

/// <summary>
/// Pure, bounded evaluation. The caller atomically commits returned state/intents;
/// no provider calls, deletion or notification delivery occur inside evaluation.
/// </summary>
public static class WorkflowEvaluator
{
    public static WorkflowEvaluation Evaluate(WorkflowGraph graph, WorkflowRuntimeState saved, WorkflowContext context) =>
        Evaluate(graph, saved, context, null, false);

    public static (WorkflowPresentationAction[] Actions, IReadOnlyDictionary<string, DateTimeOffset> ActiveDelays)
        RefreshArtwork(WorkflowGraph graph, WorkflowRuntimeState saved, WorkflowContext context, IReadOnlySet<string> committedArtwork)
    {
        var preview = Evaluate(graph, saved, context with { Preview = true }, null, true, committedArtwork);
        return (preview.PresentationActions, preview.Outcome == WorkflowOutcome.Cancel
            ? new Dictionary<string, DateTimeOffset>() : preview.ActiveArtworkDelays);
    }

    internal static WorkflowEvaluation Evaluate(WorkflowGraph graph, WorkflowRuntimeState saved, WorkflowContext context,
        IReadOnlySet<string>? replayPulses, bool continuation, IReadOnlySet<string>? committedArtwork = null)
    {
        WorkflowGraphRules.Validate(graph);
        ValidateState(saved, context);
        if (!context.ActiveAndUnclaimed) throw new QueueException("WorkflowNotMutable");
        var state = JsonSerializer.Deserialize<WorkflowRuntimeState>(JsonSerializer.SerializeToUtf8Bytes(saved))!;
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        state.RequestId = context.RequestId;
        state.TargetFingerprint = context.TargetFingerprint;
        var fingerprint = WorkflowGraphRules.ExecutionFingerprint(graph);
        if (state.ExecutionFingerprint != fingerprint)
        {
            replayPulses = null;
            state.PulseLatches.Clear();
            // A condition edit must not inherit a previously satisfied timer.
            state.DelayStarts.Clear();
            state.ExecutionFingerprint = fingerprint;
        }
        var nodes = graph.Nodes.ToDictionary(n => n.Id);
        var outputs = new Dictionary<string, Dictionary<string, WorkflowValue>>();
        var activeDelays = new Dictionary<string, DateTimeOffset>();
        var newNotices = new List<WorkflowNotificationIntent>();
        var consentScopes = new Dictionary<string, string>(StringComparer.Ordinal);
        var consentReceipts = WorkflowNotifications.ConsentReceipts(state);
        string ConsentScope(string block)
        {
            if (!consentScopes.TryGetValue(block, out var scope)) consentScopes[block] = scope = WorkflowGraphRules.ConsentScopeFingerprint(graph, block);
            return scope;
        }

        WorkflowValue Input(WorkflowNode node, string port)
        {
            var kind = WorkflowGraphRules.Inputs(node)[port];
            var values = graph.Wires.Where(w => w.To == node.Id && w.Input == port).Select(w =>
            {
                var source = nodes[w.From];
                var value = EvaluateNode(source)[w.Output];
                return committedArtwork is not null && port.StartsWith("value-", StringComparison.Ordinal) &&
                    source.Kind == WorkflowNodeKind.Delay && !activeDelays.ContainsKey(source.Id) ? Unavailable(kind) : value;
            }).ToArray();
            return Merge(kind, values);
        }

        Dictionary<string, WorkflowValue> EvaluateNode(WorkflowNode node)
        {
            if (outputs.TryGetValue(node.Id, out var existing)) return existing;
            Dictionary<string, WorkflowValue> result;
            switch (node.Kind)
            {
                case WorkflowNodeKind.Start:
                    result = new() { ["out"] = WorkflowValue.Bool(true) }; break;
                case WorkflowNodeKind.Boolean:
                    result = new() { ["out"] = WorkflowValue.Bool(node.Value) }; break;
                case WorkflowNodeKind.Literal:
                    result = new() { ["value"] = new WorkflowValue(node.FactType) { Boolean = node.Value, Number = node.Number, Date = node.Date, Text = node.Text } }; break;
                case WorkflowNodeKind.Users:
                    result = new() { ["users"] = WorkflowValue.UserList(node.Users.Where(u => context.EligibleRecipients is null || context.EligibleRecipients.Contains(u))) with
                        { UnavailableReason = context.EligibleRecipients is not null && node.Users.Any(u => !context.EligibleRecipients.Contains(u)) ? "Some native recipients are unavailable" : null } }; break;
                case WorkflowNodeKind.Fact:
                    var fact = context.Facts.GetValueOrDefault(node.Field!);
                    if (fact is not null && fact.Kind == node.FactType) ValidateValue(fact);
                    result = new() { ["value"] = fact is not null && fact.Kind == node.FactType ? fact : Unavailable(node.FactType) }; break;
                case WorkflowNodeKind.And:
                    var operands = graph.Wires.Where(w => w.To == node.Id).Select(w => EvaluateNode(nodes[w.From])[w.Output])
                        .Select(v => v.UnavailableReason is null ? v.Boolean : null).ToArray();
                    result = new() { ["out"] = WorkflowValue.Bool(operands.Contains(false) ? false : operands.All(v => v == true) ? true : null) }; break;
                case WorkflowNodeKind.Xor:
                    result = new() { ["out"] = WorkflowValue.Bool(BooleanSignals.ExactlyOne(graph.Wires.Where(w => w.To == node.Id)
                        .Select(w => EvaluateNode(nodes[w.From])[w.Output]).Select(v => v.UnavailableReason is null ? v.Boolean : null))) }; break;
                case WorkflowNodeKind.Or:
                case WorkflowNodeKind.Remove:
                case WorkflowNodeKind.Cancel:
                case WorkflowNodeKind.Wait:
                case WorkflowNodeKind.Action:
                    result = new() { ["out"] = Input(node, "in") }; break;
                case WorkflowNodeKind.Not:
                    result = new() { ["out"] = WorkflowValue.Bool(!Input(node, "in").Boolean) }; break;
                case WorkflowNodeKind.Consent:
                    var consentUsers = Input(node, "users");
                    result = ConsentOutputs(state, node.Id, consentUsers.Users, context.TargetFingerprint, ConsentScope(node.Id), consentReceipts);
                    if (consentUsers.UnavailableReason is not null)
                        foreach (var port in result.Keys.ToArray()) result[port] = result[port] with { UnavailableReason = "Incomplete consent recipient input" };
                    break;
                case WorkflowNodeKind.Notification:
                    var notificationUsers = Input(node, "users");
                    var recipients = notificationUsers.Users;
                    result = new() { ["sent"] = WorkflowValue.Bool(notificationUsers.UnavailableReason is not null ? null : recipients.Length > 0 && recipients.All(u =>
                        state.Notifications.TryGetValue(WorkflowGraphRules.NotificationId(context.RequestId, node.Id, u, state.NoticeNamespace).ToString("D"), out var notice) && notice.InboxCreatedAt is not null)) }; break;
                case WorkflowNodeKind.Condition:
                    if (WorkflowConditions.IsMediaLastPlayed(node))
                    {
                        var selectedUsers = Input(node, "users");
                        var userDates = new WorkflowValue(WorkflowValueKind.UserDates)
                        {
                            UserDates = selectedUsers.Users.ToDictionary(id => id, _ => (DateTimeOffset?)null),
                            UnavailableReason = selectedUsers.UnavailableReason
                        };
                        result = WorkflowConditions.Evaluate(node, userDates, null, context.Now, context.MediaLastPlayed);
                    }
                    else result = WorkflowConditions.Evaluate(node, Input(node, "values"), node.CompareWithInput ? Input(node, "reference") : null, context.Now);
                    break;
                case WorkflowNodeKind.Decoder:
                    var numberInput = Input(node, "values");
                    var numbers = numberInput.UserNumbers;
                    var results = new Dictionary<Guid, bool?>();
                    foreach (var (user, number) in numbers.OrderBy(p => p.Key))
                    {
                        bool? matches = number is null || numberInput.UnavailableReason is not null ? null : node.Operator switch
                        {
                            "equals" => number == node.Number,
                            "greater" => number > node.Number,
                            "less" => number < node.Number,
                            _ => null
                        };
                        if (node.Mode == DecoderMode.Pulse && matches == true)
                        {
                            var key = $"{node.Id}:{user:D}";
                            if (state.PulseLatches.Contains(key)) matches = replayPulses?.Contains(key) == true;
                            else if (continuation) matches = null;
                            else state.PulseLatches.Add(key);
                            if (matches == true) emitted.Add(key);
                        }
                        results[user] = matches;
                    }
                    var anyMatched = Or(results.Values);
                    result = new()
                    {
                        ["out"] = WorkflowValue.Bool(anyMatched == true ? true : numberInput.UnavailableReason is not null ? null : anyMatched),
                        ["values"] = new(WorkflowValueKind.UserBooleans) { UserBooleans = results, UnavailableReason = numberInput.UnavailableReason },
                        ["users"] = WorkflowValue.UserList(results.Where(p => p.Value == true).Select(p => p.Key)) with { UnavailableReason = numberInput.UnavailableReason },
                        ["unmatchedUsers"] = WorkflowValue.UserList(results.Where(p => p.Value == false).Select(p => p.Key)) with { UnavailableReason = numberInput.UnavailableReason }
                    }; break;
                case WorkflowNodeKind.Delay:
                    var delayInput = Input(node, "in");
                    var active = delayInput.Boolean;
                    if (active == false) state.DelayStarts.Remove(node.Id);
                    else if (active == true) state.DelayStarts.TryAdd(node.Id, context.Now);
                    if (committedArtwork is not null && active == true && delayInput.UnavailableReason is null &&
                        fingerprint == saved.ExecutionFingerprint && saved.DelayStarts.TryGetValue(node.Id, out var committedStart) &&
                        committedStart <= context.Now)
                        activeDelays[node.Id] = committedStart.AddSeconds(node.DelaySeconds);
                    var elapsed = state.DelayStarts.TryGetValue(node.Id, out var start) ? Math.Max(0, (context.Now - start).TotalSeconds) : 0;
                    result = new()
                    {
                        ["out"] = WorkflowValue.Bool(active is null ? null : active == true && elapsed >= node.DelaySeconds),
                        ["elapsed"] = WorkflowValue.Numeric(elapsed),
                        ["remaining"] = WorkflowValue.Numeric(Math.Max(0, node.DelaySeconds - elapsed))
                    }; break;
                default: throw new QueueException("UnresolvedWorkflowBlock");
            }
            outputs[node.Id] = result;
            return result;
        }

        foreach (var node in graph.Nodes) EvaluateNode(node);
        // Side-effect intents are gathered after every branch is resolved. They cannot
        // recursively change outputs or counters within this evaluation.
        var cancel = graph.Nodes.Any(n => n.Kind == WorkflowNodeKind.Cancel && outputs[n.Id]["out"].Boolean == true);
        var remove = graph.Nodes.Any(n => (n.Kind == WorkflowNodeKind.Remove || n is { Kind: WorkflowNodeKind.Action, ActionKind: WorkflowActionKind.RemoveMedia })
            && outputs[n.Id]["out"] is { Boolean: true, UnavailableReason: null });
        var presentation = cancel ? [] : graph.Nodes
            .Where(n => n.Kind == WorkflowNodeKind.Action && (committedArtwork is null
                ? n.ActionKind != WorkflowActionKind.RemoveMedia && outputs[n.Id]["out"] is { Boolean: true, UnavailableReason: null }
                : n.ActionKind == WorkflowActionKind.UpdateArtwork && committedArtwork.Contains(n.Id)))
             .Select(n => new WorkflowPresentationAction(n.Id, n.ActionKind!.Value, n.CollectionId)
             {
                 ArtworkValues = n.ActionKind != WorkflowActionKind.UpdateArtwork ? null :
                     (n.ArtworkInputs ?? []).ToDictionary(input => input.Name, input => ArtworkInput.Format(Input(n, "value-" + input.Name)))
             }).ToArray();
        if (!cancel)
        {
            foreach (var node in graph.Nodes.Where(n => n.Kind is WorkflowNodeKind.Consent or WorkflowNodeKind.Notification))
            {
                if (Input(node, "request").Boolean != true) continue;
                var users = Input(node, "users").Users;
                var block = node.Kind == WorkflowNodeKind.Consent ? node.Id : node.ConsentBlockId;
                var kind = node.Kind == WorkflowNodeKind.Consent ? WorkflowNoticeKind.Consent : node.NoticeKind;
                if (kind == WorkflowNoticeKind.Consent)
                {
                    var expected = Input(nodes[block!], "users").Users.ToHashSet();
                    users = users.Where(expected.Contains).ToArray();
                    state.Consents.TryAdd(block!, new());
                    foreach (var user in users)
                         state.Consents[block!].Recipients.TryAdd(user, new() { TargetFingerprint = context.TargetFingerprint, ScopeFingerprint = ConsentScope(block!) });
                }
                foreach (var user in users)
                {
                    var id = WorkflowGraphRules.NotificationId(context.RequestId, node.Id, user, state.NoticeNamespace);
                    var intent = new WorkflowNotificationIntent(id, context.RequestId, node.Id, kind == WorkflowNoticeKind.Consent ? block : null,
                         user, kind, node.Text, context.TargetFingerprint) { CreatedAt = context.Now, ExecutionFingerprint = fingerprint,
                             ConsentScopeFingerprint = kind == WorkflowNoticeKind.Consent ? ConsentScope(block!) : "" };
                    if (state.Notifications.TryAdd(id.ToString("D"), intent)) newNotices.Add(intent);
                }
            }
        }
        ValidateState(state, context);
        return new(context.Preview ? JsonSerializer.Deserialize<WorkflowRuntimeState>(JsonSerializer.SerializeToUtf8Bytes(saved))! : state,
            cancel ? WorkflowOutcome.Cancel : remove ? WorkflowOutcome.Remove : WorkflowOutcome.Pending,
             graph.Nodes.Select(n => new WorkflowNodeTrace(n.Id, outputs[n.Id], outputs[n.Id].Values.Any(UnavailableValue) ? "unavailable" :
                 n.Kind is WorkflowNodeKind.Consent or WorkflowNodeKind.Notification ? "notification-state" : "evaluated")).ToArray(), context.Preview ? [] : newNotices.ToArray())
         {
              EmittedPulses = emitted.Order(StringComparer.Ordinal).ToArray(),
              PresentationActions = presentation,
              ActiveArtworkDelays = activeDelays,
            RecipientsByNode = graph.Nodes.Where(n => n.Kind is WorkflowNodeKind.Consent or WorkflowNodeKind.Notification).ToDictionary(n => n.Id,
                n => Input(n, "users") is { UnavailableReason: null } users ? users.Users : [])
        };
    }

    private static Dictionary<string, WorkflowValue> ConsentOutputs(WorkflowRuntimeState state, string block, Guid[] users, string target, string scope,
        IReadOnlyDictionary<(string Block, Guid User, string Scope), (int Count, DateTimeOffset? SeenAt)> receipts)
    {
        var recipients = state.Consents.GetValueOrDefault(block)?.Recipients ?? [];
        WorkflowRecipientState? Recipient(Guid user) => recipients.GetValueOrDefault(user) is { } value && value.TargetFingerprint == target && value.ScopeFingerprint == scope ? value : null;
        (int Count, DateTimeOffset? SeenAt) Receipt(Guid user) => Recipient(user) is null ? default : receipts.GetValueOrDefault((block, user, scope));
        Guid[] Select(Func<WorkflowRecipientState?, bool> predicate) => users.Where(u => predicate(Recipient(u))).ToArray();
        var outputs = new Dictionary<string, WorkflowValue>
        {
            ["requested"] = WorkflowValue.Bool(users.Length > 0 && users.All(u => Receipt(u).Count > 0)),
            ["requestedUsers"] = WorkflowValue.UserList(users.Where(u => Receipt(u).Count > 0)),
            ["pendingUsers"] = WorkflowValue.UserList(Select(r => r?.Answer is null)),
            ["allowedUsers"] = WorkflowValue.UserList(Select(r => r?.Answer == Answer.Yes)),
            ["keptUsers"] = WorkflowValue.UserList(Select(r => r?.Answer == Answer.No)),
            ["seenUsers"] = WorkflowValue.UserList(users.Where(u => Receipt(u).SeenAt is not null)),
            ["unseenUsers"] = WorkflowValue.UserList(users.Where(u => Receipt(u).SeenAt is null)),
            ["seen"] = new(WorkflowValueKind.UserBooleans) { UserBooleans = users.ToDictionary(u => u, u => (bool?)(Receipt(u).SeenAt is not null)) },
            ["seenAt"] = new(WorkflowValueKind.UserDates) { UserDates = users.ToDictionary(u => u, u => Receipt(u).SeenAt) },
            ["count"] = new(WorkflowValueKind.UserNumbers) { UserNumbers = users.ToDictionary(u => u, u => (double?)Receipt(u).Count) }
        };
        if (users.Any(u => recipients.GetValueOrDefault(u) is { } old && old.ScopeFingerprint != scope))
            foreach (var port in outputs.Keys.ToArray()) outputs[port] = outputs[port] with { UnavailableReason = "Consent scope changed. Original answers/notices are retained; replace this consent block to request fresh answers." };
        return outputs;
    }

    private static WorkflowValue Merge(WorkflowValueKind kind, WorkflowValue[] values)
    {
        if (values.Any(v => v.Kind != kind)) throw new QueueException("InvalidWorkflowValue");
        if (kind == WorkflowValueKind.Boolean) return WorkflowValue.Bool(Or(values.Select(v => v.UnavailableReason is not null ? null : v.Boolean)));
        if (kind == WorkflowValueKind.Users)
        {
            var users = values.SelectMany(v => v.Users).Distinct().ToArray();
            if (users.Length > WorkflowGraphRules.MaximumRecipients) throw new QueueException("WorkflowRecipientLimit");
            return WorkflowValue.UserList(users) with
            {
                UnavailableReason = values.Any(v => v.UnavailableReason is not null || v.UnknownIdentity) ? "Some user inputs are unavailable" : null,
                UnknownIdentity = users.Length == 0 && values.Length > 0 &&
                    values.All(v => v.UnknownIdentity && v.UnavailableReason is null)
            };
        }
        if (kind == WorkflowValueKind.UserNumbers)
        {
            var merged = new Dictionary<Guid, double?>();
            foreach (var group in values.SelectMany(v => v.UserNumbers).GroupBy(p => p.Key))
            {
                var candidates = group.Select(p => p.Value).Distinct().ToArray();
                merged[group.Key] = candidates.Length == 1 ? candidates[0] : null;
            }
            if (merged.Count > WorkflowGraphRules.MaximumRecipients) throw new QueueException("WorkflowRecipientLimit");
            return new(kind) { UserNumbers = merged, UnavailableReason = values.Any(v => v.UnavailableReason is not null) ? "Some user inputs are unavailable" : null };
        }
        if (kind == WorkflowValueKind.UserBooleans)
        {
            var merged = values.SelectMany(v => v.UserBooleans).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => Or(g.Select(p => p.Value)));
            if (merged.Count > WorkflowGraphRules.MaximumRecipients) throw new QueueException("WorkflowRecipientLimit");
            return new(kind) { UserBooleans = merged, UnavailableReason = values.Any(v => v.UnavailableReason is not null) ? "Some user inputs are unavailable" : null };
        }
        if (kind == WorkflowValueKind.UserDates)
        {
            var groups = values.SelectMany(v => v.UserDates).GroupBy(p => p.Key).ToArray();
            if (groups.Length > WorkflowGraphRules.MaximumRecipients) throw new QueueException("WorkflowRecipientLimit");
            var merged = new Dictionary<Guid, DateTimeOffset?>();
            foreach (var group in groups)
                if (group.Select(pair => pair.Value).Distinct().ToArray() is { Length: 1 } unique)
                    merged[group.Key] = unique[0];
            return new(kind) { UserDates = merged,
                UnavailableReason = merged.Count != groups.Length || values.Any(v => v.UnavailableReason is not null)
                    ? "Some user inputs are unavailable" : null };
        }
        if (values.Length == 0 || values.Any(v => v.UnavailableReason is not null)) return Unavailable(kind);
        var same = kind switch
        {
            WorkflowValueKind.Number => values.Select(v => v.Number).Distinct().Count() == 1,
            WorkflowValueKind.Date => values.Select(v => v.Date).Distinct().Count() == 1,
            WorkflowValueKind.Text => values.Select(v => v.Text).Distinct(StringComparer.Ordinal).Count() == 1,
            _ => false
        };
        return same ? values[0] : Unavailable(kind);
    }

    private static bool? Or(IEnumerable<bool?> values)
    {
        var array = values.ToArray();
        return array.Contains(true) ? true : array.Contains(null) ? null : false;
    }

    private static WorkflowValue Unavailable(WorkflowValueKind kind) => new(kind) { UnavailableReason = "Metadata unavailable; not affirmative evidence" };
    private static bool UnavailableValue(WorkflowValue value) => value.UnavailableReason is not null ||
        value.Kind == WorkflowValueKind.Boolean && value.Boolean is null ||
        value.Kind == WorkflowValueKind.Number && value.Number is null || value.Kind == WorkflowValueKind.Date && value.Date is null ||
        value.Kind == WorkflowValueKind.Text && value.Text is null ||
        value.UserBooleans.Values.Any(v => v is null) || value.UserNumbers.Values.Any(v => v is null) || value.UserDates.Values.Any(v => v is null);

    private static void ValidateValue(WorkflowValue value)
    {
        if (value.Users is null || value.UserNumbers is null || value.UserDates is null || value.UserBooleans is null ||
            value.Users.Length > WorkflowGraphRules.MaximumRecipients || value.UserNumbers.Count > WorkflowGraphRules.MaximumRecipients ||
            value.UserDates.Count > WorkflowGraphRules.MaximumRecipients || value.UserBooleans.Count > WorkflowGraphRules.MaximumRecipients ||
            value.Users.Contains(Guid.Empty) || value.UserNumbers.ContainsKey(Guid.Empty) || value.UserDates.ContainsKey(Guid.Empty) ||
            value.UserBooleans.ContainsKey(Guid.Empty) || value.Text?.Length > 4000 || value.Number is { } number && !double.IsFinite(number) ||
            value.UserNumbers.Values.Any(v => v is { } n && !double.IsFinite(n))) throw new QueueException("InvalidWorkflowValue");
    }

    public static void ValidateState(WorkflowRuntimeState state, WorkflowContext context)
    {
        if (context.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(context.TargetFingerprint) || context.TargetFingerprint.Length > 256 ||
            state is null || state.Version != 1 || state.RequestId != Guid.Empty && state.RequestId != context.RequestId ||
            state.TargetFingerprint is null || state.TargetFingerprint.Length > 0 && state.TargetFingerprint != context.TargetFingerprint ||
            state.ExecutionFingerprint is null || state.ExecutionFingerprint.Length > 64 ||
            state.NoticeNamespace is null || state.NoticeNamespace.Length > 0 && !WorkflowGraphRules.Identifier(state.NoticeNamespace) ||
            state.Consents is null || state.PulseLatches is null || state.DelayStarts is null || state.Notifications is null ||
            state.Consents.Count > WorkflowGraphRules.MaximumNodes || state.Notifications.Count > WorkflowGraphRules.MaximumNodes * WorkflowGraphRules.MaximumRecipients ||
            state.PulseLatches.Count > WorkflowGraphRules.MaximumNodes * WorkflowGraphRules.MaximumRecipients || state.DelayStarts.Count > WorkflowGraphRules.MaximumNodes ||
            state.Consents.Any(p => !WorkflowGraphRules.Identifier(p.Key) || p.Value is null || p.Value.Recipients is null ||
                p.Value.Recipients.Count > WorkflowGraphRules.MaximumRecipients || p.Value.Recipients.Any(r => r.Key == Guid.Empty || r.Value is null ||
                     r.Value.ScopeFingerprint is not { Length: 64 } || r.Value.TargetFingerprint != context.TargetFingerprint || r.Value.Answer is { } answer && !Enum.IsDefined(answer))) ||
            state.Notifications.Any(p => p.Value is null || p.Key != p.Value.Id.ToString("D") || p.Value.RequestId != context.RequestId ||
                p.Value.TargetFingerprint != context.TargetFingerprint || p.Value.UserId == Guid.Empty || !WorkflowGraphRules.Identifier(p.Value.NodeId) ||
                !Enum.IsDefined(p.Value.Kind) || p.Value.Text is null || p.Value.Text.Length > 2000 || p.Value.Title is null || p.Value.Title.Length > 200 || p.Value.Attempts < 0 ||
                p.Value.ExecutionFingerprint is not { Length: 64 } || p.Value.ConsentScopeFingerprint is null ||
                (p.Value.Kind == WorkflowNoticeKind.Consent ? p.Value.ConsentScopeFingerprint.Length != 64 : p.Value.ConsentScopeFingerprint.Length != 0) ||
                p.Value.Id != WorkflowGraphRules.NotificationId(context.RequestId, p.Value.NodeId, p.Value.UserId, state.NoticeNamespace) ||
                p.Value.Kind == WorkflowNoticeKind.Consent && (p.Value.ConsentBlockId is null || !state.Consents.TryGetValue(p.Value.ConsentBlockId, out var consent) || !consent.Recipients.ContainsKey(p.Value.UserId))))
            throw new QueueException("InvalidWorkflowState");
    }
}
