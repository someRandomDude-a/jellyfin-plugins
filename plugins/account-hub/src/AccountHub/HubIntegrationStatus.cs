using System.Text.Json;
using AccountHub.Api;
using AccountHub.Security;
using Jellyfin.PluginSupport;
using MediaBrowser.Common.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace AccountHub;

public sealed record HubIntegrationState(string State, bool Available = false, string Scope = "runtime", bool? Installed = null);

/// <summary>Local observation only: discovery/configuration is never provider readiness.</summary>
public sealed class HubIntegrationStatus(IServiceProvider services, HubWorkerHealth workers)
{
    private HubIntegrationState Plugin(Guid id, string name)
    {
        try
        {
            var value = PluginDependency.Check(services.GetRequiredService<IPluginManager>(), name, name, id);
            return new(value.Available ? "unverified" : value.State, Scope: "installation", Installed: value.Available ? true : null);
        }
        catch { return new("unverified", Scope: "installation"); }
    }

    public async Task<IReadOnlyDictionary<string, HubIntegrationState>> ReadAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, HubIntegrationState>(StringComparer.Ordinal)
        {
            ["discord"] = Plugin(new("4b047046-a550-4415-b204-4206f1f18201"), "discord"),
            ["deletionQueue"] = Plugin(new("3de88ba1-6d5c-49f5-854b-65a72f473f21"), "deletion-queue"),
            ["privateSyncPlay"] = Plugin(new("09514a9e-f7a0-4c5a-91bc-3a46338298ca"), "private-syncplay"),
            // No external GET or credential read just to render Hub status.
            ["seerr"] = new("unverified", Scope: "external-provider")
        };
        try
        {
            var health = services.GetRequiredService<ISecurityCompatibility>().Check();
            result["security"] = new(health.IsOk ? "compatible" : health.State, Scope: "compatibility");
        }
        catch { result["security"] = new("unverified", Scope: "compatibility"); }
        result["notifications"] = await NotificationsAsync(ct);
        return result;
    }

    private async Task<HubIntegrationState> NotificationsAsync(CancellationToken ct)
    {
        try
        {
            var delegated = services.GetKeyedService<Func<bool>>(NotificationIntegration.OwnerKey)?.Invoke() == true;
            if (!delegated)
                return new(workers.IsRunning("notifications") ? "running" : "unavailable",
                    workers.IsRunning("notifications"), "hub-local-worker", false);
            var api = services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(NotificationIntegration.ServiceKey);
            if (api is null) return new("unavailable", Scope: "delegated", Installed: true);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            // Read-only, bounded in-process health contract; no publish/dispatch or external send.
            var text = await api(Contract.Serialize(new { apiVersion = "1", requestId = Guid.NewGuid(), operation = "health", payload = new { } }), deadline.Token).WaitAsync(deadline.Token);
            if (text.Length > 16384) return new("unverified", Scope: "delegated", Installed: true);
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            var reply = document.RootElement;
            if (!reply.GetProperty("ok").GetBoolean() || !reply.GetProperty("data").GetProperty("ready").GetBoolean())
                return new("unavailable", Scope: "delegated-storage", Installed: true);
            // Current health proves storage, not worker execution or live transport health.
            return new("unverified", Scope: "delegated-worker;storage-ready", Installed: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return new("unverified", Scope: "notifications"); }
    }
}
