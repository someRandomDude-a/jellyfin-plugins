using AccountHub.Api.Contracts;
using AccountHub.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using AccountHub.Notifications;
using AccountHub.Security;
using DiscordBridge.Api;
using Jellyfin.Plugin.UserManager.Data;
using Jellyfin.Plugin.UserManager.Services;
using Jellyfin.Plugin.UserManager.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace AccountHub;

public sealed class PluginServiceRegistrator
#if !MANAGER
    : IPluginServiceRegistrator
#endif
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        Jellyfin.PluginSupport.SuiteDiagnostics.Register(services,"account-hub");
        AccountHub.Api.NotificationIntegration.RegisterNotificationTypes(services, new("account-hub", "1", [
            new("*", "Other account activity", "Account activity without a more specific notification type", "event", new(), []) { Defaults = new(Importance: "low") },
            new("account.updated", "Account changes", "An account management operation completes", "administrators", new(), []) { Defaults = new(Importance: "silent") },
            new("notifications.delivery.failed", "Notification delivery problems", "A notification route needs review", "administrators", new(), []) { Defaults = new(Importance: "high") },
            new(InvitationNotificationCommands.NotificationType, "Invitation approval requests", "An invitation needs administrator approval",
                "administrators", new("standard", 300), []) { Commands = ["approve", "deny"], PushNavigation = "link", Defaults = new() },
            new(InvitationNotificationCommands.LinkType, "Signup link ready", "An approved signup link is ready for the requester",
                "explicit-users", new(), []) { Commands = ["reveal"], Defaults = new() }
        ]));
        services.AddSingleton<InvitationNotificationCommands>();
        AccountHub.Api.NotificationIntegration.RegisterNotificationCommands(services, "account-hub",
            sp => sp.GetRequiredService<InvitationNotificationCommands>().ProjectAsync);
        AccountHub.Api.NotificationIntegration.RegisterNotificationTypes(services, new("jellyfin-security", "1", [
            new("*", "Security alerts", "Jellyfin Security reports an account or server security event", "event", new("standard", 180), []) { Defaults = new(Importance: "high") }
        ]));
        services.AddSingleton(sp => new HubPaths(Path.Combine(
            sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "AccountHub")));
        services.AddSingleton<HubStore>(sp => new(sp.GetRequiredService<HubPaths>(), TimeProvider.System));
        services.AddSingleton<ProducerDispatcher>();
        services.AddSingleton<AccountHub.Api.NotificationEndpointAdapter>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<CommandGate>();
        services.AddSingleton<HubSettingsService>();
        services.AddSingleton<ExternalCommandGate>();
        services.AddSingleton<DiscordLinkService>();
        services.AddSingleton<LinkContinuationStore>();
        services.AddSingleton<IntegrationSecretService>();
        services.AddSingleton<HubHost>();
        services.AddSingleton<ISecuritySmtp, SecuritySmtp>();
        services.AddSingleton<SecurityMail>();
        services.AddSingleton<EmailRecoveryRequests>();
        services.AddHostedService<EmailRecoveryWorker>();
        services.DeferHubWorker<EmailRecoveryWorker>();
        services.AddSingleton<HubWorkerHealth>();
        services.AddSingleton<HubIntegrationStatus>();
        services.AddSingleton<NativeUserWrites>();
        services.AddSingleton<UserCreationQueue>();
        // Queue before Security and Jellyfin authenticate so neither evaluates
        // a queued request against authority captured before the wait.
        services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter, NativeUserCreationStartup>());
        services.Configure<MvcOptions>(options => options.Filters.Add(new NativeUserCreationFilter()));
        services.AddSingleton<NativeUserIntegrity>();
        services.AddHostedService(sp => sp.GetRequiredService<NativeUserIntegrity>());
        services.AddSingleton<IHubMaintenance, HubMaintenance>();
        AccountHub.Groups.GroupPolicyRegistration.AddHubGroupPolicy(services);
        AccountHub.Seerr.SeerrRegistration.AddHubSeerr(services);
        services.DeferHubWorker<AccountHub.Seerr.SeerrReconcileWorker>();
        services.AddSingleton<IInviteNativeProvisioner, InviteNativeProvisioner>();
        services.AddSingleton<InviteOnboardingService>();
        services.AddSingleton<InviteDefaultsService>();
        services.AddSingleton<InvitationOwnerService>();
        services.AddSingleton<IInvitationDirectory, InvitationDirectory>();
        services.AddSingleton<InvitationPolicyService>();
        services.AddSingleton<ProfileInvitationService>();
        services.AddSingleton<InvitationApplication>();
        services.AddSingleton<IInvitationDiscordState, InvitationDiscordState>();
        services.AddSingleton<InvitationAdmission>();
        services.AddSingleton<IInviteAdmission>(sp => sp.GetRequiredService<InvitationAdmission>());
        services.AddSingleton<InvitationSeerrQueue>();
        services.AddHostedService<InvitationWorkWorker>();
        services.DeferHubWorker<InvitationWorkWorker>();
        services.AddHostedService<InviteInboxWorker>();
        services.DeferHubWorker<InviteInboxWorker>();
        services.AddHostedService<InviteDeliveryWorker>();
        services.DeferHubWorker<InviteDeliveryWorker>();
        services.AddSingleton<Jellyfin.Plugin.PrivateSyncPlay.NativeWebStyles>();
        services.TryAddSingleton<INotificationHost>(sp => sp.GetRequiredService<HubHost>());
        services.AddSingleton<ISecurityHubHost>(sp => sp.GetRequiredService<HubHost>());
        services.AddAccountHubSecurity();
        services.AddSingleton<DiscordBridgeClient>();
        services.AddKeyedSingleton<Func<CancellationToken,Task<string?>>>(DiscordBridgeClient.PublicUrlKey,(sp,_)=>async ct=>(await sp.GetRequiredService<PluginSettingsService>().GetAsync(ct)).PublicBaseUrl);
#if !MANAGER
        services.TryAddSingleton<IDiscordTransport, DiscordTransport>();
        // Never replace Jellyfin's global Data Protection provider with plugin-owned keys.
        services.TryAddSingleton<NotificationStore>(sp => new(sp.GetRequiredService<NotificationOptions>(), sp.GetRequiredService<HubStore>().Protection, TimeProvider.System));
        services.AddAccountHubNotifications(sp => new NotificationOptions { DatabasePath = sp.GetRequiredService<HubPaths>().Database }, startWorker: false, registerProducer: false);
#endif
        services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AccountHub.Api.NotificationIntegration.HubAuditKey, (sp, _) => async (json, ct) =>
        {
            if (System.Text.Encoding.UTF8.GetByteCount(json) > AccountHub.Api.Contract.EventLimit) throw new ArgumentException("Audit too large");
            var entry = System.Text.Json.JsonSerializer.Deserialize<AccountHub.Api.AuditEvent>(json, AccountHub.Api.Contract.Json) ?? throw new ArgumentException("Missing audit");
            return AccountHub.Api.Contract.Serialize(await sp.GetRequiredService<HubHost>().AppendAuditAsync(entry, ct));
        });
        services.AddKeyedSingleton<Func<Guid, CancellationToken, Task<string?>>>("Notifications.DiscordLink.1", (sp, _) => sp.GetRequiredService<HubHost>().DiscordLinkAsync);
        services.AddSingleton<ISecurityReceiptStore, SecurityReceiptAdapter>();
        services.AddSingleton<ISecurityIngressBudget, SecurityIngressBudget>();
        services.AddControllers().AddApplicationPart(typeof(SecurityController).Assembly);
        services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options => options.Filters.Add(new Microsoft.AspNetCore.Mvc.TypeFilterAttribute(typeof(AccountHub.Api.HubBodyFilter))));
        services.AddSingleton<PluginStore>(sp => new(sp.GetRequiredService<HubPaths>().DataDirectory, "account-hub.db"));
        services.AddSingleton<SecretProtector>(sp => new(sp.GetRequiredService<HubPaths>().DataDirectory));
        services.AddSingleton<PluginSettingsService>();
        services.AddSingleton<IIntegrationSecretReader, LifecycleSecretReader>();
        services.AddSingleton<JellyfinUserService>();
        services.AddSingleton<SeerrClient>();
        services.AddSingleton<AuditService>();
        services.AddSingleton<IAuditSink, LifecycleAuditSink>();
        services.AddSingleton<IAdminNoticeSink, LifecycleNoticeSink>();
        services.AddSingleton<PresetService>();
        services.AddSingleton<AccountService>();
        services.AddSingleton<InviteService>();
        services.AddSingleton<Jellyfin.Plugin.UserManager.Services.NotificationService>();
        services.AddSingleton<DiscordWebhookClient>();
        services.AddSingleton<IDiscordMessageSender, LifecycleDiscordSender>();
        services.AddSingleton(sp => new Lazy<IDiscordMessageSender>(() => sp.GetRequiredService<IDiscordMessageSender>()));
        services.AddHttpClient("UserManager", client => client.Timeout = TimeSpan.FromSeconds(20)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }).RemoveAllLoggers();
        services.AddHttpClient("AccountHub.Local", client => client.Timeout = TimeSpan.FromSeconds(25)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }).RemoveAllLoggers();
        services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(Wire.ServiceKey,
            (sp, _) => (json, ct) => sp.GetRequiredService<HubStore>().Ready
                ? AccountHub.Notifications.NotificationService.DispatchHubAsync(json, ct, sp.GetRequiredService<HubHost>(),
                    sp.GetRequiredService<AccountHub.Notifications.NotificationService>)
                : sp.GetRequiredService<ProducerDispatcher>().DispatchAsync(json, ct));
        services.AddKeyedSingleton<Func<Microsoft.AspNetCore.Http.HttpContext, string, CancellationToken, Task<string>>>("AccountHub.ManagementAuthorization.1",
            (sp, _) => async (context, operation, ct) =>
            {
                try
                {
                    if (operation != "discord.settings") throw new SecurityFailure("invalid_request", 400);
                    await sp.GetRequiredService<HubHost>().AuthorizeAsync(context, CommandRisk.Operational, ct);
                    return System.Text.Json.JsonSerializer.Serialize(new { ok = true });
                }
                catch (SecurityFailure ex) { return System.Text.Json.JsonSerializer.Serialize(new { ok = false, code = ex.Code, status = ex.Status }); }
                catch (HubException) { return "{\"ok\":false,\"code\":\"unavailable\",\"status\":503}"; }
            });
        services.AddSingleton<DiscordIdentity>();
        services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(DiscordBridgeClient.IdentityKey,
            (sp, _) => async (json, ct) => Jellyfin.PluginSupport.SuiteDiagnostics.WithErrorId(sp,"account-hub","Discord account command",await sp.GetRequiredService<DiscordIdentity>().DispatchAsync(json, ct)));
        services.AddSingleton<IStartupFilter, HubStartup>();
        services.AddHostedService<FoundationWorker>();
        services.AddHostedService<CompositeWorker>();
    }
}
