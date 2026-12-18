using System.Globalization;
using System.Text.Json;
using AccountHub.Api.Contracts;
using AccountHub.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core;

public sealed record AuditAcceptance(string Status, Guid AuditId);
public sealed record ChainVerification(bool Valid, long? FirstMismatch, long CheckpointSequence, long HeadSequence);

public static class AuditLedger
{
    public const int MaximumDays = 90;
    internal const long MaximumBytes = 16 * 1024 * 1024;
    // Charge an allowance for hashes, IDs, the receipt and index entries.
    // SQLite also has shared pages, free space and a transient write-ahead log.
    private static long Cost(AuditRow row) => 768L + System.Text.Encoding.UTF8.GetByteCount(row.EventJson);
    public const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";

    // Caller holds the store's transaction/write lock. Audit and mutation commit together.
    internal static async Task<AuditAcceptance> AppendAsync(AccountHubDbContext db, AuditEvent value,
        TimeProvider clock, CancellationToken ct, string? intakeHash = null)
    {
        EventValidation.Audit(value);
        var json = CanonicalJson.Serialize(value);
        var hash = intakeHash ?? CanonicalJson.Hash(json);
        var receipt = await db.Receipts.FindAsync([value.Source, value.EventId], ct);
        if (receipt is not null)
        {
            if (receipt.PayloadHash != hash) throw new HubException("rejected", "Event ID conflicts with its accepted payload");
            return new("duplicate", receipt.AuditId);
        }

        var state = await db.State.SingleAsync(ct);
        var row = new AuditRow
        {
            Id = Guid.NewGuid(), Sequence = state.HeadSequence + 1, EventJson = json,
            PreviousHash = state.HeadHash, RecordedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds()
        };
        row.EntryHash = EntryHash(row);
        db.Audit.Add(row);
        db.AuditBytes += Cost(row);
        state.HeadSequence = row.Sequence;
        state.HeadHash = row.EntryHash;
        db.Receipts.Add(new EventReceipt
        {
            Source = value.Source, EventId = value.EventId, PayloadHash = hash, AuditId = row.Id,
            AcceptedAtUnixMs = row.RecordedAtUnixMs
        });
        return new("accepted", row.Id);
    }

    internal static async Task<ChainVerification> VerifyAsync(AccountHubDbContext db, CancellationToken ct)
    {
        var state = await db.State.AsNoTracking().SingleAsync(ct);
        var sequence = state.CheckpointSequence;
        var hash = state.CheckpointHash;
        long bytes = 0;
        if (sequence < 0 || sequence > state.HeadSequence || (sequence == 0 && hash != Genesis))
            return new(false, sequence, state.CheckpointSequence, state.HeadSequence);
        await foreach (var row in db.Audit.AsNoTracking().OrderBy(x => x.Sequence).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (row.Sequence != sequence + 1 || row.PreviousHash != hash || row.EntryHash != EntryHash(row))
                return new(false, row.Sequence, state.CheckpointSequence, state.HeadSequence);
            sequence = row.Sequence;
            hash = row.EntryHash;
            bytes += Cost(row);
        }
        db.AuditBytes = bytes;
        return new(sequence == state.HeadSequence && hash == state.HeadHash,
            sequence == state.HeadSequence && hash == state.HeadHash ? null : sequence + 1,
            state.CheckpointSequence, state.HeadSequence);
    }

    internal static async Task<int> PruneAsync(AccountHubDbContext db, TimeProvider clock, Guid actor, CancellationToken ct,
        bool alreadyVerified = false, long budget = MaximumBytes)
    {
        if (!alreadyVerified && !(await VerifyAsync(db, ct)).Valid)
            throw new HubException("unavailable", "Audit integrity check failed");
        var state = await db.State.SingleAsync(ct);
        var cutoff = clock.GetUtcNow().AddDays(-Math.Min(MaximumDays, state.AuditRetentionDays)).ToUnixTimeMilliseconds();
        // Leave headroom on overflow so the next append doesn't immediately
        // need another chain verification and trim.
        var target = db.AuditBytes > budget ? budget * 7 / 8 : budget;
        // Remove only a contiguous prefix, using host receipt time (not producer-controlled time).
        AuditRow? anchor = null;
        await foreach (var row in db.Audit.AsNoTracking().OrderBy(x => x.Sequence).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (row.RecordedAtUnixMs >= cutoff && db.AuditBytes <= target) break;
            db.AuditBytes -= Cost(row);
            anchor = row;
        }
        if (anchor is null)
        {
            if (alreadyVerified && state.CheckpointSequence > 0) await TrimReceiptsAsync(db, ct);
            return 0;
        }
        var boundary = anchor.Sequence;
        var removed = await db.Audit.Where(x => x.Sequence <= boundary).ExecuteDeleteAsync(ct);
        state.CheckpointSequence = anchor.Sequence;
        state.CheckpointHash = anchor.EntryHash;
        await TrimReceiptsAsync(db, ct);
        // Scheduled pruning has no native actor. It must not create an
        // invalid empty actor or keep a self-renewing history on an idle host.
        if (actor != Guid.Empty) await AppendAsync(db, new AuditEvent
        {
            EventId = Guid.NewGuid(), Source = "account-hub", EventType = "audit.pruned", ActorUserId = actor,
            OccurredAt = clock.GetUtcNow(), Metadata = JsonSerializer.SerializeToElement(new
            { removedCount = removed, checkpointSequence = boundary })
        }, clock, ct);
        return removed;
    }

    // Keep all live audit identities plus a bounded duplicate window after
    // pruning. These receipts never authorize a command or external effect.
    private static Task<int> TrimReceiptsAsync(AccountHubDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("""
            DELETE FROM event_receipts WHERE rowid IN (
                SELECT r.rowid FROM event_receipts r
                WHERE NOT EXISTS (SELECT 1 FROM audit_events a WHERE a.Id=r.AuditId)
                ORDER BY r.rowid DESC LIMIT -1 OFFSET 1024
            )
            """, ct);

    private static string EntryHash(AuditRow row) => CanonicalJson.Hash(string.Join('\n',
        row.Sequence.ToString(CultureInfo.InvariantCulture), row.Id.ToString("D"),
        row.RecordedAtUnixMs.ToString(CultureInfo.InvariantCulture), row.PreviousHash, row.EventJson));
}
