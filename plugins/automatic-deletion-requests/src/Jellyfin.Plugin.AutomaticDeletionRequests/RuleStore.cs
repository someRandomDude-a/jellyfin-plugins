using System.Text.Json;
using DeletionQueue.Core;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.AutomaticDeletionRequests;

public sealed class RuleState
{
    public int SchemaVersion { get; set; }
    public Configuration Configuration { get; set; } = new(0, false, Guid.Empty, Guid.Empty, 24, []);
    // Compatibility evidence from published standalone writers. New receipts
    // are the Queue's committed proposals/origins, not a second write here.
    public Dictionary<string, HashSet<Guid>> Submitted { get; set; } = [];
    public DateTimeOffset? LastRun { get; set; }
}
public sealed class RuleStore(IApplicationPaths paths)
{
    internal const int CurrentSchemaVersion = 2;
    private const int MaximumBytes = 2_000_000;
    private static readonly JsonSerializerOptions Json = new(){PropertyNameCaseInsensitive=true};
    private static readonly object Gate = new();
    private readonly string file = Path.Combine(paths.DataPath, "automatic-deletion-requests", "rules.json");
    private string Database => Path.ChangeExtension(file, "sqlite3");
    public T Read<T>(Func<RuleState, T> read)
    {
        lock (Gate)
        {
            if (AutomationOwnership.LegacyRuntimeLoaded && !File.Exists(Database)) return read(LoadPublished());
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: true);
            return read(Load(db, tx));
        }
    }

    internal bool Current(long revision, bool requireEnabled = true)
    {
        lock (Gate)
        {
            using var db = Open();
            using var query = db.CreateCommand();
            query.CommandText = "SELECT revision=$revision AND (enabled=1 OR $optional) FROM configuration WHERE id=1";
            query.Parameters.AddWithValue("$revision", revision);
            query.Parameters.AddWithValue("$optional", !requireEnabled);
            return query.ExecuteScalar() is 1L;
        }
    }

    // A failed optional rules read inside a Queue transaction is an unavailable
    // rule check, not an integrity failure of the Queue's own store.
    internal T ReadForQueue<T>(Func<RuleState, T> read)
    {
        try { return Read(read); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or SqliteException)
        {
            throw new QueueException("AutomaticRuleVerificationRequired");
        }
    }
    public T Write<T>(Func<RuleState, T> change)
    {
        lock (Gate) {
            AutomationOwnership.RequireSingleOwner();
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: true);
            var state = Load(db, tx);
            var before = JsonSerializer.SerializeToUtf8Bytes(state);
            var result = change(state);
            Validate(state);
            if (!JsonSerializer.SerializeToUtf8Bytes(state).AsSpan().SequenceEqual(before))
                Save(db, tx, state);
            tx.Commit();
            return result;
        }
    }
    private SqliteConnection Open()
    {
        var marker = Database + ".installed";
        if (!File.Exists(Database))
        {
            if (File.Exists(marker)) throw new InvalidOperationException("Rule database missing; restore the stopped storage set");
            AutomationOwnership.RequireSingleOwner();
            var state = LoadPublished();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var pending = Database + "." + Guid.NewGuid().ToString("N") + ".pending";
            try
            {
                using (var fresh = Connect(pending, SqliteOpenMode.ReadWriteCreate))
                using (var tx = fresh.BeginTransaction())
                {
                    using var cmd = fresh.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        CREATE TABLE configuration(id INTEGER PRIMARY KEY CHECK(id=1),revision INTEGER NOT NULL,enabled INTEGER NOT NULL,settings BLOB NOT NULL,entries INTEGER NOT NULL);
                        CREATE TABLE entries(kind TEXT NOT NULL,id TEXT NOT NULL,position INTEGER NOT NULL,data BLOB NOT NULL,PRIMARY KEY(kind,id)) WITHOUT ROWID;
                        PRAGMA user_version=1;
                        """;
                    cmd.ExecuteNonQuery();
                    Save(fresh, tx, state);
                    tx.Commit();
                }
                File.Move(pending, Database);
            }
            finally { File.Delete(pending); }
        }
        var db = Connect(Database, SqliteOpenMode.ReadWrite);
        try
        {
            using var check = db.CreateCommand();
            check.CommandText = "PRAGMA user_version";
            if (check.ExecuteScalar() is not 1L) throw new InvalidOperationException("Unsupported rule database; restore compatible storage");
            if (!File.Exists(marker))
            {
                using var tx = db.BeginTransaction(deferred: true);
                _ = Load(db, tx);
                using var installed = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
                installed.WriteByte(1); installed.Flush(true);
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 2 }.ToString());
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA synchronous=FULL";
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static void Save(SqliteConnection db, SqliteTransaction tx, RuleState state)
    {
        if (JsonSerializer.SerializeToUtf8Bytes(state).Length > MaximumBytes) throw new InvalidOperationException("Rule storage capacity reached");
        var config = state.Configuration;
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT kind,id FROM entries";
        var obsolete = new HashSet<(string,string)>();
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) obsolete.Add((reader.GetString(0),reader.GetString(1)));
        var position = 0;
        void Entry(string kind, string key, object value)
        {
            obsolete.Remove((kind,key));
            cmd.Parameters.Clear();
            cmd.CommandText = """
                INSERT INTO entries VALUES($kind,$key,$position,$data)
                ON CONFLICT(kind,id) DO UPDATE SET position=excluded.position,data=excluded.data
                WHERE entries.position<>excluded.position OR entries.data<>excluded.data
                """;
            cmd.Parameters.AddWithValue("$kind",kind); cmd.Parameters.AddWithValue("$key",key);
            cmd.Parameters.AddWithValue("$position",position++);
            cmd.Parameters.AddWithValue("$data",JsonSerializer.SerializeToUtf8Bytes(value));
            cmd.ExecuteNonQuery();
        }
        foreach (var rule in config.Rules) Entry("rule",rule.Id,rule);
        foreach (var filter in config.Filters ?? []) Entry("filter",filter.Id,filter);
        foreach (var receipt in state.Submitted) Entry("receipt",receipt.Key,receipt.Value);
        foreach (var (kind,key) in obsolete)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = "DELETE FROM entries WHERE kind=$kind AND id=$key";
            cmd.Parameters.AddWithValue("$kind",kind); cmd.Parameters.AddWithValue("$key",key);
            cmd.ExecuteNonQuery();
        }
        cmd.Parameters.Clear();
        cmd.CommandText = "INSERT OR REPLACE INTO configuration VALUES(1,$revision,$enabled,$settings,$entries)";
        cmd.Parameters.AddWithValue("$revision",config.Revision);
        cmd.Parameters.AddWithValue("$enabled",config.Enabled);
        cmd.Parameters.AddWithValue("$entries",position);
        cmd.Parameters.AddWithValue("$settings",JsonSerializer.SerializeToUtf8Bytes(new RuleState {
            SchemaVersion = CurrentSchemaVersion, LastRun = state.LastRun,
            Configuration = config with { Rules = [], Filters = config.Filters == null ? null : [] }
        }));
        cmd.ExecuteNonQuery();
    }

    private static RuleState Load(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT revision,enabled,settings,entries FROM configuration WHERE id=1 AND length(settings)<=2000000";
        RuleState state;
        int count;
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidOperationException("Missing rule configuration");
            state = JsonSerializer.Deserialize<RuleState>((byte[])reader[2],Json) ?? throw new InvalidOperationException("Invalid rule configuration");
            if (state.Configuration.Revision != reader.GetInt64(0) || state.Configuration.Enabled != reader.GetBoolean(1))
                throw new InvalidOperationException("Inconsistent rule configuration");
            count = reader.GetInt32(3);
        }
        List<Rule> rules = []; List<LibraryFilter> filters = [];
        cmd.CommandText = "SELECT kind,id,position,length(data),data FROM entries ORDER BY position";
        using var rows = cmd.ExecuteReader();
        var remaining = MaximumBytes;
        var position = 0;
        while (rows.Read())
        {
            if (rows.GetInt64(2) != position++ || rows.GetInt64(3) > remaining) throw new InvalidOperationException("Invalid rule entry");
            remaining -= rows.GetInt32(3);
            var id = rows.GetString(1);
            var bytes = (byte[])rows[4];
            switch (rows.GetString(0))
            {
                case "rule" when JsonSerializer.Deserialize<Rule>(bytes,Json) is { } rule && rule.Id == id: rules.Add(rule); break;
                case "filter" when JsonSerializer.Deserialize<LibraryFilter>(bytes,Json) is { } filter && filter.Id == id: filters.Add(filter); break;
                case "receipt": state.Submitted.Add(id, JsonSerializer.Deserialize<HashSet<Guid>>(bytes,Json)!); break;
                default: throw new InvalidOperationException("Invalid rule entry");
            }
        }
        if (count != position || state.Configuration.Filters == null && filters.Count > 0) throw new InvalidOperationException("Incomplete rule database");
        state.Configuration = state.Configuration with { Rules = rules.ToArray(), Filters = state.Configuration.Filters == null ? null : filters.ToArray() };
        Validate(state);
        return state;
    }

    private RuleState LoadPublished()
    {
        if (!File.Exists(file)) {
            if (File.Exists(file + ".installed") || File.Exists(file + ".pending")) throw new InvalidOperationException("Rule storage unavailable");
            return new() { SchemaVersion = CurrentSchemaVersion };
        }
        RuleState state;
        using (var stream = File.OpenRead(file))
        {
            if (stream.Length > MaximumBytes) throw new InvalidOperationException("Rule storage unavailable");
            state = JsonSerializer.Deserialize<RuleState>(stream, Json) ?? throw new InvalidOperationException("Rule storage unavailable");
        }
        // Keep the published enablement choice. The runner still verifies current
        // administrator authority, library scope and request eligibility.
        while (state.SchemaVersion is 0 or 1)
        {
            if (state.Configuration?.Rules?.Any(rule => rule?.TargetScope is not null) == true)
                throw new InvalidOperationException("Explicit rule targets require a newer rule schema");
            ValidateContents(state);
            if (AutomationOwnership.LegacyRuntimeLoaded) return state;
            state.SchemaVersion++;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state);
            if (bytes.Length > MaximumBytes) throw new InvalidOperationException("Rule storage capacity reached");
            MarkInstalled();
            using (var output = new FileStream(file + ".pending", FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                output.Write(bytes); output.Flush(true);
            }
            File.Move(file + ".pending", file, true);
        }
        Validate(state);
        if (!File.Exists(file + ".installed") && !AutomationOwnership.LegacyRuntimeLoaded) MarkInstalled();
        return state;
    }
    private void MarkInstalled()
    {
        if (File.Exists(file + ".installed")) return;
        using var marker = new FileStream(file + ".installed", FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        marker.WriteByte(1); marker.Flush(true);
    }
    private static void Validate(RuleState state)
    {
        if (state.SchemaVersion != CurrentSchemaVersion) throw new InvalidOperationException("Unsupported rule storage schema; use a compatible plugin or restore the original stopped storage set");
        ValidateContents(state);
    }
    private static void ValidateContents(RuleState state)
    {
        RuleEngine.Validate(state.Configuration);
        if (state.Submitted is null || state.Submitted.Count > 1000 || state.Submitted.Any(pair =>
                pair.Key is not { Length: > 0 and <= 100 } || !pair.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                pair.Value is null || pair.Value.Contains(Guid.Empty)))
            throw new InvalidOperationException("Invalid rule submission history");
    }
}
