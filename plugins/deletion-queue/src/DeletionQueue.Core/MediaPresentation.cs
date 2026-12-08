using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DeletionQueue.Core;

public sealed record OverlayVariables(string Title, string Handler, string Status)
{
    public IReadOnlyDictionary<string, string>? Inputs { get; init; }
}

public sealed record OverlayTemplate(string Text = "Removal {date} · {quality}", string Position = "bottom", float BandHeight = .16f,
    float FontSize = .055f, string Foreground = "#FFFFFF", string Background = "#8B2635", byte Opacity = 220)
{
    public OverlayLayer[]? Layers { get; init; }
    public static bool ValidColor(string value) => value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).ToArray().All(char.IsAsciiHexDigit);
    private static readonly Regex Tokens = new(@"\{([A-Za-z][A-Za-z0-9_-]{0,31})\}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public static bool BuiltIn(string name) => name is "date" or "days" or "hours" or "quality" or "title" or "handler" or "status";
    public IEnumerable<string> Inputs() => (Layers is { Length: > 0 }
        ? Layers.Where(layer => layer.Kind == "text").Select(layer => layer.Text) : [Text])
        .SelectMany(text => Tokens.Matches(text).Select(match => match.Groups[1].Value)).Where(name => !BuiltIn(name));
    public static bool ValidText(string text, bool allowInputs = false) => text is { Length: <= 120 } && text.Count(c => c == '\n') <= 3 &&
        !Tokens.Replace(text, match => allowInputs || BuiltIn(match.Groups[1].Value) ? "" : match.Value).Any(c => c is '{' or '}');
    public static string FormatText(string text, DateTimeOffset? date, bool is4K, DateTimeOffset? now = null, OverlayVariables? variables = null) {
        var remaining=date-(now??DateTimeOffset.UtcNow);
        var formatted = Tokens.Replace(text, match => match.Groups[1].Value switch {
            "date" => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "pending",
            "days" => remaining is null ? "pending" : Math.Max(0, Math.Ceiling(remaining.Value.TotalDays)).ToString(CultureInfo.InvariantCulture),
            "hours" => remaining is null ? "pending" : Math.Max(0, Math.Ceiling(remaining.Value.TotalHours)).ToString(CultureInfo.InvariantCulture),
            "quality" => is4K ? "4K" : "Standard",
            "title" => Variable(variables?.Title, "Media title"),
            "handler" => Variable(variables?.Handler, "Handler"),
            "status" => Variable(variables?.Status, date is null ? "Pending" : "Scheduled"),
            var input => Variable(variables?.Inputs?.GetValueOrDefault(input), "Unavailable")
        });
        return formatted[..Math.Min(200, formatted.Length)];
    }
    private static string Variable(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : new string(value.Take(100).Select(c => char.IsControl(c) ? ' ' : c).ToArray());
    public void Validate(bool allowInputs = false)
    {
        if (Text is not { Length: > 0 and <= 120 } || Position is not ("top" or "bottom") ||
            !float.IsFinite(BandHeight) || BandHeight is < .08f or > .4f || !float.IsFinite(FontSize) || FontSize is < .02f or > .12f ||
            !ValidColor(Foreground) || !ValidColor(Background) || !ValidText(Text, allowInputs)) throw new QueueException("InvalidOverlayTemplate");
        if (Layers is { Length: > 12 } || Layers?.Select(l => l?.Id).Distinct().Count() != Layers?.Length) throw new QueueException("InvalidOverlayLayers");
        if (Layers is not null) foreach (var layer in Layers) { if (layer is null) throw new QueueException("InvalidOverlayLayers"); layer.Validate(allowInputs); }
    }
    public string Format(DateTimeOffset? date, bool is4K, DateTimeOffset? now = null, OverlayVariables? variables = null) => FormatText(Text,date,is4K,now,variables);
}
public sealed record OverlayLayer(string Id, string Kind = "text", string Text = "Removal {date}", float X = .05f, float Y = .8f,
    float Width = .9f, float Height = .12f, float Rotation = 0, string Color = "#FFFFFF", byte Opacity = 255,
    float FontSize = .055f, string Align = "center", bool Bold = true)
{
    public float CornerRadius {get;init;}
    public void Validate(bool allowInputs = false) {
        if (Id is not { Length: > 0 and <= 50 } || !Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || Kind is not ("text" or "rectangle") ||
            !OverlayTemplate.ValidText(Text, allowInputs) || !OverlayTemplate.ValidColor(Color) || Align is not ("left" or "center" or "right") ||
            !float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Width) || !float.IsFinite(Height) || !float.IsFinite(Rotation) || !float.IsFinite(FontSize) ||
            X < 0 || Y < 0 || Width is < .04f or > 1 || Height is < .04f or > 1 || X + Width > 1.0001f || Y + Height > 1.0001f ||
            Rotation is < -180 or > 180 || FontSize is < .01f or > .16f || !float.IsFinite(CornerRadius) || CornerRadius is <0 or >.5f) throw new QueueException("InvalidOverlayLayer");
    }
    public string Format(DateTimeOffset? date, bool is4K, DateTimeOffset? now = null, OverlayVariables? variables = null) => OverlayTemplate.FormatText(Text,date,is4K,now,variables);
}
public sealed record HandlerArtworkSettings(bool Enabled, OverlayTemplate Portrait, OverlayTemplate Landscape);
public sealed record ArtworkPreset(string Id, string Name, OverlayTemplate Portrait, OverlayTemplate Landscape,
    Workflows.ArtworkInput[] Inputs)
{
    internal HashSet<string> Placeholders() => Portrait.Inputs().Concat(Landscape.Inputs()).ToHashSet(StringComparer.Ordinal);

    public void Validate()
    {
        if (!Workflows.WorkflowGraphRules.Identifier(Id) || string.IsNullOrWhiteSpace(Name) || Name.Length > 100 ||
            Portrait is null || Landscape is null || Inputs is null)
            throw new QueueException("InvalidArtworkPreset");
        Portrait.Validate(allowInputs: true);
        Landscape.Validate(allowInputs: true);
        Workflows.ArtworkInput.Validate(Inputs);
        var placeholders = Placeholders();
        if (placeholders.Count > 12 || placeholders.Count != placeholders.Distinct(StringComparer.OrdinalIgnoreCase).Count() ||
            Inputs.Any(input => !placeholders.Contains(input.Name))) throw new QueueException("ArtworkInputsChanged");
    }
}

public sealed record CollectionPreset(string Id, string Name, Guid CollectionId);

public sealed record MediaPresentationSettings(long Revision = 0, bool CollectionEnabled = false, Guid? CollectionId = null,
    string CollectionName = "Pending removal", bool OverlaysEnabled = false)
{
    public OverlayTemplate Portrait { get; init; } = new();
    public OverlayTemplate Landscape { get; init; } = new(BandHeight: .22f, FontSize: .045f);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, HandlerArtworkSettings>? HandlerArtwork { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ArtworkPreset[]? ArtworkPresets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CollectionPreset[]? CollectionPresets { get; init; }
    public bool MatchesArtwork(string? id, Workflows.ArtworkInput[]? inputs) =>
        ArtworkPresets?.Any(preset => preset.Id == id && preset.Inputs.All((inputs ?? []).ToHashSet().Contains)) == true;
    public bool MatchesCollection(string? id) => CollectionPresets?.Any(preset => preset.Id == id) == true;
    public void Validate() {
        if (Revision < 0 || CollectionName is not { Length: > 0 and <= 100 } || CollectionId == Guid.Empty || Portrait is null || Landscape is null) throw new QueueException("InvalidPresentationSettings");
        Portrait.Validate(); Landscape.Validate();
        if (ArtworkPresets is { } artwork)
        {
            if (artwork.Length > 25 || artwork.Any(p => p is null) || artwork.Select(p => p.Id).Distinct().Count() != artwork.Length)
                throw new QueueException("InvalidArtworkPreset");
            foreach (var preset in artwork) preset.Validate();
        }
        if (CollectionPresets is { } collections && (collections.Length > 50 ||
            collections.Any(p => p is null || !Workflows.WorkflowGraphRules.Identifier(p.Id) || string.IsNullOrWhiteSpace(p.Name) ||
                p.Name.Length > 100 || p.CollectionId == Guid.Empty) || collections.Select(p => p.Id).Distinct().Count() != collections.Length))
            throw new QueueException("InvalidCollectionPreset");
        if (HandlerArtwork is not { } profiles) return;
        if (profiles.Count > 50 || profiles.Any(pair => !Workflows.WorkflowGraphRules.Identifier(pair.Key) ||
                pair.Value?.Portrait is null || pair.Value.Landscape is null))
            throw new QueueException("InvalidPresentationSettings");
        foreach (var profile in profiles.Values) { profile.Portrait.Validate(); profile.Landscape.Validate(); }
    }
}
public sealed class ArtworkReceipt
{
    public Guid ItemId { get; set; }
    public int ImageType { get; set; }
    public int Index { get; set; }
    public string OriginalPath { get; set; } = "";
    public string OriginalHash { get; set; } = "";
    public string BackupPath { get; set; } = "";
    public string OverlayPath { get; set; } = "";
    public string OverlayHash { get; set; } = "";
    public string? PreviousOverlayPath { get; set; }
    public string? PreviousOverlayHash { get; set; }
    public string Status { get; set; } = "prepared";
}
public sealed class MediaPresentationState
{
    public MediaPresentationSettings Settings { get; set; } = new();
    public Guid CreationToken { get; set; }
    public Guid? CreatedCollectionId { get; set; }
    // Membership records contain only additions owned by this plugin, never pre-existing members.
    public Dictionary<Guid, HashSet<Guid>> AddedMembers { get; set; } = [];
    public Dictionary<string, ArtworkReceipt> Artwork { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, RulePresentationIntent>? RulePresentation { get; set; }

    public void UpdateSettings(MediaPresentationSettings next)
    {
        var previous = Settings;
        if (RulePresentation is not null)
        {
            foreach (var (key, intent) in RulePresentation.ToArray())
            {
                if (intent.Version != 1 || intent.PresetRevision != previous.Revision) continue;
                // Retain the scope of already evaluated rules across unrelated edits.
                // An artwork design can change; its typed inputs and collection IDs cannot.
                if (intent.Actions.All(action => SamePreset(previous, next, action)))
                    RulePresentation[key] = intent with { PresetRevision = next.Revision };
            }
        }
        Settings = next;
    }

    private static bool SamePreset(MediaPresentationSettings previous, MediaPresentationSettings next, RulePresentationAction action)
    {
        if (action.Kind == Workflows.WorkflowActionKind.UpdateArtwork)
            return previous.ArtworkPresets?.FirstOrDefault(preset => preset.Id == action.PresetId) is { } artwork &&
                next.ArtworkPresets?.FirstOrDefault(preset => preset.Id == action.PresetId) is { } updated &&
                artwork.Placeholders().SetEquals(updated.Placeholders()) &&
                artwork.Inputs.ToHashSet().SetEquals(updated.Inputs);
        if (action.Kind is not (Workflows.WorkflowActionKind.AddToCollection or Workflows.WorkflowActionKind.RemoveFromCollection))
            return false;
        if (action.CollectionId is not null) return true;
        return previous.CollectionPresets?.FirstOrDefault(preset => preset.Id == action.PresetId) is { } collection &&
            next.CollectionPresets?.Any(preset => preset.Id == collection.Id && preset.CollectionId == collection.CollectionId) == true;
    }
}

public sealed record RulePresentationIntent(string RuleId, Guid ItemId, Guid ActorId, Guid LibraryId, long RuleRevision, long PresetRevision,
    RulePresentationAction[] Actions)
{
    public int Version { get; init; } = 1;
}
public sealed record RulePresentationAction(Workflows.WorkflowActionKind Kind, string? PresetId,
    Dictionary<string, string>? Values = null)
{
    public Guid? CollectionId { get; init; }
}
