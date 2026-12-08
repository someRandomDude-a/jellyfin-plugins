namespace AccountHub.Api;

/// <summary>In-process Account Hub provider for Seerr requester reads. The API key stays with Hub.</summary>
public static class SeerrRequesterContract
{
    // Func<CancellationToken, Task<(string BaseUrl, Func<string, int, CancellationToken, Task<JsonElement>> Read)?>>
    // Use framework types so independently loaded plugin packages agree on the service type.
    public const string ServiceKey = "AccountHub.SeerrRequester.1";
    public const string Movie = "movie";
    public const string Series = "series";
    public const string User = "user";
    public const string ServerId = "server-id";
    public const string Status = "status";
}
