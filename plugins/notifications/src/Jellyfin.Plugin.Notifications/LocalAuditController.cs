using AccountHub.Api;
using AccountHub.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Notifications;

[ApiController, Authorize, Route("Notifications/api/v1/audit"), RequestSizeLimit(4096)]
public sealed class LocalAuditController(INotificationHost host, LocalAuditReader reader, IServiceProvider services) : ControllerBase
{
    public sealed record ExportRequest(long Before = 0, int Limit = 25, string Format = "json");
    [HttpGet]
    public Task<IActionResult> Read([FromQuery] long before = 0, [FromQuery] int limit = 25, CancellationToken ct = default)
        => Run(async () => new { page = await reader.ReadAsync(before, limit, ct), hubForwardingConfigured = services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(NotificationIntegration.HubAuditKey) is not null }, ct);

    [HttpPost("export")]
    public Task<IActionResult> Export(ExportRequest request, CancellationToken ct) => Run(async () =>
    {
        if (request.Format is not ("json" or "csv")) throw new NotificationException("invalid_request", "Choose JSON or CSV");
        var page = await reader.ReadAsync(request.Before, request.Limit, ct);
        return new { format = request.Format, content = LocalAuditReader.Export(page, request.Format), page.NextBefore, page.HasMore, page.Scope };
    }, ct);

    private async Task<IActionResult> Run<T>(Func<Task<T>> action, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            // Both operations require a live elevated administrator session, never API keys or cookie-only auth.
            var user = await host.CurrentUserAsync(HttpContext, ct);
            if (user is null || !await host.UserExistsAsync(user.Value, ct) || !await host.IsAdministratorAsync(user.Value, ct) ||
                Request.Headers.Authorization.Count != 1 || string.IsNullOrWhiteSpace(Request.Headers.Authorization) ||
                Request.Headers.TryGetValue("Origin", out var origin) && origin != $"{Request.Scheme}://{Request.Host}")
                throw new NotificationException("unauthorized", "Current administrator required", 403);
            await host.AuthorizeAuditAsync(HttpContext, ct);
            return new JsonResult(Contract.Success((await action())!), Contract.Json);
        }
        catch (NotificationException error) { return StatusCode(error.Status, Contract.Failure(error.Code, "Audit request denied or invalid", error.Status >= 500)); }
        catch (Exception error) when (error is not OperationCanceledException)
        { return StatusCode(503, Contract.Failure("audit_unavailable", "Restore original audit storage and keys or use a compatible plugin; no data was reset", true)); }
    }
}
