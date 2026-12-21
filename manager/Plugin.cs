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
    : Jellyfin.Plugin.PrivateSyncPlay.Plugin(paths, serializer), AccountHub.Api.IManagerModules
{
    public bool IsRegistered(Guid module) => module.ToString() switch
    {
        "bc9c3d3e-6da3-4ee5-91cd-c429d58ad901" => ModuleSelection.Current.Accounts,
        "c18d78ec-4b70-47cf-a0d2-936d987c37ba" => ModuleSelection.Current.Notifications,
        "09514a9e-f7a0-4c5a-91bc-3a46338298ca" => ModuleSelection.Current.Parties,
        "4b047046-a550-4415-b204-4206f1f18201" => ModuleSelection.Current.Discord,
        "3de88ba1-6d5c-49f5-854b-65a72f473f21" => ModuleSelection.Current.Requests,
        _ => false
    };
    public override Guid Id => ManagerIdentity.Id;
    public override string Name => "Jellyfin Manager";
    public override string Description => "Accounts, notifications, watch parties, deletion requests and Discord.";

    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        if (!ModuleSelection.Current.Parties) throw new InvalidOperationException("Watch parties are off.");
        base.UpdateConfiguration(configuration);
    }

    public override IEnumerable<PluginPageInfo> GetPages()
    {
        var modules = ModuleSelection.Current;
        yield return new() { Name = "JellyfinManager", DisplayName = Name, MenuIcon = "tune",
            MenuSection = "Plugins", EnableInMainMenu = true, EmbeddedResourcePath = modules.Accounts
                ? "Jellyfin.Manager.Web.home.html" : "Jellyfin.Manager.Web.diagnostics.html" };
        const string off = "Jellyfin.Manager.Web.disabled.html";
        yield return new() { Name = "AccountHub", EmbeddedResourcePath = modules.Accounts ? "AccountHub.Configuration.configPage.html" : off };
        yield return new() { Name = "DiscordBridge", EmbeddedResourcePath = modules.Discord ? "Jellyfin.Plugin.DiscordBridge.Web.settings.html" : off };
        yield return new() { Name = "Notifications", EmbeddedResourcePath = modules.Notifications ? "Jellyfin.Plugin.Notifications.Web.admin.html" : off };
        yield return new() { Name = "ManagerDiagnostics", EmbeddedResourcePath = "Jellyfin.Manager.Web.diagnostics.html" };
        yield return new() { Name = "ManagerAdminUI.js", EmbeddedResourcePath = "Suite.Web.admin-ui.js" };
        foreach (var page in base.GetPages().Concat(Jellyfin.Plugin.DeletionQueue.Plugin.GetPages()))
        {
            if (page.EmbeddedResourcePath == "Suite.Web.admin-ui.js") continue;
            if ((!modules.Parties && page.Name.StartsWith("privateSyncPlay", StringComparison.OrdinalIgnoreCase)) ||
                (!modules.Requests && page.Name == "DeletionQueueAdmin")) page.EmbeddedResourcePath = off;
            page.EnableInMainMenu = false;
            yield return page;
        }
    }
}

public sealed class Registrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        ModuleSelection modules;
        try
        {
            var folder = new FileInfo(typeof(Plugin).Assembly.Location).Directory!;
            string[] legacy = ["AccountHub", "Notifications", "DiscordBridge", "DeletionQueue", "PrivateSyncPlay", "AutomaticDeletionRequests", "UserManager"];
            if (folder.Parent!.EnumerateDirectories().Any(dir => dir.FullName != folder.FullName &&
                !File.Exists(Path.Combine(dir.FullName, "Jellyfin.Manager.dll")) &&
                legacy.Any(name => File.Exists(Path.Combine(dir.FullName, $"Jellyfin.Plugin.{name}.dll")))))
                throw new InvalidOperationException("Conflicting plugin binaries.");
            var paths = services.Last(s => s.ServiceType == typeof(IApplicationPaths)).ImplementationInstance as IApplicationPaths;
            modules = paths is null ? ModuleSelection.None : ModuleSelection.Load(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or InvalidDataException)
        {
            modules = ModuleSelection.None;
        }
        ModuleSelection.Current = modules;
        services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options => options.Conventions.Add(modules));
        if (modules.Accounts) new AccountHub.PluginServiceRegistrator().RegisterServices(services, host);
        if (modules.Notifications) new Jellyfin.Plugin.Notifications.Registrator().RegisterServices(services, host);
        if (modules.Requests) new Jellyfin.Plugin.DeletionQueue.ServiceRegistrator().RegisterServices(services, host);
        if (modules.Parties) new Jellyfin.Plugin.PrivateSyncPlay.ServiceRegistrator().RegisterServices(services, host);
        if (modules.Discord) new Jellyfin.Plugin.DiscordBridge.ServiceRegistrator().RegisterServices(services, host);
    }
}
