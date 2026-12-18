using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.PrivateSyncPlay;

// Own database only. Isolated assembly: never opens Jellyfin's database or persists parties/credentials.
public sealed class HubOutbox(string path)
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _workChanged = new(0, 1);
    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, DefaultTimeout = 1, Pooling = false }.ToString());
        try
        {
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(command.ExecuteScalar());
        if (version is not (0 or 1 or 2)) throw new InvalidDataException("Unsupported integration store version.");
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='events'";
        var hasEvents = Convert.ToInt32(command.ExecuteScalar()) == 1;
        if (version > 0 && !hasEvents)
            throw new InvalidDataException("Established integration events are missing; restore the original stopped storage. Do not recreate delivery history.");
        if (version == 0)
        {
            command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT GLOB 'sqlite_*'";
            if (Convert.ToInt32(command.ExecuteScalar()) != 0)
                throw new InvalidDataException("Unversioned integration storage is not a fresh store; preserve the original stopped database for reviewed recovery. Do not adopt or reset delivery history.");
        }
        else
        {
            command.CommandText = "PRAGMA table_info(events)";
            var columns = new HashSet<string>(StringComparer.Ordinal);
            using (var reader = command.ExecuteReader()) while (reader.Read()) columns.Add(reader.GetString(1));
            string[] required = ["id", "event_id", "kind", "payload", "created", "expires", "next_attempt", "attempts", "status", "lease", "terminal"];
            if (required.Any(column => !columns.Contains(column)) || (version == 2) != columns.Contains("last_error"))
                throw new InvalidDataException("Established integration storage has an incomplete or unrecognized shape; restore the original stopped database. Do not recreate delivery history.");
        }
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            """;
        command.ExecuteNonQuery();
        if (version == 2) return db;
        using var migration = db.BeginTransaction();command.Transaction = migration;
        if (version == 0)
        {
            command.CommandText = """
            CREATE TABLE IF NOT EXISTS events (
              id TEXT PRIMARY KEY, event_id TEXT NOT NULL, kind TEXT NOT NULL, payload TEXT NOT NULL,
              created INTEGER NOT NULL, expires INTEGER NOT NULL, next_attempt INTEGER NOT NULL,
              attempts INTEGER NOT NULL DEFAULT 0, status TEXT NOT NULL DEFAULT 'pending', lease INTEGER NOT NULL DEFAULT 0, terminal INTEGER NOT NULL DEFAULT 0, last_error TEXT NOT NULL DEFAULT '');
            """;
            command.ExecuteNonQuery();
        }
        command.CommandText = version == 1 ? "ALTER TABLE events ADD COLUMN last_error TEXT NOT NULL DEFAULT ''; PRAGMA user_version=2;" : "PRAGMA user_version=2;";
        command.ExecuteNonQuery();
        migration.Commit();return db;
        }
        catch { db.Dispose();throw; }
    }
    public void Enqueue(Guid eventId, string kind, string payload, DateTimeOffset now, TimeSpan freshness)
    {
        if (eventId==Guid.Empty || kind is not ("notification" or "audit") || payload is null || System.Text.Encoding.UTF8.GetByteCount(payload) > 60000) throw new InvalidDataException("Invalid event summary.");
        var bytes=System.Text.Encoding.UTF8.GetByteCount(payload);
        lock (_gate)
        {
            using var db = Open();using var tx = db.BeginTransaction(deferred: true);using var command = db.CreateCommand();command.Transaction = tx;
            command.CommandText="SELECT payload FROM events WHERE id=$id";command.Parameters.AddWithValue("$id",eventId+":"+kind);
            if(command.ExecuteScalar() is string original)
            {
                if(original!=payload)throw new InvalidDataException("Integration event identity conflicts with the saved payload.");
                tx.Commit();return; // Matching retries preserve the first snapshot, even at capacity.
            }
            command.CommandText = "SELECT COUNT(*), COALESCE(SUM(length(CAST(payload AS BLOB))),0) FROM events";
            using (var reader = command.ExecuteReader())
            { reader.Read();if (reader.GetInt64(0) >= 10000 || reader.GetInt64(1) > 32L * 1024 * 1024 - bytes) throw new IOException("Integration outbox is full."); }
            command.CommandText = "INSERT INTO events(id,event_id,kind,payload,created,expires,next_attempt) VALUES($id,$event,$kind,$payload,$now,$expires,$now)";
            command.Parameters.AddWithValue("$event", eventId.ToString());
            command.Parameters.AddWithValue("$kind", kind);command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());command.Parameters.AddWithValue("$expires", (now + freshness).ToUnixTimeSeconds());
            command.ExecuteNonQuery();tx.Commit();
            // A wakeup is only a hint. On restart, the deadlines come from disk.
            if (_workChanged.CurrentCount == 0) _workChanged.Release();
        }
    }

    public async Task WaitForWorkAsync(DateTimeOffset checkAt, TimeProvider clock, CancellationToken token)
    {
        DateTimeOffset next;
        lock (_gate)
        {
            _workChanged.Wait(0, token);
            using var db = Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT MIN(CASE status
                    WHEN 'pending' THEN MIN(expires, next_attempt)
                    WHEN 'delivering' THEN MIN(expires, MAX(lease, next_attempt))
                    ELSE CASE WHEN terminal > 0 THEN terminal + 2592001 END
                END) FROM events
                """;
            next = command.ExecuteScalar() is long seconds
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : checkAt;
        }
        var remaining = (next < checkAt ? next : checkAt) - clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero) return;
        using var deadline = new CancellationTokenSource(remaining, clock);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        try { await _workChanged.WaitAsync(stop.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { /* Persisted deadline or health check due. */ }
    }

    public HubPending[] Claim(DateTimeOffset now)
    {
        lock (_gate)
        {
            using var db = Open();using var command = db.CreateCommand();
            command.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());command.Parameters.AddWithValue("$prune", now.AddDays(-30).ToUnixTimeSeconds());
            command.CommandText = """
                SELECT 1 FROM events WHERE (terminal>0 AND terminal<$prune)
                    OR (status IN ('pending','delivering') AND expires<=$now)
                    OR (next_attempt<=$now AND (status='pending' OR (status='delivering' AND lease<=$now)))
                LIMIT 1
                """;
            if (command.ExecuteScalar() is null) return [];
            using var tx = db.BeginTransaction();command.Transaction = tx;
            command.CommandText = "DELETE FROM events WHERE terminal>0 AND terminal<$prune; UPDATE events SET status=CASE kind WHEN 'notification' THEN 'local_fallback' ELSE 'dead_letter' END,terminal=$now WHERE status IN ('pending','delivering') AND expires<=$now";
            command.ExecuteNonQuery();
            command.CommandText = "SELECT id,kind,payload,attempts,created FROM events WHERE next_attempt<=$now AND (status='pending' OR (status='delivering' AND lease<=$now)) ORDER BY created,id LIMIT 8";
            var rows = new List<HubPending>();
            using (var reader = command.ExecuteReader()) while (reader.Read()) rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(4)), now.AddSeconds(30).ToUnixTimeSeconds()));
            command.CommandText = "UPDATE events SET status='delivering',lease=$lease WHERE id=$id";
            command.Parameters.AddWithValue("$lease", now.AddSeconds(30).ToUnixTimeSeconds());var id = command.Parameters.Add("$id", SqliteType.Text);
            foreach (var row in rows) { id.Value = row.Id;command.ExecuteNonQuery(); }
            tx.Commit();return rows.ToArray();
        }
    }
    public bool Complete(HubPending row, string result, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var db = Open();using var command = db.CreateCommand();
            var attempts = row.Attempts + 1;
            var status = result is "accepted" or "duplicate" ? "delivered" : result == "rejected" && row.Kind == "audit" ? "dead_letter" : result is "rejected" or "local_fallback" ? "local_fallback"
                : row.Kind == "notification" && attempts >= 5 ? "local_fallback" : "pending";
            command.CommandText = "UPDATE events SET status=$status, attempts=$attempts, next_attempt=$next,lease=0,terminal=$terminal,last_error=$error WHERE id=$id AND status='delivering' AND lease=$lease AND lease>$now AND attempts=$previous";
            command.Parameters.AddWithValue("$lease", row.LeaseUntil);command.Parameters.AddWithValue("$now",now.ToUnixTimeSeconds());command.Parameters.AddWithValue("$previous",row.Attempts);
            command.Parameters.AddWithValue("$status", status);command.Parameters.AddWithValue("$attempts", attempts);command.Parameters.AddWithValue("$id", row.Id);
            command.Parameters.AddWithValue("$terminal", status == "pending" ? 0 : now.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$error", result is "accepted" or "duplicate" ? "" : result is "rejected" or "local_fallback" ? result : "unavailable");
            command.Parameters.AddWithValue("$next", now.AddSeconds(Math.Min(3600, 5 * Math.Pow(2, Math.Min(attempts, 10)))).ToUnixTimeSeconds());return command.ExecuteNonQuery() == 1;
        }
    }
    public Dictionary<string, long> Counts()
    {
        lock (_gate) { using var db = Open();using var cmd = db.CreateCommand();cmd.CommandText = "SELECT status,COUNT(*) FROM events GROUP BY status";using var r = cmd.ExecuteReader();var result = new Dictionary<string, long>();while (r.Read()) result[r.GetString(0)] = r.GetInt64(1);return result; }
    }
}
public sealed record HubPending(string Id, string Kind, string Payload, int Attempts, DateTimeOffset Created, long LeaseUntil);
