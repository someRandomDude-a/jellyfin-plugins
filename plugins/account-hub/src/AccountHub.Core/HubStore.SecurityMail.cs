using System.Text.Json;
using AccountHub.Core.Data;
using Microsoft.AspNetCore.DataProtection;

namespace AccountHub.Core;

public sealed class SecurityMailRecord
{
    public required int Version { get; init; }
    public Guid Revision { get; set; }
    public bool Rename { get; set; }
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 465;
    public string Login { get; set; } = "";
    public string Password { get; set; } = "";
    public string Sender { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public bool SignedOut { get; set; }
    public string? Verified { get; set; }
    public string? Pending { get; set; }
    public string? Digest { get; set; }
    public long Expires { get; set; }
    public bool? Factor { get; set; }
    public Guid Configuration { get; set; }
}

public sealed partial class HubStore
{
    private static string MailKey(Guid? user) => "internal.securityMail." + (user?.ToString("N") ?? "settings");

    public async Task<SecurityMailRecord> MailAsync(Guid? user, CancellationToken ct)
    {
        var text = await ReadSecretAsync(MailKey(user), ct);
        if (text is null) return new() { Version = 1 };
        return JsonSerializer.Deserialize<SecurityMailRecord>(text) is { Version: 1 } record
            ? record : throw new HubException("unavailable", "Unsupported security email record");
    }

    public Task SaveMailAsync(Guid? user, SecurityMailRecord value, CancellationToken ct) =>
        WriteAsync(async (db, token) =>
        {
            var key = MailKey(user);
            var row = await db.Secrets.FindAsync([key], token);
            if (row is null)
            {
                if (value.Revision != Guid.Empty) throw new HubException("revision_changed", "Reload settings");
                row = new IntegrationSecret { Name = key };
                db.Secrets.Add(row);
            }
            else if (JsonSerializer.Deserialize<SecurityMailRecord>(Protector(key).Unprotect(row.Ciphertext))
                is not { Version: 1 } current || current.Revision != value.Revision)
                throw new HubException("revision_changed", "Reload settings");
            value.Revision = Guid.NewGuid();
            row.Ciphertext = Protector(key).Protect(JsonSerializer.Serialize(value));
            row.UpdatedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
            return true;
        }, ct);
}
