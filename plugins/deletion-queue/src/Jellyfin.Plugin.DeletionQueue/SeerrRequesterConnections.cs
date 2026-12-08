using System.Text.Json;
using AccountHub.Api;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class SeerrRequesterConnections(IServiceProvider services)
{
    public static bool HasLocal(SeerrSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.BaseUrl) && !string.IsNullOrWhiteSpace(settings.ApiKey);

    private static bool HasLocalOverride(SeerrSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.BaseUrl) || !string.IsNullOrWhiteSpace(settings.ApiKey);

    internal async Task<HubReader?> FindHubAsync(SeerrSettings settings, CancellationToken ct)
    {
        // A deliberately cleared local key must not silently reconnect via Hub.
        if (HasLocalOverride(settings)) return null;
        try
        {
            var open = services.GetKeyedService<Func<CancellationToken, Task<(string BaseUrl, Func<string, int, CancellationToken, Task<JsonElement>> Read)?>>>(
                SeerrRequesterContract.ServiceKey);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            if (open is not null && await open(budget.Token).WaitAsync(budget.Token) is { } connection &&
                Uri.TryCreate(connection.BaseUrl, UriKind.Absolute, out var endpoint) && endpoint.Scheme is "http" or "https" &&
                endpoint.UserInfo.Length == 0 && endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0)
                return new HubReader(connection.BaseUrl, connection.Read);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* Optional provider unavailable. Do not expose its errors or grant authority. */ }
        return null;
    }

    internal static async Task<ISeerrRequesterReader?> OpenVerifiedAsync(SeerrRequesterConnections? shared,
        ISeerrClientFactory clients, SeerrSettings settings, string serverId, CancellationToken ct)
    {
        ISeerrRequesterReader? reader;
        if (HasLocal(settings))
        {
            if (!string.Equals(settings.JellyfinServerId, serverId, StringComparison.OrdinalIgnoreCase))
                throw new QueueException("SeerrServerAssociationUnverified");
            reader = clients.Create(settings);
        }
        else
        {
            reader = shared is null ? null : await shared.FindHubAsync(settings, ct);
            if (reader is null) return null;
        }
        try
        {
            if (!string.Equals(await reader.ServerIdAsync(ct), serverId, StringComparison.OrdinalIgnoreCase))
                throw new QueueException("SeerrServerAssociationUnverified");
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    internal sealed class HubReader(string baseUrl, Func<string, int, CancellationToken, Task<JsonElement>> read) : ISeerrRequesterReader
    {
        public string BaseUrl => baseUrl;
        public Task<JsonElement> MediaAsync(bool series, int tmdb, CancellationToken ct) =>
            read(series ? SeerrRequesterContract.Series : SeerrRequesterContract.Movie, tmdb, ct);
        public Task<JsonElement> UserAsync(int id, CancellationToken ct) => read(SeerrRequesterContract.User, id, ct);
        public async Task<string?> ServerIdAsync(CancellationToken ct)
        {
            var value = await read(SeerrRequesterContract.ServerId, 0, ct);
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        public Task<JsonElement> StatusAsync(CancellationToken ct) => read(SeerrRequesterContract.Status, 0, ct);
        public void Dispose() { }
    }
}
