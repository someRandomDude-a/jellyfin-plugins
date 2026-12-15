using System.Diagnostics;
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
        long? deadline = null;
        var interval = TimeSpan.FromMinutes(1);
        try
        {
            while (!ct.IsCancellationRequested && runtime.Available)
            {
                var changes = runtime.TakeReevaluation();
                if (deadline is { } due && Stopwatch.GetElapsedTime(due) >= interval) changes = null;
                var retry = true;
                using var budget = changes is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget?.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    retry = await maintenance.ReevaluateAsync(budget?.Token ?? ct, changes);
                    warned = false;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (OperationCanceledException) when (budget?.IsCancellationRequested == true) { /* Fallback covers unfinished work. */ }
                catch
                {
                    if (!warned) logger.LogWarning("Request verification deferred. Check the saved connections and playback collector.");
                    warned = true;
                }

                if (changes is null) deadline = retry ? Stopwatch.GetTimestamp() : null;
                else
                {
                    if (retry) deadline ??= Stopwatch.GetTimestamp();
                    // Pace sustained event traffic independently of pending deadlines.
                    await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
                }
                if (!runtime.Available) break;
                // Only pending verification needs a timed fallback for deadlines
                // and provider changes without a Jellyfin event.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (deadline is { } start)
                {
                    var remaining = interval - Stopwatch.GetElapsedTime(start);
                    if (remaining <= TimeSpan.Zero) continue;
                    wait.CancelAfter(remaining);
                }
                try { if (!await runtime.Reevaluations.WaitToReadAsync(wait.Token)) break; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
