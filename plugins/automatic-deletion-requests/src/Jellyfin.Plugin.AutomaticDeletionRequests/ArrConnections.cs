using System.Globalization;
using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Jellyfin.Plugin.DeletionQueue;

namespace Jellyfin.Plugin.AutomaticDeletionRequests;

public interface IArrMetadataReader
{
    Task<JsonElement> GetAsync(string source, string path, CancellationToken ct);
}

internal sealed class QueueArrMetadataReader(QueueRuntime queue, IArrClientFactory clients) : IArrMetadataReader
{
    public async Task<JsonElement> GetAsync(string source, string path, CancellationToken ct)
    {
        var provider = source switch
        {
            "radarr" => ArrSource.Radarr,
            "sonarr" => ArrSource.Sonarr,
            _ => throw new InvalidOperationException("Unknown metadata source")
        };
        using var client = clients.Create(provider, queue.Read().Arr.Get(provider));
        if (path is "tag" or "qualityprofile")
            return await client.ReadMetadataAsync(path, null, ct);

        var parts = path.Split('?', 2);
        var query = parts.Length == 2 ? parts[1].Split('=', 2) : [];
        var expected = parts[0] switch
        {
            "movie" => "tmdbId",
            "series" => "tvdbId",
            "episode" or "episodefile" => "seriesId",
            _ => ""
        };
        if (query.Length != 2 || query[0] != expected ||
            !int.TryParse(query[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new InvalidOperationException("Invalid metadata scope");

        return await client.ReadMetadataAsync(parts[0], id, ct);
    }
}
