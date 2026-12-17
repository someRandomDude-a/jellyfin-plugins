using AccountHub.Api;
using Jellyfin.Plugin.DeletionQueue;
using MediaBrowser.Common.Configuration;
using System.Reflection;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace DeletionQueue.Tests;

public sealed class ScheduledTaskTests
{
    [Fact] public void DailyJobsHaveSeparateStableIdentitiesAndNoStartupDeletionTrigger() {
        var paths = DispatchProxy.Create<IApplicationPaths, SchedulePaths>();
        var presentation = new MediaPresentationService(null!, null!, null!, null!, paths, null!, TimeProvider.System);
        IScheduledTask[] tasks = [new RemovalMaintenanceTask(new(null!, null!, presentation, TimeProvider.System)), new OverlayGenerationTask(presentation)];
        Assert.Equal(2, tasks.Select(t => t.Key).Distinct().Count());
        foreach (var task in tasks) { var trigger = Assert.Single(task.GetDefaultTriggers()); Assert.Equal(TaskTriggerInfoType.DailyTrigger, trigger.Type); }
        Assert.Equal(TimeSpan.FromHours(3).Ticks, Assert.Single(tasks[0].GetDefaultTriggers()).TimeOfDayTicks);
        Assert.Equal(TimeSpan.FromHours(4).Ticks, Assert.Single(tasks[1].GetDefaultTriggers()).TimeOfDayTicks);
    }
    public class SchedulePaths : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == "get_DataPath" ? Path.GetTempPath() : throw new NotSupportedException();
    }

    [Fact] public async Task DisabledRequestsHaveNoTriggersOrManualExecution() {
        IScheduledTask[] tasks = [new RemovalMaintenanceTask(), new OverlayGenerationTask()];
        foreach (var task in tasks) {
            Assert.False(Assert.IsAssignableFrom<IConfigurableScheduledTask>(task).IsEnabled);
            Assert.Empty(task.GetDefaultTriggers());
            await Assert.ThrowsAsync<InvalidOperationException>(() => task.ExecuteAsync(new Progress<double>(), default));
        }
    }
    [Fact] public async Task MissingUnavailableOrMalformedRuleProviderNeverAuthorizesProgress() {
        var request = new AutomaticRuleCheck(Guid.NewGuid(), Guid.NewGuid(), "rule");
        using var missing = new ServiceCollection().BuildServiceProvider(); Assert.False(await new AutomaticRuleValidationClient(missing).MatchesAsync(request, default));
        foreach (var response in new[] { "{}", "null", "{\"matches\":\"true\"}", "bad json", "{\"matches\":false}" }) {
            var services = new ServiceCollection(); services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AutomaticRuleValidationClient.ServiceKey, (_, _) => (_, _) => Task.FromResult(response));
            using var provider = services.BuildServiceProvider(); Assert.False(await new AutomaticRuleValidationClient(provider).MatchesAsync(request, default));
        }
    }
    [Theory]
    [InlineData("{\"matches\":true,\"evaluation\":true}", true)]
    [InlineData("{\"matches\":false,\"evaluation\":false}", false)]
    [InlineData("{\"matches\":false,\"evaluation\":null}", null)]
    [InlineData("{\"matches\":false}", null)]
    [InlineData("{\"matches\":true}", true)]
    [InlineData("{\"matches\":true,\"evaluation\":false}", null)]
    [InlineData("{\"matches\":false,\"evaluation\":true}", null)]
    [InlineData("{\"matches\":true,\"evaluation\":\"true\"}", null)]
    [InlineData("null", null)]
    public async Task LifecycleRequiresExplicitConfirmedNoMatchAndRejectsContradictoryEvidence(string response, bool? expected)
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AutomaticRuleValidationClient.ServiceKey,
            (_, _) => (_, _) => Task.FromResult(response));
        using var provider = services.BuildServiceProvider();
        var client = new AutomaticRuleValidationClient(provider);
        var request = new AutomaticRuleCheck(Guid.NewGuid(), Guid.NewGuid(), "rule");
        Assert.Equal(expected, await client.EvaluateAsync(request, default));
        Assert.Equal(expected == true, await client.MatchesAsync(request, default));
    }

    [Fact]
    public async Task LifecycleProviderFailureIsUnavailableAndCallerCancellationPropagates()
    {
        var request = new AutomaticRuleCheck(Guid.NewGuid(), Guid.NewGuid(), "rule");
        using var missing = new ServiceCollection().BuildServiceProvider();
        Assert.Null(await new AutomaticRuleValidationClient(missing).EvaluateAsync(request, default));
        foreach (var cancel in new[] { false, true })
        {
            using var cancellation = new CancellationTokenSource();
            var services = new ServiceCollection();
            services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AutomaticRuleValidationClient.ServiceKey,
                (_, _) => (_, token) => {
                    if (cancel) { cancellation.Cancel(); return Task.FromCanceled<string>(token); }
                    throw new InvalidOperationException("Synthetic unavailable provider");
                });
            using var provider = services.BuildServiceProvider();
            var client = new AutomaticRuleValidationClient(provider);
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.EvaluateAsync(request, cancellation.Token));
            else Assert.Null(await client.EvaluateAsync(request, cancellation.Token));
        }
    }
}
