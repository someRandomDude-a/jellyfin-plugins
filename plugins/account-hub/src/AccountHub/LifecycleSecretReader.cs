using AccountHub.Core;
using Jellyfin.Plugin.UserManager.Services;

namespace AccountHub;

public sealed class LifecycleSecretReader(HubStore store) : IIntegrationSecretReader
{
    public async Task<string?> ReadAsync(string name, string? endpoint, CancellationToken ct)
    {
        if(name != "seerr.apiKey") throw new ArgumentException("Unsupported lifecycle secret");
        return await store.ReadBoundSeerrKeyAsync(endpoint,ct);
    }
}
