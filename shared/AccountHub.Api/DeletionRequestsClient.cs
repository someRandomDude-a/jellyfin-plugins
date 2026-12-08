using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace AccountHub.Api;

/// <summary>Rules submit requests; the owning queue alone resolves targets and executes deletion.</summary>
public sealed record AutomaticRemovalSubmission(Guid CommandId, Guid ActorId, Guid ItemId, string RuleId)
{
    public bool PreviewOnly { get; init; }
    public long? ConfigurationRevision { get; init; }
}
public sealed class DeletionRequestsClient(IServiceProvider services)
{
    public const string CollectionsServiceKey = "DeletionQueue.Collections.1";
    public bool CollectionMaintenanceAvailable => services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(CollectionsServiceKey) is not null;
    public async Task MaintainCollectionsAsync(CancellationToken ct) {
        var handler = services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(CollectionsServiceKey)
            ?? throw new InvalidOperationException("Deletion Queue collection maintenance is unavailable");
        _ = await handler("{}", ct);
    }
    public const string ServiceKey = "DeletionQueue.Automation.1";
    public bool Available => services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(ServiceKey) is not null;
    public async Task<JsonElement> SubmitAsync(AutomaticRemovalSubmission submission, CancellationToken ct)
    {
        var handler = services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(ServiceKey)
            ?? throw new InvalidOperationException("Deletion Queue is unavailable");
        using var document = JsonDocument.Parse(await handler(Contract.Serialize(submission), ct));
        return document.RootElement.Clone();
    }
}

public sealed record AutomaticRuleCheck(Guid ActorId, Guid ItemId, string RuleId)
{
    public long? ConfigurationRevision { get; init; }
}
/// <summary>Live fail-closed rule verification; absence never authorizes queue progression.</summary>
public sealed class AutomaticRuleValidationClient(IServiceProvider services)
{
    public const string ServiceKey = "AutomaticDeletionRequests.Validate.1";
    public async Task<bool> MatchesAsync(AutomaticRuleCheck request, CancellationToken ct) =>
        await EvaluateAsync(request, ct) == true;

    // A failed/old Boolean-only response is not evidence of a confirmed no-match.
    // Lifecycle callers must not withdraw an origin or expire a request on it.
    public async Task<bool?> EvaluateAsync(AutomaticRuleCheck request, CancellationToken ct) {
        var handler = services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(ServiceKey);
        if (handler is null) return null;
        try {
            using var response = JsonDocument.Parse(await handler(Contract.Serialize(request), ct));
            var root = response.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("matches", out var matches) ||
                matches.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            if (!root.TryGetProperty("evaluation", out var evaluation))
                return matches.ValueKind == JsonValueKind.True ? true : null;
            if (evaluation.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                evaluation.GetBoolean() != matches.GetBoolean()) return null;
            return evaluation.GetBoolean();
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }
}
