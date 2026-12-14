using System.Reflection;
using System.Text.Json;
using AccountHub.Api;
using DeletionQueue.Core;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.AutomaticDeletionRequests;
using Jellyfin.Plugin.DeletionQueue;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutomaticDeletionRequests.Tests;

public sealed class ConsolidatedRuntimeTests
{
    [Fact]
    public void ConsolidatedDashboardDescriptorsResolveEveryEmbeddedAssetWithoutTheRetiredAssembly()
    {
        var plugin = new Jellyfin.Plugin.DeletionQueue.Plugin();
        var pages = plugin.GetPages().ToArray();
        Assert.Equal(pages.Length, pages.Select(p => p.Name).Distinct().Count());
        var assembly = typeof(RuleRunner).Assembly;
        foreach (var page in pages)
        {
            using var stream = assembly.GetManifestResourceStream(page.EmbeddedResourcePath);
            Assert.NotNull(stream);
            Assert.True(stream.Length > 0, page.Name);
        }
        Assert.Equal("DeletionQueueAdmin", Assert.Single(pages, p => p.EnableInMainMenu).Name);
        Assert.DoesNotContain(pages, p => p.Name == "SuiteDiagnostics");
        var dashboard = Assert.Single(pages, p => p.Name == "DeletionQueueAdmin");
        Assert.Equal("Deletion Requests", dashboard.DisplayName);
        foreach (var page in pages.Where(p => p.EmbeddedResourcePath.EndsWith(".html")))
        {
            using var html = new StreamReader(assembly.GetManifestResourceStream(page.EmbeddedResourcePath)!);
            var names = System.Text.RegularExpressions.Regex.Matches(html.ReadToEnd(), "configurationpage\\?name=([^\"]+)");
            foreach (System.Text.RegularExpressions.Match match in names)
                Assert.Contains(pages, p => p.Name == match.Groups[1].Value);
        }
        Assert.DoesNotContain(assembly.GetTypes(), t => t.Name == "RuleMaintenanceTask");
    }

    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class
    { var value = DispatchProxy.Create<T, LiveRuleTests.Proxy>(); ((LiveRuleTests.Proxy)(object)value).Call = call; return value; }

    private static void Commit(QueueState history, AutomaticRemovalSubmission request, Guid id) =>
        history.Proposals.Add(new() { Id = id, AutomaticRuleId = request.RuleId, Target =
            new("fixture", "movie:1", "fixture", request.ItemId, "Fixture", MediaKind.Movie, 0, false, true, false, true) });

    private sealed class RuleFixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "consolidated-rule-proof-" + Guid.NewGuid().ToString("N"));
        private readonly ServiceProvider provider;
        public readonly User Actor = new("fixture", "auth", "reset") { Id = Guid.NewGuid() };
        public readonly Movie Item = new() { Id = Guid.NewGuid(), Name = "Synthetic film", ProductionYear = 1990 };
        public readonly Guid Scope = Guid.NewGuid();
        public bool Administrator = true;
        public readonly RuleStore Store;
        public readonly RuleRunner Runner;
        public Func<Task<string>> ReadMetadata = () => throw new InvalidOperationException("Synthetic metadata failure");
        public string SubmissionResponse = "{}";
        public int Submissions;
        public bool LoseResponseAfterCommit;
        public SessionInfo[] Playing = [];
        private readonly QueueState history = new();

        public RuleFixture(string match)
        {
            Store = new(Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException()));
            var services = new ServiceCollection();
            services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(DeletionRequestsClient.ServiceKey, (_, _) => (json, _) => {
                var request = JsonSerializer.Deserialize<AutomaticRemovalSubmission>(json, Contract.Json)!;
                if (!request.PreviewOnly)
                {
                    Assert.Equal(1, request.ConfigurationRevision); Submissions++;
                    using var response = JsonDocument.Parse(SubmissionResponse);
                    if (response.RootElement.TryGetProperty("proposalId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var proposal))
                    {
                        Commit(history, request, proposal);
                        if (LoseResponseAfterCommit) throw new InvalidOperationException("Synthetic reply loss after commit");
                    }
                    return Task.FromResult(SubmissionResponse);
                }
                return ReadMetadata();
            });
            provider = services.BuildServiceProvider();
            var users = Fake<IUserManager>((m, _) => m.Name switch {
                "GetUserById" => Actor,
                "GetUsers" => new[] { Actor },
                "GetUserDto" => new UserDto { Id = Actor.Id, Policy = new UserPolicy { IsAdministrator = Administrator } },
                _ => throw new NotSupportedException(m.Name)
            });
            var library = Fake<ILibraryManager>((m, _) => {
                if (m.Name == "GetItemList") return new BaseItem[] { Item };
                if (m.Name == "GetItemById") return Item;
                if (m.Name != "GetVirtualFolders") throw new NotSupportedException(m.Name);
                var folders = new List<VirtualFolderInfo> { new() { ItemId = Scope.ToString() } };
                return m.ReturnType.IsArray ? folders.ToArray() : folders;
            });
            var rule = new Rule("r", "Synthetic rule", true, match,
                [new("year", "less", JsonSerializer.SerializeToElement(2000)), new("seerr.ownRequest", "not-equals", JsonSerializer.SerializeToElement(false))]);
            Store.Write(s => { s.Configuration = new(1, true, Actor.Id, Scope, 24, [rule]); return true; });
            var sessions = Fake<ISessionManager>((m, _) => m.Name == "get_Sessions" ? Playing : throw new NotSupportedException(m.Name));
            var data = Fake<IUserDataManager>((m, _) => m.Name == "GetUserData"
                ? new UserItemData { Key = "fixture", Played = true, LastPlayedDate = DateTime.UtcNow.AddDays(-20) }
                : throw new NotSupportedException(m.Name));
            Runner = new(Store, library, users, new(provider), native: new(library, users, data, livePlayback: new(sessions)),
                submissionHistory: new(() => history));
        }

        public async Task<bool> ValidateAsync()
        {
            using var result = JsonDocument.Parse(await Runner.ValidateAsync(Contract.Serialize(new AutomaticRuleCheck(Actor.Id, Item.Id, "r")), default));
            return result.RootElement.GetProperty("matches").GetBoolean();
        }

        public void Dispose() { provider.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("any", 1990, true)]
    [InlineData("any", 2026, false)]
    [InlineData("all", 1990, false)]
    public async Task FailedOptionalMetadataRemainsUnknownConsistentlyAcrossTestPreviewAndLiveRevalidation(string match, int year, bool expected)
    {
        using var fixture = new RuleFixture(match); fixture.Item.ProductionYear = year;
        var rule = fixture.Store.Read(s => s.Configuration.Rules.Single());
        var test = JsonSerializer.SerializeToElement(await fixture.Runner.TestAsync(rule, fixture.Item.Id, fixture.Scope, default));
        Assert.Equal(expected, test.GetProperty("matches").GetBoolean());
        Assert.Equal(JsonValueKind.Null, test.GetProperty("conditions")[1].GetProperty("result").ValueKind);
        var preview = JsonSerializer.SerializeToElement(await fixture.Runner.RunAsync(true, default));
        Assert.Equal(expected ? 1 : 0, preview.GetProperty("matched").GetInt32());
        Assert.Equal(expected, await fixture.ValidateAsync());
        Assert.Empty(fixture.Store.Read(s => s.Submitted));
    }

    [Fact]
    public async Task LiveRevalidationRechecksNativeAdministratorAfterAwaitedEvidence()
    {
        using var fixture = new RuleFixture("any");
        fixture.ReadMetadata = () => { fixture.Administrator = false; return Task.FromResult("{}"); };
        Assert.False(await fixture.ValidateAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PresentationRecheckWithdrawsArtworkAndCollectionOnARewatch(bool proposesRemoval)
    {
        using var fixture = new RuleFixture("any");
        var threshold = new Condition("jellyfin.lastPlayedAt", "older-days", JsonSerializer.SerializeToElement(14));
        var trigger = proposesRemoval ? "always" : "old";
        var circuit = new RuleCircuit(3,
        [
            new("media", "metadata", 0, 0, []) { Source = MetadataCatalog.Find(threshold.Field)!.Source },
            new("old", "condition", 0, 0, ["media"]) { Condition = threshold },
            new("always", "value", 0, 0, []) { ValueType = "boolean", Value = JsonSerializer.SerializeToElement(true) },
            new("remove", "delete", 0, 0, [proposesRemoval ? "old" : ""]),
            new("overlay", "artwork", 0, 0, [trigger]) { PresetId = "leaving", ArtworkInputs = [], ArtworkFields = [] },
            new("collection", "add-collection", 0, 0, [trigger]) { PresetId = "leaving-collection" }
        ]);
        fixture.Store.Write(state =>
        {
            state.Configuration = state.Configuration with { Rules = [state.Configuration.Rules[0] with { Circuit = circuit }] };
            return true;
        });
        var settings = new MediaPresentationSettings
        {
            ArtworkPresets = [new("leaving", "Leaving soon", new(), new(), [])],
            CollectionPresets = [new("leaving-collection", "Leaving soon", Guid.NewGuid())]
        };
        var intent = new RulePresentationIntent("r", fixture.Item.Id, fixture.Actor.Id, fixture.Scope, 1, 0, []);
        var actions = await fixture.Runner.RecheckPresentationAsync(intent, settings, default);
        Assert.Equal(new[] { "leaving", "leaving-collection" }, actions!.Select(action => action.PresetId));

        fixture.Playing = [new SessionInfo(null!, NullLogger.Instance)
        {
            UserId = fixture.Actor.Id,
            LastPlaybackCheckIn = DateTime.UtcNow,
            FullNowPlayingItem = fixture.Item,
            NowPlayingItem = new BaseItemDto { Id = fixture.Item.Id }
        }];
        Assert.Empty((await fixture.Runner.RecheckPresentationAsync(intent, settings, default))!);
        var rule = fixture.Store.Read(state => state.Configuration.Rules[0]);
        var preview = JsonSerializer.SerializeToElement(await fixture.Runner.TestAsync(rule, fixture.Item.Id, fixture.Scope, default));
        Assert.Equal(0, preview.GetProperty("presentationActions").GetArrayLength());
        if (proposesRemoval) Assert.False(await fixture.ValidateAsync());
        Assert.Equal(0, fixture.Submissions);

        fixture.Playing = [];
        Assert.Equal(2, (await fixture.Runner.RecheckPresentationAsync(intent, settings, default))!.Length);
        Assert.Equal(proposesRemoval, await fixture.ValidateAsync());

        fixture.Administrator = false;
        Assert.Null(await fixture.Runner.RecheckPresentationAsync(intent, settings, default));
    }

    [Fact]
    public async Task PendingSubmissionReviewIsNotARequestReceiptAndCanBeReevaluatedWithoutClaimingASubmission()
    {
        using var fixture = new RuleFixture("any"); fixture.ReadMetadata = () => Task.FromResult("{}");
        fixture.SubmissionResponse = Contract.Serialize(new { proposalId = (Guid?)null, reviewId = Guid.NewGuid() });
        fixture.Store.Write(s => { s.Configuration = s.Configuration with { Rules = [s.Configuration.Rules[0] with { ReviewBeforeSubmission = true }] }; return true; });
        var preview = JsonSerializer.SerializeToElement(await fixture.Runner.RunAsync(true, default));
        Assert.Equal(0, fixture.Submissions); Assert.Equal(0, preview.GetProperty("awaitingReview").GetInt32());
        for (var i = 0; i < 2; i++) {
            var result = JsonSerializer.SerializeToElement(await fixture.Runner.RunAsync(false, default));
            Assert.Equal(0, result.GetProperty("submitted").GetInt32()); Assert.Equal(1, result.GetProperty("awaitingReview").GetInt32());
            Assert.Empty(fixture.Store.Read(s => s.Submitted));
        }
        Assert.Equal(2, fixture.Submissions);
        fixture.SubmissionResponse = Contract.Serialize(new { proposalId = Guid.NewGuid() });
        var submitted = JsonSerializer.SerializeToElement(await fixture.Runner.RunAsync(false, default));
        Assert.Equal(1, submitted.GetProperty("submitted").GetInt32()); Assert.Empty(fixture.Store.Read(s => s.Submitted));
        await fixture.Runner.RunAsync(false, default); Assert.Equal(3, fixture.Submissions);
    }

    [Fact]
    public async Task CommittedQueueRequestSuppressesReplayEvenIfAcknowledgmentWasLost()
    {
        using var fixture = new RuleFixture("any");
        fixture.ReadMetadata = () => Task.FromResult("{}");
        fixture.SubmissionResponse = Contract.Serialize(new { proposalId = Guid.NewGuid() });
        fixture.LoseResponseAfterCommit = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Runner.RunAsync(false, default));
        await fixture.Runner.RunAsync(false, default);
        Assert.Equal(1, fixture.Submissions);
        Assert.Empty(fixture.Store.Read(s => s.Submitted));
    }

    [Fact]
    public async Task ImportedReceiptWithoutQueueHistoryStillSuppressesReplay()
    {
        using var fixture = new RuleFixture("any");
        fixture.ReadMetadata = () => Task.FromResult("{}");
        fixture.Store.Write(s => { s.Submitted["r"] = [fixture.Item.Id]; return true; });
        await fixture.Runner.RunAsync(false, default);
        Assert.Equal(0, fixture.Submissions);
        Assert.Equal(fixture.Item.Id, Assert.Single(fixture.Store.Read(s => s.Submitted["r"])));
    }

    [Fact]
    public async Task MissingSubmissionAcknowledgmentCannotFabricateADurableRequestReceipt()
    {
        using var fixture = new RuleFixture("any"); fixture.ReadMetadata = () => Task.FromResult("{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Runner.RunAsync(false, default));
        Assert.Empty(fixture.Store.Read(s => s.Submitted));
    }

    [Fact]
    public async Task ConcurrentRunsAreRejectedWithoutQueueingAnotherLibraryTraversal()
    {
        using var fixture = new RuleFixture("any");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.ReadMetadata = () => { entered.TrySetResult(); return release.Task; };
        var first = fixture.Runner.RunAsync(true, default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Runner.RunAsync(true, default).WaitAsync(TimeSpan.FromSeconds(5)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.ValidateAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { release.TrySetResult("{}"); await first; }
        Assert.True(await fixture.ValidateAsync());
    }

    [Fact]
    public async Task EntireLibraryPaginationUnionsOverlappingInputsAndDoesNotCapSubmissionAtTwenty()
    {
        var root = Path.Combine(Path.GetTempPath(), "consolidated-rules-" + Guid.NewGuid().ToString("N"));
        var actor = new User("fixture", "auth", "reset") { Id = Guid.NewGuid() }; var scope = Guid.NewGuid();
        var items = Enumerable.Range(0, 451).Select(i => (BaseItem)new Movie { Id = Guid.NewGuid(), Name = "Fixture " + i.ToString("D4"), ProductionYear = 1990 }).ToArray();
        var calls = new List<int>(); var submissions = new List<Guid>(); var membershipReads = 0;
        var history = new QueueState();
        var services = new ServiceCollection(); services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(DeletionRequestsClient.ServiceKey, (_, _) => (json, _) => {
            var body = JsonSerializer.Deserialize<AutomaticRemovalSubmission>(json, Contract.Json)!; Assert.False(body.PreviewOnly); Assert.Equal(1L, body.ConfigurationRevision); submissions.Add(body.ItemId);
            var id = Guid.NewGuid(); Commit(history, body, id); return Task.FromResult(Contract.Serialize(new { proposalId = id }));
        });
        using var provider = services.BuildServiceProvider();
        try
        {
            var store = new RuleStore(Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException()));
            var users = Fake<IUserManager>((m, _) => m.Name switch { "GetUserById" => actor, "GetUserDto" => new UserDto { Id = actor.Id, Policy = new UserPolicy { IsAdministrator = true } }, _ => throw new NotSupportedException() });
            var library = Fake<ILibraryManager>((m, a) => {
                if (m.Name == "GetVirtualFolders") { var folders = new List<VirtualFolderInfo> { new() { ItemId = scope.ToString() } }; return m.ReturnType.IsArray ? folders.ToArray() : folders; }
                if (m.Name != "GetItemList") throw new NotSupportedException(m.Name);
                var query = (InternalItemsQuery)a[0]!;
                if (query.ItemIds is { Length: > 0 }) { membershipReads++; return items.Where(i => query.ItemIds.Contains(i.Id)).ToArray(); }
                var offset = query.StartIndex ?? 0; calls.Add(offset);
                Assert.Equal(offset == 0 ? 200 : 201, query.Limit);
                return items.Skip(offset).Take(query.Limit!.Value).ToArray();
            });
            var rule = new Rule("old", "Older films", true, "all", [new("year", "less", JsonSerializer.SerializeToElement(2000))]);
            var route = new LibraryFilter("a", "Library A", scope, rule with { Id = "predicate" }, [rule.Id]);
            store.Write(s => { s.Configuration = new(1, true, actor.Id, Guid.Empty, 24, [rule]) { Filters = [route, route with { Id = "b" }] }; return true; });
            var runner = new RuleRunner(store, library, users, new(provider), submissionHistory: new(() => history));
            using var verification = JsonDocument.Parse(await runner.ValidateAsync(Contract.Serialize(new AutomaticRuleCheck(actor.Id, items[0].Id, rule.Id)), default));
            Assert.True(verification.RootElement.GetProperty("matches").GetBoolean());
            Assert.Equal(1, membershipReads);
            var preview = JsonSerializer.SerializeToElement(await runner.RunAsync(true, default));
            Assert.Equal(451, preview.GetProperty("matched").GetInt32()); Assert.Empty(submissions); Assert.Equal(new[] { 0, 199, 399 }, calls);
            calls.Clear(); var run = JsonSerializer.SerializeToElement(await runner.RunAsync(false, default, rule.Id));
            Assert.Equal(451, run.GetProperty("submitted").GetInt32()); Assert.Equal(451, submissions.Distinct().Count()); Assert.Equal(new[] { 0, 199, 399 }, calls);
            await runner.RunAsync(false, default); Assert.Equal(451, submissions.Count); // durable receipts survive another run
            Assert.Equal(typeof(Jellyfin.Plugin.DeletionQueue.Plugin).Assembly, typeof(RuleRunner).Assembly);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void CircuitUnknownCannotBecomeAffirmativeUnderNotButIndependentOrCanQualify()
    {
        var known = new Condition("year", "less", JsonSerializer.SerializeToElement(2000));
        var unknown = new Condition("rating", "less", JsonSerializer.SerializeToElement(3));
        var graph = new RuleCircuit(1, [new("start", "start", 0, 0, []), new("known", "condition", 0, 0, []) { Condition = known }, new("unknown", "condition", 0, 0, []) { Condition = unknown }, new("not", "not", 0, 0, ["unknown"]), new("or", "or", 0, 0, ["known", "not"]), new("out", "delete", 0, 0, ["or", "start"])]);
        CircuitRules.Validate(graph);
        var result = CircuitRules.Trace(graph, c => c.Field == "year" ? true : null);
        Assert.Null(result["not"]); Assert.True(result["out"]);
        Assert.Null(CircuitRules.Trace(graph, c => c.Field == "year" ? false : null)["out"]);
    }
}
