using Microsoft.Data.Sqlite;

namespace AccountHub.Notifications;

public sealed partial class NotificationStore
{
    // Only connected recipients have a cursor. All tabs for a recipient share
    // the same change signal and next expiry calculation under the store gate.
    internal sealed class InboxWatch
    {
        private long revision;
        internal int Subscribers;
        internal bool ExpiryKnown;
        internal long? Expires;
        internal long Revision => Interlocked.Read(ref revision);
        internal void Invalidate() => Interlocked.Increment(ref revision);
    }

    internal readonly record struct InboxObservation(long Revision, long? Expires);
    private readonly Dictionary<Guid, InboxWatch> inboxWatches = [];

    internal InboxWatch WatchInbox(Guid user)
    {
        lock (gate)
        {
            if (!inboxWatches.TryGetValue(user, out var watch))
                inboxWatches.Add(user, watch = new());
            watch.Subscribers++;
            return watch;
        }
    }

    internal void UnwatchInbox(Guid user)
    {
        lock (gate)
        {
            if (--inboxWatches[user].Subscribers == 0) inboxWatches.Remove(user);
        }
    }

    // The caller holds the store gate and has committed its changes. Every
    // subscriber sees the new revision without queuing work for slow sockets.
    private void SignalInbox(Guid user, bool expiryChanged = false)
    {
        if (!inboxWatches.TryGetValue(user, out var watch)) return;
        if (expiryChanged) watch.ExpiryKnown = false;
        watch.Invalidate();
    }

    private void SignalInboxSettings()
    {
        foreach (var user in inboxWatches.Keys) SignalInbox(user);
    }

    internal InboxObservation ObserveInbox(Guid user, InboxWatch watch)
    {
        lock (gate)
        {
            if (!watch.ExpiryKnown || watch.Expires <= Now)
                Run(c => { ArchiveViewed(c, user); return 0; });
            return new(watch.Revision, watch.Expires);
        }
    }

    private const string ViewedExpiry = """
        strftime('%s',json_extract(event,'$.firstViewedAt'))+3600*MIN(
            json_extract(event,'$.layout.expireAfterViewHours'),
            COALESCE((SELECT days*24 FROM nh_viewed_expiry WHERE user_id=nh_inbox.user_id),8760))
        """;
    private const string CanExpire = """
        user_id=$0 AND dismissed=0
        AND NOT EXISTS(SELECT 1 FROM nh_suppressed s WHERE s.id=nh_inbox.id)
        AND json_type(event,'$.layout.expireAfterViewHours')='integer'
        AND json_extract(event,'$.layout.expireAfterViewHours') BETWEEN 1 AND 8760
        """;

    private static long? NextInboxExpiry(SqliteConnection c, Guid user)
    {
        using var cmd = Command(c, $"SELECT MIN({ViewedExpiry}) FROM nh_inbox WHERE {CanExpire}", user);
        return cmd.ExecuteScalar() is long seconds ? seconds : null;
    }

    private void ArchiveViewed(SqliteConnection c, Guid user)
    {
        inboxWatches.TryGetValue(user, out var watch);
        var expires = watch is { ExpiryKnown: true } ? watch.Expires : NextInboxExpiry(c, user);
        var now = Now;
        if (expires <= now)
        {
            if (Execute(c, $"UPDATE nh_inbox SET dismissed=1,is_read=1 WHERE {CanExpire} AND {ViewedExpiry} <= $1", user, now) > 0)
                SignalInbox(user, expiryChanged: true);
            if (watch is not null) expires = NextInboxExpiry(c, user);
        }
        if (watch is null) return;
        watch.Expires = expires;
        watch.ExpiryKnown = true;
    }

    public int? ViewedExpiryDays(Guid user) => Run(c => ReadViewedExpiryDays(c, user));

    private static int? ReadViewedExpiryDays(SqliteConnection c, Guid user)
    {
        using var query = Command(c, "SELECT days FROM nh_viewed_expiry WHERE user_id=$0", user);
        return query.ExecuteScalar() is long days ? checked((int)days) : null;
    }

    public void SetViewedExpiryDays(Guid user, int? days)
    {
        Validation.Require(user != Guid.Empty && days is null or >= 1 and <= 7, "Choose one to seven days or use the default");
        Run(c =>
        {
            if (ReadViewedExpiryDays(c, user) == days) return 0;
            // Widening a personal interval cannot keep already-due entries active.
            ArchiveViewed(c, user);
            if (days is null) Execute(c, "DELETE FROM nh_viewed_expiry WHERE user_id=$0", user);
            else Execute(c, """
                INSERT INTO nh_viewed_expiry(user_id,days) VALUES($0,$1) ON CONFLICT(user_id) DO UPDATE SET days=excluded.days
                """, user, days);
            SignalInbox(user, expiryChanged: true);
            ArchiveViewed(c, user);
            return 0;
        });
    }
}
