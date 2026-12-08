using System.Globalization;
using System.Text;
using AccountHub.Api.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core;

public sealed record AuditExportPage(string Format, string Content, int RowCount, int ContentBytes, bool HasMore, long? NextBefore);

public sealed partial class HubStore
{
    public const int ExportByteLimit = 1024 * 1024;
    public const int ExportRowLimit = 10000;
    private readonly SemaphoreSlim _exportGate = new(1, 1);

    public static void ValidateExport(string? format, long? before = null)
    {
        if (format is not ("json" or "csv") || before is <= 0)
            throw new HubException("invalid_request", "Use csv or json and a positive continuation sequence");
    }

    // One bounded export per store, with no waiting export queue. A cursor is an
    // exclusive sequence boundary, never an authorization or a claim of completeness.
    public async Task<AuditExportPage> ExportAuditAsync(string format, long? before = null, Guid? actor = null, CancellationToken ct = default)
    {
        ValidateExport(format, before);
        if (actor == Guid.Empty) throw new HubException("invalid_request", "Export actor is required");
        if (!await _exportGate.WaitAsync(0, ct)) throw new HubException("audit_export_busy", "Another audit export is running", true);
        try
        {
            if (actor is Guid userId)
                await AppendAuditAsync(new AuditEvent { EventId = Guid.NewGuid(), Source = "account-hub", EventType = "audit.exported", ActorUserId = userId, OccurredAt = clock.GetUtcNow() }, ct);
            return await ReadAsync(async (db, token) =>
            {
                var text = new StringBuilder(format == "json" ? "[" : "sequence,event,hash\r\n");
                var bytes = Encoding.UTF8.GetByteCount(text.ToString()) + (format == "json" ? 1 : 0);
                var count = 0; long? last = null; var more = false;
                var query = db.Audit.AsNoTracking().Where(row => !before.HasValue || row.Sequence < before.Value).OrderByDescending(row => row.Sequence).Take(ExportRowLimit + 1)
                    .Select(row => new { row.Sequence, EventJson = row.EventJson.Substring(0, Wire.MaxEventBytes + 1), EntryHash = row.EntryHash.Substring(0, 65) });
                await foreach (var row in query.AsAsyncEnumerable().WithCancellation(token))
                {
                    token.ThrowIfCancellationRequested();
                    // Avoid amplifying unexpected oversized persisted input during formatting.
                    if (row.EventJson.Length > Wire.MaxEventBytes || row.EntryHash.Length != 64) throw new HubException("audit_export_unavailable", "Audit row exceeds supported export bounds");
                    var line = format == "json" ? (count == 0 ? "" : ",") + row.EventJson
                        : row.Sequence.ToString(CultureInfo.InvariantCulture) + "," + CsvCell(row.EventJson) + "," + CsvCell(row.EntryHash) + "\r\n";
                    var size = Encoding.UTF8.GetByteCount(line);
                    if (count == ExportRowLimit || bytes + size > ExportByteLimit)
                    {
                        if (count == 0) throw new HubException("audit_export_unavailable", "Audit row exceeds supported export bounds");
                        more = true; break;
                    }
                    text.Append(line); bytes += size; count++; last = row.Sequence;
                }
                token.ThrowIfCancellationRequested();
                if (format == "json") text.Append(']');
                return new AuditExportPage(format, text.ToString(), count, bytes, more, more ? last : null);
            }, ct);
        }
        finally { _exportGate.Release(); }
    }

    private static string CsvCell(string value)
    {
        var significant = value.TrimStart();
        if (value.Length > 0 && (value[0] is '\t' or '\r' or '\n' || significant.Length > 0 && significant[0] is '=' or '+' or '-' or '@')) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
