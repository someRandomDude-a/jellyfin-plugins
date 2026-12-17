using Jellyfin.PluginSupport;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Manager;

// Keep the native, revision-checked party configuration and its original file.
// Each other module owns its own versioned stores under PluginConfigurationsPath.
public sealed class Plugin(IApplicationPaths paths, IXmlSerializer serializer)
    : Jellyfin.Plugin.PrivateSyncPlay.Plugin(paths, serializer)
{
    public override Guid Id => ManagerIdentity.Id;
    public override string Name => "Jellyfin Manager";
    public override string Description => "Accounts, notifications, watch parties, deletion requests and Discord.";

    public override IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new() { Name = "JellyfinManager", DisplayName = Name, MenuIcon = "tune",
            MenuSection = "Plugins", EnableInMainMenu = true, EmbeddedResourcePath = "Jellyfin.Manager.Web.home.html" };
        yield return new() { Name = "AccountHub", EmbeddedResourcePath = "AccountHub.Configuration.configPage.html" };
        yield return new() { Name = "DiscordBridge", EmbeddedResourcePath = "Jellyfin.Plugin.DiscordBridge.Web.settings.html" };
        yield return new() { Name = "Notifications", EmbeddedResourcePath = "Jellyfin.Plugin.Notifications.Web.admin.html" };
        yield return new() { Name = "ManagerDiagnostics", EmbeddedResourcePath = "Jellyfin.Manager.Web.diagnostics.html" };
        yield return new() { Name = "ManagerAdminUI.js", EmbeddedResourcePath = "Suite.Web.admin-ui.js" };
        foreach (var page in base.GetPages().Concat(Jellyfin.Plugin.DeletionQueue.Plugin.GetPages()))
        {
            if (page.EmbeddedResourcePath == "Suite.Web.admin-ui.js") continue;
            page.EnableInMainMenu = false;
            yield return page;
        }
    }
}

public sealed class Registrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        var folder = new FileInfo(typeof(Plugin).Assembly.Location).Directory!;
        string[] legacy = ["AccountHub", "Notifications", "DiscordBridge", "DeletionQueue", "PrivateSyncPlay", "AutomaticDeletionRequests"];
        if (folder.Parent!.EnumerateDirectories().Any(dir => dir.FullName != folder.FullName &&
            !File.Exists(Path.Combine(dir.FullName, "Jellyfin.Manager.dll")) &&
            legacy.Any(name => File.Exists(Path.Combine(dir.FullName, $"Jellyfin.Plugin.{name}.dll")))))
            throw new InvalidOperationException("Stop Jellyfin and move the standalone plugin folders outside plugins. Keep configurations and data.");

        new AccountHub.PluginServiceRegistrator().RegisterServices(services, host);
        new Jellyfin.Plugin.Notifications.Registrator().RegisterServices(services, host);
        new Jellyfin.Plugin.DeletionQueue.ServiceRegistrator().RegisterServices(services, host);
        new Jellyfin.Plugin.PrivateSyncPlay.ServiceRegistrator().RegisterServices(services, host);
        new Jellyfin.Plugin.DiscordBridge.ServiceRegistrator().RegisterServices(services, host);
    }
}
