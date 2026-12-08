using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AccountHub.Core.Seerr;

/// <summary>Independent named schema in the Hub DB; never touches EF migrations or PRAGMA user_version.</summary>
public sealed class SeerrStore(HubPaths paths) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly SemaphoreSlim changed = new(0, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string FormatIdentity = "account-hub.seerr.v2";
    public Task<T> UpdateAsync<T>(Func<SeerrState, T> action, CancellationToken ct = default) => AccessAsync(action, true, ct);

    private async Task<T> AccessAsync<T>(Func<SeerrState, T> action, bool writable, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var established = File.Exists(Path.Combine(paths.DataDirectory, "installation.id"));
            if (!established) Directory.CreateDirectory(paths.DataDirectory);
            await using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.Database, Pooling = false, DefaultTimeout = 10,
                Mode = established ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate }.ToString());
            await db.OpenAsync(ct);
            var (needsWrite, result) = await AccessTransactionAsync(db, action, writable, established, ct);
            // A read can discover an old format. Re-read under a write transaction
            // before migrating, so another commit cannot invalidate the snapshot.
            if (needsWrite) (_, result) = await AccessTransactionAsync(db, action, true, established, ct);
            return result;
        }
        finally { gate.Release(); }
    }

    private async Task<(bool NeedsWrite, T Result)> AccessTransactionAsync<T>(SqliteConnection db, Func<SeerrState, T> action, bool writable, bool established, CancellationToken ct)
    {
        using var tx = db.BeginTransaction(deferred: !writable);
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='hub_seerr_schema'";
        var existing = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) != 0;
        if (!existing)
        {
            if (established || File.Exists(Path.Combine(paths.DataDirectory, "installation.id")))
                throw new HubException("seerr_storage_recovery_required", "Established Seerr module table is missing; stop Jellyfin and restore the consistent original database/key set", true);
            if (!writable) return (true, default!);
            cmd.CommandText = "CREATE TABLE hub_seerr_schema (id INTEGER PRIMARY KEY CHECK(id=1), version INTEGER NOT NULL, state TEXT NOT NULL); INSERT INTO hub_seerr_schema VALUES(1,1,'{}');";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        cmd.CommandText = "SELECT version,state FROM hub_seerr_schema WHERE id=1";
        int version;
        string json;
        using (var row = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct))
                throw new HubException("seerr_storage_recovery_required", "Seerr module state is missing; stop Jellyfin and restore the original consistent database/key set. Do not recreate claims", true);
            version = row.GetInt32(0);
            json = row.GetString(1);
        }
        if (version is not (1 or 2)) throw new HubException("seerr_schema_incompatible", "Use a compatible Seerr module and its original stopped storage/key set", true);
        var state = JsonSerializer.Deserialize<SeerrState>(json, Json) ?? throw new InvalidDataException();
        if (state.Format is not null && state.Format != FormatIdentity || version == 2 && state.Format != FormatIdentity)
            throw new HubException("seerr_schema_incompatible", "Unrecognized Seerr format; preserve the original stopped storage/key set", true);
        if (!writable) return version == 1 ? (true, default!) : (false, action(state));
        if (version == 1)
        {
            // Historical attempts cannot prove that no DELETE reached Seerr.
            // Preserve their uncertainty rather than manufacture a fresh attempt.
            foreach (var job in state.Jobs.Where(j => j.Kind == "delete" && j.Attempts > 0)) job.DeleteAttempted = true;
            foreach (var job in state.Jobs.Where(j => j.Kind != "delete" && j.Desired is not null && j.Attempts > 0 && j.SeerrId.HasValue))
                job.PolicyAttempted = true;
            state.Format = FormatIdentity;
        }
        var before = version == 2 ? JsonSerializer.Serialize(state, Json) : null;
        var result = action(state);
        var after = JsonSerializer.Serialize(state, Json);
        if (before == after) return (false, result);
        // One consolidated 1 -> 2 upgrade preserves uncertainty and admits
        // stable identity evidence. Rebinding still requires live discovery.
        cmd.CommandText = "UPDATE hub_seerr_schema SET state=$state,version=2 WHERE id=1";
        cmd.Parameters.AddWithValue("$state", after);
        await cmd.ExecuteNonQueryAsync(ct);
        tx.Commit();
        if (changed.CurrentCount == 0) changed.Release();
        return (false, result);
    }
    public Task<SeerrState> ReadAsync(CancellationToken ct = default) => AccessAsync(s => s, false, ct);
    internal void ConsumeChange(CancellationToken ct) => changed.Wait(0, ct);
    internal Task<bool> WaitForChangeAsync(TimeSpan delay, CancellationToken ct) => changed.WaitAsync(delay, ct);
    public void Dispose() { gate.Dispose(); changed.Dispose(); }
}
