using AccountHub.Core;
using AccountHub.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AccountHub.Tests;

public sealed class HubStateIntegrityTests
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task MissingCoreSingletonNeverResetsAnEstablishedInstallation(bool keepMarker)
    {
        await using var f=new StoreFixture();await f.InitializeAsync();
        await f.ExecuteSqlAsync("UPDATE hub_state SET Revision=17,AuditRetentionDays=60; DELETE FROM hub_state");
        var marker=Path.Combine(f.Paths.DataDirectory,"installation.id");
        if(!keepMarker)File.Delete(marker);
        using var reopened=f.Reopen();await Assert.ThrowsAsync<InvalidDataException>(()=>reopened.InitializeAsync());
        Assert.False(reopened.Ready);Assert.Equal("storage_recovery_required",reopened.FailureCode);
        await using var db=new SqliteConnection("Pooling=False;Data Source="+f.Paths.Database);await db.OpenAsync();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT count(*) FROM hub_state";Assert.Equal(0L,await cmd.ExecuteScalarAsync());
        Assert.Equal(keepMarker,File.Exists(marker));
    }

    [Fact]
    public async Task EmptyInterruptedFoundationResumesWithoutInventingPriorHistory()
    {
        await using var f=new StoreFixture();Directory.CreateDirectory(f.Paths.DataDirectory);
        var options=new DbContextOptionsBuilder<AccountHubDbContext>().UseSqlite("Pooling=False;Data Source="+f.Paths.Database).Options;
        await using(var db=new AccountHubDbContext(options))await db.Database.MigrateAsync();
        Assert.False(File.Exists(Path.Combine(f.Paths.DataDirectory,"installation.id")));
        await f.InitializeAsync();Assert.True(f.Store.Ready);
        var state=await f.Store.ReadAsync(async(db,ct)=>(await db.State.FindAsync([1],ct))!);
        Assert.Equal(0,state.Revision);Assert.Equal(0,state.HeadSequence);Assert.Equal(0,state.CheckpointSequence);
    }
}
