using System.Security.Cryptography;
using AccountHub.Core;
using AccountHub.Notifications;
using AccountHub.Security;
using Jellyfin.Plugin.UserManager.Services;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace AccountHub;

public sealed class SecurityMail(HubStore store, ISecuritySmtp smtp, PluginSettingsService settings,
    HubHost host, IUserManager users, AccountService accounts, IngressLimiter limiter, TimeProvider clock)
{
    private readonly SemaphoreSlim gate = new(1);
    private Dictionary<string, Guid>? mailboxes;
    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();
    private IDataProtector Links => store.Protection.CreateProtector("AccountHub.EmailConfirmation.v1");

    internal async Task<T> Serialized<T>(Func<Task<T>> action, CancellationToken ct)
    {
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(2), ct)) throw new SecurityFailure("busy", 503);
        try { return await action(); }
        finally { gate.Release(); }
    }

    internal async Task<string> PublicUrl(CancellationToken ct)
    {
        var url = (await settings.GetAsync(ct)).PublicBaseUrl?.TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length + uri.Query.Length + uri.Fragment.Length != 0 || url!.Any(char.IsControl))
            throw new SecurityFailure("public_url_required", 400);
        return url;
    }

    internal async Task<bool> Ready(SecurityMailRecord config, CancellationToken ct)
    {
        if (!config.Enabled) return false;
        try { return config.BaseUrl == await PublicUrl(ct); }
        catch (SecurityFailure) { return false; }
    }

    internal async Task<bool> Available(CancellationToken ct) => await Ready(await store.MailAsync(null, ct), ct);

    private async Task<SecurityMailRecord> RequireConfig(Guid id, CancellationToken ct)
    {
        var config = await store.MailAsync(null, ct);
        if (!await Ready(config, ct) || !await host.UserExistsAsync(id, ct)) throw new SecurityFailure("unavailable", 503);
        return config;
    }

    private void Limit(Guid id, string destination)
    {
        if (!limiter.Allow("mail-global", 30) || !limiter.Allow("mail-user:" + id, 4) ||
            !limiter.Allow("mail-to:" + InviteOnboardingService.Hash(destination.ToUpperInvariant()), 4))
            throw new SecurityFailure("rate_limited", 429);
    }

    internal Task<bool> Begin(Guid id, string address, bool signup, CancellationToken ct) => Serialized(async () =>
    {
        if (!SecuritySmtp.Address(address)) throw new ArgumentException();
        var config = await RequireConfig(id, ct);
        var row = await store.MailAsync(id, ct);
        if (signup && row.Revision != Guid.Empty || address == row.Verified) throw new ArgumentException();
        Limit(id, address);
        var name = users.GetUserById(id)!.Username;
        var token = Links.Protect(id.ToString("N") + ":" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        row.Pending = address;
        row.Digest = InviteOnboardingService.Hash(token);
        row.Configuration = config.Revision;
        row.Expires = Now + 1800;
        await store.SaveMailAsync(id, row, ct);
        await smtp.SubmitAsync(config, address, "Confirm your Jellyfin email",
            $"Only confirm if you own the Jellyfin account \"{name}\" on {config.BaseUrl}.\r\nThis link expires in 30 minutes.\r\n\r\n{config.BaseUrl}/AccountHub/confirm-email#token={token}", ct);
        return true;
    }, ct);

    internal Task<bool> Confirm(HttpContext context, string token, CancellationToken ct) => Serialized(async () =>
    {
        if (token.Length > 512 || !limiter.Allow("mail-confirm", 100)) throw new ArgumentException();
        var id = Guid.ParseExact(Links.Unprotect(token).Split(':')[0], "N");
        var config = await RequireConfig(id, ct);
        var row = await store.MailAsync(id, ct);
        if (row.Configuration != config.Revision || row.Pending == null || row.Expires <= Now ||
            row.Digest != InviteOnboardingService.Hash(token)) throw new ArgumentException();
        if (!config.SignedOut && (!context.Request.Headers.ContainsKey("Authorization") || await host.CurrentUserAsync(context, ct) != id))
            throw new SecurityFailure("unauthorized", 401);
        var previous = row.Verified;
        row.Verified = row.Pending;
        row.RecoveryDigest = null;
        row.RecoveryRequestedAt = 0;
        mailboxes = null;
        row.Digest = row.Pending = null;
        row.Factor = null;
        await store.SaveMailAsync(id, row, ct);
        if (previous != null)
        {
            try { await smtp.SubmitAsync(config, previous, "Jellyfin security email changed",
                $"Your security email on {config.BaseUrl} changed. If this wasn't you, contact your administrator immediately.", CancellationToken.None); }
            catch { return false; }
        }
        return true;
    }, ct);

    internal async Task<bool> RecoveryAvailable(CancellationToken ct)
    {
        var config = await store.MailAsync(null, ct);
        return config.EmailRecovery && host.SecurityCompatible && await Ready(config, ct) && await host.LocalPasswordFlowsAllowedAsync(ct);
    }

    internal Task<bool> RequestRecovery(string address, CancellationToken ct) => Serialized(async () =>
    {
        var config = await store.MailAsync(null, ct);
        if (!config.EmailRecovery || !await Ready(config, ct)) return false;
        mailboxes ??= await store.VerifiedMailboxesAsync(ct);
        if (!mailboxes.TryGetValue(store.MailboxKey(address), out var id) || id == Guid.Empty) return false;
        var row = await store.MailAsync(id, ct);
        if (!string.Equals(row.Verified, address, StringComparison.OrdinalIgnoreCase) ||
            row.RecoveryConfiguration == config.Revision && row.RecoveryRequestedAt > Now - 300) return false;
        return await Submit(id, true, row.Factor, config, row, true, ct);
    }, ct);

    internal Task<bool> Send(Guid id, bool reset, bool? factor, CancellationToken ct) => Serialized(async () =>
    {
        var config = await RequireConfig(id, ct);
        var row = await store.MailAsync(id, ct);
        if (row.Verified == null || factor == null) throw new SecurityFailure("unavailable", 503);
        return await Submit(id, reset, factor, config, row, false, ct);
    }, ct);

    private async Task<bool> Submit(Guid id, bool reset, bool? factor, SecurityMailRecord config, SecurityMailRecord row, bool anonymous, CancellationToken ct)
    {
        if (row.Verified == null) throw new SecurityFailure("unavailable", 503);
        Limit(id, row.Verified);
        string title, body;
        if (reset)
        {
            if (!await host.LocalPasswordFlowsAllowedAsync(ct)) throw new SecurityFailure("password_login_disabled", 403);
            var trusted = config.EmailRecovery && !await host.IsAdministratorAsync(id, ct);
            if (anonymous && !trusted) return false;
            if (trusted) await host.RequireEmailRecoveryAsync(id, ct);
            var result = await accounts.CreateResetTokenAsync(id, id, config.BaseUrl, TimeSpan.FromMinutes(5), ct);
            row.RecoveryDigest = trusted ? DiscordLinkService.Hash(result.Token) : null;
            row.RecoveryConfiguration = config.Revision;
            row.RecoveryRequestedAt = Now;
            title = "Reset your Jellyfin password";
            body = (trusted ? "Use this private link once within five minutes. Do not share it.\r\n" :
                "Use your verified Jellyfin session within five minutes:\r\n") +
                result.Url.Replace("/UserManager/reset", "/AccountHub/reset", StringComparison.Ordinal);
        }
        else
        {
            title = "Jellyfin two-factor authentication";
            body = $"Two-factor authentication is {(factor == true ? "on" : "off")}.\r\nManage it in Jellyfin:\r\n{config.BaseUrl}/TwoFactorAuth/Setup";
        }
        // Commit an issuance revision before transport. No automatic resends after an uncertain result.
        row.Factor = factor;
        await store.SaveMailAsync(id, row, ct);
        await smtp.SubmitAsync(config, row.Verified, title, body, ct);
        return true;
    }

    internal async Task<bool> MatchesRecovery(Guid id, string token, CancellationToken ct)
    {
        var config = await store.MailAsync(null, ct);
        if (!config.EmailRecovery || !await Ready(config, ct)) return false;
        var row = await store.MailAsync(id, ct);
        return row.Verified != null && row.RecoveryConfiguration == config.Revision &&
            row.RecoveryDigest == DiscordLinkService.Hash(token);
    }

    internal Task CompleteRecovery(string token, string password, CancellationToken ct) => Serialized(async () =>
    {
        await accounts.ResetWithTokenAsync(token, password, null, async (id, cancellation) =>
        {
            if (!await MatchesRecovery(id, token, cancellation)) throw new SecurityFailure("invalid_or_expired", 400);
            await host.RequireEmailRecoveryAsync(id, cancellation);
        }, ct);
        return true;
    }, ct);

    internal async Task<bool?> Status(CallerSession caller, SecurityClient client, CancellationToken ct)
    {
        try
        {
            var status = await client.MyStatusAsync(caller, ct);
            return status.UserId == caller.UserId ? status.HasFactor : null;
        }
        catch { return null; }
    }

    internal async Task Observe(Guid id, bool factor, CancellationToken ct, bool? before = null)
    {
        var row = await store.MailAsync(id, ct);
        if (row.Verified == null || row.Factor == factor) return;
        if (row.Factor == null && before == null)
        {
            row.Factor = factor;
            await store.SaveMailAsync(id, row, ct);
            return;
        }
        await Serialized(async () =>
        {
            var config = await RequireConfig(id, ct);
            var current = await store.MailAsync(id, ct);
            if (current.Revision != row.Revision) return false;
            Limit(id, row.Verified);
            row.Factor = factor;
            await store.SaveMailAsync(id, row, ct);
            await smtp.SubmitAsync(config, row.Verified, "Jellyfin two-factor authentication changed",
                $"Two-factor authentication on {config.BaseUrl} was turned {(factor ? "on" : "off")}. If this wasn't you, contact your administrator.", ct);
            return true;
        }, ct);
    }
}
