using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeletionQueue.Core;

namespace DeletionQueue.Infrastructure;

public interface IArrClientFactory
{
    ArrClient Create(ArrSource source, ArrConnectionSettings settings);
}

public sealed class ArrClientFactory : IArrClientFactory
{
    public ArrClient Create(ArrSource source, ArrConnectionSettings settings) => new(source, settings);
}

/// <summary>
/// Fixed Arr v3 API operations. No path forwarding, filesystem access, request
/// deletion, redirects or mutation retry. Each external effect requires its own
/// successfully persisted claim immediately before its single HTTP attempt.
/// </summary>
public sealed class ArrClient : IArrExecutionClient, IDisposable
{
    private const int MaximumBodyBytes = 8 * 1024 * 1024;
    private readonly HttpClient http;
    private readonly ArrSource source;
    private readonly bool effectsEnabled;

    public ArrClient(ArrSource source, ArrConnectionSettings connection, HttpMessageHandler? handler = null)
    {
        if (!Enum.IsDefined(source)) throw new QueueException("InvalidArrSource");
        ArrRemovalRules.Validate(connection);
        if (connection.ApiKey.Length == 0) throw new QueueException("ArrNotConfigured");
        this.source = source;
        effectsEnabled = connection.EffectsEnabled;
        http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, MaxResponseHeadersLength = 16,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            ConnectCallback = async (context, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
                if (addresses.Length == 0 || addresses.Any(a => !EndpointSafety.Allowed(a))) throw new HttpRequestException("Disallowed configured endpoint.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            }
        }) { BaseAddress = new Uri(connection.BaseUrl.TrimEnd('/') + "/api/v3/"), Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.Add("X-Api-Key", connection.ApiKey);
    }

    public async Task<string> TestAsync(CancellationToken ct)
    {
        var status = await ReadAsync("system/status", ct);
        if (Text(status, "appName") != (source == ArrSource.Radarr ? "Radarr" : "Sonarr") || Text(status, "version") is not { Length: > 0 and <= 100 } version)
            throw new QueueException("WrongArrApplication");
        return version;
    }

    // Metadata remains available on newer versions. Effect and outcome semantics
    // require a reviewed provider contract, not merely a successful connection.
    public async Task RequireReviewedEffectContractAsync(CancellationToken ct)
    {
        if (!EffectContractReviewed(await TestAsync(ct)))
            throw new QueueException("ArrEffectContractUnreviewed");
    }

    // Reviewed upstream stable releases, including API-equivalent builds.
    // Do not infer destructive semantics from an API major or a version range.
    public bool EffectContractReviewed(string version) => source switch
    {
        ArrSource.Radarr => version is "6.0.4.10291" or "6.1.1.10360" or "6.2.1.10461" or "6.3.0.10514" or "6.4.4.10685" or "7.0.3.10918",
        ArrSource.Sonarr => version is "4.0.16.2944" or "4.0.17.2952" or "4.0.18.2971" or "4.0.19.2979" or "4.0.20.3014",
        _ => false
    };

    public async Task<JsonElement> MetadataAsync(int providerId, CancellationToken ct)
    {
        Positive(providerId);
        var data = await ReadAsync(source == ArrSource.Radarr ? $"movie?tmdbId={providerId}" : $"series?tvdbId={providerId}", ct);
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 10000 ||
            data.EnumerateArray().Any(row => Number(row, "id") <= 0 || Number(row, ProviderField) <= 0)) throw new QueueException("ArrMetadataIncomplete");
        var matches = data.EnumerateArray().Where(row => Number(row, ProviderField) == providerId).Take(2).ToArray();
        if (matches.Length != 1) throw new QueueException("ArrTargetUnavailable");
        return matches[0].Clone();
    }

    public Task<JsonElement> ReadMetadataAsync(string resource, int? id, CancellationToken ct)
    {
        if (resource is "tag" or "qualityprofile" && id is null) return ReadAsync(resource, ct);
        if (id is not > 0) throw new QueueException("InvalidArrMetadataScope");
        var path = (source, resource) switch
        {
            (ArrSource.Radarr, "movie") => $"movie?tmdbId={id}",
            (ArrSource.Sonarr, "series") => $"series?tvdbId={id}",
            (ArrSource.Sonarr, "episode") => $"episode?seriesId={id}",
            (ArrSource.Sonarr, "episodefile") => $"episodefile?seriesId={id}",
            _ => throw new QueueException("InvalidArrMetadataScope")
        };
        return ReadAsync(path, ct);
    }

    public async Task VerifyTargetAsync(ArrRemovalTarget target, CancellationToken ct)
    {
        _ = await ReadTargetAsync(target, ct);
        var files = await ReadFilesAsync(target, ct);
        if (!SameFiles(target.Files, files)) throw new QueueException("ArrFilesChanged");
    }

    public async Task VerifyMappingAsync(ArrRemovalTarget target, CancellationToken ct)
    {
        var current = await MetadataAsync(target.ProviderId, ct);
        if (Number(current, "id") != target.ServiceId || Text(current, "path") != target.Path)
            throw new QueueException("ArrTargetMismatch");
    }

    public async Task<ArrRemovalTarget> ResolveNativeTargetAsync(int providerId, ArrScope scope, int? seasonNumber,
        IReadOnlyCollection<ArrNativeFile> nativeFiles, CancellationToken ct)
    {
        // Native visibility, provider ID, whole scope completeness and file sizes
        // belong to the host adapter. A provider ID or basename alone is not proof
        // of edition; require every native path/size to match this Arr scope.
        var metadata = await MetadataAsync(providerId, ct);
        var target = new ArrRemovalTarget(source, scope, Number(metadata, "id"), providerId, Text(metadata, "path") ?? "") { SeasonNumber = seasonNumber };
        ArrRemovalRules.Validate(target);
        var files = await ReadFilesAsync(target, ct);
        target = target with { Files = files };
        ArrRemovalRules.VerifyNativeFiles(target, nativeFiles);
        await VerifyTargetAsync(target, ct);
        return target;
    }

    public async Task UnmonitorOnceAsync(ArrRemovalTarget target, Func<ArrEffect, CancellationToken, Task> persistClaim, CancellationToken ct)
    {
        RequireEffects(target, persistClaim);
        await VerifyTargetAsync(target, ct);
        var current = await ReadTargetAsync(target, ct);
        var body = JsonNode.Parse(current.GetRawText())!.AsObject();
        if (target.Scope == ArrScope.Season)
        {
            var seasons = body["seasons"]!.AsArray();
            var selected = seasons.Single(s => s?["seasonNumber"]?.GetValue<int>() == target.SeasonNumber)!;
            selected["monitored"] = false;
        }
        else body["monitored"] = false;
        await persistClaim(new(ArrEffectKind.Unmonitor, target), ct);
        await MutateOnceAsync(HttpMethod.Put, $"{Resource}/{target.ServiceId}?moveFiles=false", body, ct);
    }

    public async Task DeleteFilesOnceAsync(ArrRemovalTarget target, Func<ArrEffect, CancellationToken, Task> persistClaim, CancellationToken ct)
    {
        RequireEffects(target, persistClaim);
        await VerifyTargetAsync(target, ct);
        foreach (var file in target.Files.OrderBy(f => f.Id))
        {
            await DeleteFileOnceAsync(target, file.Id, persistClaim, ct);
        }
    }

    public async Task DeleteFileOnceAsync(ArrRemovalTarget target, int fileId, Func<ArrEffect, CancellationToken, Task> persistClaim, CancellationToken ct)
    {
        RequireEffects(target, persistClaim);
        var file = target.Files.SingleOrDefault(f => f.Id == fileId) ?? throw new QueueException("ArrFileScopeMismatch");
        _ = await ReadTargetAsync(target, ct);
        var scoped = await ReadFilesAsync(target, ct);
        var pinned = target.Files.ToHashSet();
        if (!scoped.Contains(file) || scoped.Any(f => !pinned.Contains(f))) throw new QueueException("ArrFilesChanged");
        var fileResource = source == ArrSource.Radarr ? "moviefile" : "episodefile";
        var current = await ReadAsync($"{fileResource}/{file.Id}", ct);
        VerifyFileOwner(target, current);
        if (File(current) != file) throw new QueueException("ArrFilesChanged");
        await persistClaim(new(ArrEffectKind.DeleteFile, target, file.Id), ct);
        await MutateOnceAsync(HttpMethod.Delete, $"{fileResource}/{file.Id}", null, ct);
    }

    public async Task<bool> IsFileAbsentAsync(ArrRemovalTarget target, int fileId, CancellationToken ct)
    {
        if (!target.Files.Any(f => f.Id == fileId)) throw new QueueException("ArrFileScopeMismatch");
        _ = await ReadTargetAsync(target, ct);
        var files = await ReadFilesAsync(target, ct);
        var pinned = target.Files.ToHashSet();
        if (files.Any(f => !pinned.Contains(f))) throw new QueueException("ArrFilesChanged");
        return files.All(f => f.Id != fileId) && await IsFileRecordAbsentAsync(fileId, ct);
    }

    public async Task<bool> IsRecordAbsentAsync(ArrRemovalTarget target, CancellationToken ct)
    {
        ArrRemovalRules.Validate(target);
        if (target.Source != source || target.Scope == ArrScope.Season) throw new QueueException("ArrTargetMismatch");
        // A 404 alone may be a wrong endpoint. Require an authenticated, successful
        // provider lookup too, and do not mistake replacement/remapping for success.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Resource}/{target.ServiceId}");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.StatusCode == HttpStatusCode.OK) return false;
        if (response.StatusCode != HttpStatusCode.NotFound) throw new HttpRequestException("Arr reconciliation unavailable.");
        var rows = await ReadAsync(source == ArrSource.Radarr ? $"movie?tmdbId={target.ProviderId}" : $"series?tvdbId={target.ProviderId}", ct);
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 10000 ||
            rows.EnumerateArray().Any(r => Number(r, "id") <= 0 || Number(r, ProviderField) <= 0)) throw new QueueException("ArrMetadataIncomplete");
        return !rows.EnumerateArray().Any(r => Number(r, ProviderField) == target.ProviderId || Number(r, "id") == target.ServiceId);
    }

    public async Task DeleteRecordOnceAsync(ArrRemovalTarget target, bool deleteFiles, Func<ArrEffect, CancellationToken, Task> persistClaim, CancellationToken ct)
    {
        RequireEffects(target, persistClaim);
        if (target.Scope == ArrScope.Season) throw new QueueException("SeasonRecordDeletionUnsupported");
        if (deleteFiles) throw new QueueException("ArrBulkFileDeletionUnsupported");
        // With individually removed files, require the scope still to be empty.
        // Never let record cleanup delete a newly imported replacement file.
        await VerifyTargetAsync(target with { Files = [] }, ct);
        await persistClaim(new(ArrEffectKind.DeleteRecord, target), ct);
        var exclusion = source == ArrSource.Radarr ? "addImportExclusion" : "addImportListExclusion";
        await MutateOnceAsync(HttpMethod.Delete, $"{Resource}/{target.ServiceId}?deleteFiles=false&{exclusion}=false", null, ct);
    }

    public async Task<bool> IsUnmonitoredAsync(ArrRemovalTarget target, CancellationToken ct)
    {
        var current = await ReadTargetAsync(target, ct);
        var selected = target.Scope == ArrScope.Season ? current.GetProperty("seasons").EnumerateArray().Single(s => Number(s, "seasonNumber") == target.SeasonNumber) : current;
        return selected.TryGetProperty("monitored", out var value) && value.ValueKind == JsonValueKind.False;
    }

    public async Task<bool> AreClaimedFilesAbsentAsync(ArrRemovalTarget target, CancellationToken ct)
    {
        _ = await ReadTargetAsync(target, ct);
        var current = await ReadFilesAsync(target, ct);
        // This is Arr-reported record absence, not independent physical-file proof.
        if (current.Length != 0) return false;
        foreach (var file in target.Files)
            if (!await IsFileRecordAbsentAsync(file.Id, ct)) return false;
        return true;
    }

    private async Task<bool> IsFileRecordAbsentAsync(int fileId, CancellationToken ct)
    {
        // A moved/reassigned file can disappear from a scoped listing without
        // being deleted. Confirm its exact file record is absent as well.
        Positive(fileId);
        var resource = source == ArrSource.Radarr ? "moviefile" : "episodefile";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{resource}/{fileId}");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return true;
        if (response.StatusCode == HttpStatusCode.OK) return false;
        throw new HttpRequestException("Arr file reconciliation unavailable.");
    }

    private string Resource => source == ArrSource.Radarr ? "movie" : "series";
    private string ProviderField => source == ArrSource.Radarr ? "tmdbId" : "tvdbId";

    private async Task<JsonElement> ReadTargetAsync(ArrRemovalTarget target, CancellationToken ct)
    {
        ArrRemovalRules.Validate(target);
        if (target.Source != source) throw new QueueException("ArrTargetMismatch");
        var current = await ReadAsync($"{Resource}/{target.ServiceId}", ct);
        if (Number(current, "id") != target.ServiceId || Number(current, ProviderField) != target.ProviderId || Text(current, "path") != target.Path)
            throw new QueueException("ArrTargetMismatch");
        if (target.Scope == ArrScope.Season && (!current.TryGetProperty("seasons", out var seasons) || seasons.ValueKind != JsonValueKind.Array ||
            seasons.GetArrayLength() > 1000 || seasons.EnumerateArray().Count(s => Number(s, "seasonNumber") == target.SeasonNumber) != 1))
            throw new QueueException("ArrSeasonUnavailable");
        return current;
    }

    private async Task<ArrFileIdentity[]> ReadFilesAsync(ArrRemovalTarget target, CancellationToken ct)
    {
        if (source == ArrSource.Radarr)
        {
            var movie = await ReadTargetAsync(target, ct);
            if (!movie.TryGetProperty("hasFile", out var hasFile) || hasFile.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new QueueException("ArrMetadataIncomplete");
            if (!hasFile.GetBoolean()) return [];
            if (!movie.TryGetProperty("movieFile", out var movieFile)) throw new QueueException("ArrMetadataIncomplete");
            VerifyFileOwner(target, movieFile);
            return [File(movieFile)];
        }
        var files = await ReadAsync($"episodefile?seriesId={target.ServiceId}", ct);
        var episodes = await ReadAsync($"episode?seriesId={target.ServiceId}", ct);
        if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() > 10000 || episodes.ValueKind != JsonValueKind.Array || episodes.GetArrayLength() > 10000)
            throw new QueueException("ArrMetadataIncomplete");
        var rows = files.EnumerateArray().ToArray();
        var fileIds = rows.Select(f => Number(f, "id")).ToHashSet();
        if (fileIds.Count != rows.Length) throw new QueueException("ArrMetadataIncomplete");
        foreach (var file in rows)
        {
            if (Number(file, "seriesId") != target.ServiceId || Number(file, "id") <= 0 || Number(file, "seasonNumber") < 0) throw new QueueException("ArrTargetMismatch");
        }
        foreach (var episode in episodes.EnumerateArray())
            if (Number(episode, "id") <= 0 || Number(episode, "seriesId") != target.ServiceId || Number(episode, "seasonNumber") < 0 || Number(episode, "episodeFileId") < 0 ||
                Number(episode, "episodeFileId") > 0 && !fileIds.Contains(Number(episode, "episodeFileId")))
                throw new QueueException("ArrMetadataIncomplete");
        if (episodes.EnumerateArray().Select(e => Number(e, "id")).Distinct().Count() != episodes.GetArrayLength()) throw new QueueException("ArrMetadataIncomplete");
        var selected = rows.Where(f => target.Scope != ArrScope.Season || Number(f, "seasonNumber") == target.SeasonNumber).ToArray();
        var membership = episodes.EnumerateArray().ToLookup(e => Number(e, "episodeFileId"));
        if (target.Scope == ArrScope.Season)
        {
            var selectedIds = selected.Select(f => Number(f, "id")).ToHashSet();
            if (episodes.EnumerateArray().Any(e => Number(e, "seasonNumber") == target.SeasonNumber &&
                Number(e, "episodeFileId") > 0 && !selectedIds.Contains(Number(e, "episodeFileId"))))
                throw new QueueException("ArrFileScopeMismatch");
        }
        foreach (var file in selected)
        {
            var members = membership[Number(file, "id")].ToArray();
            if (members.Length == 0 || target.Scope == ArrScope.Season && members.Any(e => Number(e, "seasonNumber") != target.SeasonNumber))
                throw new QueueException("ArrFileScopeMismatch");
        }
        var result = selected.Select(File).ToArray();
        if (result.Select(f => f.Id).Distinct().Count() != result.Length) throw new QueueException("ArrMetadataIncomplete");
        return result;
    }

    private void VerifyFileOwner(ArrRemovalTarget target, JsonElement file)
    {
        if (Number(file, source == ArrSource.Radarr ? "movieId" : "seriesId") != target.ServiceId ||
            target.Scope == ArrScope.Season && Number(file, "seasonNumber") != target.SeasonNumber) throw new QueueException("ArrFileScopeMismatch");
    }

    private static ArrFileIdentity File(JsonElement value)
    {
        var id = Number(value, "id"); var path = Text(value, "relativePath");
        if (id <= 0 || path is not { Length: > 0 and <= 4096 } || !value.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes) || bytes < 0)
            throw new QueueException("ArrMetadataIncomplete");
        return new(id, path, bytes);
    }

    private static bool SameFiles(ArrFileIdentity[] expected, ArrFileIdentity[] actual) => expected.OrderBy(f => f.Id).SequenceEqual(actual.OrderBy(f => f.Id));
    private void RequireEffects(ArrRemovalTarget target, Delegate persistClaim)
    {
        ArrRemovalRules.Validate(target);
        if (!effectsEnabled || target.Source != source || persistClaim is null) throw new QueueException("ArrEffectsDisabled");
    }
    private async Task<JsonElement> ReadAsync(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("Arr read unavailable.");
        await response.Content.LoadIntoBufferAsync(MaximumBodyBytes, deadline.Token);
        var bytes = await response.Content.ReadAsByteArrayAsync(deadline.Token);
        using var json = JsonDocument.Parse(bytes, new() { MaxDepth = 64 });
        return json.RootElement.Clone();
    }
    private async Task MutateOnceAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Accepted or HttpStatusCode.NoContent))
            throw new HttpRequestException("Arr mutation outcome unverified; reconcile without resending.");
    }
    private static int Number(JsonElement value, string property) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) && item.TryGetInt32(out var number) ? number : -1;
    private static string? Text(JsonElement value, string property) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    private static void Positive(int value) { if (value <= 0) throw new QueueException("InvalidArrTarget"); }
    public void Dispose() => http.Dispose();
}
