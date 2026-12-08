using System.Text.Json;
using AccountHub.Core.Seerr;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core;

/// <summary>Committed onboarding intent waits for discovery without claiming that Seerr succeeded.</summary>
public sealed class InvitationSeerrQueue(HubStore store, SeerrLifecycle seerr, IInvitationDirectory directory, TimeProvider clock, CommandGate commands)
{
    public async Task TickAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var entries = await store.ReadAsync((db, token) => db.InviteSeerrHandoffs.AsNoTracking()
            .Where(h => (h.State == "pending" || h.State == "dispatching") && h.Due <= now).OrderBy(h => h.Due).Take(10).ToArrayAsync(token), ct);
        foreach (var entry in entries)
        {
            if (entry.State == "dispatching")
            {
                var existing = (await seerr.StatusAsync(ct)).Jobs.SingleOrDefault(j => j.Id == entry.Id);
                await SetAsync(entry.Id, existing is null ? "blocked" : "transferred", existing is null ? "handoff_reconciliation_required" : null, ct);
                continue; // Never recreate a missing job after an uncertain cross-store transfer.
            }
            if (directory.Find(entry.ActorId) is not { Enabled: true, Administrator: true })
            {
                await SetAsync(entry.Id, "blocked", "seerr_actor_unauthorized", ct);
                continue;
            }
            try { await seerr.DiscoverAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                // Discovery is read-only; bounded exponential backoff with jitter, never retry an external write here.
                await SetAsync(entry.Id, "pending", "seerr_discovery_pending", ct);
                continue;
            }
            await SetAsync(entry.Id, "dispatching", null, ct);
            try
            {
                var desired = JsonSerializer.Deserialize<SeerrDesired>(entry.DesiredJson) ?? throw new HubException("invalid_request", "Saved Seerr policy unreadable");
                await seerr.EnqueueAsync(entry.Id, entry.ActorId, entry.UserId, desired, true, ct);
                await SetAsync(entry.Id, "transferred", null, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (HubException error) when (error.Code is "native_user_disabled" or "seerr_queue_full" or "seerr_discovery_required")
            {
                // These are explicit pre-admission rejections, not uncertain commits or external effects.
                await SetAsync(entry.Id, "pending", error.Code, ct);
            }
            catch { /* Dispatching is durable. Next tick inspects the job without resending an uncertain handoff. */ }
        }
    }
    private Task<bool> SetAsync(Guid id, string state, string? error, CancellationToken ct) => store.WriteAsync(async (db, token) =>
    {
        var row = await db.InviteSeerrHandoffs.SingleAsync(h => h.Id == id, token);
        row.State = state; row.Error = error;
        row.Attempts = Math.Min(row.Attempts + 1, 30);
        row.Due = clock.GetUtcNow().ToUnixTimeMilliseconds() + Math.Min(3600000L, 15000L * (1L << Math.Min(row.Attempts, 8))) + Random.Shared.Next(1000, 15000);
        return true;
    }, ct);

    public Task<object> StatusAsync(CancellationToken ct) => store.ReadAsync<object>(async (db, token) => new
    {
        items = await db.InviteSeerrHandoffs.AsNoTracking().OrderBy(h => h.Due).Take(100).Select(h => new { h.Id, h.UserId, h.State, h.Error, h.Attempts, h.Due }).ToArrayAsync(token)
    }, ct);

    public Task<long?> NextDueAsync(CancellationToken ct) => store.ReadAsync((db, token) => db.InviteSeerrHandoffs.AsNoTracking()
        .Where(h => h.State == "pending" || h.State == "dispatching").MinAsync(h => (long?)h.Due, token), ct);

    public async Task<JsonElement> ReauthorizeAsync(Guid actor, Guid command, long revision, Guid id,
        Func<CancellationToken, Task> authorize, CancellationToken ct)
    {
        var queued = false;
        var result = await commands.ExecuteAsync(actor, "invite.seerr.reauthorized", command, revision, new { id }, authorize, async (db, token) =>
        {
            if (directory.Find(actor) is not { Enabled: true, Administrator: true }) throw new HubException("forbidden", "Current native administrator required");
            var row = await db.InviteSeerrHandoffs.SingleOrDefaultAsync(h => h.Id == id, token) ?? throw new HubException("not_found", "Handoff missing");
            if (row.State != "blocked" || row.Error != "seerr_actor_unauthorized")
                throw new HubException("command_conflict", "Only an untransferred authorization block can be reauthorized; inspect existing Seerr jobs for uncertain work");
            row.ActorId = actor; row.State = "pending"; row.Error = null; row.Due = clock.GetUtcNow().ToUnixTimeMilliseconds();
            queued = true;
            return JsonSerializer.SerializeToElement(new { status = "queued" });
        }, ct);
        if (queued) store.SignalInvitationWork();
        return result;
    }
}
