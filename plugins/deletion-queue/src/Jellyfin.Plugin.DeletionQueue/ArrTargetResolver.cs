using System.Globalization;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Jellyfin.Data.Enums;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace Jellyfin.Plugin.DeletionQueue;

// Direct Arr mapping is independent of optional Seerr metadata. This does not
// authorize creation/dispatch: the caller must also enforce entry-point authority.
public sealed class ArrTargetResolver(ILibraryManager library, IUserManager users, IMediaSourceManager sources,
    QueueRuntime runtime, IArrClientFactory clients)
{
    private sealed record NativeScope(BaseItem Item, BaseItem SeriesOrMovie, ArrScope Scope, int? Season, int Provider, string ActivityKey, ArrNativeFile[] Files);

    public bool Accessible(Guid userId, VerifiedTarget target)
    {
        var user = users.GetUserById(userId);
        if (user is null || user.HasPermission(PermissionKind.IsDisabled) || target.ArrTarget is not { } arr) return false;
        var item = library.GetItemById<BaseItem>(target.JellyfinItemId, user);
        return arr.Scope switch
        {
            ArrScope.Movie => item is Movie,
            ArrScope.Series => item is Series,
            ArrScope.Season => item is Season season && season.IndexNumber == arr.SeasonNumber && library.GetItemById<BaseItem>(season.SeriesId, user) is Series,
            _ => false
        };
    }

    // After an effect, a native scan may still contain its old index row or may
    // already have removed it. Only individually confirmed deletions may be absent.
    // Newly added or changed native files are never silently adopted into the plan.
    public void RecheckRemainingNative(Proposal proposal, CancellationToken ct, ArrPathMapping[]? currentMappings = null)
    {
        if (proposal.Target.ArrTarget is not { } target) throw new QueueException("ArrNativeMappingUnverified");
        ArrExecutionRules.Validate(proposal);
        var removed = proposal.ArrExecution?.Effects.Where(e => e.Kind == ArrEffectKind.DeleteFile && e.Status == ArrEffectStatus.Confirmed)
            .Select(e => e.FileId!.Value).ToHashSet() ?? [];
        var native = ReadScope(proposal.OwnerId, proposal.Target.JellyfinItemId, ct, allowEmpty: removed.Count > 0);
        if (native.Provider != target.ProviderId || native.ActivityKey != proposal.Target.ActivityKey || native.Scope != target.Scope || native.Season != target.SeasonNumber)
            throw new QueueException("ArrNativeMappingChanged");
        var root = target.Path.Replace('\\', '/').TrimEnd('/');
        var mappings = currentMappings ?? runtime.Read().Arr.Get(target.Source).PathMappings;
        var translate = ArrPathMappings.NativeTranslator(mappings);
        if (native.Scope != ArrScope.Movie && translate(native.SeriesOrMovie.Path).TrimEnd('/') != root)
            throw new QueueException("ArrNativeMappingChanged");
        var pinned = target.Files.ToDictionary(f => root + "/" + f.RelativePath.Replace('\\', '/'), StringComparer.Ordinal);
        var observed = native.Files.Select(f => f with { Path = translate(f.Path) }).ToDictionary(f => f.Path, StringComparer.Ordinal);
        if (observed.Any(pair => !pinned.TryGetValue(pair.Key, out var file) || file.Size != pair.Value.Size) ||
            pinned.Any(pair => !removed.Contains(pair.Value.Id) && !observed.ContainsKey(pair.Key))) throw new QueueException("ArrNativeMappingChanged");
    }

    public async Task<VerifiedTarget> ResolveAsync(Guid userId, Guid itemId, CancellationToken ct)
    {
        if (userId == Guid.Empty || itemId == Guid.Empty) throw new QueueException("TargetUnavailable");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(45));
        ct = deadline.Token;
        var native = ReadScope(userId, itemId, ct);
        var source = native.Scope == ArrScope.Movie ? ArrSource.Radarr : ArrSource.Sonarr;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var connection = runtime.Read().Arr.Get(source);
            using var client = clients.Create(source, connection);
            var translate = ArrPathMappings.NativeTranslator(connection.PathMappings);
            var mappedFiles = native.Files.Select(f => f with { Path = translate(f.Path) }).ToArray();
            var target = await client.ResolveNativeTargetAsync(native.Provider, native.Scope, native.Season, mappedFiles, ct);
            if (native.Scope != ArrScope.Movie && translate(native.SeriesOrMovie.Path).TrimEnd('/') != target.Path.Replace('\\', '/').TrimEnd('/'))
                throw new QueueException("ArrNativeMappingUnverified");
            var current = ReadScope(userId, itemId, ct);
            if (current.Provider != native.Provider || current.ActivityKey != native.ActivityKey || current.Scope != native.Scope || current.Season != native.Season ||
                current.SeriesOrMovie.Id != native.SeriesOrMovie.Id || !current.Files.SequenceEqual(native.Files)) throw new QueueException("ArrNativeMappingChanged");
            var state = runtime.Read();
            var latest = state.Arr.Get(source);
            if (!ArrRemovalRules.SameTransport(connection, latest)) continue;
            var latestTranslate = ArrPathMappings.NativeTranslator(latest.PathMappings);
            if (!current.Files.Select(f => f with { Path = latestTranslate(f.Path) }).SequenceEqual(mappedFiles) ||
                current.Scope != ArrScope.Movie && latestTranslate(current.SeriesOrMovie.Path).TrimEnd('/') != target.Path.Replace('\\', '/').TrimEnd('/'))
                throw new QueueException("ArrNativeMappingChanged");
            // Preserve request identity across equivalent connections; pin exact files.
            var season = native.Season?.ToString(CultureInfo.InvariantCulture) ?? "all";
            var key = $"arr|{native.SeriesOrMovie.Id:D}|{native.Scope}|{season}";
            var title = native.Scope == ArrScope.Season
                ? $"{current.SeriesOrMovie.Name} · {current.Item.Name}"
                : current.Item.Name ?? "Media";
            var resolved = new VerifiedTarget(key, native.ActivityKey, "", itemId, title[..Math.Min(title.Length, 512)],
                native.Scope == ArrScope.Movie ? MediaKind.Movie : MediaKind.Series, 0, false, true, false, true,
                DestructiveScopeKey: $"arr|{source}|{target.ServiceId}|{native.Scope}|{season}") { ArrTarget = target };
            return MediaIdentity.PreserveExistingFingerprint(resolved, state.Proposals);
        }
        throw new QueueException(ArrExecutionCoordinator.TransportObservationChanged);
    }

    private NativeScope ReadScope(Guid userId, Guid itemId, CancellationToken ct, bool allowEmpty = false)
    {
        ct.ThrowIfCancellationRequested();
        var user = users.GetUserById(userId);
        if (user is null || user.HasPermission(PermissionKind.IsDisabled)) throw new QueueException("OwnerNotAuthorized");
        var item = library.GetItemById<BaseItem>(itemId, user);
        var seriesOrMovie = item is Season selected ? library.GetItemById<BaseItem>(selected.SeriesId, user) : item;
        if (item is not (Movie or Series or Season) || seriesOrMovie is not (Movie or Series) ||
            item is Season season && (season.IndexNumber is null or < 0 || seriesOrMovie is not Series)) throw new QueueException("TargetUnavailable");
        var scope = item is Movie ? ArrScope.Movie : item is Season ? ArrScope.Season : ArrScope.Series;
        int? seasonNumber = item is Season seasonItem ? seasonItem.IndexNumber : null;
        var providerField = scope == ArrScope.Movie ? "Tmdb" : "Tvdb";
        if (!seriesOrMovie.ProviderIds.TryGetValue(providerField, out var provider) || !int.TryParse(provider, NumberStyles.None, CultureInfo.InvariantCulture, out var providerId) || providerId <= 0 ||
            !seriesOrMovie.ProviderIds.TryGetValue("Tmdb", out var tmdb) || !int.TryParse(tmdb, NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId) || tmdbId <= 0)
            throw new QueueException("ArrNativeMappingUnverified");
        var videos = item is Movie movie ? new Video[] { movie } : library.GetItemList(new InternalItemsQuery
        {
            ParentId = item.Id, Recursive = true, IncludeItemTypes = [BaseItemKind.Episode], IncludeAlternateVersions = true, Limit = 10001
        }).Select(row => row is Episode episode && episode.SeriesId == seriesOrMovie.Id &&
            (scope != ArrScope.Season || episode.ParentIndexNumber == seasonNumber) ? (Video)episode : throw new QueueException("ArrNativeScopeIncomplete")).ToArray();
        if (!allowEmpty && videos.Length == 0 || videos.Length > 10000 || videos.Select(v => v.Id).Distinct().Count() != videos.Length) throw new QueueException("ArrNativeScopeIncomplete");
        var files = new List<ArrNativeFile>();
        foreach (var video in videos)
        {
            ct.ThrowIfCancellationRequested();
            if (library.GetItemById<BaseItem>(video.Id, user) is not Video visible || visible.Path != video.Path) throw new QueueException("TargetUnavailable");
            var media = sources.GetStaticMediaSources(video, false, user).ToArray();
            // Ambiguous alternate editions, remote streams and missing size data
            // cannot prove an exact destructive mapping. No filesystem reads here.
            if (media.Length != 1 || media[0].Protocol != MediaProtocol.File || media[0].VideoType != VideoType.VideoFile ||
                media[0].Path != video.Path || media[0].Size is not { } size || size <= 0) throw new QueueException("ArrNativeMappingUnverified");
            files.Add(new(media[0].Path, size));
        }
        if (files.GroupBy(f => f.Path, StringComparer.Ordinal).Any(g => g.Select(f => f.Size).Distinct().Count() != 1)) throw new QueueException("ArrNativeScopeIncomplete");
        return new(item, seriesOrMovie, scope, seasonNumber, providerId, $"{(scope == ArrScope.Movie ? "movie" : "tv")}:{tmdbId}",
            files.Distinct().OrderBy(f => f.Path, StringComparer.Ordinal).ToArray());
    }
}
