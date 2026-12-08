using System.Text.Json;
using DeletionQueue.Core;
using Jellyfin.Plugin.AutomaticDeletionRequests;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.DataProtection;

namespace Jellyfin.Plugin.DeletionQueue;

// Read the published standalone format only, without generating keys, changing
// source files, probing providers, or transferring removal authority.
internal sealed class PublishedArrConnections(IApplicationPaths paths)
{
    private sealed record Connection(string Url, string ProtectedKey, long Revision)
    {
        public int? SchemaVersion { get; init; }
    }

    private readonly string directory = Path.Combine(paths.DataPath, "automatic-deletion-requests", "metadata");

    internal ArrConnectionSettings? Read(ArrSource source)
    {
        var name = source == ArrSource.Radarr ? "radarr" : "sonarr";
        var file = Path.Combine(directory, name + ".json");
        if (!File.Exists(file))
        {
            if (File.Exists(file + ".installed") || File.Exists(file + ".pending"))
                throw new InvalidDataException("Restore the original standalone metadata connection and keys.");
            return null;
        }

        AutomationOwnership.RequireSingleOwner();
        var keys = new DirectoryInfo(Path.Combine(directory, "keys"));
        using var input = File.OpenRead(file);
        if (input.Length > 16384 || !keys.Exists)
            throw new InvalidDataException("Restore the original standalone metadata connection and keys.");
        var saved = JsonSerializer.Deserialize<Connection>(input, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (saved is not { SchemaVersion: null, Revision: > 0 } || string.IsNullOrEmpty(saved.ProtectedKey))
            throw new InvalidDataException("Unsupported standalone metadata connection format.");

        var protector = DataProtectionProvider.Create(keys, builder =>
            builder.SetApplicationName("AutomaticDeletionRequests.Metadata.1").DisableAutomaticKeyGeneration()).CreateProtector("arr-keys");
        var key = protector.Unprotect(saved.ProtectedKey);
        if (string.IsNullOrEmpty(saved.Url) || string.IsNullOrEmpty(key))
            throw new InvalidDataException("Invalid standalone metadata connection.");
        var settings = new ArrConnectionSettings
        {
            BaseUrl = saved.Url,
            ApiKey = key,
            Revision = saved.Revision
        };
        ArrRemovalRules.Validate(settings);
        return settings;
    }
}
