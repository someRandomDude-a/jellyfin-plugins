using System.Text.Json;
using AccountHub.Core;
using AccountHub.Core.Seerr;
using AccountHub.Seerr;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AccountHub.Tests;

public sealed class SeerrLifecycleTests
{
    private static readonly SeerrDesired Desired = new(32, new(10, 7), new(null, null));

    [Theory]
    [InlineData("""{"version":"3.5.2"}""")]
    [InlineData("""{"version":"v9.1.0","apiVersion":"v1"}""")]
    [InlineData("""{"version":"4.0.0","apiVersion":1}""")]
    public void V1StatusReportsBuildWithoutPinningIt(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(doc.RootElement.GetProperty("version").GetString(), SeerrUpstream.ValidateV1Status(doc.RootElement));
    }

    [Theory]
    [InlineData("""{"version":"3.5.2","apiVersion":2}""")]
    [InlineData("""{"version":"3.5.2","apiVersion":null}""")]
    [InlineData("""{"version":" "}""")]
    [InlineData("{}")]
    public void InvalidV1StatusBlocksLifecycle(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Throws<HubException>(() => SeerrUpstream.ValidateV1Status(doc.RootElement));
    }

    [Fact]
    public async Task ReadAndIdleTickDoNotUpdateSeerrStateButCommittedWorkWakesTheWorker()
    {
        using var f = new Fixture();
        await f.Discover();
        await using var db = new SqliteConnection("Pooling=False;Data Source=" + f.Paths.Database);
        await db.OpenAsync();
        using var count = db.CreateCommand();
        count.CommandText = """
            CREATE TABLE state_writes (writes INTEGER NOT NULL);
            INSERT INTO state_writes VALUES(0);
            CREATE TRIGGER count_state_updates AFTER UPDATE ON hub_seerr_schema
            BEGIN UPDATE state_writes SET writes=writes+1; END;
            """;
        await count.ExecuteNonQueryAsync();
        count.CommandText = "SELECT writes FROM state_writes";
        await f.Store.ReadAsync();
        await f.Service.TickAsync();
        Assert.Equal(0L, await count.ExecuteScalarAsync());

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var waiting = f.Service.WaitForWorkAsync(timeout.Token);
        Assert.False(waiting.IsCompleted);
        var id = Guid.NewGuid();
        await f.Service.EnqueueAsync(id, f.Actor, f.Id, Desired, true, timeout.Token);
        await waiting;
        Assert.Equal(1L, await count.ExecuteScalarAsync());
        Assert.Equal(id, Assert.Single((await f.Store.ReadAsync()).Jobs).Id);
    }

    [Fact]
    public async Task BulkLinkImportRequiresUniqueNativeEvidenceAndNeverCreatesSeerrAccounts()
    {
        using var f = new Fixture();
        f.Remote.Account = new(8, f.Id, 32, "created", "unrelated-display-name", Jellyfin: false);
        var missing = JsonSerializer.SerializeToElement(await f.Service.ImportVerifiedLinksAsync(f.Actor, null, default));
        Assert.Equal(0, missing.GetProperty("added").GetInt32());
        f.Remote.Account = f.Remote.Account with { Jellyfin = true };
        f.Remote.OtherAccount = f.Remote.Account with { Id = 9 };
        Assert.Equal(0, JsonSerializer.SerializeToElement(await f.Service.ImportVerifiedLinksAsync(f.Actor, null, default)).GetProperty("added").GetInt32());
        f.Remote.OtherAccount = null;
        var owner = JsonSerializer.SerializeToElement(await f.Service.ImportVerifiedLinksAsync(f.Actor, f.Id, default));
        Assert.Equal(0, owner.GetProperty("added").GetInt32());
        Assert.Equal(1, JsonSerializer.SerializeToElement(await f.Service.ImportVerifiedLinksAsync(f.Actor, null, default)).GetProperty("added").GetInt32());
        Assert.Equal(1, JsonSerializer.SerializeToElement(await f.NewService().ImportVerifiedLinksAsync(f.Actor, null, default)).GetProperty("unchanged").GetInt32());
        Assert.Equal(f.Id, Assert.Single((await f.Store.ReadAsync()).Links).UserId);
        Assert.Equal(0, f.Remote.Imports + f.Remote.Applies + f.Remote.Deletes);
    }

    [Fact]
    public async Task LostPolicyWriteIsReconciledReadOnlyAfterRestart()
    {
        using var f = new Fixture(); await f.Link();
        var job = await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, false, default);
        f.Remote.ApplyFailure = true;
        await f.Service.TickAsync();
        Assert.True(Assert.Single((await f.Store.ReadAsync()).Jobs).PolicyAttempted);
        f.Clock.Advance();
        await f.NewService().TickAsync();
        Assert.Equal("seerr_policy_uncertain", Assert.Single((await f.Store.ReadAsync()).Jobs).Error);
        Assert.Equal(1, f.Remote.Applies);
        f.Remote.Policy = Desired;
        await f.NewService().RetryAsync(job.Id, default);
        await f.NewService().TickAsync();
        Assert.Equal("completed", Assert.Single((await f.Store.ReadAsync()).Jobs).State);
        Assert.Equal(1, f.Remote.Applies);
    }

    [Fact]
    public async Task PendingTemplateJobCannotProvisionAfterMembershipChanges()
    {
        using var f = new Fixture(); await f.Discover();
        var template = new TemplateAuthority();
        var service = new SeerrLifecycle(f.Store, f.Remote, f.Directory, f.Events, f.Clock, template);
        var job = await service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, true, default, Guid.NewGuid());
        template.Matches = false;
        await service.TickAsync();
        var saved = Assert.Single((await f.Store.ReadAsync()).Jobs);
        Assert.Equal(job.Id, saved.Id);
        Assert.Equal("seerr_template_changed", saved.Error);
        Assert.False(saved.ImportAttempted);
        Assert.Equal(0, f.Remote.Imports + f.Remote.Applies);
        Assert.Empty((await f.Store.ReadAsync()).Links);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task InheritedPolicyCommandReplayKeepsItsOriginalSnapshotAcrossRestart(bool provision)
    {
        using var f=new Fixture();await f.Link();await f.Store.UpdateAsync(s=>{s.Links[0]=s.Links[0] with{Desired=Desired};return true;});
        var command=Guid.NewGuid();var original=await f.Service.EnqueueAsync(command,f.Actor,f.Id,null,provision,default);
        await f.Store.UpdateAsync(s=>{s.Links[0]=s.Links[0] with{Desired=Desired with{Permissions=64}};return true;});
        var replay=await f.NewService().EnqueueAsync(command,f.Actor,f.Id,null,provision,default);
        Assert.Equal(original,replay);Assert.Equal(Desired,replay.Desired);Assert.True(replay.UsesLinkedDesired);
        Assert.Single((await f.Store.ReadAsync()).Jobs);Assert.Equal(0,f.Remote.Applies+f.Remote.Imports);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task ExplicitAndInheritedPolicyIntentsCannotShareACommandEvenWhenEffectivePolicyMatches(bool inherited)
    {
        using var f=new Fixture();await f.Link();await f.Store.UpdateAsync(s=>{s.Links[0]=s.Links[0] with{Desired=Desired};return true;});
        var command=Guid.NewGuid();await f.Service.EnqueueAsync(command,f.Actor,f.Id,inherited?null:Desired,false,default);
        var error=await Assert.ThrowsAsync<HubException>(()=>f.NewService().EnqueueAsync(command,f.Actor,f.Id,inherited?Desired:null,false,default));
        Assert.Equal("command_conflict",error.Code);Assert.Single((await f.Store.ReadAsync()).Jobs);Assert.Equal(0,f.Remote.Applies);
    }
    [Fact] public async Task LegacyUnknownPolicyIntentIsNotInventedAndOriginalJobStillExecutes()
    {
        using var f=new Fixture();await f.Link();var command=Guid.NewGuid();await f.Service.EnqueueAsync(command,f.Actor,f.Id,Desired,false,default);
        await using(var db=new SqliteConnection("Pooling=False;Data Source="+f.Paths.Database))
        {
            await db.OpenAsync();using var cmd=db.CreateCommand();cmd.CommandText="UPDATE hub_seerr_schema SET version=1,state=json_remove(state,'$.format','$.jobs[0].usesLinkedDesired')";await cmd.ExecuteNonQueryAsync();
        }
        var error=await Assert.ThrowsAsync<HubException>(()=>f.NewService().EnqueueAsync(command,f.Actor,f.Id,Desired,false,default));Assert.Equal("command_conflict",error.Code);
        await f.NewService().TickAsync();var saved=Assert.Single((await f.Store.ReadAsync()).Jobs);
        Assert.Equal(command,saved.Id);Assert.Equal(Desired,saved.Desired);Assert.Equal("completed",saved.State);Assert.Equal(1,f.Remote.Applies);
    }
    [Fact] public async Task LegacyNullEffectivePolicyProvesNullRequestIntentWithoutGuessing()
    {
        using var f=new Fixture();await f.Discover();var command=Guid.NewGuid();await f.Service.EnqueueAsync(command,f.Actor,f.Id,null,true,default);
        await using(var db=new SqliteConnection("Pooling=False;Data Source="+f.Paths.Database))
        {
            await db.OpenAsync();using var cmd=db.CreateCommand();cmd.CommandText="UPDATE hub_seerr_schema SET version=1,state=json_remove(state,'$.format','$.jobs[0].usesLinkedDesired')";await cmd.ExecuteNonQueryAsync();
        }
        var replay=await f.NewService().EnqueueAsync(command,f.Actor,f.Id,null,true,default);
        Assert.Equal(command,replay.Id);Assert.Null(replay.Desired);Assert.Single((await f.Store.ReadAsync()).Jobs);Assert.Equal(0,f.Remote.Imports);
    }
    [Theory] [InlineData("table")] [InlineData("row")] [InlineData("schema")]
    public async Task EstablishedOptionalSeerrFailureDoesNotDisableHubOrRecreateModuleState(string damage)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var revision = await f.Store.ReadAsync(async (db, ct) => (await db.State.FindAsync([1], ct))!.Revision);
        await f.ExecuteSqlAsync(damage switch
        {
            "table" => "DROP TABLE hub_seerr_schema",
            "row" => "DELETE FROM hub_seerr_schema",
            _ => "UPDATE hub_seerr_schema SET version=999"
        });
        using var reopened = f.Reopen(); await reopened.InitializeAsync();
        Assert.True(reopened.Ready);
        Assert.Equal(revision, await reopened.ReadAsync(async (db, ct) => (await db.State.FindAsync([1], ct))!.Revision));
        using var seerr = new SeerrStore(f.Paths);
        var error = await Assert.ThrowsAsync<HubException>(() => seerr.ReadAsync());
        Assert.Equal(damage == "schema" ? "seerr_schema_incompatible" : "seerr_storage_recovery_required", error.Code);
        await using var db = new SqliteConnection("Pooling=False;Data Source=" + f.Paths.Database); await db.OpenAsync(); using var cmd = db.CreateCommand();
        cmd.CommandText = damage == "table" ? "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='hub_seerr_schema'" : damage == "row" ? "SELECT count(*) FROM hub_seerr_schema" : "SELECT version FROM hub_seerr_schema WHERE id=1";
        Assert.Equal(damage == "schema" ? 999L : 0L, await cmd.ExecuteScalarAsync());
    }
    [Theory] [InlineData(2)] [InlineData(3)] [InlineData(999)]
    public async Task UnpublishedOrFutureFormatsAreRejectedWithoutRewritingOriginalState(int revision)
    {
        using var f = new Fixture(); await f.Link();
        await f.Service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id);
        await using var db = new SqliteConnection("Data Source=" + f.Paths.Database); await db.OpenAsync();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE hub_seerr_schema SET version=$version,state=json_remove(state,'$.format')";
        cmd.Parameters.AddWithValue("$version", revision); await cmd.ExecuteNonQueryAsync();
        cmd.CommandText = "SELECT state FROM hub_seerr_schema WHERE id=1";
        var original = (string)(await cmd.ExecuteScalarAsync())!;
        Assert.Equal("seerr_schema_incompatible", (await Assert.ThrowsAsync<HubException>(() => f.Store.ReadAsync())).Code);
        Assert.Equal(original, await cmd.ExecuteScalarAsync());
        cmd.CommandText = "SELECT version FROM hub_seerr_schema WHERE id=1";
        Assert.Equal((long)revision, await cmd.ExecuteScalarAsync());
        Assert.Equal(0, f.Remote.Deletes + f.Remote.Imports + f.Remote.Applies);
    }
    [Fact]
    public async Task ConsolidatedMigrationRollsBackOnFailureAndPreservesOriginalJobsOnRestart()
    {
        using var f = new Fixture(); await f.Link();
        var job = (await f.Service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id))!;
        await f.Store.UpdateAsync(s => { s.Jobs.Single().Attempts = 1; return true; });
        await using var db = new SqliteConnection("Data Source=" + f.Paths.Database); await db.OpenAsync();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE hub_seerr_schema SET version=1,state=json_remove(state,'$.format','$.jobs[0].deleteAttempted')";
        await cmd.ExecuteNonQueryAsync();
        cmd.CommandText = "SELECT state FROM hub_seerr_schema WHERE id=1";
        var original = (string)(await cmd.ExecuteScalarAsync())!;
        await Assert.ThrowsAsync<IOException>(() => f.Store.UpdateAsync<bool>(_ => throw new IOException("synthetic precommit failure")));
        Assert.Equal(original, await cmd.ExecuteScalarAsync());
        cmd.CommandText = "SELECT version FROM hub_seerr_schema WHERE id=1"; Assert.Equal(1L, await cmd.ExecuteScalarAsync());
        using var reopened = new SeerrStore(f.Paths);
        var saved = await reopened.ReadAsync(); var migrated = Assert.Single(saved.Jobs);
        Assert.Equal("account-hub.seerr.v2", saved.Format); Assert.Equal(job.Id, migrated.Id);
        Assert.Equal(job.Fingerprint, migrated.Fingerprint); Assert.Equal(job.SeerrId, migrated.SeerrId);
        Assert.True(migrated.DeleteAttempted); Assert.Equal(1, migrated.Attempts);
        Assert.Equal(2L, await cmd.ExecuteScalarAsync());
        Assert.Equal(0, f.Remote.Deletes + f.Remote.Imports + f.Remote.Applies);
    }
    [Theory] [InlineData("command")] [InlineData("actor")] [InlineData("target")]
    public async Task EmptyJobIdentifiersCannotEnterDurableQueue(string empty)
    {
        using var f = new Fixture(); await f.Discover();
        var error = await Assert.ThrowsAsync<HubException>(() => f.Service.EnqueueAsync(empty == "command" ? Guid.Empty : Guid.NewGuid(), empty == "actor" ? Guid.Empty : f.Actor, empty == "target" ? Guid.Empty : f.Id, null, true, default));
        Assert.Equal("invalid_request", error.Code); Assert.Empty((await f.Store.ReadAsync()).Jobs);
    }
    [Fact]
    public async Task UncertainAbsentAccountDoesNotStarveIndependentJobs()
    {
        using var f = new Fixture(); await f.Discover();
        var absent = Guid.NewGuid();
        await f.Store.UpdateAsync(s =>
        {
            s.Links.Add(new(absent, 9, "instance", "created", null));
            s.Jobs.Add(new() { Id = Guid.NewGuid(), UserId = absent, Kind = "provision", State = "cancelled", ImportAttempted = true, Fingerprint = "instance" });
            return true;
        });
        var current = await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, null, true, default);
        await f.Service.TickAsync();
        Assert.Equal(1, f.Remote.Imports); Assert.Equal(0, f.Remote.Deletes);
        var jobs = (await f.Store.ReadAsync()).Jobs;
        Assert.Equal(2, jobs.Count);
        Assert.Equal("completed", jobs.Single(j => j.Id == current.Id).State);
        Assert.Equal("cancelled", jobs.Single(j => j.UserId == absent).State);
    }
    [Theory] [InlineData(1)] [InlineData(2)]
    public async Task ProvenLegacyIdentityUpgradePreservesUncertainJobAndAuditAcrossRestart(int revision)
    {
        using var f = new Fixture(); await f.Link();
        var job = (await f.Service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id))!;
        f.Directory.User = null; f.Remote.DeleteFailure = true;
        await f.Service.TickAsync(); f.Clock.Advance(); await f.Service.TickAsync();
        var before = await f.Store.ReadAsync();
        var original = Assert.Single(before.Jobs);
        await using (var db = new SqliteConnection("Data Source=" + f.Paths.Database))
        {
            await db.OpenAsync(); using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE hub_seerr_schema SET version=$version"; cmd.Parameters.AddWithValue("$version", revision);
            await cmd.ExecuteNonQueryAsync();
        }
        var stable = SeerrConnectionIdentity.Stable(f.Actor, "2026-01-01T00:00:00Z");
        f.Remote.Capabilities = f.Remote.Capabilities with { Fingerprint = stable, LegacyFingerprint = "instance" };
        await f.NewService().DiscoverAsync();
        using var reopened = new SeerrStore(f.Paths);
        var saved = await reopened.ReadAsync();
        Assert.Equal(original with { Fingerprint = stable }, Assert.Single(saved.Jobs));
        Assert.Equal(Assert.Single(before.Links) with { Fingerprint = stable }, Assert.Single(saved.Links));
        Assert.Equal(before.AuditOutbox, saved.AuditOutbox);
        await f.Service.RetryAsync(job.Id, default); await f.NewService().TickAsync();
        Assert.Equal(1, f.Remote.Deletes);
        Assert.Equal("seerr_delete_uncertain", Assert.Single((await f.Store.ReadAsync()).Jobs).Error);
    }
    [Fact]
    public async Task UnprovenLegacyIdentityIsNotReboundOrDispatched()
    {
        using var f = new Fixture(); await f.Link();
        await f.Service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id); f.Directory.User = null;
        var before = Assert.Single((await f.Store.ReadAsync()).Links);
        f.Remote.Capabilities = f.Remote.Capabilities with { Fingerprint = SeerrConnectionIdentity.Stable(f.Actor, "created"), LegacyFingerprint = "different-legacy-instance" };
        await f.Service.DiscoverAsync(); await f.Service.TickAsync();
        Assert.Equal(before, Assert.Single((await f.Store.ReadAsync()).Links));
        Assert.Equal("instance", Assert.Single((await f.Store.ReadAsync()).Jobs).Fingerprint);
        Assert.Equal("seerr_connection_changed", Assert.Single((await f.Store.ReadAsync()).Jobs).Error);
        Assert.Equal(0, f.Remote.Deletes);
    }
    [Fact]
    public async Task StableIdentitySurvivesEndpointChangeButNotOwnerInstanceChange()
    {
        using var f = new Fixture();
        var stable = SeerrConnectionIdentity.Stable(f.Actor, "created");
        var old = SeerrConnectionIdentity.Legacy("https://old.test/api/v1/user", f.Actor, "created");
        var moved = SeerrConnectionIdentity.Legacy("https://new.test/api/v1/user", f.Actor, "created");
        Assert.NotEqual(old, moved);
        Assert.NotEqual(stable, SeerrConnectionIdentity.Stable(Guid.NewGuid(), "created"));
        Assert.NotEqual(stable, SeerrConnectionIdentity.Stable(f.Actor, "recreated"));
        f.Remote.Capabilities = f.Remote.Capabilities with { Fingerprint = stable, LegacyFingerprint = old };
        await f.Link();
        await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, false, default);
        f.Remote.Capabilities = f.Remote.Capabilities with { LegacyFingerprint = moved };
        await f.NewService().TickAsync();
        Assert.Equal(1, f.Remote.Applies);
        Assert.Equal("completed", Assert.Single((await f.Store.ReadAsync()).Jobs).State);
    }
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task ReplacementCommandsAndUnlinkCannotBypassUncertainEffect(bool deletion, bool cancel)
    {
        using var f = new Fixture();
        SeerrJob job;
        if (deletion)
        {
            await f.Link();
            job = (await f.Service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id))!;
            f.Directory.User = null; f.Remote.DeleteFailure = true;
        }
        else
        {
            await f.Discover(); f.Remote.ImportFailure = true;
            job = await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, true, default);
        }
        await f.Service.TickAsync(); f.Clock.Advance(); await f.NewService().TickAsync();
        if (cancel) await f.Service.CancelAsync(job.Id, default);
        var service = f.NewService();
        var error = deletion
            ? await Assert.ThrowsAsync<HubException>(() => service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id))
            : await Assert.ThrowsAsync<HubException>(() => service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, true, default));
        Assert.Equal("seerr_effect_uncertain", error.Code);
        Assert.Equal("seerr_effect_uncertain", (await Assert.ThrowsAsync<HubException>(() => service.UnlinkAsync(f.Id, default))).Code);
        await service.RetryAsync(job.Id, default); await service.TickAsync();
        Assert.Equal(1, f.Remote.Imports + f.Remote.Deletes);
        Assert.Single((await f.Store.ReadAsync()).Jobs);
    }
    [Fact]
    public async Task DeletionCommandReplayBindsActorTargetAndOperation()
    {
        using var f = new Fixture(); await f.Link();
        var command = Guid.NewGuid();
        var original = await f.Service.PrepareDeletionAsync(command, f.Actor, f.Id);
        Assert.Equal(original, await f.Service.PrepareDeletionAsync(command, f.Actor, f.Id));
        Assert.Equal("command_conflict", (await Assert.ThrowsAsync<HubException>(() => f.Service.PrepareDeletionAsync(command, Guid.NewGuid(), f.Id))).Code);
        Assert.Equal("command_conflict", (await Assert.ThrowsAsync<HubException>(() => f.Service.PrepareDeletionAsync(command, f.Actor, Guid.NewGuid()))).Code);
        Assert.Single((await f.Store.ReadAsync()).Jobs);
        using var other = new Fixture(); await other.Discover();
        await other.Service.EnqueueAsync(command, other.Actor, other.Id, Desired, true, default);
        Assert.Equal("command_conflict", (await Assert.ThrowsAsync<HubException>(() => other.Service.PrepareDeletionAsync(command, other.Actor, other.Id))).Code);
    }
    [Fact]public async Task MissingEstablishedModuleTableNeverBecomesFreshState(){
        using var f=new Fixture();await f.Discover();
        File.WriteAllText(Path.Combine(f.Paths.DataDirectory,"installation.id"),"fixture-installed");
        await using(var db=new SqliteConnection("Data Source="+f.Paths.Database)){
            await db.OpenAsync();using var cmd=db.CreateCommand();cmd.CommandText="DROP TABLE hub_seerr_schema";await cmd.ExecuteNonQueryAsync();
        }
        Assert.Equal("seerr_storage_recovery_required",(await Assert.ThrowsAsync<HubException>(()=>f.Store.ReadAsync())).Code);
    }
    [Fact]public async Task MissingEstablishedSingletonFailsClosedWithoutRecreatingClaims(){
        using var f=new Fixture();await f.Discover();
        await using(var db=new SqliteConnection("Data Source="+f.Paths.Database)){
            await db.OpenAsync();using var cmd=db.CreateCommand();cmd.CommandText="DELETE FROM hub_seerr_schema";await cmd.ExecuteNonQueryAsync();
        }
        Assert.Equal("seerr_storage_recovery_required",(await Assert.ThrowsAsync<HubException>(()=>f.Store.ReadAsync())).Code);
        await using var check=new SqliteConnection("Data Source="+f.Paths.Database);await check.OpenAsync();
        using var count=check.CreateCommand();count.CommandText="SELECT count(*) FROM hub_seerr_schema";Assert.Equal(0L,await count.ExecuteScalarAsync());
    }
    [Fact] public async Task AmbiguousDeleteSurvivesRestartAndManualRetryOnlyReconciles()
    {
        using var f=new Fixture();await f.Link();
        var job=await f.Service.PrepareDeletionAsync(Guid.NewGuid(),f.Actor,f.Id);
        f.Directory.User=null;f.Remote.DeleteFailure=true;
        await f.Service.TickAsync();Assert.Equal(1,f.Remote.Deletes);
        Assert.True(Assert.Single((await f.Store.ReadAsync()).Jobs).DeleteAttempted);
        f.Clock.Advance();await f.NewService().TickAsync();
        Assert.Equal("seerr_delete_uncertain",Assert.Single((await f.Store.ReadAsync()).Jobs).Error);
        await f.Service.RetryAsync(job!.Id,default);await f.NewService().TickAsync();
        Assert.Equal(1,f.Remote.Deletes);
        f.Remote.Account=null;
        await f.Service.RetryAsync(job.Id,default);await f.NewService().TickAsync();
        Assert.Equal("completed",Assert.Single((await f.Store.ReadAsync()).Jobs).State);
        Assert.Equal(1,f.Remote.Deletes);
    }
    [Fact] public async Task LegacyDeleteAttemptsMigrateToUncertaintyWithoutLosingIdentity()
    {
        using var f=new Fixture();await f.Link();
        var job=await f.Service.PrepareDeletionAsync(Guid.NewGuid(),f.Actor,f.Id);
        await f.Store.UpdateAsync(s=>{s.Jobs.Single().Attempts=1;return true;});
        await using(var db=new SqliteConnection("Data Source="+f.Paths.Database)){
            await db.OpenAsync();using var cmd=db.CreateCommand();cmd.CommandText="UPDATE hub_seerr_schema SET version=1";await cmd.ExecuteNonQueryAsync();
        }
        var migrated=Assert.Single((await f.Store.ReadAsync()).Jobs);
        Assert.Equal(job!.Id,migrated.Id);Assert.True(migrated.DeleteAttempted);
        f.Directory.User=null;await f.NewService().TickAsync();Assert.Equal(0,f.Remote.Deletes);
        Assert.Equal("seerr_delete_uncertain",Assert.Single((await f.Store.ReadAsync()).Jobs).Error);
    }
    [Theory]
    [InlineData("missing",true)] [InlineData("disabled",true)] [InlineData("demoted",true)]
    [InlineData("missing",false)] [InlineData("disabled",false)] [InlineData("demoted",false)]
    public async Task DispatchRejectsLostInitiatingAdministrator(string change,bool provision)
    {
        using var f = new Fixture();
        if(provision) await f.Discover(); else await f.Link();
        await f.Service.EnqueueAsync(Guid.NewGuid(),f.Actor,f.Id,Desired,provision,default);
        f.Directory.Actor=change switch{
            "missing"=>null,
            "disabled"=>f.Directory.Actor! with{Disabled=true},
            _=>f.Directory.Actor! with{Administrator=false}
        };
        await f.NewService().TickAsync();
        Assert.Equal(0,f.Remote.Imports);Assert.Equal(0,f.Remote.Applies);
        var job=Assert.Single((await f.Store.ReadAsync()).Jobs);
        Assert.Equal("blocked",job.State);Assert.Equal("seerr_actor_unauthorized",job.Error);
    }
    [Fact] public async Task NativeDeletionFollowupDoesNotDependOnSurvivingActor()
    {
        using var f=new Fixture();await f.Link();
        await f.Service.PrepareDeletionAsync(Guid.NewGuid(),f.Actor,f.Id);
        f.Directory.User=null;f.Directory.Actor=null;
        await f.NewService().TickAsync();
        Assert.Equal(1,f.Remote.Deletes);
        Assert.Equal("completed",Assert.Single((await f.Store.ReadAsync()).Jobs).State);
    }
    [Fact] public async Task ProvisionUsesNativeIdentityAndUpstreamDefaultsWithoutInventingPolicy()
    {
        using var f = new Fixture(); await f.Discover();
        await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, null, true, default); await f.Service.TickAsync();
        Assert.Equal(1, f.Remote.Imports); Assert.Equal(0, f.Remote.Applies);
        var state = await f.Store.ReadAsync(); Assert.Equal(f.Id, Assert.Single(state.Links).UserId); Assert.Equal("completed", Assert.Single(state.Jobs).State);
    }
    [Fact] public async Task UncertainImportSurvivesRestartAndManualRetryNeverCreatesAgain()
    {
        using var f = new Fixture(); await f.Discover(); f.Remote.ImportFailure = true;
        var job = await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, true, default); await f.Service.TickAsync();
        Assert.True(Assert.Single((await f.Store.ReadAsync()).Jobs).ImportAttempted);
        f.Clock.Advance(); var restarted = f.NewService(); await restarted.TickAsync();
        Assert.Equal("seerr_create_uncertain", Assert.Single((await f.Store.ReadAsync()).Jobs).Error);
        await restarted.RetryAsync(job.Id, default); await restarted.TickAsync(); Assert.Equal(1, f.Remote.Imports);
    }
    [Fact] public async Task LostImportResponseRecoversOnlyWithImmutableIdentityEvidence()
    {
        using var f = new Fixture(); await f.Discover(); f.Remote.ImportFailure = true; f.Remote.CommitBeforeFailure = true;
        await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, true, default); await f.Service.TickAsync();
        f.Clock.Advance(); await f.NewService().TickAsync();
        Assert.Equal(1, f.Remote.Imports); Assert.Equal("completed", Assert.Single((await f.Store.ReadAsync()).Jobs).State); Assert.Equal(Desired, f.Remote.Policy);
    }
    [Fact] public async Task PersistedClaimIsNotReplayedBeforeLeaseExpiry()
    {
        using var f = new Fixture(); await f.Discover();
        var job = await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, null, true, default);
        await f.Store.UpdateAsync(s => { var j = s.Jobs.Single(); j.State = "running"; j.Due = f.Clock.GetUtcNow().ToUnixTimeMilliseconds() + 120000; j.Updated = f.Clock.GetUtcNow().ToUnixTimeMilliseconds(); j.ImportAttempted = true; return true; });
        await f.NewService().TickAsync(); Assert.Equal(0, f.Remote.Imports);
        f.Clock.Advance(); await f.NewService().TickAsync(); Assert.Equal(0, f.Remote.Imports); Assert.Equal("blocked", Assert.Single((await f.Store.ReadAsync()).Jobs).State);
    }
    [Fact] public async Task LinkRequiresImmutableEvidenceNotMatchingName()
    {
        using var f = new Fixture(); f.Remote.Account = new(8, Guid.NewGuid(), 32, "created", "native-name");
        var ex = await Assert.ThrowsAsync<HubException>(() => f.Service.LinkAsync(f.Id, 8, default)); Assert.Equal("seerr_identity_mismatch", ex.Code);
        Assert.Empty((await f.Store.ReadAsync()).Links);
    }
    [Theory] [InlineData(1, 32)] [InlineData(8, 2)]
    public async Task UpstreamOwnerAndAdminNeverLinkedOrMutated(int id, long permissions)
    {
        using var f = new Fixture(); f.Remote.Account = new(id, f.Id, permissions, "created");
        Assert.Equal("administrator_protected", (await Assert.ThrowsAsync<HubException>(() => f.Service.LinkAsync(f.Id, id, default))).Code);
        Assert.Equal(0, f.Remote.Applies + f.Remote.Deletes);
    }
    [Fact] public async Task NativeAdministratorIsRecheckedAtExecution()
    {
        using var f = new Fixture(); await f.Link();
        await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, false, default);
        f.Directory.User = f.Directory.User! with { Administrator = true }; await f.Service.TickAsync();
        Assert.Equal(0, f.Remote.Applies); Assert.Equal("administrator_protected", Assert.Single((await f.Store.ReadAsync()).Jobs).Error);
    }
    [Fact] public async Task NativeDisabledCannotProvision()
    {
        using var f = new Fixture(); await f.Discover(); f.Directory.User = f.Directory.User! with { Disabled = true };
        await Assert.ThrowsAsync<HubException>(() => f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, true, default)); Assert.Equal(0, f.Remote.Imports);
    }
    [Fact] public async Task DeleteIntentSurvivesRestartAndWaitsForNativeAbsence()
    {
        using var f = new Fixture(); await f.Link();
        await f.Service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id); await f.NewService().TickAsync(); Assert.Equal(0, f.Remote.Deletes);
        f.Directory.User = null; await f.NewService().TickAsync(); Assert.Equal(1, f.Remote.Deletes); Assert.Empty((await f.Store.ReadAsync()).Links);
    }
    [Fact] public async Task ExternalNativeDeletionIsReconciledUsingSavedLinkOnly()
    {
        using var f = new Fixture(); await f.Link(); f.Directory.User = null; await f.Service.TickAsync();
        Assert.Equal(1, f.Remote.Deletes); Assert.Equal("delete", Assert.Single((await f.Store.ReadAsync()).Jobs).Kind);
    }
    [Fact] public async Task MissingSeerrDeleteIsIdempotentCompletion()
    {
        using var f = new Fixture(); await f.Link(); await f.Service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id); f.Directory.User = null; f.Remote.Account = null;
        await f.Service.TickAsync(); Assert.Equal(0, f.Remote.Deletes); Assert.Equal("completed", Assert.Single((await f.Store.ReadAsync()).Jobs).State);
    }
    [Theory] [InlineData("connection")] [InlineData("native-id")] [InlineData("created-at")] [InlineData("admin")]
    public async Task ChangedDeletionTargetStopsForRemediation(string fault)
    {
        using var f = new Fixture(); await f.Link(); await f.Service.PrepareDeletionAsync(Guid.NewGuid(), f.Actor, f.Id); f.Directory.User = null;
        if (fault == "connection") f.Remote.Capabilities = f.Remote.Capabilities with { Fingerprint = "another-instance" };
        else if (fault == "native-id") f.Remote.Account = f.Remote.Account! with { NativeId = Guid.NewGuid() };
        else if (fault == "created-at") f.Remote.Account = f.Remote.Account! with { CreatedAt = "reused-id" };
        else f.Remote.Account = f.Remote.Account! with { Permissions = 2 };
        await f.Service.TickAsync(); Assert.Equal(0, f.Remote.Deletes); Assert.Equal("blocked", Assert.Single((await f.Store.ReadAsync()).Jobs).State); Assert.Single((await f.Store.ReadAsync()).Links);
    }
    [Fact] public async Task MissingLinkedAccountIsNotAutomaticallyRecreated()
    {
        using var f = new Fixture(); await f.Link(); await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, false, default); f.Remote.Account = null;
        await f.Service.TickAsync(); Assert.Equal(0, f.Remote.Imports); Assert.Equal("seerr_account_missing", Assert.Single((await f.Store.ReadAsync()).Jobs).Error);
    }
    [Fact] public async Task UnsafeUpstreamDefaultsCannotProvisionAnAdministrator()
    {
        using var f = new Fixture(); f.Remote.Capabilities = f.Remote.Capabilities with { DefaultPermissions = 2 }; await f.Discover();
        await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, null, true, default); await f.Service.TickAsync(); Assert.Equal(0, f.Remote.Imports);
    }
    [Fact] public async Task OutageHasBoundedDurableRetriesAndNoRawErrorStorage()
    {
        using var f = new Fixture(); await f.Discover(); f.Remote.Offline = true;
        await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, null, true, default);
        for (var i = 0; i < 12; i++) { await f.NewService().TickAsync(); f.Clock.Advance(); }
        var job = Assert.Single((await f.Store.ReadAsync()).Jobs); Assert.Equal(8, job.Attempts); Assert.Equal("failed", job.State); Assert.Equal("seerr_unavailable", job.Error); Assert.Equal(0, f.Remote.Imports);
    }
    [Fact] public async Task AuditDeliveryFailureDoesNotReplayEffectAndRetainsStableEventId()
    {
        using var f = new Fixture(); await f.Discover(); f.Events.Fail = true;
        await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, null, true, default);
        await Assert.ThrowsAsync<IOException>(() => f.Service.TickAsync()); var first = Assert.Single(f.Events.Entries);
        f.Events.Fail = false; await f.NewService().TickAsync(); Assert.Equal(first.EventId, f.Events.Entries.Last().EventId); Assert.Equal(1, f.Remote.Imports);
    }
    [Fact] public async Task DuplicateJobCommandIsIdempotentButDifferentActorConflicts()
    {
        using var f = new Fixture(); await f.Discover(); var id = Guid.NewGuid();
        await f.Service.EnqueueAsync(id, f.Actor, f.Id, Desired, true, default); await f.Service.EnqueueAsync(id, f.Actor, f.Id, Desired, true, default);
        Assert.Single((await f.Store.ReadAsync()).Jobs);
        Assert.Equal("command_conflict", (await Assert.ThrowsAsync<HubException>(() => f.Service.EnqueueAsync(id, Guid.NewGuid(), f.Id, Desired, true, default))).Code);
    }
    [Fact] public async Task AuditAcknowledgementCannotEraseConcurrentRetryAndCancellation()
    {
        using var f = new Fixture(); await f.Link();
        var job = await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, false, default);
        f.Remote.Account = null;
        f.Events.OnPublish = async () =>
        {
            f.Events.OnPublish = null;
            await f.Service.RetryAsync(job.Id, default);
            await f.Service.CancelAsync(job.Id, default);
        };
        await f.Service.TickAsync();
        Assert.Equal("blocked", Assert.Single(f.Events.Entries).State);
        var pending = Assert.Single((await f.Store.ReadAsync()).AuditOutbox);
        Assert.Equal("cancelled", pending.Event.State);
        Assert.NotEqual(f.Events.Entries[0].EventId, pending.Event.EventId);
        await f.NewService().TickAsync();
        Assert.Equal("cancelled", f.Events.Entries.Last().State);
        Assert.Empty((await f.Store.ReadAsync()).AuditOutbox);
    }
    [Fact] public async Task FailedAuditSnapshotSurvivesRetryBeforeRestart()
    {
        using var f = new Fixture(); await f.Link();
        var job = await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, false, default);
        f.Remote.Account = null; f.Events.Fail = true;
        await Assert.ThrowsAsync<IOException>(() => f.Service.TickAsync());
        var original = Assert.Single(f.Events.Entries);
        await f.Service.RetryAsync(job.Id, default);
        await f.Service.CancelAsync(job.Id, default);
        Assert.Equal(2, (await f.Store.ReadAsync()).AuditOutbox.Count);
        f.Events.Fail = false; await f.NewService().TickAsync();
        Assert.Equal(original, f.Events.Entries[1]);
        Assert.Equal("cancelled", f.Events.Entries[2].State);
        Assert.Empty((await f.Store.ReadAsync()).AuditOutbox);
    }
    [Fact] public async Task ActiveJobPreventsUnlinkOrConflictingDesiredState()
    {
        using var f = new Fixture(); await f.Link(); await f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, false, default);
        await Assert.ThrowsAsync<HubException>(() => f.Service.UnlinkAsync(f.Id, default));
        await Assert.ThrowsAsync<HubException>(() => f.Service.EnqueueAsync(Guid.NewGuid(), f.Actor, f.Id, Desired, false, default));
    }
    [Fact] public async Task NamedSchemaDoesNotChangeUserVersionAndRejectsFutureSchema()
    {
        using var f = new Fixture(); await f.Discover();
        await using var db = new SqliteConnection("Data Source=" + f.Paths.Database); await db.OpenAsync();
        var cmd = db.CreateCommand(); cmd.CommandText = "PRAGMA user_version"; Assert.Equal(0L, await cmd.ExecuteScalarAsync());
        cmd.CommandText = "UPDATE hub_seerr_schema SET version=999"; await cmd.ExecuteNonQueryAsync();
        Assert.Equal("seerr_schema_incompatible", (await Assert.ThrowsAsync<HubException>(() => f.Store.ReadAsync())).Code);
    }
    [Fact] public void QuotasAndPermissionsRejectUnknownDesiredPrivilegeAndInvalidBounds()
    {
        Assert.Throws<HubException>(() => SeerrLifecycle.Validate(Desired with { Permissions = 2 }));
        Assert.Throws<HubException>(() => SeerrLifecycle.Validate(Desired with { Permissions = 1L << 29 }));
        Assert.Throws<HubException>(() => SeerrLifecycle.Validate(Desired with { MovieQuota = new(4, null) }));
        Assert.Throws<HubException>(() => SeerrLifecycle.Validate(Desired with { MovieQuota = new(4, 366) }));
        SeerrLifecycle.Validate(Desired with { MovieQuota = new(0, 7) });
    }
    [Fact] public void QuotaProfilePreservesNativeProfileButNotArbitrarySecrets()
    {
        var profile = JsonSerializer.SerializeToElement(new { username = "native", email = "test", locale = "fr", watchlistSyncTv = true, apiKey = "SECRET", globalMovieQuotaLimit = 200 });
        var output = SeerrUpstream.PreserveQuotaProfile(profile, Desired);
        Assert.Equal("native", output.GetProperty("username").GetString()); Assert.True(output.GetProperty("watchlistSyncTv").GetBoolean());
        Assert.Equal(10, output.GetProperty("movieQuotaLimit").GetInt32()); Assert.Equal(JsonValueKind.Null, output.GetProperty("tvQuotaDays").ValueKind);
        Assert.DoesNotContain("SECRET", output.GetRawText()); Assert.False(output.TryGetProperty("globalMovieQuotaLimit", out _));
    }
    [Fact] public void RequestHistoryProjectionContainsNoRequesterOrCommenterIdentity()
    {
        var output = SeerrUpstream.ProjectRequests(JsonSerializer.SerializeToElement(new { results = new[] { new { id = 1, status = 2, type = "movie", createdAt = "date", requestedBy = new { email = "PRIVATE", username = "PRIVATE" }, modifiedBy = "PRIVATE", comments = "PRIVATE", media = new { title = "PRIVATE", requester = "PRIVATE" } } } }));
        Assert.DoesNotContain("PRIVATE", output.GetRawText()); Assert.DoesNotContain("requestedBy", output.GetRawText()); Assert.Equal(1, output.GetProperty("items").GetArrayLength());
    }
    [Fact] public void AmbiguousEnhancedDestinationsAreNotGuessed() => Assert.Null(SeerrConnectionDiscovery.ReadPublicConfiguration(new { JellyseerrEnabled = true, JellyseerrUrls = "https://one.example,https://two.example", JellyseerrApiKey = "PRIVATE" }));

    private sealed class Fixture : IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid(); public Guid Actor { get; } = Guid.NewGuid();
        public HubPaths Paths { get; } = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "opencode", "seerr-tests-" + Guid.NewGuid().ToString("N")));
        public readonly Clock Clock = new(); public readonly DirectoryFake Directory = new(); public readonly RemoteFake Remote = new(); public readonly EventsFake Events = new();
        public SeerrStore Store { get; } public SeerrLifecycle Service { get; }
        public Fixture() { Store = new(Paths); Directory.User = new(Id, "native-name", false, false); Directory.Actor = new(Actor, "admin", true, false); Remote.NativeId = Id; Service = NewService(); }
        public SeerrLifecycle NewService() => new(Store, Remote, Directory, Events, Clock);
        public Task Discover() => Service.DiscoverAsync();
        public async Task Link() { Remote.Account = new(8, Id, 32, "created"); await Service.LinkAsync(Id, 8, default); }
        public void Dispose() { Store.Dispose(); SqliteConnection.ClearAllPools(); if (System.IO.Directory.Exists(Paths.DataDirectory)) System.IO.Directory.Delete(Paths.DataDirectory, true); }
    }
    private sealed class Clock : TimeProvider { private DateTimeOffset now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => now; public void Advance() => now += TimeSpan.FromHours(3); }
    private sealed class TemplateAuthority : ISeerrTemplateAuthority
    {
        public bool Matches = true;
        public Task<bool> MatchesAsync(Guid templateId, Guid userId, SeerrDesired desired, CancellationToken ct) => Task.FromResult(Matches);
    }
    private sealed class DirectoryFake : ISeerrDirectory { public SeerrNativeUser? User, Actor; public SeerrNativeUser? Find(Guid id) => User?.Id == id ? User : Actor?.Id == id ? Actor : null; }
    private sealed class EventsFake : ISeerrEvents { public bool Fail; public Func<Task>? OnPublish; public readonly List<SeerrJobEvent> Entries = []; public async Task PublishAsync(SeerrJobEvent entry, CancellationToken ct) { Entries.Add(entry); if (OnPublish is not null) await OnPublish(); if (Fail) throw new IOException("secret upstream content"); } }
    private sealed class RemoteFake : ISeerrUpstream, ISeerrSession
    {
        public SeerrCapabilities Capabilities { get; set; } = new("instance", "3.5.1", 32, new(null, null), new(null, null), "override");
        public SeerrAccount? Account, OtherAccount; public Guid NativeId; public bool Offline, ImportFailure, CommitBeforeFailure, DeleteFailure, ApplyFailure; public int Imports, Applies, Deletes; public SeerrDesired Policy = Desired with { MovieQuota = new(null, null) };
        public Task<ISeerrSession> OpenAsync(CancellationToken ct) { if (Offline) throw new IOException("API KEY SECRET"); return Task.FromResult<ISeerrSession>(this); }
        public Task<SeerrAccount?> FindNativeAsync(Guid id, CancellationToken ct) => Task.FromResult(Account?.NativeId == id ? Account : null);
        public Task<SeerrAccount?> FindAsync(int id, CancellationToken ct) => Task.FromResult(Account?.Id == id ? Account : null);
        public Task<IReadOnlyList<SeerrAccount>> ListAccountsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SeerrAccount>>(new[] { Account, OtherAccount }.OfType<SeerrAccount>().ToArray());
        public Task ImportAsync(Guid id, CancellationToken ct) { Imports++; if (!ImportFailure || CommitBeforeFailure) Account = new(8, id, 32, "created"); if (ImportFailure) throw new IOException("uncertain import"); return Task.CompletedTask; }
        public Task<SeerrDesired> ReadDesiredAsync(int id, CancellationToken ct) => Task.FromResult(Policy);
        public Task ApplyAsync(int id, Guid nativeId, string createdAt, SeerrDesired desired, CancellationToken ct) { Applies++; if (ApplyFailure) throw new IOException("ambiguous policy write"); Policy = desired; return Task.CompletedTask; }
        public Task DeleteAsync(int id, Guid nativeId, string createdAt, CancellationToken ct) { Deletes++; if(DeleteFailure)throw new IOException("ambiguous delete"); Account = null; return Task.CompletedTask; }
        public Task<JsonElement> RequestsAsync(int id, int skip, int limit, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(new { items = Array.Empty<object>() }));
    }
}
