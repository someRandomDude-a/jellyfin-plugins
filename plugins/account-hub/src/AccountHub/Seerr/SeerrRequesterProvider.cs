using System.Text.Json;
using AccountHub.Api;
using AccountHub.Core;
using Jellyfin.Plugin.UserManager.Services;

namespace AccountHub.Seerr;

internal sealed class SeerrRequesterProvider(SeerrConnectionDiscovery discovery, SeerrClient client)
{
    public async Task<(string BaseUrl, Func<string, int, CancellationToken, Task<JsonElement>> Read)?> OpenAsync(CancellationToken ct)
    {
        PluginSettings settings;
        try { (settings, _) = await discovery.ResolveAsync(ct); }
        catch (HubException e) when (e.Code == "seerr_not_configured") { return null; }

        // Resolve once per operation. Updates apply on the next open, and cannot
        // mix media and user records from two endpoints within a single lookup.
        var endpoint = settings.SeerrUrl!;
        _ = SeerrDestination.ApiUri(endpoint, "/settings/jellyfin", settings.SeerrAllowHttp);
        var frozen = client.Snapshot(settings);
        return (endpoint, async (operation, id, token) => operation switch
        {
            SeerrRequesterContract.Movie => await frozen.ReadRequesterMediaAsync(false, id, token),
            SeerrRequesterContract.Series => await frozen.ReadRequesterMediaAsync(true, id, token),
            SeerrRequesterContract.User => await frozen.GetUserAsync(id, token) is { } user
                ? JsonSerializer.SerializeToElement(new { id = user.Id, jellyfinUserId = user.JellyfinUserId })
                : JsonSerializer.SerializeToElement<object?>(null),
            SeerrRequesterContract.ServerId => JsonSerializer.SerializeToElement(await frozen.ReadJellyfinServerIdAsync(token)),
            SeerrRequesterContract.Status => await frozen.ReadDocumentAsync("/status?checkUpdateAvailable=false", token),
            _ => throw new ArgumentException("Unsupported Seerr requester read.", nameof(operation))
        });
    }
}
