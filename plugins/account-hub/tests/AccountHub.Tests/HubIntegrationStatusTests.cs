using System.Text.Json;
using AccountHub.Api;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AccountHub.Tests;

public sealed class HubIntegrationStatusTests
{
    [Theory]
    [InlineData("ready", "unverified", "delegated-worker;storage-ready")]
    [InlineData("unhealthy", "unavailable", "delegated-storage")]
    [InlineData("malformed", "unverified", "notifications")]
    [InlineData("throws", "unverified", "notifications")]
    [InlineData("missing", "unavailable", "delegated")]
    public async Task DelegationNeverManufacturesWorkerReadiness(string mode, string state, string scope)
    {
        var services = new ServiceCollection(); var calls = 0;
        services.AddKeyedSingleton<Func<bool>>(NotificationIntegration.OwnerKey, (_, _) => () => true);
        if (mode != "missing") services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(NotificationIntegration.ServiceKey, (_, _) => (json, ct) =>
        {
            calls++; using var request = JsonDocument.Parse(json);
            Assert.Equal("health", request.RootElement.GetProperty("operation").GetString());
            Assert.NotEqual(Guid.Empty, request.RootElement.GetProperty("requestId").GetGuid());
            if (mode == "throws") throw new IOException("synthetic private provider error");
            return Task.FromResult(mode == "malformed" ? "{}" : Contract.Serialize(new { ok = true, data = new { ready = mode == "ready" } }));
        });
        using var provider = services.BuildServiceProvider(); var workers = new HubWorkerHealth(); workers.Set("notifications", "delegated");
        var result = await new HubIntegrationStatus(provider, workers).ReadAsync(default);
        Assert.Equal(state, result["notifications"].State); Assert.Equal(scope, result["notifications"].Scope);
        Assert.All(result.Values, value => Assert.False(value.Available));
        Assert.False(workers.IsRunning("notifications")); Assert.True(workers.Healthy);
        Assert.Equal(mode == "missing" ? 0 : 1, calls);
    }

    [Fact]
    public async Task AbsentOptionalProvidersDoNotHideRunningLocalWorkOrPretendExternalReadiness()
    {
        using var provider = new ServiceCollection().BuildServiceProvider(); var workers = new HubWorkerHealth();
        workers.Set("notifications", "running");
        var result = await new HubIntegrationStatus(provider, workers).ReadAsync(default);
        Assert.True(result["notifications"].Available); Assert.Equal("hub-local-worker", result["notifications"].Scope);
        Assert.False(result["seerr"].Available); Assert.Equal("external-provider", result["seerr"].Scope);
        Assert.False(result["security"].Available); Assert.True(workers.Healthy);
    }

    [Fact]
    public async Task DelegatedHealthHasADeadlineEvenWhenProviderIgnoresCancellation()
    {
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = new ServiceCollection()
            .AddKeyedSingleton<Func<bool>>(NotificationIntegration.OwnerKey, (_, _) => () => true)
            .AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(NotificationIntegration.ServiceKey, (_, _) => (_, _) => pending.Task)
            .BuildServiceProvider();
        try
        {
            var result = await new HubIntegrationStatus(provider, new()).ReadAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(result["notifications"].Available); Assert.Equal("unverified", result["notifications"].State);
        }
        finally { pending.TrySetResult("{}"); }
    }

    [Fact]
    public async Task UnknownOwnerDoesNotFallBackToAHealthyLocalWorker()
    {
        using var provider = new ServiceCollection().AddKeyedSingleton<Func<bool>>(NotificationIntegration.OwnerKey,
            (_, _) => () => throw new IOException("synthetic owner failure")).BuildServiceProvider();
        var workers = new HubWorkerHealth(); workers.Set("notifications", "running");
        Assert.False((await new HubIntegrationStatus(provider, workers).ReadAsync(default))["notifications"].Available);
    }
}
