using System.Text.Json;
using AccountHub.Core.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core;

/// <summary>Durable, first-claim-only invitation owner. Authorization is supplied by the native host.</summary>
public sealed class InvitationOwnerService(HubStore store, CommandGate commands, TimeProvider clock)
{
    private const string Key = "invites.owner.v1";
    private sealed record OwnerRecord(int Version, Guid UserId);

    public async Task<Guid?> ReadAsync(CancellationToken ct = default)
    {
        var state = await store.ReadAsync(async (db, token) => new
        {
            Secret = await db.Secrets.AsNoTracking().SingleOrDefaultAsync(x => x.Name == Key, token),
            Claims = await db.Commands.AsNoTracking().Where(x => x.Operation == "invites.owner.claimed").Select(x => x.ActorUserId).Take(2).ToArrayAsync(token)
        }, ct);
        if (state.Secret is null)
        {
            if (state.Claims.Length != 0) throw new HubException("owner_state_invalid", "Invitation owner state requires administrator recovery");
            return null;
        }
        if (state.Claims.Length != 1) throw new HubException("owner_state_invalid", "Invitation owner state requires administrator recovery");
        var json = store.Protection.CreateProtector("AccountHub.IntegrationSecret.v1", Key).Unprotect(state.Secret.Ciphertext);
        var record = JsonSerializer.Deserialize<OwnerRecord>(json);
        if (record is null || record.Version != 1 || record.UserId == Guid.Empty || record.UserId != state.Claims[0])
            throw new HubException("owner_state_invalid", "Invitation owner state requires administrator recovery");
        return record.UserId;
    }

    public Task<JsonElement> ClaimAsync(Guid actor, Guid commandId, long revision,
        Func<CancellationToken, Task> authorize, CancellationToken ct = default)
        => commands.ExecuteAsync(actor, "invites.owner.claimed", commandId, revision, new { actor }, authorize,
            async (db, token) =>
            {
                if (await db.Secrets.FindAsync([Key], token) is not null ||
                    await db.Commands.AnyAsync(x => x.Operation == "invites.owner.claimed", token))
                    throw new HubException("owner_already_claimed", "The invitation owner is already configured");
                db.Secrets.Add(new IntegrationSecret
                {
                    Name = Key,
                    Ciphertext = store.Protect(Key, JsonSerializer.Serialize(new OwnerRecord(1, actor))),
                    UpdatedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds()
                });
                return JsonSerializer.SerializeToElement(new { ownerId = actor });
            }, ct);
}
