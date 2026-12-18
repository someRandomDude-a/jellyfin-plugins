using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DeletionQueue.Core;
using Microsoft.Data.Sqlite;

namespace DeletionQueue.Infrastructure;

public sealed partial class AuthenticatedStore
{
    private const string Records = "CREATE TABLE records (id TEXT PRIMARY KEY, value BLOB NOT NULL) WITHOUT ROWID";
    private bool indexed;
    private bool verifiedReceipts;
    private sealed record Index(long Sequence, string Digest, JournalEntry[] History,
        Dictionary<string, string> Groups, Dictionary<string, string> Receipts);

    private Dictionary<string,string> Group(SqliteConnection db, SqliteTransaction? tx, Index index, string group) =>
        index.Groups.TryGetValue(group, out var hash)
            ? Decode<Dictionary<string,string>>(group, Get(db, tx, group, MaximumCheckpointBytes), hash)
            : [];

    // Keep the existing sealed head during cutover. Either side of the SQLite
    // commit authenticates against it, including after a sudden shutdown.
    public void EnsureIndexed()
    {
        lock (sync)
        {
            if (indexed) return;
            _ = ReadAuthenticated();
            using var db = Open();
            using var tx = BeginWrite(db, false);
            var source = Load(db, tx);
            if (source.State.Schema != 4) throw new QueueException("InvalidSchemaTransition");
            using var create = db.CreateCommand();
            create.Transaction = tx;
            create.CommandText = Records;
            create.ExecuteNonQuery();
            var index = new Index(source.Sequence, source.Digest, source.History.ToArray(), [], []);
            WriteRows(db, tx, index, source.State, null);
            foreach (var group in source.Commands.GroupBy(Bucket))
                SaveBucket(db, tx, index, group.Key, group.ToArray());
            PutIndex(db, tx, index);
            create.CommandText = "DROP TABLE IF EXISTS checkpoint; DROP TABLE journal; PRAGMA user_version=2";
            create.ExecuteNonQuery();
            fault?.Invoke("IndexBeforeCommit");
            tx.Commit();
            indexed = true;
            fault?.Invoke("IndexCommitted");
            _ = ReadAuthenticated();
        }
    }

    private static string Bucket(Guid id) => "c" + SHA256.HashData(id.ToByteArray())[0].ToString("X2");
    private string Key(string name) => "r" + name.Split(':', 2)[0] + ":" +
        Convert.ToHexString(HMACSHA256.HashData(sealKey, Encoding.UTF8.GetBytes(name)));
    private byte[] Context(string id) => Encoding.UTF8.GetBytes($"dq/row/v2|{installation:D}|{id}");
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private byte[] Encrypt(string id, byte[] clear)
    {
        try
        {
            var value = new byte[28 + clear.Length];
            RandomNumberGenerator.Fill(value.AsSpan(0, 12));
            using var aes = new AesGcm(encryptionKey, 16);
            aes.Encrypt(value.AsSpan(0, 12), clear, value.AsSpan(28), value.AsSpan(12, 16), Context(id));
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private T Decode<T>(string id, byte[] value, string? expected = null, Dictionary<string, (string Hash, string Content)>? fingerprints = null)
    {
        if (value.Length < 28 || expected != null && Hash(value) != expected)
            throw new IntegrityException("Incorrect indexed record.");
        var clear = new byte[value.Length - 28];
        try
        {
            using var aes = new AesGcm(encryptionKey, 16);
            aes.Decrypt(value.AsSpan(0, 12), value.AsSpan(28), value.AsSpan(12, 16), clear, Context(id));
            fingerprints?.Add(id, (expected!, Hash(clear)));
            return JsonSerializer.Deserialize<T>(clear, Json) ?? throw new IntegrityException("Missing indexed data.");
        }
        catch (Exception error) { throw IntegrityException.At("IndexedRecord", error); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private static byte[] Get(SqliteConnection db, SqliteTransaction? tx, string id, int maximum = MaximumPayloadBytes + 28)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM records WHERE id=$id AND length(value) BETWEEN 28 AND $max";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$max", maximum);
        return cmd.ExecuteScalar() as byte[] ?? throw new IntegrityException("Missing or oversized indexed record.");
    }

    private static void Put(SqliteConnection db, SqliteTransaction tx, string id, byte[]? value)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = value is null ? "DELETE FROM records WHERE id=$id" :
            "INSERT INTO records VALUES($id,$value) ON CONFLICT(id) DO UPDATE SET value=excluded.value";
        cmd.Parameters.AddWithValue("$id", id);
        if (value != null) cmd.Parameters.AddWithValue("$value", value);
        if (cmd.ExecuteNonQuery() != 1) throw new IntegrityException("Indexed record update failed.");
    }

    private void PutIndex(SqliteConnection db, SqliteTransaction tx, Index index)
    {
        var value = Encrypt("head", JsonSerializer.SerializeToUtf8Bytes(index, Json));
        if (value.Length > MaximumCheckpointBytes) throw new QueueException("CheckpointCapacityReached");
        Put(db, tx, "head", value);
    }

    private Index ReadIndex()
    {
        using var db = Open(readOnly: true, allowBusy: true);
        return ReadIndex(db, null);
    }

    private Index ReadIndex(SqliteConnection db, SqliteTransaction? tx)
    {
        using var check = db.CreateCommand();
        check.Transaction = tx;
        check.CommandText = """
            SELECT (SELECT user_version FROM pragma_user_version)=2 AND count(*)=1
            AND sum(type='table' AND name='records' AND sql=$sql)=1 FROM sqlite_master
            """;
        check.Parameters.AddWithValue("$sql", Records);
        if (check.ExecuteScalar() is not 1L) throw new IntegrityException("Unexpected indexed queue schema.");
        var bytes = Get(db, tx, "head", MaximumCheckpointBytes);
        var index = Decode<Index>("head", bytes);
        var seal = JsonSerializer.Deserialize<Head>(ReadSmallFile(SealPath), Json);
        if (seal is null || index.Sequence != seal.Sequence || index.Digest != seal.Digest ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(seal.Mac), HeadMac(index.Sequence, index.Digest)))
            throw new IntegrityException("Indexed head mismatch.");
        return index;
    }

    public Preferences PreferencesFor(Guid user)
    {
        lock (sync)
        {
            if (!indexed) return Read().Preferences.GetValueOrDefault(user) ?? new();
            using var db = Open(readOnly: true, allowBusy: true);
            var index = ReadIndex(db, null);
            var key = Key($"preferences:{user:D}");
            return Group(db, null, index, "preferences").TryGetValue(key, out var hash)
                ? Decode<KeyValuePair<Guid, Preferences>>(key, Get(db, null, key), hash).Value : new();
        }
    }

    public ArrConnectionSettings Connection(ArrSource source) =>
        ReadSetting("arr", state => state.Arr).Get(source);
    public SeerrSettings Requester() => ReadSetting("seerr", state => state.Seerr);

    private T ReadSetting<T>(string name, Func<QueueState, T> legacy)
    {
        lock (sync)
        {
            if (!indexed) return legacy(Read());
            using var db = Open(readOnly: true, allowBusy: true);
            var index = ReadIndex(db, null);
            var id = Key(name);
            return Decode<T>(id, Get(db, null, id), Group(db, null, index, name)[id]);
        }
    }

    // Store the order of list entries in the authenticated index. SQL row
    // order must never change proposal ordering or delivery priority.
    private IEnumerable<(string Id, object Value)> Rows(QueueState s)
    {
        yield return ("arr", s.Arr);
        yield return ("seerr", s.Seerr);
        foreach (var pair in s.Preferences) yield return ($"preferences:{pair.Key:D}", pair);
        foreach (var item in s.Proposals) yield return ($"proposal:{item.Id:D}", item);
        foreach (var page in s.Activity.Chunk(32)) yield return ($"activity:{page[0].UserId:D}:{page[0].Key}", page);
        // Notices are consumed in order. Bound the cost of appending or marking
        // one read without a separate decryption and index entry per message.
        foreach (var page in s.Notices.Chunk(64)) yield return ($"notice:{page[0].Id:D}", page);
        foreach (var page in DeliveryPages(s.Outbox)) yield return ($"outbox:{page[0].EventId:D}", page);
        // Compare settings last so a heartbeat alone can stay in memory.
        yield return ("settings", s.WithoutIndexedCollections());
    }

    // Use stable event IDs as page boundaries so expiring the oldest receipt
    // doesn't shift every following page. Keep a hard bound even for skewed IDs.
    private static IEnumerable<List<IntegrationEvent>> DeliveryPages(List<IntegrationEvent> entries)
    {
        List<IntegrationEvent> page = [];
        foreach (var entry in entries)
        {
            page.Add(entry);
            if (page.Count < 64 && (entry.EventId.GetHashCode() & 31) != 0) continue;
            yield return page;
            page = [];
        }
        if (page.Count != 0) yield return page;
    }

    private sealed record IndexedSnapshot(Dictionary<string, Dictionary<string,string>> Groups,
        Dictionary<string, (string Hash, string Content)> Content);

    private bool WriteRows(SqliteConnection db, SqliteTransaction tx, Index index, QueueState state, IndexedSnapshot? snapshot,
        bool observation = false, DateTimeOffset? persistedHeartbeat = null)
    {
        var prior = snapshot?.Content;
        var changed = false;
        var removed = index.Groups.Keys.ToHashSet();
        foreach (var group in Rows(state).GroupBy(row => row.Id.Split(':', 2)[0]))
        {
            removed.Remove(group.Key);
            var hashes = new Dictionary<string,string>();
            foreach (var (name, item) in group)
            {
                var key = Key(name);
                if (observation && !changed && item is QueueState settings && removed.Count == 0 &&
                    settings.LastHeartbeat != persistedHeartbeat && prior!.TryGetValue(key, out var saved))
                {
                    settings.LastHeartbeat = persistedHeartbeat;
                    var candidate = JsonSerializer.SerializeToUtf8Bytes(settings, Json);
                    try
                    {
                        if (Hash(candidate) == saved.Content) return false;
                    }
                    finally { CryptographicOperations.ZeroMemory(candidate); }
                    settings.LastHeartbeat = state.LastHeartbeat;
                }
                var data = JsonSerializer.SerializeToUtf8Bytes(item, Json);
                if (prior != null && prior.Remove(key, out var old) && old.Content == Hash(data))
                {
                    CryptographicOperations.ZeroMemory(data);
                    hashes.Add(key, old.Hash);
                    continue;
                }
                var value = Encrypt(key, data);
                if (value.Length > MaximumPayloadBytes + 28) throw new QueueException("StateCapacityReached");
                Put(db, tx, key, value);
                hashes.Add(key, Hash(value));
            }
            if (snapshot != null && snapshot.Groups.TryGetValue(group.Key, out var previous) && previous.SequenceEqual(hashes))
                continue;
            changed = true;
            var page = Encrypt(group.Key, JsonSerializer.SerializeToUtf8Bytes(hashes, Json));
            Put(db, tx, group.Key, page);
            index.Groups[group.Key] = Hash(page);
        }
        if (prior != null)
        {
            foreach (var key in prior.Keys) Put(db, tx, key, null);
            foreach (var key in removed)
            {
                index.Groups.Remove(key);
                Put(db, tx, key, null);
            }
        }
        return changed || removed.Count != 0;
    }

    public QueueState ReadForEvaluation()
    {
        lock (sync)
        {
            if (!indexed) return Read();
            using var db = Open(readOnly: true, allowBusy: true);
            return Current(ReadIndexed(db, includeDelivery: false));
        }
    }

    // Only an idle, healthy collector can take this path. A proposal, a
    // coverage transition or a clock fault requires the normal evaluation.
    public bool TryIdleHeartbeat(DateTimeOffset at)
    {
        lock (sync)
        {
            if (!indexed) return false;
            using var reader = Open(readOnly: true, allowBusy: true);
            var index = ReadIndex(reader, null);
            if (index.Groups.ContainsKey("proposal")) return false;
            var id = Key("settings");
            var state = Decode<QueueState>(id, Get(reader, null, id), Group(reader, null, index, "settings")[id]);
            if (!state.CoverageHealthy || !state.ClockHealthy || state.CoverageProblem != "NativeHistoryVerificationRequired")
                return false;
            using var db = Open(allowBusy: true);
            using var reservation = BeginWrite(db, true);
            if (ReadIndex(db, reservation).Digest != index.Digest) return false;
            liveHeartbeat = (index.Digest, at);
            return true;
        }
    }

    private Loaded ReadIndexed(SqliteConnection db, bool includeDelivery = true, bool forUpdate = false)
    {
        var index = ReadIndex(db, null);
        var groups = index.Groups.Keys.Where(name => includeDelivery || name is not ("notice" or "outbox"))
            .ToDictionary(name => name, name => Group(db, null, index, name));
        var hashes = groups.Values.SelectMany(group => group).ToDictionary();
        var records = new Dictionary<string, byte[]>();
        var snapshot = forUpdate ? new IndexedSnapshot(groups, []) : null;
        using var cmd = db.CreateCommand();
        // Both halves use the primary key. Delivery records are between
        // rnotice: and routbox: in the fixed version-2 key namespace.
        cmd.CommandText = includeDelivery
            ? "SELECT id,length(value),value FROM records WHERE id>='r' AND id<'s'"
            : """
              SELECT id,length(value),value FROM records WHERE id>='r' AND id<'rn'
              UNION ALL SELECT id,length(value),value FROM records WHERE id>='rp' AND id<'s'
              """;
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var key = reader.GetString(0);
                if (!hashes.ContainsKey(key) || reader.GetInt64(1) > MaximumPayloadBytes + 28)
                    throw new IntegrityException("Unexpected indexed data.");
                records.Add(key, (byte[])reader[2]);
            }
        }
        if (records.Count != hashes.Count) throw new IntegrityException("Missing indexed data.");
        T ReadRow<T>(string key) => Decode<T>(key, records[key], hashes[key], snapshot?.Content);
        var state = ReadRow<QueueState>(Key("settings"));
        foreach (var key in hashes.Keys)
        {
            switch (key.Split(':', 2)[0])
            {
                case "rsettings": break;
                case "rarr": state.Arr = ReadRow<ArrSettings>(key); break;
                case "rseerr": state.Seerr = ReadRow<SeerrSettings>(key); break;
                case "rpreferences":
                    var pair = ReadRow<KeyValuePair<Guid, Preferences>>(key);
                    state.Preferences.Add(pair.Key, pair.Value);
                    break;
                case "rproposal": state.Proposals.Add(ReadRow<Proposal>(key)); break;
                case "ractivity": state.Activity.AddRange(ReadRow<Activity[]>(key)); break;
                case "rnotice": state.Notices.AddRange(ReadRow<Notice[]>(key)); break;
                case "routbox": state.Outbox.AddRange(ReadRow<IntegrationEvent[]>(key)); break;
                default: throw new IntegrityException("Unknown queue record.");
            }
        }
        if (!verifiedReceipts)
        {
            foreach (var key in index.Receipts.Keys) _ = ReadBucket(db, null, index, key);
            verifiedReceipts = true;
        }
        ValidateArrSettings(state);
        return new(state, index.Sequence, index.Digest, index.History.ToArray(), [], 0, 0, snapshot);
    }

    private Guid[] ReadBucket(SqliteConnection db, SqliteTransaction? tx, Index index, string key) =>
        index.Receipts.TryGetValue(key, out var hash)
            ? MemoryMarshal.Cast<byte, Guid>(Decode<byte[]>(key, Get(db, tx, key), hash).AsSpan()).ToArray() : [];

    private void SaveBucket(SqliteConnection db, SqliteTransaction tx, Index index, string key, Guid[] ids)
    {
        var bytes = MemoryMarshal.AsBytes(ids.AsSpan()).ToArray();
        var value = Encrypt(key, JsonSerializer.SerializeToUtf8Bytes(bytes));
        if (value.Length > MaximumPayloadBytes + 28) throw new QueueException("CheckpointCapacityReached");
        Put(db, tx, key, value);
        index.Receipts[key] = Hash(value);
    }

    private T CommitIndexed<T>(Loaded loaded, Guid id, string actor, string kind, Func<QueueState,T> update, bool observation)
    {
        using var db = Open(allowBusy: true);
        using var tx = BeginWrite(db, true);
        var original = ReadIndex(db, tx);
        if (original.Digest != loaded.Digest) throw new QueueException("RevisionChanged");
        var bucket = Bucket(id);
        var commands = observation ? [] : ReadBucket(db, tx, original, bucket);
        if (commands.Contains(id)) throw new QueueException("CommandReplay");
        var persistedHeartbeat = loaded.State.LastHeartbeat;
        var state = Current(loaded);
        var result = update(state);
        if (state.Schema != 4) throw new QueueException("InvalidSchemaTransition");
        ValidateArrSettings(state);
        var changed = WriteRows(db, tx, original, state, loaded.Snapshot!, observation, persistedHeartbeat);
        if (observation && !changed)
        {
            liveHeartbeat = state.LastHeartbeat is { } at ? (loaded.Digest, at) : null;
            return result;
        }
        using var limit = new PayloadLimit();
        JsonSerializer.Serialize(limit, state, Json);
        var next = checked(original.Sequence + 1);
        var digest = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var entry = new JournalEntry(next, id, actor, kind, DateTimeOffset.UtcNow);
        var index = new Index(next, digest, original.History.Append(entry).TakeLast(200).ToArray(), original.Groups, original.Receipts);
        if (!observation) SaveBucket(db, tx, index, bucket, [.. commands, id]);
        PutIndex(db, tx, index);
        tx.Commit();
        fault?.Invoke("AppendCommitted");
        try { SaveHead(next, digest); }
        catch (Exception error) { throw IntegrityException.At("Seal", error); }
        liveHeartbeat = null;
        return result;
    }

    // Enforce the published aggregate budget without allocating a second
    // plaintext copy of every proposal, secret and delivery in one buffer.
    private sealed class PayloadLimit : System.IO.Stream
    {
        private int remaining = MaximumPayloadBytes;
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > remaining) throw new QueueException("StateCapacityReached");
            remaining -= buffer.Length;
        }
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override bool CanRead => false;
        public override long Length => MaximumPayloadBytes - remaining;
        public override long Position { get => Length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
