using System.Text.Json;
using AccountHub.Core;
using AccountHub.Notifications;
using AccountHub.Security;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace AccountHub.Api;

[ApiController, Route("AccountHub"), TypeFilter(typeof(HubBodyFilter)), RequestSizeLimit(8192)]
public sealed class ProfileController(HubHost host, HubStore store, SecurityMail mail, ISecuritySmtp smtp,
    IUserManager users, SecurityClient security, UserCreationQueue creation, IngressLimiter limiter) : ControllerBase
{
    [Authorize(Policy = Policies.RequiresElevation), HttpGet("api/v1/profile/settings")]
    public Task<IActionResult> Settings(CancellationToken ct) => Run(async () =>
    {
        await host.RequireAdministratorAsync(HttpContext, ct);
        var c = await store.MailAsync(null, ct);
        return new { c.Revision, c.Enabled, c.Rename, c.Host, c.Port, c.Login, c.Sender, c.SignedOut, c.EmailRecovery, ready = await mail.Ready(c, ct) };
    });

    [Authorize(Policy = Policies.RequiresElevation), HttpPost("api/v1/profile/settings")]
    public Task<IActionResult> Configure(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        await host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, ct);
        var c = await store.MailAsync(null, ct);
        if (body.GetProperty("revision").GetGuid() != c.Revision) throw new SecurityFailure("revision_changed", 409);
        c.Rename = body.GetProperty("rename").GetBoolean();
        c.Enabled = body.GetProperty("enabled").GetBoolean();
        c.SignedOut = c.Enabled && body.GetProperty("signedOut").GetBoolean();
        c.EmailRecovery = c.Enabled && body.TryGetProperty("emailRecovery", out var recovery) && recovery.GetBoolean();
        if (c.Enabled)
        {
            c.BaseUrl = await mail.PublicUrl(ct);
            var server = Text(body, "host");
            var port = body.GetProperty("port").GetInt32();
            var login = Text(body, "login");
            var password = Text(body, "password");
            if (password.Length != 0 || server != c.Host || port != c.Port || login != c.Login) c.Password = password;
            c.Host = server;
            c.Port = port;
            c.Login = login;
            c.Sender = Text(body, "sender");
            await smtp.SubmitAsync(c, null, "", "", ct);
        }
        else c.Password = "";
        await host.RequireAdministratorAsync(HttpContext, ct);
        await mail.Serialized(async () => { await store.SaveMailAsync(null, c, ct); return true; }, ct);
        return new { c.Revision };
    });

    [Authorize(Policy = Policies.RequiresElevation), HttpPost("api/v1/profile/email/{id:guid}")]
    public Task<IActionResult> Assign(Guid id, JsonElement body, CancellationToken ct) => Run(async () =>
    {
        await host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, ct);
        if (await host.IsAdministratorAsync(id, ct)) throw new SecurityFailure("administrator_protected", 403);
        return await mail.Begin(id, Text(body, "email"), false, ct);
    });

    [Authorize, HttpGet("api/v1/profile")]
    public Task<IActionResult> Profile(CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireCallerAsync(HttpContext, false, ct);
        var c = await store.MailAsync(null, ct);
        var row = await store.MailAsync(caller.UserId, ct);
        var enabled = await mail.Ready(c, ct);
        var factor = await mail.Status(caller, security, ct);
        if (enabled && factor.HasValue && row.Verified != null)
        {
            try { await mail.Observe(caller.UserId, factor.Value, ct); }
            catch { /* A delivery failure must not hide the live native status. */ }
        }
        return new { username = users.GetUserById(caller.UserId)?.Username, c.Rename, enabled,
            email = row.Verified, factor, reset = factor.HasValue && await host.LocalPasswordFlowsAllowedAsync(ct) };
    });

    [Authorize, HttpPost("api/v1/profile/username")]
    public Task<IActionResult> Rename(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var id = (await host.RequireCallerAsync(HttpContext, false, ct)).UserId;
        if (!limiter.Allow("rename:" + id, 5)) throw new SecurityFailure("rate_limited", 429);
        return await creation.RunHubAsync(async () =>
        {
            if (!(await store.MailAsync(null, ct)).Rename || await host.CurrentUserAsync(HttpContext, ct) != id)
                throw new SecurityFailure("forbidden", 403);
            var name = Text(body, "username");
            try
            {
                InviteOnboardingService.ValidateUsername(name);
                var old = users.GetUserById(id)!.Username;
                if (old != Text(body, "previous") || users.GetUserByName(name) is { } existing && existing.Id != id)
                    throw new ArgumentException();
                await users.RenameUser(id, old, name);
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or HubException)
            { throw new SecurityFailure("invalid_username", 400); }
        }, ct);
    });

    [Authorize, HttpPost("api/v1/profile/email")]
    public Task<IActionResult> Email(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var id = (await host.RequireCallerAsync(HttpContext, false, ct)).UserId;
        return await mail.Begin(id, Text(body, "email"), false, ct);
    });

    [Authorize, HttpPost("api/v1/profile/link")]
    public Task<IActionResult> Link(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireCallerAsync(HttpContext, false, ct);
        var kind = Text(body, "kind");
        if (kind is not ("reset" or "setup")) throw new ArgumentException();
        return await mail.Send(caller.UserId, kind == "reset", await mail.Status(caller, security, ct), ct);
    });

    [AllowAnonymous, HttpGet("public/v1/profile/recovery")]
    public Task<IActionResult> RecoveryAvailable(CancellationToken ct) => Run(async () =>
    {
        Response.Headers.CacheControl = "no-store";
        return new { enabled = await mail.RecoveryAvailable(ct) };
    });

    [AllowAnonymous, HttpPost("public/v1/profile/recovery")]
    public Task<IActionResult> RequestRecovery(JsonElement body) => Run(() =>
    {
        Response.Headers.CacheControl = "no-store";
        if (Request.Query.Count != 0 || Request.Headers.Origin.ToString() != $"{Request.Scheme}://{Request.Host}" ||
            Request.Headers.ContainsKey("Authorization") || Request.Headers.ContainsKey("X-Emby-Token"))
            throw new SecurityFailure("forbidden", 403);
        if (body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Count() != 1) throw new ArgumentException();
        var address = Text(body, "email").Trim();
        if (!SecuritySmtp.Address(address)) throw new ArgumentException();
        var requests = HttpContext.RequestServices.GetRequiredService<EmailRecoveryRequests>();
        if (!requests.Enqueue(HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", address))
        {
            Response.Headers.RetryAfter = "60";
            throw new SecurityFailure("rate_limited", 429);
        }
        return Task.FromResult<object>(new { accepted = true });
    });

    [AllowAnonymous, HttpPost("public/v1/profile/confirm")]
    public Task<IActionResult> Confirm(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        if (Request.Query.Count != 0 || Request.Headers.Origin.ToString() != $"{Request.Scheme}://{Request.Host}")
            throw new SecurityFailure("forbidden", 403);
        return new { notified = await mail.Confirm(HttpContext, Text(body, "token"), ct) };
    });

    private static string Text(JsonElement body, string key) => body.GetProperty(key).GetString() ?? throw new ArgumentException();

    private async Task<IActionResult> Run(Func<Task<object>> action)
    {
        try { return new JsonResult(new { ok = true, data = await action() }, Contracts.Wire.Options); }
        catch (SecurityFailure e) { return Failure(e.Code, e.Status); }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException or System.Security.Cryptography.CryptographicException)
        { return Failure("invalid_request", 400); }
        catch { return Failure("unavailable", 503); }
    }
    private IActionResult Failure(string code, int status) => StatusCode(status, new { ok = false, error = new { code } });
}
