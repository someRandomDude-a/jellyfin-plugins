using AccountHub.Core;
using Xunit;

namespace AccountHub.Tests;

public sealed class InvitationOwnerTests
{
    [Fact]
    public async Task ClaimRequiresAuthorizationPersistsAndCannotBeReassigned()
    {
        await using var fixture = new StoreFixture();
        await fixture.InitializeAsync();
        var service = new InvitationOwnerService(fixture.Store, new CommandGate(fixture.Store, fixture.Clock), fixture.Clock);
        var owner = Guid.NewGuid();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ClaimAsync(owner, Guid.NewGuid(), 0, _ => throw new UnauthorizedAccessException()));
        Assert.Null(await service.ReadAsync());
        var command = Guid.NewGuid();
        await service.ClaimAsync(owner, command, 0, _ => Task.CompletedTask);
        await service.ClaimAsync(owner, command, 0, _ => throw new Exception("Completed command must not consume proof twice"));
        Assert.Equal(owner, await service.ReadAsync());
        await Assert.ThrowsAsync<HubException>(() => service.ClaimAsync(Guid.NewGuid(), Guid.NewGuid(), 1, _ => Task.CompletedTask));
        using var reopened = fixture.Reopen();
        await reopened.InitializeAsync();
        Assert.Equal(owner, await new InvitationOwnerService(reopened, new CommandGate(reopened, fixture.Clock), fixture.Clock).ReadAsync());
    }

    [Fact]
    public async Task CompetingClaimsCannotBothSucceed()
    {
        await using var fixture = new StoreFixture();
        await fixture.InitializeAsync();
        var service = new InvitationOwnerService(fixture.Store, new CommandGate(fixture.Store, fixture.Clock), fixture.Clock);
        async Task<bool> Claim(Guid actor)
        {
            try { await service.ClaimAsync(actor, Guid.NewGuid(), 0, _ => Task.CompletedTask); return true; }
            catch (HubException) { return false; }
        }
        var results = await Task.WhenAll(Claim(Guid.NewGuid()), Claim(Guid.NewGuid()));
        Assert.Single(results, success => success);
        Assert.NotNull(await service.ReadAsync());
    }

    [Fact]
    public async Task MissingOwnerRecordAfterClaimCannotBeClaimedAgain()
    {
        await using var fixture = new StoreFixture();
        await fixture.InitializeAsync();
        var service = new InvitationOwnerService(fixture.Store, new CommandGate(fixture.Store, fixture.Clock), fixture.Clock);
        await service.ClaimAsync(Guid.NewGuid(), Guid.NewGuid(), 0, _ => Task.CompletedTask);
        await fixture.ExecuteSqlAsync("DELETE FROM integration_secrets WHERE Name = 'invites.owner.v1'");
        var failure = await Assert.ThrowsAsync<HubException>(() => service.ReadAsync());
        Assert.Equal("owner_state_invalid", failure.Code);
        await Assert.ThrowsAsync<HubException>(() => service.ClaimAsync(Guid.NewGuid(), Guid.NewGuid(), 1, _ => Task.CompletedTask));
    }

    [Fact]
    public async Task OwnerMustMatchTheSingleDurableClaim()
    {
        await using var fixture = new StoreFixture();
        await fixture.InitializeAsync();
        var service = new InvitationOwnerService(fixture.Store, new CommandGate(fixture.Store, fixture.Clock), fixture.Clock);
        await service.ClaimAsync(Guid.NewGuid(), Guid.NewGuid(), 0, _ => Task.CompletedTask);
        await fixture.ExecuteSqlAsync("UPDATE command_results SET ActorUserId = '" + Guid.NewGuid() + "' WHERE Operation = 'invites.owner.claimed'");
        var failure = await Assert.ThrowsAsync<HubException>(() => service.ReadAsync());
        Assert.Equal("owner_state_invalid", failure.Code);
    }
}
