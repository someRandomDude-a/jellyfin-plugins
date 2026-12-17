using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Jellyfin.Manager;

// Decide once, before a worker can create a new store. Never infer membership
// from a later restart, when the original upgrade evidence may have changed.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ModuleSelection(int Version, bool Accounts, bool Notifications, bool Requests, bool Parties, bool Discord)
    : IApplicationModelConvention
{
    internal static readonly ModuleSelection None = new(1, false, false, false, false, false);
    internal static ModuleSelection Current { get; set; } = None;

    internal static ModuleSelection Load(IApplicationPaths paths)
    {
        var config = paths.PluginConfigurationsPath;
        var directory = Path.Combine(config, "JellyfinManager");
        var file = Path.Combine(directory, "modules.json");
        if (Directory.Exists(directory))
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > 4096) throw new InvalidDataException();
            using var document = JsonDocument.Parse(stream);
            var fields = document.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
            if (fields.Length != 6 || fields.Distinct(StringComparer.Ordinal).Count() != fields.Length ||
                document.RootElement.Deserialize<ModuleSelection>() is not { Version: 1 } saved)
                throw new InvalidDataException();
            return saved;
        }

        bool Store(string parent, string name)
        {
            try { _ = File.GetAttributes(Path.Combine(parent, name)); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
        var detected = new ModuleSelection(1,
            Store(config, "AccountHub"), Store(config, "Notifications"),
            Store(paths.DataPath, "deletion-queue") || Store(paths.DataPath, "automatic-deletion-requests"),
            Store(config, "Jellyfin.Plugin.PrivateSyncPlay.xml") || Store(paths.DataPath, "private-syncplay"),
            Store(config, "DiscordBridge"));
        var selection = detected == None ? new ModuleSelection(1, true, true, true, true, true) : detected;
        // Commit the entire directory together. An interrupted first write
        // leaves no active selection and no module has yet been started.
        var staging = directory + ".new";
        Directory.CreateDirectory(staging);
        using (var output = new FileStream(Path.Combine(staging, "modules.json"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, selection);
            output.Flush(true);
        }
        Directory.Move(staging, directory);
        return selection;
    }

    public void Apply(ApplicationModel application)
    {
        // Jellyfin discovers controllers independently of service registration.
        for (var i = application.Controllers.Count - 1; i >= 0; --i)
        {
            var assembly = application.Controllers[i].ControllerType.Assembly;
            if ((!Accounts && (assembly == typeof(AccountHub.PluginServiceRegistrator).Assembly ||
                               assembly == typeof(AccountHub.Security.SecurityController).Assembly)) ||
                (!Notifications && assembly == typeof(Jellyfin.Plugin.Notifications.Registrator).Assembly) ||
                (!Requests && assembly == typeof(Jellyfin.Plugin.DeletionQueue.ServiceRegistrator).Assembly) ||
                (!Parties && assembly == typeof(Jellyfin.Plugin.PrivateSyncPlay.ServiceRegistrator).Assembly) ||
                (!Discord && assembly == typeof(Jellyfin.Plugin.DiscordBridge.ServiceRegistrator).Assembly))
                application.Controllers.RemoveAt(i);
        }
    }
}
