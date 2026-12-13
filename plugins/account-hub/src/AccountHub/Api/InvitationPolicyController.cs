using System.Text.Json;
using AccountHub.Core;
using AccountHub.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AccountHub.Api;

[ApiController, Authorize, Route("AccountHub/api/v1/invitation-policy"), TypeFilter(typeof(HubBodyFilter)), RequestSizeLimit(65536)]
public sealed class InvitationPolicyController(InvitationPolicyService policy, InvitationOwnerService owners,
    HubHost host, AccountHub.Groups.GroupPolicyService groups, InvitationSeerrQueue seerr, IInvitationDiscordState discord) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Get(CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireAdministratorAsync(HttpContext, ct);
        var owner = await owners.ReadAsync(ct);
        var (settings, revision) = await policy.ReadSnapshotAsync(ct);
        return new { ownerId = owner, isOwner = owner == caller.UserId, revision, settings = settings ?? new InvitationPolicy(), configured = settings is not null,
            seerrPermissionCatalog = Jellyfin.Plugin.UserManager.Services.SeerrPermissions.Catalog.Where(p => p.Value != Jellyfin.Plugin.UserManager.Services.SeerrPermissions.Admin).ToArray() };
    });

    [HttpPost("owner")]
    public Task<IActionResult> Claim(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireAdministratorAsync(HttpContext, ct);
        if (!body.TryGetProperty("ownerConfirmed", out var confirm) || confirm.ValueKind != JsonValueKind.True)
            throw new HubException("confirmation_required", "Confirm that you are the server owner");
        return await groups.ClaimInvitationOwnerAsync(caller.UserId,
            () => owners.ClaimAsync(caller.UserId, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(),
                token => host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, token), ct), ct);
    });

    [HttpGet("seerr")]
    public Task<IActionResult> Seerr(CancellationToken ct) => Run(async () => { await host.RequireAdministratorAsync(HttpContext, ct); return await seerr.StatusAsync(ct); });

    [HttpPost("seerr/{id:guid}/reauthorize")]
    public Task<IActionResult> Reauthorize(Guid id, JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireAdministratorAsync(HttpContext, ct);
        return await seerr.ReauthorizeAsync(caller.UserId, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(), id,
            token => host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, token), ct);
    });

    [HttpPost]
    public Task<IActionResult> Save(JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireAdministratorAsync(HttpContext, ct);
        var settings = InvitationPolicyService.Parse(body.GetProperty("settings"));
        InvitationPolicyService.Validate(settings);
        if (settings.DefaultAllowed || settings.Profiles.Any(profile => profile.Seerr is not null))
            throw new HubException("invalid_request", "Set invitation creation and Seerr permissions on an access template");
        if (discord.State == "missing")
        {
            var previous = await policy.ReadAsync(ct);
            if (settings.Profiles.Any(p => p.RequireDiscord && previous?.Profiles.SingleOrDefault(old => old.Id == p.Id)?.RequireDiscord != true))
                throw new HubException("discord_plugin_required", "Install Discord Bridge before requiring Discord verification");
        }
        return await groups.WithExistingTemplatesAsync(settings.Profiles.Select(p => p.GroupId).OfType<Guid>(),
            () => policy.SaveAsync(caller.UserId, body.GetProperty("commandId").GetGuid(), body.GetProperty("revision").GetInt64(), settings,
                token => host.AuthorizeAsync(HttpContext, CommandRisk.Configuration, token), ct), ct);
    });

    private async Task<IActionResult> Run<T>(Func<Task<T>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try { return new JsonResult(new { apiVersion = "1", ok = true, data = await action() }, Contracts.Wire.Options); }
        catch (SecurityFailure e) { return Failure(e.Code, e.Status); }
        catch (HubException e) { return Failure(e.Code, e.Code is "revision_changed" or "command_conflict" or "owner_already_claimed" ? 409 : e.Code == "forbidden" ? 403 : e.Retryable ? 503 : 400); }
        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or ArgumentException) { return Failure("invalid_request", 400); }
    }
    private IActionResult Failure(string code, int status) => StatusCode(status, new { apiVersion = "1", ok = false, error = new { code } });
}
