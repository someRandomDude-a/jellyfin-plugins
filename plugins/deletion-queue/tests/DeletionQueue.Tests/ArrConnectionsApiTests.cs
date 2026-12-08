using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.DeletionQueue;
using Jellyfin.Plugin.DeletionQueue.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeletionQueue.Tests;

public sealed class ArrConnectionsApiTests : IDisposable
{
    public class Proxy : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Call = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args ?? []);
    }
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class
    { var value = DispatchProxy.Create<T, Proxy>(); ((Proxy)(object)value).Call = call; return value; }
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dq-arr-config-" + Guid.NewGuid().ToString("N"));
    private readonly User user = new("synthetic-admin", "synthetic-auth", "synthetic-reset") { Id = Guid.NewGuid() };
    private readonly QueueRuntime runtime;
    private readonly ArrConnectionsController controller;
    private readonly LiveIdentity identity;
    private bool administrator = true;
    private bool enabled = true;
    private bool reachable = true;
    private string providerVersion = "1.2.3";
    private readonly List<(HttpMethod Method, string Path)> probes = [];

    public ArrConnectionsApiTests()
    {
        var paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? directory : throw new NotSupportedException());
        runtime = new(paths, NullLogger<QueueRuntime>.Instance, TimeProvider.System);
        var users = Fake<IUserManager>((m, _) => m.Name switch
        {
            "GetUserById" => user,
            "GetUserDto" => new UserDto { Id = user.Id, Policy = new UserPolicy { IsDisabled = !enabled, IsAdministrator = administrator } },
            _ => throw new NotSupportedException(m.Name)
        });
        var http = new DefaultHttpContext();
        http.Request.Scheme = "http"; http.Request.Host = new HostString("localhost", 8096);
        http.User = new(new ClaimsIdentity([new("Jellyfin-UserId", user.Id.ToString("D")), new("Jellyfin-IsApiKey", "false")], "synthetic"));
        identity = new(users);
        var clients = Fake<IArrClientFactory>((_, args) => new ArrClient((ArrSource)args[0]!, (ArrConnectionSettings)args[1]!,
            new VerifyHandler((ArrSource)args[0]!, req =>
            {
                probes.Add((req.Method, req.RequestUri!.AbsolutePath));
                return reachable;
             }, () => providerVersion)));
        controller = new(runtime, identity, clients: clients) { ControllerContext = new() { HttpContext = http } };
    }

    private sealed class VerifyHandler(ArrSource source, Func<HttpRequestMessage, bool> respond, Func<string> version) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(
            respond(request) ? new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { appName = source.ToString(), version = version() }))
            } : new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
    }

    private static ArrSettingsBody SaveBody(long revision = 0) => new(Guid.NewGuid(), new(revision, "https://arr.example.test/base", "synthetic-arr-key", false));

    [Fact]
    public void TransientWriterContentionDoesNotFreezeAuthenticatedStorage()
    {
        var command = Guid.NewGuid();
        var historyCount = runtime.History().Count;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "deletion-queue", "queue.sqlite3"),
            Pooling = false
        }.ToString()))
        {
            connection.Open();
            using var blocker = connection.BeginTransaction(deferred: false);
            var busy = Assert.Throws<QueueException>(() => runtime.Write<bool>(command, "fixture", "BlockedWrite",
                _ => throw new InvalidOperationException("The command must not run before a write transaction is acquired.")));
            Assert.Equal("QueueBusy", busy.Code);
            Assert.True(runtime.Available);
        }

        Assert.Equal(historyCount, runtime.History().Count);
        Assert.True(runtime.Write(command, "fixture", "FreshWrite", _ => true));
        Assert.Equal(command, runtime.History().Last().CommandId);
    }

    [Fact]
    public void ExclusiveContentionDuringAuthenticationDoesNotFreezeHistoryOrChangeClaims()
    {
        var requestId = runtime.Write(Guid.NewGuid(), "fixture", "SeedClaimedRequest", state =>
        {
            var proposal = QueueRulesTests.Propose(state);
            proposal.AdministratorApproval = new(Guid.NewGuid(), "approved-snapshot", QueueRulesTests.Now);
            proposal.Claim = new(Guid.NewGuid(), QueueRulesTests.Now, proposal.Target.Fingerprint, proposal.Revision);
            return proposal.Id;
        });
        var retained = JsonSerializer.Serialize(QueueRules.Find(runtime.Read(), requestId));
        var history = runtime.History();
        var seal = Path.Combine(directory, "deletion-queue", "head.seal");
        var sealedHead = File.ReadAllBytes(seal);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "deletion-queue", "queue.sqlite3"),
            Pooling = false
        }.ToString()))
        {
            connection.Open();
            using var exclusive = connection.CreateCommand();
            exclusive.CommandText = "PRAGMA locking_mode=EXCLUSIVE";
            exclusive.ExecuteNonQuery();
            using var blocker = connection.BeginTransaction(deferred: false);

            Assert.Equal("QueueBusy", Assert.Throws<QueueException>(() => runtime.History()).Code);
            Assert.Equal("QueueBusy", Assert.Throws<QueueException>(() => runtime.Read()).Code);
            Assert.Equal("QueueBusy", Assert.Throws<QueueException>(() => runtime.Write<bool>(
                Guid.NewGuid(), "fixture", "BlockedWrite", _ => throw new InvalidOperationException("Command ran without authentication."))).Code);
            Assert.True(runtime.Available);
        }

        Assert.Equal(history, runtime.History());
        Assert.Equal(sealedHead, File.ReadAllBytes(seal));
        Assert.Equal(retained, JsonSerializer.Serialize(QueueRules.Find(runtime.Read(), requestId)));
    }

    [Fact]
    public async Task ConnectionSettingsAreEncryptedPersistedRevisionedAndNeverProjectedWithKey()
    {
        var result = Assert.IsType<OkObjectResult>(await controller.Save("radarr", SaveBody()));
        var status = Assert.IsType<ArrConnectionStatus>(result.Value);
        Assert.True(status.KeyConfigured); Assert.False(status.EffectsEnabled); Assert.Equal(1, status.Revision);
        Assert.DoesNotContain("synthetic-arr-key", JsonSerializer.Serialize(result.Value), StringComparison.Ordinal);
        Assert.Equal("synthetic-arr-key", runtime.Read().Arr.Radarr.ApiKey);
        var bytes = File.ReadAllBytes(Path.Combine(directory, "deletion-queue", "queue.sqlite3"));
        Assert.DoesNotContain("synthetic-arr-key", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal("RevisionChanged", (await Assert.ThrowsAsync<QueueException>(() => controller.Save("radarr", SaveBody()))).Code);
        Assert.True(runtime.Available);
        Assert.IsType<OkObjectResult>(controller.Get("radarr"));
    }

    [Fact]
    public async Task MappingChangesAreProviderScopedRevisionBoundAndAtomicOnInvalidRows()
    {
        var body = SaveBody();
        body = body with { Connection = body.Connection with { PathMappings = [new("/movies", "/native")] } };
        var saved = Assert.IsType<ArrConnectionStatus>(Assert.IsType<OkObjectResult>(await controller.Save("radarr", body)).Value);
        Assert.Single(saved.PathMappings); Assert.Empty(runtime.Read().Arr.Sonarr.PathMappings);
        var before = JsonSerializer.Serialize(runtime.Read().Arr);
        var invalid = new ArrSettingsBody(Guid.NewGuid(), new(1, null, null, false)
        {
            PathMappings = [new("/movies", "/native"), new("/movies/child", "/other")]
        });
        Assert.Equal("AmbiguousArrPathMapping", (await Assert.ThrowsAsync<QueueException>(() => controller.Save("radarr", invalid))).Code);
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().Arr));
        Assert.True(runtime.Available);
        administrator = false;
        await Assert.ThrowsAsync<QueueException>(() => controller.Save("radarr", invalid));
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().Arr));
    }

    [Fact]
    public async Task CurrentNativeRoleAndEnabledStateAreRecheckedInsteadOfTrustingSessionClaims()
    {
        administrator = false;
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => controller.Get("radarr")).Code);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAsync<QueueException>(() => controller.Save("radarr", SaveBody()))).Code);
        administrator = true; enabled = false;
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => controller.Get("radarr")).Code);
        Assert.Equal(0, runtime.Read().Arr.Radarr.Revision);
    }

    [Fact]
    public async Task ApiKeysAndCrossOriginWritesCannotConfigureOrTestProvider()
    {
        controller.HttpContext.User = new(new ClaimsIdentity([new("Jellyfin-UserId", user.Id.ToString("D")), new("Jellyfin-IsApiKey", "true")], "synthetic"));
        Assert.Equal("UserSessionRequired", (await Assert.ThrowsAsync<QueueException>(() => controller.Save("sonarr", SaveBody()))).Code);
        Assert.Equal("UserSessionRequired", (await Assert.ThrowsAsync<QueueException>(() => controller.Test("sonarr", default))).Code);
        controller.HttpContext.User = new(new ClaimsIdentity([new("Jellyfin-UserId", user.Id.ToString("D")), new("Jellyfin-IsApiKey", "false")], "synthetic"));
        controller.Request.Headers.Origin = "https://other.example.test";
        Assert.Equal("OriginRejected", (await Assert.ThrowsAsync<QueueException>(() => controller.Save("sonarr", SaveBody()))).Code);
        Assert.Equal("OriginRejected", (await Assert.ThrowsAsync<QueueException>(() => controller.Test("sonarr", default))).Code);
        Assert.Equal(0, runtime.Read().Arr.Sonarr.Revision);
    }

    [Fact]
    public async Task UnknownSourcesAndMissingKeysCannotBecomePermissiveConnections()
    {
        Assert.Equal("InvalidArrSource", Assert.Throws<QueueException>(() => controller.Get("seerr")).Code);
        var missing = new ArrSettingsBody(Guid.NewGuid(), new(0, "https://arr.example.test", null, true));
        Assert.Equal("ArrNewEndpointNeedsKey", (await Assert.ThrowsAsync<QueueException>(() => controller.Save("radarr", missing))).Code);
        Assert.False(runtime.Read().Arr.Radarr.EffectsEnabled);
    }

    [Fact]
    public async Task ProviderOptInRequiresReviewedContractAndCanBeRevokedOfflineWithoutChangingLegacyPolicy()
    {
        var state = runtime.Read(); var before = JsonSerializer.Serialize(state.Policy);
        var api = new QueueController(runtime, identity, null!, null!, null!, TimeProvider.System, null!) { ControllerContext = controller.ControllerContext };
        Assert.Equal("SeerrExecutionNotSupported", Assert.Throws<QueueException>(() => api.Policy(new(Guid.NewGuid(), state.Policy.Revision, new() { AutomaticDeletion = true, SeerrManagedDeletionAcknowledged = true }))).Code);
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().Policy));
        var optIn = new ArrSettingsBody(Guid.NewGuid(), new(0, "https://arr.example.test", "synthetic-key", true));
        Assert.Equal("ArrEffectContractUnreviewed",
            (await Assert.ThrowsAsync<QueueException>(() => controller.Save("radarr", optIn))).Code);
        Assert.Empty(runtime.Read().Arr.Radarr.ApiKey);
        providerVersion = "6.0.4.10291";
        var saved = Assert.IsType<ArrConnectionStatus>(Assert.IsType<OkObjectResult>(
             await controller.Save("radarr", optIn)).Value);
        Assert.True(saved.EffectsEnabled);
        state = runtime.Read();
        Assert.True(state.Arr.Radarr.EffectsEnabled);
        Assert.False(state.Arr.Sonarr.EffectsEnabled);
        Assert.Equal(before, JsonSerializer.Serialize(state.Policy));
        reachable = false;
        var revoked = await controller.Save("radarr", new(Guid.NewGuid(), new(saved.Revision, null, null, false)));
        Assert.False(Assert.IsType<ArrConnectionStatus>(Assert.IsType<OkObjectResult>(revoked).Value).EffectsEnabled);
        Assert.Equal(2, probes.Count);
    }

    [Fact]
    public async Task FutureConnectionFormatsAreRejectedBeforeCommitWithoutResettingExistingSettings()
    {
        await controller.Save("radarr", SaveBody());
        var before = JsonSerializer.Serialize(runtime.Read().Arr);
        Assert.Throws<QueueException>(() => runtime.Write(Guid.NewGuid(), "fixture", "InvalidFormat", state =>
        {
            state.Arr.Version = 99;
            return true;
        }));
        Assert.True(runtime.Available);
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().Arr));
    }

    [Fact]
    public async Task SaveVerifiesWithGetAndDoesNotPersistAnUnreachableEndpointOrForwardAnOmittedKey()
    {
        await controller.Save("radarr", SaveBody());
        var before = JsonSerializer.Serialize(runtime.Read().Arr);
        var next = SaveBody(1);
        next = next with { Connection = next.Connection with { BaseUrl = "https://another.example.test" } };
        await Assert.ThrowsAsync<QueueException>(() => controller.Save("radarr", next with { Connection = next.Connection with { ApiKey = null } }));
        Assert.Equal((HttpMethod.Get, "/base/api/v3/system/status"), Assert.Single(probes));
        reachable = false;
        Assert.Equal("ConnectionVerificationFailed", (await Assert.ThrowsAsync<QueueException>(() => controller.Save("radarr", next))).Code);
        Assert.Equal((HttpMethod.Get, "/api/v3/system/status"), probes.Last());
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().Arr));
        reachable = true;
        await controller.Save("radarr", next);
        Assert.Equal("https://another.example.test", runtime.Read().Arr.Radarr.BaseUrl);
        Assert.Equal("synthetic-arr-key", runtime.Read().Arr.Radarr.ApiKey);
    }

    [Fact]
    public async Task SeerrSaveRequiresTheCurrentJellyfinIdentityBeforeCommitting()
    {
        var host = Fake<MediaBrowser.Controller.IServerApplicationHost>((method, _) =>
            method.Name == "get_SystemId" ? "fixture-jellyfin" : throw new NotSupportedException(method.Name));
        var api = new QueueController(runtime, identity, null!, null!, host, TimeProvider.System, null!)
            { ControllerContext = controller.ControllerContext };
        var matches = false;
        var reads = new List<HttpMethod>();
        var clients = Fake<ISeerrClientFactory>((_, args) =>
        {
            var candidate = (SeerrSettings)args[0]!;
            return new SeerrClient(new Uri(candidate.BaseUrl), candidate.ApiKey, new SeerrVerifyHandler(
                request => { reads.Add(request.Method); return matches ? "fixture-jellyfin" : "another-jellyfin"; }));
        });
        var body = new IntegrationBody(Guid.NewGuid(), 0, "https://seerr.example.test", "synthetic-key");
        Assert.Equal("ConnectionVerificationFailed", (await Assert.ThrowsAsync<QueueException>(() => api.Integration(body, clients, default))).Code);
        Assert.Equal(0, runtime.Read().Seerr.Revision);
        matches = true;
        Assert.IsType<NoContentResult>(await api.Integration(body, clients, default));
        Assert.Equal(1, runtime.Read().Seerr.Revision);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get }, reads);
    }

    private sealed class SeerrVerifyHandler(Func<HttpRequestMessage, string> server) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { serverId = server(request) }))
            });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(999)]
    [InlineData(-1)]
    public void StartupImportsPublishedMetadataOnceAndPreservesUnsupportedOrMissingSources(int? version)
    {
        var root = Path.Combine(directory, "published");
        var paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException());
        var queueDirectory = Path.Combine(root, "deletion-queue");
        using (var published = new AuthenticatedStore(queueDirectory))
            published.Write(Guid.NewGuid(), "fixture", "AccountHubFormatV2", state => { state.Schema = 2; return true; });
        var metadata = Path.Combine(root, "automatic-deletion-requests", "metadata");
        var keys = Directory.CreateDirectory(Path.Combine(metadata, "keys"));
        var protector = DataProtectionProvider.Create(keys, builder =>
            builder.SetApplicationName("AutomaticDeletionRequests.Metadata.1")).CreateProtector("arr-keys");
        var originalPath = Path.Combine(metadata, "radarr.json");
        var document = new Dictionary<string, object> { ["Url"] = "https://arr.example.test", ["Revision"] = 7L,
            ["ProtectedKey"] = protector.Protect("synthetic-legacy-key") };
        if (version is not null) document["schemaVersion"] = version.Value;
        File.WriteAllBytes(originalPath, JsonSerializer.SerializeToUtf8Bytes(document));
        File.WriteAllText(originalPath + ".installed", "1");
        var retainedPath = originalPath;
        if (version == -1)
        {
            retainedPath += ".fixture-original";
            File.Move(originalPath, retainedPath);
        }
        var original = File.ReadAllBytes(retainedPath);
        using (var upgraded = new QueueRuntime(paths, NullLogger<QueueRuntime>.Instance, TimeProvider.System))
        {
            Assert.Equal(version is null, upgraded.Available);
            Assert.Equal(original, File.ReadAllBytes(retainedPath));
            if (version is null)
            {
                Assert.Equal(3, upgraded.Read().Schema);
                var settings = upgraded.Read().Arr.Radarr;
                Assert.Equal(("https://arr.example.test", "synthetic-legacy-key", 7L), (settings.BaseUrl, settings.ApiKey, settings.Revision));
                Assert.False(settings.EffectsEnabled);
                Assert.Empty(upgraded.Read().Arr.Sonarr.ApiKey);
                Assert.DoesNotContain(settings.ApiKey, JsonSerializer.Serialize(ArrRemovalRules.Status(settings)));
            }
        }
        if (version is not null)
        {
            using var unchanged = new AuthenticatedStore(queueDirectory);
            Assert.Equal(2, unchanged.Read().Schema);
            Assert.Empty(unchanged.Read().Arr.Radarr.ApiKey);
            if (version == -1) Assert.False(File.Exists(originalPath));
        }
        else
        {
            File.WriteAllText(originalPath, "invalid after cutover");
            using var reopened = new QueueRuntime(paths, NullLogger<QueueRuntime>.Instance, TimeProvider.System);
            Assert.Equal("synthetic-legacy-key", reopened.Read().Arr.Radarr.ApiKey);
            Assert.Single(reopened.History(), entry => entry.Kind == "BoundedRejectionV3");
        }
    }

    [Fact]
    public void ConsolidatedPublishedUpgradeDoesNotCopySeerrCredentialsOrEnableArrEffects()
    {
        var state = new QueueState { Schema = 2, Seerr = new() { BaseUrl = "https://seerr.example.test", ApiKey = "synthetic-seerr-key" } };
        var proposal = QueueRulesTests.Propose(state);
        var consent = new Consent(Answer.No, "original-snapshot", QueueRulesTests.Now);
        proposal.Consents[user.Id] = consent;
        QueueMigrations.UpgradeToV3(state);
        Assert.Equal(3, state.Schema);
        Assert.Equal("synthetic-seerr-key", state.Seerr.ApiKey);
        Assert.Equal("", state.Arr.Radarr.ApiKey);
        Assert.Equal("", state.Arr.Sonarr.ApiKey);
        Assert.False(state.Arr.Radarr.EffectsEnabled);
        Assert.False(state.Arr.Sonarr.EffectsEnabled);
        Assert.Equal("original-snapshot", proposal.Consents[user.Id].Snapshot);
    }

    public void Dispose()
    {
        runtime.Dispose();
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); // Fixture-owned synthetic state only.
    }
}
