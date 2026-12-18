using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeletionQueue.Core;
using Microsoft.Data.Sqlite;

namespace DeletionQueue.Infrastructure;

public sealed class IntegrityException(string message) : Exception(message)
{
    public string? Stage { get; private init; }
    public string? FailureType { get; private init; }
    public int? SqliteCode { get; private init; }

    internal static IntegrityException At(string stage, Exception cause) =>
        new(cause is IntegrityException ? cause.Message : "Queue storage could not be verified; original state preserved.")
        {
            Stage = stage,
            FailureType = cause.GetType().Name,
            SqliteCode = (cause as SqliteException)?.SqliteExtendedErrorCode
        };
}

/// <summary>
/// Published journals migrate to authenticated, independently encrypted SQLite records.
/// The local head seal detects suffix omission, but is deliberately not advertised as independent rollback protection.
/// </summary>
public sealed partial class AuthenticatedStore : IStateStore, IDisposable
{
    private readonly object sync = new();
    private readonly string directory;
    private readonly FileStream instanceLock;
    private readonly byte[] encryptionKey;
    private readonly byte[] sealKey;
    private readonly Guid installation;
    private readonly string database;
    private readonly Action<string>? fault;
    private readonly TimeProvider clock;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private const int MaximumPayloadBytes = 4 * 1024 * 1024;
    private const long MaximumJournalBytes = 256L * 1024 * 1024;
    private const int MaximumCheckpointBytes = 64 * 1024 * 1024;
    private const long RotationBytes = 8 * 1024 * 1024;
    private const int RotationRecords = 128;
    private const string JournalSchema = "CREATE TABLE journal (seq INTEGER PRIMARY KEY, command TEXT NOT NULL UNIQUE, previous TEXT NOT NULL, nonce BLOB NOT NULL, tag BLOB NOT NULL, ciphertext BLOB NOT NULL)";
    private const string CheckpointSchema = "CREATE TABLE checkpoint (seq INTEGER PRIMARY KEY, digest TEXT NOT NULL, nonce BLOB NOT NULL, tag BLOB NOT NULL, ciphertext BLOB NOT NULL)";

    private sealed record KeyMaterial(Guid Installation, string Key);
    private sealed record Event(Guid Command, string Actor, string Kind, DateTimeOffset At, QueueState? State,
        bool HeartbeatOnly = false, DateTimeOffset? Heartbeat = null);
    private sealed record Checkpoint(QueueState State, JournalEntry[] History, Guid[] Commands);
    private sealed record Loaded(QueueState State, long Sequence, string Digest, IReadOnlyList<JournalEntry> History,
        HashSet<Guid> Commands, long Bytes, int Records, IndexedSnapshot? Snapshot = null);
    private sealed record Head(long Sequence, string Digest, string Mac);

    public AuthenticatedStore(string directory) : this(directory, null) { }

    internal AuthenticatedStore(string directory, Action<string>? fault, TimeProvider? clock = null)
    {
        this.fault = fault;
        this.clock = clock ?? TimeProvider.System;
        this.directory = directory;
        Directory.CreateDirectory(directory);
        RejectLink(directory);
        instanceLock = new FileStream(Path.Combine(directory, "writer.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        try
        {
            database = Path.Combine(directory, "queue.sqlite3");
            var keyPath = Path.Combine(directory, "keys.json");
            var marker = Path.Combine(directory, "initialized");
            var fresh = !File.Exists(marker);
            if (fresh)
            {
                if (Directory.EnumerateFileSystemEntries(directory).Any(p => Path.GetFileName(p) != "writer.lock"))
                    throw new IntegrityException("Unrecognized existing state; initialization refused.");
                DurableCreate(marker, Encoding.UTF8.GetBytes("DeletionQueue schema 1\n"));
                DurableCreate(keyPath, JsonSerializer.SerializeToUtf8Bytes(new KeyMaterial(Guid.NewGuid(),
                    Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            if (!File.Exists(keyPath)) throw new IntegrityException("Key missing; never regenerate keys for existing state.");
            var material = JsonSerializer.Deserialize<KeyMaterial>(ReadSmallFile(keyPath), Json)
                ?? throw new IntegrityException("Invalid key material.");
            installation = material.Installation;
            var master = Convert.FromBase64String(material.Key);
            if (master.Length != 32 || installation == Guid.Empty) throw new IntegrityException("Invalid key material.");
            encryptionKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: "dq/encryption/v1"u8.ToArray());
            sealKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: "dq/head/v1"u8.ToArray());
            CryptographicOperations.ZeroMemory(master);
            if (!File.Exists(database))
            {
                if (!fresh) throw new IntegrityException("Partial existing initialization; automatic recovery refused.");
                if (File.Exists(SealPath) || new FileInfo(marker).Length != "DeletionQueue schema 1\n"u8.Length)
                    throw new IntegrityException("Database missing from an existing installation.");
                // A key-only partial initialization is not recoverable automatically.
                // A fresh marker and key created in THIS constructor are required below.
                if (File.Exists(Path.Combine(directory, "database-created")))
                    throw new IntegrityException("Database missing from an existing installation.");
                DurableCreate(Path.Combine(directory, "database-created"), "1"u8.ToArray());
                using var connection = Open(create: true);
                using var schema = connection.CreateCommand();
                schema.CommandText = JournalSchema + "; PRAGMA user_version=1;";
                schema.ExecuteNonQuery();
                WriteInitialHead();
                Write(Guid.NewGuid(), "installation", "Initialized", _ => true);
            }
            using (var probe = Open(readOnly: true, allowBusy: true))
            using (var version = probe.CreateCommand())
            {
                version.CommandText = "PRAGMA user_version";
                indexed = (long)version.ExecuteScalar()! == 2;
            }
            try { _ = ReadAuthenticated(); }
            catch (QueueException error) when (error.Code == "QueueBusy")
            {
                // A cold or briefly busy store can miss its first replay budget.
                // Retry authentication once, with the same limits and no intervening write.
                _ = ReadAuthenticated();
            }
        }
        catch
        {
            instanceLock.Dispose();
            throw;
        }
    }

    private string SealPath => Path.Combine(directory, "head.seal");
    // Liveness belongs to this collector instance and this authenticated head.
    // A restart must establish fresh coverage before evaluating removals.
    private (string Digest, DateTimeOffset At)? liveHeartbeat;

    private QueueState Current(Loaded loaded)
    {
        if (liveHeartbeat is { } heartbeat && heartbeat.Digest == loaded.Digest)
            loaded.State.LastHeartbeat = heartbeat.At;
        return loaded.State;
    }

    public QueueState Read()
    {
        lock (sync) { return Current(ReadAuthenticated()); }
    }

    public IReadOnlyList<JournalEntry> History()
    {
        lock (sync) { return indexed ? ReadIndex().History.ToArray() : ReadAuthenticated().History; }
    }

    private Loaded ReadAuthenticated(bool forUpdate = false)
    {
        using var connection = Open(readOnly: true, allowBusy: true);
        if (indexed) return ReadIndexed(connection, forUpdate: forUpdate);
        return Load(connection, allowBusy: true);
    }

    public T Write<T>(Guid commandId, string actor, string kind, Func<QueueState, T> command)
        => Commit(commandId, actor, kind, command, false);

    // Only internal observations with no caller-supplied command or external
    // effect may skip a commit. Never discard a user command's replay receipt.
    public T Observe<T>(string actor, string kind, Func<QueueState, T> command)
        => Commit(Guid.NewGuid(), actor, kind, command, true);

    private T Commit<T>(Guid commandId, string actor, string kind, Func<QueueState, T> command, bool observation)
    {
        if (commandId == Guid.Empty) throw new QueueException("CommandIdRequired");
        lock (sync)
        {
            // Authenticate with a read-only connection before opening any existing database for writes.
            var verified = ReadAuthenticated(forUpdate: true);
            if (indexed)
                return CommitIndexed(verified, commandId, actor, kind, command, observation);
            if (observation)
            {
                var state = Current(verified);
                using var prior = Snapshot(state);
                var heartbeat = state.LastHeartbeat;
                var observed = command(state);
                using var after = Snapshot(state);
                var changes = Difference(prior, after);
                if (changes.Count == 0)
                {
                    if (heartbeat != state.LastHeartbeat && state.LastHeartbeat is { } at)
                    {
                        // Retain the coverage writer-availability check. A blocked
                        // writer is a collection gap even when no row is appended.
                        using var probe = Open(allowBusy: true);
                        using var reservation = BeginWrite(probe, allowBusy: true);
                        liveHeartbeat = (verified.Digest, at);
                    }
                    return observed;
                }
                using var writer = Open(allowBusy: true);
                using var tx = BeginWrite(writer, allowBusy: true);
                var current = Load(writer, tx, allowBusy: true);
                if (current.Digest != verified.Digest || current.Commands.Contains(commandId))
                    throw new QueueException("RevisionChanged");
                Append(writer, tx, verified, commandId, actor, kind, current.State.Schema, changes);
                return observed;
            }
            using var connection = Open(allowBusy: true);
            using var transaction = BeginWrite(connection, allowBusy: true);
            var loaded = Load(connection, transaction, allowBusy: true);
            Current(loaded);
            if (loaded.Commands.Contains(commandId)) throw new QueueException("CommandReplay");
            using var before = Snapshot(loaded.State);
            var previousSchema = loaded.State.Schema;
            var result = command(loaded.State);
            using var updated = Snapshot(loaded.State);
            Append(connection, transaction, loaded, commandId, actor, kind, previousSchema, Difference(before, updated));
            return result;
        }
    }

    private void Append(SqliteConnection connection, SqliteTransaction transaction, Loaded loaded,
        Guid commandId, string actor, string kind, int previousSchema, Dictionary<string, JsonElement> changes)
    {
            ValidateArrSettings(loaded.State);
            if (loaded.State.Schema is not (1 or 2 or 3 or 4) || loaded.State.Schema < previousSchema || loaded.State.Schema > previousSchema + 1)
                throw new QueueException("InvalidSchemaTransition");
            var next = loaded.Sequence + 1;
            var nonce = RandomNumberGenerator.GetBytes(12);
            var heartbeatOnly = changes.Count == 0;
            var record = new Event(commandId, actor, kind, DateTimeOffset.UtcNow,
                heartbeatOnly ? null : loaded.State, heartbeatOnly, loaded.State.LastHeartbeat);
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(record, Json);
            if (plaintext.Length > MaximumPayloadBytes)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                throw new QueueException("StateCapacityReached");
            }
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[16];
            try
            {
                using var aes = new AesGcm(encryptionKey, 16);
                aes.Encrypt(nonce, plaintext, ciphertext, tag, Aad(next, commandId, loaded.Digest));
            }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO journal VALUES ($seq,$command,$previous,$nonce,$tag,$ciphertext)";
            insert.Parameters.AddWithValue("$seq", next);
            insert.Parameters.AddWithValue("$command", commandId.ToString("D"));
            insert.Parameters.AddWithValue("$previous", loaded.Digest);
            insert.Parameters.AddWithValue("$nonce", nonce);
            insert.Parameters.AddWithValue("$tag", tag);
            insert.Parameters.AddWithValue("$ciphertext", ciphertext);
            try
            {
                insert.ExecuteNonQuery();
                transaction.Commit();
            }
            catch (SqliteException error) { throw IntegrityException.At("AppendOrCommit", error); }
            fault?.Invoke("AppendCommitted");
            // Crash between the database commit and head replacement freezes the store. Never roll the head back.
            try { SaveHead(next, Digest(next, commandId, loaded.Digest, nonce, tag, ciphertext)); }
            catch (Exception error) { throw IntegrityException.At("Seal", error); }
            // Rotate only after the existing commit/seal protocol has completed. Rotation itself never changes
            // the head: both the old journal and the replacement checkpoint authenticate to the SAME head.
            if (loaded.Bytes + ciphertext.Length >= RotationBytes || loaded.Records + 1 >= RotationRecords)
                Rotate();
            liveHeartbeat = null;
    }

    private static bool IsBusy(SqliteException error) => error.SqliteErrorCode is 5 or 6; // SQLITE_BUSY or SQLITE_LOCKED

    private static SqliteTransaction BeginWrite(SqliteConnection connection, bool allowBusy)
    {
        try { return connection.BeginTransaction(deferred: false); }
        catch (SqliteException error) when (allowBusy && IsBusy(error)) { throw new QueueException("QueueBusy"); }
        catch (SqliteException error) { throw IntegrityException.At(allowBusy ? "BeginAppend" : "BeginCheckpoint", error); }
    }

    private static JsonDocument Snapshot(QueueState state) => JsonSerializer.SerializeToDocument(state, Json);

    private static Dictionary<string, JsonElement> Difference(JsonDocument before, JsonDocument after)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in after.RootElement.EnumerateObject())
        {
            if (field.NameEquals(nameof(QueueState.LastHeartbeat))) continue;
            if (!before.RootElement.TryGetProperty(field.Name, out var prior) ||
                !JsonMarshal.GetRawUtf8Value(prior).SequenceEqual(JsonMarshal.GetRawUtf8Value(field.Value)))
                result.Add(field.Name, field.Value);
        }
        foreach (var field in before.RootElement.EnumerateObject())
            if (!after.RootElement.TryGetProperty(field.Name, out _))
                result.Add(field.Name, JsonSerializer.SerializeToElement<object?>(null));
        return result;
    }

    private Loaded Load(SqliteConnection connection, SqliteTransaction? transaction = null, bool allowBusy = false)
    {
        var stage = "Schema";
        try
        {
            using var version = connection.CreateCommand();
            version.Transaction = transaction;
            version.CommandText = "PRAGMA user_version";
            if ((long)version.ExecuteScalar()! != 1) throw new IntegrityException("Unknown schema; additive migration required.");
            using var schema = connection.CreateCommand(); schema.Transaction = transaction;
            schema.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE NOT ((type='table' AND name='journal' AND sql=$schema) OR (type='index' AND name='sqlite_autoindex_journal_1') OR (type='table' AND name='checkpoint' AND sql=$checkpoint));";
            schema.Parameters.AddWithValue("$schema", JournalSchema);
            schema.Parameters.AddWithValue("$checkpoint", CheckpointSchema);
            if ((long)schema.ExecuteScalar()! != 0) throw new IntegrityException("Unexpected private database schema; no query or write attempted.");
            var state = new QueueState();
            var history = new Queue<JournalEntry>();
            var replayStarted = clock.GetTimestamp();
            long sequence = 0;
            var digest = "genesis";
            var commands = new HashSet<Guid>();
            long bytes = 0;
            var records = 0;
            stage = "CheckpointRead";
            using (var exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='checkpoint'";
                if ((long)exists.ExecuteScalar()! != 0)
                {
                    using var readCheckpoint = connection.CreateCommand();
                    readCheckpoint.Transaction = transaction;
                    readCheckpoint.CommandText = "SELECT seq,digest,nonce,tag,ciphertext FROM checkpoint";
                    using var row = readCheckpoint.ExecuteReader();
                    if (!row.Read()) throw new IntegrityException("Missing checkpoint.");
                    sequence = row.GetInt64(0); digest = row.GetString(1);
                    if (sequence < 1 || digest.Length != 64 || row.GetBytes(2, 0, null, 0, 0) != 12 ||
                        row.GetBytes(3, 0, null, 0, 0) != 16 || row.GetBytes(4, 0, null, 0, 0) > MaximumCheckpointBytes)
                        throw new IntegrityException("Invalid checkpoint metadata.");
                    var clear = new byte[row.GetBytes(4, 0, null, 0, 0)];
                    Checkpoint checkpoint;
                    try
                    {
                        using var aes = new AesGcm(encryptionKey, 16);
                        aes.Decrypt((byte[])row[2], (byte[])row[4], (byte[])row[3], clear, CheckpointAad(sequence, digest));
                        checkpoint = JsonSerializer.Deserialize<Checkpoint>(clear, Json) ?? throw new IntegrityException("Invalid checkpoint.");
                    }
                    finally { CryptographicOperations.ZeroMemory(clear); }
                    state = checkpoint.State;
                    commands = checkpoint.Commands.ToHashSet();
                    if (state.Schema is not (1 or 2 or 3 or 4) || commands.Count != sequence || commands.Contains(Guid.Empty) ||
                        checkpoint.History.Length != Math.Min(sequence, 200) ||
                        checkpoint.History.Where((entry, index) => entry.Sequence != sequence - checkpoint.History.Length + index + 1 || !commands.Contains(entry.CommandId)).Any() || row.Read())
                        throw new IntegrityException("Invalid checkpoint context.");
                    history = new Queue<JournalEntry>(checkpoint.History);
                }
            }
            stage = "JournalReplay";
            using var query = connection.CreateCommand();
            query.Transaction = transaction;
            query.CommandText = "SELECT seq,command,previous,nonce,tag,ciphertext,length(command),length(previous) FROM journal ORDER BY seq";
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                if (clock.GetElapsedTime(replayStarted) > TimeSpan.FromSeconds(2))
                {
                    stage = "ReplayBudget";
                    throw new TimeoutException("Journal replay budget exceeded.");
                }
                if (reader.GetFieldType(0) != typeof(long) || reader.GetInt64(6) != 36 || reader.GetInt64(7) > 64)
                    throw new IntegrityException("Invalid journal metadata size/type.");
                var next = reader.GetInt64(0);
                var id = Guid.Parse(reader.GetString(1));
                if (next != sequence + 1 || reader.GetString(2) != digest) throw new IntegrityException("Journal omission or reordering.");
                if (reader.GetBytes(3, 0, null, 0, 0) != 12 || reader.GetBytes(4, 0, null, 0, 0) != 16 ||
                    reader.GetBytes(5, 0, null, 0, 0) > MaximumPayloadBytes) throw new IntegrityException("Invalid or excessive journal record size.");
                var nonce = (byte[])reader[3];
                var tag = (byte[])reader[4];
                var ciphertext = (byte[])reader[5];
                var plaintext = new byte[ciphertext.Length];
                Event evt;
                try
                {
                    using var aes = new AesGcm(encryptionKey, 16);
                    aes.Decrypt(nonce, ciphertext, tag, plaintext, Aad(next, id, digest));
                    evt = JsonSerializer.Deserialize<Event>(plaintext, Json) ?? throw new IntegrityException("Invalid journal event.");
                }
                finally { CryptographicOperations.ZeroMemory(plaintext); }
                if (evt.Command != id || !commands.Add(id) || id == Guid.Empty ||
                    evt.HeartbeatOnly && evt.State is not null || !evt.HeartbeatOnly && evt.State is null)
                    throw new IntegrityException("Invalid or downgraded journal context.");
                if (evt.HeartbeatOnly) state.LastHeartbeat = evt.Heartbeat;
                else
                {
                    if (evt.State!.Schema is not (1 or 2 or 3 or 4) || evt.State.Schema < state.Schema || evt.State.Schema > state.Schema + 1)
                        throw new IntegrityException("Invalid or downgraded journal context.");
                    state = evt.State;
                }
                bytes += ciphertext.Length; records++;
                if (history.Count == 200) history.Dequeue();
                history.Enqueue(new JournalEntry(next, evt.Command, evt.Actor, evt.Kind, evt.At));
                digest = Digest(next, id, digest, nonce, tag, ciphertext);
                sequence = next;
            }
            stage = "HeadVerification";
            var head = JsonSerializer.Deserialize<Head>(ReadSmallFile(SealPath), Json) ?? throw new IntegrityException("Missing head seal.");
            if (head.Sequence != sequence || head.Digest != digest ||
                !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(head.Mac), HeadMac(sequence, digest)))
                throw new IntegrityException("Head mismatch: possible truncation, rollback or interrupted commit. No repair performed.");
            stage = "StateValidation";
            ValidateArrSettings(state);
            return new Loaded(state, sequence, digest, history.TakeLast(200).ToArray(), commands, bytes, records);
        }
        // A busy authentication attempt never grants access to unverified state.
        // Only callers that have not appended a record may report a retryable rejection.
        catch (SqliteException error) when (allowBusy && IsBusy(error)) { throw new QueueException("QueueBusy"); }
        catch (TimeoutException) when (allowBusy && stage == "ReplayBudget") { throw new QueueException("QueueBusy"); }
        catch (Exception error) { throw IntegrityException.At(stage, error); }
    }

    private static void ValidateArrSettings(QueueState state)
    {
        if (state.Arr is null) throw new QueueException("InvalidArrConnection");
        _ = state.Arr.Get(ArrSource.Radarr);
        _ = state.Arr.Get(ArrSource.Sonarr);
        if (state.RequestWorkflows is not null) DeletionQueue.Core.Workflows.WorkflowGraphRules.Validate(state.RequestWorkflows);
        if ((state.Schema >= 4) != (state.RuleWorkflows is not null)) throw new QueueException("InvalidRuleWorkflows");
        state.RuleWorkflows?.Validate(state.RequestWorkflows);
        foreach (var proposal in state.Proposals)
        {
            if (proposal.HistoricalMediaReviewVersion is { } review &&
                (review != 1 || state.Schema < 3 || proposal.Target.ArrTarget is not null || proposal.Target.RequestOnly ||
                 proposal.Claim is not null || proposal.FilesDeletedAt is not null))
                throw new QueueException("InvalidHistoricalMediaReview");
            DeletionQueue.Core.Workflows.RequestWorkflowRules.Validate(proposal);
            if (proposal.Target.ArrTarget is { } target) ArrRemovalRules.Validate(target);
            ArrExecutionRules.Validate(proposal);
        }
        AutomaticSubmissionReviewRules.Validate(state);
    }

    private byte[] CheckpointAad(long sequence, string digest) =>
        Encoding.UTF8.GetBytes($"dq/checkpoint/v1|{installation:D}|{sequence}|{digest}");

    private void Rotate()
    {
        using (var verification = Open(readOnly: true)) { _ = Load(verification); }
        using var connection = Open();
        using var transaction = BeginWrite(connection, allowBusy: false);
        var loaded = Load(connection, transaction);
        var clear = JsonSerializer.SerializeToUtf8Bytes(new Checkpoint(loaded.State, loaded.History.ToArray(), loaded.Commands.ToArray()), Json);
        if (clear.Length > MaximumCheckpointBytes)
        {
            CryptographicOperations.ZeroMemory(clear);
            throw new QueueException("CheckpointCapacityReached");
        }
        var nonce = RandomNumberGenerator.GetBytes(12); var tag = new byte[16]; var cipher = new byte[clear.Length];
        try
        {
            using var aes = new AesGcm(encryptionKey, 16);
            aes.Encrypt(nonce, clear, cipher, tag, CheckpointAad(loaded.Sequence, loaded.Digest));
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
        using var replace = connection.CreateCommand(); replace.Transaction = transaction;
        replace.CommandText = CheckpointSchema.Replace("CREATE TABLE", "CREATE TABLE IF NOT EXISTS") +
            "; DELETE FROM checkpoint; INSERT INTO checkpoint VALUES ($seq,$digest,$nonce,$tag,$cipher); DELETE FROM journal;";
        replace.Parameters.AddWithValue("$seq", loaded.Sequence); replace.Parameters.AddWithValue("$digest", loaded.Digest);
        replace.Parameters.AddWithValue("$nonce", nonce); replace.Parameters.AddWithValue("$tag", tag); replace.Parameters.AddWithValue("$cipher", cipher);
        replace.ExecuteNonQuery();
        fault?.Invoke("CheckpointBeforeCommit");
        transaction.Commit();
        fault?.Invoke("CheckpointCommitted");
        // Reuse freed pages rather than VACUUM/replacing the database or discarding rollback evidence.
    }

    private SqliteConnection Open(bool create = false, bool readOnly = false, bool allowBusy = false)
    {
        RejectLink(directory);
        foreach (var file in new[] { database, database + "-wal", database + "-shm" })
        {
            RejectLink(file);
            if (File.Exists(file) && new FileInfo(file).Length > MaximumJournalBytes) throw new IntegrityException("Plugin storage budget exceeded; no state reset performed.");
        }
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = create ? SqliteOpenMode.ReadWriteCreate : readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false, DefaultTimeout = 2 }.ToString());
        try
        {
            connection.Open();
            using var safety = connection.CreateCommand();
            safety.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA synchronous=FULL;";
            safety.ExecuteNonQuery();
            if (create)
            {
                using var pragma = connection.CreateCommand();
                pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;";
                pragma.ExecuteNonQuery();
            }
            return connection;
        }
        catch (SqliteException error)
        {
            connection.Dispose();
            if (allowBusy && IsBusy(error)) throw new QueueException("QueueBusy");
            throw IntegrityException.At(readOnly ? "OpenReader" : "OpenWriter", error);
        }
        catch { connection.Dispose(); throw; }
    }

    private static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IntegrityException("Linked plugin state is not supported; no target opened.");
    }
    private static byte[] ReadSmallFile(string path)
    {
        RejectLink(path);
        if (new FileInfo(path).Length > 8192) throw new IntegrityException("Invalid key/seal length.");
        return File.ReadAllBytes(path);
    }

    private byte[] Aad(long sequence, Guid command, string previous) =>
        Encoding.UTF8.GetBytes($"dq/v1|{installation:D}|{sequence}|{command:D}|{previous}");

    private string Digest(long sequence, Guid command, string previous, byte[] nonce, byte[] tag, byte[] ciphertext)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Aad(sequence, command, previous));
        hash.AppendData(nonce); hash.AppendData(tag); hash.AppendData(ciphertext);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private byte[] HeadMac(long sequence, string digest) => HMACSHA256.HashData(sealKey,
        Encoding.UTF8.GetBytes($"dq/head/v1|{installation:D}|{sequence}|{digest}"));

    private void WriteInitialHead() => SaveHead(0, "genesis");

    private void SaveHead(long sequence, string digest)
    {
        var temporary = Path.Combine(directory, $"head-{Guid.NewGuid():N}.tmp");
        DurableCreate(temporary, JsonSerializer.SerializeToUtf8Bytes(new Head(sequence, digest,
            Convert.ToHexString(HeadMac(sequence, digest))), Json));
        File.Move(temporary, SealPath, overwrite: true);
    }

    private static void DurableCreate(string path, byte[] content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        stream.Write(content);
        stream.Flush(flushToDisk: true);
    }

    public void Dispose()
    {
        lock (sync)
        {
            CryptographicOperations.ZeroMemory(encryptionKey);
            CryptographicOperations.ZeroMemory(sealKey);
            instanceLock.Dispose();
        }
    }
}
