namespace AccountHub.Core;

/// <summary>Pure policy decisions; callers must obtain current native identities and persisted settings.</summary>
public static class InvitationAuthority
{
    public static bool CanCreate(bool enabled, bool administrator, bool globalDefault, bool? individual)
        => enabled && (individual ?? (administrator || globalDefault));

    public static bool CanChangePermission(Guid actor, bool actorEnabled, bool actorAdministrator,
        Guid? owner, Guid target, bool targetAdministrator)
        => actor != Guid.Empty && target != Guid.Empty && actorEnabled && actorAdministrator
           && (!targetAdministrator || owner is { } ownerId && ownerId != Guid.Empty && actor == ownerId);

    public static bool RequiresApproval(bool mandatory, bool globalDefault, bool? profileOverride)
        => mandatory || (profileOverride ?? globalDefault);

    public static Guid? EffectiveProfile(bool administrator, Guid? selected, Guid? assigned, Guid? globalDefault)
    {
        if (selected == Guid.Empty || assigned == Guid.Empty || globalDefault == Guid.Empty)
            throw new HubException("invalid_request", "Invalid invitation profile");
        if (!administrator && selected is not null)
            throw new HubException("forbidden", "Only administrators may select an invitation profile");
        return administrator && selected is not null ? selected : assigned ?? globalDefault;
    }
}
