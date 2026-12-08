using AccountHub.Core;

namespace AccountHub;

/// <summary>Process-local admission for native dashboard and Hub account creation.</summary>
public sealed class UserCreationQueue(TimeProvider clock)
{
    internal const int Capacity = 16; // Includes the running operation.
    internal static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim capacity = new(Capacity, Capacity);
    private readonly SemaphoreSlim gate = new(1, 1);
    private sealed class Scope { public volatile bool Active = true; }
    private readonly AsyncLocal<Scope?> hubScope = new();

    public Task<T> RunNativeAsync<T>(Func<Task<T>> action, CancellationToken ct) => RunAsync(action, false, ct);
    public Task<T> RunHubAsync<T>(Func<Task<T>> action, CancellationToken ct) => RunAsync(action, true, ct);

    private async Task<T> RunAsync<T>(Func<Task<T>> action, bool hub, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (hub && hubScope.Value is { Active: true }) return await action();
        if (!capacity.Wait(0, ct)) throw Busy();
        var entered = false;
        Scope? scope = null;
        try
        {
            using (var deadline = new CancellationTokenSource(WaitLimit, clock))
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token))
            {
                try { await gate.WaitAsync(wait.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested) { throw Busy(); }
                entered = true;
                ct.ThrowIfCancellationRequested();
                if (deadline.IsCancellationRequested) throw Busy();
            }
            if (hub) { scope = new Scope(); hubScope.Value = scope; }
            // Never race the operation against cancellation once admitted.
            return await action();
        }
        finally
        {
            if (scope is not null) { scope.Active = false; hubScope.Value = null; }
            if (entered) gate.Release();
            capacity.Release();
        }
    }

    internal const string BusyCode = "user_creation_busy";
    private static HubException Busy() => new(BusyCode, "User creation is busy. Try again shortly.", true);
}
