using System.Text.Json;
using System.Threading.Channels;
using AccountHub.Core;
using AccountHub.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AccountHub.Api;

[ApiController, Authorize, Route("AccountHub/api/v1/self/invites"), TypeFilter(typeof(HubBodyFilter)), RequestSizeLimit(16384)]
public sealed class PersonalInvitationsController(HubHost host, InvitationPolicyService policy, InvitationApplication application,
    ProfileInvitationService profiles, InviteOnboardingService invites, NotificationsClient notifications, HubStore store) : ControllerBase
{
    private static readonly SemaphoreSlim LiveSlots = new(128);

    [HttpGet("live")]
    public async Task Live(CancellationToken ct)
    {
        Guid actor;
        try { actor = await Caller(ct); _ = policy.RequireNative(actor); }
        catch (SecurityFailure e) { Response.StatusCode = e.Status; return; }
        catch (HubException) { Response.StatusCode = 403; return; }
        var administrator = await host.IsAdministratorAsync(actor, ct);
        if (!LiveSlots.Wait(0))
        {
            Response.StatusCode = 429;
            Response.Headers.RetryAfter = "10";
            return;
        }
        var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite
        });
        void Changed(Guid owner) { if (owner == actor || administrator) changes.Writer.TryWrite(true); }
        store.InvitationsChanged += Changed;
        try
        {
            Response.ContentType = "text/event-stream";
            Response.Headers.CacheControl = "no-store";
            Response.Headers["X-Accel-Buffering"] = "no";
            await SendAsync("ready");
            while (!ct.IsCancellationRequested)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                var changed = false;
                try { changed = await changes.Reader.ReadAsync(idle.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                await RequireRecipient(actor, ct);
                if (administrator != await host.IsAdministratorAsync(actor, ct)) break;
                await SendAsync(changed ? "changed" : null);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SecurityFailure or HubException) { }
        finally
        {
            store.InvitationsChanged -= Changed;
            LiveSlots.Release();
        }
        async Task SendAsync(string? message)
        {
            await Response.WriteAsync(message is null ? ": keepalive\n\n" : $"data: {message}\n\n", ct);
            await Response.Body.FlushAsync(ct);
        }
    }
    private async Task<Guid> Caller(CancellationToken ct) => await host.CurrentUserAsync(HttpContext, ct) ?? throw new SecurityFailure("unauthorized", 403);
    [HttpGet("options")]
    public Task<IActionResult> Options(CancellationToken ct) => Run(async () =>
    {
        var actor = await Caller(ct);
        var settings = await policy.ReadAsync(ct);
        var effective = settings is null ? null : await application.EffectiveAsync(actor, settings, ct);
        var profile = settings?.Profiles.SingleOrDefault(p => p.Id == effective?.ProfileId);
        var administrator = effective?.Administrator ?? await host.IsAdministratorAsync(actor, ct);
        return new { userId = actor, administrator, legacyCreation = administrator && settings is null,
            effective, profile, profiles = administrator ? settings?.Profiles : null, revision = (await host.ReadSettingsAsync(ct)).Revision };
    });
    [HttpGet]
    public Task<IActionResult> List([FromQuery] int skip = 0, [FromQuery] int limit = 50, CancellationToken ct = default)
        => Run(async () => await profiles.ListOwnAsync(await Caller(ct), skip, limit, ct));
    [HttpPost("{id:guid}/link/view")]
    public Task<IActionResult> ViewOwnLink(Guid id, CancellationToken ct) => Run(async () =>
    {
        var actor = await Caller(ct);
        var raw = await invites.RevealOwnLinkAsync(actor, id, token => RequireRecipient(actor, token), ct);
        return Link(raw);
    });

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
        var raw = await invites.RevealLinkAsync(actor, deliveryId, token => RequireRecipient(actor, token), ct);
        return Link(raw);
    });
    private async Task RequireRecipient(Guid actor, CancellationToken ct)
    {
        if (await Caller(ct) != actor) throw new SecurityFailure("unauthorized", 403);
        _ = policy.RequireNative(actor);
    }
    private object Link(string raw) => new { oneTimeLink = Request.PathBase + "/AccountHub/invite#token=" + raw };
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
