using System.Text.Json.Serialization;

namespace DeletionQueue.Core.Workflows;

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowNodeKind>))]
public enum WorkflowNodeKind
{
    Start, Boolean, Users, Fact, And, Or, Not, Condition,
    Consent, Notification, Decoder, Delay, Remove, Cancel, Wait, Unsupported, Literal, Xor, Action
}

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowActionKind>))]
public enum WorkflowActionKind { RemoveMedia, AddToCollection, RemoveFromCollection, ApplyArtwork, RestoreArtwork, UpdateArtwork }

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowValueKind>))]
public enum WorkflowValueKind { Boolean, Users, Number, Date, UserBooleans, UserNumbers, UserDates, Text }
[JsonConverter(typeof(JsonStringEnumConverter<DecoderMode>))]
public enum DecoderMode { Pulse, Step }
[JsonConverter(typeof(JsonStringEnumConverter<WorkflowOutcome>))]
public enum WorkflowOutcome { Pending, Remove, Cancel }
[JsonConverter(typeof(JsonStringEnumConverter<WorkflowNoticeKind>))]
public enum WorkflowNoticeKind { Consent, Information }
[JsonConverter(typeof(JsonStringEnumConverter<EntryPointKind>))]
public enum EntryPointKind { Default, Property, Users }

// A nullable projection is unavailable, not a fabricated false/zero/date.
public sealed record WorkflowValue(WorkflowValueKind Kind)
{
    public bool? Boolean { get; init; }
    public Guid[] Users { get; init; } = [];
    public double? Number { get; init; }
    public DateTimeOffset? Date { get; init; }
    public string? Text { get; init; }
    public Dictionary<Guid, bool?> UserBooleans { get; init; } = [];
    public Dictionary<Guid, double?> UserNumbers { get; init; } = [];
    public Dictionary<Guid, DateTimeOffset?> UserDates { get; init; } = [];
    public string? UnavailableReason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnknownIdentity { get; init; }
    public static WorkflowValue Bool(bool? value) => new(WorkflowValueKind.Boolean) { Boolean = value };
    public static WorkflowValue UserList(IEnumerable<Guid> users) => new(WorkflowValueKind.Users) { Users = users.Distinct().Order().ToArray() };
    public static WorkflowValue Numeric(double? value) => new(WorkflowValueKind.Number) { Number = value };
}

public sealed record ArtworkInput(string Name, WorkflowValueKind Type)
{
    public static void Validate(ArtworkInput[] inputs)
    {
        if (inputs.Length > 12 || inputs.Any(input => input is null ||
            input.Name is not { Length: > 0 and <= 32 } || !char.IsAsciiLetter(input.Name[0]) ||
            !WorkflowGraphRules.Identifier(input.Name) || OverlayTemplate.BuiltIn(input.Name) ||
            input.Type is not (WorkflowValueKind.Boolean or WorkflowValueKind.Number or WorkflowValueKind.Date or WorkflowValueKind.Text)) ||
            inputs.Select(input => input.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputs.Length)
            throw new QueueException("InvalidArtworkInputs");
    }

    public static string Format(WorkflowValue value)
    {
        if (value.UnavailableReason is not null) return "Unavailable";
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        return value.Kind switch
        {
            WorkflowValueKind.Boolean => value.Boolean is { } boolean ? boolean ? "True" : "False" : "Unavailable",
            WorkflowValueKind.Number => value.Number?.ToString(culture) ?? "Unavailable",
            WorkflowValueKind.Date => value.Date?.ToString("yyyy-MM-dd", culture) ?? "Unavailable",
            WorkflowValueKind.Text => string.IsNullOrWhiteSpace(value.Text) ? "Unavailable" : value.Text[..Math.Min(value.Text.Length, 100)],
            _ => "Unavailable"
        };
    }
}

public sealed record WorkflowNode(string Id, WorkflowNodeKind Kind)
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public float X { get; init; }
    public float Y { get; init; }
    public bool Value { get; init; }
    public Guid[] Users { get; init; } = [];
    public string? Field { get; init; }
    public WorkflowValueKind FactType { get; init; } = WorkflowValueKind.Boolean;
    public WorkflowValueKind InputType { get; init; } = WorkflowValueKind.UserNumbers;
    public bool CompareWithInput { get; init; }
    public string Operator { get; init; } = "equals";
    public double Number { get; init; }
    public DateTimeOffset? Date { get; init; }
    public int DelaySeconds { get; init; }
    public DecoderMode Mode { get; init; }
    public string? ConsentBlockId { get; init; }
    public WorkflowNoticeKind NoticeKind { get; init; }
    public string Text { get; init; } = "";
    public string? UnsupportedPayload { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkflowActionKind? ActionKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CollectionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PresetId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ArtworkInput[]? ArtworkInputs { get; init; }
}

public sealed record WorkflowWire(string From, string Output, string To, string Input);
public sealed record WorkflowGraph(int Version, WorkflowNode[] Nodes, WorkflowWire[] Wires);
public sealed record RequestHandler(string Id, string Name, bool Enabled, WorkflowGraph Graph)
{
    public int ManualPriority { get; init; } = 100;
    public int AutomaticPriority { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }
}
public sealed record ManualEntryPoint(string Id, string HandlerId, EntryPointKind Kind, int Priority)
{
    public string? Name { get; init; }
    public string? Description { get; init; }
    public bool Enabled { get; init; } = true;
    public Guid[] Users { get; init; } = [];
    public string? Property { get; init; }
    public ProposalAuthority Authority { get; init; } = ProposalAuthority.OwnRequests;
}

public sealed class WorkflowConfiguration
{
    public int Version { get; set; } = 1;
    public long Revision { get; set; }
    public RequestHandler[] Handlers { get; set; } = [];
    public ManualEntryPoint[] EntryPoints { get; set; } = [];
}

public sealed class WorkflowRuntimeState
{
    public int Version { get; set; } = 1;
    public Guid RequestId { get; set; }
    public string TargetFingerprint { get; set; } = "";
    public string ExecutionFingerprint { get; set; } = "";
    public string NoticeNamespace { get; set; } = "";
    public Dictionary<string, WorkflowConsentState> Consents { get; set; } = [];
    public HashSet<string> PulseLatches { get; set; } = [];
    public Dictionary<string, DateTimeOffset> DelayStarts { get; set; } = [];
    public Dictionary<string, WorkflowNotificationIntent> Notifications { get; set; } = [];
}

// Optional on historical requests: do not retroactively assign a new administrator
// graph to shipped requests or reinterpret their preserved consent/claims.
public sealed class RequestWorkflowState
{
    public int Version { get; set; } = 1;
    public string HandlerId { get; set; } = "";
    public string? EntryPointId { get; set; }
    public long ConfigurationRevision { get; set; }
    public DateTimeOffset BoundAt { get; set; }
    public WorkflowRuntimeState Runtime { get; set; } = new();
    public DateTimeOffset? EvaluatedAt { get; set; }
    public WorkflowOutcome Outcome { get; set; }
    public string? Problem { get; set; }
    public string[] RemovePulses { get; set; } = [];
    public string? PulseContribution { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? PresentationNodes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, Dictionary<string, string>>? ArtworkValues { get; set; }
}

// Bound to a durable execution claim, not a browser-supplied decision or revision.
public sealed record WorkflowExecutionProof(string HandlerId, string ExecutionFingerprint)
{
    public int Version { get; init; } = 1;
    public string? Contribution { get; init; }
    public string[] RemovePulses { get; init; } = [];

    // A claim is anchored after an authenticated re-read, not to the original
    // in-memory array object. Include the ordered proof in equality.
    public bool Equals(WorkflowExecutionProof? other) => other is not null &&
        Version == other.Version && HandlerId == other.HandlerId && ExecutionFingerprint == other.ExecutionFingerprint &&
        Contribution == other.Contribution && RemovePulses.SequenceEqual(other.RemovePulses, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Version, HandlerId, ExecutionFingerprint, Contribution);
}

public sealed class WorkflowConsentState
{
    public Dictionary<Guid, WorkflowRecipientState> Recipients { get; set; } = [];
}

public sealed class WorkflowRecipientState
{
    public string ScopeFingerprint { get; set; } = "";
    public Answer? Answer { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    public string TargetFingerprint { get; set; } = "";
}

// Persist this intent with the state before an adapter creates an inbox row.
// The deterministic ID is also the producer idempotency key; retries are NOT new notices.
public sealed record WorkflowNotificationIntent(
    Guid Id, Guid RequestId, string NodeId, string? ConsentBlockId, Guid UserId,
    WorkflowNoticeKind Kind, string Text, string TargetFingerprint)
{
    public DateTimeOffset CreatedAt { get; init; }
    public string Title { get; init; } = "Removal request";
    public string ExecutionFingerprint { get; init; } = "";
    public string ConsentScopeFingerprint { get; init; } = "";
    public DateTimeOffset? InboxCreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? SeenAt { get; set; }
    public DateTimeOffset? NextReceiptAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
}

// Constructed from current native identities by an adapter, never browser authority.
public sealed record WorkflowContext(Guid RequestId, string TargetFingerprint, DateTimeOffset Now)
{
    public bool Preview { get; init; }
    public bool ActiveAndUnclaimed { get; init; } = true;
    public IReadOnlySet<Guid>? EligibleRecipients { get; init; }
    public IReadOnlyDictionary<string, WorkflowValue> Facts { get; init; } = new Dictionary<string, WorkflowValue>();
    [JsonIgnore]
    public IReadOnlyDictionary<Guid, DateTimeOffset?> MediaLastPlayed { get; init; } = new Dictionary<Guid, DateTimeOffset?>();
}

public sealed record WorkflowNodeTrace(string NodeId, Dictionary<string, WorkflowValue> Outputs, string State);
public sealed record WorkflowPresentationAction(string NodeId, WorkflowActionKind Kind, Guid? CollectionId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? ArtworkValues { get; init; }
}
public sealed record WorkflowEvaluation(
    WorkflowRuntimeState State, WorkflowOutcome Outcome, WorkflowNodeTrace[] Trace,
    WorkflowNotificationIntent[] NewNotifications)
{
    public Dictionary<string, Guid[]> RecipientsByNode { get; init; } = [];
    public WorkflowPresentationAction[] PresentationActions { get; init; } = [];
    [JsonIgnore]
    internal string[] EmittedPulses { get; init; } = [];
    internal IReadOnlyDictionary<string, DateTimeOffset> ActiveArtworkDelays { get; init; } = new Dictionary<string, DateTimeOffset>();
}
