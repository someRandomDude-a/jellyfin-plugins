using System.Text.Json;
using AccountHub.Core;
using AccountHub.Core.Seerr;
using AccountHub.Groups;
using AccountHub.Security;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AccountHub.Api;

[ApiController, Authorize(Policy = Policies.RequiresElevation), Route("AccountHub/api/v1/group-policy"), TypeFilter(typeof(HubBodyFilter)), RequestSizeLimit(65536)]
public sealed class GroupPolicyController(GroupPolicyService policies, GroupDriftObserver observer, HubHost host, ExternalCommandGate commands,
    InvitationOwnerService owners, SeerrLifecycle seerr) : ControllerBase
{
    [HttpGet("groups")]
    public Task<IActionResult> Groups(int skip = 0, int limit = 50, CancellationToken ct = default) => Read(() => policies.GroupsAsync(skip, limit, ct), ct);
    [HttpGet("catalog")]
    public Task<IActionResult> Catalog(CancellationToken ct) => Read(() => policies.CatalogAsync(ct), ct);
    [HttpGet("groups/{id:guid}")]
    public Task<IActionResult> Group(Guid id, CancellationToken ct) => Read(async () => GroupPolicyService.GroupView(await policies.GroupAsync(id, ct)), ct);
    [HttpGet("template-source/{id:guid}")]
    public Task<IActionResult> TemplateSource(Guid id, CancellationToken ct) => Read(() => ReadSourceAsync(id, ct), ct);
    [HttpGet("members")]
    public Task<IActionResult> Members(Guid? groupId = null, int skip = 0, int limit = 50, CancellationToken ct = default) => Read(async () =>
    {
        var page = await policies.MembersAsync(groupId, skip, limit, ct);
        var users = HttpContext.RequestServices.GetRequiredService<IUserManager>();
        var items = page.Items.Select(assignment =>
        {
            var user = users.GetUserById(assignment.UserId);
            var update = page.Updates.FirstOrDefault(item => item.UserId == assignment.UserId);
            return new { assignment.UserId, assignment.GroupId, assignment.OverridesJson, assignment.BaseJson, assignment.Revision,
                user?.Username, administrator = user?.HasPermission(PermissionKind.IsAdministrator), disabled = user?.HasPermission(PermissionKind.IsDisabled),
                update = update is null ? null : new { update.State, update.Error } };
        }).ToArray();
        return new { page.Total, items };
    }, ct);
    [HttpGet("memberships")]
    public Task<IActionResult> Memberships([FromQuery] Guid[] userIds, CancellationToken ct = default) => Read(() => policies.MembershipsAsync(userIds, ct), ct);
    [HttpGet("users/{id:guid}/drift")]
    public Task<IActionResult> Drift(Guid id, CancellationToken ct) => Read(() => policies.DriftAsync(id, ct), ct);
    [HttpGet("drift-status")]
    public Task<IActionResult> DriftStatus(CancellationToken ct) => Read(() => Task.FromResult(new { observer.State, observer.CheckedUsers, observer.DriftedUsers }), ct);
    [HttpGet("users/{id:guid}/snapshots")]
    public Task<IActionResult> Snapshots(Guid id, int skip = 0, int limit = 50, CancellationToken ct = default) => Read(() => policies.SnapshotsAsync(id, skip, limit, ct), ct);
    [HttpPost("preview")]
    public Task<IActionResult> Preview(JsonElement body, CancellationToken ct) => Read(() => policies.PreviewAsync(body.GetProperty("targets").Deserialize<PolicyTarget[]>(Contracts.Wire.Options)!, ct, body.TryGetProperty("mode", out var mode) ? mode.GetString()! : "apply"), ct);
    [HttpPost("commands/{operation}")]
    public Task<IActionResult> Command(string operation, JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var caller = await host.RequireAdministratorAsync(HttpContext, ct);
        if (operation is not ("group.save" or "group.copy-user" or "group.delete" or "assign" or "assign-template" or "apply" or "reset" or "rollback")) throw new HubException("invalid_request", "Unknown group command");
        // Establish/verify group storage before recording this new command's claim;
        // historical claims must not be mistaken for permission to initialize a lost store.
        await policies.EnsureReadyAsync(ct);
        var payload = body.GetProperty("payload"); var commandId = body.GetProperty("commandId").GetGuid();
        Guid? copySource = null;
        if (operation == "group.copy-user")
        {
            if (!payload.TryGetProperty("sourceUserId", out var source) || source.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(source.GetString(), out var sourceId) || sourceId == Guid.Empty)
                throw new HubException("invalid_request", "Invalid source user");
            copySource = sourceId;
            if (copySource == await owners.ReadAsync(ct)) throw new HubException("administrator_protected", "The invitation owner cannot be copied");
        }
        var risk = operation == "assign" || operation == "group.save" && payload.GetProperty("groupRevision").GetInt64() == 0
            ? CommandRisk.Configuration : CommandRisk.Destructive;
        return await commands.ExecuteAsync(caller.UserId, "group-policy." + operation, commandId, body.GetProperty("revision").GetInt64(), payload,
            async (_, token) => await host.AuthorizeAsync(HttpContext, risk, token),
            async token =>
            {
                object result;
                if (operation == "group.copy-user")
                {
                    var source = await ReadSourceAsync(copySource!.Value, token);
                    result = await policies.SaveGroupAsync(payload.GetProperty("id").GetGuid(), 0, payload.GetProperty("name").GetString()!,
                        "", source.ManagedFields, new(Seerr: source.Seerr), caller.UserId, token);
                }
                else if (operation == "group.save")
                {
                    var settings = payload.TryGetProperty("settings", out var value)
                        ? value.Deserialize<AccessTemplateSettings>(Contracts.Wire.Options) ?? throw new HubException("invalid_request", "Missing template settings")
                        : null;
                    result = await policies.SaveGroupAsync(payload.GetProperty("id").GetGuid(), payload.GetProperty("groupRevision").GetInt64(),
                        payload.GetProperty("name").GetString()!, payload.GetProperty("description").GetString() ?? "",
                        payload.GetProperty("managedFields"), settings, caller.UserId, token);
                }
                else if (operation == "group.delete") result = new { deleted = await policies.DeleteGroupAsync(payload.GetProperty("id").GetGuid(), payload.GetProperty("groupRevision").GetInt64(), token) };
                else if (operation == "assign-template")
                {
                    var targets = payload.GetProperty("targets").Deserialize<PolicyTarget[]>(Contracts.Wire.Options)
                        ?? throw new HubException("invalid_request", "Select users");
                    var groupId = payload.GetProperty("groupId");
                    var updated = await policies.AssignTemplateAsync(caller.UserId,
                        groupId.ValueKind == JsonValueKind.Null ? null : groupId.GetGuid(),
                        payload.GetProperty("groupRevision").GetInt64(), targets, token);
                    result = new { updated };
                }
                else if (operation == "assign") result = await policies.AssignAsync(payload.GetProperty("userId").GetGuid(), payload.GetProperty("assignmentRevision").GetInt64(), payload.GetProperty("groupId").ValueKind == JsonValueKind.Null ? null : payload.GetProperty("groupId").GetGuid(), payload.GetProperty("groupRevision").GetInt64(), payload.GetProperty("overrides"), token);
                else
                {
                    var outcomes = await policies.ApplyAsync(caller.UserId, commandId, payload.GetProperty("targets").Deserialize<PolicyTarget[]>(Contracts.Wire.Options)!, operation,
                        payload.TryGetProperty("snapshotId", out var snapshot) ? snapshot.GetGuid() : null, token);
                    result = new { outcomes, skippedAdmins = outcomes.Where(x => x.Status == "administrator_skipped").Select(x => x.UserId), remediationPending = outcomes.Any(x => x.Status == "remediation_pending") };
                }
                return JsonSerializer.SerializeToElement(result is PolicyGroup group ? GroupPolicyService.GroupView(group) : result, Contracts.Wire.Options);
            }, ct: ct);
    });
    private sealed record TemplateSourcePolicy(JsonElement ManagedFields, SeerrDesired? Seerr);
    private async Task<TemplateSourcePolicy> ReadSourceAsync(Guid id, CancellationToken ct)
    {
        var native = HttpContext.RequestServices.GetRequiredService<Jellyfin.Plugin.UserManager.Services.JellyfinUserService>();
        if (await owners.ReadAsync(ct) == id) throw new HubException("administrator_protected", "The invitation owner cannot be copied");
        if (native.GetUser(id) is null) throw new HubException("invalid_request", "Unknown source user");
        var desired = await seerr.ReadTemplateSourceAsync(id, ct);
        await host.RequireAdministratorAsync(HttpContext, ct);
        if (await owners.ReadAsync(ct) == id) throw new HubException("administrator_protected", "The invitation owner cannot be copied");
        return new(JsonSerializer.SerializeToElement(ManagedPolicy.ProjectTemplate(native.GetPolicy(id))), desired);
    }
    private Task<IActionResult> Read<T>(Func<Task<T>> action, CancellationToken ct) => Run(async () => { await host.RequireAdministratorAsync(HttpContext, ct); return await action(); });
    private async Task<IActionResult> Run<T>(Func<Task<T>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try { return new JsonResult(new { apiVersion = "1", ok = true, data = await action() }, Contracts.Wire.Options); }
        catch (SecurityFailure ex) { return Failure(ex.Code, ex.Status); }
        catch (HubException ex) { return Failure(ex.Code, ex.Code == "administrator_protected" ? 403 : ex.Code is "revision_changed" or "command_conflict" or "template_update_active" ? 409 : ex.Retryable ? 503 : 400); }
        catch (Exception ex) when (ex is Jellyfin.Plugin.UserManager.Services.SeerrException or HttpRequestException or IOException) { return Failure("seerr_unavailable", 502); }
        catch (DbUpdateException) { return Failure("revision_changed", 409); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or ArgumentException or InvalidOperationException or FormatException) { return Failure("invalid_request", 400); }
    }
    private IActionResult Failure(string code, int status) => new JsonResult(new { apiVersion = "1", ok = false, error = new { code, message = code, retryable = status >= 500 } }, Contracts.Wire.Options) { StatusCode = status };
}

[ApiController, AllowAnonymous, Route("AccountHub/assets/group-policy.mjs")]
public sealed class GroupPolicyAssetsController : ControllerBase
{
    [HttpGet]
    public IActionResult Script() => File(typeof(GroupPolicyAssetsController).Assembly.GetManifestResourceStream("AccountHub.Web.group-policy.mjs")!, "text/javascript");
}
