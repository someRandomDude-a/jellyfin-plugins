using AccountHub.Core;
using AccountHub.Notifications;
using Jellyfin.Plugin.UserManager.Data;
using Jellyfin.Plugin.UserManager.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AccountHub;

public interface IHubMaintenance
{
    BackgroundService CreateDeliveryWorker();
    Task RevokePendingSessionsAsync(CancellationToken ct);
    Task PruneAuditAsync(CancellationToken ct);
}

/// <summary>Lazy module resolution keeps lifecycle outages independent of notification startup.</summary>
public sealed class HubMaintenance(IServiceProvider services, HubStore store) : IHubMaintenance
{
    public BackgroundService CreateDeliveryWorker()
    {
        if (!services.GetRequiredService<NotificationStore>().Ready) throw new HubException("unavailable", "Notification storage unavailable", true);
        return ActivatorUtilities.CreateInstance<DeliveryWorker>(services);
    }
    public async Task RevokePendingSessionsAsync(CancellationToken ct)
    {
        var lifecycle = services.GetRequiredService<PluginStore>();
        if (!lifecycle.RevocationCheckDue) return;
        await new ResetOperations(lifecycle).RevokePendingAsync(
            userId => services.GetRequiredService<JellyfinUserService>().RevokeSessionsAsync(userId), ct);
    }
    public async Task PruneAuditAsync(CancellationToken ct)
    {
        await store.PruneAuditAsync(Guid.Empty, ct);
        await services.GetRequiredService<InviteOnboardingService>().PruneArchivedAsync(ct);
    }
}
