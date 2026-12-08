using AccountHub.Core;
using Xunit;

namespace AccountHub.Tests;

public sealed class SeerrCredentialBindingTests
{
    [Theory]
    [InlineData("https://EXAMPLE.test:443/seerr/","https://example.test/seerr",true)]
    [InlineData("https://example.test/seerr/api/v1","https://example.test/seerr",true)]
    [InlineData("https://example.test/seerr","https://other.test/seerr",false)]
    [InlineData("https://example.test/seerr","https://example.test/Seerr",false)]
    [InlineData("https://example.test/seerr","http://example.test/seerr",false)]
    public void CredentialBindingsDistinguishCanonicalDestinations(string saved,string candidate,bool expected)
        => Assert.Equal(expected,SeerrCredentialBinding.Matches(SeerrCredentialBinding.Create(saved),candidate));
    [Fact]public void UnboundPublishedKeyIsNotForwardable()=>Assert.False(SeerrCredentialBinding.Matches(null,"https://example.test"));
    [Fact]public async Task KeyAndEndpointBindingCommitTogetherAndStayBoundAcrossRestart(){
        await using var f=new StoreFixture();await f.InitializeAsync();
        var service=new IntegrationSecretService(f.Store,new CommandGate(f.Store,f.Clock),f.Clock);
        var revision=await f.Store.ReadAsync(async(db,ct)=>(await db.State.FindAsync([1],ct))!.Revision);
        await service.ReplaceAsync(Guid.NewGuid(),Guid.NewGuid(),revision,"seerr.apiKey","synthetic-key",_=>Task.CompletedTask,endpoint:"https://one.test");
        Assert.Equal("synthetic-key",await f.Store.ReadBoundSeerrKeyAsync("https://one.test"));
        Assert.Null(await f.Store.ReadBoundSeerrKeyAsync("https://two.test"));
        using var reopened=f.Reopen();await reopened.InitializeAsync();
        Assert.Equal("synthetic-key",await reopened.ReadBoundSeerrKeyAsync("https://one.test"));
        Assert.Null(await reopened.ReadBoundSeerrKeyAsync("https://two.test"));
    }
}
