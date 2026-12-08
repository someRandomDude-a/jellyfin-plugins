using System.Data.Common;
using System.Text.Json;
using AccountHub.Api;
using AccountHub.Core;
using AccountHub.Core.Seerr;
using MediaBrowser.Model.Users;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Groups;

internal static class GroupPolicyStorage
{
    internal static HubException Recovery() => new("group_storage_recovery_required",
        "Group storage is incomplete or unsupported. Restore the consistent original stopped database/key/identity set; do not reset intent, snapshots or claims", true);

    internal static async Task EnsureAsync(GroupPolicyDbContext db, HubStore core, CancellationToken ct)
    {
        var ownership = await core.ReadGroupPolicyOwnershipAsync(ct);
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL;", ct);
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name IN ('hub_policy_groups','hub_policy_assignments','hub_policy_snapshots','hub_template_updates','__HubGroupPolicyHistory')";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) tables.Add(reader.GetString(0));
        }
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToHashSet(StringComparer.Ordinal);
        if (applied.Any(x => !known.Contains(x))) throw Recovery();
        var groupTables = tables.Count(x => x != "__HubGroupPolicyHistory");
        if (groupTables == 0 && applied.Count == 0)
        {
            if (ownership?.Established == true || await core.HasGroupPolicyEvidenceAsync(ct)) throw Recovery();
            // Reserve before DDL. EF creates its history/lock before transactional
            // DDL; only an empty reserved first initialization is resumable.
            await core.RecordGroupPolicyOwnershipAsync(false, ct);
            await db.Database.MigrateAsync(ct);
        }
        else if (applied.SetEquals(["202610240001_GroupIntent"]) && groupTables == 3)
        {
            await ValidateSchema(connection, false, ct);
            await db.Database.MigrateAsync(ct);
        }
        else if (groupTables != 4 || !known.SetEquals(applied)) throw Recovery();
        // No migration or lock acquisition for an already-current schema.
        await ValidateSchema(connection, true, ct);
        if (ownership?.Established != true) await core.RecordGroupPolicyOwnershipAsync(true, ct);
    }

    private static async Task ValidateSchema(DbConnection connection, bool current, CancellationToken ct)
    {
        string[] groups = ["Id", "Name", "NameKey", "Description", "PolicyJson", "IsSystem", "Revision"];
        await Columns(connection, "hub_policy_groups", current ? [..groups, "SettingsJson"] : groups, "Id", ct);
        await Columns(connection, "hub_policy_assignments", new[] { "UserId", "GroupId", "OverridesJson", "BaseJson", "Revision" }, "UserId", ct);
        await Columns(connection, "hub_policy_snapshots", new[] { "Id", "UserId", "CommandId", "BeforeJson", "AfterJson", "Outcome", "CreatedAt" }, "Id", ct);
        if (current) await Columns(connection, "hub_template_updates", ["Id", "GroupId", "GroupRevision", "UserId", "AssignmentRevision", "ActorId", "ApplyJellyfin", "SyncSeerr", "State", "Error", "Attempts", "Due"], "Id", ct);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_key_list('hub_policy_assignments')";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.GetString(2) != "hub_policy_groups" || reader.GetString(3) != "GroupId" ||
                reader.GetString(4) != "Id" || reader.GetString(6) != "RESTRICT" || await reader.ReadAsync(ct)) throw Recovery();
        }
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT count(*) FROM pragma_index_list('hub_policy_groups') WHERE name='IX_hub_policy_groups_NameKey' AND \"unique\"=1";
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) != 1) throw Recovery();
            cmd.CommandText = "PRAGMA index_info('IX_hub_policy_groups_NameKey')";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.GetString(2) != "NameKey" || await reader.ReadAsync(ct)) throw Recovery();
        }
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_key_check('hub_policy_assignments')";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct)) throw Recovery();
        }
    }

    private static async Task Columns(DbConnection connection, string table, string[] expected, string key, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA table_info('" + table + "')"; // Only fixed owner-controlled table names.
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var found = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct))
        {
            var name = reader.GetString(1);
            if (!found.Add(name) || !expected.Contains(name, StringComparer.Ordinal) ||
                reader.GetInt32(5) != (name == key ? 1 : 0) ||
                reader.GetString(2) != (name is "IsSystem" or "Revision" or "CreatedAt" or "GroupRevision" or "AssignmentRevision" or "Attempts" or "Due" or "ApplyJellyfin" or "SyncSeerr" ? "INTEGER" : "TEXT") ||
                reader.GetInt32(3) != (name == "Error" || name == "GroupId" && table == "hub_policy_assignments" ? 0 : 1)) throw Recovery();
        }
        if (!found.SetEquals(expected)) throw Recovery();
    }

    internal static JsonElement Fields(string text, bool complete = false)
    {
        try
        {
            if (text.Length > 65536) throw Recovery();
            var fields = JsonSerializer.Deserialize<JsonElement>(text, new JsonSerializerOptions { MaxDepth = 8 });
            _ = ManagedPolicy.Apply(new UserPolicy(), fields, allowLegacyRating: true);
            var versioned = fields.TryGetProperty(ManagedPolicy.VersionField, out _);
            if (fields.EnumerateObject().Any(x => x.Name != ManagedPolicy.VersionField && !ManagedPolicy.TemplateFields.Contains(x.Name, StringComparer.Ordinal)) ||
                complete && !versioned && fields.TryGetProperty("MaxParentalSubRating", out _) ||
                complete && fields.EnumerateObject().Count() != (versioned ? ManagedPolicy.TemplateFields.Length + 1 : ManagedPolicy.TemplateFields.Length - 1)) throw Recovery();
            return fields;
        }
        catch (Exception ex) when (ex is JsonException or HubException or InvalidOperationException or ArgumentException) { throw Recovery(); }
    }
    internal static void Validate(PolicyGroup group)
    {
        if (group.Id == Guid.Empty || group.Revision < 1 || group.Name.Length is < 1 or > 100 || group.Name != group.Name.Trim() ||
            group.Name.Any(char.IsControl) || group.NameKey != group.Name.ToUpperInvariant() || group.Description.Length > 1000) throw Recovery();
        Fields(group.PolicyJson);
        _ = Settings(group);
    }
    internal static void Validate(AccessTemplateSettings settings)
    {
        if (settings.Version != 1) throw new HubException("invalid_request", "Unsupported access template settings");
        if (settings.Seerr is { } desired) SeerrLifecycle.Validate(desired);
    }
    internal static AccessTemplateSettings Settings(PolicyGroup group)
    {
        try
        {
            using var doc = JsonDocument.Parse(group.SettingsJson);
            var fields = doc.RootElement.EnumerateObject().Select(field => field.Name).ToArray();
            if (fields.Length != 4 || !fields.ToHashSet(StringComparer.Ordinal).SetEquals(["Version", "AllowInvitationCreation", "Seerr", "SeerrAuthorizedBy"]))
                throw Recovery();
            var settings = doc.RootElement.Deserialize<AccessTemplateSettings>() ?? throw Recovery();
            Validate(settings);
            if (settings.Seerr is null ? settings.SeerrAuthorizedBy is not null : settings.SeerrAuthorizedBy.GetValueOrDefault() == Guid.Empty)
                throw Recovery();
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or HubException or InvalidOperationException) { throw Recovery(); }
    }
    internal static void Validate(PolicyAssignment assignment)
    {
        if (assignment.UserId == Guid.Empty || assignment.GroupId == Guid.Empty || assignment.Revision < 1) throw Recovery();
        Fields(assignment.BaseJson, true); Fields(assignment.OverridesJson);
    }
    internal static void Validate(PolicySnapshot snapshot)
    {
        if (snapshot.Id == Guid.Empty || snapshot.UserId == Guid.Empty || snapshot.CommandId == Guid.Empty || snapshot.CreatedAt < 0 ||
            snapshot.Outcome is not ("prepared" or "applied" or "administrator_skipped" or "remediation_pending")) throw Recovery();
        Fields(snapshot.BeforeJson, true); Fields(snapshot.AfterJson, true);
    }
}
