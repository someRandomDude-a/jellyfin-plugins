using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccountHub.Api;
using AccountHub.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.Notifications;

public sealed record LocalAuditPage(AuditEvent[] Items, long Before, long? NextBefore, bool HasMore, string Scope = "notifications-local");

/// <summary>Bounded, read-only access to the existing protected local ledger. Never queries Hub storage.</summary>
public sealed class LocalAuditReader(Storage storage)
{
    public async Task<LocalAuditPage> ReadAsync(long before, int limit, CancellationToken ct)
    {
        if (before < 0 || limit is < 1 or > 100) throw new NotificationException("invalid_request", "Invalid audit page");
        var file = Path.Combine(storage.DirectoryPath, "audit.db");
        if (!File.Exists(file)) return new([], before, null, false);
        var keys = Path.Combine(storage.DirectoryPath, "keys");
        if (!File.Exists(Path.Combine(storage.DirectoryPath, "notifications.db")) || !Directory.Exists(keys) || !Directory.EnumerateFiles(keys, "key-*.xml").Any())
            throw new InvalidDataException("Restore original Notifications storage and keys");
        // Existing installations must retain their database and original keys. Read-only mode cannot recreate audit.db.
        var protection = storage.Protection().CreateProtector("Notifications.Audit.1");
        await using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 5 }.ToString());
        await db.OpenAsync(ct);
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) != 0) throw new InvalidDataException("Unsupported local audit schema; use a compatible plugin");
        // The shipped local ledger is unversioned (SQLite user_version 0). No DDL or format upgrade occurs here.
        command.CommandText = "SELECT rowid,id,hash,CASE WHEN length(payload)<=65536 THEN payload ELSE NULL END FROM notification_audit WHERE ($before=0 OR rowid<$before) ORDER BY rowid DESC LIMIT $limit";
        command.Parameters.AddWithValue("$before", before); command.Parameters.AddWithValue("$limit", limit + 1);
        using var rows = await command.ExecuteReaderAsync(ct);
        var items = new List<AuditEvent>(); long last = 0; var bytes = 0;
        while (await rows.ReadAsync(ct))
        {
            if (items.Count == limit) return new(items.ToArray(), before, last, true);
            if (rows.IsDBNull(3)) throw new InvalidDataException("Local audit record exceeds supported bounds");
            var json = protection.Unprotect(rows.GetString(3));
            bytes += Encoding.UTF8.GetByteCount(json);
            if (bytes > 1024 * 1024) throw new InvalidDataException("Audit page exceeds supported bounds; request a smaller page");
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
            if (!string.Equals(hash, rows.GetString(2), StringComparison.Ordinal)) throw new InvalidDataException("Local audit integrity failure; restore original storage and keys");
            var entry = JsonSerializer.Deserialize<AuditEvent>(json, Contract.Json);
            if (entry is null || entry.SchemaVersion != 1 || entry.EventId == Guid.Empty || !Guid.TryParse(rows.GetString(1), out var id) || id != entry.EventId)
                throw new InvalidDataException("Unsupported or invalid local audit record");
            items.Add(entry); last = rows.GetInt64(0);
        }
        return new(items.ToArray(), before, null, false);
    }

    public static string Export(LocalAuditPage page, string format)
    {
        if (format == "json") return Contract.Serialize(page);
        if (format != "csv") throw new NotificationException("invalid_request", "Choose JSON or CSV");
        var output = new StringBuilder("eventId,occurredAt,source,eventType,outcome,actorUserId,subjectType,subjectId,correlationId,metadata\r\n");
        foreach (var entry in page.Items)
            output.AppendJoin(',', new[] { entry.EventId.ToString("D"), entry.OccurredAt.ToString("O"), entry.Source, entry.EventType, entry.Outcome,
                entry.ActorUserId?.ToString("D") ?? "", entry.SubjectType ?? "", entry.SubjectId ?? "", entry.CorrelationId?.ToString("D") ?? "", entry.Metadata?.GetRawText() ?? "" }.Select(AuditCsv.Cell)).Append("\r\n");
        return output.ToString();
    }
}
