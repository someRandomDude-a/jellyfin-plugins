using AccountHub;
using DiscordBridge.Api;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Xunit;

namespace AccountHub.Tests;

public sealed class InvitationDiscordStateTests
{
    public class ManagerProxy : DispatchProxy
    {
        public LocalPlugin[] Plugins { get; set; } = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name == "get_Plugins" ? Plugins : throw new NotSupportedException();
    }
    public class PluginProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name == "get_Version" ? new Version(1, 0, 0) : throw new NotSupportedException();
    }
    [Theory]
    [InlineData(PluginStatus.Disabled, "disabled")]
    [InlineData(PluginStatus.NotSupported, "unavailable")]
    [InlineData(PluginStatus.Malfunctioned, "unavailable")]
    public void UnsupportedOrFailedInstallationCannotBeMistakenForAnAbsentProvider(PluginStatus status, string expected)
    {
        var manager = DispatchProxy.Create<IPluginManager, ManagerProxy>();
        ((ManagerProxy)(object)manager).Plugins = [new LocalPlugin("unused", true, new PluginManifest { Id = Guid.Parse("4b047046-a550-4415-b204-4206f1f18201"), Version = "1.0.0", Status = status })];
        using var services = new ServiceCollection().AddSingleton(manager).BuildServiceProvider();
        Assert.Equal(expected, new InvitationDiscordState(services).State);
    }

    [Fact]
    public void InstalledRunningProviderWithNoAvailabilityContractWaitsRatherThanBypassingProof()
    {
        var manager = DispatchProxy.Create<IPluginManager, ManagerProxy>(); var plugin = DispatchProxy.Create<IPlugin, PluginProxy>();
        var local = new LocalPlugin("unused", true, new PluginManifest { Id = Guid.Parse("4b047046-a550-4415-b204-4206f1f18201"), Version = "1.0.0", Status = PluginStatus.Active }) { Instance = plugin };
        ((ManagerProxy)(object)manager).Plugins = [local];
        using var services = new ServiceCollection().AddSingleton(manager).BuildServiceProvider();
        Assert.Equal("unavailable", new InvitationDiscordState(services).State);
        using var ready = new ServiceCollection().AddSingleton(manager).AddKeyedSingleton<Func<string>>(DiscordBridgeClient.AvailabilityKey, (_, _) => () => "ready").BuildServiceProvider();
        Assert.Equal("ready", new InvitationDiscordState(ready).State);
    }
}
