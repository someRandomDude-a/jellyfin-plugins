using System.Security.Cryptography;
using AccountHub.Api.Contracts;
using AccountHub.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AccountHub.Tests;

public sealed class FingerprintIntegrityTests
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task EstablishedTotalSecretLossNeverCreatesReplacementKey(bool keepMarker)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        await f.Store.AppendAuditAsync(new AuditEvent { EventId = Guid.NewGuid(), Source = "account-hub", EventType = "test.identity", OccurredAt = f.Clock.Now });
        var actor = Guid.NewGuid(); var command = Guid.NewGuid();
        await Assert.ThrowsAsync<IOException>(() => new ExternalCommandGate(f.Store, f.Clock).ExecuteAsync(actor, "user.test", command, 0, new { }, (_, _) => Task.CompletedTask, _ => throw new IOException("Synthetic uncertain effect")));
        var receipt = await f.Store.ReadAsync((db, ct) => db.Commands.AsNoTracking().SingleAsync(ct));
        var events = await f.Store.ReadAsync((db, ct) => db.Audit.OrderBy(x => x.Sequence).Select(x => x.EventJson).ToArrayAsync(ct));
        await f.ExecuteSqlAsync("DELETE FROM integration_secrets;");
        if (!keepMarker) File.Delete(Path.Combine(f.Paths.DataDirectory, "installation.id"));
        var keys = Directory.GetFiles(f.Paths.Keys).ToDictionary(file => Path.GetFileName(file)!, File.ReadAllBytes);
        using var reopened = f.Reopen(); await Assert.ThrowsAsync<CryptographicException>(() => reopened.InitializeAsync());
        Assert.False(reopened.Ready); Assert.Equal("storage_recovery_required", reopened.FailureCode);
        await using var db = new AccountHub.Core.Data.AccountHubDbContext(new DbContextOptionsBuilder<AccountHub.Core.Data.AccountHubDbContext>().UseSqlite("Pooling=False;Data Source=" + f.Paths.Database).Options);
        Assert.Empty(await db.Secrets.ToArrayAsync());
        var retained = Assert.Single(await db.Commands.ToArrayAsync()); Assert.Equal(receipt.PayloadHash, retained.PayloadHash); Assert.Equal(receipt.ResultJson, retained.ResultJson); Assert.Equal(receipt.CommandId, retained.CommandId);
        Assert.Equal(events, await db.Audit.OrderBy(x => x.Sequence).Select(x => x.EventJson).ToArrayAsync());
        foreach (var key in keys) Assert.Equal(key.Value, File.ReadAllBytes(Path.Combine(f.Paths.Keys, key.Key!)));
    }

    [Theory] [InlineData(0)] [InlineData(16)] [InlineData(33)]
    public async Task InvalidProtectedFingerprintShapeIsRejectedUnchanged(int length)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var ciphertext = f.Store.Protection.CreateProtector("AccountHub.IntegrationSecret.v1", "internal.commandFingerprintKey").Protect(Convert.ToBase64String(new byte[length]));
        await f.Store.ReadAsync(async (db, ct) => { var row = await db.Secrets.SingleAsync(ct); row.Ciphertext = ciphertext; await db.SaveChangesAsync(ct); return true; });
        using var reopened = f.Reopen(); await Assert.ThrowsAsync<CryptographicException>(() => reopened.InitializeAsync());
        Assert.False(reopened.Ready); Assert.Equal(ciphertext, await f.Store.ReadAsync((db, ct) => db.Secrets.Select(x => x.Ciphertext).SingleAsync(ct)));
    }

    [Fact]
    public async Task InterruptedFirstProtectionBeforeFingerprintCommitMayResumeUsingItsExistingRing()
    {
        await using var f = new StoreFixture(); Directory.CreateDirectory(f.Paths.DataDirectory);
        var options = new DbContextOptionsBuilder<AccountHub.Core.Data.AccountHubDbContext>().UseSqlite("Pooling=False;Data Source=" + f.Paths.Database).Options;
        await using (var db = new AccountHub.Core.Data.AccountHubDbContext(options)) { await db.Database.MigrateAsync(); db.State.Add(new()); await db.SaveChangesAsync(); }
        Directory.CreateDirectory(f.Paths.Keys);
        var protector = DataProtectionProvider.Create(new DirectoryInfo(f.Paths.Keys), builder => builder.SetApplicationName("AccountHub")).CreateProtector("owned-first-init");
        var protectedValue = protector.Protect("synthetic-first-initialization");
        await f.InitializeAsync(); Assert.True(f.Store.Ready);
        Assert.Equal("synthetic-first-initialization", f.Store.Protection.CreateProtector("owned-first-init").Unprotect(protectedValue));
        Assert.Single(await f.Store.ReadAsync((db, ct) => db.Secrets.ToArrayAsync(ct)));
    }
}
