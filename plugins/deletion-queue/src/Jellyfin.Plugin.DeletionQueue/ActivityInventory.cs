using System.Diagnostics;
using DeletionQueue.Core;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;

namespace Jellyfin.Plugin.DeletionQueue;

// Scan without a user visibility filter: disabled/restricted viewers and related editions still protect files.
public sealed class ActivityInventory(ILibraryManager library, IUserManager users, IUserDataManager data,
    ISessionManager sessions, QueueRuntime runtime, TargetResolver targets, TimeProvider clock)
{
    // Re-read live sessions at the individual effect boundary, even if Jellyfin
    // has not delivered a playback event since preflight.
    public bool LivePlaybackClear(VerifiedTarget target)
    {
        var live = sessions.Sessions.Take(1025).ToArray();
        if (live.Length > 1024) return false;
        var timer = Stopwatch.StartNew();
        foreach (var session in live)
        {
            if (session.NowPlayingItem is not { } playing) continue;
            if (timer.Elapsed > TimeSpan.FromSeconds(3) || playing.Id == target.JellyfinItemId) return false;
            if (playing.Type is { } kind && kind is not (BaseItemKind.Movie or BaseItemKind.Series or BaseItemKind.Season or BaseItemKind.Episode)) continue;
            if (library.GetItemById(playing.Id) is not { } native || targets.ActivityKey(native) is not { } key || key == target.ActivityKey) return false;
        }
        return true;
    }

    public bool Scan(VerifiedTarget target, QueueState observed, ActivityFence fence, long generation)
    {
        var timer = Stopwatch.StartNew();
        var allUsers = users.GetUsers().Take(501).ToArray();
        if (allUsers.Length > 500) return false;
        var tmdb = target.ActivityKey.Split(':').Last();
        var aliases = library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [target.Kind == MediaKind.Series ? BaseItemKind.Series : BaseItemKind.Movie],
            HasAnyProviderIds = new() { ["Tmdb"] = [tmdb] }, Recursive = true, Limit = 201
        }).ToArray();
        var nativeAnchor = target.ArrTarget?.Scope == ArrScope.Season && library.GetItemById(target.JellyfinItemId) is MediaBrowser.Controller.Entities.TV.Season season
            ? season.SeriesId : target.JellyfinItemId;
        if (aliases.Length > 200 || nativeAnchor != Guid.Empty && (aliases.Length == 0 || aliases.All(i => i.Id != nativeAnchor))) return false;
        var items = new Dictionary<Guid, BaseItem>();
        foreach (var alias in aliases)
        {
            if (targets.ActivityKey(alias) != target.ActivityKey) return false;
            items[alias.Id] = alias;
            if (target.Kind != MediaKind.Series) continue;
            var children = library.GetItemList(new InternalItemsQuery
            { ParentId = alias.Id, Recursive = true, IncludeItemTypes = [BaseItemKind.Season, BaseItemKind.Episode], Limit = 20001 }).ToArray();
            if (children.Length > 20000) return false;
            foreach (var child in children) items[child.Id] = child;
        }
        if ((long)items.Count * allUsers.Length > 100000) return false;
        // Jellyfin is authoritative for saved playback. A successful read with
        // no record/timestamp means unplayed at this check, not a coverage gap.
        var activity = allUsers.ToDictionary(user => user.Id, _ => DateTimeOffset.MinValue); var now = clock.GetUtcNow();
        foreach (var user in allUsers)
        foreach (var item in items.Values)
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(3)) return false;
            var saved = data.GetUserData(user, item);
            if (saved?.LastPlayedDate is { } at)
            {
                var utc = new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc));
                if (utc > now.AddMinutes(1)) return false;
                if (!activity.TryGetValue(user.Id, out var previous) || utc > previous) activity[user.Id] = utc;
            }
        }
        // The event collector protects active playback; a second independent live-session read blocks missed attribution.
        var live = sessions.Sessions.Take(1025).ToArray(); if (live.Length > 1024) return false;
        if (live.Any(s => s.NowPlayingItem is { } playing && items.ContainsKey(playing.Id))) return false;
        var before = runtime.Read();
        var recorded = observed.Activity.Where(a => a.Key == target.ActivityKey).ToDictionary(a => a.UserId);
        bool IsCurrent(QueueState state)
        {
            if (!fence.Quiet || fence.Generation != generation ||
                state.Policy.Revision != observed.Policy.Revision || state.CoverageSince != observed.CoverageSince ||
                state.Preferences.Count != observed.Preferences.Count ||
                observed.Preferences.Any(p => state.Preferences.GetValueOrDefault(p.Key)?.Revision != p.Value.Revision))
                return false;
            var count = 0;
            foreach (var a in state.Activity)
            {
                if (a.Key != target.ActivityKey) continue;
                if (recorded.GetValueOrDefault(a.UserId)?.Revision != a.Revision) return false;
                count++;
            }
            return count == recorded.Count;
        }
        if (!IsCurrent(before)) return false;
        var changes = activity.Where(pair => recorded.GetValueOrDefault(pair.Key) is { } old
            ? old.At != pair.Value || old.Sessions.Count > 0
            : pair.Value >= now.AddDays(-QueueRules.ActivityDays(observed, pair.Key))).ToArray();
        // A record for an account no longer enumerated is not cleared by this
        // scan. Its existing activity/session evidence still gates evaluation.
        if (changes.Length == 0) return true;
        try
        {
            return runtime.Write(Guid.NewGuid(), "inventory", "HistoricalActivityVerified", state =>
            {
                // The native read ran outside the store lock. Never overwrite an
                // event or another reconciliation that committed in the meantime.
                if (!IsCurrent(state)) throw new QueueException("ActivityInventoryChanged");
                var current = state.Activity.Where(a => a.Key == target.ActivityKey).ToDictionary(a => a.UserId);
                foreach (var (user, at) in changes)
                {
                    current.GetValueOrDefault(user)?.Sessions.Clear();
                    // Retain a revisioned tombstone when native history is cleared.
                    QueueRules.RecordActivity(state, user, target.ActivityKey, null, false, at);
                }
                return true;
            });
        }
        catch (QueueException e) when (e.Code == "ActivityInventoryChanged") { return false; }
    }
}
