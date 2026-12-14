using System.Diagnostics;
using DeletionQueue.Core.Workflows;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class WorkflowPlaybackMetadata(ILibraryManager library, IUserManager users, IUserDataManager userData,
    LivePlaybackDates? livePlayback = null)
{
    private const int MaxUsers = 500, MaxItems = 5000, MaxReads = 100000;
    private static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(3);

    private BaseItem[] Episodes(BaseItem item) => library.GetItemList(new InternalItemsQuery
    {
        ParentId = item.Id, Recursive = true, IncludeItemTypes = [BaseItemKind.Episode], Limit = MaxItems + 1
    }).ToArray();

    private static bool ExactEpisodes(BaseItem item, BaseItem[] episodes) =>
        episodes.Length <= MaxItems && episodes.Select(part => part.Id).Distinct().Count() == episodes.Length &&
        episodes.All(part => part is Episode ep && ep.Id != Guid.Empty &&
            (item is Season season ? ep.SeriesId == season.SeriesId && season.IndexNumber is not null &&
                ep.ParentIndexNumber == season.IndexNumber : ep.SeriesId == item.Id));

    public IReadOnlyDictionary<string, WorkflowValue> ReadUserLists(Guid itemId, IEnumerable<string?> fields)
    {
        var requested = fields.ToHashSet(StringComparer.Ordinal);
        var lists = new Dictionary<string, List<Guid>>();
        foreach (var key in new[] { "media.favoritedBy", "media.watchlistedBy", "media.anyEpisodeSeenBy", "media.allEpisodesSeenBy" })
            if (requested.Contains(key)) lists.Add(key, []);
        if (lists.Count == 0 || itemId == Guid.Empty) return new Dictionary<string, WorkflowValue>();
        var timer = Stopwatch.StartNew();
        try
        {
            var item = library.GetItemById(itemId);
            if (item is not (Movie or Series or Season) || item.Id != itemId) return Unavailable();
            var wantedEpisodes = lists.ContainsKey("media.anyEpisodeSeenBy") || lists.ContainsKey("media.allEpisodesSeenBy");
            if (item is Movie && wantedEpisodes)
            {
                lists.Remove("media.anyEpisodeSeenBy");
                lists.Remove("media.allEpisodesSeenBy");
                wantedEpisodes = false;
            }
            var episodes = wantedEpisodes ? Episodes(item) : [];
            var live = users.GetUsers().Where(user => !user.HasPermission(PermissionKind.IsDisabled)).Take(MaxUsers + 1).ToArray();
            if (live.Length > MaxUsers || (long)(episodes.Length + 1) * live.Length > MaxReads ||
                wantedEpisodes && !ExactEpisodes(item, episodes)) return Unavailable();

            foreach (var user in live)
            {
                if (timer.Elapsed > TimeBudget) return Unavailable();
                if (library.GetItemById<BaseItem>(itemId, user) is not { } visible || visible.Id != itemId) continue;
                if (userData.GetUserData(user, visible) is not { } data) return Unavailable();
                if (data.IsFavorite) lists.GetValueOrDefault("media.favoritedBy")?.Add(user.Id);
                if (data.Likes == true) lists.GetValueOrDefault("media.watchlistedBy")?.Add(user.Id);
                var played = 0;
                foreach (var episode in episodes)
                {
                    if (timer.Elapsed > TimeBudget || library.GetItemById<BaseItem>(episode.Id, user) is not { } accessible ||
                        accessible.Id != episode.Id || userData.GetUserData(user, accessible) is not { } saved) return Unavailable();
                    if (saved.Played) played++;
                }
                if (played > 0) lists.GetValueOrDefault("media.anyEpisodeSeenBy")?.Add(user.Id);
                if (played > 0 && played == episodes.Length) lists.GetValueOrDefault("media.allEpisodesSeenBy")?.Add(user.Id);
            }
            return lists.ToDictionary(pair => pair.Key, pair => WorkflowValue.UserList(pair.Value));
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { return Unavailable(); }

        Dictionary<string, WorkflowValue> Unavailable() => lists.ToDictionary(pair => pair.Key, _ =>
            WorkflowValue.UserList([]) with { UnavailableReason = "Native viewer metadata is incomplete" });
    }

    // Missing dictionary entry means the read was unavailable. A null date is
    // only recorded after a complete read of the exact media for a live user.
    public IReadOnlyDictionary<Guid, DateTimeOffset?> Read(Guid itemId, IEnumerable<Guid> userIds, DateTimeOffset now)
    {
        var observed = new Dictionary<Guid, DateTimeOffset?>();
        var timer = Stopwatch.StartNew();
        var selected = userIds.Where(id => id != Guid.Empty).Distinct().Take(MaxUsers + 1).ToArray();
        if (itemId == Guid.Empty || selected.Length is 0 or > MaxUsers) return observed;
        try
        {
            var item = library.GetItemById(itemId);
            if (item is not (Movie or Series or Season) || item.Id != itemId) return observed;
            var parts = item is Movie ? [item] : Episodes(item);
            if (parts.Length == 0 || (long)parts.Length * selected.Length > MaxReads ||
                item is not Movie && !ExactEpisodes(item, parts)) return observed;
            var liveDates = livePlayback?.Read(parts.Select(part => part.Id), now);

            foreach (var id in selected)
            {
                if (timer.Elapsed > TimeBudget) break;
                var user = users.GetUserById(id);
                if (user is null || user.Id != id || user.HasPermission(PermissionKind.IsDisabled) ||
                    library.GetItemById<BaseItem>(itemId, user)?.Id != itemId) continue;
                DateTimeOffset? newest = null;
                var complete = true;
                foreach (var part in parts)
                {
                    if (timer.Elapsed > TimeBudget) return observed;
                    if (library.GetItemById<BaseItem>(part.Id, user) is not { } visible || visible.Id != part.Id ||
                        userData.GetUserData(user, visible) is not { } saved) { complete = false; break; }
                    if (liveDates is not null && liveDates.TryGetValue((part.Id, id), out var liveDate) &&
                        (newest is null || liveDate > newest)) newest = liveDate;
                    if (saved.LastPlayedDate is not { } date) continue;
                    var played = new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc));
                    if (played == DateTimeOffset.MinValue || played > now) { complete = false; break; }
                    if (newest is null || played > newest) newest = played;
                }
                if (complete) observed[id] = newest;
            }
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            // A native read failure never becomes "unplayed".
        }
        return observed;
    }
}
