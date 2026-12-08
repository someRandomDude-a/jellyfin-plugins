using AccountHub.Core;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;

namespace AccountHub;

public sealed class NativeUserCreationMiddleware(RequestDelegate next, IServerConfigurationManager configuration)
{
    private const string NativeRoute = "/Users/New";
    internal static readonly object Admission = new();
    // Jellyfin also captures BaseUrl when configuring its route branch.
    private readonly string? baseUrl = configuration.GetNetworkConfiguration().BaseUrl;

    public Task InvokeAsync(HttpContext context, UserCreationQueue queue, IAuthorizationContext authorization)
    {
        var path = NativeCreationPath(context.Request);
        return path is not null && IsConfiguredPath(path, baseUrl)
            ? AdmitAsync(context, next, queue, authorization) : next(context);
    }

    internal static async Task AdmitAsync(HttpContext context, RequestDelegate next, UserCreationQueue queue, IAuthorizationContext authorization)
    {
        // Use the uncached HttpRequest overload. This is only a queue eligibility
        // check; the real request still goes through Security and Jellyfin auth.
        var caller = await authorization.GetAuthorizationInfo(context.Request);
        if (!caller.IsAuthenticated || (!caller.IsApiKey && (caller.User is not { } user
            || user.HasPermission(PermissionKind.IsDisabled) || !user.HasPermission(PermissionKind.IsAdministrator))))
        { await next(context); return; }

        var entered = false;
        try
        {
            await queue.RunNativeAsync(async () =>
            {
                entered = true;
                context.Items[Admission] = true;
                try { await next(context); }
                finally { context.Items.Remove(Admission); }
                return true;
            }, context.RequestAborted);
        }
        catch (HubException ex) when (!entered && ex.Code == UserCreationQueue.BusyCode)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(new { error = new { code = ex.Code, message = ex.Message, retryable = true } }, context.RequestAborted);
        }
        catch (OperationCanceledException) when (!entered && context.RequestAborted.IsCancellationRequested) { }
    }

    internal static string? NativeCreationPath(HttpRequest request) => HttpMethods.IsPost(request.Method)
        && request.Path.Value?.TrimEnd('/') is { } path && path.EndsWith(NativeRoute, StringComparison.OrdinalIgnoreCase)
            ? path : null;

    internal static bool IsConfiguredPath(string path, string? prefix) =>
        string.Equals(path, (prefix?.TrimEnd('/') ?? "") + NativeRoute, StringComparison.OrdinalIgnoreCase);
}
