using Jellyfin.LibraryNotifications;
using Jellyfin.Plugin.Notifications;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Notifications.Tests;

public sealed class LibraryRecoveryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "opencode", "library-recovery-" + Guid.NewGuid().ToString("N"));
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task WorkerRecoversStartupFailureWithoutDuplicateSubscriptionsOrReplayingUncertainJobs(bool wrapper)
    {
        var services = new ServiceCollection(); services.AddLogging();
        var paths = new Mock<IApplicationPaths>(); paths.SetupGet(p => p.PluginConfigurationsPath).Returns(root); services.AddSingleton(paths.Object);
        var calls = 0; var active = 0; var subscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var library = new Mock<ILibraryManager>();
        library.SetupAdd(l => l.ItemAdded += It.IsAny<EventHandler<ItemChangeEventArgs>>()).Callback(() => { Interlocked.Increment(ref active); subscribed.TrySetResult(); });
        library.SetupRemove(l => l.ItemAdded -= It.IsAny<EventHandler<ItemChangeEventArgs>>()).Callback(() => Interlocked.Decrement(ref active));
        services.AddSingleton(library.Object);
        var server = new Mock<IServerApplicationHost>();
        server.SetupGet(s => s.CoreStartupHasCompleted).Returns(() => { if (!wrapper && Interlocked.Increment(ref calls) == 1) throw new IOException("Temporary dependency outage"); return true; });
        services.AddSingleton(server.Object);
        new Registrator().RegisterServices(services, server.Object);
        if (wrapper) services.AddSingleton<LibraryNotifications>(sp => { if (Interlocked.Increment(ref calls) == 1) throw new IOException("Temporary initialization outage"); return new(sp, sp.GetRequiredKeyedService<LibraryNoticeStore>(Registrator.LibraryStoreKey)); });
        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredKeyedService<LibraryNoticeStore>(Registrator.LibraryStoreKey);
        var now = DateTimeOffset.UtcNow; var notice = new LibraryNotice(Guid.NewGuid(), Guid.NewGuid(), [], "movie", "fixture", "fixture", now, []);
        store.Capture(notice.ItemId, "movie", now, notice); store.InboxDone(notice.Id); store.DiscordUncertain(notice.Id);
        using Microsoft.Extensions.Hosting.BackgroundService worker = wrapper
            ? new NotificationLibraryWorker(provider, NullLoggerFactory.Instance)
            : new LibraryNoticeWorker(provider, provider.GetRequiredService<LibraryNotifications>(), NullLogger<LibraryNoticeWorker>.Instance, Registrator.LibraryStoreKey);
        await worker.StartAsync(default);
        try { await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(8)); Assert.Equal(1, active); Assert.True(calls >= 2); }
        finally { using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3)); await worker.StopAsync(deadline.Token); }
        Assert.Equal(0, active);
        // Completed inbox plus uncertain Discord job stays retained, not re-dispatched.
        Assert.Equal(1, System.Text.Json.JsonSerializer.SerializeToElement(store.Health()).GetProperty("uncertainDiscord").GetInt32());
    }

    [Fact]
    public void FailedStorageInitializationCanBeRetriedWithoutCachingTheException()
    {
        var paths = new Mock<IApplicationPaths>(); paths.SetupGet(p => p.PluginConfigurationsPath).Returns(root);
        var storage = new Storage(paths.Object); Directory.CreateDirectory(storage.DirectoryPath);
        using (var lease = new FileStream(Path.Combine(storage.DirectoryPath, "migration.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Assert.Throws<IOException>(() => storage.Database);
        Assert.True(File.Exists(storage.Database));
    }

    [Fact]
    public async Task ShutdownCancelsInitializationBackoffWithoutAnotherResolution()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        using var provider = new ServiceCollection().AddSingleton<LibraryNotifications>(_ => { Interlocked.Increment(ref calls); entered.TrySetResult(); throw new IOException("Temporary outage"); }).BuildServiceProvider();
        using var worker = new NotificationLibraryWorker(provider, NullLoggerFactory.Instance);
        await worker.StartAsync(default); await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1)); await worker.StopAsync(deadline.Token);
        Assert.Equal(1, calls);
    }

    public void Dispose()
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "Notifications", "notifications.db"), DefaultTimeout = 10, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite }.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
