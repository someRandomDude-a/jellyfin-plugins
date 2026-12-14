using MediaBrowser.Controller.Session;

namespace Jellyfin.Plugin.DeletionQueue;

// Jellyfin may leave LastPlayedDate unchanged until a rewatch reaches its resume
// threshold. Use the native session while the exact item is still playing.
public sealed class LivePlaybackDates(ISessionManager sessions)
{
    internal Dictionary<(Guid ItemId, Guid UserId), DateTimeOffset> Read(IEnumerable<Guid> itemIds, DateTimeOffset now)
    {
        var items = itemIds.ToHashSet();
        var result = new Dictionary<(Guid, Guid), DateTimeOffset>();
        if (items.Count == 0) return result;
        var live = sessions.Sessions.Take(1025).ToArray();
        if (live.Length > 1024) throw new InvalidOperationException("Playback session capacity exceeded");
        foreach (var session in live)
        {
            // Require Jellyfin's resolved item to agree with the now-playing DTO.
            if (session.FullNowPlayingItem is not { } item || session.NowPlayingItem?.Id != item.Id ||
                !items.Contains(item.Id)) continue;
            var checkedIn = new DateTimeOffset(DateTime.SpecifyKind(session.LastPlaybackCheckIn, DateTimeKind.Utc));
            if (checkedIn == DateTimeOffset.MinValue) throw new InvalidOperationException("Playback session timestamp unavailable");
            // The session can check in after the evaluation sampled its clock.
            var played = checkedIn > now ? now : checkedIn;
            var additional = (session.AdditionalUsers ?? []).Take(33).ToArray();
            if (additional.Length > 32) throw new InvalidOperationException("Playback session participant capacity exceeded");
            foreach (var userId in additional.Select(user => user.UserId).Prepend(session.UserId))
            {
                var key = (item.Id, userId);
                if (userId != Guid.Empty && (!result.TryGetValue(key, out var previous) || played > previous))
                    result[key] = played;
            }
        }
        return result;
    }
}
