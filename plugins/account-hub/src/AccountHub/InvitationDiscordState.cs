using AccountHub.Core;
using DiscordBridge.Api;
using MediaBrowser.Common.Plugins;
using Microsoft.Extensions.DependencyInjection;
using MediaBrowser.Model.Plugins;

namespace AccountHub;

public sealed class InvitationDiscordState(IServiceProvider services) : IInvitationDiscordState
{
    public string State
    {
        get
        {
            try
            {
                var owner = Jellyfin.PluginSupport.ManagerIdentity.Owner(Guid.Parse("4b047046-a550-4415-b204-4206f1f18201"));
                var candidates = services.GetRequiredService<IPluginManager>().Plugins.Where(p => p.Id == owner).ToArray();
                if (candidates.Length == 0) return "missing";
                if (candidates.All(p => p.Manifest.Status == PluginStatus.Disabled)) return "disabled";
                var running = candidates.Where(p => p.IsEnabledAndSupported && p.Instance is not null).ToArray();
                if (running.Length != 1) return "unavailable";
                return services.GetKeyedService<Func<string>>(DiscordBridgeClient.AvailabilityKey)?.Invoke() ?? "unavailable";
            }
            catch { return "unavailable"; }
        }
    }
}
