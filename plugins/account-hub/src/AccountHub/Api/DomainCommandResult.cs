using System.Text.Json;
using AccountHub.Core;

namespace AccountHub.Api;

/// <summary>Classifies only the reviewed local domain adapter envelope, never grants authority.</summary>
public static class DomainCommandResult
{
    public static ExternalCommandOutcome Classify(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("httpStatus", out var status) ||
            status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out var http) || http is < 200 or > 599 ||
            !result.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("apiVersion", out var version) || version.ValueKind != JsonValueKind.String || version.GetString() != "1" ||
            !body.TryGetProperty("ok", out var ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return ExternalCommandOutcome.Uncertain;
        if (http is 401 or 403 && ok.ValueKind == JsonValueKind.False) return ExternalCommandOutcome.Denied;
        if (http == 429 && ok.ValueKind == JsonValueKind.False &&
            body.TryGetProperty("error", out var rejection) && rejection.ValueKind == JsonValueKind.Object &&
            rejection.TryGetProperty("code", out var reason) && reason.ValueKind == JsonValueKind.String &&
            reason.GetString() == "rate_limited") return ExternalCommandOutcome.Failed;
        if (http >= 500 || http is 408 or 429) return ExternalCommandOutcome.Uncertain;
        if (body.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
            error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
            code.GetString() is "remediation_pending" or "unknown" or "command_uncertain") return ExternalCommandOutcome.Uncertain;
        if (ok.ValueKind == JsonValueKind.False) return ExternalCommandOutcome.Failed;
        if (http >= 300 || !body.TryGetProperty("data", out var data) || data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return ExternalCommandOutcome.Uncertain;
        if (data.ValueKind == JsonValueKind.Object &&
            (data.TryGetProperty("remediationPending", out var pending) && pending.ValueKind == JsonValueKind.True ||
             data.TryGetProperty("status", out var state) && state.ValueKind == JsonValueKind.String && state.GetString() is "unknown" or "remediation_pending"))
            return ExternalCommandOutcome.Uncertain;
        return ExternalCommandOutcome.Succeeded;
    }
}
