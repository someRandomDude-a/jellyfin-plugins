using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DeletionQueue.Api;

public sealed record ArrSettingsBody(Guid CommandId, ArrConnectionChange Connection);

[ApiController, Authorize, Route("DeletionQueue/admin/arr/{source}"), TypeFilter(typeof(QueueApiFilter)), RequestSizeLimit(16384)]
public sealed class ArrConnectionsController(QueueRuntime runtime, LiveIdentity identity, IArrClientFactory? clients = null) : ControllerBase
{
    private static ArrSource Source(string source) => source switch
    {
        "radarr" => ArrSource.Radarr, "sonarr" => ArrSource.Sonarr, _ => throw new QueueException("InvalidArrSource")
    };

    [HttpGet]
    public IActionResult Get(string source)
    {
        _ = identity.Caller(User, administrator: true);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(Status(runtime.Read().Arr.Get(Source(source))));
    }

    [HttpPut]
    public async Task<IActionResult> Save(string source, ArrSettingsBody body, CancellationToken ct = default)
    {
        var caller = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        var parsed = Source(source);
        if (body is null || body.CommandId == Guid.Empty || body.Connection is null) throw new QueueException("CommandIdRequired");
        var saved = runtime.Read().Arr.Get(parsed);
        var updated = ArrRemovalRules.Change(saved, body.Connection);
        // Turning removal off must work even if the saved service is unreachable.
        var revoking = saved.EffectsEnabled && !updated.EffectsEnabled && updated.BaseUrl == saved.BaseUrl &&
            updated.ApiKey == saved.ApiKey && updated.PathMappings.SequenceEqual(saved.PathMappings);
        if (!revoking)
        {
            using var client = CreateClient(parsed, updated);
            string version;
            try { version = await client.TestAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { throw new QueueException("ConnectionVerificationFailed"); }
            if (updated.EffectsEnabled && !client.EffectContractReviewed(version))
                throw new QueueException("ArrEffectContractUnreviewed");
        }
        ct.ThrowIfCancellationRequested();
        // The explicit provider-scoped save records authorization, not readiness.
        // The scheduled task still owns dispatch and the build-wide execution fence.
        var result = runtime.Write(body.CommandId, caller.Id.ToString("D"), "ArrConnectionChanged", state =>
        {
            _ = identity.Caller(User, administrator: true);
            if (state.Arr.Get(parsed).Revision != body.Connection.Revision) throw new QueueException("RevisionChanged");
            state.Arr.Set(parsed, updated);
            return Status(updated);
        });
        return Ok(result);
    }

    // Test connection only: this endpoint cannot unmonitor/delete or accept paths,
    // native identities, service IDs or credentials to forward to an arbitrary URL.
    [HttpPost("test")]
    public async Task<IActionResult> Test(string source, CancellationToken ct)
    {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        var parsed = Source(source);
        var saved = runtime.Read().Arr.Get(parsed);
        using var client = CreateClient(parsed, saved);
        var version = await client.TestAsync(ct);
        _ = identity.Caller(User, administrator: true);
        var current = runtime.Read().Arr.Get(parsed);
        if (current.Revision != saved.Revision) throw new QueueException("RevisionChanged");
        return Ok(new { working = true, source, version, readOnly = true, effectsConfigured = saved.EffectsEnabled,
             effectContractReviewed = client.EffectContractReviewed(version),
             executionIntegrated = QueueRuntime.DirectArrExecutionIntegrated });
    }

    private static ArrConnectionStatus Status(ArrConnectionSettings settings) =>
        ArrRemovalRules.Status(settings) with { ExecutionIntegrated = QueueRuntime.DirectArrExecutionIntegrated };

    private ArrClient CreateClient(ArrSource source, ArrConnectionSettings settings) =>
        clients?.Create(source, settings) ?? new(source, settings);
}
