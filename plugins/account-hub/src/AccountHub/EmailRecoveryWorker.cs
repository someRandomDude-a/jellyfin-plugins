using System.Threading.Channels;
using AccountHub.Core;
using AccountHub.Notifications;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AccountHub;

internal sealed class EmailRecoveryRequests(TimeProvider clock)
{
    private readonly IngressLimiter limits = new(clock);
    private readonly Channel<(string Address, DateTimeOffset Deadline)> requests =
        Channel.CreateBounded<(string, DateTimeOffset)>(new BoundedChannelOptions(32) { SingleReader = true });

    internal bool Enqueue(string client, string address)
    {
        if (!limits.Allow("ip:" + DiscordLinkService.Hash(client), 5) || !limits.Allow("all", 30)) return false;
        // Do not expose another caller's mailbox cooldown or the worker's queue depth.
        if (limits.Allow("address:" + DiscordLinkService.Hash(address.ToUpperInvariant()), 1))
            requests.Writer.TryWrite((address, clock.GetUtcNow().AddSeconds(45)));
        return true;
    }

    internal IAsyncEnumerable<(string Address, DateTimeOffset Deadline)> Read(CancellationToken ct) =>
        requests.Reader.ReadAllAsync(ct);
}

internal sealed class EmailRecoveryWorker(EmailRecoveryRequests requests, SecurityMail mail,
    TimeProvider clock, ILogger<EmailRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in requests.Read(stoppingToken))
        {
            if (request.Deadline <= clock.GetUtcNow()) continue;
            try { await mail.RequestRecovery(request.Address, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Security.SecurityFailure) { }
            catch (Exception)
            {
                // No address, token or provider response. Never repeat an uncertain submission.
                logger.LogWarning("Email recovery could not be completed. Check security email settings.");
            }
        }
    }
}
