using System.Text.Json;

namespace AccountHub.Core;

public static class SeerrCredentialBinding
{
    public static string Canonical(string endpoint)
    {
        if(!Uri.TryCreate(endpoint,UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https")||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0)
            throw new HubException("invalid_request","Use a valid Seerr endpoint without credentials, query or fragment");
        var value=uri.AbsoluteUri.TrimEnd('/');
        return value.EndsWith("/api/v1",StringComparison.Ordinal)?value[..^7]:value;
    }
    public static string Create(string endpoint)=>JsonSerializer.Serialize(new{version=1,endpoint=Canonical(endpoint)});
    public static bool Matches(string? binding,string? endpoint)
    {
        // Published unbound credentials stay protected but cannot be forwarded;
        // administrators must explicitly re-enter them for the current endpoint.
        if(binding is null||string.IsNullOrWhiteSpace(endpoint))return false;
        using var document=JsonDocument.Parse(binding);
        if(document.RootElement.GetProperty("version").GetInt32()!=1)throw new HubException("seerr_schema_incompatible","Unsupported credential endpoint binding");
        return string.Equals(document.RootElement.GetProperty("endpoint").GetString(),Canonical(endpoint),StringComparison.Ordinal);
    }
}
