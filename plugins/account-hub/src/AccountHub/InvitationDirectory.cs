using AccountHub.Core;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;

namespace AccountHub;

public sealed class InvitationDirectory(IUserManager users) : IInvitationDirectory
{
    public InvitationNativeUser? Find(Guid id)
    {
        var user = users.GetUserById(id);
        return user is null ? null : new(id, !user.HasPermission(PermissionKind.IsDisabled), user.HasPermission(PermissionKind.IsAdministrator));
    }
}
