using DiscordBridge.Api;
using Jellyfin.Plugin.PrivateSyncPlay.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using AccountHub.Security;

namespace Jellyfin.Plugin.DiscordBridge;

public sealed class ServiceRegistrator
#if !MANAGER
    : IPluginServiceRegistrator
#endif
{
    public const string LibraryStoreKey = "DiscordBridge.LibraryStore.1";
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        Jellyfin.PluginSupport.SuiteDiagnostics.Register(services,"discord-bridge");
        AccountHub.Api.NotificationIntegration.RegisterNotificationTypes(services, new("discord-bridge", "1", [
            new("transport.*", "Discord bot issues", "The Discord bot cannot connect or register commands, or needs a token", "administrators", new(), [new("Open Discord settings")]) { Defaults = new(Importance: "high") }
        ]));
        services.AddSingleton(sp => new BridgeStore(Path.Combine(sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "DiscordBridge")));
        services.AddSingleton<BridgeRuntime>();
        services.AddKeyedSingleton<Func<string>>(DiscordBridgeClient.AvailabilityKey, (sp, _) => () =>
        {
            var c = sp.GetRequiredService<BridgeStore>().Read().Settings;
            if (!c.Enabled) return "disabled";
            var runtime = sp.GetRequiredService<BridgeRuntime>();
            return c.EnableSelfServiceCommands && runtime.State == "connected" && runtime.Connected ? "ready" : "unavailable";
        });
        services.AddKeyedSingleton<Func<Guid,int,int,bool>>(DiscordBridgeClient.InvitePolicyKey,(sp,_) => (user,uses,minutes) => {
            var c=sp.GetRequiredService<BridgeStore>().Read().Settings;
            return c.Enabled && BridgePermissions.Permitted(c,"invite.create",user) && uses>=1 && uses<=c.InviteMaxUses && minutes>=15 && minutes<=c.InviteMaxExpiryMinutes;
        });
        services.AddKeyedSingleton<Func<Guid, string, bool>>(DiscordBridgeClient.PermissionKey, (sp, _) => (user, action) => {
            var config = sp.GetRequiredService<BridgeStore>().Read().Settings;
            return BridgePermissions.Permitted(config, action, user);
        });
        services.AddHostedService(sp => sp.GetRequiredService<BridgeRuntime>());
        services.AddPrivateSyncPlayClient();
        services.AddSingleton<WatchPartyCommands>();
        services.AddKeyedSingleton<Jellyfin.LibraryNotifications.LibraryNoticeStore>(LibraryStoreKey,(sp,_) => new(Path.Combine(sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "DiscordBridge", "discord-bridge.db")));
        services.AddSingleton<BridgeLibraryNotices>();
        services.AddKeyedSingleton<Func<bool>>(DiscordBridgeClient.LibraryCaptureKey,
            (sp, _) => () => sp.GetRequiredService<BridgeStore>().Read().Settings.LibraryAnnouncementsEnabled);
        services.AddSingleton<Jellyfin.LibraryNotifications.ILibraryNoticeHost>(sp => sp.GetRequiredService<BridgeLibraryNotices>());
        services.AddHostedService(sp => new Jellyfin.LibraryNotifications.LibraryNoticeWorker(sp,
            sp.GetRequiredService<BridgeLibraryNotices>(),sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Jellyfin.LibraryNotifications.LibraryNoticeWorker>>(),LibraryStoreKey));
        services.AddJellyfinSecurityClient();
        services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(DiscordBridgeClient.ServiceKey,
            (sp, _) => (json, ct) => sp.GetRequiredService<BridgeRuntime>().DispatchAsync(json, ct));
    }
}
