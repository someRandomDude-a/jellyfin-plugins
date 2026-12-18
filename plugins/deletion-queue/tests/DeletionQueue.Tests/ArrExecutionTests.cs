using DeletionQueue.Core;
using DeletionQueue.Infrastructure;

namespace DeletionQueue.Tests;

public sealed class ArrExecutionTests
{
    private static readonly ArrRemovalTarget Movie = new(ArrSource.Radarr, ArrScope.Movie, 7, 100, "/movies/fixture") { Files = [new(10, "fixture.mkv", 1234)] };
    private static readonly ArrRemovalTarget Season = new(ArrSource.Sonarr, ArrScope.Season, 7, 200, "/series/fixture")
        { SeasonNumber = 1, Files = [new(20, "S01/b.mkv", 1234), new(10, "S01/a.mkv", 1234)] };

    private sealed class Fixture : IDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "dq-arr-effects-" + Guid.NewGuid().ToString("N"));
        public AuthenticatedStore Store { get; private set; }
        public Guid Id { get; } = Guid.NewGuid();
        public Fixture(ArrRemovalTarget target)
        {
            Store = new(directory);
            Store.Write(Guid.NewGuid(), "fixture", "FixtureCreated", state =>
            {
                var native = new VerifiedTarget("native-fixture", "movie:100", "", Guid.NewGuid(), "Fixture", MediaKind.Movie, 0, false, true, false, true) { ArrTarget = target };
                native = native with { Fingerprint = MediaIdentity.Fingerprint(native) };
                state.Proposals.Add(new() { Id = Id, Target = native, Status = ProposalStatus.Claimed, Claim = new(Guid.NewGuid(), DateTimeOffset.UtcNow, native.Fingerprint, 1) });
                return true;
            });
        }
        public Proposal Read() => QueueRules.Find(Store.Read(), Id);
        public void Restart() { Store.Dispose(); Store = new(directory); }
        public void Uncertain() => Store.Write(Guid.NewGuid(), "fixture", "Interrupted", state => { QueueRules.Uncertain(state, Id); return true; });
        public void Dispose() { Store.Dispose(); Directory.Delete(directory, true); }
    }

    private sealed class Client(Fixture fixture) : IArrExecutionClient
    {
        public List<ArrEffect> Writes { get; } = [];
        public bool FailAfterMutation { get; set; }
        public Action? AfterMutation { get; init; }
        public bool Prove { get; set; } = true;
        public int Reads { get; private set; }
        public Task VerifyTargetAsync(ArrRemovalTarget target, CancellationToken ct) { Reads++; return Task.CompletedTask; }
        private async Task Mutate(ArrEffect effect, Func<ArrEffect, CancellationToken, Task> claim, CancellationToken ct)
        {
            await claim(effect, ct);
            // Check the actual encrypted journal, not a flag set by a mock callback.
            var durable = fixture.Read();
            ArrExecutionRules.Validate(durable);
            var last = durable.ArrExecution!.Effects.Last();
            Assert.Equal(effect.Kind, last.Kind); Assert.Equal(effect.FileId, last.FileId);
            Assert.Equal(ArrEffectStatus.Claimed, last.Status);
            Writes.Add(effect);
            AfterMutation?.Invoke();
            ct.ThrowIfCancellationRequested();
            if (FailAfterMutation) throw new HttpRequestException("Synthetic lost response");
        }
        public Task UnmonitorOnceAsync(ArrRemovalTarget target, Func<ArrEffect, CancellationToken, Task> claim, CancellationToken ct) => Mutate(new(ArrEffectKind.Unmonitor, target), claim, ct);
        public Task DeleteFileOnceAsync(ArrRemovalTarget target, int fileId, Func<ArrEffect, CancellationToken, Task> claim, CancellationToken ct) => Mutate(new(ArrEffectKind.DeleteFile, target, fileId), claim, ct);
        public Task DeleteRecordOnceAsync(ArrRemovalTarget target, bool deleteFiles, Func<ArrEffect, CancellationToken, Task> claim, CancellationToken ct)
        { Assert.False(deleteFiles); return Mutate(new(ArrEffectKind.DeleteRecord, target), claim, ct); }
        public Task<bool> IsUnmonitoredAsync(ArrRemovalTarget target, CancellationToken ct) { Reads++; return Task.FromResult(Prove); }
        public Task<bool> IsFileAbsentAsync(ArrRemovalTarget target, int fileId, CancellationToken ct) { Reads++; return Task.FromResult(Prove); }
        public Task<bool> IsRecordAbsentAsync(ArrRemovalTarget target, CancellationToken ct) { Reads++; return Task.FromResult(Prove); }
    }

    private static Task Authorized(Proposal proposal, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }

    [Fact]
    public async Task MovieEffectsAreOrderedDurableAndIndividuallyConfirmed()
    {
        using var f = new Fixture(Movie); var client = new Client(f); var authorizations = 0;
        var runner = new ArrExecutionCoordinator(f.Store, client, TimeProvider.System);
        await runner.ExecuteAsync(f.Id, (p, ct) => { authorizations++; return Authorized(p, ct); }, default);
        Assert.Equal([ArrEffectKind.Unmonitor, ArrEffectKind.DeleteFile, ArrEffectKind.DeleteRecord], client.Writes.Select(e => e.Kind));
        Assert.Equal(4, authorizations);
        Assert.True(ArrExecutionRules.Complete(f.Read()));
        f.Restart(); Assert.True(ArrExecutionRules.Complete(f.Read()));
        var writes = client.Writes.Count;
        await Assert.ThrowsAsync<QueueException>(() => new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, Authorized, default));
        Assert.Equal(writes, client.Writes.Count);
    }

    [Fact]
    public async Task SeasonDeletesOnlyItsSortedFilesAndNeverTheSeriesRecord()
    {
        using var f = new Fixture(Season); var client = new Client(f);
        await new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, Authorized, default);
        Assert.Equal([ArrEffectKind.Unmonitor, ArrEffectKind.DeleteFile, ArrEffectKind.DeleteFile], client.Writes.Select(e => e.Kind));
        Assert.Equal([10, 20], client.Writes.Skip(1).Select(e => e.FileId!.Value));
        Assert.True(ArrExecutionRules.Complete(f.Read()));
    }

    [Fact]
    public async Task LostResponseIsNeverReplayedAndReadOnlyReconciliationCannotInventLaterEffects()
    {
        using var f = new Fixture(Season); var client = new Client(f) { FailAfterMutation = true };
        await Assert.ThrowsAsync<HttpRequestException>(() => new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, Authorized, default));
        Assert.Single(f.Read().ArrExecution!.Effects);
        f.Uncertain(); f.Restart();
        var runner = new ArrExecutionCoordinator(f.Store, client, TimeProvider.System);
        Assert.False(await runner.ReconcileAsync(f.Id, default));
        Assert.Equal("RemovalIncomplete", f.Read().Reason);
        Assert.Equal(ProposalStatus.Blocked, f.Read().Status);
        Assert.Equal(ArrEffectStatus.Confirmed, Assert.Single(f.Read().ArrExecution!.Effects).Status);
        await Assert.ThrowsAsync<QueueException>(() => runner.ExecuteAsync(f.Id, Authorized, default));
        Assert.Single(client.Writes); Assert.Null(f.Read().FilesDeletedAt);
    }

    [Fact]
    public async Task SuccessfulHttpWithoutOutcomeProofDoesNotDispatchNextEffect()
    {
        using var f = new Fixture(Movie); var client = new Client(f) { Prove = false };
        Assert.Equal("ArrOutcomeUnverified", (await Assert.ThrowsAsync<QueueException>(() => new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, Authorized, default))).Code);
        Assert.Single(client.Writes);
        f.Uncertain();
        Assert.False(await new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ReconcileAsync(f.Id, default));
        Assert.Equal(ArrEffectStatus.Claimed, Assert.Single(f.Read().ArrExecution!.Effects).Status);
    }

    [Fact]
    public async Task AuthorizationRevocationBetweenEffectsStopsBeforeNextClaim()
    {
        using var f = new Fixture(Movie); var client = new Client(f); var calls = 0;
        await Assert.ThrowsAsync<QueueException>(() => new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, (p, ct) =>
        {
            if (++calls == 3) throw new QueueException("OwnerNotAuthorized");
            return Authorized(p, ct);
        }, default));
        Assert.Single(client.Writes); Assert.Single(f.Read().ArrExecution!.Effects);
    }

    [Fact]
    public async Task TransactionGuardStopsConfigurationRaceWithoutCreatingAnEffectClaim()
    {
        using var f = new Fixture(Movie); var client = new Client(f); var calls = 0;
        await Assert.ThrowsAsync<QueueException>(() =>
            new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, Authorized, default,
                (state, p) => { calls++; throw new QueueException("WorkflowAuthorityChanged"); }));
        Assert.Equal(1, calls); Assert.Empty(client.Writes);
        var current = f.Read();
        Assert.Equal(ProposalStatus.Cancelled, current.Status); Assert.NotNull(current.Claim); Assert.Null(current.ArrExecution);
        Assert.Equal("DispatchStopped", current.Reason);
    }

    [Theory]
    [InlineData(true, ProposalStatus.Uncertain, ArrEffectStatus.Claimed)]
    [InlineData(false, ProposalStatus.Blocked, ArrEffectStatus.Confirmed)]
    public async Task CancellationPreservesTheLastProvenEffectWithoutResending(bool beforeReply, ProposalStatus status, ArrEffectStatus effect)
    {
        using var f = new Fixture(Movie);
        using var cancelled = new CancellationTokenSource();
        var client = new Client(f) { AfterMutation = beforeReply ? cancelled.Cancel : null };
        var calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, (p, ct) =>
        {
            if (++calls == 3) cancelled.Cancel();
            return Authorized(p, ct);
        }, cancelled.Token));
        Assert.Single(client.Writes); Assert.Equal(status, f.Read().Status);
        f.Restart();
        var recovered = f.Read();
        Assert.Equal(status, recovered.Status);
        Assert.Equal(beforeReply ? "OutcomeUncertain" : "RemovalIncomplete", recovered.Reason);
        Assert.Equal(effect, Assert.Single(recovered.ArrExecution!.Effects).Status);
        await Assert.ThrowsAsync<QueueException>(() => new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, Authorized, default));
        Assert.Single(client.Writes);
    }

    private sealed class FailingClaimStore(IStateStore store) : IStateStore
    {
        public QueueState Read() => store.Read();
        public T Write<T>(Guid commandId, string actor, string kind, Func<QueueState, T> command) => kind == "ArrEffectClaimed"
            ? throw new IOException("Synthetic durable-claim failure") : store.Write(commandId, actor, kind, command);
    }

    [Fact]
    public async Task FailedDurableClaimCannotReachMutation()
    {
        using var f = new Fixture(Movie); var client = new Client(f);
        await Assert.ThrowsAsync<IOException>(() => new ArrExecutionCoordinator(new FailingClaimStore(f.Store), client, TimeProvider.System).ExecuteAsync(f.Id, Authorized, default));
        Assert.Empty(client.Writes); Assert.Null(f.Read().ArrExecution); Assert.Equal(ProposalStatus.Cancelled, f.Read().Status);
    }

    [Fact]
    public async Task RacingExecutorsCannotDispatchTheSameEffectTwice()
    {
        using var f = new Fixture(Movie); var client = new Client(f);
        var entered = 0; var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Proposal, CancellationToken, Task> Authorizer()
        {
            var first = true;
            return async (p, ct) =>
            {
                if (first)
                {
                    first = false;
                    if (Interlocked.Increment(ref entered) == 2) ready.SetResult();
                    await release.Task.WaitAsync(ct);
                }
                await Authorized(p, ct);
            };
        }
        async Task Attempt(Func<Proposal, CancellationToken, Task> authorize)
        {
            try { await new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ExecuteAsync(f.Id, authorize, default); }
            catch (QueueException) { }
        }
        var first = Attempt(Authorizer()); var second = Attempt(Authorizer());
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10)); release.SetResult();
        await Task.WhenAll(first, second);
        Assert.NotEmpty(client.Writes);
        Assert.All(client.Writes.GroupBy(e => (e.Kind, e.FileId)), effects => Assert.Single(effects));
        ArrExecutionRules.Validate(f.Read());
    }

    [Fact]
    public void JournalRejectsReorderedForeignAndFutureExecutionStateWithoutChangingOriginal()
    {
        using var f = new Fixture(Movie);
        var p = f.Read(); var claim = p.Claim!;
        var effect = ArrExecutionRules.Plan(Movie)[0];
        f.Store.Write(Guid.NewGuid(), "fixture", "Claim", state => ArrExecutionRules.Claim(QueueRules.Find(state, f.Id), claim.Id, effect, DateTimeOffset.UtcNow));
        foreach (var mutate in new Action<Proposal>[]
        {
            x => x.ArrExecution!.Version = 2,
            x => x.ArrExecution!.ExecutionClaimId = Guid.NewGuid(),
            x => x.ArrExecution!.Effects[0] = x.ArrExecution.Effects[0] with { Kind = ArrEffectKind.DeleteRecord },
            x => x.Target = x.Target with { ArrTarget = Movie with { Path = "/other" } }
        }) Assert.Throws<QueueException>(() => f.Store.Write(Guid.NewGuid(), "fixture", "Invalid", state => { mutate(QueueRules.Find(state, f.Id)); return true; }));
        f.Restart(); Assert.Equal(1, f.Read().ArrExecution!.Version);
        Assert.Equal(ArrEffectKind.Unmonitor, Assert.Single(f.Read().ArrExecution!.Effects).Kind);
    }

    [Fact]
    public void FileOrderIsNotIdentityButEditionPathSizeAndSeasonAre()
    {
        Assert.Equal(ArrRemovalRules.Fingerprint(Season), ArrRemovalRules.Fingerprint(Season with { Files = Season.Files.Reverse().ToArray() }));
        foreach (var changed in new[] { Season with { SeasonNumber = 2 }, Season with { Path = "/different" }, Season with { Files = [Season.Files[0] with { Size = 1 }] } })
            Assert.NotEqual(ArrRemovalRules.Fingerprint(Season), ArrRemovalRules.Fingerprint(changed));
    }

    private sealed class HttpFixture(Fixture fixture) : HttpMessageHandler
    {
        private bool monitored = true, hasFile = true, exists = true;
        public bool LoseFinalResponse { get; init; }
        public List<string> Mutations { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var movie = System.Text.Json.JsonSerializer.Serialize(new { id = 7, tmdbId = 100, path = "/movies/fixture", monitored, hasFile,
                movieFile = new { id = 10, movieId = 7, relativePath = "fixture.mkv", size = 1234 } });
            if (request.Method == HttpMethod.Get)
            {
                if (path == "/api/v3/moviefile/10" && !hasFile) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
                if (path == "/api/v3/movie/7" && !exists) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
                var body = path == "/api/v3/movie" ? exists ? "[" + movie + "]" : "[]" : path == "/api/v3/moviefile/10"
                    ? """{"id":10,"movieId":7,"relativePath":"fixture.mkv","size":1234}""" : movie;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
            }
            var claim = fixture.Read().ArrExecution!.Effects.Last();
            Assert.Equal(ArrEffectStatus.Claimed, claim.Status);
            Mutations.Add(request.Method.Method + " " + request.RequestUri.PathAndQuery);
            if (request.Method == HttpMethod.Put) { Assert.Equal(ArrEffectKind.Unmonitor, claim.Kind); monitored = false; }
            else if (path == "/api/v3/moviefile/10") { Assert.Equal(ArrEffectKind.DeleteFile, claim.Kind); Assert.Equal(10, claim.FileId); hasFile = false; }
            else
            {
                Assert.Equal(ArrEffectKind.DeleteRecord, claim.Kind); Assert.False(hasFile);
                Assert.Contains("deleteFiles=false", request.RequestUri.Query, StringComparison.Ordinal);
                exists = false;
                if (LoseFinalResponse) throw new HttpRequestException("Synthetic final response loss");
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealAdapterAndJournalDeleteExactFilesThenCleanRecordWithoutReplay(bool loseFinalResponse)
    {
        using var f = new Fixture(Movie); using var http = new HttpFixture(f) { LoseFinalResponse = loseFinalResponse };
        using var client = new ArrClient(ArrSource.Radarr, new() { BaseUrl = "https://synthetic.example.test", ApiKey = "fixture-key", EffectsEnabled = true }, http);
        var runner = new ArrExecutionCoordinator(f.Store, client, TimeProvider.System);
        if (loseFinalResponse)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => runner.ExecuteAsync(f.Id, Authorized, default));
            Assert.False(ArrExecutionRules.Complete(f.Read()));
            f.Uncertain(); f.Restart();
            Assert.True(await client.IsRecordAbsentAsync(Movie, default)); // Truth in this fixture, not proof for a new inspection.
            Assert.False(await new ArrExecutionCoordinator(f.Store, client, TimeProvider.System).ReconcileAsync(f.Id, default));
            Assert.Equal(ArrEffectStatus.Claimed, f.Read().ArrExecution!.Effects.Last().Status);
        }
        else await runner.ExecuteAsync(f.Id, Authorized, default);
        Assert.Equal(!loseFinalResponse, ArrExecutionRules.Complete(f.Read()));
        Assert.Equal(["PUT /api/v3/movie/7?moveFiles=false", "DELETE /api/v3/moviefile/10", "DELETE /api/v3/movie/7?deleteFiles=false&addImportExclusion=false"], http.Mutations);
    }
}
