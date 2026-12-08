using AccountHub.Api;
using Xunit;

namespace AccountHub.Notifications.Tests;

public sealed class SecurityTests
{
    [Fact]
    public async Task Security_notification_ack_continues_while_core_audit_is_unavailable()
    {
        var f = new Fixture(); f.Host.FailAudit = true;
        var id = Guid.NewGuid(); var now = f.Clock.Now;
        var entry = new NotificationEvent(1, id, "jellyfin-security", "security.pairing_request", "info", "Device pairing requested", "Review the event.", [], true, now);
        var audit = new AuditEvent(1, id, "jellyfin-security", "security.pairing_request", "success", now);
        Assert.True(f.Store.Receipt(new string('a', 64), entry, audit, false));
        var worker = new DeliveryWorker(f.Store, f.Service, f.Host, f.Bot, new(f.Clock), f.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<DeliveryWorker>.Instance);
        await worker.ProcessReceiptAsync(Assert.Single(f.Store.PendingReceipts()), default);
        Assert.Single(f.Store.Inbox(f.Host.Bob, 0, 100, null, false));
        var retry = Assert.Single(f.Store.PendingReceipts()); Assert.Null(retry.Event); Assert.NotNull(retry.Audit);
        f.Host.FailAudit = false; await worker.ProcessReceiptAsync(retry, default);
        Assert.Empty(f.Store.PendingReceipts()); Assert.Single(f.Host.Audit);
    }
    [Fact]
    public void IngressLimiterBoundsKeysAndRequestsAndExpiresOldBuckets()
    {
        var clock = new Clock(); var limiter = new IngressLimiter(clock);
        for (var i = 0; i < 120; i++) Assert.True(limiter.Allow("global", 120));
        Assert.False(limiter.Allow("global", 120));
        for (var i = 0; i < 1023; i++) Assert.True(limiter.Allow("key" + i, 1));
        Assert.False(limiter.Allow("overflow", 1));
        clock.Now = clock.Now.AddMinutes(1);
        Assert.True(limiter.Allow("overflow", 1));
        Assert.True(limiter.Allow("global", 120));
    }
    [Theory]
    [InlineData("=CMD()")]
    [InlineData("  +CMD()")]
    [InlineData("@SUM(A1)")]
    [InlineData("\tformula")]
    public void CSV_formula_cells_are_escaped(string value) => Assert.StartsWith("\"'", AuditCsv.Cell(value));
}
