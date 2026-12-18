using AccountHub.Core;
using DiscordBridge.Api;
using Jellyfin.Plugin.UserManager.Services;
using Microsoft.Extensions.Hosting;

namespace AccountHub;

public sealed class InviteDeliveryWorker(HubStore store, InviteOnboardingService invites, DiscordBridgeClient bridge, PluginSettingsService settings) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!store.Ready)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    continue;
                }
                var attempted = await invites.DeliverWithOutcomeAsync(async (destination, token, ct) =>
                {
                    var config = await settings.GetAsync(ct);
                    if (!Uri.TryCreate(config.PublicBaseUrl, UriKind.Absolute, out var baseUrl) || baseUrl.Scheme != "https") return false;
                    var link = baseUrl.ToString().TrimEnd('/') + "/AccountHub/invite#token=" + token;
                    var reply = await bridge.CallSecretDeliveryAsync(new { destination, directMessage = true, text = "Accept your Jellyfin invitation: " + link, expiresAt = DateTimeOffset.UtcNow.AddMinutes(5) }, ct);
                    if (reply is not { } response) return false;
                    if (response.GetProperty("ok").GetBoolean())
                        return response.GetProperty("data").GetProperty("delivered").GetBoolean() ? true : null;
                    return response.GetProperty("error").GetProperty("code").GetString() is "denied" or "invalid_request" or "unavailable" ? false : null;
                }, stoppingToken);
                // Do not raise the existing transport rate limit when several
                // invitations arrive together.
                if (attempted) await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                await invites.WaitForDeliveryWorkAsync(stoppingToken);
                continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch { /* Secret-bearing transport exceptions must never be logged. Durable delivery status records uncertainty. */ }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
