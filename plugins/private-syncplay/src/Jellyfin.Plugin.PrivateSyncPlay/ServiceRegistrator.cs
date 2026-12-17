using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.SyncPlay;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Jellyfin.Plugin.PrivateSyncPlay.Api;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Logging;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using Jellyfin.Database.Implementations.Enums;
using AccountHub.Api;

namespace Jellyfin.Plugin.PrivateSyncPlay;

public sealed class ServiceRegistrator
#if !MANAGER
    : IPluginServiceRegistrator
#endif
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        Jellyfin.PluginSupport.SuiteDiagnostics.Register(services,"private-syncplay");
        AccountHub.Api.NotificationIntegration.RegisterNotificationTypes(services, new("private-syncplay", "1", [
            new("party.*", "Watch party activity", "A party starts or ends, or invitations, guests or permissions change", "explicit-users", new(), []) { Defaults = new(Importance: "low") }
        ]) { Grouping=new("partyId","Watch party") });
        var status = new PluginStatus();
        services.AddSingleton(status);
        services.Configure<MvcOptions>(o => o.Filters.Add<PartyErrors>());
        services.AddKeyedSingleton<Func<Guid, string, string, string, CancellationToken, Task<string>>>(WatchPartyClient.ServiceKey,
            (sp, _) => async (user, session, operation, json, token) => Jellyfin.PluginSupport.SuiteDiagnostics.WithErrorId(sp,"private-syncplay","Native watch-party command",status.IsAvailable
                ? await sp.GetRequiredService<WatchPartyService>().InvokeAsync(user, session, operation, json, token)
                 : "{\"statusCode\":503,\"error\":\"Private SyncPlay is unavailable.\"}"));
        if (!ServerCompatibility.Supports(applicationHost.ApplicationVersion))
        {
            status.Disable($"Private SyncPlay targets Jellyfin {ServerCompatibility.TargetAbi} only. The existing server engine was not replaced.");
            services.AddHostedService<PartyMaintenance>();
            return;
        }
        var core = services.LastOrDefault(x => x.ServiceType == typeof(ISyncPlayManager));
        var bindGroups = core?.ImplementationType is { } implementation ? NativePartyGroups.Bind(implementation) : null;
        if (bindGroups is null || core?.Lifetime != ServiceLifetime.Singleton)
        {
            status.Disable("Unsupported or conflicting SyncPlay registration. Private SyncPlay is disabled; the existing engine was not replaced.");
            services.AddHostedService<PartyMaintenance>();
            return;
        }
        services.Remove(core);
        services.AddSingleton(sp =>
        {
            var native = (ISyncPlayManager)ActivatorUtilities.CreateInstance(sp, core.ImplementationType!);
            return new CoreEngine(native) { Groups = bindGroups(native) };
        });
        services.AddSingleton<Func<Guid, NativePartyPlayback?>>(sp => sp.GetRequiredService<CoreEngine>().Groups!.Playback);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<Func<Configuration>>(_ => () => Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Plugin is not loaded."));
        services.AddSingleton<PartyStore>();
        services.AddSingleton<AccountHubClient>();
        services.AddSingleton(sp => new HubOutbox(Path.Combine(sp.GetRequiredService<IApplicationPaths>().DataPath, "private-syncplay", "integration-v1.db")));
        services.AddSingleton(sp => new HubPolicyService(sp.GetRequiredService<Func<Configuration>>(),
            c => (Plugin.Instance ?? throw new InvalidOperationException("Plugin unavailable.")).SaveHubConfiguration(c),
            () => sp.GetRequiredService<IUserManager>().GetUsers().Select(u => new HubUser(u.Id, u.Username,
                u.Permissions.Any(p => p.Kind == PermissionKind.IsAdministrator && p.Value),
                !u.Permissions.Any(p => p.Kind == PermissionKind.IsDisabled && p.Value))).ToArray(), sp.GetRequiredService<PartyStore>()));
        services.AddSingleton<HubIntegration>();
        services.AddHostedService(sp => sp.GetRequiredService<HubIntegration>());
        services.AddSingleton<PrivateSyncPlayManager>();
        services.AddSingleton<ISyncPlayManager>(sp => sp.GetRequiredService<PrivateSyncPlayManager>());
        services.AddSingleton<GuestMedia>();
        services.AddSingleton<GuestNativeStreams>();
        services.AddSingleton<GuestEncoding>();
        services.AddSingleton<GuestSubtitles>();
        services.AddSingleton<NativeWebStyles>();
        services.AddSingleton<GuestPlayerRegistry>();
        services.AddSingleton<WatchPartyService>();
        services.AddSingleton<IWatchPartyService>(sp => sp.GetRequiredService<WatchPartyService>());
        services.AddSingleton<IStartupFilter, WebInjection>();
        services.AddHostedService<PartyMaintenance>();
    }
}

public sealed class PartyErrors(PluginStatus status, ILogger<PartyErrors> logger) : IExceptionFilter, IResourceFilter
{
    private static bool IsPlugin(Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor action)
        => action is ControllerActionDescriptor controller && controller.ControllerTypeInfo.Assembly == typeof(Plugin).Assembly;
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (IsPlugin(context.ActionDescriptor))
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store, private";
            context.HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
            if (context.ActionDescriptor is ControllerActionDescriptor guest && guest.ControllerTypeInfo.AsType() == typeof(GuestController)
                && !GuestPlayerPolicy.KnownOperation(guest.ActionName))
                context.Result = new ObjectResult(new { Error = "Guest operation is not permitted." }) { StatusCode = 403 };
        }
        // Runs before controller activation, including when incompatible dependencies are deliberately not registered.
        if (IsPlugin(context.ActionDescriptor) && !status.IsAvailable)
            context.Result = new ObjectResult(new { Error = "Private SyncPlay is unavailable." }) { StatusCode = 503 };
    }
    public void OnResourceExecuted(ResourceExecutedContext context) { }
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is PartyException error)
            context.Result = new ObjectResult(new { Error = error.Message }) { StatusCode = error.Status };
        else if (IsPlugin(context.ActionDescriptor))
        {
            // Do not return paths, encoder arguments, invitation tokens or provider diagnostics to anonymous callers.
            logger.LogError("Private SyncPlay request failed ({ErrorType}).", context.Exception.GetType().Name);
            context.Result = new ObjectResult(new { Error = "Private SyncPlay could not complete this request." }) { StatusCode = 503 };
        }
        else return;
        context.ExceptionHandled = true;
    }
}

public sealed class PartyMaintenance(IServiceProvider services, PluginStatus status, ILogger<PartyMaintenance> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        PartyStore? store = null;
        GuestMedia? media = null;
        Plugin? plugin = null;
        void Cleanup()
        {
            try { media?.Dispose(); }
            catch (Exception error) { logger.LogError("Guest media cleanup failed ({ErrorType}); access remains disabled.", error.GetType().Name); }
        }
        void Fail(Exception? error = null)
        {
            status.Disable("Private SyncPlay safety checks failed. Restart after correcting the configuration or plugin conflict.");
            logger.LogError("{Failure} ({ErrorType})", status.Failure, error?.GetType().Name ?? "CompatibilityCheck");
            // Revoke access FIRST. Cleanup failures cannot preserve a usable guest credential.
            if (store is not null) lock (store.Gate) foreach (var id in store.Parties.Keys.ToArray()) store.Close(id);
            Cleanup();
        }
        void Changed(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration config)
        {
            try
            {
                lock (store!.Gate)
                {
                    store.Sweep((Configuration)config);
                    store.PublicChanges.Signal();
                    store.AllChanges.Signal();
                    media!.Reap();
                }
            }
            catch (Exception error) { Fail(error); }
        }
        try
        {
            if (!status.IsAvailable) { Fail(); return; }
            store = services.GetRequiredService<PartyStore>();
            var expected = services.GetRequiredService<PrivateSyncPlayManager>();
            if (!ReferenceEquals(services.GetRequiredService<ISyncPlayManager>(), expected)) { Fail(); return; }
            var sessions = services.GetRequiredService<MediaBrowser.Controller.Session.ISessionManager>();
            var users = services.GetRequiredService<MediaBrowser.Controller.Library.IUserManager>();
            media = services.GetRequiredService<GuestMedia>();
            plugin = Plugin.Instance ?? throw new InvalidOperationException("Plugin is not loaded.");
            expected.Config.Validate();
            plugin.ConfigurationChanged += Changed;
            while (!stoppingToken.IsCancellationRequested && status.IsAvailable)
            {
                await store.WaitForPartyAsync(stoppingToken);
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    if (!status.IsAvailable) return;
                    lock (store.Gate)
                    {
                        if (store.Parties.Count > 0)
                        {
                            var members = store.Parties.Values.SelectMany(x => x.Members).ToArray();
                            var memberIds = members.Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                            var identities = new Dictionary<Guid, Jellyfin.Database.Implementations.Entities.User?>();
                            Jellyfin.Database.Implementations.Entities.User? ReadUser(Guid id)
                            {
                                if (!identities.TryGetValue(id, out var user))
                                    identities[id] = user = users.GetUserById(id);
                                return user;
                            }
                            var active = sessions.Sessions.Where(x => memberIds.Contains(x.Id) && x.UserId != Guid.Empty).Where(x =>
                            {
                                var user = ReadUser(x.UserId);
                                return user is not null && user.SyncPlayAccess != Jellyfin.Database.Implementations.Enums.SyncPlayUserAccessType.None
                                    && !user.Permissions.Any(p => p.Kind == Jellyfin.Database.Implementations.Enums.PermissionKind.IsDisabled && p.Value);
                            }).ToLookup(x => x.Id, StringComparer.OrdinalIgnoreCase);
                            foreach (var member in members.Where(x => !active[x.Key].Any(s => s.UserId == x.Value)))
                                store.RemoveSession(member.Key);
                            store.Sweep(expected.Config);
                            foreach (var party in store.Parties.Values.ToArray())
                            {
                                // Native wait recovery can change playback without a wrapper request.
                                // Check only groups that were waiting, on the existing maintenance tick.
                                if (party.PlaybackAnchor?.State == MediaBrowser.Model.SyncPlay.GroupStateType.Waiting)
                                    expected.ObservePlayback(party);
                                foreach (var session in party.Members.Keys.Where(s => !expected.ContainsNativeSession(party, s)).ToArray())
                                    store.RemoveSession(session);
                                if (!store.Parties.ContainsKey(party.Id)) continue;
                                var owner = ReadUser(party.Owner);
                                if (owner is null || owner.Permissions.Any(p => p.Kind == Jellyfin.Database.Implementations.Enums.PermissionKind.IsDisabled && p.Value))
                                    expected.EndParty(party.Id);
                            }
                        }
                        // Reap any orphans before suspending the maintenance timer.
                        media.Reap();
                        if (store.Parties.Count == 0) break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception error) { Fail(error); }
        finally { if (plugin is not null) plugin.ConfigurationChanged -= Changed; Cleanup(); }
    }
}
