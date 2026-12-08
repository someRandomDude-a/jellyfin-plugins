using Jellyfin.LibraryNotifications;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MediaBrowser.Controller.Library;
using Moq;
using Xunit;

namespace Notifications.Tests;

public sealed class LibraryRegistrationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "opencode", "library-registration-" + Guid.NewGuid().ToString("N"));

    [Theory] [InlineData("Notifications.LibraryStore.1")] [InlineData("DiscordBridge.LibraryStore.1")]
    public async Task WorkerProcessesOnlyItsExplicitOwnerStore(string owner)
    {
        var services = new ServiceCollection();
        var server = new Mock<IServerApplicationHost>(); server.SetupGet(s => s.CoreStartupHasCompleted).Returns(true);
        services.AddSingleton(server.Object); services.AddSingleton(new Mock<ILibraryManager>().Object);
        var inbox = new LibraryNoticeStore(Path.Combine(root, "inbox.db"));
        var transport = new LibraryNoticeStore(Path.Combine(root, "transport.db"));
        services.AddKeyedSingleton("Notifications.LibraryStore.1", inbox);
        services.AddKeyedSingleton("DiscordBridge.LibraryStore.1", transport);
        services.AddSingleton<LibraryNoticeStore>(_ => throw new InvalidOperationException("unscoped library store resolved"));
        var now = DateTimeOffset.UtcNow;
        var privateNotice = new LibraryNotice(Guid.NewGuid(), Guid.NewGuid(), [], "movie", "Private", "Private", now, [Guid.NewGuid()]);
        var sharedNotice = new LibraryNotice(Guid.NewGuid(), Guid.NewGuid(), [], "movie", "Shared", "Shared", now, []);
        inbox.Capture(privateNotice.ItemId, "movie", now, privateNotice);
        transport.Capture(sharedNotice.ItemId, "movie", now, sharedNotice);
        using var provider = services.BuildServiceProvider();
        var host = new WorkerHost();
        using var worker = new LibraryNoticeWorker(provider, host, NullLogger<LibraryNoticeWorker>.Instance, owner);
        await worker.StartAsync(default);
        try
        {
            var delivered = await host.Delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var expected = owner == "Notifications.LibraryStore.1" ? privateNotice : sharedNotice;
            Assert.Equal(expected.Id, delivered.Id); Assert.Equal(expected.ItemId, delivered.ItemId);
            Assert.Equal(expected.Audience, delivered.Audience);
        }
        finally { using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)); await worker.StopAsync(deadline.Token); }
        var untouched = owner == "Notifications.LibraryStore.1" ? transport : inbox;
        var pending = Assert.Single(untouched.Due(now.AddMinutes(1)));
        Assert.False(pending.InboxDone); Assert.Equal(0, pending.DiscordState);
    }

    private sealed class WorkerHost : ILibraryNoticeHost
    {
        public TaskCompletionSource<LibraryNotice> Delivered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ObserveNative => false;
        public bool Ready => true;
        public bool CaptureLocally => false;
        public bool IncludeAudience => false;
        public bool DirectDiscord => false;
        public bool DiscordConnected => true;
        public Task<bool> InboxAsync(LibraryNotice notice, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> DiscordAsync(LibraryNotice notice, CancellationToken ct) { Delivered.TrySetResult(notice); return Task.FromResult(true); }
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void OwnersRetainSeparateStoresAndSettingsInEitherRegistrationOrder(bool bridgeFirst)
    {
        var services = new ServiceCollection(); services.AddLogging();
        var paths = new Mock<IApplicationPaths>(); paths.SetupGet(p => p.PluginConfigurationsPath).Returns(root);
        services.AddSingleton(paths.Object);
        var host = new Mock<IServerApplicationHost>().Object;
        void Notifications() => new Jellyfin.Plugin.Notifications.Registrator().RegisterServices(services, host);
        void Bridge() => new Jellyfin.Plugin.DiscordBridge.ServiceRegistrator().RegisterServices(services, host);
        if (bridgeFirst) { Bridge(); Notifications(); } else { Notifications(); Bridge(); }
        // An unrelated/default registration must never be used by either owner.
        services.AddSingleton<LibraryNoticeStore>(_ => throw new InvalidOperationException("unscoped library store resolved"));
        using var provider = services.BuildServiceProvider();
        var inbox = provider.GetRequiredKeyedService<LibraryNoticeStore>("Notifications.LibraryStore.1");
        var transport = provider.GetRequiredKeyedService<LibraryNoticeStore>("DiscordBridge.LibraryStore.1");
        Assert.NotSame(inbox, transport);
        Assert.Same(inbox, provider.GetRequiredKeyedService<LibraryNoticeStore>("Notifications.LibraryStore.1"));
        inbox.SaveSettings(new(0, true) { LibraryIds = [Guid.NewGuid()] });
        Assert.False(transport.Settings().Enabled);
        Assert.True(provider.GetRequiredService<Jellyfin.Plugin.Notifications.LibraryNotifications>().CaptureLocally);
        var now = DateTimeOffset.UtcNow;
        var privateItem = Guid.NewGuid(); var sharedItem = Guid.NewGuid();
        Assert.True(inbox.Capture(privateItem, "movie", now));
        Assert.True(transport.Capture(sharedItem, "movie", now));
        Assert.Equal(privateItem, Assert.Single(inbox.Due(now.AddMinutes(1))).ItemId);
        Assert.Equal(sharedItem, Assert.Single(transport.Due(now.AddMinutes(1))).ItemId);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
