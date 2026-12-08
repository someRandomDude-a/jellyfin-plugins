using System.Text.Json;
using AccountHub.Api.Contracts;
using AccountHub.Core;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AccountHub.Api;

[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("AccountHub/api/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminController(HubStore store, IAuthorizationContext authorization, HubWorkerHealth workers, HubIntegrationStatus integrations) : ControllerBase
{
    [HttpGet("health")]
    public Task<IActionResult> Health() => ForAdministratorAsync(() => Task.FromResult<IActionResult>(Envelope(
        ApiResponse.Success(new { ready = store.Ready, database = store.Ready ? "ok" : "unavailable", errorCode = store.FailureCode,
            backgroundWorkReady = workers.Healthy, backgroundWorkScope = "hub-local-only", workers = workers.Snapshot() }),
        store.Ready ? 200 : 503)));

    [HttpGet("status")]
    public Task<IActionResult> Status(CancellationToken ct) => ForAdministratorAsync(async () =>
    {
        var observed = await integrations.ReadAsync(ct);
        return Envelope(ApiResponse.Success(new
        {
        hostVersion = ProducerDispatcher.HostVersion,
        targetAbi = typeof(MediaBrowser.Controller.Library.IUserManager).Assembly.GetName().Version?.ToString(),
        stage = "integration-preview",
        backgroundWorkReady = workers.Healthy, backgroundWorkScope = "hub-local-only", workers = workers.Snapshot(),
        capabilities = new[] { "audit", "managementWrites", "notifications", "bell", "invites", "discord", "seerr", "security", "domains" },
        integrations = observed,
        features = new { audit = store.Ready, managementWrites = store.Ready, notifications = store.Ready && observed["notifications"].Available,
            bell = store.Ready && observed["notifications"].Available, invites = store.Ready,
            discord = observed["discord"].Available, seerr = observed["seerr"].Available,
            security = observed["security"].Available, domains = observed["deletionQueue"].Available || observed["privateSyncPlay"].Available }
        }));
    });

    // WorkspaceController owns audit query/export under live administrator and
    // CommandRisk.Audit authorization (no fresh-proof requirement for operational reads).
    private async Task<IActionResult> ForAdministratorAsync(Func<Task<IActionResult>> action)
    {
        var info = await authorization.GetAuthorizationInfo(HttpContext);
        if (!info.IsAuthenticated || info.IsApiKey || info.UserId == Guid.Empty)
            return Envelope(ApiResponse.Failure("unauthorized", "A current administrator session is required"), 403);
        return await action();
    }

    private static ContentResult Envelope(ApiResponse response, int status = 200) => new()
    {
        Content = JsonSerializer.Serialize(response, Wire.Options), ContentType = "application/json; charset=utf-8", StatusCode = status
    };
}
