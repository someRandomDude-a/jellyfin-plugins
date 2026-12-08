using System.Security.Cryptography;
using System.Text;

namespace AccountHub.Core.Seerr;

public static class SeerrConnectionIdentity
{
    // Endpoint/key rotation is not instance identity. This is the same reviewed
    // owner/native/creation evidence as v1, with a versioned domain and no URL.
    public static string Stable(Guid ownerNative, string createdAt) =>
        "seerr-instance-v2:" + Hash("seerr-instance-v2\n" + ownerNative.ToString("N") + "\n" + createdAt);

    // Only an exact reconstruction proves equivalence of a published v1 hash.
    public static string Legacy(string canonicalUserEndpoint, Guid ownerNative, string createdAt) =>
        Hash(canonicalUserEndpoint + "\n" + ownerNative.ToString("N") + "\n" + createdAt);

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
