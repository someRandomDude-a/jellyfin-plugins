using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.DependencyInjection;
using DeletionQueue.Infrastructure;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.DeletionQueue;

// No BasePlugin<T>: its catch-and-reset configuration loader is inappropriate for authorization state.
// All settings are revisioned inside the authenticated plugin-owned store instead.
#if MANAGER
public static class Plugin
{
    public static IEnumerable<PluginPageInfo> GetPages() => Pages();
#else
public sealed class Plugin : BasePlugin, IHasWebPages
{
    public Plugin()
    {
        var assembly = GetType().Assembly;
        SetAttributes(assembly.Location, Path.GetDirectoryName(assembly.Location)!, assembly.GetName().Version!);
    }

    public override Guid Id => Guid.Parse(GetType().Assembly.GetCustomAttribute<GuidAttribute>()!.Value);
    public override string Name => GetType().Assembly.GetCustomAttribute<AssemblyTitleAttribute>()!.Title;
    public override string Description => GetType().Assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()!.Description;

    public IEnumerable<PluginPageInfo> GetPages() => Pages();
#endif

    private static IEnumerable<PluginPageInfo> Pages()
    {
        var web = typeof(Plugin).Namespace + ".Web.";
        yield return new PluginPageInfo
        {
            Name = "DeletionQueueAdmin", DisplayName = "Deletion Requests", EnableInMainMenu = true,
            MenuIcon = "delete", EmbeddedResourcePath = web + "admin.html"
        };
        yield return new PluginPageInfo { Name = "DeletionQueueAdmin.js", EmbeddedResourcePath = web + "admin.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueArrConnections.js", EmbeddedResourcePath = web + "arr-connections.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueWorkflows.js", EmbeddedResourcePath = web + "workflows.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueWorkspace.js", EmbeddedResourcePath = web + "workspace.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueRules.js", EmbeddedResourcePath = web + "rules.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueRulesEngine.js", EmbeddedResourcePath = web + "rules-engine.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueRulesCircuit.js", EmbeddedResourcePath = web + "rules-circuit.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueRulesRouting.js", EmbeddedResourcePath = web + "rules-routing.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueTimeline.js", EmbeddedResourcePath = web + "timeline.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueAdminUI.js", EmbeddedResourcePath = "Suite.Web.admin-ui.js" };
        yield return new PluginPageInfo { Name = "DeletionQueuePresentation.js", EmbeddedResourcePath = web + "presentation.js" };
        yield return new PluginPageInfo { Name = "DeletionQueueOverlayEditor.js", EmbeddedResourcePath = web + "overlay-editor.js" };
    }
}

public sealed class ServiceRegistrator
#if !MANAGER
    : IPluginServiceRegistrator
#endif
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        Jellyfin.PluginSupport.SuiteDiagnostics.Register(services,"deletion-queue");
        AccountHub.Api.NotificationIntegration.RegisterNotificationTypes(services, new("deletion-queue", "1", [
            new("proposal.approval_required","Removal approvals","A removal request enters or leaves administrator review","administrators",new(),[new("Review approvals","normal")]) { Defaults = new() },
             new("proposal.*", "Removal requests and consent", "A removal request changes or needs consent", "explicit-users", new(), [new("Review request")]) { Commands = ["allow", "keep", "undo"], KeepNavigationActions = true, Defaults = new() },
            new("proposal.uncertain", "Unconfirmed removals", "A removal request reports that the deletion outcome is unknown", "event", new(), [new("Review request")]) { Commands = ["allow", "keep", "undo"], Defaults = new(Importance: "high") },
            new("removal.playback_reset", "Removal delayed by playback", "Playing media pending removal restarts its waiting period", "explicit-users", new() { ToastSeconds = 6 }, [new("View request")]) { Commands = ["undo"], KeepNavigationActions = true, Defaults = new() },
            new("alert.removal_uncertain", "Removal problems to review", "The deletion outcome cannot be confirmed and needs administrator review", "administrators", new("standard", 180), [new("Review deletion", "normal")]) { Defaults = new(Importance: "high") }
        ]));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<HubAvailability>();
        services.AddSingleton<AccountHub.Api.AccountHubClient>();
        services.AddSingleton<QueueRuntime>();
        services.AddSingleton(sp => new Jellyfin.Plugin.AutomaticDeletionRequests.AutomaticSubmissionHistory(sp.GetRequiredService<QueueRuntime>().Read));
        services.AddSingleton<LiveIdentity>();
        services.AddSingleton<TargetResolver>();
        services.AddSingleton<ArrTargetResolver>();
        services.AddSingleton<IArrClientFactory, ArrClientFactory>();
        services.AddSingleton<SeerrRequesterConnections>();
        services.AddSingleton<LibraryRequesterMetadata>();
        services.AddKeyedSingleton<Func<Guid,CancellationToken,Task<Guid[]?>>>("Notifications.LibraryRequesters.1",(sp,_)=>sp.GetRequiredService<LibraryRequesterMetadata>().ReadAsync);
        services.AddSingleton<NotificationCommands>();
        services.AddSingleton<RequestWorkflowService>();
        services.AddSingleton<WorkflowPlaybackMetadata>();
        services.AddSingleton<WorkflowInboxDispatcher>();
        services.AddSingleton<AutomaticRequests>();
        services.AddSingleton<AccountHub.Api.DeletionRequestsClient>();
        services.AddSingleton<Jellyfin.Plugin.AutomaticDeletionRequests.RuleStore>();
        services.AddSingleton<Jellyfin.Plugin.AutomaticDeletionRequests.RuleRunner>();
        services.AddSingleton<Jellyfin.Plugin.AutomaticDeletionRequests.IArrMetadataReader, Jellyfin.Plugin.AutomaticDeletionRequests.QueueArrMetadataReader>();
        services.AddSingleton<Jellyfin.Plugin.AutomaticDeletionRequests.ArrMetadata>();
        services.AddSingleton<Jellyfin.Plugin.AutomaticDeletionRequests.JellyfinMetadata>();
        services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AccountHub.Api.AutomaticRuleValidationClient.ServiceKey,
            (sp, _) => sp.GetRequiredService<Jellyfin.Plugin.AutomaticDeletionRequests.RuleRunner>().ValidateAsync);
        services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AccountHub.Api.DeletionRequestsClient.ServiceKey,
            (sp, _) => sp.GetRequiredService<AutomaticRequests>().SubmitAsync);
        AccountHub.Api.NotificationIntegration.RegisterNotificationCommands(services, "deletion-queue", sp => sp.GetRequiredService<NotificationCommands>().DispatchAsync);
        AccountHub.Api.NotificationIntegration.RegisterNotificationAccess(services, "deletion-queue", sp => (user, json, _) =>
        {
            try {
                var entry = System.Text.Json.JsonSerializer.Deserialize<AccountHub.Api.NotificationEvent>(json, AccountHub.Api.Contract.Json);
                var raw = entry?.Metadata?.GetValueOrDefault("proposalId");
                if (!Guid.TryParse(raw, out var id)) return Task.FromResult(false);
                var state = sp.GetRequiredService<QueueRuntime>().Read();
                var request = state.Proposals.FirstOrDefault(p => p.Id == id);
                if (request is null || !sp.GetRequiredService<LiveIdentity>().Account(user).Enabled || !sp.GetRequiredService<TargetResolver>().Accessible(user, request)) return Task.FromResult(false);
                if (entry!.Metadata?.TryGetValue("workflowNotificationId", out var workflowId) == true)
                {
                    if (!Guid.TryParse(workflowId, out var noticeId) || entry.EventId != noticeId || request.Workflow?.Runtime.Notifications.GetValueOrDefault(noticeId.ToString("D")) is not { } intent || intent.UserId != user) return Task.FromResult(false);
                    return Task.FromResult(!RequestWorkflowService.Mutable(request) || sp.GetRequiredService<RequestWorkflowService>().RecipientCurrent(state, request, intent));
                }
                return Task.FromResult(true);
            } catch { return Task.FromResult(false); }
        });
        services.AddSingleton<EnhancedConnection>();
        services.AddSingleton<ISeerrClientFactory, SeerrClientFactory>();
        services.AddSingleton<ActivityFence>();
        services.AddSingleton<LivePlaybackDates>();
        services.AddSingleton<ActivityInventory>();
        services.AddSingleton<ArtworkRenderer>();
        services.AddSingleton<MediaPresentationService>();
        services.AddSingleton<RemovalMaintenanceService>();
        services.AddSingleton<AccountHub.Api.AutomaticRuleValidationClient>();
        services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AccountHub.Api.DeletionRequestsClient.CollectionsServiceKey,
            (sp, _) => async (_, ct) => { await sp.GetRequiredService<MediaPresentationService>().SyncAsync(ct, syncArtwork: false); return "{}"; });
        services.AddTransient<SeerrExecutionGateway>();
        services.AddTransient<DirectArrExecutionGateway>();
        services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, WebInjection>();
        services.AddHostedService<ActivityWorker>();
        services.AddHostedService<ExecutionWorker>();
        services.AddHostedService<QueueReevaluationWorker>();
        services.AddHostedService<HubDispatcher>();
    }
}
