namespace AccountHub.Notifications;

// Values are the existing `importance` keys in preferences, defaults and inbox
// responses. Keep them stable when changing the labels shown in settings.
internal static class NotificationDeliveryModes
{
    private sealed record Mode(string Value, string Label, string Description, string? PushUrgency = null);

    // Lowest to highest precedence when overlapping library interests match.
    private static readonly Mode[] Modes =
    [
        new("silent", "Silent", "Inbox only, without popups or push."),
        new("low", "Low priority", "Inbox only. Takes precedence over Silent when library interests overlap."),
        new("normal", "Push", "Inbox and push on enabled devices.", "normal"),
        new("high", "Important Push", "Inbox, a popup while Jellyfin is open, and higher-priority push on enabled devices.", "high")
    ];

    public static object Choices { get; } = Modes.Select(mode => new { mode.Value, mode.Label, mode.Description }).ToArray();
    public static bool IsValid(string? value) => Modes.Any(mode => mode.Value == value);
    public static int Priority(string? value) => Math.Max(0, Array.FindIndex(Modes, mode => mode.Value == value));
    public static string? PushUrgency(string value) => Array.Find(Modes, mode => mode.Value == value)?.PushUrgency;
}
