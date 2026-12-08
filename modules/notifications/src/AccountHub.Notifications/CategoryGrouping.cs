using AccountHub.Api;
using Microsoft.Data.Sqlite;

namespace AccountHub.Notifications;

public sealed partial class NotificationStore
{
    // New independently versioned category-choice format. Existing source-level choices remain untouched.
    private static bool CategoryGroupingExists(SqliteConnection db)
    {
        var tables = Convert.ToInt32(Scalar(db, "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('notification_category_grouping_format','notification_category_grouping')"));
        if (tables == 0) return false;
        if (tables != 2 || Scalar(db, "SELECT count(*) FROM notification_category_grouping_format") != "1" || Scalar(db, "SELECT version FROM notification_category_grouping_format WHERE id=1") != "1")
            throw new NotificationException("unavailable", "Restore original category preferences or use a compatible plugin", 503);
        return true;
    }
    public NotificationCategoryGroupingPreference[] CategoryGroupingPreferences(Guid user) => Run(db =>
    {
        if (!CategoryGroupingExists(db)) return [];
        using var command = Command(db, "SELECT source,type,enabled FROM notification_category_grouping WHERE user_id=$0 LIMIT 1001", user);
        using var rows = command.ExecuteReader(); var result = new List<NotificationCategoryGroupingPreference>();
        while (rows.Read()) { if (result.Count == 1000 || rows.GetInt32(2) is not (0 or 1)) throw new NotificationException("unavailable", "Invalid category preferences", 503); result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetInt32(2) == 1)); }
        return result.ToArray();
    });
    public void SetCategoryGroupingPreference(Guid user, NotificationCategoryGroupingPreference preference) => Run(db =>
    {
        Validation.Require(user != Guid.Empty && preference.Source is { Length: > 0 and <= 100 } && preference.Type is { Length: > 0 and <= 100 }, "Invalid category grouping preference");
        using var tx = db.BeginTransaction(deferred: false);
        if (!CategoryGroupingExists(db)) Execute(db, "CREATE TABLE notification_category_grouping_format(id INTEGER PRIMARY KEY CHECK(id=1),version INTEGER NOT NULL); INSERT INTO notification_category_grouping_format VALUES(1,1); CREATE TABLE notification_category_grouping(user_id TEXT NOT NULL,source TEXT NOT NULL,type TEXT NOT NULL,enabled INTEGER NOT NULL CHECK(enabled IN (0,1)),PRIMARY KEY(user_id,source,type));");
        Execute(db, "DELETE FROM notification_category_grouping WHERE user_id=$0 AND source=$1 AND type=$2", user, preference.Source, preference.Type);
        if (preference.Enabled is { } enabled)
        {
            Validation.Require(Convert.ToInt32(Scalar(db, "SELECT count(*) FROM notification_category_grouping WHERE user_id=$0", user)) < 1000, "Too many category preferences");
            Validation.Require(Convert.ToInt32(Scalar(db, "SELECT count(*) FROM notification_category_grouping")) < 100000, "Category preference capacity reached");
            Execute(db, "INSERT INTO notification_category_grouping VALUES($0,$1,$2,$3)", user, preference.Source, preference.Type, enabled ? 1 : 0);
        }
        tx.Commit();
        SignalInbox(user);
        return 0;
    });
}
