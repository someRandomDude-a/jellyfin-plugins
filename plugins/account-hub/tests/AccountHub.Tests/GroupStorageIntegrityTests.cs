using System.Text.Json;
using AccountHub.Api;
using AccountHub.Core;
using AccountHub.Groups;
using Jellyfin.Plugin.UserManager.Services;
using MediaBrowser.Model.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace AccountHub.Tests;

public sealed class GroupStorageIntegrityTests
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    private sealed class Native : IGroupPolicyNative
    {
        public Guid Id { get; } = Guid.NewGuid();
        public UserPolicy Policy = new() { EnableRemoteAccess = true };
        public int Writes;
        public CancellationTokenSource? CancelAfterWrite;
        public UserPolicy Read(Guid id) => PolicyTools.Clone(Policy);
        public Task WriteManagedAsync(Guid actor, Guid id, JsonElement patch, CancellationToken ct)
        {
            Policy = ManagedPolicy.Apply(Policy, patch); Writes++;
            CancelAfterWrite?.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask;
        }
    }
    private static GroupPolicyService Service(StoreFixture f, Native native) => new(f.Paths, native, f.Store, f.Clock);
    private static async Task Enroll(GroupPolicyService service, Native native)
    {
        var group = Guid.NewGuid();
        await service.SaveGroupAsync(group, 0, "Restrictive group", "", Json(new { EnableRemoteAccess = false }));
        await service.AssignAsync(native.Id, 0, group, 1, Json(new { }));
        Assert.Equal("applied", Assert.Single(await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(native.Id, 1, 1)], "apply")).Status);
    }
    private static async Task Recovery(Func<Task> run) => Assert.Equal("group_storage_recovery_required", (await Assert.ThrowsAsync<HubException>(run)).Code);

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task LostEstablishedTablesNeverReinitializeWithOrWithoutHistory(bool dropHistory)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f, native); await Enroll(service, native);
        await f.ExecuteSqlAsync("DROP TABLE hub_policy_snapshots; DROP TABLE hub_policy_assignments; DROP TABLE hub_policy_groups;" + (dropHistory ? "DROP TABLE __HubGroupPolicyHistory;" : ""));
        await Recovery(() => service.GroupsAsync(0, 50)); await Recovery(() => Service(f, native).GroupsAsync(0, 50));
        Assert.True(f.Store.Ready); Assert.True((await f.Store.ReadGroupPolicyOwnershipAsync())!.Established); Assert.Equal(1, native.Writes);
        await using var db = service.Open(); Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*) AS Value FROM sqlite_master WHERE name LIKE 'hub_policy_%'").SingleAsync());
        Assert.True((await f.Store.VerifyAuditAsync()).Valid);
    }

    [Fact]
    public async Task MissingReferenceCannotBecomeBaselineDriftResetOrApply()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f, native); await Enroll(service, native);
        await f.ExecuteSqlAsync("PRAGMA foreign_keys=OFF; DELETE FROM hub_policy_groups;");
        await Recovery(() => service.DriftAsync(native.Id));
        await Recovery(() => service.PreviewAsync([new(native.Id, 1, 0)], mode: "reset"));
        await Recovery(() => service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(native.Id, 1, 0)], "apply"));
        Assert.False(native.Policy.EnableRemoteAccess); Assert.Equal(1, native.Writes);
        await using var db = service.Open(); Assert.Single(await db.Assignments.ToArrayAsync()); Assert.Single(await db.Snapshots.ToArrayAsync());
    }

    [Theory]
    [InlineData("DROP TABLE hub_policy_snapshots;")]
    [InlineData("DELETE FROM __HubGroupPolicyHistory;")]
    [InlineData("INSERT INTO __HubGroupPolicyHistory VALUES('209901010001_Future','10.0.11');")]
    [InlineData("DROP INDEX IX_hub_policy_groups_NameKey;")]
    [InlineData("ALTER TABLE hub_policy_snapshots RENAME COLUMN BeforeJson TO LostBefore;")]
    public async Task PartialUnknownOrConstraintDamagedStorageRejectsWithoutNativeEffects(string damage)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f, native); await Enroll(service, native);
        await f.ExecuteSqlAsync(damage);
        await Recovery(() => Service(f, native).GroupsAsync(0, 50)); Assert.Equal(1, native.Writes); Assert.False(native.Policy.EnableRemoteAccess);
        Assert.True(f.Store.Ready); Assert.True((await f.Store.VerifyAuditAsync()).Valid);
    }

    [Theory]
    [InlineData("UPDATE hub_policy_assignments SET BaseJson='{}';", "drift")]
    [InlineData("UPDATE hub_policy_assignments SET OverridesJson='{\"IsAdministrator\":true}';", "drift")]
    [InlineData("UPDATE hub_policy_assignments SET OverridesJson='{\"$policyVersion\":99}';", "drift")]
    [InlineData("UPDATE hub_policy_assignments SET OverridesJson='{\"$policyVersion\":null}';", "drift")]
    [InlineData("UPDATE hub_policy_groups SET PolicyJson='{\"$policyVersion\":\"2\"}';", "group")]
    [InlineData("UPDATE hub_policy_groups SET PolicyJson='{\"$policyVersion\":2,\"MaxParentalRating\":17}';", "group")]
    [InlineData("UPDATE hub_policy_groups SET PolicyJson='{\"EnableRemoteAccess\":true,\"EnableRemoteAccess\":false}';", "group")]
    [InlineData("UPDATE hub_policy_groups SET Revision=0;", "group")]
    [InlineData("UPDATE hub_policy_snapshots SET BeforeJson='{}';", "snapshots")]
    [InlineData("UPDATE hub_policy_snapshots SET Outcome='invented';", "snapshots")]
    public async Task InvalidPersistedPoliciesAndSnapshotsAreNotPresentedOrApplied(string damage, string read)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f, native); await Enroll(service, native);
        await f.ExecuteSqlAsync(damage);
        await Recovery(async () => { if (read == "drift") await service.DriftAsync(native.Id); else if (read == "group") await service.GroupsAsync(0, 50); else await service.SnapshotsAsync(native.Id, 0, 50); });
        if (read != "snapshots")
        {
            var outcome = Assert.Single(await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(native.Id, 1, 1)], "apply"));
            Assert.Equal("group_storage_recovery_required", outcome.Status);
        }
        Assert.Equal(1, native.Writes); Assert.False(native.Policy.EnableRemoteAccess);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task PublishedSchemaAndInterruptedWitnessEnrollmentPreserveExistingIntent(bool reserved)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f, native);
        if (reserved) await f.Store.RecordGroupPolicyOwnershipAsync(false);
        // Published GroupIntent migration, not a second source-shaped DDL copy.
        await using (var db = service.Open())
        {
            foreach (var operation in new GroupIntentMigration().UpOperations.Cast<SqlOperation>())
                await db.Database.ExecuteSqlRawAsync(operation.Sql);
            var history = db.GetService<IHistoryRepository>();
            await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript());
            await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow("202610240001_GroupIntent", "10.0.11")));
            var publishedFields = ManagedPolicy.ProjectTemplate(native.Policy); publishedFields.Remove("MaxParentalSubRating");
            var group = Guid.NewGuid();
            var empty = "{}";
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO hub_policy_groups VALUES({group},'Published','PUBLISHED','',{empty},0,1)");
            db.Assignments.Add(new PolicyAssignment { UserId = native.Id, BaseJson = Json(publishedFields).GetRawText(), OverridesJson = "{\"EnableRemoteAccess\":false}" });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE hub_policy_assignments SET GroupId={group} WHERE UserId={native.Id}");
        }
        Assert.Equal(reserved ? false : (bool?)null, (await f.Store.ReadGroupPolicyOwnershipAsync())?.Established);
        var drift = await Service(f, native).DriftAsync(native.Id);
        Assert.False(drift.Desired.GetProperty("EnableRemoteAccess").GetBoolean()); Assert.Equal(1, drift.Revision);
        Assert.NotNull(drift.GroupId);
        var settings = JsonSerializer.Deserialize<AccessTemplateSettings>((await service.GroupAsync(drift.GroupId.Value)).SettingsJson);
        Assert.Equal(new AccessTemplateSettings(), settings);
        Assert.True((await f.Store.ReadGroupPolicyOwnershipAsync())!.Established); Assert.Equal(0, native.Writes);
        using var reopened = f.Reopen(); await reopened.InitializeAsync(); Assert.True((await reopened.ReadGroupPolicyOwnershipAsync())!.Established);
    }

    [Fact]
    public async Task EmptyReservedFirstInitializationResumesButEstablishedNeverDowngrades()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native();
        await f.Store.RecordGroupPolicyOwnershipAsync(false);
        await Service(f, native).EnsureReadyAsync(); await f.Store.RecordGroupPolicyOwnershipAsync(false);
        Assert.True((await f.Store.ReadGroupPolicyOwnershipAsync())!.Established); Assert.Equal(0, native.Writes);
    }

    [Fact]
    public async Task LegacyGroupClaimPreventsGuessingAnEmptyModuleIsNew()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native();
        await new ExternalCommandGate(f.Store, f.Clock).ExecuteAsync(Guid.NewGuid(), "group-policy.apply", Guid.NewGuid(), 0, new { }, (_, _) => Task.CompletedTask,
            _ => Task.FromResult(Json(new { status = "unknown", remediationPending = true })));
        await Recovery(() => Service(f, native).EnsureReadyAsync());
        Assert.Null(await f.Store.ReadGroupPolicyOwnershipAsync()); Assert.Equal(0, native.Writes);
    }

    [Theory]
    [InlineData("{\"version\":2,\"established\":true}")]
    [InlineData("{\"version\":1,\"established\":null}")]
    [InlineData("{\"version\":1,\"established\":true,\"established\":false}")]
    public async Task UnknownOrMalformedOwnershipIsNotReenrolled(string document)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var service = Service(f, native); await Enroll(service, native);
        var ciphertext = f.Store.Protection.CreateProtector("AccountHub.IntegrationSecret.v1", "internal.groupPolicyOwnership").Protect(document);
        await f.Store.ReadAsync(async (db, ct) => { var row = await db.Secrets.SingleAsync(x => x.Name == "internal.groupPolicyOwnership", ct); row.Ciphertext = ciphertext; await db.SaveChangesAsync(ct); return true; });
        await Recovery(() => service.GroupsAsync(0, 50));
        Assert.Equal(ciphertext, await f.Store.ReadAsync((db, ct) => db.Secrets.Where(x => x.Name == "internal.groupPolicyOwnership").Select(x => x.Ciphertext).SingleAsync(ct)));
        Assert.Equal(1, native.Writes); Assert.True(f.Store.Ready);
    }

    [Fact]
    public async Task CancellationAfterWriteKeepsPreparedSnapshotAndUncertainCommandAcrossRestart()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); using var canceled = new CancellationTokenSource();
        var native = new Native { CancelAfterWrite = canceled }; var service = Service(f, native);
        await service.AssignAsync(native.Id, 0, null, 0, Json(new { EnableRemoteAccess = false }));
        var actor = Guid.NewGuid(); var command = Guid.NewGuid();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ExternalCommandGate(f.Store, f.Clock).ExecuteAsync(actor, "group-policy.apply", command, 0, new { }, (_, _) => Task.CompletedTask,
            async ct => Json(await service.ApplyAsync(actor, command, [new(native.Id, 1)], "apply", ct: ct)), ct: canceled.Token));
        using var reopened = f.Reopen(); await reopened.InitializeAsync();
        var replay = await new ExternalCommandGate(reopened, f.Clock).ExecuteAsync(actor, "group-policy.apply", command, 0, new { }, (_, _) => throw new Exception("Must not consume proof"), _ => throw new Exception("Must not resend"));
        Assert.True(replay.GetProperty("remediationPending").GetBoolean()); Assert.Equal(1, native.Writes);
        await using var db = service.Open(); var snapshot = Assert.Single(await db.Snapshots.ToArrayAsync()); Assert.Equal("prepared", snapshot.Outcome);
        Assert.True(JsonDocument.Parse(snapshot.BeforeJson).RootElement.GetProperty("EnableRemoteAccess").GetBoolean());
        Assert.False(JsonDocument.Parse(snapshot.AfterJson).RootElement.GetProperty("EnableRemoteAccess").GetBoolean());
    }
}
