using System.Net;
using System.Text;
using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;

namespace DeletionQueue.Tests;

public sealed class ArrClientTests
{
    private static ArrConnectionSettings Settings(bool enabled = true) => new() { BaseUrl = "https://arr.example.test/base", ApiKey = "synthetic-fixture-key", EffectsEnabled = enabled };
    private static readonly ArrRemovalTarget Movie = new(ArrSource.Radarr, ArrScope.Movie, 7, 100, "/movies/fixture") { Files = [new(10, "fixture.mkv", 1234)] };
    private static readonly ArrRemovalTarget Season = new(ArrSource.Sonarr, ArrScope.Season, 7, 200, "/series/fixture") { SeasonNumber = 1, Files = [new(10, "S01/fixture.mkv", 1234)] };
    private const string MovieJson = """{"id":7,"tmdbId":100,"path":"/movies/fixture","monitored":true,"hasFile":true,"movieFile":{"id":10,"movieId":7,"relativePath":"fixture.mkv","size":1234},"qualityProfileId":2} """;
    private const string EmptyMovieJson = """{"id":7,"tmdbId":100,"path":"/movies/fixture","monitored":false,"hasFile":false}""";
    private const string SeriesJson = """{"id":7,"tvdbId":200,"path":"/series/fixture","monitored":true,"seasons":[{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":true}],"qualityProfileId":2} """;
    private const string FilesJson = """[{"id":10,"seriesId":7,"seasonNumber":1,"relativePath":"S01/fixture.mkv","size":1234},{"id":20,"seriesId":7,"seasonNumber":2,"relativePath":"S02/other.mkv","size":999}]""";
    private const string EpisodesJson = """[{"id":1,"seriesId":7,"seasonNumber":1,"episodeFileId":10},{"id":2,"seriesId":7,"seasonNumber":2,"episodeFileId":20}]""";

    private sealed class Fixture : HttpMessageHandler
    {
        public List<(string Method, string Path, string? Body)> Requests { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage>? Override { get; set; }
        public Func<HttpRequestMessage, bool>? BeforeMutation { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("synthetic-fixture-key", Assert.Single(request.Headers.GetValues("X-Api-Key")));
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method.Method, request.RequestUri!.PathAndQuery, body));
            if (request.Method != HttpMethod.Get && BeforeMutation is not null) Assert.True(BeforeMutation(request));
            if (Override is not null) return Override(request);
            var path = request.RequestUri.AbsolutePath;
            var data = path.EndsWith("/movie/7", StringComparison.Ordinal) ? MovieJson :
                path.EndsWith("/movie", StringComparison.Ordinal) ? "[" + MovieJson + "]" :
                path.EndsWith("/series", StringComparison.Ordinal) ? "[" + SeriesJson + "]" :
                path.EndsWith("/series/7", StringComparison.Ordinal) ? SeriesJson :
                path.EndsWith("/episodefile/10", StringComparison.Ordinal) ? """{"id":10,"seriesId":7,"seasonNumber":1,"relativePath":"S01/fixture.mkv","size":1234}""" :
                path.EndsWith("/moviefile/10", StringComparison.Ordinal) ? """{"id":10,"movieId":7,"relativePath":"fixture.mkv","size":1234}""" :
                path.EndsWith("/episodefile", StringComparison.Ordinal) ? FilesJson :
                path.EndsWith("/episode", StringComparison.Ordinal) ? EpisodesJson : "{}";
            return request.Method == HttpMethod.Get ? Json(data) : new(HttpStatusCode.NoContent);
        }
    }
    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData(ArrSource.Radarr, "Radarr")]
    [InlineData(ArrSource.Sonarr, "Sonarr")]
    public async Task ConnectionTestIsReadOnlyAndVerifiesApplication(ArrSource source, string name)
    {
        using var fixture = new Fixture { Override = _ => Json($$"""{"appName":"{{name}}","version":"fixture-version"}""") };
        using var client = new ArrClient(source, Settings(), fixture);
        Assert.Equal("fixture-version", await client.TestAsync(default));
        Assert.Equal(("GET", "/base/api/v3/system/status", (string?)null), Assert.Single(fixture.Requests));
        fixture.Override = _ => Json("""{"appName":"Other","version":"1"}""");
        Assert.Equal("WrongArrApplication", (await Assert.ThrowsAsync<QueueException>(() => client.TestAsync(default))).Code);
    }

    [Fact]
    public async Task UnmonitorMoviePreservesResourceAndExplicitlyDisablesMoveFilesAfterClaim()
    {
        using var fixture = new Fixture(); var claimed = false;
        fixture.BeforeMutation = _ => claimed;
        using var client = new ArrClient(ArrSource.Radarr, Settings(), fixture);
        await client.UnmonitorOnceAsync(Movie, (effect, _) => { Assert.Equal(ArrEffectKind.Unmonitor, effect.Kind); claimed = true; return Task.CompletedTask; }, default);
        var write = Assert.Single(fixture.Requests, r => r.Method != "GET");
        Assert.Equal("PUT", write.Method);
        Assert.Equal("/base/api/v3/movie/7?moveFiles=false", write.Path);
        using var json = JsonDocument.Parse(write.Body!);
        Assert.False(json.RootElement.GetProperty("monitored").GetBoolean());
        Assert.Equal(2, json.RootElement.GetProperty("qualityProfileId").GetInt32());
    }

    [Fact]
    public async Task UnmonitorSeasonDoesNotUnmonitorOtherSeasonsOrWholeSeries()
    {
        using var fixture = new Fixture(); using var client = new ArrClient(ArrSource.Sonarr, Settings(), fixture);
        await client.UnmonitorOnceAsync(Season, (_, _) => Task.CompletedTask, default);
        var write = Assert.Single(fixture.Requests, r => r.Method == "PUT");
        using var json = JsonDocument.Parse(write.Body!);
        Assert.True(json.RootElement.GetProperty("monitored").GetBoolean());
        Assert.False(json.RootElement.GetProperty("seasons")[0].GetProperty("monitored").GetBoolean());
        Assert.True(json.RootElement.GetProperty("seasons")[1].GetProperty("monitored").GetBoolean());
    }

    [Fact]
    public async Task SeasonDeletionUsesOnlyExactFileEndpointWithIndividualClaim()
    {
        using var fixture = new Fixture(); var effects = new List<ArrEffect>();
        fixture.BeforeMutation = _ => effects.Count == 1;
        using var client = new ArrClient(ArrSource.Sonarr, Settings(), fixture);
        await client.DeleteFilesOnceAsync(Season, (effect, _) => { effects.Add(effect); return Task.CompletedTask; }, default);
        Assert.Equal(10, Assert.Single(effects).FileId);
        var write = Assert.Single(fixture.Requests, r => r.Method != "GET");
        Assert.Equal("DELETE", write.Method);
        Assert.Equal("/base/api/v3/episodefile/10", write.Path);
        Assert.DoesNotContain(fixture.Requests, r => r.Method == "DELETE" && r.Path.Contains("series", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SeasonRecordRemovalCannotBecomeSeriesDeletion()
    {
        using var fixture = new Fixture(); using var client = new ArrClient(ArrSource.Sonarr, Settings(), fixture);
        Assert.Equal("SeasonRecordDeletionUnsupported", (await Assert.ThrowsAsync<QueueException>(() => client.DeleteRecordOnceAsync(Season, true, (_, _) => Task.CompletedTask, default))).Code);
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public async Task MovieRecordDeletionNeverUsesBulkFileRemovalAndRequiresAnEmptyScope()
    {
        using var fixture = new Fixture(); using var client = new ArrClient(ArrSource.Radarr, Settings(), fixture);
        var claimed = false;
        Task Claim(ArrEffect _, CancellationToken ct) { claimed = true; return Task.CompletedTask; }
        Assert.Equal("ArrBulkFileDeletionUnsupported", (await Assert.ThrowsAsync<QueueException>(() => client.DeleteRecordOnceAsync(Movie, true, Claim, default))).Code);
        Assert.Empty(fixture.Requests);
        Assert.Equal("ArrFilesChanged", (await Assert.ThrowsAsync<QueueException>(() => client.DeleteRecordOnceAsync(Movie, false, Claim, default))).Code);
        Assert.False(claimed);
        fixture.Override = r => r.Method == HttpMethod.Get ? Json(EmptyMovieJson) : new(HttpStatusCode.NoContent);
        fixture.BeforeMutation = _ => claimed;
        await client.DeleteRecordOnceAsync(Movie, false, Claim, default);
        var write = Assert.Single(fixture.Requests, r => r.Method == "DELETE");
        Assert.Equal("/base/api/v3/movie/7?deleteFiles=false&addImportExclusion=false", write.Path);
    }

    [Fact]
    public async Task FailedClaimPreventsExternalMutation()
    {
        using var fixture = new Fixture { Override = _ => Json(EmptyMovieJson) }; using var client = new ArrClient(ArrSource.Radarr, Settings(), fixture);
        await Assert.ThrowsAsync<IOException>(() => client.DeleteRecordOnceAsync(Movie, false, (_, _) => throw new IOException("synthetic claim failure"), default));
        Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task DisabledEffectsCannotMutateOrEvenStartDispatchReads()
    {
        using var fixture = new Fixture(); using var client = new ArrClient(ArrSource.Radarr, Settings(false), fixture);
        await Assert.ThrowsAsync<QueueException>(() => client.UnmonitorOnceAsync(Movie, (_, _) => Task.CompletedTask, default));
        Assert.Empty(fixture.Requests);
    }

    [Theory]
    [InlineData("tmdbId", "101")]
    [InlineData("id", "8")]
    [InlineData("path", "\"/movies/other\"")]
    public async Task ChangedIdentityPreventsClaimAndMutation(string field, string value)
    {
        var changed = System.Text.Json.Nodes.JsonNode.Parse(MovieJson)!; changed[field] = System.Text.Json.Nodes.JsonNode.Parse(value);
        using var fixture = new Fixture { Override = _ => Json(changed.ToJsonString()) };
        using var client = new ArrClient(ArrSource.Radarr, Settings(), fixture); var claimed = false;
        await Assert.ThrowsAsync<QueueException>(() => client.UnmonitorOnceAsync(Movie, (_, _) => { claimed = true; return Task.CompletedTask; }, default));
        Assert.False(claimed); Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Theory]
    [InlineData("\"episodeFileId\":20", "\"episodeFileId\":10")]
    [InlineData("\"episodeFileId\":10", "\"episodeFileId\":20")]
    public async Task SharedFileAcrossSeasonsFailsBeforeAnyEffect(string expected, string replacement)
    {
        using var fixture = new Fixture();
        fixture.Override = r => Json(r.RequestUri!.AbsolutePath.EndsWith("/series/7", StringComparison.Ordinal) ? SeriesJson :
            r.RequestUri.AbsolutePath.EndsWith("/episodefile", StringComparison.Ordinal) ? FilesJson :
            EpisodesJson.Replace(expected, replacement, StringComparison.Ordinal));
        using var client = new ArrClient(ArrSource.Sonarr, Settings(), fixture);
        Assert.Equal("ArrFileScopeMismatch", (await Assert.ThrowsAsync<QueueException>(() => client.DeleteFilesOnceAsync(Season, (_, _) => throw new InvalidOperationException("Must not claim"), default))).Code);
        Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task TimeoutAfterMutationIsNotRetried()
    {
        using var fixture = new Fixture();
        fixture.Override = r => r.Method == HttpMethod.Get ? Json(MovieJson) : throw new HttpRequestException("synthetic uncertain result");
        using var client = new ArrClient(ArrSource.Radarr, Settings(), fixture); var claims = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.UnmonitorOnceAsync(Movie, (_, _) => { claims++; return Task.CompletedTask; }, default));
        Assert.Equal(1, claims);
        Assert.Single(fixture.Requests, r => r.Method == "PUT");
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task ConnectionTestDoesNotFollowOrRetryFailedResponses(HttpStatusCode code)
    {
        using var fixture = new Fixture { Override = _ => new(code) };
        using var client = new ArrClient(ArrSource.Radarr, Settings(), fixture);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.TestAsync(default));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public void SettingsRetainKeysOnlyAtSameEndpointAndStatusNeverProjectsKey()
    {
        var saved = Settings();
        Assert.Equal("ArrNewEndpointNeedsKey", Assert.Throws<QueueException>(() => ArrRemovalRules.Change(saved, new(0, "https://other.example.test", null, true))).Code);
        var updated = ArrRemovalRules.Change(saved, new(0, saved.BaseUrl, null, false));
        Assert.Equal(saved.ApiKey, updated.ApiKey); Assert.False(updated.EffectsEnabled);
        Assert.DoesNotContain(saved.ApiKey, JsonSerializer.Serialize(ArrRemovalRules.Status(updated)), StringComparison.Ordinal);
        Assert.Equal("RevisionChanged", Assert.Throws<QueueException>(() => ArrRemovalRules.Change(updated, new(0, saved.BaseUrl, null, false))).Code);
    }

    [Fact]
    public async Task NativeMovieResolutionRequiresExactPathAndSizeAndIsReadOnly()
    {
        using var fixture = new Fixture(); using var client = new ArrClient(ArrSource.Radarr, Settings(false), fixture);
        var target = await client.ResolveNativeTargetAsync(100, ArrScope.Movie, null, [new("/movies/fixture/fixture.mkv", 1234)], default);
        Assert.Equal(ArrRemovalRules.Fingerprint(Movie), ArrRemovalRules.Fingerprint(target));
        foreach (var files in new ArrNativeFile[][]
        {
            [], [new("/movies/other-edition/fixture.mkv", 1234)], [new("/movies/fixture/fixture.mkv", 999)],
            [new("/movies/fixture/fixture.mkv", 1234), new("/movies/fixture/extra.mkv", 1)]
        }) Assert.Equal("ArrNativeMappingUnverified", (await Assert.ThrowsAsync<QueueException>(() => client.ResolveNativeTargetAsync(100, ArrScope.Movie, null, files, default))).Code);
        Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task NativeSeasonResolutionDoesNotIncludeOtherSeasonFiles()
    {
        using var fixture = new Fixture(); using var client = new ArrClient(ArrSource.Sonarr, Settings(false), fixture);
        var target = await client.ResolveNativeTargetAsync(200, ArrScope.Season, 1, [new("/series/fixture/S01/fixture.mkv", 1234)], default);
        Assert.Equal(ArrRemovalRules.Fingerprint(Season), ArrRemovalRules.Fingerprint(target));
        await Assert.ThrowsAsync<QueueException>(() => client.ResolveNativeTargetAsync(200, ArrScope.Season, 2, [new("/series/fixture/S01/fixture.mkv", 1234)], default));
        Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Theory]
    [InlineData("../fixture.mkv")]
    [InlineData("/fixture.mkv")]
    [InlineData("S01/../../fixture.mkv")]
    [InlineData("C:/fixture.mkv")]
    public void NativeMappingDoesNotNormalizeTraversalOrMatchBasenames(string path)
    {
        Assert.Throws<QueueException>(() => ArrRemovalRules.VerifyNativeFiles(Movie with { Files = [new(10, path, 1234)] }, [new("/movies/fixture/fixture.mkv", 1234)]));
    }

    [Fact]
    public void DuplicateArrPathsCannotHideAnUnmatchedNativeFile()
    {
        Assert.Throws<QueueException>(() => ArrRemovalRules.VerifyNativeFiles(Movie with { Files = [new(10, "fixture.mkv", 1234), new(11, "fixture.mkv", 1234)] },
            [new("/movies/fixture/fixture.mkv", 1234), new("/movies/fixture/unmatched.mkv", 1)]));
    }

    [Theory]
    [InlineData("[]", true)]
    [InlineData("[{\"id\":8,\"tmdbId\":100}]", false)]
    [InlineData("[{\"id\":7,\"tmdbId\":101}]", false)]
    public async Task RecordAbsenceRequiresSuccessfulProviderLookupAndRejectsReplacement(string rows, bool expected)
    {
        using var fixture = new Fixture { Override = r => r.RequestUri!.AbsolutePath.EndsWith("/movie/7", StringComparison.Ordinal) ? new(HttpStatusCode.NotFound) : Json(rows) };
        using var client = new ArrClient(ArrSource.Radarr, Settings(false), fixture);
        Assert.Equal(expected, await client.IsRecordAbsentAsync(Movie, default));
        Assert.Equal(2, fixture.Requests.Count); Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task RecordCleanupCannotDeleteNewReplacementFiles()
    {
        using var fixture = new Fixture(); using var client = new ArrClient(ArrSource.Radarr, Settings(), fixture);
        Assert.Equal("ArrFilesChanged", (await Assert.ThrowsAsync<QueueException>(() => client.DeleteRecordOnceAsync(Movie, false, (_, _) => throw new InvalidOperationException("Must not claim"), default))).Code);
        Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
        fixture.Override = r => r.Method == HttpMethod.Get ? Json(MovieJson.Replace("\"hasFile\":true", "\"hasFile\":false", StringComparison.Ordinal)) : new(HttpStatusCode.NoContent);
        await client.DeleteRecordOnceAsync(Movie, false, (_, _) => Task.CompletedTask, default);
        Assert.Equal("/base/api/v3/movie/7?deleteFiles=false&addImportExclusion=false", Assert.Single(fixture.Requests, r => r.Method == "DELETE").Path);
    }

    [Fact]
    public async Task IncompleteEpisodeFileMembershipCannotBeResolvedAsAnEmptySeason()
    {
        using var fixture = new Fixture { Override = r => Json(r.RequestUri!.AbsolutePath.EndsWith("/series", StringComparison.Ordinal) ? "[" + SeriesJson + "]" :
            r.RequestUri.AbsolutePath.EndsWith("/series/7", StringComparison.Ordinal) ? SeriesJson :
            r.RequestUri.AbsolutePath.EndsWith("/episodefile", StringComparison.Ordinal) ? "[]" : EpisodesJson) };
        using var client = new ArrClient(ArrSource.Sonarr, Settings(false), fixture);
        Assert.Equal("ArrMetadataIncomplete", (await Assert.ThrowsAsync<QueueException>(() => client.ResolveNativeTargetAsync(200, ArrScope.Season, 1, [new("/series/fixture/S01/fixture.mkv", 1234)], default))).Code);
        Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task FileDisappearingFromMovieScopeIsNotProofItsRecordWasDeleted()
    {
        using var fixture = new Fixture { Override = r => Json(r.RequestUri!.AbsolutePath.EndsWith("/movie/7", StringComparison.Ordinal)
            ? MovieJson.Replace("\"hasFile\":true", "\"hasFile\":false", StringComparison.Ordinal)
            : """{"id":10,"movieId":99,"relativePath":"other.mkv","size":1234}""") };
        using var client = new ArrClient(ArrSource.Radarr, Settings(false), fixture);
        Assert.False(await client.IsFileAbsentAsync(Movie, 10, default));
        Assert.False(await client.AreClaimedFilesAbsentAsync(Movie, default));
        Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task FileMovingToAnotherSeasonCannotBeReportedAsDeleted()
    {
        const string moved = """{"id":10,"seriesId":7,"seasonNumber":2,"relativePath":"S02/fixture.mkv","size":1234}""";
        using var fixture = new Fixture { Override = r => Json(r.RequestUri!.AbsolutePath.EndsWith("/series/7", StringComparison.Ordinal) ? SeriesJson :
            r.RequestUri.AbsolutePath.EndsWith("/episodefile", StringComparison.Ordinal) ? "[" + moved + "]" :
            r.RequestUri.AbsolutePath.EndsWith("/episode", StringComparison.Ordinal) ? """[{"id":1,"seriesId":7,"seasonNumber":2,"episodeFileId":10}]""" : moved) };
        using var client = new ArrClient(ArrSource.Sonarr, Settings(false), fixture);
        Assert.False(await client.IsFileAbsentAsync(Season, 10, default));
        Assert.False(await client.AreClaimedFilesAbsentAsync(Season, default));
        Assert.All(fixture.Requests, r => Assert.Equal("GET", r.Method));
    }
}
