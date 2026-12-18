using System.Security.Cryptography;
using System.Threading.Channels;
using AccountHub.Api.Contracts;
using AccountHub.Core.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core;

public sealed record HubPaths(string DataDirectory)
{
    public string Database => Path.Combine(DataDirectory, "account-hub.db");
    public string Keys => Path.Combine(DataDirectory, "keys");
}

/// <summary>One writer and consistent read snapshots. No Jellyfin/external writes inside this transaction.</summary>
public sealed partial class HubStore(HubPaths paths, TimeProvider clock) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<bool> _invitationWork = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
    private volatile bool _ready;
    private long auditBytes;
    private IDataProtectionProvider? _protection;
    private byte[]? _fingerprintKey;
    public bool Ready => _ready;
    internal void SignalInvitationWork() => _invitationWork.Writer.TryWrite(true);

    public event Action<Guid>? InvitationsChanged;
    internal void SignalInvitationsChanged(Guid owner) => InvitationsChanged?.Invoke(owner);

    public async Task WaitForInvitationWorkAsync(TimeSpan? delay, CancellationToken ct)
    {
        if (delay is null)
        {
            await _invitationWork.Reader.ReadAsync(ct);
            return;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(delay.Value);
        try { await _invitationWork.Reader.ReadAsync(timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }
    public IDataProtectionProvider Protection => _ready ? _protection! : throw new HubException("unavailable", "Storage is not ready", true);
    public Task<string?> ReadBoundSeerrKeyAsync(string? endpoint,CancellationToken ct=default) => ReadAsync(async(db,token)=>
    {
        var values=await db.Secrets.AsNoTracking().Where(s=>s.Name=="seerr.apiKey"||s.Name=="seerr.endpointBinding").ToListAsync(token);
        var binding=values.SingleOrDefault(s=>s.Name=="seerr.endpointBinding");
        if(binding is null||!SeerrCredentialBinding.Matches(Protector(binding.Name).Unprotect(binding.Ciphertext),endpoint))return null;
        var key=values.SingleOrDefault(s=>s.Name=="seerr.apiKey");
        return key is null?null:Protector(key.Name).Unprotect(key.Ciphertext);
    },ct);
    public async Task<string?> ReadSecretAsync(string name, CancellationToken ct = default)
    {
        var cipher = await ReadAsync(async (db, token) => (await db.Secrets.FindAsync([name], token))?.Ciphertext, ct);
        return cipher is null ? null : Protector(name).Unprotect(cipher);
    }
    public string? FailureCode { get; private set; }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_ready) return;
            Directory.CreateDirectory(paths.DataDirectory);
            var installation = new Jellyfin.PluginSupport.InstallationIdentity(paths.DataDirectory, paths.Database, paths.Keys);
            installation.BeforeOpen();
            await using var db = CreateContext();
            await db.Database.OpenConnectionAsync(ct);
            installation.Verify((SqliteConnection)db.Database.GetDbConnection());
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
            await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL;", ct);
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = "PRAGMA quick_check;";
                if (!string.Equals(await command.ExecuteScalarAsync(ct) as string, "ok", StringComparison.Ordinal))
                    throw new InvalidDataException("Database integrity check failed");
            }
            // Explicit versioned migrations only. Never EnsureCreated or silently recreate a bad DB.
            var knownMigrations = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
            var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync(ct)).ToHashSet(StringComparer.Ordinal);
            if (appliedMigrations.Any(x => !knownMigrations.Contains(x)))
                throw new InvalidDataException("Database schema is newer than this plugin");
            // EF's SQLite migration lock survives an interrupted process. An
            // already-current schema needs verification, not a new migration
            // lock. Never delete/steal a lock or skip any pending migration.
            if (!knownMigrations.SetEquals(appliedMigrations)) await db.Database.MigrateAsync(ct);
            if (!await db.State.AnyAsync(ct))
            {
                // Only an empty first initialization may seed this singleton.
                // Recreating it would reset revisions, safety settings and the
                // retained audit checkpoint even when no presentation rows remain.
                await using var identity = db.Database.GetDbConnection().CreateCommand();
                identity.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('plugin_installation_identity','hub_seerr_schema')";
                var established = File.Exists(Path.Combine(paths.DataDirectory,"installation.id")) ||
                    Convert.ToInt32(await identity.ExecuteScalarAsync(ct)) != 0 ||
                    appliedMigrations.Count != 0 && Directory.Exists(paths.Keys) && Directory.EnumerateFiles(paths.Keys,"key-*.xml").Any() ||
                    await db.Secrets.AnyAsync(ct) || await db.Audit.AnyAsync(ct) || await db.Receipts.AnyAsync(ct) || await db.Commands.AnyAsync(ct) ||
                    await db.DiscordChallenges.AnyAsync(ct) || await db.OnboardingInvites.AnyAsync(ct) || await db.InviteProvisioning.AnyAsync(ct) || await db.InviteSecretDeliveries.AnyAsync(ct);
                if (established) throw new InvalidDataException("Account Hub state is missing; restore the consistent original stopped database/key/identity set. Do not recreate the audit checkpoint");
                db.State.Add(new HubState());
                await db.SaveChangesAsync(ct);
            }
            var secrets = await db.Secrets.AsNoTracking().ToListAsync(ct);
            var fingerprint = secrets.SingleOrDefault(x => x.Name == "internal.commandFingerprintKey");
            if (fingerprint is null)
            {
                await using var identity = db.Database.GetDbConnection().CreateCommand();
                identity.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('plugin_installation_identity','hub_seerr_schema','__HubGroupPolicyHistory')";
                var state = await db.State.AsNoTracking().SingleAsync(ct);
                var established = File.Exists(Path.Combine(paths.DataDirectory, "installation.id")) ||
                    Convert.ToInt32(await identity.ExecuteScalarAsync(ct)) != 0 || secrets.Count != 0 ||
                    CanonicalJson.Serialize(state) != CanonicalJson.Serialize(new HubState()) ||
                    await db.Commands.AnyAsync(ct) || await db.Audit.AnyAsync(ct) || await db.Receipts.AnyAsync(ct) ||
                    await db.DiscordChallenges.AnyAsync(ct) || await db.OnboardingInvites.AnyAsync(ct) ||
                    await db.InviteProvisioning.AnyAsync(ct) || await db.InviteSecretDeliveries.AnyAsync(ct) ||
                    await db.InviteSeerrHandoffs.AnyAsync(ct) || await db.InviteDiscordProofs.AnyAsync(ct);
                if (established) throw new CryptographicException("Command fingerprint key is missing; restore the consistent original stopped database/key/identity set");
            }
            if (secrets.Count != 0 && (!Directory.Exists(paths.Keys) || !Directory.EnumerateFiles(paths.Keys, "key-*.xml").Any()))
                throw new CryptographicException("Restore the original Account Hub keys");
            Directory.CreateDirectory(paths.Keys);
            _protection = DataProtectionProvider.Create(new DirectoryInfo(paths.Keys),
                builder => builder.SetApplicationName("AccountHub"));
            foreach (var secret in secrets) _ = Protector(secret.Name).Unprotect(secret.Ciphertext);
            if (fingerprint is null)
            {
                _fingerprintKey = RandomNumberGenerator.GetBytes(32);
                db.Secrets.Add(new IntegrationSecret
                {
                    Name = "internal.commandFingerprintKey",
                    Ciphertext = Protector("internal.commandFingerprintKey").Protect(Convert.ToBase64String(_fingerprintKey)),
                    UpdatedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds()
                });
                await db.SaveChangesAsync(ct);
            }
            else _fingerprintKey = Convert.FromBase64String(Protector(fingerprint.Name).Unprotect(fingerprint.Ciphertext));
            if (_fingerprintKey.Length != 32) throw new CryptographicException("Unsupported command fingerprint key; restore the original protected state");
            await using (var retention = await db.Database.BeginTransactionAsync(ct))
            {
                var verification = await AuditLedger.VerifyAsync(db, ct);
                if (!verification.Valid) throw new InvalidDataException("Audit chain integrity check failed");
                await AuditLedger.PruneAsync(db, clock, Guid.Empty, ct, alreadyVerified: true);
                await db.SaveChangesAsync(ct);
                await retention.CommitAsync(ct);
                auditBytes = db.AuditBytes;
            }
            // Initialize before the first installation seal. Established optional
            // Seerr state is validated by its own boundary/worker, so module damage
            // cannot disable unrelated account administration or be reset here.
            if (!File.Exists(Path.Combine(paths.DataDirectory, "installation.id")))
                using (var seerr = new Seerr.SeerrStore(paths)) await seerr.ReadAsync(ct);
            installation.Seal((SqliteConnection)db.Database.GetDbConnection());
            FailureCode = null;
            _ready = true;
            SignalInvitationWork();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            if (_fingerprintKey is not null) { CryptographicOperations.ZeroMemory(_fingerprintKey); _fingerprintKey = null; }
            _ready = false;
            FailureCode = "storage_recovery_required";
            throw;
        }
        finally { _gate.Release(); }
    }

    internal async Task<T> WriteAsync<T>(Func<AccountHubDbContext, CancellationToken, Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            EnsureReady();
            await using var db = CreateContext();
            await db.Database.OpenConnectionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL;", ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            db.AuditBytes = auditBytes;
            var result = await action(db, ct);
            await db.SaveChangesAsync(ct);
            if (db.AuditBytes > AuditLedger.MaximumBytes)
            {
                await AuditLedger.PruneAsync(db, clock, Guid.Empty, ct);
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            auditBytes = db.AuditBytes;
            return result;
        }
        catch (Exception ex) when (ex is SqliteException or DbUpdateException or IOException or CryptographicException)
        {
            _ready = false;
            FailureCode = "storage_recovery_required";
            throw new HubException("unavailable", "Account Hub storage needs administrator recovery", true);
        }
        finally { _gate.Release(); }
    }

    public async Task<T> ReadAsync<T>(Func<AccountHubDbContext, CancellationToken, Task<T>> query, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            EnsureReady();
            await using var db = CreateContext();
            return await query(db, ct);
        }
        catch (Exception ex) when (ex is SqliteException or DbUpdateException or IOException)
        {
            _ready = false;
            FailureCode = "storage_recovery_required";
            throw new HubException("unavailable", "Account Hub storage needs administrator recovery", true);
        }
        finally { _gate.Release(); }
    }

    public Task<AuditAcceptance> AppendAuditAsync(AuditEvent value, CancellationToken ct = default) =>
        WriteAsync((db, token) => AuditLedger.AppendAsync(db, value, clock, token), ct);

    internal Task<AuditAcceptance> AppendProducerAuditAsync(AuditEvent value, string intakeHash, CancellationToken ct) =>
        WriteAsync((db, token) => AuditLedger.AppendAsync(db, value, clock, token, intakeHash), ct);

    public async Task<ChainVerification> VerifyAuditAsync(CancellationToken ct = default)
    {
        var result = await ReadAsync(AuditLedger.VerifyAsync, ct);
        if (!result.Valid)
        {
            _ready = false;
            FailureCode = "audit_integrity_failed";
        }
        return result;
    }

    public Task<int> PruneAuditAsync(Guid actor, CancellationToken ct = default) =>
        WriteAsync((db, token) => AuditLedger.PruneAsync(db, clock, actor, token), ct);

    internal string Protect(string name, string value) => Protector(name).Protect(value);
    internal string SecretFingerprint(string name, string? value) => Convert.ToHexStringLower(HMACSHA256.HashData(
        _fingerprintKey ?? throw new InvalidOperationException("Store not initialized"),
        System.Text.Encoding.UTF8.GetBytes(CanonicalJson.Serialize(new { name, value }))));
    private IDataProtector Protector(string name) => (_protection ?? throw new InvalidOperationException("Store not initialized"))
        .CreateProtector("AccountHub.IntegrationSecret.v1", name);

    private AccountHubDbContext CreateContext()
    {
        if (_ready && !File.Exists(paths.Database))
        {
            _ready = false; FailureCode = "storage_recovery_required";
            throw new HubException("unavailable", "Restore the original plugin database and installation artifacts", true);
        }
        return new(new DbContextOptionsBuilder<AccountHubDbContext>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = paths.Database, Pooling = false, DefaultTimeout = 10,
            Mode = _ready || File.Exists(Path.Combine(paths.DataDirectory, "installation.id")) ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate }.ToString())
        .Options);
    }

    private void EnsureReady()
    {
        if (!_ready) throw new HubException("unavailable", "Account Hub storage is not ready; restore database and keys if required", true);
    }

    public void Dispose()
    {
        if (_fingerprintKey is not null) CryptographicOperations.ZeroMemory(_fingerprintKey);
        _exportGate.Dispose();
        _gate.Dispose();
    }
}
