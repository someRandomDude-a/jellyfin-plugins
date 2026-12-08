using System.Text.Json;

namespace Jellyfin.Plugin.AutomaticDeletionRequests;

// Missing keys and legacy nulls mean unavailable. Only providers that completed
// an authoritative read may emit this explicit confirmed-absence marker.
public static class MetadataEvidence
{
    public static JsonElement Absent { get; } = JsonSerializer.SerializeToElement(new { confirmedAbsent = true });
    public static bool IsAbsent(JsonElement value)=>value.ValueKind==JsonValueKind.Object&&value.EnumerateObject().Count()==1&&value.TryGetProperty("confirmedAbsent",out var absent)&&absent.ValueKind==JsonValueKind.True;
    public const string PlaybackDates = "__scopedPlaybackDates";
    public static bool IsUserField(string field) => MetadataCatalog.Find(field) is { Type: "user" } or { Type: "list", ElementType: "user" };
    public static IEnumerable<string> Fields(IEnumerable<Condition> conditions)=>conditions.SelectMany(c=>new[]{c.UsersField is null ? c.Field : null,c.ReferenceField,c.UsersField}).OfType<string>().Distinct();
    public static Guid[]? SelectedUsers(IReadOnlyDictionary<string, JsonElement> evidence, string field)
    {
        if (!IsUserField(field) || !evidence.TryGetValue(field, out var input)) return null;
        if (IsAbsent(input)) return [];
        var values = input.ValueKind switch
        {
            JsonValueKind.String => new[] { input },
            JsonValueKind.Array when input.GetArrayLength() <= 500 => input.EnumerateArray().ToArray(),
            _ => null
        };
        if (values is null) return null;
        var ids = new HashSet<Guid>();
        foreach (var value in values)
        {
            if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var id) || id == Guid.Empty) return null;
            ids.Add(id);
        }
        return ids.ToArray();
    }
    public sealed record PreviewValue(string State, JsonElement? Value, bool Truncated = false)
    {
        public string? Default { get; init; }
    }
    public static Dictionary<string, PreviewValue> Preview(IEnumerable<Condition> conditions, IReadOnlyDictionary<string, JsonElement> evidence,
        IEnumerable<string>? additionalFields = null) =>
        Fields(conditions).Concat(additionalFields ?? []).Distinct(StringComparer.Ordinal).Take(256).ToDictionary(field => field, field =>
        {
            var fallback = MetadataCatalog.Find(field)?.Default;
            if (!evidence.TryGetValue(field, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return new PreviewValue("unavailable", null) { Default = fallback };
            if (IsAbsent(value)) return new PreviewValue("confirmed-absent", null) { Default = fallback };
            // Do not turn a truncated value into a different typed value or expose unrelated provider fields.
            return value.GetRawText().Length > 2048 ? new PreviewValue("available", null, true) : new PreviewValue("available", value.Clone());
        }, StringComparer.Ordinal);
}
