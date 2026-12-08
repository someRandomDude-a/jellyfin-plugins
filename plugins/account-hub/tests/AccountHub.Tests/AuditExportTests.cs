using System.Text;
using System.Text.Json;
using AccountHub.Api.Contracts;
using AccountHub.Core;
using AccountHub.Core.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AccountHub.Tests;

public sealed class AuditExportTests
{
    private static Task Seed(StoreFixture f, int count, int eventSize = 20) => f.Store.ReadAsync(async (db, ct) =>
    {
        for (var i = 1; i <= count; i++)
        {
            var prefix = "{\"sequence\":" + i + ",\"text\":\"";
            db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), Sequence = i,
                EventJson = prefix + new string('x', Math.Max(0, eventSize - prefix.Length - 2)) + "\"}", EntryHash = new string('a', 64), PreviousHash = AuditLedger.Genesis });
        }
        await db.SaveChangesAsync(ct); return true;
    });

    [Theory]
    [InlineData("json")]
    [InlineData("csv")]
    public async Task MaximumSizeRowsStayWithinByteBudgetAndContinueWithoutDuplicates(string format)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        await Seed(f, 40, Wire.MaxEventBytes);
        var seen = new List<long>(); long? before = null; var pages = 0;
        do
        {
            var page = await f.Store.ExportAuditAsync(format, before);
            Assert.InRange(page.ContentBytes, 1, HubStore.ExportByteLimit);
            Assert.Equal(Encoding.UTF8.GetByteCount(page.Content), page.ContentBytes);
            Assert.InRange(page.RowCount, 1, HubStore.ExportRowLimit);
            if (format == "json")
            {
                using var document = JsonDocument.Parse(page.Content);
                Assert.Equal(page.RowCount, document.RootElement.GetArrayLength());
                seen.AddRange(document.RootElement.EnumerateArray().Select(row => row.GetProperty("sequence").GetInt64()));
            }
            else
            {
                Assert.StartsWith("sequence,event,hash\r\n", page.Content);
                seen.AddRange(page.Content.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line=>long.Parse(line.Split(',')[0])));
            }
            var first = before.HasValue ? before.Value - 1 : 40;
            Assert.Equal(page.HasMore, page.NextBefore.HasValue);
            if (page.HasMore) Assert.Equal(first - page.RowCount + 1, page.NextBefore);
            before = page.NextBefore; pages++;
        } while (before.HasValue);
        Assert.True(pages > 1); Assert.Equal(Enumerable.Range(1, 40).Reverse().Select(x => (long)x), seen);
    }

    [Fact]
    public async Task RowBoundaryAndNewerConcurrentRowsDoNotShiftContinuation()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); await Seed(f, HubStore.ExportRowLimit + 1);
        var first = await f.Store.ExportAuditAsync("json");
        Assert.Equal(HubStore.ExportRowLimit, first.RowCount); Assert.True(first.HasMore); Assert.Equal(2L, first.NextBefore);
        await f.Store.ReadAsync(async (db, ct) => { db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), Sequence = 10002, EventJson = "{}", EntryHash = new string('b',64) }); await db.SaveChangesAsync(ct); return true; });
        var last = await f.Store.ExportAuditAsync("json", first.NextBefore);
        Assert.Equal(1, last.RowCount); Assert.False(last.HasMore); Assert.Null(last.NextBefore);
        var empty = await f.Store.ExportAuditAsync("json", 1); Assert.Equal("[]", empty.Content); Assert.Equal(0, empty.RowCount);
    }

    [Theory]
    [InlineData("xml", null)]
    [InlineData("json", 0L)]
    [InlineData("csv", -1L)]
    public async Task InvalidFormatOrCursorDoesNotReadOrAppendAudit(string format, long? before)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = f.Store.ReadAsync(async (_, _) => { entered.SetResult(); await release.Task; return true; }); await entered.Task;
        try
        {
            var invalid = f.Store.ExportAuditAsync(format, before, Guid.NewGuid());
            Assert.True(invalid.IsCompleted); Assert.Equal("invalid_request", (await Assert.ThrowsAsync<HubException>(() => invalid)).Code);
        }
        finally { release.SetResult(); await hold; }
        Assert.Equal(0, await f.Store.ReadAsync((db, ct) => db.Audit.CountAsync(ct)));
    }

    [Fact]
    public async Task BusyExportFailsWithoutQueueingAndCancellationReleasesItsLease()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = f.Store.ReadAsync(async (_, _) => { await release.Task; return true; });
        using var cancelled = new CancellationTokenSource();
        var pending = f.Store.ExportAuditAsync("json", ct: cancelled.Token);
        try
        {
            var second = f.Store.ExportAuditAsync("csv"); Assert.True(second.IsCompleted);
            Assert.Equal("audit_export_busy", (await Assert.ThrowsAsync<HubException>(() => second)).Code);
            cancelled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally { release.SetResult(); await hold; }
        Assert.Equal("[]", (await f.Store.ExportAuditAsync("json")).Content);
    }

    [Fact]
    public async Task AuthorizedExportIsAuditedAndCsvQuotesHostileTextWithoutChangingRows()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var actor = Guid.NewGuid();
        await f.Store.AppendAuditAsync(new AuditEvent { EventId=Guid.NewGuid(), Source="account-hub", EventType="test.export", ActorUserId=actor, OccurredAt=f.Clock.Now, Metadata=JsonSerializer.SerializeToElement(new {summary="=1+1,\"quoted\"\r\nsecond line"}) });
        var csv = await f.Store.ExportAuditAsync("csv", actor:actor);
        Assert.Equal(2, csv.RowCount); Assert.Contains("\"\"eventType\"\":\"\"audit.exported\"\"", csv.Content);
        Assert.Contains("\\r\\nsecond line", csv.Content); Assert.True((await f.Store.VerifyAuditAsync()).Valid);
        var json = await f.Store.ExportAuditAsync("json");
        using var document = JsonDocument.Parse(json.Content); Assert.Equal(2, document.RootElement.GetArrayLength());
        Assert.Equal("audit.exported", document.RootElement[0].GetProperty("eventType").GetString());
    }

    [Fact]
    public async Task UnexpectedOversizedPersistedRowIsRejectedWithoutRewritingIt()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); await Seed(f, 1, Wire.MaxEventBytes + 1);
        Assert.Equal("audit_export_unavailable", (await Assert.ThrowsAsync<HubException>(() => f.Store.ExportAuditAsync("csv"))).Code);
        Assert.Equal(Wire.MaxEventBytes + 1, await f.Store.ReadAsync((db, ct) => db.Audit.Select(x=>x.EventJson.Length).SingleAsync(ct)));
    }
}
