using System.Security.Claims;
using System.Text.Json;
using DeletionQueue.Core;
using Jellyfin.Plugin.DeletionQueue.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeletionQueue.Tests;

public sealed class QueueApiFilterTests
{
    private static ResourceExecutingContext Context(string user)
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("Jellyfin-UserId", user)], "test"));
        http.Request.Method = "GET";
        return new ResourceExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>(), new List<IValueProviderFactory>());
    }

    private static ResourceExecutedContext Completed(ResourceExecutingContext context) => new(context, context.Filters);

    [Fact]
    public async Task BusyStorageActionReturnsQueueBusyWithRetryAfter()
    {
        var resource = Context(Guid.NewGuid().ToString());
        var action = new ActionExecutingContext(resource, resource.Filters, new Dictionary<string, object?>(), new object());
        var executed = new ActionExecutedContext(action, action.Filters, action.Controller)
        {
            Exception = new QueueException("QueueBusy")
        };

        await new QueueApiFilter().OnActionExecutionAsync(action, () => Task.FromResult(executed));

        Assert.True(executed.ExceptionHandled);
        var result = Assert.IsType<ObjectResult>(executed.Result);
        Assert.Equal(429, result.StatusCode);
        Assert.Equal("QueueBusy", JsonSerializer.SerializeToElement(result.Value).GetProperty("code").GetString());
        Assert.Equal("2", action.HttpContext.Response.Headers["Retry-After"].ToString());
    }

    [Theory]
    [InlineData("/DeletionQueue/proposals/")]
    [InlineData("/DeletionQueue/targets/items/52fdf758-8db0-41f4-b98b-2528e14befba/PREVIEW/")]
    public async Task NewIntakeRequiresNotificationsForAllRoutedSpellings(string path)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var context = Context(Guid.NewGuid().ToString());
        context.HttpContext.RequestServices = services;
        var request = context.HttpContext.Request;
        request.Method = "POST";
        request.Path = path;
        using var body = new MemoryStream("{}"u8.ToArray());
        request.Body = body;
        var invoked = false;
        await new QueueApiFilter().OnResourceExecutionAsync(context, () =>
        {
            invoked = true;
            return Task.FromResult(Completed(context));
        });
        Assert.False(invoked);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(503, result.StatusCode);
        Assert.Contains("NotificationsRequired", JsonSerializer.Serialize(result.Value));
    }

    [Fact]
    public async Task BudgetExhaustionReturnsBoundedRetryAfterWithoutChangingBudget()
    {
        var filter = new QueueApiFilter();
        var user = Guid.NewGuid().ToString();
        var limited = false;
        // A minute boundary can reset the window once; keep this test bounded.
        for (var i = 0; i < 241; i++)
        {
            var context = Context(user);
            await filter.OnResourceExecutionAsync(context, () => Task.FromResult(Completed(context)));
            if (context.Result is not ObjectResult { StatusCode: 429 } result) continue;
            Assert.Contains("RateLimited", System.Text.Json.JsonSerializer.Serialize(result.Value));
            Assert.InRange(int.Parse(context.HttpContext.Response.Headers["Retry-After"].ToString()), 1, 60);
            limited = true; break;
        }
        Assert.True(limited);
    }

    [Fact]
    public async Task ConcurrentSaturationReturnsQueueBusyAndReleasesSlots()
    {
        var filter = new QueueApiFilter();
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new List<Task>();
        var running = 0;
        try
        {
            for (var i = 0; i < 16; i++)
            {
                var context = Context(Guid.NewGuid().ToString());
                pending.Add(filter.OnResourceExecutionAsync(context, async () => { running++; await release.Task; return Completed(context); }));
            }
            Assert.Equal(16, running); // A normal workspace burst is admitted, not silently rejected at the old bound.
            var blocked = Context(Guid.NewGuid().ToString());
            await filter.OnResourceExecutionAsync(blocked, () => throw new InvalidOperationException("Must not execute a saturated request"));
            var result = Assert.IsType<ObjectResult>(blocked.Result);
            Assert.Equal(429, result.StatusCode);
            Assert.Contains("QueueBusy", System.Text.Json.JsonSerializer.Serialize(result.Value));
            Assert.Equal("2", blocked.HttpContext.Response.Headers["Retry-After"].ToString());
        }
        finally { release.TrySetResult(true); await Task.WhenAll(pending); }
        var recovered = Context(Guid.NewGuid().ToString());
        await filter.OnResourceExecutionAsync(recovered, () => Task.FromResult(Completed(recovered)));
        Assert.Null(recovered.Result);
    }
}
