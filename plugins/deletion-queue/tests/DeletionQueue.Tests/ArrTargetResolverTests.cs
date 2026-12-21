using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using DeletionQueue.Core.Workflows;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.DeletionQueue;
using Jellyfin.Plugin.DeletionQueue.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Users;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DeletionQueue.Tests;

public sealed class ArrTargetResolverTests : IDisposable
{
    public class Proxy : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Call = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args ?? []);
    }
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class
    { var value = DispatchProxy.Create<T, Proxy>(); ((Proxy)(object)value).Call = call; return value; }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(send(request)); }
    private sealed class Factory(Func<HttpRequestMessage, HttpResponseMessage> send) : IArrClientFactory
    { public ArrClient Create(ArrSource source, ArrConnectionSettings settings) => new(source, settings, new Handler(send)); }
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dq-native-arr-" + Guid.NewGuid().ToString("N"));
    private readonly User owner = new("fixture-owner", "auth", "reset") { Id = Guid.NewGuid() };
    private readonly Movie movie = new() { Id = Guid.NewGuid(), Name = "Fixture", Path = "/movies/fixture/fixture.mkv", ProviderIds = new() { ["Tmdb"] = "100" } };
    private readonly Series series = new() { Id = Guid.NewGuid(), Name = "Fixture series", Path = "/series/fixture", ProviderIds = new() { ["Tmdb"] = "101", ["Tvdb"] = "200" } };
    private readonly Season season;
    private readonly Season sibling;
    private readonly Episode episode;
    private readonly QueueRuntime runtime;
    private readonly ArrTargetResolver resolver;
    private readonly IApplicationPaths paths;
    private readonly IUserManager users;
    private readonly ILibraryManager library;
    private readonly Factory clients;
    private bool alternate, inaccessibleEpisode, scopeIncomplete;
    private bool ownerAdministrator = true;
    private Action? onRead;
    private Action? afterUnmonitor;
    private int writes;
    private bool allowEffects, monitored = true, hasFile = true, recordExists = true, loseFinalResponse, revokeAfterUnmonitor;
    private bool seasonMonitored = true;
    private readonly List<MediaSourceInfo> sources = [];
    private readonly List<(HttpMethod Method, string Host)> providerCalls = [];
    private bool replacementHasDifferentRecord;
    private SessionInfo[] nativeSessions = [];

    [Fact]
    public void WorkflowPlaybackReadsOnlySelectedMovieOrSeasonAndFailsClosedOnScopeOrVisibilityLoss()
    {
        var now = DateTimeOffset.Parse("2026-11-19T12:00:00Z");
        var requested = new List<Guid>();
        var data = Fake<IUserDataManager>((m, args) =>
        {
            if (m.Name != "GetUserData") throw new NotSupportedException(m.Name);
            var id = ((BaseItem)args[1]!).Id;
            requested.Add(id);
            return new UserItemData { Key = id.ToString("D"), LastPlayedDate = id == episode.Id ? now.UtcDateTime.AddDays(-2) : null };
        });
        var reader = new WorkflowPlaybackMetadata(library, users, data);
        Assert.Equal(now.AddDays(-2), reader.Read(season.Id, [owner.Id], now)[owner.Id]);
        Assert.Equal([episode.Id], requested);
        requested.Clear();
        Assert.Null(reader.Read(movie.Id, [owner.Id], now)[owner.Id]);
        Assert.Equal([movie.Id], requested);
        requested.Clear();
        inaccessibleEpisode = true;
        Assert.Empty(reader.Read(season.Id, [owner.Id], now));
        Assert.Empty(requested);
        inaccessibleEpisode = false;
        episode.ParentIndexNumber = 2;
        Assert.Empty(reader.Read(season.Id, [owner.Id], now));
        Assert.Empty(requested);
        Assert.Empty(reader.Read(movie.Id, [Guid.NewGuid()], now));
        Assert.Empty(requested);
    }

    public ArrTargetResolverTests()
    {
        season = new() { Id = Guid.NewGuid(), SeriesId = series.Id, Name = "Season 1", IndexNumber = 1 };
        sibling = new() { Id = Guid.NewGuid(), SeriesId = series.Id, Name = "Season 2", IndexNumber = 2 };
        episode = new() { Id = Guid.NewGuid(), SeriesId = series.Id, ParentIndexNumber = 1, Path = "/series/fixture/S01/fixture.mkv" };
        paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? directory : throw new NotSupportedException(m.Name));
        runtime = new(paths, NullLogger<QueueRuntime>.Instance, TimeProvider.System);
        runtime.Write(Guid.NewGuid(), "fixture", "Connections", state =>
        {
            state.Arr.Radarr = new() { BaseUrl = "https://radarr.fixture.invalid", ApiKey = "fixture-key" };
            state.Arr.Sonarr = new() { BaseUrl = "https://sonarr.fixture.invalid", ApiKey = "fixture-key" };
            return true;
        });
        users = Fake<IUserManager>((m, _) => m.Name switch
        {
            "GetUserById" => owner,
            "GetUsers" => new[] { owner },
            "GetUserDto" => new UserDto { Id = owner.Id, Policy = new UserPolicy { IsAdministrator = ownerAdministrator, IsDisabled = owner.HasPermission(PermissionKind.IsDisabled) } },
            _ => throw new NotSupportedException(m.Name)
        });
        library = Fake<ILibraryManager>((m, args) => m.Name switch
        {
            "GetItemById" => new BaseItem[] { movie, series, season, episode }.FirstOrDefault(i => i.Id == (Guid)args[0]! && !(inaccessibleEpisode && i == episode)),
            "GetItemList" => ((InternalItemsQuery)args[0]!).IncludeItemTypes.Contains(Jellyfin.Data.Enums.BaseItemKind.Movie) ? new BaseItem[] { movie } :
                ((InternalItemsQuery)args[0]!).IncludeItemTypes.Contains(Jellyfin.Data.Enums.BaseItemKind.Series) ? new BaseItem[] { series } :
                ((InternalItemsQuery)args[0]!).IncludeItemTypes.Contains(Jellyfin.Data.Enums.BaseItemKind.Season) ? new BaseItem[] { season, sibling } :
                scopeIncomplete ? new BaseItem[] { movie } : new BaseItem[] { episode },
            _ => throw new NotSupportedException(m.Name)
        });
        var media = Fake<IMediaSourceManager>((m, args) =>
        {
            if (m.Name != "GetStaticMediaSources") throw new NotSupportedException(m.Name);
            if (sources.Count > 0) return sources;
            var video = (Video)args[0]!;
            return new List<MediaSourceInfo> { new() { Path = video.Path, Protocol = MediaProtocol.File, VideoType = VideoType.VideoFile, Size = alternate ? 999 : 1234 } };
        });
        clients = new Factory(Send);
        resolver = new(library, users, media, runtime, clients);
    }

    private HttpResponseMessage Send(HttpRequestMessage request)
    {
        var host = request.RequestUri!.Host;
        providerCalls.Add((request.Method, host));
        if (request.Method != HttpMethod.Get)
        {
            writes++;
            if (!allowEffects) throw new InvalidOperationException("Read-only resolver cannot mutate");
            var pending = runtime.Read().Proposals.Single(p => p.ArrExecution is not null).ArrExecution!.Effects.Last();
            Assert.Equal(ArrEffectStatus.Claimed, pending.Status);
            if (request.Method == HttpMethod.Put)
            {
                Assert.Equal(ArrEffectKind.Unmonitor, pending.Kind);
                using var payload = System.Text.Json.JsonDocument.Parse(request.Content!.ReadAsStream());
                monitored = payload.RootElement.GetProperty("monitored").GetBoolean();
                if (request.RequestUri!.AbsolutePath == "/api/v3/series/8")
                {
                    seasonMonitored = payload.RootElement.GetProperty("seasons")[0].GetProperty("monitored").GetBoolean();
                    Assert.True(payload.RootElement.GetProperty("seasons")[1].GetProperty("monitored").GetBoolean());
                }
                if (revokeAfterUnmonitor) owner.SetPermission(PermissionKind.IsDisabled, true);
                afterUnmonitor?.Invoke();
            }
            else if (request.RequestUri!.AbsolutePath is "/api/v3/moviefile/10" or "/api/v3/episodefile/10") { Assert.Equal(ArrEffectKind.DeleteFile, pending.Kind); hasFile = false; }
            else
            {
                Assert.Equal(ArrEffectKind.DeleteRecord, pending.Kind); Assert.False(hasFile);
                Assert.Contains("deleteFiles=false", request.RequestUri!.Query, StringComparison.Ordinal); recordExists = false;
                if (loseFinalResponse) throw new HttpRequestException("Synthetic response loss");
            }
            return new(HttpStatusCode.NoContent);
        }
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/api/v3/system/status")
        {
            var radarr = request.RequestUri.Host.StartsWith("radarr", StringComparison.Ordinal);
            var status = new Dictionary<string, string> { ["appName"] = radarr ? "Radarr" : "Sonarr",
                ["version"] = effectVersion ?? (radarr ? "7.1.2.11103" : "4.0.20.3014") };
            if (apiVersion is not null) status["apiVersion"] = apiVersion;
            return new(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(status)) };
        }
        onRead?.Invoke();
        if (path is "/api/v3/moviefile/10" or "/api/v3/episodefile/10" && !hasFile) return new(HttpStatusCode.NotFound);
        var recordId = replacementHasDifferentRecord && host == "radarr-replacement.fixture.invalid" ? 70 : 7;
        var movieJson = System.Text.Json.JsonSerializer.Serialize(new { id = recordId, tmdbId = 100, path = "/movies/fixture", monitored, hasFile,
            movieFile = new { id = 10, movieId = recordId, relativePath = "fixture.mkv", size = 1234 } });
        var seriesJson = System.Text.Json.JsonSerializer.Serialize(new { id = 8, tvdbId = 200, path = "/series/fixture", monitored,
            seasons = new[] { new { seasonNumber = 1, monitored = seasonMonitored }, new { seasonNumber = 2, monitored = true } } });
        if (path is "/api/v3/movie/7" or "/api/v3/series/8" && !recordExists) return new(HttpStatusCode.NotFound);
        var body = path == "/api/v3/movie" ? recordExists ? "[" + movieJson + "]" : "[]" : path is "/api/v3/movie/7" or "/api/v3/movie/70" ? movieJson :
            path == "/api/v3/moviefile/10" ? """{"id":10,"movieId":7,"relativePath":"fixture.mkv","size":1234}""" :
            path == "/api/v3/series" ? recordExists ? "[" + seriesJson + "]" : "[]" : path == "/api/v3/series/8" ? seriesJson :
            path == "/api/v3/episodefile/10" ? """{"id":10,"seriesId":8,"seasonNumber":1,"relativePath":"S01/fixture.mkv","size":1234}""" :
            path == "/api/v3/episodefile" ? hasFile ? """[{"id":10,"seriesId":8,"seasonNumber":1,"relativePath":"S01/fixture.mkv","size":1234}]""" : "[]" :
            path == "/api/v3/episode" ? hasFile ? """[{"id":1,"seriesId":8,"seasonNumber":1,"episodeFileId":10}]""" : """[{"id":1,"seriesId":8,"seasonNumber":1,"episodeFileId":0}]""" : throw new InvalidOperationException(path);
        return new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    [Fact]
    public async Task NativeMovieResolutionNeedsNoSeerrAndPinsExactFiles()
    {
        Assert.Empty(runtime.Read().Seerr.ApiKey);
        var target = await resolver.ResolveAsync(owner.Id, movie.Id, default);
        Assert.Equal(movie.Id, target.JellyfinItemId); Assert.Equal(ArrScope.Movie, target.ArrTarget!.Scope);
        Assert.Equal(10, Assert.Single(target.ArrTarget.Files).Id); Assert.True(target.FilesPinned);
        Assert.Equal(MediaIdentity.Fingerprint(target), target.Fingerprint); Assert.Equal(0, writes);
    }

    [Fact]
    public async Task SeasonAndSeriesRemainDistinctAndEpisodeOnlySelectionIsRejected()
    {
        var selectedSeason = await resolver.ResolveAsync(owner.Id, season.Id, default);
        var selectedSeries = await resolver.ResolveAsync(owner.Id, series.Id, default);
        Assert.Equal(ArrScope.Season, selectedSeason.ArrTarget!.Scope); Assert.Equal(1, selectedSeason.ArrTarget.SeasonNumber);
        Assert.Equal(ArrScope.Series, selectedSeries.ArrTarget!.Scope); Assert.Null(selectedSeries.ArrTarget.SeasonNumber);
        Assert.NotEqual(selectedSeason.Fingerprint, selectedSeries.Fingerprint);
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, episode.Id, default));
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task HiddenScopeMembersAndIncompleteNativeReadsCannotAuthorizeWholeSeries()
    {
        inaccessibleEpisode = true;
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, series.Id, default));
        inaccessibleEpisode = false; scopeIncomplete = true;
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, series.Id, default));
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task WrongEditionSizeAndAmbiguousSourcesFailWithoutMutation()
    {
        alternate = true;
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, movie.Id, default));
        alternate = false;
        sources.AddRange([new() { Path = movie.Path, Protocol = MediaProtocol.File, VideoType = VideoType.VideoFile, Size = 1234 },
            new() { Path = "/movies/other/fixture.mkv", Protocol = MediaProtocol.File, VideoType = VideoType.VideoFile, Size = 1234 }]);
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, movie.Id, default));
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task NativeIdentityAndFileChangesDuringProviderReadsAreRechecked()
    {
        onRead = () => owner.SetPermission(PermissionKind.IsDisabled, true);
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, movie.Id, default));
        owner.SetPermission(PermissionKind.IsDisabled, false);
        onRead = () => alternate = true;
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, movie.Id, default));
        Assert.Equal(0, writes);
    }

    private sealed class EmptyServices : IServiceProvider { public object? GetService(Type serviceType) => null; }

    private async Task<(Guid Id, DirectArrExecutionGateway Gateway)> PrepareGatewayAsync(bool effects = true, Guid? nativeItem = null)
    {
        var target = await resolver.ResolveAsync(owner.Id, nativeItem ?? movie.Id, default);
        var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        runtime.MarkCollectorStarted();
        runtime.Write(Guid.NewGuid(), "fixture", "Proposal", state =>
        {
            state.Policy.DefaultAuthority = ProposalAuthority.AnyAccessibleItem;
            state.Policy.AutomaticDeletion = true;
            state.Policy.SeerrManagedDeletionAcknowledged = false;
            state.Arr.Radarr.EffectsEnabled = effects;
            state.Arr.Sonarr.EffectsEnabled = effects;
            state.CoverageHealthy = true; state.LastHeartbeat = now;
            state.Proposals.Add(new() { Id = id, OwnerId = owner.Id, Target = target, CreatedAt = now.AddDays(-4), EligibleSince = now.AddDays(-4), NotBefore = now.AddHours(-1) });
            return true;
        });
        var sessions = Fake<ISessionManager>((m, _) => m.Name == "get_Sessions" ? nativeSessions : throw new NotSupportedException(m.Name));
        var data = Fake<IUserDataManager>((m, _) => m.Name == "GetUserData" ? null : throw new NotSupportedException(m.Name));
        var host = Fake<MediaBrowser.Controller.IServerApplicationHost>((m, _) => m.Name == "get_SystemId" ? "fixture" : throw new NotSupportedException(m.Name));
        var legacy = new TargetResolver(library, users, runtime, host, new NeverSeerr(), resolver);
        var fence = new ActivityFence();
        var inventory = new ActivityInventory(library, users, data, sessions, runtime, legacy, TimeProvider.System);
        var gateway = new DirectArrExecutionGateway(runtime, resolver, new(users), inventory, fence, TimeProvider.System, clients,
            new AccountHub.Api.AutomaticRuleValidationClient(new EmptyServices()), new Jellyfin.Plugin.AutomaticDeletionRequests.RuleStore(paths), legacy);
        allowEffects = true;
        return (id, gateway);
    }
    private sealed class NeverSeerr : ISeerrClientFactory { public SeerrClient Create(SeerrSettings settings) => throw new InvalidOperationException("Direct execution must not call Seerr"); }
    private string? effectVersion;
    private string? apiVersion;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviewedRemovalRequiresEnabledProviderAndCannotReplay(bool enabled)
    {
        var (id, gateway) = await PrepareGatewayAsync(enabled);
        runtime.Write(Guid.NewGuid(), "fixture", "Ready", state =>
        {
            QueueRules.Find(state, id).Status = ProposalStatus.Ready;
            return true;
        });
        var state = runtime.Read();
        var proposal = QueueRules.Find(state, id);
        var runner = new ExecutionCoordinator(runtime, gateway, TimeProvider.System);
        var review = new ExecutionCoordinator.ReviewedExecution(Guid.NewGuid(), owner.Id, proposal.Revision,
            QueueRules.AdministratorSnapshot(state, proposal), _ => { });
        if (enabled)
        {
            await runner.ExecuteReviewedAsync(id, review, default);
            Assert.Equal(ProposalStatus.Completed, QueueRules.Find(runtime.Read(), id).Status);
        }
        await Assert.ThrowsAsync<QueueException>(() => runner.ExecuteReviewedAsync(id, review, default));
        Assert.Equal(enabled, QueueRules.Find(runtime.Read(), id).Claim is not null);
        Assert.Equal(enabled ? 3 : 0, writes);
    }

    [Fact]
    public async Task ReviewedExecutionRejectsStaleScopeAndRechecksAccessBeforeClaim()
    {
        var (id, gateway) = await PrepareGatewayAsync();
        runtime.Write(Guid.NewGuid(), "fixture", "Ready", state =>
        {
            QueueRules.Find(state, id).Status = ProposalStatus.Ready;
            return true;
        });
        var state = runtime.Read();
        var proposal = QueueRules.Find(state,id);
        var runner = new ExecutionCoordinator(runtime,gateway,TimeProvider.System);
        var checks = 0;
        var review = new ExecutionCoordinator.ReviewedExecution(Guid.NewGuid(),owner.Id,proposal.Revision,
            QueueRules.AdministratorSnapshot(state,proposal), _ => { if (++checks > 1) throw new QueueException("NotFound"); });
        await Assert.ThrowsAsync<QueueException>(() => runner.ExecuteReviewedAsync(id,review with { Snapshot="stale" },default));
        Assert.Equal(0,checks);
        var denial = await Assert.ThrowsAsync<QueueException>(() => runner.ExecuteReviewedAsync(id,review,default));
        Assert.Equal("NotFound",denial.Code);
        Assert.Equal(2,checks);
        Assert.Null(QueueRules.Find(runtime.Read(), id).Claim);
        Assert.Equal(0,writes);
    }

    [Fact]
    public async Task IncompatibleApiCannotClaimOrDispatch()
    {
        var (id, gateway) = await PrepareGatewayAsync();
        apiVersion = "v4";
        Assert.NotNull((await resolver.ResolveAsync(owner.Id, movie.Id, default)).ArrTarget);
        var error = await Assert.ThrowsAsync<QueueException>(() => new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default));
        Assert.Equal("ArrEffectContractUnreviewed", error.Code);
        var current = QueueRules.Find(runtime.Read(), id);
        Assert.Null(current.Claim); Assert.Null(current.ArrExecution); Assert.Equal(0, writes);
    }

    [Fact]
    public async Task ApiChangeAfterClaimCannotDispatchAnEffect()
    {
        var (id, gateway) = await PrepareGatewayAsync();
        onRead = () =>
        {
            if (QueueRules.Find(runtime.Read(), id).Claim is not null) apiVersion = "v4";
        };
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        var current = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(ProposalStatus.Cancelled, current.Status);
        Assert.Equal("DispatchStopped", current.Reason);
        Assert.NotNull(current.Claim);
        Assert.Null(current.ArrExecution);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompatibleBuildChangePreservesVerifiedRemovalScope(bool seriesSeason)
    {
        var (id, gateway) = await PrepareGatewayAsync(nativeItem: seriesSeason ? season.Id : movie.Id);
        effectVersion = "99.0.0.0";
        apiVersion = "v3";
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        Assert.Equal(ProposalStatus.Completed, QueueRules.Find(runtime.Read(), id).Status);
        Assert.Equal(seriesSeason ? 2 : 3, writes);
    }

    private static WorkflowGraph RemovalGraph(bool allow = true) => new(1,
        [new("signal", WorkflowNodeKind.Boolean) { Value = allow }, new("remove", WorkflowNodeKind.Remove)],
        [new("signal", "out", "remove", "in")]);
    private void BindHandler(Guid id, WorkflowGraph graph) => runtime.Write(Guid.NewGuid(), "fixture", "HandlerBound", state =>
    {
        var rule = new ManualRule("test", "Fixture rule", true, EntryPointKind.Default, 0, ProposalAuthority.AnyAccessibleItem, graph);
        state.RuleWorkflows = state.RuleWorkflows! with { Manual = [rule] };
        var proposal = QueueRules.Find(state, id);
        var now = DateTimeOffset.UtcNow;
        var binding = RuleWorkflows.BindingId(RequestContributionKind.Manual, rule.Id);
        var origin = new RequestContribution("manual-" + owner.Id.ToString("N"), RequestContributionKind.Manual, owner.Id, binding, now)
            { EntryPointId = rule.Id };
        RequestWorkflowRules.Bind(state, proposal, binding, rule.Id, now, origin);
        RequestContributions.Add(state, proposal, origin);
        return true;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualHandlerRemovalDoesNotDependOnTheAutomaticRuleStore(bool damagedRules)
    {
        var (id, gateway) = await PrepareGatewayAsync();
        runtime.Write(Guid.NewGuid(), "fixture", "LegacyDelay", state =>
        {
            state.Policy.RequireAdministratorApproval = true; state.Policy.DelayHours = 999;
            var p = QueueRules.Find(state, id); p.EligibleSince = null; p.NotBefore = null;
            return true;
        });
        BindHandler(id, RemovalGraph());
        var ruleFile = Path.Combine(paths.DataPath, "automatic-deletion-requests", "rules.json");
        const string invalidRules = "{ invalid fixture";
        if (damagedRules)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ruleFile)!);
            File.WriteAllText(ruleFile, invalidRules);
        }
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        var completed = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(ProposalStatus.Completed, completed.Status); Assert.Equal(3, writes);
        Assert.NotNull(completed.Claim!.Workflow); Assert.Null(completed.AdministratorApproval);
        Assert.Null(completed.EligibleSince); Assert.Null(completed.NotBefore);
        if (damagedRules) Assert.Equal(invalidRules, File.ReadAllText(ruleFile));
    }

    [Fact]
    public async Task ManualContributionCanGovernWithoutRequiringAnUnselectedAutomaticRule()
    {
        var (id, gateway) = await PrepareGatewayAsync();
        BindHandler(id, RemovalGraph());
        runtime.Write(Guid.NewGuid(), "fixture", "Origins", state =>
        {
            var p = QueueRules.Find(state, id);
            p.RequiresAutomaticRuleValidation = true; p.AutomaticRuleId = "missing-rule";
            state.RuleWorkflows = state.RuleWorkflows! with { Automatic = [new("missing-rule", true, 0, RemovalGraph())] };
            var binding = RuleWorkflows.BindingId(RequestContributionKind.Automatic, "missing-rule");
            RequestContributions.Add(state, p, new("automatic-missing-rule", RequestContributionKind.Automatic, owner.Id, binding, DateTimeOffset.UtcNow) { RuleId = "missing-rule" });
            return true;
        });
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        Assert.Equal(ProposalStatus.Completed, QueueRules.Find(runtime.Read(), id).Status); Assert.Equal(3, writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LosingNativeRoleStopsTheAdministratorRouteWithoutFallingBack(bool afterClaim)
    {
        var (id, gateway) = await PrepareGatewayAsync();
        BindHandler(id, RemovalGraph());
        runtime.Write(Guid.NewGuid(), "fixture", "ManualRoutes", state =>
        {
            var rule = state.RuleWorkflows!.Manual.Single();
            state.RuleWorkflows = state.RuleWorkflows with { Manual = [
                rule with { Id = "administrator", Kind = EntryPointKind.Property, Priority = 1, Property = "administrator" },
                rule with { Id = "fallback" }
            ] };
            RequestContributions.Add(state, QueueRules.Find(state, id), new("manual-" + owner.Id.ToString("N"),
                RequestContributionKind.Manual, owner.Id, RuleWorkflows.BindingId(RequestContributionKind.Manual, "administrator"), DateTimeOffset.UtcNow) { EntryPointId = "administrator" });
            return true;
        });
        var coordinator = new ExecutionCoordinator(runtime, gateway, TimeProvider.System);
        if (afterClaim)
        {
            afterUnmonitor = () => ownerAdministrator = false;
            await coordinator.ExecuteAsync(id, default);
            var request = QueueRules.Find(runtime.Read(), id);
            Assert.Equal(ProposalStatus.Blocked, request.Status);
            Assert.Equal("RemovalIncomplete", request.Reason);
            Assert.Single(request.ArrExecution!.Effects);
            Assert.Equal(1, writes);
        }
        else
        {
            ownerAdministrator = false;
            await Assert.ThrowsAsync<QueueException>(() => coordinator.ExecuteAsync(id, default));
            Assert.Null(QueueRules.Find(runtime.Read(), id).Claim);
            Assert.Equal(0, writes);
        }
        Assert.True(hasFile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoredRemoveCannotAuthorizeChangedOrDisabledHandler(bool disabled)
    {
        var (id, gateway) = await PrepareGatewayAsync();
        BindHandler(id, RemovalGraph());
        runtime.Write(Guid.NewGuid(), "fixture", "HandlerChanged", state =>
        {
            state.RuleWorkflows!.Manual[0] = state.RuleWorkflows.Manual[0] with { Name = "Edited", Enabled = !disabled, Graph = RemovalGraph(false) };
            QueueRules.Find(state, id).Workflow!.Outcome = WorkflowOutcome.Remove;
            return true;
        });
        await Assert.ThrowsAsync<QueueException>(() => new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default));
        Assert.Equal(0, writes); Assert.Null(QueueRules.Find(runtime.Read(), id).Claim);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClaimedHandlerAllowsProvenCosmeticEquivalenceButStopsSemanticEdits(bool cosmetic)
    {
        var (id, gateway) = await PrepareGatewayAsync();
        BindHandler(id, RemovalGraph());
        afterUnmonitor = () => runtime.Write(Guid.NewGuid(), "fixture", "HandlerChanged", state =>
        {
            var graph = RemovalGraph(cosmetic);
            graph = graph with { Nodes = graph.Nodes.Reverse().Select(n => n with { Name = "Renamed", X = 99 }).ToArray() };
            var rules = state.RuleWorkflows!;
            state.RuleWorkflows = rules with { Revision = rules.Revision + 1,
                Manual = [rules.Manual[0] with { Name = "Renamed rule", Graph = graph }] };
            return true;
        });
        var runner = new ExecutionCoordinator(runtime, gateway, TimeProvider.System);
        await runner.ExecuteAsync(id, default);
        var p = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(cosmetic ? ProposalStatus.Completed : ProposalStatus.Blocked, p.Status);
        Assert.Equal(cosmetic ? 3 : 1, writes);
        Assert.NotNull(p.Claim!.Workflow);
        if (!cosmetic)
        {
            Assert.Single(p.ArrExecution!.Effects);
            await Assert.ThrowsAsync<QueueException>(() => runner.ReconcileAsync(id, default));
            await Assert.ThrowsAsync<QueueException>(() => runner.ExecuteAsync(id, default));
            Assert.Equal(1, writes);
        }
    }

    private TargetResolver Intake() => new(library, users, runtime, null!, new NeverSeerr(), resolver);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitRemoteMappingsSupportExactIntakeAndRemainingNativeChecks(bool seasonOnly)
    {
        movie.Path = "/native-movies/fixture/fixture.mkv";
        series.Path = "/native-tv/fixture"; episode.Path = "/native-tv/fixture/S01/fixture.mkv";
        runtime.Write(Guid.NewGuid(), "fixture", "RemoteMappings", state =>
        {
            state.Arr.Radarr.PathMappings = [new("/movies", "/native-movies")];
            state.Arr.Sonarr.PathMappings = [new("/series", "/native-tv")];
            return true;
        });
        var (id, gateway) = await PrepareGatewayAsync(nativeItem: seasonOnly ? season.Id : movie.Id);
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        var p = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(ProposalStatus.Completed, p.Status);
        Assert.Equal(seasonOnly ? "/series/fixture" : "/movies/fixture", p.Target.ArrTarget!.Path);
        Assert.Equal(seasonOnly ? 2 : 3, writes);
    }

    [Fact]
    public async Task MismatchedRemotePathsNeedExplicitMappingAndSizeEvidenceRemainsMandatory()
    {
        movie.Path = "/native-movies/fixture/fixture.mkv";
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, movie.Id, default));
        runtime.Write(Guid.NewGuid(), "fixture", "RemoteMappings", state =>
        {
            state.Arr.Radarr.PathMappings = [new("/movies", "/native-movies")]; return true;
        });
        alternate = true;
        await Assert.ThrowsAsync<QueueException>(() => resolver.ResolveAsync(owner.Id, movie.Id, default));
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task MappingChangeAfterClaimCannotSilentlyRetargetRemainingEffects()
    {
        var (id, gateway) = await PrepareGatewayAsync();
        afterUnmonitor = () => runtime.Write(Guid.NewGuid(), "fixture", "RemoteMappings", state =>
        {
            state.Arr.Radarr.PathMappings = [new("/other", "/movies")]; return true;
        });
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        Assert.Equal(ProposalStatus.Blocked, QueueRules.Find(runtime.Read(), id).Status);
        Assert.Equal(1, writes); Assert.True(hasFile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedEndpointDuringIntakeIsReadBeforeReturningATarget(bool differentRecord)
    {
        replacementHasDifferentRecord = differentRecord;
        onRead = () =>
        {
            onRead = null;
            ReplaceRadarrConnection();
        };
        Assert.Equal(differentRecord ? 70 : 7, (await resolver.ResolveAsync(owner.Id, movie.Id, default)).ArrTarget!.ServiceId);
        Assert.Contains((HttpMethod.Get, "radarr-replacement.fixture.invalid"), providerCalls);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CurrentEndpointMustProveTheSameTargetBeforeAnyRemainingEffect(bool differentRecord, bool duringRead)
    {
        var (id, gateway) = await PrepareGatewayAsync();
        BindHandler(id, RemovalGraph());
        replacementHasDifferentRecord = differentRecord;
        if (duringRead)
        {
            afterUnmonitor = () => onRead = () =>
            {
                var current = QueueRules.Find(runtime.Read(), id);
                if (current.ArrExecution!.Effects.Single().Status != ArrEffectStatus.Confirmed) return;
                onRead = null;
                ReplaceRadarrConnection();
            };
        }
        else afterUnmonitor = ReplaceRadarrConnection;

        var coordinator = new ExecutionCoordinator(runtime, gateway, TimeProvider.System);
        await coordinator.ExecuteAsync(id, default);
        var request = QueueRules.Find(runtime.Read(), id);
        Assert.Contains((HttpMethod.Get, "radarr-replacement.fixture.invalid"), providerCalls);
        Assert.Equal((HttpMethod.Put, "radarr.fixture.invalid"), providerCalls.First(call => call.Method != HttpMethod.Get));
        if (differentRecord)
        {
            Assert.Equal(ProposalStatus.Blocked, request.Status);
            Assert.Equal(ArrEffectStatus.Confirmed, Assert.Single(request.ArrExecution!.Effects).Status);
            Assert.True(hasFile);
            Assert.Equal(1, writes);
            await Assert.ThrowsAsync<QueueException>(() => coordinator.ExecuteAsync(id, default));
        }
        else
        {
            Assert.Equal(ProposalStatus.Completed, request.Status);
            Assert.Equal(3, writes);
            Assert.Equal(2, providerCalls.Count(call => call == (HttpMethod.Delete, "radarr-replacement.fixture.invalid")));
        }
    }

    private void ReplaceRadarrConnection() => runtime.Write(Guid.NewGuid(), "fixture", "ArrConnectionChanged", state =>
    {
        var connection = state.Arr.Radarr;
        state.Arr.Radarr = ArrRemovalRules.Change(connection,
            new(connection.Revision, "https://radarr-replacement.fixture.invalid", "replacement-key", connection.EffectsEnabled));
        return true;
    });

    [Fact]
    public async Task NativePlaybackStartingBetweenEffectsStopsDispatchWithoutACollectorEvent()
    {
        var (id, gateway) = await PrepareGatewayAsync(nativeItem: season.Id);
        BindHandler(id, RemovalGraph());
        afterUnmonitor = () => nativeSessions = [new SessionInfo(null!, NullLogger.Instance)
        {
            UserId = owner.Id, NowPlayingItem = new BaseItemDto { Id = episode.Id, Type = Jellyfin.Data.Enums.BaseItemKind.Episode }
        }];
        var coordinator = new ExecutionCoordinator(runtime, gateway, TimeProvider.System);
        await coordinator.ExecuteAsync(id, default);
        var request = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(ProposalStatus.Blocked, request.Status);
        Assert.Equal(ArrEffectKind.Unmonitor, Assert.Single(request.ArrExecution!.Effects).Kind);
        Assert.True(hasFile);
        Assert.Equal(1, writes);
        nativeSessions = [];
        await Assert.ThrowsAsync<QueueException>(() => coordinator.ExecuteAsync(id, default));
        Assert.Equal(1, writes);
    }

    [Fact]
    public async Task KnownOverlappingPlaybackResetsAHandlerDelayEvenWhenHistoryIsUnavailable()
    {
        var target = await resolver.ResolveAsync(owner.Id, movie.Id, default);
        var now = DateTimeOffset.UtcNow;
        var state = runtime.Read();
        var proposal = new Proposal { Id = Guid.NewGuid(), OwnerId = owner.Id, Target = target };
        var graph = new WorkflowGraph(1,
            [new("playback", WorkflowNodeKind.Fact) { Field = "activity.playbackClear", FactType = WorkflowValueKind.Boolean },
             new("delay", WorkflowNodeKind.Delay) { DelaySeconds = 10 }],
            [new("playback", "value", "delay", "in")]);
        QueueRules.RecordActivity(state, owner.Id, target.ActivityKey, "first", false, now.AddSeconds(-2));
        QueueRules.RecordActivity(state, owner.Id, target.ActivityKey, "second", false, now.AddSeconds(-1));
        QueueRules.RecordActivity(state, owner.Id, target.ActivityKey, "first", true, now);
        var playback = new RequestWorkflowService(new(users), Intake(), TimeProvider.System);
        var workflow = new WorkflowRuntimeState
        {
            ExecutionFingerprint = WorkflowGraphRules.ExecutionFingerprint(graph),
            DelayStarts = new() { ["delay"] = now.AddMinutes(-1) }
        };
        var context = playback.Context(state, proposal, graph: graph);
        Assert.Equal(false, context.Facts["activity.playbackClear"].Boolean);
        Assert.Empty(WorkflowEvaluator.Evaluate(graph, workflow, context).State.DelayStarts);
        QueueRules.RecordActivity(state, owner.Id, target.ActivityKey, "second", true, now);
        Assert.False(playback.Context(state, proposal, graph: graph).Facts.ContainsKey("activity.playbackClear"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewNativeIntakePinsDirectTargetWithoutSeerrAndIgnoresBrowserEdition(bool is4K)
    {
        var metadata = new Dictionary<string, object?>();
        var target = await Intake().ResolveForIntakeAsync(new(owner.Id, true), new(movie.Id, null, is4K), default, metadata);
        Assert.NotNull(target.ArrTarget); Assert.False(target.OwnRequestVerified);
        Assert.False(target.Is4K); Assert.False(metadata.ContainsKey("seerr.ownRequest"));
        Assert.False(metadata.ContainsKey("seerr.requesters")); Assert.Equal(0, writes);
    }

    [Fact]
    public async Task NewSeasonIntakeDoesNotBroadenToSeriesAndDoesNotFallbackOnMappingFailure()
    {
        var intake = Intake();
        Assert.Equal(season.Id, intake.ContextItem(owner.Id, season.Id));
        var selected = await intake.ResolveForIntakeAsync(new(owner.Id, true), new(season.Id, null, false), default);
        Assert.Equal(ArrScope.Season, selected.ArrTarget!.Scope);
        alternate = true;
        await Assert.ThrowsAsync<QueueException>(() => intake.ResolveForIntakeAsync(new(owner.Id, true), new(movie.Id, null, false), default));
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task TelevisionChoicesFromAnEpisodeIncludeOnlyNativeVisibleSeasonsWithoutProviderCalls()
    {
        runtime.Write(Guid.NewGuid(), "fixture", "OwnRequests", state =>
        {
            state.Policy.Accounts[owner.Id] = ProposalAuthority.OwnRequests;
            return true;
        });
        var controller = new QueueController(runtime, new LiveIdentity(users), Intake(), users, null!, TimeProvider.System, null!)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext
            {
                User = new(new ClaimsIdentity([new("Jellyfin-IsApiKey", "false"), new("Jellyfin-UserId", owner.Id.ToString())], "fixture"))
            } }
        };
        var context = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(await controller.ItemRemoval(episode.Id)).Value);
        Assert.True(context.GetProperty("ChooseScope").GetBoolean());
        var choices = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(controller.ItemRemovalChoices(episode.Id)).Value);
        Assert.Equal(series.Name, choices.GetProperty("Title").GetString());
        Assert.Equal([season.Id, series.Id], choices.GetProperty("Choices").EnumerateArray().Select(choice => choice.GetProperty("ItemId").GetGuid()));
        Assert.Empty(providerCalls);
        inaccessibleEpisode = true;
        Assert.Throws<QueueException>(() => controller.ItemRemovalChoices(episode.Id));
    }

    [Fact]
    public async Task OptionalSeerrFailureDoesNotBecomeOwnershipEvidenceOrBlockNativeIntake()
    {
        runtime.Write(Guid.NewGuid(), "fixture", "Connection", state =>
        {
            state.Seerr = new() { BaseUrl = "https://fixture.invalid", ApiKey = "fixture-key", JellyfinServerId = "fixture" }; return true;
        });
        var metadata = new Dictionary<string, object?>();
        var target = await Intake().ResolveForIntakeAsync(new(owner.Id, true), new(movie.Id, null, false), default, metadata);
        Assert.NotNull(target.ArrTarget); Assert.False(target.OwnRequestVerified);
        Assert.False(metadata.ContainsKey("seerr.requesterId")); Assert.Equal(0, writes);
    }

    [Fact]
    public async Task HostGatewayRunsCompleteClaimedMoviePipelineWithoutSeerrOptInOrRequests()
    {
        var (id, gateway) = await PrepareGatewayAsync();
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        var proposal = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(ProposalStatus.Completed, proposal.Status); Assert.Equal(3, writes);
        Assert.True(ArrExecutionRules.Complete(proposal)); Assert.Equal("ArrRecordRemovedAfterFiles", proposal.CleanupOutcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostGatewaySonarrScopeControlsWhetherSeriesRecordSurvives(bool seasonOnly)
    {
        var (id, gateway) = await PrepareGatewayAsync(nativeItem: seasonOnly ? season.Id : series.Id);
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        var proposal = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(ProposalStatus.Completed, proposal.Status);
        Assert.True(ArrExecutionRules.Complete(proposal));
        Assert.Equal(seasonOnly ? 2 : 3, writes); Assert.Equal(seasonOnly, recordExists);
        Assert.Equal(seasonOnly, monitored); Assert.False(hasFile);
        Assert.Equal(seasonOnly ? "ArrSeasonFilesRemovedRecordRetained" : "ArrRecordRemovedAfterFiles", proposal.CleanupOutcome);
    }

    [Fact]
    public async Task HostGatewayRejectsMissingDirectOptInBeforeAnyMutation()
    {
        var (id, gateway) = await PrepareGatewayAsync(effects: false);
        await Assert.ThrowsAsync<QueueException>(() => new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default));
        Assert.Equal(0, writes); Assert.Null(QueueRules.Find(runtime.Read(), id).Claim);
    }

    [Fact]
    public async Task HostGatewayRechecksNativeRevocationBeforeEveryEffect()
    {
        var (id, gateway) = await PrepareGatewayAsync(); revokeAfterUnmonitor = true;
        await new ExecutionCoordinator(runtime, gateway, TimeProvider.System).ExecuteAsync(id, default);
        Assert.Equal(ProposalStatus.Blocked, QueueRules.Find(runtime.Read(), id).Status);
        Assert.Equal(1, writes); Assert.True(hasFile); Assert.True(recordExists);
    }

    [Fact]
    public async Task HostGatewayKeepsLostRecordRemovalUncertainWithoutRepeatingAnyMutation()
    {
        var (id, gateway) = await PrepareGatewayAsync(); loseFinalResponse = true;
        var coordinator = new ExecutionCoordinator(runtime, gateway, TimeProvider.System);
        await coordinator.ExecuteAsync(id, default);
        Assert.Equal(ProposalStatus.Uncertain, QueueRules.Find(runtime.Read(), id).Status);
        Assert.False(recordExists);
        Assert.Equal("OutcomeUnverified", (await Assert.ThrowsAsync<QueueException>(() => coordinator.ReconcileAsync(id, default))).Code);
        var pending = QueueRules.Find(runtime.Read(), id);
        Assert.Equal(ProposalStatus.Uncertain, pending.Status);
        Assert.Null(pending.FilesDeletedAt);
        Assert.Equal(ArrEffectStatus.Claimed, pending.ArrExecution!.Effects.Last().Status);
        Assert.Equal(3, writes);
    }

    public void Dispose() { runtime.Dispose(); Directory.Delete(directory, true); }
}
