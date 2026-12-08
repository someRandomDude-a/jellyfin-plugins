using AccountHub.Core;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace AccountHub.Tests;

public sealed class UserCreationQueueTests
{
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeAndHubShareTheGateAndNestedHubCreationDoesNotDeadlock(bool hubFirst)
    {
        var queue = new UserCreationQueue(TimeProvider.System);
        var release = Signal();
        var reached = Signal();
        async Task<bool> First()
        {
            if (hubFirst) Assert.True(await queue.RunHubAsync(() => Task.FromResult(true), default));
            reached.SetResult();
            await release.Task;
            return true;
        }
        using var disconnected = new CancellationTokenSource();
        var first = hubFirst ? queue.RunHubAsync(First, disconnected.Token) : queue.RunNativeAsync(First, disconnected.Token);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var native = queue.RunNativeAsync(() => Task.FromResult(true), default);
        var hub = queue.RunHubAsync(() => Task.FromResult(true), default);
        disconnected.Cancel();
        Assert.False(first.IsCompleted);
        Assert.False(native.IsCompleted);
        Assert.False(hub.IsCompleted);
        release.SetResult();
        Assert.All(await Task.WhenAll(first, native, hub), value => Assert.True(value));
    }

    [Fact]
    public async Task SaturationAndCancelledWaitsNeverInvokeTheOperationOrLeakCapacity()
    {
        var queue = new UserCreationQueue(TimeProvider.System);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.RunNativeAsync(() => release.Task, default);
        using var waitCancellation = new CancellationTokenSource();
        var waiting = Enumerable.Range(1, UserCreationQueue.Capacity - 1)
            .Select(_ => queue.RunHubAsync(Never, waitCancellation.Token)).ToArray();
        var busy = await Assert.ThrowsAsync<HubException>(() => queue.RunNativeAsync(Never, default));
        Assert.Equal("user_creation_busy", busy.Code);
        Assert.True(busy.Retryable);
        await waitCancellation.CancelAsync();
        foreach (var task in waiting) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        var next = queue.RunHubAsync(() => Task.FromResult(true), default);
        Assert.False(next.IsCompleted);
        release.SetResult(true);
        Assert.True(await active);
        Assert.True(await next);

        static Task<bool> Never() => throw new InvalidOperationException("Unadmitted operation ran");
    }

    [Fact]
    public async Task WaitDeadlineDoesNotAbortOrReleaseAnAdmittedWrite()
    {
        var clock = new ManualClock();
        var queue = new UserCreationQueue(clock);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.RunNativeAsync(() => release.Task, default);
        var waiting = queue.RunHubAsync(() => Task.FromException<bool>(new InvalidOperationException("Expired operation ran")), default);
        clock.Expire();
        Assert.Equal("user_creation_busy", (await Assert.ThrowsAsync<HubException>(() => waiting)).Code);
        Assert.False(active.IsCompleted);
        release.SetResult(true);
        Assert.True(await active);
        Assert.True(await queue.RunHubAsync(() => Task.FromResult(true), default));
    }

    [Theory]
    [InlineData("", "/Users/New", "POST", true)]
    [InlineData("/suite", "/suite/users/new/", "POST", true)]
    [InlineData("/suite", "/Users/New", "POST", false)]
    [InlineData("/suite", "/suite/Users/New/other", "POST", false)]
    [InlineData("", "/Users/New", "GET", false)]
    public void MatchesOnlyTheConfiguredNativeCreationRoute(string prefix, string path, string method, bool matches)
    {
        var request = new DefaultHttpContext().Request;
        request.Method = method;
        request.Path = path;
        var candidate = NativeUserCreationMiddleware.NativeCreationPath(request);
        Assert.Equal(matches, candidate is not null && NativeUserCreationMiddleware.IsConfiguredPath(candidate, prefix));
    }

    [Fact]
    public async Task NativePipelineRunsAfterTheWaitAndMayRejectAnInitiallyEligibleCaller()
    {
        var queue = new UserCreationQueue(TimeProvider.System);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.RunHubAsync(() => release.Task, default);
        var auth = new NativeAuthority();
        var request = new DefaultHttpContext();
        var attempt = NativeUserCreationMiddleware.AdmitAsync(request, async context =>
        {
            Assert.True(context.Items.ContainsKey(NativeUserCreationMiddleware.Admission));
            var current = await auth.GetAuthorizationInfo(context);
            context.Response.StatusCode = current.IsAuthenticated ? 200 : 401;
        }, queue, auth);
        Assert.False(attempt.IsCompleted);
        Assert.Equal(0, auth.PipelineReads);
        auth.IsAuthenticated = false;
        release.SetResult(true);
        await active;
        await attempt;
        Assert.Equal(1, auth.PipelineReads);
        Assert.Equal(401, request.Response.StatusCode);
        Assert.False(request.Items.ContainsKey(NativeUserCreationMiddleware.Admission));
    }

    private sealed class NativeAuthority : IAuthorizationContext
    {
        public bool IsAuthenticated { get; set; } = true;
        public int PipelineReads { get; private set; }
        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpRequest request) =>
            Task.FromResult(new AuthorizationInfo { IsAuthenticated = IsAuthenticated, IsApiKey = true });
        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpContext context)
        {
            PipelineReads++;
            return GetAuthorizationInfo(context.Request);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private Tick? pending;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(UserCreationQueue.WaitLimit, dueTime);
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            return pending = new Tick(callback, state);
        }
        public void Expire() => pending!.Fire();

        private sealed class Tick(TimerCallback callback, object? state) : ITimer
        {
            private bool disposed;
            public void Fire() { if (!disposed) callback(state); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
