using System.Text.Json;
using AccountHub.Core;
using AccountHub.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AccountHub.Api;

[ApiController, Authorize, Route("AccountHub/api/v1/self/invites"), TypeFilter(typeof(HubBodyFilter)), RequestSizeLimit(16384)]
public sealed class PersonalInvitationsController(HubHost host, InvitationPolicyService policy, InvitationApplication application,
    ProfileInvitationService profiles, InviteOnboardingService invites, NotificationsClient notifications) : ControllerBase
{
    private async Task<Guid> Caller(CancellationToken ct) => await host.CurrentUserAsync(HttpContext, ct) ?? throw new SecurityFailure("unauthorized", 403);
    [HttpGet("options")]
    public Task<IActionResult> Options(CancellationToken ct) => Run(async () =>
    {
        var actor = await Caller(ct);
        var settings = await policy.ReadAsync(ct);
        var effective = settings is null ? null : await application.EffectiveAsync(actor, settings, ct);
        var profile = settings?.Profiles.SingleOrDefault(p => p.Id == effective?.ProfileId);
        var administrator = effective?.Administrator ?? await host.IsAdministratorAsync(actor, ct);
        return new { userId = actor, administrator, effective, profile, profiles = administrator ? settings?.Profiles : null, revision = (await host.ReadSettingsAsync(ct)).Revision };
    });
    [HttpGet]
    public Task<IActionResult> List([FromQuery] int skip = 0, [FromQuery] int limit = 50, CancellationToken ct = default)
        => Run(async () => await profiles.ListOwnAsync(await Caller(ct), skip, limit, ct));
    [HttpPost("inbox/{deliveryId:guid}/view")]
    public Task<IActionResult> ViewLink(Guid deliveryId, JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var actor = await Caller(ct);
        if (deliveryId == Guid.Empty || body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("notificationId", out var value) || value.ValueKind != JsonValueKind.String ||
            !value.TryGetGuid(out var row) || row == Guid.Empty)
            throw new HubException("invalid_request", "Select a valid notification");
        var receipt = await notifications.InboxReceiptAsync(new NotificationReceiptQuery(1, "account-hub", deliveryId, actor)
            { ActiveInboxRowId = row }, ct);
        if (receipt?.Status != "created")
            throw new HubException("invite_link_unavailable", "This link is not available in your inbox");
        var raw = await invites.RevealLinkAsync(actor, deliveryId, async token =>
        {
            if (await Caller(token) != actor) throw new SecurityFailure("unauthorized", 403);
        }, ct);
        return new { oneTimeLink = Request.PathBase + "/AccountHub/invite#token=" + raw };
    });
    [HttpPost]
    public Task<IActionResult> Create(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var actor = await Caller(ct);
        var issued = await application.CreateAsync(actor, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(),
            body.TryGetProperty("profileId", out var p) && p.ValueKind != JsonValueKind.Null ? p.GetGuid() : null,
            body.TryGetProperty("uses", out var u) ? u.GetInt32() : null, body.TryGetProperty("expiresInMinutes", out var e) ? e.GetInt32() : null, "",
            async token =>
            {
                if (await Caller(token) != actor) throw new SecurityFailure("unauthorized", 403);
                if (policy.RequireNative(actor).Administrator) await host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, token);
            }, ct);
        return new { result = issued.Result, oneTimeLink = issued.Token is null ? null : Request.PathBase + "/AccountHub/invite#token=" + issued.Token };
    });
    [HttpPost("{id:guid}/{operation}")]
    public Task<IActionResult> Change(Guid id, string operation, JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var actor = await Caller(ct);
        if (operation is not ("resend" or "revoke")) throw new HubException("forbidden", "Only administrators may approve invitations");
        await profiles.RequireOwnAsync(actor, id, ct);
        var issued = await invites.ChangeAsync(actor, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(), id, operation,
            async token => { if (await Caller(token) != actor) throw new SecurityFailure("unauthorized", 403); await profiles.RequireOwnAsync(actor, id, token); }, ct);
        return new { result = issued.Result, oneTimeLink = issued.Token is null ? null : Request.PathBase + "/AccountHub/invite#token=" + issued.Token };
    });
    private async Task<IActionResult> Run<T>(Func<Task<T>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try { return new JsonResult(new { apiVersion = "1", ok = true, data = await action() }, Contracts.Wire.Options); }
        catch (SecurityFailure e) { return Failure(e.Code, e.Status); }
        catch (HubException e) { return Failure(e.Code, e.Code is "revision_changed" or "command_conflict" ? 409 : e.Code == "invite_link_unavailable" ? 404 : e.Code == "forbidden" ? 403 : e.Retryable ? 503 : 400); }
        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or ArgumentException) { return Failure("invalid_request", 400); }
    }
    private IActionResult Failure(string code, int status) => StatusCode(status, new { apiVersion = "1", ok = false, error = new { code } });
}
