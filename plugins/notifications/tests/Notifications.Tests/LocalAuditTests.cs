using System.Text.Json;
using AccountHub.Api;
using AccountHub.Notifications;
using Jellyfin.Plugin.Notifications;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Notifications.Tests;

public sealed class LocalAuditTests : IDisposable
{
    private static byte[] ReadBytes(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var bytes = new MemoryStream(); stream.CopyTo(bytes); return bytes.ToArray();
    }
    private readonly string root = Path.Combine(Path.GetTempPath(), "opencode", "local-audit-" + Guid.NewGuid().ToString("N"));
    private Storage Storage()
    {
        var paths = new Mock<IApplicationPaths>(); paths.SetupGet(p => p.PluginConfigurationsPath).Returns(root); return new(paths.Object);
    }
    private static AuditEvent Entry(string subject = "subject") => new(1, Guid.NewGuid(), "notifications", "notifications.settings.changed", "success", DateTimeOffset.UtcNow, SubjectId: subject);

    [Fact]
    public async Task HistoricalProtectedRowsArePagedAndExportedWithoutCopyingHubHistoryOrChangingFiles()
    {
        var storage = Storage(); _ = storage.Protection();
        using var provider = new ServiceCollection().BuildServiceProvider(); var host = new NativeHost(provider, storage);
        var first = Entry("=FORMULA()"); await host.AppendAuditAsync(first, default);
        var second = Entry("<script>hostile</script>"); await host.AppendAuditAsync(second, default);
        var reader = new LocalAuditReader(storage);
        var newest = await reader.ReadAsync(0, 1, default); Assert.Equal(second, Assert.Single(newest.Items)); Assert.True(newest.HasMore);
        await host.AppendAuditAsync(Entry(), default); // Cursor does not drift when a new row is appended.
        var older = await reader.ReadAsync(newest.NextBefore!.Value, 1, default); Assert.Equal(first, Assert.Single(older.Items)); Assert.False(older.HasMore);
        Assert.Contains("\"'=FORMULA()\"", LocalAuditReader.Export(older, "csv"));
        Assert.Contains("notifications-local", LocalAuditReader.Export(older, "json"));
        var stable = ReadBytes(Path.Combine(storage.DirectoryPath, "audit.db"));
        await reader.ReadAsync(0, 25, default);
        Assert.Equal(stable, ReadBytes(Path.Combine(storage.DirectoryPath, "audit.db")));
    }

    [Fact]
    public async Task MissingLedgerDoesNotCreateStorageAndBoundsAreEnforced()
    {
        var storage = Storage(); var reader = new LocalAuditReader(storage);
        Assert.Empty((await reader.ReadAsync(0, 25, default)).Items); Assert.False(Directory.Exists(root));
        await Assert.ThrowsAsync<NotificationException>(() => reader.ReadAsync(-1, 25, default));
        await Assert.ThrowsAsync<NotificationException>(() => reader.ReadAsync(0, 101, default));
    }

    [Theory] [InlineData("UPDATE notification_audit SET hash='wrong'")]
    [InlineData("UPDATE notification_audit SET payload='unreadable'")]
    [InlineData("PRAGMA user_version=999")]
    public async Task CorruptionOrFutureSchemaFailsWithoutRepair(string sql)
    {
        var storage = Storage(); _ = storage.Protection(); using var provider = new ServiceCollection().BuildServiceProvider();
        await new NativeHost(provider, storage).AppendAuditAsync(Entry(), default);
        using (var db = new SqliteConnection("Pooling=False;Data Source=" + Path.Combine(storage.DirectoryPath, "audit.db")))
        { db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        var original = ReadBytes(Path.Combine(storage.DirectoryPath, "audit.db"));
        await Assert.ThrowsAnyAsync<Exception>(() => new LocalAuditReader(storage).ReadAsync(0, 25, default));
        Assert.Equal(original, ReadBytes(Path.Combine(storage.DirectoryPath, "audit.db")));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task AuditAuthorizationIsRecheckedBeforeReadsAndExports(bool export)
    {
        var user = Guid.NewGuid(); var admin = false; var host = new Mock<INotificationHost>();
        host.Setup(h => h.CurrentUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(user);
        host.Setup(h => h.UserExistsAsync(user, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        host.Setup(h => h.IsAdministratorAsync(user, It.IsAny<CancellationToken>())).ReturnsAsync(() => admin);
        using var services = new ServiceCollection().BuildServiceProvider();
        var context = new DefaultHttpContext(); context.Request.Headers.Authorization = "MediaBrowser Token=\"fixture\"";
        var controller = new LocalAuditController(host.Object, new(Storage()), services) { ControllerContext = new() { HttpContext = context } };
        Task<IActionResult> Invoke() => export ? controller.Export(new(), default) : controller.Read();
        Assert.Equal(403, Assert.IsType<ObjectResult>(await Invoke()).StatusCode);
        Assert.False(Directory.Exists(root));
        admin = true; Assert.IsType<JsonResult>(await Invoke());
        host.Verify(h => h.AuthorizeAuditAsync(context, It.IsAny<CancellationToken>()), Times.Once);
        context.Request.Headers.Origin = "https://foreign.invalid";
        Assert.Equal(403, Assert.IsType<ObjectResult>(await Invoke()).StatusCode);
        context.Request.Headers.Remove("Origin"); context.Request.Headers.Remove("Authorization");
        Assert.Equal(403, Assert.IsType<ObjectResult>(await Invoke()).StatusCode);
        host.Setup(h => h.CurrentUserAsync(context, It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await Invoke()).StatusCode);
    }

    [Fact]
    public async Task MissingOriginalKeysCannotCreateReplacementKeysOrAnEmptyLedger()
    {
        var storage = Storage(); _ = storage.Protection(); using var provider = new ServiceCollection().BuildServiceProvider();
        await new NativeHost(provider, storage).AppendAuditAsync(Entry(), default);
        var keys = Path.Combine(storage.DirectoryPath, "keys"); var saved = Path.Combine(root, "original-keys"); Directory.Move(keys, saved);
        await Assert.ThrowsAsync<InvalidDataException>(() => new LocalAuditReader(storage).ReadAsync(0, 25, default));
        Assert.False(Directory.Exists(keys));
        Directory.Move(saved, keys);
        Assert.Single((await new LocalAuditReader(storage).ReadAsync(0, 25, default)).Items);
    }

    public void Dispose()
    {
        foreach (var name in new[] { "notifications.db", "audit.db" })
        {
            var file = Path.Combine(root, "Notifications", name);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file }.ToString()); SqliteConnection.ClearPool(connection);
            using var timed = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, DefaultTimeout = 10 }.ToString()); SqliteConnection.ClearPool(timed);
        }
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
