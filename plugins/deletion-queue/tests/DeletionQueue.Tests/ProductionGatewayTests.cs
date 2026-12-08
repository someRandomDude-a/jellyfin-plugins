using System.Net;
using System.Reflection;
using System.Text.Json;
using AccountHub.Api;
using Jellyfin.Data;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.DeletionQueue;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Users;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace DeletionQueue.Tests;

public sealed class ProductionGatewayTests : IDisposable
{
    public class Proxy : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Call = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args ?? []);
    }
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class
    { var fake = DispatchProxy.Create<T, Proxy>(); ((Proxy)(object)fake).Call = call; return fake; }
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = QueueRulesTests.Now; public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct) => Task.FromResult(send(message)); }
    private sealed class Factory(Func<HttpRequestMessage, HttpResponseMessage> send) : ISeerrClientFactory
    { public SeerrClient Create(SeerrSettings settings) => new(new Uri(settings.BaseUrl), settings.ApiKey, new Handler(send)); }
    private sealed class ArrFactory(Func<HttpRequestMessage, HttpResponseMessage> send) : IArrClientFactory
    { public ArrClient Create(ArrSource source, ArrConnectionSettings settings) => new(source, settings, new Handler(send)); }

    private readonly string directory = Path.Combine(Path.GetTempPath(), "dq-production-gateway-" + Guid.NewGuid().ToString("N"));
    private readonly Clock clock = new();
    private readonly User owner = new("owner", "auth", "reset") { Id = Guid.NewGuid() };
    private readonly User restricted = new("restricted", "auth", "reset") { Id = Guid.NewGuid() };
    private readonly User requester = new("requester", "auth", "reset") { Id = Guid.NewGuid() };
    private bool attributeToRequester;
    private Guid lastRuleActor;
    private readonly Movie movie = new() { Id = Guid.NewGuid(), Name = "Fixture movie", Path = "/movies/fixture/movie.mkv", ProviderIds = new() { ["Tmdb"] = "1" } };
    private readonly QueueRuntime runtime;
    private readonly Jellyfin.Plugin.AutomaticDeletionRequests.RuleStore ruleStore;
    private readonly TargetResolver targets;
    private readonly LiveIdentity identity;
    private readonly SeerrExecutionGateway gateway;
    private readonly ActivityFence fence = new();
    private DateTime? historical;
    private bool noHistoryRecord;
    private bool historyReadFails;
    private Action? historyReadAction;
    private bool nativePlaying;
    private bool timeout;
    private bool deleted;
    private bool administrator;
    private int deletes;
    private bool unfulfilled;
    private bool pendingOnly;
    private bool otherRequestOwner;
    private int declines;
    private bool nativeGone;
    private bool wrongSeerrServer;
    private bool missingMediaRecord;
    private int recordTmdb=1;
    private int managedServiceId;
    private int? record4KStatus;
    private Action? mediaReadAction;
    private int claimedMediaReads;
    private string? mediaResponse;
    private readonly ServiceProvider seerrProvider;
    private bool sharedSeerrEnabled;
    private int sharedSeerrOpens;
    private readonly ServiceProvider rulesProvider;
    private int ruleChecks;
    private int denyRuleAt = int.MaxValue;
    private Action<int>? ruleCheckAction;
    private Action? seerrUserReadAction;

    public ProductionGatewayTests()
    {
        var paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? directory : throw new NotSupportedException(m.Name));
        runtime = new QueueRuntime(paths, NullLogger<QueueRuntime>.Instance, clock);
        ruleStore = new(paths);
        Assert.False(runtime.CollectorHealthy); // A persisted healthy heartbeat cannot bypass restart warm-up.
        runtime.MarkCollectorStarted();
        var users = Fake<IUserManager>((m, args) => m.Name switch
        {
            "GetUsers" => new[] { owner, restricted,requester },
            "GetUserById" => (Guid)args[0]! == owner.Id ? owner : (Guid)args[0]! == requester.Id?requester:restricted,
            "GetUserDto" => new UserDto { Id = ((User)args[0]!).Id, Policy = new UserPolicy { IsDisabled = ((User)args[0]!).Id == restricted.Id || ((User)args[0]!).HasPermission(Jellyfin.Database.Implementations.Enums.PermissionKind.IsDisabled),
                IsAdministrator = ((User)args[0]!).Id == owner.Id && administrator } },
            _ => throw new NotSupportedException(m.Name)
        });
        var library = Fake<ILibraryManager>((m, _) => m.Name switch
        { "GetItemById" => nativeGone ? null : movie, "GetItemList" => new BaseItem[] { movie }, _ => throw new NotSupportedException(m.Name) });
        var data = Fake<IUserDataManager>((m, args) =>
        {
            if (m.Name != "GetUserData") throw new NotSupportedException(m.Name);
            if (historyReadFails) throw new IOException("synthetic native-history read failure");
            historyReadAction?.Invoke();
            if (noHistoryRecord) return null;
            var value = Activator.CreateInstance(m.ReturnType)!;
            if (((User)args[0]!).Id == restricted.Id) m.ReturnType.GetProperty("LastPlayedDate")!.SetValue(value, historical);
            return value;
        });
        var sessions = Fake<ISessionManager>((m, _) => m.Name == "get_Sessions" ? nativePlaying ? new[] { new SessionInfo(null!, NullLogger.Instance) { NowPlayingItem = new BaseItemDto { Id = movie.Id }, UserId = owner.Id } } : Array.Empty<SessionInfo>() : throw new NotSupportedException(m.Name));
        var host = Fake<IServerApplicationHost>((m, _) => m.Name == "get_SystemId" ? "fixture-server" : throw new NotSupportedException(m.Name));
        var clients = new Factory(Send);
        var arrClients = new ArrFactory(ArrSend);
        var sources = Fake<IMediaSourceManager>((m, _) => m.Name == "GetStaticMediaSources" ? new List<MediaBrowser.Model.Dto.MediaSourceInfo> {
            new() { Path = movie.Path, Size = 1234, Protocol = MediaBrowser.Model.MediaInfo.MediaProtocol.File, VideoType = MediaBrowser.Model.Entities.VideoType.VideoFile }
        } : throw new NotSupportedException(m.Name));
        var arrTargets = new ArrTargetResolver(library, users, sources, runtime, arrClients);
        seerrProvider = new ServiceCollection()
            .AddKeyedSingleton<Func<CancellationToken, Task<(string BaseUrl, Func<string, int, CancellationToken, Task<JsonElement>> Read)?>>>(
                SeerrRequesterContract.ServiceKey, (_, _) => OpenSharedSeerrAsync)
            .BuildServiceProvider();
        targets = new TargetResolver(library, users, runtime, host, clients, arrTargets, new(seerrProvider));
        identity = new LiveIdentity(users);
        var inventory = new ActivityInventory(library, users, data, sessions, runtime, targets, clock);
        var ruleServices = new ServiceCollection();
        ruleServices.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AutomaticRuleValidationClient.ServiceKey,
            (_, _) => (json, _) => {using var body=JsonDocument.Parse(json);lastRuleActor=body.RootElement.GetProperty("actorId").GetGuid();ruleChecks++;ruleCheckAction?.Invoke(ruleChecks);return Task.FromResult(Contract.Serialize(new { matches = ruleChecks < denyRuleAt }));});
        rulesProvider = ruleServices.BuildServiceProvider();
        var direct = new DirectArrExecutionGateway(runtime, arrTargets, identity, inventory, fence, clock, arrClients, new(rulesProvider), ruleStore, targets);
        gateway = new SeerrExecutionGateway(runtime, targets, identity, inventory, fence, clock, clients, new(rulesProvider), direct);
        runtime.Write(Guid.NewGuid(), "fixture", "Configure", state =>
        {
            state.Seerr = new() { BaseUrl = "https://seerr.invalid", ApiKey = "synthetic-key", JellyfinServerId = "fixture-server" };
            state.Arr.Radarr = new() { BaseUrl = "https://radarr.invalid", ApiKey = "synthetic-arr-key", EffectsEnabled = true };
            state.Policy.AutomaticDeletion = true; state.Policy.SeerrManagedDeletionAcknowledged = true;
            state.CoverageHealthy = true; state.CoverageSince = clock.Now.AddDays(-30); state.LastHeartbeat = clock.Now;
            return true;
        });
    }
    private Task<(string BaseUrl, Func<string, int, CancellationToken, Task<JsonElement>> Read)?> OpenSharedSeerrAsync(CancellationToken ct)
    {
        if (!sharedSeerrEnabled)
            return Task.FromResult<(string, Func<string, int, CancellationToken, Task<JsonElement>>)?>(null);
        sharedSeerrOpens++;
        return Task.FromResult<(string, Func<string, int, CancellationToken, Task<JsonElement>>)?>(
            ("https://shared-seerr.invalid", async (operation, id, token) =>
            {
                var path = operation switch
                {
                    SeerrRequesterContract.ServerId => "settings/jellyfin",
                    SeerrRequesterContract.Movie => $"movie/{id}",
                    SeerrRequesterContract.User => $"user/{id}",
                    _ => throw new InvalidOperationException("Unexpected shared Seerr read.")
                };
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://shared-seerr.invalid/api/v1/" + path);
                using var response = Send(request);
                var json = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(token));
                return operation == SeerrRequesterContract.ServerId ? json.GetProperty("serverId") : json;
            }));
    }
    private HttpResponseMessage ArrSend(HttpRequestMessage request)
    {
        if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Intake/blocked execution fixture must not mutate Arr");
        var record = JsonSerializer.Serialize(new { id = 123, tmdbId = 1, path = "/movies/fixture", hasFile = true,
            movieFile = new { id = 10, movieId = 123, relativePath = "movie.mkv", size = 1234 } });
        return new(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath == "/api/v3/movie" ? "[" + record + "]" : record) };
    }
    private HttpResponseMessage Send(HttpRequestMessage request)
    {
        if(request.Method==HttpMethod.Get&&request.RequestUri!.AbsolutePath=="/api/v1/movie/1"){
            // Recheck resolution, final resolution, then final dispatch record read.
            if(runtime.Read().Proposals.Any(p=>p.Status==ProposalStatus.Claimed)&&++claimedMediaReads==3){var action=mediaReadAction;mediaReadAction=null;action?.Invoke();}
            if(missingMediaRecord)return new(HttpStatusCode.NotFound){Content=new StringContent("{}")};
            if(mediaResponse is not null)return new(HttpStatusCode.OK){Content=new StringContent(mediaResponse,System.Text.Encoding.UTF8,"application/json")};
        }
        if (request.RequestUri!.AbsolutePath == "/api/v1/user/1") { var action = seerrUserReadAction; seerrUserReadAction = null; action?.Invoke(); }
        if (request.Method == HttpMethod.Post) {
            Assert.Equal("/api/v1/request/9/decline", request.RequestUri!.AbsolutePath); declines++;
            return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
        if (request.Method == HttpMethod.Delete)
        {
            Assert.Equal("/api/v1/media/42/file?is4k=false", request.RequestUri!.PathAndQuery);
            var claimed = Assert.Single(runtime.Read().Proposals);
            Assert.Equal(ProposalStatus.Claimed, claimed.Status); Assert.NotNull(claimed.Claim);
            Assert.Contains(runtime.History(), e => e.Kind == "ExecutionClaimed");
            deletes++; deleted = true;
            if (timeout) throw new TaskCanceledException("Uncertain synthetic response");
            return new(HttpStatusCode.NoContent);
        }
        Assert.Equal(HttpMethod.Get, request.Method);
        var json = request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/settings/jellyfin" => wrongSeerrServer ? """{"serverId":"different-server"}""" : """{"serverId":"fixture-server"}""",
            "/api/v1/settings/radarr" => JsonSerializer.Serialize(new[]{new{id=managedServiceId,isDefault=true,is4k=false}}),
            "/api/v1/status" => """{"version":"3.0.0"}""",
            "/api/v1/user/1" => $$$"""{"id":1,"jellyfinUserId":"{{{(attributeToRequester?requester.Id:owner.Id)}}}"}""",
            "/api/v1/user/2" => $$$"""{"id":2,"jellyfinUserId":"{{{restricted.Id}}}"}""",
            "/api/v1/request/9" => JsonSerializer.Serialize(new { id = 9, status = declines > 0 ? 3 : pendingOnly ? 1 : 2, is4k = false, requestedBy = new { id = otherRequestOwner ? 2 : 1 }, media = new { id = 42, tmdbId = 1, mediaType = "movie" } }),
            "/api/v1/movie/1" when unfulfilled => JsonSerializer.Serialize(new { id = 1, title = "Pending movie", mediaInfo = new { id = 42, tmdbId = 1, mediaType = "movie", status = 3,
                serviceId = pendingOnly ? (int?)null : 0, externalServiceId = pendingOnly ? (int?)null : 123,
                requests = new[] { new { id = 9, is4k = false, status = pendingOnly ? 1 : 2, requestedBy = new { id = otherRequestOwner ? 2 : 1 } } } } }),
            "/api/v1/movie/1" => JsonSerializer.Serialize(new{id=1,mediaInfo=new{id=42,tmdbId=recordTmdb,mediaType="movie",status=deleted?7:5,status4k=record4KStatus,
                serviceId=deleted?(int?)null:managedServiceId,externalServiceId=deleted?(int?)null:123,jellyfinMediaId=deleted?null:movie.Id.ToString(),requests=new[]{new{id=9,is4k=false,status=2,requestedBy=new{id=1}}}}}),
            _ => throw new NotSupportedException(request.RequestUri.AbsolutePath)
        };
        return new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task AutomaticRequestsAttributeVerifiedRequesterWithoutGrantingConsentOrLosingAuthorizerRechecks(bool shared) {
        sharedSeerrEnabled = true;
        if (shared) runtime.Write(Guid.NewGuid(), "fixture", "UseSharedSeerr", state => { state.Seerr = new(); return true; });
        administrator=true;attributeToRequester=true;var ready=new HubAvailability();ready.Set(true);
        ruleStore.Write(state => { state.Configuration = new(1, true, owner.Id, Guid.NewGuid(), 24,
            [new("owned-rule", "Owned rule", true, "all", [new("year", "less", JsonSerializer.SerializeToElement(2000))])]); return true; });
        var service=new AutomaticRequests(runtime,targets,identity,ready,clock,null,ruleStore,new(rulesProvider));
        await service.SubmitAsync(Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(),owner.Id,movie.Id,"owned-rule") { ConfigurationRevision = 1 }),default);
        var p=Assert.Single(runtime.Read().Proposals);Assert.Equal(requester.Id,p.OwnerId);Assert.Equal(requester.Id,p.RequesterId);Assert.Equal(owner.Id,p.AutomaticAuthorizerId);
        Assert.Empty(p.Consents);Assert.Null(p.AdministratorApproval);
        using var replay = JsonDocument.Parse(await service.SubmitAsync(Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(),owner.Id,movie.Id,"owned-rule") { ConfigurationRevision = 1 }),default));
        Assert.Equal("already-submitted", replay.RootElement.GetProperty("status").GetString());
        Assert.Equal(p.Revision, Assert.Single(runtime.Read().Proposals).Revision);
        Assert.Empty(ruleStore.Read(s => s.Submitted));
        var check=await gateway.PreflightAsync(p,default);Assert.True(check.Evidence.OwnerAuthorized);Assert.Equal(owner.Id,lastRuleActor);
        attributeToRequester=false;check=await gateway.PreflightAsync(p,default);Assert.False(check.Evidence.OwnerAuthorized);Assert.Equal(0,deletes);
        attributeToRequester=true;administrator=false;check=await gateway.PreflightAsync(p,default);Assert.False(check.Evidence.OwnerAuthorized);
        Assert.Equal(shared, sharedSeerrOpens > 0);
        if (shared)
        {
            Assert.Empty(runtime.Read().Seerr.ApiKey);
            wrongSeerrServer = true;
            var metadata = new Dictionary<string, object?>();
            var resolved = await targets.ResolveForIntakeAsync(new(owner.Id, true, true), new(movie.Id, null, false), default, metadata);
            Assert.False(resolved.OwnRequestVerified);
            Assert.DoesNotContain("seerr.requesterId", metadata.Keys);
            var pending = await Assert.ThrowsAsync<QueueException>(() => targets.ResolveForIntakeAsync(new(owner.Id, true, true), new(null, 9, false), default));
            Assert.Equal("SeerrNotConfigured", pending.Code);
            wrongSeerrServer = false;
            var opens = sharedSeerrOpens;
            runtime.Write(Guid.NewGuid(), "fixture", "LocalKeyCleared", state =>
            {
                state.Seerr.BaseUrl = "https://seerr.invalid";
                return true;
            });
            var disabled = await targets.ResolveForIntakeAsync(new(owner.Id, true, true), new(movie.Id, null, false), default);
            Assert.False(disabled.OwnRequestVerified);
            Assert.Equal(opens, sharedSeerrOpens);
        }
    }
    [Fact] public async Task DisabledKnownRequesterCannotBecomeAnAdministratorOwnedAutomaticRequest()
    {
        administrator = true; attributeToRequester = true;
        requester.SetPermission(Jellyfin.Database.Implementations.Enums.PermissionKind.IsDisabled, true);
        runtime.Write(Guid.NewGuid(), "fixture", "Authority", state => { state.Policy.Accounts[owner.Id] = ProposalAuthority.AnyAccessibleItem; return true; });
        var ready = new HubAvailability(); ready.Set(true);
        await Assert.ThrowsAsync<QueueException>(() => new AutomaticRequests(runtime, targets, identity, ready, clock).SubmitAsync(
            Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "rule")), default));
        Assert.Empty(runtime.Read().Proposals); Assert.Equal(0, deletes);
    }

    [Fact]
    public async Task RequesterMetadataNeedsNoSeerrArrServiceAndCannotChangeNativeRemovalIdentity()
    {
        mediaResponse = JsonSerializer.Serialize(new { id = 1, mediaInfo = new { id = 42, tmdbId = 1, mediaType = "movie", status = 5,
            jellyfinMediaId = movie.Id, requests = new[] { new { id = 9, is4k = false, status = 2, requestedBy = new { id = 1 } } } } });
        var metadata = new Dictionary<string, object?>();
        var target = await targets.ResolveForIntakeAsync(new(owner.Id, true), new(movie.Id, null, true), default, metadata);
        Assert.Equal(ArrSource.Radarr, target.ArrTarget!.Source);
        Assert.Equal(123, target.ArrTarget.ServiceId); Assert.Equal(0, target.SeerrMediaId);
        Assert.False(target.Is4K); Assert.True(target.OwnRequestVerified);
        Assert.Equal(owner.Id.ToString("D"), metadata["seerr.requesterId"]);
        Assert.Equal(false, metadata["seerr.is4k"]);
        runtime.Write(Guid.NewGuid(), "fixture", "GeneralAuthority", state => { state.Policy.DefaultAuthority = ProposalAuthority.AnyAccessibleItem; return true; });
        var manual = await targets.ResolveForIntakeAsync(new(owner.Id, true), new(movie.Id, null, false), default);
        Assert.True(manual.OwnRequestVerified); // A selected entry point may still require own-request proof.
        Assert.Equal(0, deletes); Assert.Equal(0, declines);
    }

    [Fact]
    public async Task UnconfiguredOptionalSeerrDoesNotBlockAnyAccessibleNativeIntakeOrInventOwnership()
    {
        runtime.Write(Guid.NewGuid(), "fixture", "NoSeerr", state =>
        { state.Seerr = new(); state.Policy.DefaultAuthority = ProposalAuthority.AnyAccessibleItem; return true; });
        var target = await targets.ResolveForIntakeAsync(new(owner.Id, true), new(movie.Id, null, false), default);
        Assert.NotNull(target.ArrTarget); Assert.False(target.OwnRequestVerified);
        QueueRules.RequireProposalAuthority(runtime.Read(), new(owner.Id, true), target, true);
        runtime.Write(Guid.NewGuid(), "fixture", "OwnRequestsOnly", state => { state.Policy.DefaultAuthority = ProposalAuthority.OwnRequests; return true; });
        Assert.Equal("ProposalNotPermitted", Assert.Throws<QueueException>(() => QueueRules.RequireProposalAuthority(runtime.Read(), new(owner.Id, true), target, true)).Code);
    }

    [Fact]
    public async Task OptionalRequesterReadsCannotHideAnInterveningNativeFileChange()
    {
        seerrUserReadAction = () => movie.Path = "/movies/replaced/movie.mkv";
        await Assert.ThrowsAsync<QueueException>(() => targets.ResolveForIntakeAsync(new(owner.Id, true), new(movie.Id, null, false), default));
        Assert.Empty(runtime.Read().Proposals); Assert.Equal(0, deletes); Assert.Equal(0, declines);
    }

    [Fact]
    public async Task MalformedCompanionRequestCannotBecomePositiveOwnershipOrConfirmedAbsence()
    {
        mediaResponse = JsonSerializer.Serialize(new { id = 1, mediaInfo = new { id = 42, tmdbId = 1, mediaType = "movie", status = 5,
            jellyfinMediaId = movie.Id, requests = new object[] { new { id = 9, is4k = false, status = 2, requestedBy = new { id = 1 } }, new { id = 10, status = 2 } } } });
        var metadata = new Dictionary<string, object?>();
        var target = await targets.ResolveForIntakeAsync(new(owner.Id, true), new(movie.Id, null, false), default, metadata);
        Assert.False(target.OwnRequestVerified); Assert.False(metadata.ContainsKey("seerr.ownRequest"));
        Assert.False(metadata.ContainsKey("seerr.requesters")); Assert.False(metadata.ContainsKey("seerr.requestCount"));
        Assert.Equal(0, deletes); Assert.Equal(0, declines);
    }

    private AutomaticRequests ConfigureHandlerRule(string handler = "chosen", bool review = false)
    {
        administrator = true;
        var ready = new HubAvailability(); ready.Set(true);
        runtime.Write(Guid.NewGuid(), "fixture", "RequestWorkflowsChanged", state => {
            state.RequestWorkflows = new() { Handlers = [new("default", "Default", true, DeletionQueue.Core.Workflows.WorkflowPresets.EmptyHandler()),
                new("chosen", "Chosen handler", true, DeletionQueue.Core.Workflows.WorkflowPresets.EmptyHandler())] }; return true;
        });
        ruleStore.Write(state => { state.Configuration = new(4, true, owner.Id, Guid.NewGuid(), 24,
            [new("rule", "Rule", true, "all", [new("year", "less", JsonSerializer.SerializeToElement(2000))]) { HandlerId = handler, ReviewBeforeSubmission = review }]); return true; });
        return new(runtime, targets, identity, ready, clock, null, ruleStore, new(rulesProvider));
    }

    [Fact] public async Task AutomaticIntakeRetainsPriorHandlerStateWhenTheSameRuleSelectsAnotherHandler()
    {
        var service = ConfigureHandlerRule();
        string Submission(long revision) => Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "rule") { ConfigurationRevision = revision });
        await service.SubmitAsync(Submission(4), default);
        var proposal = Assert.Single(runtime.Read().Proposals);
        Assert.Equal("chosen", proposal.Workflow!.HandlerId); Assert.Empty(proposal.Consents); Assert.Null(proposal.AdministratorApproval); Assert.Null(proposal.Claim);
        ruleStore.Write(state => { state.Configuration = state.Configuration with { Revision = 5, Rules = [state.Configuration.Rules[0] with { HandlerId = "default" }] }; return true; });
        await service.SubmitAsync(Submission(5), default);
        var changed = Assert.Single(runtime.Read().Proposals);
        Assert.Equal("default", changed.Workflow!.HandlerId);
        Assert.Equal("chosen", changed.RetainedHandlers["chosen"].HandlerId);
        Assert.Single(changed.Contributions); Assert.Equal("default", changed.Contributions[0].HandlerId);
        Assert.Empty(changed.Consents); Assert.Null(changed.AdministratorApproval); Assert.Null(changed.Claim); Assert.Equal(0, deletes);
    }

    [Theory] [InlineData("missing", false)] [InlineData("chosen", true)]
    public async Task AutomaticIntakeRejectsMissingOrDisabledHandlerWithoutCommittingARequest(string handler, bool disable)
    {
        var service = ConfigureHandlerRule(handler);
        if (disable) runtime.Write(Guid.NewGuid(), "fixture", "RequestWorkflowsChanged", state => {
            state.RequestWorkflows!.Handlers = state.RequestWorkflows.Handlers.Select(h => h.Id == handler ? h with { Enabled = false } : h).ToArray(); return true;
        });
        var body = new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "rule") { ConfigurationRevision = 4 };
        Assert.Equal("WorkflowHandlerUnavailable", (await Assert.ThrowsAsync<QueueException>(() => service.SubmitAsync(Contract.Serialize(body), default))).Code);
        Assert.Empty(runtime.Read().Proposals); Assert.Equal(0, deletes);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task AutomaticIntakeRequiresCurrentRuleRevisionBeforeAndAfterAwaitedReads(bool changeDuringRead)
    {
        var service = ConfigureHandlerRule();
        if (changeDuringRead) seerrUserReadAction = () => ruleStore.Write(state => { state.Configuration = state.Configuration with { Revision = 5 }; return true; });
        var body = new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "rule") { ConfigurationRevision = changeDuringRead ? 4 : 3 };
        Assert.Equal("AutomaticRuleVerificationRequired", (await Assert.ThrowsAsync<QueueException>(() => service.SubmitAsync(Contract.Serialize(body), default))).Code);
        Assert.Empty(runtime.Read().Proposals); Assert.Equal(0, deletes);
    }

    [Theory] [InlineData("missing")] [InlineData("disabled")]
    public void RuleSaveUsesAnActionableConflictForUnavailableHandlersAndPreservesTheSavedConfiguration(string handler)
    {
        _ = ConfigureHandlerRule();
        runtime.Write(Guid.NewGuid(), "fixture", "RequestWorkflowsChanged", state => {
            state.RequestWorkflows!.Handlers = [.. state.RequestWorkflows.Handlers,
                new("disabled", "Disabled", false, DeletionQueue.Core.Workflows.WorkflowPresets.EmptyHandler())]; return true;
        });
        var users = Fake<IUserManager>((m, _) => m.Name switch {
            "GetUserById" => owner,
            "GetUserDto" => new UserDto { Id = owner.Id, Policy = new UserPolicy { IsAdministrator = true } },
            _ => throw new NotSupportedException(m.Name)
        });
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = new(new System.Security.Claims.ClaimsIdentity([
            new("Jellyfin-UserId", owner.Id.ToString("D")), new("Jellyfin-IsApiKey", "false")], "fixture")) };
        var controller = new Jellyfin.Plugin.AutomaticDeletionRequests.RuleController(ruleStore, null!, users, null!, null!, runtime) { ControllerContext = new() { HttpContext = http } };
        var before = ruleStore.Read(s => s.Configuration);
        var draft = before with { Enabled = false, Rules = [before.Rules[0] with { HandlerId = handler }] };
        Assert.Equal("WorkflowHandlerUnavailable", Assert.Throws<QueueException>(() => controller.Save(new(draft, false))).Code);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(ruleStore.Read(s => s.Configuration)));
        Assert.Empty(runtime.Read().Proposals);
    }

    private string ReviewSubmission() => Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "rule") { ConfigurationRevision = 4 });

    [Fact] public async Task SubmissionReviewPersistsOneCandidateAndCreatesNoRequestConsentApprovalOrClaimUntilNativeReview()
    {
        var service = ConfigureHandlerRule(review: true);
        using var result = JsonDocument.Parse(await service.SubmitAsync(ReviewSubmission(), default));
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("proposalId").ValueKind);
        var review = Assert.Single(runtime.Read().AutomaticSubmissionReviews);
        Assert.Equal(review.Id, result.RootElement.GetProperty("reviewId").GetGuid()); Assert.Empty(runtime.Read().Proposals);
        await service.SubmitAsync(ReviewSubmission(), default); Assert.Single(runtime.Read().AutomaticSubmissionReviews);
        await service.ReviewAsync(review.Id, owner.Id, Guid.NewGuid(), review.Revision, AutomaticSubmissionReviewRules.Snapshot(review), true, default);
        var state = runtime.Read(); var p = Assert.Single(state.Proposals);
        Assert.Equal("chosen", p.Workflow!.HandlerId); Assert.Empty(p.Consents); Assert.Null(p.AdministratorApproval); Assert.Null(p.Claim); Assert.Equal(0, deletes);
        var decided = Assert.Single(state.AutomaticSubmissionReviews);
        Assert.Equal("submitted", decided.Status); Assert.Equal(owner.Id, decided.DecidedBy); Assert.Equal(p.Id, decided.ProposalId); Assert.Equal(1, ruleChecks);
        await service.SubmitAsync(ReviewSubmission(), default);
        Assert.Single(runtime.Read().AutomaticSubmissionReviews); Assert.Single(runtime.Read().Proposals);
        await Assert.ThrowsAsync<QueueException>(() => service.ReviewAsync(review.Id, owner.Id, Guid.NewGuid(), review.Revision, AutomaticSubmissionReviewRules.Snapshot(review), true, default));
        Assert.Single(runtime.Read().Proposals);
    }

    [Theory] [InlineData("snapshot")] [InlineData("reviewer")] [InlineData("rule-revision")] [InlineData("rule-match")] [InlineData("demotion-during-read")]
    public async Task SubmissionReviewRechecksSnapshotNativeReviewerFreshMatchAndSavedRuleAfterAwaitedReads(string fault)
    {
        var service = ConfigureHandlerRule(review: true); await service.SubmitAsync(ReviewSubmission(), default);
        var review = Assert.Single(runtime.Read().AutomaticSubmissionReviews); var snapshot = AutomaticSubmissionReviewRules.Snapshot(review); var reviewer = owner.Id;
        if (fault == "snapshot") snapshot = new string('A', 64);
        if (fault == "reviewer") reviewer = restricted.Id;
        if (fault == "rule-revision") ruleStore.Write(s => { s.Configuration = s.Configuration with { Revision = 5 }; return true; });
        if (fault == "rule-match") denyRuleAt = 0;
        if (fault == "demotion-during-read") seerrUserReadAction = () => administrator = false;
        await Assert.ThrowsAsync<QueueException>(() => service.ReviewAsync(review.Id, reviewer, Guid.NewGuid(), review.Revision, snapshot, true, default));
        Assert.Empty(runtime.Read().Proposals); Assert.Equal("pending", Assert.Single(runtime.Read().AutomaticSubmissionReviews).Status); Assert.Equal(0, deletes);
    }

    [Fact] public async Task SubmissionDeclineSurvivesRestartAndCannotBeReopenedByNewRunOrChangingSubmissionMode()
    {
        var service = ConfigureHandlerRule(review: true); await service.SubmitAsync(ReviewSubmission(), default);
        var review = Assert.Single(runtime.Read().AutomaticSubmissionReviews);
        await service.ReviewAsync(review.Id, owner.Id, Guid.NewGuid(), review.Revision, AutomaticSubmissionReviewRules.Snapshot(review), false, default);
        ruleStore.Write(s => { s.Configuration = s.Configuration with { Rules = [s.Configuration.Rules[0] with { ReviewBeforeSubmission = false }] }; return true; });
        using var refused = JsonDocument.Parse(await service.SubmitAsync(ReviewSubmission(), default));
        Assert.Equal("declined", refused.RootElement.GetProperty("status").GetString());
        ruleStore.Write(s => { s.Configuration = s.Configuration with { Rules = [.. s.Configuration.Rules, s.Configuration.Rules[0] with { Id = "another-rule" }] }; return true; });
        using var anotherRule = JsonDocument.Parse(await service.SubmitAsync(Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "another-rule") { ConfigurationRevision = 4 }), default));
        Assert.Equal("declined", anotherRule.RootElement.GetProperty("status").GetString());
        Assert.Empty(runtime.Read().Proposals); Assert.Equal(0, deletes);
        runtime.Dispose();
        var paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? directory : throw new NotSupportedException(m.Name));
        using var reopened = new QueueRuntime(paths, NullLogger<QueueRuntime>.Instance, clock);
        Assert.True(reopened.Available); Assert.Equal("declined", Assert.Single(reopened.Read().AutomaticSubmissionReviews).Status);
    }

    [Fact] public async Task SubmissionDeclineDuringFreshRuleReadWinsWithoutCreatingARequestOrOverwritingTheDecision()
    {
        var service = ConfigureHandlerRule(review: true); await service.SubmitAsync(ReviewSubmission(), default);
        var review = Assert.Single(runtime.Read().AutomaticSubmissionReviews); var snapshot = AutomaticSubmissionReviewRules.Snapshot(review);
        ruleCheckAction = _ => service.ReviewAsync(review.Id, owner.Id, Guid.NewGuid(), review.Revision, snapshot, false, default).GetAwaiter().GetResult();
        Assert.Equal("SubmissionReviewClosed", (await Assert.ThrowsAsync<QueueException>(() => service.ReviewAsync(review.Id, owner.Id, Guid.NewGuid(), review.Revision, snapshot, true, default))).Code);
        var decided = Assert.Single(runtime.Read().AutomaticSubmissionReviews);
        Assert.Equal("declined", decided.Status); Assert.Equal(owner.Id, decided.DecidedBy); Assert.Null(decided.ProposalId);
        Assert.Empty(runtime.Read().Proposals); Assert.Equal(0, deletes);
    }

    [Theory] [InlineData("future")] [InlineData("owner")] [InlineData("missing-proposal")]
    public async Task InvalidReviewRecordsCannotPartiallyCommitOrResetEstablishedStorage(string fault)
    {
        var service = ConfigureHandlerRule(review: true); await service.SubmitAsync(ReviewSubmission(), default);
        var original = JsonSerializer.Serialize(runtime.Read().AutomaticSubmissionReviews);
        Assert.Throws<QueueException>(() => runtime.Write(Guid.NewGuid(), "fixture", "InvalidReviewFixture", state => {
            var review = Assert.Single(state.AutomaticSubmissionReviews);
            if (fault == "future") review.Version = 999;
            if (fault == "owner") review.OwnerId = Guid.Empty;
            if (fault == "missing-proposal") { review.Status = "submitted"; review.DecidedAt = clock.Now; review.DecidedBy = owner.Id; review.ProposalId = Guid.NewGuid(); }
            return true;
        }));
        Assert.True(runtime.Available); Assert.Equal(original, JsonSerializer.Serialize(runtime.Read().AutomaticSubmissionReviews)); Assert.Empty(runtime.Read().Proposals);
    }

    [Fact] public async Task ChangedPendingReviewPreservesItsOriginalRecordAndNeedsAFreshSnapshot()
    {
        var service = ConfigureHandlerRule(review: true); await service.SubmitAsync(ReviewSubmission(), default);
        var original = Assert.Single(runtime.Read().AutomaticSubmissionReviews);
        ruleStore.Write(s => { s.Configuration = s.Configuration with { Revision = 5 }; return true; });
        await service.SubmitAsync(Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "rule") { ConfigurationRevision = 5 }), default);
        var reviews = runtime.Read().AutomaticSubmissionReviews;
        Assert.Equal(2, reviews.Count); Assert.Equal("superseded", reviews.Single(r => r.Id == original.Id).Status);
        Assert.Equal(5, Assert.Single(reviews, r => r.Status == "pending").RuleRevision);
        await Assert.ThrowsAsync<QueueException>(() => service.ReviewAsync(original.Id, owner.Id, Guid.NewGuid(), original.Revision, AutomaticSubmissionReviewRules.Snapshot(original), true, default));
        Assert.Empty(runtime.Read().Proposals);
    }

    [Theory]
    [InlineData(1, 0)] [InlineData(2, 0)] [InlineData(3, 0)]
    [InlineData(1, 1)] [InlineData(2, 1)] [InlineData(3, 1)]
    [InlineData(1, 2)] [InlineData(2, 2)] [InlineData(3, 2)]
    public async Task AutomaticPermissionRevocationBlocksEveryExecutionBoundary(int revokeAt, int revokeKind)
    {
        administrator = true; attributeToRequester = true;
        var ready = new HubAvailability(); ready.Set(true);
        await new AutomaticRequests(runtime, targets, identity, ready, clock).SubmitAsync(
            Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "rule")), default);
        var id = Assert.Single(runtime.Read().Proposals).Id;
        runtime.Write(Guid.NewGuid(), "fixture", "Evaluate", state => { QueueRules.Evaluate(state, QueueRules.Find(state, id), QueueRulesTests.Good with { AutomaticRuleVerified = true }, clock.Now); return true; });
        Due();
        ruleCheckAction = count => {
            if (count != revokeAt) return;
            if (revokeKind == 1) administrator = false;
            else runtime.Write(Guid.NewGuid(), "fixture", "RevokeRequesterPermission", state => {
                var policy = new HubPolicyPatch().Apply(state.Policy); policy.Accounts[revokeKind == 2 ? owner.Id : requester.Id] = ProposalAuthority.Denied;
                QueueRules.UpdatePolicy(state, policy, state.Policy.Revision); return true;
            });
        };
        try { await new ExecutionCoordinator(runtime, gateway, clock).ExecuteAsync(id, default); }
        catch (QueueException) { /* A preclaim refusal is expected; a claimed refusal remains uncertain. */ }
        Assert.Equal(0, deletes); Assert.Equal(0, declines);
        Assert.NotEqual(ProposalStatus.Completed, QueueRules.Find(runtime.Read(), id).Status);
    }
    [Fact] public async Task AutomaticIntakeRechecksAuthorizerQueuePermissionAfterMetadataReads()
    {
        administrator = true; attributeToRequester = true;
        seerrUserReadAction = () => runtime.Write(Guid.NewGuid(), "fixture", "RevokeAuthorizer", state => {
            var policy = new HubPolicyPatch().Apply(state.Policy); policy.Accounts[owner.Id] = ProposalAuthority.Denied;
            QueueRules.UpdatePolicy(state, policy, state.Policy.Revision); return true;
        });
        var ready = new HubAvailability(); ready.Set(true);
        await Assert.ThrowsAsync<QueueException>(() => new AutomaticRequests(runtime, targets, identity, ready, clock).SubmitAsync(
            Contract.Serialize(new AutomaticRemovalSubmission(Guid.NewGuid(), owner.Id, movie.Id, "rule")), default));
        Assert.Empty(runtime.Read().Proposals); Assert.Equal(0, deletes);
    }

    [Fact] public void EpisodeContextRequiresAccessToTheEpisodeAndItsParentSeries() {
        var series=new MediaBrowser.Controller.Entities.TV.Series{Id=Guid.NewGuid()};
        var episode=new MediaBrowser.Controller.Entities.TV.Episode{Id=Guid.NewGuid(),SeriesId=series.Id};
        var episodeVisible=true;var seriesVisible=true;
        var library=Fake<ILibraryManager>((m,a)=>m.Name=="GetItemById"?(Guid)a[0]! == episode.Id?(episodeVisible?episode:null):(Guid)a[0]! == series.Id?(seriesVisible?series:null):null:throw new NotSupportedException());
        var users=Fake<IUserManager>((m,_)=>m.Name=="GetUserById"?owner:throw new NotSupportedException());
        var resolver=new TargetResolver(library,users,null!,null!,null!);
        Assert.Equal(series.Id,resolver.ContextItem(owner.Id,episode.Id));
        seriesVisible=false;Assert.Throws<QueueException>(()=>resolver.ContextItem(owner.Id,episode.Id));
        seriesVisible=true;episodeVisible=false;Assert.Throws<QueueException>(()=>resolver.ContextItem(owner.Id,episode.Id));
    }
    [Fact] public async Task ContextMenuProjectionIsItemScopedAndPermissionsResetRequiresLiveAdministratorAndRevision()
    {
        var id = await Seed();
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([
            new("Jellyfin-IsApiKey", "false"), new("Jellyfin-UserId", owner.Id.ToString())
        ], "fixture"));
        var controller = new Jellyfin.Plugin.DeletionQueue.Api.QueueController(runtime, identity, targets, null!, null!, clock, null!) {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext {
                HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = principal }
            }
        };
        var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.ItemRemoval(movie.Id));
        var json = JsonSerializer.SerializeToElement(result.Value, HubWire.Json);
        Assert.Equal(id, Assert.Single(json.GetProperty("proposals").EnumerateArray()).GetProperty("id").GetGuid());
        var unrelated = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.ItemRemoval(Guid.NewGuid()));
        Assert.Empty(JsonSerializer.SerializeToElement(unrelated.Value, HubWire.Json).GetProperty("proposals").EnumerateArray());
        var revision = runtime.Read().Policy.Revision;
        Assert.Throws<QueueException>(() => controller.ResetAllUserPermissions(new(Guid.NewGuid(), revision)));
        administrator = true;
        runtime.Write(Guid.NewGuid(), "fixture", "Override", s => { s.Policy.Accounts[owner.Id] = ProposalAuthority.AnyAccessibleItem; return true; });
        Assert.Throws<QueueException>(() => controller.ResetAllUserPermissions(new(Guid.NewGuid(), revision + 1)));
        Assert.Single(runtime.Read().Policy.Accounts);
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.ResetAllUserPermissions(new(Guid.NewGuid(), revision)));
        Assert.Empty(runtime.Read().Policy.Accounts);
        Assert.Contains(runtime.History(), e => e.Kind == "AllUserPermissionsReset");
        nativeGone = true;
        await Assert.ThrowsAsync<QueueException>(() => controller.ItemRemoval(movie.Id));
    }

    [Fact] public async Task ActivityFilterEnforcesApiAndNotificationVotesAndPersonalListsWithoutHidingAdministratorReview()
    {
        var id = await Seed();
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([
            new("Jellyfin-IsApiKey", "false"), new("Jellyfin-UserId", owner.Id.ToString())
        ], "fixture"));
        var controller = new Jellyfin.Plugin.DeletionQueue.Api.QueueController(runtime, identity, targets,
            Fake<IUserManager>((m, _) => m.Name == "GetUserById" ? owner : throw new NotSupportedException()), null!, clock, null!) {
            ControllerContext = new() { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = principal } }
        };
        var adapter = new NotificationCommands(runtime, targets, identity, clock);
        var entry = new AccountHub.Api.NotificationEvent(1, Guid.NewGuid(), "deletion-queue", "proposal.updated", "info", "Movie", "Updated", [owner.Id], false, clock.Now,
            Metadata: new() { ["proposalId"] = id.ToString() });
        var eventJson = AccountHub.Api.Contract.Serialize(entry);
        Assert.Single(Assert.IsType<UserProposal[]>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.List()).Value));
        runtime.Write(Guid.NewGuid(), "fixture", "Filter", s => { var policy = new HubPolicyPatch(FilterDisplayedRequestsByUserActivity: true).Apply(s.Policy); QueueRules.UpdatePolicy(s, policy, s.Policy.Revision); return true; });
        Assert.Empty(Assert.IsType<UserProposal[]>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.List()).Value));
        var p = QueueRules.Find(runtime.Read(), id); var snapshot = QueueRules.Snapshot(runtime.Read(), p.Target, owner.Id);
        Assert.Equal("ConsentNotPermitted", Assert.Throws<QueueException>(() => controller.Consent(id, new(Guid.NewGuid(), p.Revision, snapshot, Answer.No))).Code);
        var projected = JsonSerializer.Deserialize<AccountHub.Api.NotificationCommand[]>(await adapter.DispatchAsync(owner.Id, eventJson, null, default), AccountHub.Api.Contract.Json)!;
        Assert.Equal("undo", Assert.Single(projected).Id);
        var command = new AccountHub.Api.NotificationCommandRequest("keep", Guid.NewGuid(), p.Revision, snapshot);
        await Assert.ThrowsAsync<QueueException>(() => adapter.DispatchAsync(owner.Id, eventJson, AccountHub.Api.Contract.Serialize(command), default));
        administrator = true;
        Assert.Single(Assert.IsType<UserProposal[]>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.List(scope: "all-users")).Value));
        runtime.Write(Guid.NewGuid(), "fixture", "RequireApproval", s => { s.Policy.RequireAdministratorApproval = true; var proposal = QueueRules.Find(s, id); QueueRules.Evaluate(s, proposal, QueueRulesTests.Good, clock.Now); return true; });
        Assert.Single(Assert.IsType<UserProposal[]>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.Approvals()).Value));
        runtime.Write(Guid.NewGuid(), "fixture", "FilterOff", s => { QueueRules.UpdatePolicy(s, new HubPolicyPatch(FilterDisplayedRequestsByUserActivity: false).Apply(s.Policy), s.Policy.Revision); return true; });
        p = QueueRules.Find(runtime.Read(), id); snapshot = QueueRules.Snapshot(runtime.Read(), p.Target, owner.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.Consent(id, new(Guid.NewGuid(), p.Revision, snapshot, Answer.No)));
        Assert.NotNull(QueueRules.Find(runtime.Read(), id).Consents[owner.Id].RejectionUntil);
        p = QueueRules.Find(runtime.Read(), id);
        command = new("allow", Guid.NewGuid(), p.Revision, snapshot);
        await adapter.DispatchAsync(owner.Id, eventJson, AccountHub.Api.Contract.Serialize(command), default);
        Assert.Equal(Answer.Yes, QueueRules.Find(runtime.Read(), id).Consents[owner.Id].Answer);
    }

    private async Task<Guid> Seed()
    {
        var target = await targets.ResolveAsync(new Account(owner.Id, true), new TargetSelection(movie.Id, null, false), default);
        return runtime.Write(Guid.NewGuid(), "fixture", "Propose", state =>
        {
            var p = QueueRules.Propose(state, new Account(owner.Id, true), target, true, QueueRules.Snapshot(state, target, owner.Id), clock.Now);
            QueueRules.Evaluate(state, p, QueueRulesTests.Good, clock.Now); return p.Id;
        });
    }
    [Fact]
    public async Task ManualEntryOwnershipRestrictionAppliesToPreviewAndIntakeEvenWithBroadAccountPolicy()
    {
        runtime.Write(Guid.NewGuid(), "fixture", "RequireOwnManualRequests", state =>
        {
            state.Seerr = new();
            state.Policy.DefaultAuthority = ProposalAuthority.AnyAccessibleItem;
            state.RequestWorkflows = DeletionQueue.Core.Workflows.WorkflowPresets.FromPolicy(new() { DefaultAuthority = ProposalAuthority.OwnRequests });
            return true;
        });
        var controller = new Jellyfin.Plugin.DeletionQueue.Api.QueueController(runtime, identity, targets, null!, null!, clock, null!)
        {
            ControllerContext = new() { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new(new System.Security.Claims.ClaimsIdentity([new("Jellyfin-IsApiKey", "false"), new("Jellyfin-UserId", owner.Id.ToString())], "fixture"))
            } }
        };
        var selection = new TargetSelection(movie.Id, null, false);
        var native = await targets.ResolveForIntakeAsync(new(owner.Id, true), selection, default);
        var snapshot = QueueRules.Snapshot(runtime.Read(), native, owner.Id);
        Assert.Equal("ProposalNotPermitted", (await Assert.ThrowsAsync<QueueException>(() => controller.Preview(selection, default))).Code);
        Assert.Equal("ProposalNotPermitted", (await Assert.ThrowsAsync<QueueException>(() => controller.PreviewItem(movie.Id, default))).Code);
        Assert.Equal("ProposalNotPermitted", (await Assert.ThrowsAsync<QueueException>(() =>
            controller.Propose(new(Guid.NewGuid(), selection, native.Fingerprint, snapshot), default))).Code);
        var capability = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.ItemRemoval(movie.Id));
        Assert.False(JsonSerializer.SerializeToElement(capability.Value, HubWire.Json).GetProperty("canPropose").GetBoolean());
        Assert.Empty(runtime.Read().Proposals);
    }
    [Fact]public async Task ApprovalPageRequiresLiveAdministratorAndNativeVisibility(){
        var id=await Seed();runtime.Write(Guid.NewGuid(),"test","RequireApproval",s=>{s.Policy.RequireAdministratorApproval=true;var p=QueueRules.Find(s,id);QueueRules.Evaluate(s,p,QueueRulesTests.Good,clock.Now);p.Revision++;return true;});
        var principal=new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new("Jellyfin-IsApiKey","false"),new("Jellyfin-UserId",owner.Id.ToString())],"fixture"));
        var controller=new Jellyfin.Plugin.DeletionQueue.Api.QueueController(runtime,identity,targets,Fake<IUserManager>((m,_)=>m.Name=="GetUserById"?owner:throw new NotSupportedException()),null!,clock,null!){ControllerContext=new Microsoft.AspNetCore.Mvc.ControllerContext{HttpContext=new Microsoft.AspNetCore.Http.DefaultHttpContext{User=principal}}};
        Assert.Throws<QueueException>(()=>controller.Approvals());administrator=true;
        var response=Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.Approvals());var rows=JsonSerializer.SerializeToElement(response.Value,HubWire.Json);var row=Assert.Single(rows.EnumerateArray());Assert.True(row.GetProperty("canApprove").GetBoolean());Assert.False(row.GetProperty("canConsent").GetBoolean());Assert.NotEmpty(row.GetProperty("administratorApprovalSnapshot").GetString()!);
        nativeGone=true;response=Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.Approvals());Assert.Empty(JsonSerializer.SerializeToElement(response.Value,HubWire.Json).EnumerateArray());
    }
    [Fact]public void CollectorGapRecoveryDoesNotRestoreLostCoverageOrAcknowledgeANewerFault(){
        Assert.True(runtime.CollectorHealthy);runtime.MarkCollectorFailed();var first=runtime.CollectorFailureGeneration;
        runtime.Write(Guid.NewGuid(),"test","ObservedGap",s=>{QueueRules.BreakCoverage(s,"CollectorFailure",clock.Now);return true;});
        runtime.MarkCollectorFailed();runtime.AcknowledgeCollectorGap(first);Assert.False(runtime.CollectorHealthy);
        var second=runtime.CollectorFailureGeneration;runtime.Write(Guid.NewGuid(),"test","ObservedGap",s=>{QueueRules.BreakCoverage(s,"CollectorFailure",clock.Now);return true;});runtime.AcknowledgeCollectorGap(second);
        Assert.True(runtime.CollectorHealthy);Assert.False(runtime.Read().CoverageHealthy);Assert.Equal(clock.Now,runtime.Read().CoverageSince);Assert.Equal(0,deletes);
    }
    [Fact]public async Task NativeSessionFallbackAndUnmappedEventsDoNotLeaveTheExecutionFenceStuck(){
        var sessions=Fake<ISessionManager>((_,_)=>null);var data=Fake<IUserDataManager>((_,_)=>null);
        using var worker=new ActivityWorker(runtime,targets,identity,sessions,data,clock,NullLogger<ActivityWorker>.Instance,fence);
        var session=new SessionInfo(sessions,NullLogger.Instance){Id="native-client",UserId=owner.Id};
        var args=new PlaybackProgressEventArgs{Item=movie,Users=[],Session=session};
        typeof(ActivityWorker).GetMethod("Record",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(worker,[args,false,true]);
        Assert.False(fence.Quiet);nativeGone=true;
        await worker.StartAsync(default);try{for(var i=0;i<300&&!fence.Quiet;i++)await Task.Delay(10);Assert.True(fence.Quiet);Assert.False(runtime.Read().CoverageHealthy);}
        finally{await worker.StopAsync(default);}
    }
    [Fact] public async Task IdleCollectorWakesOnNativePlaybackBeforeItsNextHeartbeat()
    {
        EventHandler<PlaybackProgressEventArgs>? started = null;
        var sessions = Fake<ISessionManager>((method, args) =>
        {
            if (method.Name == "add_PlaybackStart") started = (EventHandler<PlaybackProgressEventArgs>)args[0]!;
            return null;
        });
        using var worker = new ActivityWorker(runtime, targets, identity, sessions, Fake<IUserDataManager>((_, _) => null), clock, NullLogger<ActivityWorker>.Instance, fence);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(budget.Token);
        try
        {
            while (!runtime.History().Any(e => e.Kind == "CoverageHeartbeatAndEvaluation")) await Task.Delay(20, budget.Token);
            Assert.NotNull(started);
            started(sessions, new PlaybackProgressEventArgs { Item = movie, Users = [], Session = new(sessions, NullLogger.Instance) { Id = "fixture-session", UserId = owner.Id } });
            while (!fence.Quiet) await Task.Delay(20, budget.Token);
            Assert.Contains(runtime.Read().Activity, row => row.UserId == owner.Id && row.Sessions.Contains("native:fixture-session"));
            Assert.Single(runtime.History(), e => e.Kind == "CoverageHeartbeatAndEvaluation");
        }
        finally { await worker.StopAsync(default); }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BusyHeartbeatKeepsTheCollectorRunningButRequiresFreshCoverage(bool blockAuthentication)
    {
        using var worker = new ActivityWorker(runtime, targets, identity, Fake<ISessionManager>((_, _) => null),
            Fake<IUserDataManager>((_, _) => null), TimeProvider.System, NullLogger<ActivityWorker>.Instance, fence);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        await worker.StartAsync(budget.Token);
        try
        {
            while (!runtime.History().Any(entry => entry.Kind == "CoverageHeartbeatAndEvaluation"))
                await Task.Delay(25, budget.Token);
            var lastHeartbeat = runtime.Read().LastHeartbeat;
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory, "deletion-queue", "queue.sqlite3"),
                Pooling = false
            }.ToString()))
            {
                connection.Open();
                if (blockAuthentication)
                {
                    using var exclusive = connection.CreateCommand();
                    exclusive.CommandText = "PRAGMA locking_mode=EXCLUSIVE";
                    exclusive.ExecuteNonQuery();
                }
                using var blocker = connection.BeginTransaction(deferred: false);
                while (runtime.CollectorHealthy) await Task.Delay(25, budget.Token);
                Assert.True(runtime.Available);
                Assert.True(runtime.CollectorRunning);
            }

            Assert.Equal(lastHeartbeat, runtime.Read().LastHeartbeat);
            while (!runtime.CollectorHealthy) await Task.Delay(25, budget.Token);
            var recovered = runtime.Read();
            Assert.NotEqual(lastHeartbeat, recovered.LastHeartbeat);
            Assert.False(recovered.CoverageHealthy);
            Assert.Equal("CollectorFailure", recovered.CoverageProblem);
        }
        finally { await worker.StopAsync(default); }
    }
    [Fact]public void SettingsChangesQueueNonDestructiveReevaluation(){
        using var clean=new QueueRuntime(Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?Path.Combine(directory,"signal-only"):throw new NotSupportedException()),NullLogger<QueueRuntime>.Instance,clock);
        Assert.False(clean.ReevaluationPending);clean.Write(Guid.NewGuid(),"test","AdministratorPolicyChanged",s=>{QueueRules.UpdatePolicy(s,new Policy{ActivityDays=45},s.Policy.Revision);return true;});
        Assert.True(clean.ReevaluationPending);Assert.Equal(0,deletes);Assert.DoesNotContain(clean.History(),e=>e.Kind=="ExecutionClaimed");
    }
    [Fact]public async Task SettingsReevaluationCanMarkReadyButNeverClaimsOrDeletes(){
        var id=await Seed();Due();var presentation=new MediaPresentationService(runtime,null!,null!,null!,Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?directory:throw new NotSupportedException()),null!,clock);
        Assert.True(await new RemovalMaintenanceService(runtime,gateway,presentation,clock).ReevaluateAsync(default));
        Assert.Equal(ProposalStatus.Ready,QueueRules.Find(runtime.Read(),id).Status);Assert.Equal(0,deletes);Assert.DoesNotContain(runtime.History(),entry=>entry.Kind=="ExecutionClaimed");
    }
    [Fact]public async Task AnotherStatusPreflightCannotRefreshAnExecutionClaimsActivityFence(){
        var id=await Seed();Due();var p=QueueRules.Find(runtime.Read(),id);var check=await gateway.PreflightAsync(p,default);
        runtime.Write(Guid.NewGuid(),"fixture","ExecutionClaimed",s=>{var claim=QueueRules.Claim(s,id,check.ProposalRevision,check.Evidence,clock.Now) with{ActivityGeneration=check.ActivityGeneration};QueueRules.Find(s,id).Claim=claim;return true;});
        p=QueueRules.Find(runtime.Read(),id);Assert.True(await gateway.AnchorClaimAsync(p.Claim!,default));Assert.True(await gateway.RecheckBeforeDispatchAsync(p,default));
        fence.Capturing();fence.Captured();
        await gateway.PreflightAsync(p,default);
        await Assert.ThrowsAsync<QueueException>(()=>gateway.DeleteOnceAsync(p,default));Assert.Equal(0,deletes);
    }
    [Fact]public async Task TransientVerificationFailureRetriesWithoutAnotherEventAndCannotDelete(){
        var id=await Seed();Due();nativeGone=true;
        var presentation=new MediaPresentationService(runtime,null!,null!,null!,Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?directory:throw new NotSupportedException()),null!,clock);
        using var worker=new QueueReevaluationWorker(runtime,new RemovalMaintenanceService(runtime,gateway,presentation,clock),NullLogger<QueueReevaluationWorker>.Instance);
        await worker.StartAsync(default);
        try{
            using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(85));
            while(QueueRules.Find(runtime.Read(),id).Reason!="VerificationUnavailable")await Task.Delay(25,budget.Token);
            Assert.Equal(0,deletes);nativeGone=false;
            while(QueueRules.Find(runtime.Read(),id).Reason=="VerificationUnavailable")await Task.Delay(100,budget.Token);
            Assert.NotNull(QueueRules.Find(runtime.Read(),id).LastCheckedAt);
            Assert.Equal(0,deletes);Assert.DoesNotContain(runtime.History(),entry=>entry.Kind=="ExecutionClaimed");
        }finally{await worker.StopAsync(default);}
    }
    private void Due()
    {
        clock.Now = clock.Now.AddHours(48);
        runtime.Write(Guid.NewGuid(), "fixture", "Heartbeat", s => { s.LastHeartbeat = clock.Now; return true; });
    }
    [Fact] public async Task BenignConnectionEditPreservesLegacyFingerprintAndConsentAndAllowsFreshExecution()
    {
        var id=await Seed();
        runtime.Write(Guid.NewGuid(),"fixture","LegacyIdentity",s=>{QueueRules.Find(s,id).Target=QueueRules.Find(s,id).Target with{Fingerprint="legacy-connection-bound-hash"};return true;});
        var saved=QueueRules.Find(runtime.Read(),id);var consents=JsonSerializer.Serialize(saved.Consents);var approval=JsonSerializer.Serialize(saved.AdministratorApproval);
        runtime.Write(Guid.NewGuid(),"fixture","ConnectionEdit",s=>{s.Seerr.BaseUrl="https://renamed-seerr.invalid";s.Seerr.Revision++;return true;});
        var resolved=await targets.ResolveAsync(new Account(owner.Id,true),new(movie.Id,null,false),default);
        Assert.Equal(saved.Target.Fingerprint,resolved.Fingerprint);Assert.Empty(MediaIdentity.Differences(saved.Target,resolved));
        var check=await gateway.PreflightAsync(saved,default);Assert.True(check.Evidence.TargetVerified);Assert.Empty(check.Evidence.TargetDifferences);
        Assert.Equal(consents,JsonSerializer.Serialize(QueueRules.Find(runtime.Read(),id).Consents));Assert.Equal(approval,JsonSerializer.Serialize(QueueRules.Find(runtime.Read(),id).AdministratorApproval));
        Due();await new ExecutionCoordinator(runtime,gateway,clock).ExecuteAsync(id,default);Assert.Equal(1,deletes);
    }
    [Fact] public async Task ChangedManagedServiceExplainsMismatchAndNeverDispatches()
    {
        var id=await Seed();managedServiceId=7;Due();var p=QueueRules.Find(runtime.Read(),id);
        var check=await gateway.PreflightAsync(p,default);Assert.False(check.Evidence.TargetVerified);
        Assert.Contains(check.Evidence.TargetDifferences,d=>d.Field=="Sonarr/Radarr target"&&d.Expected=="radarr|0|123"&&d.Current=="radarr|7|123");
        var error=await Assert.ThrowsAsync<QueueException>(()=>new ExecutionCoordinator(runtime,gateway,clock).ExecuteAsync(id,default));Assert.Equal("ExecutionBlocked",error.Code);Assert.Equal(0,deletes);Assert.Null(QueueRules.Find(runtime.Read(),id).Claim);
    }
    [Theory][InlineData(false)][InlineData(true)] public async Task DispatchUsesLiveIdentityRatherThanConnectionRevisionAsAuthority(bool connectionRace)
    {
        var id=await Seed();Due();var p=QueueRules.Find(runtime.Read(),id);var check=await gateway.PreflightAsync(p,default);
        runtime.Write(Guid.NewGuid(),"fixture","ExecutionClaimed",s=>{QueueRules.Find(s,id).Claim=QueueRules.Claim(s,id,check.ProposalRevision,check.Evidence,clock.Now) with{ActivityGeneration=check.ActivityGeneration};return true;});
        p=QueueRules.Find(runtime.Read(),id);
        if(connectionRace)seerrUserReadAction=()=>runtime.Write(Guid.NewGuid(),"fixture","ConnectionRace",s=>{s.Seerr.Revision++;return true;});else managedServiceId=7;
        if(connectionRace){await gateway.DeleteOnceAsync(p,default);Assert.Equal(1,deletes);}
        else{await Assert.ThrowsAsync<QueueException>(()=>gateway.DeleteOnceAsync(p,default));Assert.Equal(0,deletes);}
        Assert.NotNull(QueueRules.Find(runtime.Read(),id).Claim);
    }
    [Fact] public async Task RealGatewayPersistsClaimAndSeparateOutcomeBeforeCompletion()
    {
        var id = await Seed(); Due();
        await new ExecutionCoordinator(runtime, gateway, clock).ExecuteAsync(id, default);
        Assert.Equal(1, deletes); Assert.Equal(ProposalStatus.Completed, QueueRules.Find(runtime.Read(), id).Status);
        Assert.NotNull(QueueRules.Find(runtime.Read(), id).FilesDeletedAt);
        nativeGone = true;
        var completed = QueueRules.Find(runtime.Read(), id);
        Assert.True(targets.Accessible(owner.Id, completed)); Assert.False(targets.Accessible(restricted.Id, completed));
    }
    [Fact] public async Task DirectSeerrDeletionClosesPendingWorkWithoutAnotherDeleteOrAFalseQueueCompletion()
    {
        var id=await Seed();deleted=true;nativeGone=true;
        var presentation=new MediaPresentationService(runtime,null!,null!,null!,Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?directory:throw new NotSupportedException()),null!,clock);
        var maintenance=new RemovalMaintenanceService(runtime,gateway,presentation,clock);Assert.False(await maintenance.ReevaluateAsync(default));
        var p=QueueRules.Find(runtime.Read(),id);Assert.Equal(ProposalStatus.Cancelled,p.Status);Assert.Equal("RemovedOutsideQueue",p.Reason);
        Assert.Null(p.Claim);Assert.Null(p.FilesDeletedAt);Assert.Equal(0,deletes);Assert.True(targets.Accessible(owner.Id,p));
        var projection=QueueRules.Project(runtime.Read(),p,owner.Id,clock.Now);Assert.Equal("Removed outside the queue",projection.StatusLabel);Assert.False(projection.CanUndo);Assert.Null(projection.ScheduledFor);
        Assert.Contains(runtime.Read().Notices,n=>n.ProposalId==id&&n.Text.Contains("outside this queue"));
        var count=runtime.Read().Notices.Count;await maintenance.ReevaluateAsync(default);Assert.Equal(count,runtime.Read().Notices.Count);Assert.Equal(0,deletes);
        Assert.DoesNotContain(runtime.History(),e=>e.Kind=="ExecutionClaimed");
    }
    [Theory][InlineData(false)][InlineData(true)] public async Task MissingSeerrRecordNeverProvesFileDeletionAndRequiresTheCorrectServerAssociation(bool wrongAssociation)
    {
        var id=await Seed();missingMediaRecord=true;wrongSeerrServer=wrongAssociation;
        var presentation=new MediaPresentationService(runtime,null!,null!,null!,Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?directory:throw new NotSupportedException()),null!,clock);
        var maintenance = new RemovalMaintenanceService(runtime, gateway, presentation, clock);
        await maintenance.ReevaluateAsync(default);
        var p=QueueRules.Find(runtime.Read(),id);Assert.Equal(ProposalStatus.Blocked,p.Status);
        Assert.Equal("VerificationUnavailable",p.Reason);Assert.Null(p.FilesDeletedAt);Assert.Null(p.Claim);Assert.Equal(0,deletes);
        var writes = runtime.History().Count(entry => entry.Kind == "VerificationUnavailable");
        Assert.True(await maintenance.ReevaluateAsync(default));
        Assert.Equal(writes, runtime.History().Count(entry => entry.Kind == "VerificationUnavailable"));
        Assert.Equal(p.Revision, QueueRules.Find(runtime.Read(), id).Revision);
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"id\":1,\"mediaInfo\":null}")]
    [InlineData("{\"id\":1,\"mediaInfo\":{\"id\":99,\"tmdbId\":1,\"mediaType\":\"movie\",\"status\":7}}")]
    public async Task InvalidDetailResponsesNeverCloseExistingWork(string response)
    {
        var id=await Seed();var before=QueueRules.Find(runtime.Read(),id);
        mediaResponse=response;
        var presentation=new MediaPresentationService(runtime,null!,null!,null!,Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?directory:throw new NotSupportedException()),null!,clock);
        await new RemovalMaintenanceService(runtime,gateway,presentation,clock).ReevaluateAsync(default);
        var p=QueueRules.Find(runtime.Read(),id);
        Assert.Equal(ProposalStatus.Blocked,p.Status);Assert.Equal("VerificationUnavailable",p.Reason);
        Assert.Equal(JsonSerializer.Serialize(before.Consents),JsonSerializer.Serialize(p.Consents));
        Assert.Null(p.ClosedAt);Assert.Null(p.FilesDeletedAt);Assert.Null(p.Claim);Assert.Equal(0,deletes);
    }

    [Fact] public async Task ExternalDeletionEvidenceCannotCrossTmdbIdentityOrQualityEdition()
    {
        var id=await Seed();var p=QueueRules.Find(runtime.Read(),id);record4KStatus=7;
        Assert.Null(await gateway.InspectExternalChangeAsync(p,default));
        deleted=true;recordTmdb=2;await Assert.ThrowsAsync<QueueException>(()=>gateway.InspectExternalChangeAsync(p,default));
        recordTmdb=1;Assert.Equal("RemovedOutsideQueue",(await gateway.InspectExternalChangeAsync(p,default))!.Reason);
        Assert.Equal(0,deletes);
    }
    [Fact] public async Task DeletionOutsideSeerrDuringDispatchReadConsumesTheClaimWithoutResending()
    {
        var id=await Seed();Due();mediaReadAction=()=>deleted=true;
        var coordinator=new ExecutionCoordinator(runtime,gateway,clock);await coordinator.ExecuteAsync(id,default);
        Assert.Equal(0,deletes);Assert.Equal(ProposalStatus.Uncertain,QueueRules.Find(runtime.Read(),id).Status);
        await Assert.ThrowsAsync<QueueException>(()=>coordinator.ExecuteAsync(id,default));Assert.Equal(0,deletes);
    }
    [Theory]
    [InlineData("serviceId", null)] [InlineData("externalServiceId", null)]
    [InlineData("jellyfinMediaId", null)] [InlineData("serviceId", 2)]
    [InlineData("externalServiceId", 456)] [InlineData("mediaType", "tv")]
    [InlineData("status", 7)]
    public async Task IncompleteOrChangedFinalScopeConsumesClaimWithoutDeleting(string field, object? value)
    {
        var id=await Seed();Due();
        mediaReadAction=()=>{
            var info=new Dictionary<string,object?> { ["id"]=42,["tmdbId"]=1,["mediaType"]="movie",["status"]=5,["serviceId"]=managedServiceId,["externalServiceId"]=123,["jellyfinMediaId"]=movie.Id.ToString() };
            info[field]=value;mediaResponse=JsonSerializer.Serialize(new{id=1,mediaInfo=info});
        };
        var coordinator=new ExecutionCoordinator(runtime,gateway,clock);
        await coordinator.ExecuteAsync(id,default);
        Assert.Equal(0,deletes);var p=QueueRules.Find(runtime.Read(),id);Assert.Equal(ProposalStatus.Uncertain,p.Status);Assert.NotNull(p.Claim);Assert.Null(p.FilesDeletedAt);
        await Assert.ThrowsAsync<QueueException>(()=>coordinator.ExecuteAsync(id,default));Assert.Equal(0,deletes);
    }

    [Fact] public async Task NativeRevocationDuringTheFinalSeerrReadPreventsTheDestructiveCall()
    {
        var id=await Seed();Due();mediaReadAction=()=>owner.SetPermission(Jellyfin.Database.Implementations.Enums.PermissionKind.IsDisabled,true);
        await new ExecutionCoordinator(runtime,gateway,clock).ExecuteAsync(id,default);
        Assert.Equal(0,deletes);Assert.Equal(ProposalStatus.Uncertain,QueueRules.Find(runtime.Read(),id).Status);
    }
    [Fact] public async Task RequestDeclinedDirectlyInSeerrClosesItsPendingQueueEntryWithoutASecondDecline()
    {
        unfulfilled=true;pendingOnly=true;var target=await targets.ResolveAsync(new(owner.Id,true),new(null,9,false),default);
        var id=runtime.Write(Guid.NewGuid(),"fixture","Propose",state=>QueueRules.Propose(state,new(owner.Id,true),target,true,QueueRules.Snapshot(state,target,owner.Id),clock.Now).Id);
        declines=1; // Simulate an out-of-band human action, not a queue dispatch.
        var presentation=new MediaPresentationService(runtime,null!,null!,null!,Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?directory:throw new NotSupportedException()),null!,clock);
        await new RemovalMaintenanceService(runtime,gateway,presentation,clock).ReevaluateAsync(default);
        var p=QueueRules.Find(runtime.Read(),id);Assert.Equal("RequestClosedOutsideQueue",p.Reason);Assert.Equal(ProposalStatus.Cancelled,p.Status);
        Assert.Equal(1,declines);Assert.Equal(0,deletes);Assert.Null(p.Claim);Assert.Null(p.FilesDeletedAt);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExternalDeclineRequiresTheSameRequestOwnerAndCurrentTransport(bool changeEndpoint, bool changeOwner)
    {
        unfulfilled = true;
        pendingOnly = true;
        var target = await targets.ResolveAsync(new(owner.Id, true), new(null, 9, false), default);
        var id = runtime.Write(Guid.NewGuid(), "fixture", "Propose", state =>
            QueueRules.Propose(state, new(owner.Id, true), target, true, QueueRules.Snapshot(state, target, owner.Id), clock.Now).Id);
        declines = 1;
        otherRequestOwner = changeOwner;
        seerrUserReadAction = () => runtime.Write(Guid.NewGuid(), "fixture", "ConnectionChanged", state =>
        {
            state.Seerr.Revision++;
            if (changeEndpoint) state.Seerr.BaseUrl = "https://replacement.invalid";
            return true;
        });
        var paths = Fake<IApplicationPaths>((method, _) => method.Name == "get_DataPath" ? directory : throw new NotSupportedException());
        var presentation = new MediaPresentationService(runtime, null!, null!, null!, paths, null!, clock);
        var maintenance = new RemovalMaintenanceService(runtime, gateway, presentation, clock);
        await maintenance.ReevaluateAsync(default);

        var proposal = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(!changeEndpoint && !changeOwner, proposal.Terminal);
        Assert.Null(proposal.Claim);
        Assert.Null(proposal.FilesDeletedAt);
        if (changeEndpoint)
        {
            // The replacement can close only after its own matching observation.
            await maintenance.ReevaluateAsync(default);
            Assert.Equal("RequestClosedOutsideQueue", QueueRules.Find(runtime.Read(), id).Reason);
        }
        Assert.Equal(1, declines);
        Assert.Equal(0, deletes);
    }
    [Fact] public async Task PersonalDelayChangedDuringFinalSeerrReadConsumesTheClaimWithoutDeleting()
    {
        var id=await Seed();Due();
        mediaReadAction=()=>runtime.Write(Guid.NewGuid(),"fixture","PreferencesChanged",state=>{
            QueueRules.UpdatePreferences(state,owner.Id,state.Preferences.GetValueOrDefault(owner.Id)?.Revision??0,96,true);return true;
        });
        var coordinator=new ExecutionCoordinator(runtime,gateway,clock);await coordinator.ExecuteAsync(id,default);
        Assert.Equal(0,deletes);Assert.Equal(ProposalStatus.Uncertain,QueueRules.Find(runtime.Read(),id).Status);
        await Assert.ThrowsAsync<QueueException>(()=>coordinator.ExecuteAsync(id,default));Assert.Equal(0,deletes);
    }
    [Theory][InlineData("allow")][InlineData("keep")][InlineData("undo")]
    public async Task OldNotificationActionsCannotMutateAnExternallyClosedRequest(string action)
    {
        var id=await Seed();var adapter=new NotificationCommands(runtime,targets,identity,clock);
        var entry=new NotificationEvent(1,Guid.NewGuid(),"deletion-queue","proposal.updated","info","Movie","Updated",[owner.Id],false,clock.Now,Metadata:new(){["proposalId"]=id.ToString()});
        var json=Contract.Serialize(entry);
        var controls=JsonSerializer.Deserialize<NotificationCommand[]>(await adapter.DispatchAsync(owner.Id,json,null,default),Contract.Json)!;
        var stale=controls.Single(command=>command.Id==action);deleted=true;
        var presentation=new MediaPresentationService(runtime,null!,null!,null!,Fake<IApplicationPaths>((m,_)=>m.Name=="get_DataPath"?directory:throw new NotSupportedException()),null!,clock);
        await new RemovalMaintenanceService(runtime,gateway,presentation,clock).ReevaluateAsync(default);
        Assert.Equal("[]",await adapter.DispatchAsync(owner.Id,json,null,default));
        await Assert.ThrowsAsync<QueueException>(()=>adapter.DispatchAsync(owner.Id,json,Contract.Serialize(new NotificationCommandRequest(action,Guid.NewGuid(),stale.Revision,stale.Snapshot)),default));
        var current=QueueRules.Find(runtime.Read(),id);Assert.Equal("RemovedOutsideQueue",current.Reason);Assert.Equal(ProposalStatus.Cancelled,current.Status);
        Assert.Null(current.Claim);Assert.Null(current.FilesDeletedAt);Assert.Equal(0,deletes);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task SuccessfulNativeCheckWithNoHistoryMeansUnplayedAndSupersedesLocalObservation(bool absentRecord)
    {
        var id = await Seed(); var original = QueueRules.Find(runtime.Read(), id);
        var zeroSnapshot = QueueRules.Snapshot(runtime.Read(), original.Target, owner.Id);
        runtime.Write(Guid.NewGuid(), "fixture", "LocalActivity", s => { QueueRules.RecordActivity(s, owner.Id, original.Target.ActivityKey, null, false, clock.Now); return true; });
        noHistoryRecord = absentRecord;
        var preflight = await gateway.PreflightAsync(QueueRules.Find(runtime.Read(), id), default);
        Assert.True(preflight.Evidence.NativeHistoryVerified);
        var state = runtime.Read(); var p = QueueRules.Find(state, id);
        Assert.Equal(DateTimeOffset.MinValue, Assert.Single(state.Activity).At);
        Assert.NotEqual(zeroSnapshot, QueueRules.Snapshot(state, p.Target, owner.Id));
        QueueRules.Evaluate(state, p, preflight.Evidence, clock.Now);
        Assert.Equal(ProposalStatus.Waiting, p.Status);
        Assert.Null(QueueRules.Project(state, p, owner.Id, clock.Now).OwnActivityAt);
        Assert.True(p.NotBefore >= clock.Now.AddHours(48)); Assert.Equal(0, deletes);
        var activityRevision = Assert.Single(state.Activity).Revision;
        var inventoryWrites = runtime.History().Count(entry => entry.Kind == "HistoricalActivityVerified");
        var repeated = await gateway.PreflightAsync(QueueRules.Find(runtime.Read(), id), default);
        Assert.True(repeated.Evidence.NativeHistoryVerified);
        Assert.Equal(activityRevision, Assert.Single(runtime.Read().Activity).Revision);
        Assert.Equal(inventoryWrites, runtime.History().Count(entry => entry.Kind == "HistoricalActivityVerified"));
    }

    [Fact] public async Task NoSavedHistoryCannotHideLivePlaybackOrTurnAReadFailureIntoUnplayed()
    {
        var id = await Seed(); noHistoryRecord = true; nativePlaying = true;
        runtime.Write(Guid.NewGuid(), "fixture", "LocalActivity", s => { QueueRules.RecordActivity(s, owner.Id, QueueRules.Find(s, id).Target.ActivityKey, null, false, clock.Now); return true; });
        var before = JsonSerializer.Serialize(runtime.Read().Activity);
        Assert.False((await gateway.PreflightAsync(QueueRules.Find(runtime.Read(), id), default)).Evidence.NativeHistoryVerified);
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().Activity));
        nativePlaying = false; historyReadFails = true;
        await Assert.ThrowsAsync<IOException>(() => gateway.PreflightAsync(QueueRules.Find(runtime.Read(), id), default));
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().Activity));
        Assert.Equal(0, deletes); Assert.Null(QueueRules.Find(runtime.Read(), id).Claim);
    }

    [Fact] public async Task FreshNativeInventoryCanVerifyRestartWarmupButNeverAnUnhealthyCollector()
    {
        var id = await Seed();
        runtime.Write(Guid.NewGuid(), "fixture", "Restart", s => {
            QueueRules.BreakCoverage(s, "RestartWarmup", clock.Now); s.CoverageHealthy = true; s.LastHeartbeat = clock.Now; return true;
        });
        var p = QueueRules.Find(runtime.Read(), id);
        var check = await gateway.PreflightAsync(p, default);
        Assert.True(check.Evidence.NativeHistoryVerified);
        runtime.Write(Guid.NewGuid(), "fixture", "Evaluate", s => { QueueRules.Evaluate(s, QueueRules.Find(s, id), check.Evidence, clock.Now); return true; });
        Assert.Equal(ProposalStatus.Waiting, QueueRules.Find(runtime.Read(), id).Status);
        runtime.MarkCollectorFailed();
        Assert.False((await gateway.PreflightAsync(QueueRules.Find(runtime.Read(), id), default)).Evidence.NativeHistoryVerified);
    }
    [Fact] public async Task NativeHistoryScanCannotClearActivityCommittedDuringTheRead()
    {
        var id = await Seed(); noHistoryRecord = true;
        var target = QueueRules.Find(runtime.Read(), id).Target;
        historyReadAction = () =>
        {
            historyReadAction = null;
            runtime.Write(Guid.NewGuid(), "fixture", "ActivityCaptured", state =>
            {
                QueueRules.RecordActivity(state, owner.Id, target.ActivityKey, "fixture-session", false, clock.Now);
                return true;
            });
        };
        var check = await gateway.PreflightAsync(QueueRules.Find(runtime.Read(), id), default);
        Assert.False(check.Evidence.NativeHistoryVerified);
        var state = runtime.Read();
        var activity = Assert.Single(state.Activity);
        Assert.Equal("fixture-session", Assert.Single(activity.Sessions));
        Assert.Equal(clock.Now, activity.At);
        Assert.Equal(clock.Now, QueueRules.Find(state, id).LastPlaybackResetAt);
        Assert.Null(QueueRules.Project(state, QueueRules.Find(state, id), owner.Id, clock.Now).OwnAnswer);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task UnfulfilledOwnRequestsUseVerifiedOwnershipWithoutNeedingANativeItem(bool pending)
    {
        unfulfilled = true; pendingOnly = pending;
        var target = await targets.ResolveAsync(new Account(owner.Id, true), new(null, 9, false), default);
        Assert.Equal(Guid.Empty, target.JellyfinItemId); Assert.Equal(9, target.RequestId); Assert.Equal(pending, target.RequestOnly);
        Assert.True(targets.Accessible(owner.Id, target)); Assert.False(targets.Accessible(restricted.Id, target));
        var id = runtime.Write(Guid.NewGuid(), "fixture", "Propose", state => {
            var p = QueueRules.Propose(state, new(owner.Id, true), target, true, QueueRules.Snapshot(state, target, owner.Id), clock.Now);
            QueueRules.Evaluate(state, p, QueueRulesTests.Good, clock.Now); return p.Id;
        });
        Due(); await new ExecutionCoordinator(runtime, gateway, clock).ExecuteAsync(id, default);
        Assert.Equal(pending ? 1 : 0, declines); Assert.Equal(0, deletes);
        // Processing-only media has no available files to authorize removing.
        Assert.Equal(pending ? ProposalStatus.Completed : ProposalStatus.Uncertain, QueueRules.Find(runtime.Read(), id).Status);
    }
    [Fact] public async Task AnotherUsersUnfulfilledRequestIsNeverAuthorizedByTheApiKey()
    {
        unfulfilled = true; pendingOnly = true; otherRequestOwner = true;
        await Assert.ThrowsAsync<QueueException>(() => targets.ResolveAsync(new Account(owner.Id, true), new(null, 9, false), default));
        Assert.Equal(0, declines); Assert.Equal(0, deletes);
    }
    [Fact] public async Task NotificationControlsProjectCallerConsentAndUseRevisionCheckedCommands()
    {
        var id = await Seed(); var adapter = new NotificationCommands(runtime, targets, identity, clock);
        var entry = new AccountHub.Api.NotificationEvent(1, Guid.NewGuid(), "deletion-queue", "proposal.updated", "info", "Movie", "Updated", [owner.Id], false, clock.Now, Metadata: new() { ["proposalId"] = id.ToString() });
        var json = AccountHub.Api.Contract.Serialize(entry);
        var commands = JsonSerializer.Deserialize<AccountHub.Api.NotificationCommand[]>(await adapter.DispatchAsync(owner.Id, json, null, default), AccountHub.Api.Contract.Json)!;
        Assert.Equal(3, commands.Length); Assert.True(commands.Single(command => command.Id == "allow").Selected);
        var keep = commands.Single(command => command.Id == "keep");
        var request = AccountHub.Api.Contract.Serialize(new AccountHub.Api.NotificationCommandRequest("keep", Guid.NewGuid(), keep.Revision, keep.Snapshot));
        var changed = await adapter.DispatchAsync(owner.Id, json, request, default);
        Assert.True(JsonSerializer.Deserialize<AccountHub.Api.NotificationCommand[]>(changed, AccountHub.Api.Contract.Json)!.Single(command => command.Id == "keep").Selected);
        await Assert.ThrowsAsync<QueueException>(() => adapter.DispatchAsync(owner.Id, json, AccountHub.Api.Contract.Serialize(new AccountHub.Api.NotificationCommandRequest("allow", Guid.NewGuid(), keep.Revision, keep.Snapshot)), default));
        await Assert.ThrowsAsync<QueueException>(() => adapter.DispatchAsync(restricted.Id, json, null, default));
    }
    [Fact] public async Task PlaybackProgressKeepsConsentProtectionWithoutSpammingReadNotices()
    {
        var id = await Seed(); var notice = Assert.Single(runtime.Read().Notices);
        runtime.Write(Guid.NewGuid(), "fixture", "NoticeMarkedRead", state => { NoticeRules.MarkRead(state, notice.Id, owner.Id, clock.Now); return true; });
        runtime.Write(Guid.NewGuid(), "activity", "PlaybackProgressCaptured", state => {
            QueueRules.RecordActivity(state, owner.Id, QueueRules.Find(state, id).Target.ActivityKey, "play", false, clock.Now); return true;
        });
        var current = runtime.Read(); Assert.Single(current.Notices); Assert.Equal(ProposalStatus.Blocked, QueueRules.Find(current, id).Status);
        Assert.Null(QueueRules.Project(current, QueueRules.Find(current, id), owner.Id, clock.Now).OwnAnswer);
    }
    [Fact] public async Task RealGatewayDoesNotResendAfterTimeoutAndReconcilesOnlyByReading()
    {
        var id = await Seed(); Due(); timeout = true;
        var coordinator = new ExecutionCoordinator(runtime, gateway, clock);
        await coordinator.ExecuteAsync(id, default);
        Assert.Equal(ProposalStatus.Uncertain, QueueRules.Find(runtime.Read(), id).Status);
        await Assert.ThrowsAsync<QueueException>(() => coordinator.ExecuteAsync(id, default));
        await coordinator.ReconcileAsync(id, default);
        Assert.Equal(1, deletes); Assert.Equal(ProposalStatus.FilesDeleted, QueueRules.Find(runtime.Read(), id).Status);
    }
    [Fact] public async Task RestrictedViewerHistoricalActivityBlocksRealGatewayWithoutRecordingConsent()
    {
        var id = await Seed(); Due(); historical = clock.Now.UtcDateTime.AddHours(-1);
        await Assert.ThrowsAsync<QueueException>(() => new ExecutionCoordinator(runtime, gateway, clock).ExecuteAsync(id, default));
        var state = runtime.Read(); Assert.Contains(state.Activity, a => a.UserId == restricted.Id);
        Assert.False(QueueRules.Find(state, id).Consents.ContainsKey(restricted.Id)); Assert.Equal(0, deletes);
    }
    [Fact] public async Task PendingNativeActivityBlocksDispatch()
    {
        var id = await Seed(); Due(); fence.Capturing();
        await Assert.ThrowsAsync<QueueException>(() => new ExecutionCoordinator(runtime, gateway, clock).ExecuteAsync(id, default));
        Assert.Equal(0, deletes);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task OptionalApprovalUsesTheApproversLiveRole(bool stillAdministrator)
    {
        runtime.Write(Guid.NewGuid(), "fixture", "RequireApproval", s => { s.Policy.RequireAdministratorApproval = true; return true; });
        var id = await Seed(); administrator = true;
        runtime.Write(Guid.NewGuid(), "fixture", "Approve", s =>
        {
            var p = QueueRules.Find(s, id);
            QueueRules.AdministratorDecision(s, id, new(owner.Id, true, true), p.Revision, QueueRules.AdministratorSnapshot(s, p), true, true, clock.Now);
            QueueRules.Evaluate(s, p, QueueRulesTests.Good with { AdministratorAuthorized = true }, clock.Now); return true;
        });
        Due(); administrator = stillAdministrator;
        var coordinator = new ExecutionCoordinator(runtime, gateway, clock);
        if (stillAdministrator) { await coordinator.ExecuteAsync(id, default); Assert.Equal(1, deletes); }
        else { await Assert.ThrowsAsync<QueueException>(() => coordinator.ExecuteAsync(id, default)); Assert.Equal(0, deletes); }
    }
    [Theory] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task ChangedAutomaticRuleBlocksPreclaimPreDispatchAndFinalDispatch(int denyAt) {
        administrator = true; var id = await Seed(); Due(); denyRuleAt = denyAt;
        runtime.Write(Guid.NewGuid(), "fixture", "AutomaticOrigin", state => { var p = QueueRules.Find(state, id); p.RequiresAutomaticRuleValidation = true; p.AutomaticRuleId = "fixture-rule"; return true; });
        var coordinator = new ExecutionCoordinator(runtime, gateway, clock);
        if (denyAt == 1) await Assert.ThrowsAsync<QueueException>(() => coordinator.ExecuteAsync(id, default));
        else await coordinator.ExecuteAsync(id, default);
        Assert.Equal(0, deletes); Assert.Equal(denyAt, ruleChecks);
        if (denyAt > 1) { Assert.Equal(ProposalStatus.Uncertain, QueueRules.Find(runtime.Read(), id).Status); await Assert.ThrowsAsync<QueueException>(() => coordinator.ExecuteAsync(id, default)); }
    }
    [Fact] public async Task SavedSeerrConnectionTestVerifiesAuthenticationIdentityAndVersionWithoutWrites() {
        administrator = true;
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new("Jellyfin-IsApiKey", "false"), new("Jellyfin-UserId", owner.Id.ToString())], "fixture"));
        var host = Fake<IServerApplicationHost>((m, _) => m.Name == "get_SystemId" ? "fixture-server" : throw new NotSupportedException());
        var controller = new Jellyfin.Plugin.DeletionQueue.Api.QueueController(runtime, identity, targets, null!, host, clock, null!) { ControllerContext = new() { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = principal } } };
        var before = runtime.History().Count;
        async Task<JsonElement> Test(ISeerrClientFactory factory) => JsonSerializer.SerializeToElement(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.TestSeerr(factory, default)).Value, HubWire.Json);
        var good = await Test(new Factory(Send)); Assert.True(good.GetProperty("working").GetBoolean()); Assert.Equal("3.0.0", good.GetProperty("version").GetString());
        wrongSeerrServer = true; Assert.False((await Test(new Factory(Send))).GetProperty("working").GetBoolean());
        var failed = await Test(new Factory(_ => new(HttpStatusCode.Forbidden) { Content = new StringContent("synthetic-key must never be returned") }));
        Assert.False(failed.GetProperty("working").GetBoolean()); Assert.DoesNotContain("synthetic-key", failed.GetRawText());
        Assert.Equal(before, runtime.History().Count); Assert.Equal(0, deletes); Assert.Equal(0, declines);
        administrator = false; await Assert.ThrowsAsync<QueueException>(() => controller.TestSeerr(new Factory(Send), default));
    }
    public void Dispose() { seerrProvider.Dispose(); rulesProvider.Dispose(); runtime.Dispose(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
