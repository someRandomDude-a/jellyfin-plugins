using System.Reflection;
using System.Text.Json;
using AccountHub;
using AccountHub.Api;
using AccountHub.Core;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.UserManager.Data;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AccountHub.Tests;

public sealed class SelfServiceInputTests
{
    private sealed class OwnedLifecyclePool(string path) : IDisposable
    {
        public void Dispose()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadWrite, Cache = SqliteCacheMode.Shared,
                Pooling = true, DefaultTimeout = 10
            }.ToString());
            SqliteConnection.ClearPool(connection);
        }
    }
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class
    {
        var value = DispatchProxy.Create<T, ResetSessionTests.Proxy>(); ((ResetSessionTests.Proxy)(object)value).Call = call; return value;
    }
    public static IEnumerable<object[]> InvalidTokens()
    {
        foreach (var route in new[] { "reset.lookup", "reset.session", "reset.complete", "link.lookup", "link.confirm" })
        foreach (var text in new[] { "null", "[]", "1", "{}", "{\"token\":null}", "{\"token\":1}", "{\"token\":false}", "{\"token\":{}}", "{\"token\":[]}", "{\"token\":\"bad\"}", "{\"token\":\"" + new string('a', 44) + "\"}", "{\"token\":\"" + new string('a', 42) + "!\"}", "{\"token\":\"" + new string('a', 43) + "\",\"token\":\"" + new string('b', 43) + "\"}" })
            yield return [route, text];
    }

    [Theory, MemberData(nameof(InvalidTokens))]
    public async Task MalformedInputsReturnSafe400BeforeLookupOrNativeEffects(string route, string text)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var user = new User("synthetic-user", "auth", "reset") { Id = Guid.NewGuid() };
        using var services = Services(user);
        var context = new DefaultHttpContext();
        if (route != "reset.lookup") context.Request.Headers.Authorization = "MediaBrowser Token=\"synthetic-session\"";
        // Null effect/provider dependencies deliberately fail if malformed data gets past validation.
        var controller = new SelfServiceController(new HubHost(services, f.Store, new(f.Store, f.Clock)), null!, null!, null!, null!, new(f.Clock), null!, null!)
        { ControllerContext = new() { HttpContext = context } };
        var body = JsonDocument.Parse(text).RootElement;
        var result = await (route switch
        {
            "reset.lookup" => controller.LookupReset(body, default), "reset.session" => controller.ResetSession(body, default),
            "reset.complete" => controller.CompleteReset(body, default), "link.lookup" => controller.LookupLink(body, default),
            _ => controller.Confirm(body, default)
        });
        AssertInvalid(result); Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.True((await f.Store.VerifyAuditAsync()).Valid);
    }

    private static ServiceProvider Services(User user) => new ServiceCollection()
        .AddSingleton(Fake<IUserManager>((method, _) => method.Name == "GetUserById" ? user : throw new NotSupportedException()))
        .AddSingleton(Fake<IAuthorizationContext>((method, _) => method.Name == "GetAuthorizationInfo" ? Task.FromResult(new AuthorizationInfo { IsAuthenticated = true, User = user, Token = "synthetic-session" }) : throw new NotSupportedException()))
        .BuildServiceProvider();
    private static void AssertInvalid(IActionResult result)
    {
        var response = Assert.IsType<JsonResult>(result); Assert.Equal(400, response.StatusCode);
        var body = JsonSerializer.SerializeToElement(response.Value, AccountHub.Api.Contracts.Wire.Options);
        Assert.False(body.GetProperty("ok").GetBoolean()); Assert.Equal("invalid_request", body.GetProperty("error").GetProperty("code").GetString());
        Assert.False(body.GetProperty("error").GetProperty("retryable").GetBoolean());
    }

    [Theory]
    [InlineData("null")] [InlineData("false")] [InlineData("[]")] [InlineData("{}")]
    [InlineData("missing")] [InlineData("oversized")]
    public async Task InvalidConfirmationAndPasswordDoNotConsumeValidChallengesOrResets(string value)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); using var pool = new OwnedLifecyclePool(f.Paths.Database);
        var user = new User("synthetic-user", "auth", "reset") { Id = Guid.NewGuid() };
        using var services = Services(user); var host = new HubHost(services, f.Store, new(f.Store, f.Clock));
        var lifecycle = new PluginStore(f.Paths.DataDirectory, "account-hub.db"); await lifecycle.InitializeAsync();
        var links = new DiscordLinkService(f.Store, f.Clock); var link = await links.PrepareAsync("123456789012345678", default);
        var reset = new string('a', 43); await lifecycle.CreateResetTokenAsync(new ResetTokenRecord { TokenHash = DiscordLinkService.Hash(reset), JellyfinUserId = user.Id.ToString("N"), CreatedByUserId = "synthetic", CreatedAt = 1, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds() });
        var context = new DefaultHttpContext(); context.Request.Headers.Authorization = "MediaBrowser Token=\"synthetic-session\"";
        var controller = new SelfServiceController(host, links, null!, lifecycle, null!, new(f.Clock), null!, null!) { ControllerContext = new() { HttpContext = context } };
        string Input(string token, string field) => "{\"token\":\"" + token + "\"" + (value == "missing" ? "" : ",\"" + field + "\":" + (value == "oversized" ? JsonSerializer.Serialize(new string('x', 1025)) : value)) + "}";
        AssertInvalid(await controller.Confirm(JsonDocument.Parse(Input(link, "confirmation")).RootElement, default));
        AssertInvalid(await controller.CompleteReset(JsonDocument.Parse(Input(reset, "password")).RootElement, default));
        Assert.NotNull(await links.LookupAsync(link, default)); Assert.Null((await lifecycle.GetResetTokenAsync(DiscordLinkService.Hash(reset)))!.UsedAt);
        Assert.Null(await lifecycle.GetLinkByJellyfinUserIdAsync(user.Id.ToString("N")));
    }
}
