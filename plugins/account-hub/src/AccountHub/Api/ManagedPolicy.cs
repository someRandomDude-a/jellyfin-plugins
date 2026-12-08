using System.Text.Json;
using System.Text.Json.Nodes;
using AccountHub.Core;
using Jellyfin.Plugin.UserManager.Services;
using MediaBrowser.Model.Users;

namespace AccountHub.Api;

public static class ManagedPolicy
{
    public const string VersionField = "$policyVersion";
    public static readonly string[] TemplateFields = ["EnableMediaPlayback", "EnableRemoteAccess", "EnableContentDownloading", "EnableAudioPlaybackTranscoding", "EnableVideoPlaybackTranscoding", "EnablePlaybackRemuxing", "MaxActiveSessions", "EnableAllFolders", "EnabledFolders", "MaxParentalRating", "MaxParentalSubRating"];
    // Account access only: administrator/factor/authentication-provider settings and
    // native media deletion remain outside this editor and its template copier.
    public static readonly string[] Fields = ["EnableMediaPlayback", "EnableRemoteAccess", "EnableContentDownloading", "EnableAudioPlaybackTranscoding", "EnableVideoPlaybackTranscoding", "EnablePlaybackRemuxing", "MaxActiveSessions", "EnableAllFolders", "EnabledFolders", "MaxParentalRating", "MaxParentalSubRating",
        "IsHidden", "EnableAllDevices", "EnableAllChannels", "EnableSyncTranscoding", "EnableMediaConversion", "EnablePublicSharing", "EnableLiveTvAccess", "EnableLiveTvManagement", "EnableCollectionManagement", "EnableSubtitleManagement", "EnableLyricManagement", "EnableRemoteControlOfOtherUsers", "EnableSharedDeviceControl", "EnableUserPreferenceAccess"];
    public static Dictionary<string, object?> Project(UserPolicy value) => Fields.ToDictionary(name => name, name => typeof(UserPolicy).GetProperty(name)!.GetValue(value));
    public static Dictionary<string, object?> ProjectTemplate(UserPolicy value) => TemplateFields.ToDictionary(name => name, name => typeof(UserPolicy).GetProperty(name)!.GetValue(value));
    public static bool UnknownRating(JsonElement patch) => patch.TryGetProperty("MaxParentalRating", out _) && !patch.TryGetProperty("MaxParentalSubRating", out _);
    public static HubException RatingReview() => new("rating_review_required", "Historical parental rating has no saved sub-rating. Choose a native rating and review a new command or replacement invitation; do not infer or reset the historical value");
    public static JsonElement Persist(JsonElement fields)
    {
        _ = Apply(new UserPolicy(), fields);
        var node = JsonNode.Parse(fields.GetRawText())!.AsObject(); node[VersionField] = 2;
        return JsonSerializer.SerializeToElement(node);
    }
    public static UserPolicy Apply(UserPolicy current, JsonElement patch, bool allowLegacyRating = false)
    {
        if (patch.ValueKind != JsonValueKind.Object) throw new HubException("invalid_request", "Managed fields must be an object");
        var node = JsonSerializer.SerializeToNode(current, PolicyTools.JsonOptions)!.AsObject();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in patch.EnumerateObject())
        {
            if (!seen.Add(item.Name)) throw new HubException("invalid_request", "Duplicate managed field");
            if (item.Name == VersionField)
            {
                if (item.Value.ValueKind != JsonValueKind.Number || !item.Value.TryGetInt32(out var version) || version != 2) throw new HubException("policy_format_unsupported", "Saved policy format requires a compatible plugin; preserve the original data");
                continue;
            }
            if (!Fields.Contains(item.Name, StringComparer.Ordinal)) throw new HubException("rejected", "Field is not managed");
            var type = typeof(UserPolicy).GetProperty(item.Name)!.PropertyType;
            if (type == typeof(bool) && item.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || type == typeof(int) && (item.Value.ValueKind != JsonValueKind.Number || !item.Value.TryGetInt32(out _))
                || type == typeof(int?) && item.Value.ValueKind != JsonValueKind.Null && (item.Value.ValueKind != JsonValueKind.Number || !item.Value.TryGetInt32(out _))
                || type == typeof(string[]) && (item.Value.ValueKind != JsonValueKind.Array || item.Value.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String || v.GetString()!.Length > 256)))
                throw new HubException("invalid_request", "Invalid managed field type");
            node[char.ToLowerInvariant(item.Name[0]) + item.Name[1..]] = JsonNode.Parse(item.Value.GetRawText());
        }
        var policy = node.Deserialize<UserPolicy>(PolicyTools.JsonOptions)!;
        if (policy.MaxActiveSessions < 0 || policy.MaxActiveSessions > 1000 || policy.EnabledFolders?.Length > 100 || policy.MaxParentalRating is < 0 || policy.MaxParentalSubRating is < 0) throw new HubException("invalid_request", "Policy exceeds limits");
        var hasRating = seen.Contains("MaxParentalRating"); var hasSubRating = seen.Contains("MaxParentalSubRating");
        if (hasRating != hasSubRating && !(allowLegacyRating && hasRating && !seen.Contains(VersionField))) throw RatingReview();
        if (hasRating && hasSubRating && policy.MaxParentalRating is null && policy.MaxParentalSubRating is not null) throw new HubException("invalid_request", "An unlimited rating cannot have a sub-rating");
        return policy;
    }
}
