using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.LibraryNotifications;

public static class LibraryVisibility
{
    public static bool Allows(User user, BaseItem item, IReadOnlyList<Guid> folders)
    {
        // Jellyfin 12.4's standalone check can skip folder filtering when the
        // top parent's path is empty. Require a current collection grant too.
        if (user.HasPermission(PermissionKind.IsDisabled) || folders.Count == 0) return false;
        var blocked = user.GetPreferenceValues<Guid>(PreferenceKind.BlockedMediaFolders);
        var allowed = blocked.Length > 0
            ? folders.Any(folder => !blocked.Contains(folder))
            : user.HasPermission(PermissionKind.EnableAllFolders) ||
                user.GetPreferenceValues<Guid>(PreferenceKind.EnabledFolders).Any(folders.Contains);
        return allowed && item.IsVisibleStandalone(user);
    }
}
