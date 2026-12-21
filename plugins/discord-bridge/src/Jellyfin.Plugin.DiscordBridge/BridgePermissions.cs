namespace Jellyfin.Plugin.DiscordBridge;

public sealed record BridgePermission(string Id, string Name, string Description, bool DefaultAllowed);

/// <summary>Optional bot-feature ceilings. Never grant native media, guest or administrator authority.</summary>
public sealed class BridgePermissionSettings
{
    public Dictionary<string, bool> Defaults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<Guid, Dictionary<string, bool>> Users { get; set; } = [];
}

public static class BridgePermissions
{
    public static readonly BridgePermission[] Catalog = [
        new("help", "/help", "Show command guidance in a private reply.", true),
        new("signup.verify", "/verify-signup", "Verify an invitation code before a Jellyfin account exists.", true),
        new("invite.dm", "/invite · Send by DM", "Send a signup link directly to the selected Discord user.", false),
        new("party.details", "/watchparty · Share playback", "Allow the inviter to share the playing title and position with the destination.", false),
        new("link", "Link account", "A verified link connects a Discord account to a Jellyfin account after the user signs in to Jellyfin and confirms. Jellyfin checks that account's permission when they confirm.", true),
        new("unlink", "Unlink account", "Remove the connection between Discord and Jellyfin. Both accounts stay active.", true),
        new("status", "Check account link", "Show whether Discord is linked to an enabled Jellyfin account. Only the person running /status sees the reply.", true),
        new("reset", "Request a recovery link", "Send a recovery link by DM. To use it, sign in to the linked Jellyfin account in the same browser and complete any verification Jellyfin requires.", true),
        new("invite.create", "Create signup invitations", "Account Hub decides who can invite, which access new users get and how many invitations can be made.", false),
        new("party.invite", "Create watch-party invitations", "Start from a Jellyfin playback device. Jellyfin checks access to the party and video.", true),
        new("party.guests", "Enable guest viewer invite", "Allow watch-party guests who don't have a Jellyfin account. Guest sharing must also be allowed in Private SyncPlay.", false),
        new("party.share.dm", "Send party invitation by DM", "Send the link privately to the Discord user selected with /watchparty.", true),
        new("party.share.channel", "Post party invitation in a channel", "Without a DM recipient, /watchparty can post the link in the current approved channel.", true)
    ];

    internal static bool Advertise(Configuration settings, string command)
    {
        var action = command switch
        {
            "watchparty" => "party.invite",
            "invite" => "invite.create",
            "verify-signup" => "signup.verify",
            "link" or "unlink" or "status" or "reset" or "help" => command,
            _ => null
        };
        if (action is null) return false;
        if (action == "help") return Allowed(settings,action);
        if (!(action == "party.invite" ? settings.EnableWatchPartyCommands : settings.EnableSelfServiceCommands)) return false;
        return Allowed(settings,action) || settings.Permissions.Users.Keys.Any(id=>Allowed(settings,action,id));
    }

    public static bool Allowed(Configuration settings, string action, Guid? user = null)
    {
        var definition = Catalog.SingleOrDefault(item => item.Id == action);
        if (definition is null || settings.Permissions is null) return false;
        if (action is not ("help" or "signup.verify") && user is { } id && id != Guid.Empty && settings.Permissions.Users.TryGetValue(id, out var rules) && rules.TryGetValue(action, out var allowed)) return allowed;
        return settings.Permissions.Defaults.TryGetValue(action, out var fallback) ? fallback : definition.DefaultAllowed;
    }

    public static void Require(Configuration settings, string action, Guid? user = null)
    {
        var enabled = action.StartsWith("party.", StringComparison.Ordinal) ? settings.EnableWatchPartyCommands : settings.EnableSelfServiceCommands;
        if (!enabled || !Allowed(settings, action, user)) throw new UnauthorizedAccessException("This Discord action is not permitted by the administrator.");
    }

    public static bool Permitted(Configuration settings, string action, Guid user)
    {
        // Persistent native-user policy must not depend on the bot being online.
        // Interaction admission/delivery separately enforce transport availability.
        var enabled = action.StartsWith("party.", StringComparison.Ordinal) ? settings.EnableWatchPartyCommands : settings.EnableSelfServiceCommands;
        return enabled && Allowed(settings, action, user);
    }

    public static void Validate(BridgePermissionSettings? value)
    {
        var names = Catalog.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        if (value is null || value.Defaults is null || value.Users is null || value.Users.Count > 100 ||
            value.Defaults.Keys.Any(key => !names.Contains(key)) || value.Users.Any(entry => entry.Key == Guid.Empty || entry.Value is null || entry.Value.Keys.Any(key => !names.Contains(key))))
            throw new ArgumentException("Invalid Discord permission policy.");
    }
}
