using System.Text.Json;
using AccountHub.Core.Data;

namespace AccountHub.Core;

public sealed class IntegrationSecretService(HubStore store, CommandGate commands, TimeProvider clock)
{
    private static readonly HashSet<string> Names = ["discord.botToken", "seerr.apiKey", "webhook.secret", "security.webhookSecret"];

    public Task<JsonElement> ReplaceAsync(Guid actor, Guid commandId, long revision, string name, string? secret,
        Func<CancellationToken, Task> authorize, CancellationToken ct = default, string? endpoint = null)
    {
        if (!Names.Contains(name) || secret is { Length: < 1 or > 8192 })
            throw new HubException("invalid_request", "Invalid integration secret");
        if (name is "webhook.secret" or "security.webhookSecret" && secret is { Length: < 32 })
            throw new HubException("invalid_request", "Signing secrets require at least 32 characters");
        // Keyed digest binds retries without storing a guessable password/secret hash.
        var ciphertext = secret is null ? null : store.Protect(name, secret);
        var binding = name == "seerr.apiKey" && secret is not null && endpoint is not null ? SeerrCredentialBinding.Create(endpoint) : null;
        return commands.ExecuteAsync(actor, "settings.secret.changed", commandId, revision,
            new { name, clear = secret is null, changeFingerprint = store.SecretFingerprint(name, secret), endpointFingerprint = binding is null ? null : store.SecretFingerprint("seerr.endpointBinding",binding) },
            authorize, async (db, token) =>
            {
                var existing = await db.Secrets.FindAsync([name], token);
                if (ciphertext is null)
                {
                    if (existing is not null) db.Secrets.Remove(existing);
                }
                else if (existing is not null)
                {
                    existing.Ciphertext = ciphertext;
                    existing.UpdatedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
                }
                else db.Secrets.Add(new IntegrationSecret
                { Name = name, Ciphertext = ciphertext, UpdatedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds() });
                if(name=="seerr.apiKey")
                {
                    var bound=await db.Secrets.FindAsync(["seerr.endpointBinding"],token);
                    if(binding is null){if(bound is not null)db.Secrets.Remove(bound);}
                    else if(bound is not null){bound.Ciphertext=store.Protect("seerr.endpointBinding",binding);bound.UpdatedAtUnixMs=clock.GetUtcNow().ToUnixTimeMilliseconds();}
                    else db.Secrets.Add(new IntegrationSecret{Name="seerr.endpointBinding",Ciphertext=store.Protect("seerr.endpointBinding",binding),UpdatedAtUnixMs=clock.GetUtcNow().ToUnixTimeMilliseconds()});
                }
                return JsonSerializer.SerializeToElement(new { configured = ciphertext is not null });
            }, ct);
    }
}
