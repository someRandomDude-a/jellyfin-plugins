using System.Net;
using System.Text.Json;
using AccountHub.Core;
using AccountHub.Security;
using AccountHub.Notifications;
using Jellyfin.Plugin.PrivateSyncPlay;
using Jellyfin.Plugin.UserManager.Data;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace AccountHub.Api;

[ApiController, Route("AccountHub"), TypeFilter(typeof(HubBodyFilter)), RequestSizeLimit(32768)]
public sealed class InviteOnboardingController(InviteOnboardingService invites, HubHost host, IngressLimiter limiter, AccountHub.Groups.GroupPolicyService groups, NativeWebStyles styles, ExternalCommandGate commands, UserCreationQueue creationQueue, InvitationPolicyService? profilePolicy = null, InvitationApplication? application = null, InvitationAdmission? admission = null, MediaBrowser.Controller.Library.IUserManager? nativeUsers = null) : ControllerBase
{
    [Authorize(Policy = Policies.RequiresElevation), HttpGet("api/v1/invites")]
    public Task<IActionResult> List([FromQuery] int skip = 0, [FromQuery] int limit = 50, [FromQuery] bool includeArchived = false, CancellationToken ct = default, [FromQuery] string? scope = null, [FromQuery] Guid? focus = null) => Run(async () => { await host.RequireAdministratorAsync(HttpContext, ct); return await invites.ListAsync(skip, limit, ct, includeArchived, id => nativeUsers?.GetUserById(id)?.Username, scope: scope, focus: focus); });
    [Authorize(Policy = Policies.RequiresElevation), HttpGet("api/v1/invites/pending")]
    public Task<IActionResult> Pending([FromQuery] int skip = 0, [FromQuery] int limit = 25, CancellationToken ct = default) => Run(async () =>
    {
        await host.RequireAdministratorAsync(HttpContext, ct);
        return await invites.ListAsync(skip, limit, ct, creatorName: id => nativeUsers?.GetUserById(id)?.Username, pendingOnly: true);
    });
    [Authorize(Policy = Policies.RequiresElevation), HttpGet("api/v1/invites/{id:guid}")]
    public Task<IActionResult> Detail(Guid id, CancellationToken ct) => Run(async () => { await host.RequireAdministratorAsync(HttpContext, ct); return await invites.DetailAsync(id, ct, userId => nativeUsers?.GetUserById(userId)?.Username); });
    [Authorize(Policy = Policies.RequiresElevation), HttpPost("api/v1/invites")]
    public Task<IActionResult> Create(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireAdministratorAsync(HttpContext, ct);
        if (body.TryGetProperty("delivery", out var delivery) &&
            (delivery.TryGetProperty("discordDm", out var dm) && dm.ValueKind == JsonValueKind.True ||
             delivery.TryGetProperty("copyLink", out var copy) && copy.ValueKind == JsonValueKind.False))
            throw new HubException("invalid_request", "Approved links are issued to the requester in Notifications");
        if (profilePolicy is not null && await profilePolicy.ReadAsync(ct) is not null)
        {
            if (application is null) throw new HubException("unavailable", "Profile issuer unavailable", true);
            var issued = await application.CreateAsync(caller.UserId, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(),
                body.TryGetProperty("profileId", out var profile) && profile.ValueKind != JsonValueKind.Null ? profile.GetGuid() : null,
                body.TryGetProperty("maxUses", out var count) ? count.GetInt32() : null,
                body.TryGetProperty("expiresInMinutes", out var lifetime) ? lifetime.GetInt32() : null,
                body.TryGetProperty("note", out var memo) ? memo.GetString() ?? "" : "",
                token => host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, token), ct);
            return (object)new { result = issued.Result, oneTimeLink = issued.Token is null ? null : Request.PathBase + "/AccountHub/invite#token=" + issued.Token };
        }
        var hasGroup=body.TryGetProperty("groupId",out var g);
        var group=hasGroup&&g.ValueKind==JsonValueKind.String?g.GetString():null;
        if(!hasGroup)group=(await HttpContext.RequestServices.GetRequiredService<InviteDefaultsService>().ReadAsync(ct)).DefaultGroupId?.ToString("D");
        var policy = "{}";
        if (group is not null)
        {
            if (!Guid.TryParse(group, out var groupId)) throw new HubException("invalid_request", "Invalid group ID");
            var template = await groups.GroupAsync(groupId, ct);
            policy = template.PolicyJson;
            _ = ManagedPolicy.Apply(new MediaBrowser.Model.Users.UserPolicy(), JsonSerializer.Deserialize<JsonElement>(policy));
        }
        return (object)await invites.CreateAsync(caller.UserId, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(), new InviteRequest(
            body.TryGetProperty("expiresInMinutes", out var expiry) ? expiry.GetInt32() : 10080,
            body.TryGetProperty("maxUses", out var uses) ? uses.GetInt32() : 1,
            body.TryGetProperty("note", out var note) ? note.GetString() ?? "" : "", group, policy), token => host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, token), ct, startExpiryOnReveal: true);
    });
    [Authorize(Policy = Policies.RequiresElevation), HttpPost("api/v1/invites/{id:guid}/{operation}")]
    public Task<IActionResult> Change(Guid id, string operation, JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireAdministratorAsync(HttpContext, ct);
        if (operation == "edit")
            return (object)await invites.EditAsync(caller.UserId, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(), id,
                new(body.GetProperty("note").GetString()!, body.GetProperty("maxUses").GetInt32(),
                    body.TryGetProperty("expiresAt", out var expiresAt) ? expiresAt.GetInt64() : 0,
                    body.TryGetProperty("expiresInMinutes", out var duration) ? duration.GetInt32() : null),
                token => host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, token), ct);
        var reason = operation == "deny" && body.TryGetProperty("reason", out var value) ? value.GetString() : null;
        var snapshot = body.TryGetProperty("approvalSnapshot", out var reviewed) ? reviewed.GetString() : null;
        var result = await invites.ChangeAsync(caller.UserId, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(), id, operation,
            token => host.AuthorizeAsync(HttpContext, operation is "revoke" or "expire" or "archive" ? CommandRisk.Destructive : CommandRisk.Configuration, token), ct, reason, snapshot);
        var link = operation == "approve" || result.Token is null ? null : Request.PathBase + "/AccountHub/invite#token=" + result.Token;
        return new { result = result.Result, oneTimeLink = link };
    });
    [Authorize(Policy = Policies.RequiresElevation), HttpPost("api/v1/invite-reservations/{id:guid}/reconcile")]
    public Task<IActionResult> Reconcile(Guid id, JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireAdministratorAsync(HttpContext, ct);
        return await commands.ExecuteAsync(caller.UserId, "invite.reconcile", body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(), new { reservationId = id },
            async (_, token) => await host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, token),
            async token => JsonSerializer.SerializeToElement(await invites.ReconcileAsync(id, token), Contracts.Wire.Options), ct: ct);
    });
    [AllowAnonymous, HttpPost("public/v1/invites/lookup")]
    public Task<IActionResult> Lookup(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var raw = PublicToken(body);
        var result = await invites.LookupAsync(raw, ct, body.TryGetProperty("claimId", out var claim) ? claim.GetGuid() : null);
        if (!await HttpContext.RequestServices.GetRequiredService<SecurityMail>().Available(ct)) return result;
        var data = JsonSerializer.SerializeToNode(result)!.AsObject();
        data["emailEnabled"] = true;
        return data;
    });
    [AllowAnonymous, HttpPost("public/v1/invites/discord")]
    public Task<IActionResult> DiscordProof(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var raw = PublicToken(body);
        if (admission is null) throw new HubException("unavailable", "Verification unavailable", true);
        return await admission.PrepareAsync(raw, body.GetProperty("claimId").GetGuid(), ct);
    });
    [AllowAnonymous, HttpPost("public/v1/invites/discord-status")]
    public Task<IActionResult> DiscordStatus(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var raw = PublicToken(body);
        if (admission is null) throw new HubException("unavailable", "Verification unavailable", true);
        return await admission.StatusAsync(raw, body.GetProperty("claimId").GetGuid(), ct);
    });
    [AllowAnonymous, HttpPost("public/v1/invites/redeem"), HttpPost("public/v1/invites/resume")]
    public Task<IActionResult> Redeem(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var raw = PublicToken(body);
        var claim = body.GetProperty("claimId").GetGuid();
        var username = body.GetProperty("username").GetString();
        var password = body.GetProperty("password").GetString();
        if (claim == Guid.Empty || username is null || password is not { Length: > 0 and <= 1024 })
            throw new HubException("invalid_request", "Invalid invitation signup");
        InviteOnboardingService.ValidateUsername(username);
        var resume = Request.Path.Value?.EndsWith("/resume", StringComparison.Ordinal) == true;
        var email = body.TryGetProperty("email", out var supplied) ? supplied.GetString() : null;
        if (!string.IsNullOrEmpty(email) && !SecuritySmtp.Address(email)) throw new ArgumentException();
        var result = await creationQueue.RunHubAsync(async () =>
        {
            if (!await host.LocalPasswordFlowsAllowedAsync(ct)) throw new SecurityFailure("password_login_disabled", 403);
            return resume
                ? await invites.ResumeAsync(raw, claim, username, password, ct)
                : await invites.RedeemAsync(raw, claim, username, password, ct);
        }, ct);
        if (result is InviteOnboardingService.CompletedSignup signup && !string.IsNullOrEmpty(email))
        {
            var sent = false;
            try { sent = await HttpContext.RequestServices.GetRequiredService<SecurityMail>().Begin(signup.AccountId, email, true, ct); }
            catch { /* Signup is committed. Never retry account creation for a mail failure. */ }
            return new { signup.status, signup.message, sent };
        }
        return result;
    });
    private string PublicToken(JsonElement body)
    {
        if (Request.Headers.ContainsKey("Authorization") || Request.Headers.ContainsKey("X-Emby-Token") || Request.Query.Count != 0) throw new HubException("invalid_request", "Credentials are not accepted");
        var raw = body.GetProperty("token").GetString()!; InviteOnboardingService.ValidateToken(raw);
        if (!limiter.Allow("invite-ip:" + InviteOnboardingService.Hash(HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"), 20) || !limiter.Allow("invite-token:" + InviteOnboardingService.Hash(raw), 10)) throw new SecurityFailure("rate_limited", 429);
        return raw;
    }
    [AllowAnonymous, HttpGet("invite-assets/{file}")]
    public IActionResult Asset(string file)
    {
        if (file is not ("invite-public.js" or "invite-admin.js" or "invite-policy.mjs" or "invite-personal.mjs" or "invite-live.mjs")) return NotFound();
        var stream = GetType().Assembly.GetManifestResourceStream("AccountHub.Web." + file);
        return stream is null ? NotFound() : File(stream, "text/javascript");
    }
    [AllowAnonymous, HttpGet("invite")]
    public IActionResult Page()
    {
        Response.Headers.CacheControl = "no-store"; Response.Headers["Referrer-Policy"] = "no-referrer"; Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
        var path = WebUtility.HtmlEncode(Request.PathBase + "/AccountHub/");
        return Content($$"""
            <!doctype html><html lang="en" dir="ltr" class="theme-{{WebUtility.HtmlEncode(styles.Theme)}}"><head>
            <meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="referrer" content="no-referrer"><base href="{{path}}">
            <title>Accept invitation</title><link rel="stylesheet" href="assets/native.css">{{styles.ThemeLink}}<link rel="stylesheet" href="../Branding/Css">
            </head><body class="skinBody"><div class="backgroundContainer"></div><main id="loginPage" class="page standalonePage backdropPage" style="position:relative" data-role="page" data-backbutton="false" data-backdroptype="splashscreen">
            <div class="padded-left padded-right padded-bottom-page margin-auto-y">
            <div class="readOnlyContent margin-auto-x"><div class="padded-left padded-right flex align-items-center justify-content-center"><h1 class="sectionTitle">Accept invitation</h1></div><p id="invite-status" role="status" aria-live="polite">Loading invitation…</p></div>
            <form id="invite-form" class="manualLoginForm margin-auto-x" hidden>
            <div class="inputContainer"><label class="inputLabel" for="invite-username">Choose username</label><input is="emby-input" class="emby-input" id="invite-username" autocomplete="username" maxlength="64" required></div>
            <div class="inputContainer" hidden><label class="inputLabel" for="invite-email">Security email (optional)</label><input class="emby-input" id="invite-email" type="email" autocomplete="email" maxlength="254" disabled><small>Confirm by email for 2FA and password resets.</small></div>
            <div class="inputContainer"><label class="inputLabel" for="invite-password">Choose password</label><input is="emby-input" class="emby-input" id="invite-password" type="password" autocomplete="new-password" maxlength="1024" required></div>
            <div class="inputContainer"><label class="inputLabel" for="invite-confirm">Confirm password</label><input is="emby-input" class="emby-input" id="invite-confirm" type="password" autocomplete="new-password" maxlength="1024" required></div>
            <button is="emby-button" class="raised button-submit block emby-button" type="submit">Create my account</button></form>
            </div></main><script src="invite-assets/invite-public.js" defer></script></body></html>
            """, "text/html; charset=utf-8");
    }
    private async Task<IActionResult> Run(Func<Task<object>> action)
    {
        Response.Headers.CacheControl = "no-store"; Response.Headers["Referrer-Policy"] = "no-referrer";
        try { return new JsonResult(new { apiVersion = "1", ok = true, data = await action() }, Contracts.Wire.Options); }
        catch (SecurityFailure ex) { return Failure(ex.Code, ex.Status); }
        catch (HubException ex) { return Failure(ex.Code, ex.Code is "revision_changed" or "command_conflict" or "remediation_pending" ? 409 : ex.Retryable ? 503 : 400); }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or JsonException or InvalidOperationException) { return Failure("invalid_request", 400); }
    }
    private IActionResult Failure(string code, int status) => new JsonResult(new { apiVersion = "1", ok = false, error = new { code, message = code, retryable = status >= 500 } }, Contracts.Wire.Options) { StatusCode = status };
}
