using AccountHub.Core;
using Xunit;

namespace AccountHub.Tests;

public sealed class InvitationAuthorityTests
{
    [Fact]
    public void PermissionInheritanceAndExplicitOverridesRespectNativeStatus()
    {
        Assert.False(InvitationAuthority.CanCreate(true, false, false, null));
        Assert.True(InvitationAuthority.CanCreate(true, false, true, null));
        Assert.False(InvitationAuthority.CanCreate(true, false, true, false));
        Assert.True(InvitationAuthority.CanCreate(true, false, false, true));
        Assert.True(InvitationAuthority.CanCreate(true, true, false, null));
        Assert.False(InvitationAuthority.CanCreate(true, true, true, false));
        Assert.False(InvitationAuthority.CanCreate(false, true, true, true));
    }

    [Fact]
    public void OnlyCurrentOwnerAdministratorCanChangeAdministratorPermission()
    {
        var owner = Guid.NewGuid(); var admin = Guid.NewGuid(); var user = Guid.NewGuid();
        Assert.True(InvitationAuthority.CanChangePermission(owner, true, true, owner, admin, true));
        Assert.False(InvitationAuthority.CanChangePermission(admin, true, true, owner, owner, true));
        Assert.False(InvitationAuthority.CanChangePermission(admin, true, true, owner, admin, true));
        Assert.True(InvitationAuthority.CanChangePermission(admin, true, true, owner, user, false));
        Assert.False(InvitationAuthority.CanChangePermission(owner, false, true, owner, admin, true));
        Assert.False(InvitationAuthority.CanChangePermission(owner, true, false, owner, user, false));
        Assert.False(InvitationAuthority.CanChangePermission(admin, true, true, null, admin, true));
    }

    [Fact]
    public void MandatoryApprovalOverridesProfileAndOtherwiseInheritsGlobal()
    {
        Assert.True(InvitationAuthority.RequiresApproval(true, false, false));
        Assert.True(InvitationAuthority.RequiresApproval(false, true, null));
        Assert.False(InvitationAuthority.RequiresApproval(false, true, false));
        Assert.True(InvitationAuthority.RequiresApproval(false, false, true));
        Assert.False(InvitationAuthority.RequiresApproval(false, false, null));
    }

    [Fact]
    public void OnlyAdministratorsCanChooseProfileAndOthersInherit()
    {
        var selected = Guid.NewGuid(); var assigned = Guid.NewGuid(); var global = Guid.NewGuid();
        Assert.Equal(selected, InvitationAuthority.EffectiveProfile(true, selected, assigned, global));
        Assert.Equal(assigned, InvitationAuthority.EffectiveProfile(false, null, assigned, global));
        Assert.Equal(global, InvitationAuthority.EffectiveProfile(false, null, null, global));
        Assert.Null(InvitationAuthority.EffectiveProfile(false, null, null, null));
        Assert.Throws<HubException>(() => InvitationAuthority.EffectiveProfile(false, selected, assigned, global));
        Assert.Throws<HubException>(() => InvitationAuthority.EffectiveProfile(true, Guid.Empty, assigned, global));
    }
}
