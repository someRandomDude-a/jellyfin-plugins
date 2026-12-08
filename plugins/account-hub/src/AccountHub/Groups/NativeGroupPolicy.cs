using System.Text.Json;
using AccountHub.Api;
using AccountHub.Core;
using AccountHub.Core.Seerr;
using Jellyfin.Plugin.UserManager.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AccountHub.Groups;

public sealed class NativeGroupPolicy(IServiceProvider services) : IGroupPolicyNative
{
    private IUserManager Manager => services.GetRequiredService<IUserManager>();
    public UserPolicy Read(Guid id)
    {
        var user = Manager.GetUserById(id) ?? throw new HubException("not_found", "User no longer exists");
        return PolicyTools.Normalize(Manager.GetUserDto(user).Policy);
    }
    public Task WriteManagedAsync(Guid actor, Guid id, JsonElement patch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return services.GetRequiredService<NativeUserWrites>().ApplyManagedAsAdministratorAsync(actor, id, patch, ct);
    }
}

/// <summary>Native events schedule read-only drift checks. No implicit reconciliation or fire-and-forget effects.</summary>
public sealed class GroupDriftObserver(IServiceProvider services, GroupPolicyService policies) : BackgroundService
{
    private readonly SemaphoreSlim changed = new(0, 1);
    public long CheckedUsers { get; private set; }
    public long DriftedUsers { get; private set; }
    public string State { get; private set; } = "pending";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var manager = services.GetRequiredService<IUserManager>();
        void Signal() { if (changed.CurrentCount == 0) try { changed.Release(); } catch (SemaphoreFullException) { } }
        manager.OnUserUpdated += OnUpdated;
        void OnUpdated(object? sender, Jellyfin.Data.Events.GenericEventArgs<Jellyfin.Database.Implementations.Entities.User> user) => Signal();
        try
        {
            while (!services.GetRequiredService<MediaBrowser.Controller.IServerApplicationHost>().CoreStartupHasCompleted || !services.GetRequiredService<HubStore>().Ready)
                await Task.Delay(1000, stoppingToken);
            Signal();
            while (!stoppingToken.IsCancellationRequested)
            {
                await changed.WaitAsync(stoppingToken);
                // Coalesce event bursts without ever writing user policy.
                await Task.Delay(250, stoppingToken);
                try
                {
                    var skip = 0; long total = 0, drifted = 0;
                    while (true)
                    {
                        var page = await policies.ObserveDriftPageAsync(skip, stoppingToken);
                        total += page.Checked;
                        drifted += page.Drifted;
                        if (page.Scanned < 100) break;
                        skip += page.Scanned;
                    }
                    CheckedUsers = total; DriftedUsers = drifted; State = "ready";
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested) { State = "unavailable"; }
            }
        }
        finally { manager.OnUserUpdated -= OnUpdated; }
    }
}

public static class GroupPolicyRegistration
{
    public static IServiceCollection AddHubGroupPolicy(this IServiceCollection services)
    {
        services.AddSingleton<IGroupPolicyNative, NativeGroupPolicy>();
        services.AddSingleton<GroupPolicyService>();
        services.AddSingleton<ISeerrTemplateAuthority, SeerrTemplateAuthority>();
        services.AddSingleton<GroupDriftObserver>();
        services.AddHostedService(sp => sp.GetRequiredService<GroupDriftObserver>());
        services.AddHostedService<AccessTemplateWorker>();
        return services;
    }
}

public sealed class SeerrTemplateAuthority(IServiceProvider services) : ISeerrTemplateAuthority
{
    public Task<bool> MatchesAsync(Guid templateId, Guid userId, SeerrDesired desired, CancellationToken ct)
        => services.GetRequiredService<GroupPolicyService>().MatchesSeerrTemplateAsync(templateId, userId, desired, ct);
}

public sealed class AccessTemplateWorker(GroupPolicyService templates, HubStore store,
    MediaBrowser.Controller.IServerApplicationHost server, HubWorkerHealth health, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!server.CoreStartupHasCompleted || !store.Ready)
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = Timeout.InfiniteTimeSpan;
                try
                {
                    while (await templates.ProcessTemplateUpdateAsync(stoppingToken)) { }
                    if (await templates.NextTemplateUpdateAsync(stoppingToken) is { } due)
                        wait = TimeSpan.FromMilliseconds(Math.Clamp(due - clock.GetUtcNow().ToUnixTimeMilliseconds(), 1, 900_000));
                    health.Set("access-template-updates", "waiting");
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                {
                    health.Set("access-template-updates", "unavailable");
                }
                await templates.TemplateChanged.WaitAsync(wait, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
