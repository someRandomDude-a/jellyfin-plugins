using DeletionQueue.Infrastructure;

namespace DeletionQueue.Tests;

public sealed class EndpointCredentialTests
{
    [Theory]
    [InlineData("https://EXAMPLE.test:443/seerr/", "https://example.test/seerr", true)]
    [InlineData("https://example.test/seerr", "https://example.test/Seerr", false)]
    [InlineData("https://example.test/seerr", "https://other.test/seerr", false)]
    [InlineData("https://example.test/seerr", "http://example.test/seerr", false)]
    [InlineData("https://example.test/seerr", "https://example.test:8443/seerr", false)]
    [InlineData("", "https://example.test/seerr", false)]
    public void RetainingCredentialsRequiresSameCanonicalEndpoint(string saved,string candidate,bool expected)
        => Assert.Equal(expected,EndpointSafety.SameEndpoint(saved,new Uri(candidate)));
}
