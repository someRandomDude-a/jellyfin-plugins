namespace DeletionQueue.Core.Workflows;

public static class WorkflowConditions
{
    public const string MediaLastPlayed = "media.lastPlayedByUser";
    public static bool IsMediaLastPlayed(WorkflowNode node) =>
        node.Kind == WorkflowNodeKind.Condition && node.Field == MediaLastPlayed;

    public static string[] Operators(WorkflowValueKind type) => type switch
    {
        WorkflowValueKind.Boolean or WorkflowValueKind.UserBooleans => ["equals", "not-equals"],
        WorkflowValueKind.Text => ["equals", "not-equals", "contains", "empty", "not-empty"],
        WorkflowValueKind.Users => ["equals", "not-equals", "contains-all", "empty", "not-empty", "is-unknown"],
        WorkflowValueKind.Date or WorkflowValueKind.UserDates => ["equals", "not-equals", "before", "after", "older-days", "newer-days", "is-unknown"],
        _ => ["equals", "not-equals", "greater", "less"]
    };

    public static Dictionary<string, WorkflowValue> Evaluate(WorkflowNode node, WorkflowValue input, WorkflowValue? reference, DateTimeOffset now,
        IReadOnlyDictionary<Guid, DateTimeOffset?>? mediaLastPlayed = null)
    {
        if (input.Kind != node.InputType || node.Operator == "is-unknown" && (node.CompareWithInput || reference is not null) ||
            reference is not null && reference.Kind != (node.Operator is "older-days" or "newer-days" ? WorkflowValueKind.Number : input.Kind)) throw new QueueException("InvalidWorkflowValue");
        var ageDays = node.CompareWithInput ? reference?.Number : node.Number;
        bool? Number(double? actual, double? expected) => actual is null || expected is null ? null : node.Operator switch
        {
            "equals" => actual == expected, "not-equals" => actual != expected, "greater" => actual > expected, "less" => actual < expected, _ => null
        };
        bool? Boolean(bool? actual, bool? expected) => actual is null || expected is null ? null : node.Operator == "equals" ? actual == expected : node.Operator == "not-equals" ? actual != expected : null;
        bool? Date(DateTimeOffset? actual, DateTimeOffset? expected) => node.Operator == "is-unknown" ? actual is null : actual is null ? null : node.Operator switch
        {
            "older-days" => ageDays is null or < 0 or > 36500 || !double.IsFinite(ageDays.Value) ? null : actual < now.AddDays(-ageDays.Value),
            "newer-days" => ageDays is null or < 0 or > 36500 || !double.IsFinite(ageDays.Value) ? null : actual >= now.AddDays(-ageDays.Value),
            "equals" => expected is null ? null : actual == expected, "not-equals" => expected is null ? null : actual != expected,
            "before" => expected is null ? null : actual < expected, "after" => expected is null ? null : actual > expected, _ => null
        };
        var results = new Dictionary<Guid, bool?>();
        bool? output;
        switch (input.Kind)
        {
            case WorkflowValueKind.UserNumbers:
                foreach (var (user, value) in input.UserNumbers) results[user] = Number(value, node.CompareWithInput ? reference?.UserNumbers.GetValueOrDefault(user) : node.Number);
                output = Any(results.Values); break;
            case WorkflowValueKind.UserBooleans:
                foreach (var (user, value) in input.UserBooleans) results[user] = Boolean(value, node.CompareWithInput ? reference?.UserBooleans.GetValueOrDefault(user) : node.Value);
                output = Any(results.Values); break;
            case WorkflowValueKind.UserDates:
                if (IsMediaLastPlayed(node))
                {
                    foreach (var user in input.UserDates.Keys)
                    {
                        results[user] = mediaLastPlayed is not null && mediaLastPlayed.TryGetValue(user, out var observed)
                            ? Date(observed, node.Date) : null;
                    }
                    output = results.Count == 0 || results.Values.Contains(false) ? false :
                        results.Values.Contains(null) ? null : true;
                    if (input.UnavailableReason is not null && !results.Values.Contains(false)) output = null;
                    break;
                }
                foreach (var (user, value) in input.UserDates) results[user] = Date(value, node.CompareWithInput ? reference?.UserDates.GetValueOrDefault(user) : node.Date);
                output = Any(results.Values); break;
            case WorkflowValueKind.Number: output = Number(input.Number, node.CompareWithInput ? reference?.Number : node.Number); break;
            case WorkflowValueKind.Boolean: output = Boolean(input.Boolean, node.CompareWithInput ? reference?.Boolean : node.Value); break;
            case WorkflowValueKind.Date: output = Date(input.Date, node.CompareWithInput ? reference?.Date : node.Date); break;
            case WorkflowValueKind.Text:
                var expectedText = node.CompareWithInput ? reference?.Text : node.Text;
                output = input.Text is null || expectedText is null ? null : node.Operator switch
                {
                    "equals" => string.Equals(input.Text, expectedText, StringComparison.OrdinalIgnoreCase),
                    "not-equals" => !string.Equals(input.Text, expectedText, StringComparison.OrdinalIgnoreCase),
                    "contains" => input.Text.Contains(expectedText, StringComparison.OrdinalIgnoreCase),
                    "empty" => input.Text.Length == 0, "not-empty" => input.Text.Length > 0, _ => null
                }; break;
            case WorkflowValueKind.Users:
                if (node.Operator == "is-unknown")
                {
                    output = input.UnknownIdentity && input.Users.Length == 0 ? true : input.UnavailableReason is null && !input.UnknownIdentity ? false : null;
                    break;
                }
                var expectedUsers = node.CompareWithInput ? reference?.Users : node.Users;
                output = expectedUsers is null ? null : node.Operator switch
                {
                    "equals" => input.Users.ToHashSet().SetEquals(expectedUsers),
                    "not-equals" => !input.Users.ToHashSet().SetEquals(expectedUsers),
                    "contains-all" => expectedUsers.All(input.Users.Contains),
                    "empty" => input.Users.Length == 0, "not-empty" => input.Users.Length > 0, _ => null
                }; break;
            default: output = null; break;
        }
        // An incomplete user/map/list is not a known empty list. Positive per-user
        // matches can still be independently true; complete-list comparisons cannot.
        var incomplete = input.UnavailableReason is not null || reference?.UnavailableReason is not null;
        if (incomplete && (results.Count == 0 || output != true || node.Operator == "is-unknown") &&
            !(node.Operator == "is-unknown" && input.Kind == WorkflowValueKind.Users &&
                input.UnknownIdentity && input.Users.Length == 0)) output = null;
        return new()
        {
            ["out"] = WorkflowValue.Bool(output),
            ["values"] = new(WorkflowValueKind.UserBooleans) { UserBooleans = results, UnavailableReason = incomplete ? "Incomplete per-user input" : null },
            ["users"] = WorkflowValue.UserList(results.Where(p => p.Value == true).Select(p => p.Key)) with { UnavailableReason = incomplete ? "Incomplete per-user input" : null },
            ["unmatchedUsers"] = WorkflowValue.UserList(results.Where(p => p.Value == false).Select(p => p.Key)) with { UnavailableReason = incomplete ? "Incomplete per-user input" : null }
        };
    }

    private static bool? Any(IEnumerable<bool?> values) => values.Contains(true) ? true : values.Contains(null) ? null : false;
}
