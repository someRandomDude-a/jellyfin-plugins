using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DeletionQueue;

// Coalesced configuration/action refresh, NOT another deletion schedule.
public sealed class QueueReevaluationWorker(QueueRuntime runtime,RemovalMaintenanceService maintenance,ILogger<QueueReevaluationWorker> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();
        var warned = false;
        try
        {
            while (!ct.IsCancellationRequested && runtime.Available)
            {
                while (runtime.Reevaluations.TryRead(out _)) { }
                var retry = true;
                try
                {
                    retry = await maintenance.ReevaluateAsync(ct);
                    warned = false;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch
                {
                    if (!warned) logger.LogWarning("Request verification deferred. Check the saved connections and playback collector.");
                    warned = true;
                }

                if (!runtime.Available) break;
                // Only pending verification needs a timed fallback for deadlines
                // and provider changes without a Jellyfin event.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (retry) wait.CancelAfter(TimeSpan.FromMinutes(1));
                try { if (!await runtime.Reevaluations.WaitToReadAsync(wait.Token)) break; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
