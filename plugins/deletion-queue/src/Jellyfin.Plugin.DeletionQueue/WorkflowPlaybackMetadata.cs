using System.Diagnostics;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class WorkflowPlaybackMetadata(ILibraryManager library, IUserManager users, IUserDataManager userData)
{
    // Missing dictionary entry means the read was unavailable. A null date is
    // only recorded after a complete read of the exact media for a live user.
    public IReadOnlyDictionary<Guid, DateTimeOffset?> Read(Guid itemId, IEnumerable<Guid> userIds, DateTimeOffset now)
    {
        const int maxUsers = 500, maxItems = 5000, maxReads = 100000;
        var observed = new Dictionary<Guid, DateTimeOffset?>();
        var timer = Stopwatch.StartNew();
        var selected = userIds.Where(id => id != Guid.Empty).Distinct().Take(maxUsers + 1).ToArray();
        if (itemId == Guid.Empty || selected.Length is 0 or > maxUsers) return observed;
        try
        {
            var item = library.GetItemById(itemId);
            if (item is not (Movie or Series or Season) || item.Id != itemId) return observed;
            var parts = item is Movie ? [item] : library.GetItemList(new InternalItemsQuery
            {
                ParentId = item.Id, Recursive = true, IncludeItemTypes = [BaseItemKind.Episode], Limit = maxItems + 1
            }).ToArray();
            if (parts.Length is 0 or > maxItems || (long)parts.Length * selected.Length > maxReads ||
                parts.Any(p => p.Id == Guid.Empty) || parts.Select(p => p.Id).Distinct().Count() != parts.Length ||
                item is not Movie && parts.Any(p => p is not Episode ep ||
                    (item is Season season ? ep.SeriesId != season.SeriesId || season.IndexNumber is null ||
                        ep.ParentIndexNumber != season.IndexNumber : ep.SeriesId != item.Id))) return observed;

            foreach (var id in selected)
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(3)) break;
                var user = users.GetUserById(id);
                if (user is null || user.Id != id || user.HasPermission(PermissionKind.IsDisabled) ||
                    library.GetItemById<BaseItem>(itemId, user)?.Id != itemId) continue;
                DateTimeOffset? newest = null;
                var complete = true;
                foreach (var part in parts)
                {
                    if (timer.Elapsed > TimeSpan.FromSeconds(3)) return observed;
                    if (library.GetItemById<BaseItem>(part.Id, user) is not { } visible || visible.Id != part.Id ||
                        userData.GetUserData(user, visible) is not { } saved) { complete = false; break; }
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
