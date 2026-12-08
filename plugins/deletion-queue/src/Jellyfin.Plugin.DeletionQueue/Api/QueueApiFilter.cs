using System.Collections.Concurrent;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Http;
using System.Text.Json;
using AccountHub.Api;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DeletionQueue.Api;

public sealed class QueueApiFilter(int maximumBodyBytes = 32768) : IAsyncResourceFilter, IAsyncActionFilter
{
    private static readonly ConcurrentDictionary<string, (long Minute, int Count)> Budgets = new();
    // A workspace loads several independent editors/status surfaces. Permit a
    // normal tab-opening burst while retaining a fixed global execution bound.
    private static readonly SemaphoreSlim ConcurrentOperations = new(16, 16);

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        context.HttpContext.Response.Headers.CacheControl = "private, no-store";
        context.HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
        var entered = false;
        var invokedNext = false;
        async Task Fail(IActionResult result)
        {
            if (!invokedNext) context.Result = result;
            else if (!context.HttpContext.Response.HasStarted) await result.ExecuteResultAsync(context);
            else context.HttpContext.Abort(); // Never append an error to a partially serialized response.
        }
        try
        {
            if (!WithinBudget(context.HttpContext.User.FindFirst("Jellyfin-UserId")?.Value)) {
                context.HttpContext.Response.Headers["Retry-After"] = (60 - DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 60).ToString(System.Globalization.CultureInfo.InvariantCulture);
                context.Result = new ObjectResult(new { code = "RateLimited" }) { StatusCode = 429 }; return;
            }
            entered = await ConcurrentOperations.WaitAsync(0, context.HttpContext.RequestAborted);
            if (!entered) {
                context.Result = Failure(new QueueException("QueueBusy"), context.HttpContext.Response); return;
            }
            if (request.Method is not ("GET" or "HEAD"))
            {
                LiveIdentity.RequireSameOrigin(request);
                if (request.Method == "DELETE" && request.ContentLength is null or 0 && !request.Headers.ContainsKey("Transfer-Encoding"))
                { invokedNext = true; await next(); return; }
                if (maximumBodyBytes is < 1024 or > 262144) throw new QueueException("InvalidRequestBudget");
                request.EnableBuffering(bufferThreshold: 32768, bufferLimit: maximumBodyBytes + 1L);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.HttpContext.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var json = await JsonDocument.ParseAsync(request.Body, new JsonDocumentOptions { MaxDepth = 16 }, timeout.Token);
                if (!UniqueProperties(json.RootElement)) { context.Result = new BadRequestObjectResult(new { code = "AmbiguousJson" }); return; }
                request.Body.Position = 0;
            }
            // Existing consent/Undo/history remain reachable when a dependency
            // fails. Only new intake requires the shared notification owner.
            var path = new PathString(request.Path.Value?.TrimEnd('/'));
            if (HttpMethods.IsPost(request.Method) && (path == "/DeletionQueue/proposals" ||
                path.StartsWithSegments("/DeletionQueue/targets") && path.Value!.EndsWith("/preview", StringComparison.OrdinalIgnoreCase)))
            {
                var services = context.HttpContext.RequestServices;
                if (!await new NotificationsClient(services).ReadyForRegisteredTypesAsync(context.HttpContext.RequestAborted))
                { context.Result = new ObjectResult(new { code = "NotificationsRequired" }) { StatusCode = 503 }; return; }
            }
            invokedNext = true;
            var executed = await next();
            if (executed.Exception is not null && !executed.ExceptionHandled)
            { executed.ExceptionHandled = true; await Fail(Failure(executed.Exception, context.HttpContext.Response)); }
        }
        catch (JsonException) { await Fail(new BadRequestObjectResult(new { code = "InvalidJson" })); }
        catch (BadHttpRequestException e) { await Fail(new StatusCodeResult(e.StatusCode)); }
        catch (IOException) { await Fail(new StatusCodeResult(413)); }
        catch (OperationCanceledException) { await Fail(new StatusCodeResult(408)); }
        catch (Exception e) { await Fail(Failure(e, context.HttpContext.Response)); }
        finally { if (entered) ConcurrentOperations.Release(); }
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        try
        {
            var executed = await next();
            if (executed.Exception is not null && !executed.ExceptionHandled)
            { executed.Result = Failure(executed.Exception, context.HttpContext.Response); executed.ExceptionHandled = true; }
        }
        catch (Exception e) { context.Result = Failure(e, context.HttpContext.Response); }
    }

    private static bool UniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject()) if (!names.Add(property.Name) || !UniqueProperties(property.Value)) return false;
        }
        if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) if (!UniqueProperties(item)) return false;
        return true;
    }

    private static bool WithinBudget(string? user)
    {
        if (user is null) return true;
        var minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
        if (Budgets.Count >= 4096)
        {
            foreach (var old in Budgets.Where(b => b.Value.Minute < minute - 1)) Budgets.TryRemove(old.Key, out _);
            if (!Budgets.ContainsKey(user) && Budgets.Count >= 4096) return false;
        }
        var budget = Budgets.AddOrUpdate(user, (minute, 1), (_, old) => old.Minute == minute ? (minute, old.Count + 1) : (minute, 1));
        return budget.Count <= 120;
    }

    private static ObjectResult Failure(Exception e, HttpResponse response)
    {
        var code = e switch
        {
            QueueException qe => qe.Code,
            UnauthorizedAccessException => "AccessDenied",
            IntegrityException => "IntegrityUnavailable",
            HttpRequestException or TaskCanceledException => "UpstreamUnavailable",
            _ => "OperationUnavailable"
        };
        var status = code switch
        {
            "NotFound" or "TargetUnavailable" => 404,
            "UserSessionRequired" => 401,
            "AccessDenied" or "OwnerOnly" or "ProposalNotPermitted" or "ConsentNotPermitted" or "OriginRejected" => 403,
            "IntegrityUnavailable" or "UpstreamUnavailable" or "OperationUnavailable" => 503,
            "QueueBusy" => 429,
            _ => 409
        };
        if (code == "QueueBusy" && !response.HasStarted) response.Headers["Retry-After"] = "2";
        return new ObjectResult(new { code }) { StatusCode = status };
    }
}
