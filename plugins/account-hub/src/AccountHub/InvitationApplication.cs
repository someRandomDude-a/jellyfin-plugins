using System.Text.Json;
using AccountHub.Core;
using AccountHub.Groups;

namespace AccountHub;

/// <summary>Shared Web/Discord issuer. Native templates and policy are always resolved on the server.</summary>
public sealed class InvitationApplication(InvitationPolicyService policies, ProfileInvitationService invitations,
    GroupPolicyService groups, HubHost host)
{
    public Task<InvitationEffective> EffectiveAsync(Guid actor, InvitationPolicy settings, CancellationToken ct)
        => groups.WithInvitationTemplatesAsync(actor, null, (allowed, _) => Task.FromResult(policies.Effective(actor, settings, allowed)), ct);

    public async Task<InviteIssuance> CreateAsync(Guid actor, Guid command, long revision, Guid? selected,
        int? uses, int? expiry, string note, Func<CancellationToken, Task> authorize, CancellationToken ct)
    {
        if (!await host.LocalPasswordFlowsAllowedAsync(ct)) throw new HubException("password_login_disabled", "Local account creation is disabled");
        var settings = await policies.ReadAsync(ct) ?? throw new HubException("invite_setup_required", "Configure invitation profiles first");
        var effective = policies.Effective(actor, settings, false);
        var id = InvitationAuthority.EffectiveProfile(effective.Administrator, selected, effective.ProfileId, settings.DefaultProfileId);
        var profile = settings.Profiles.SingleOrDefault(p => p.Id == id) ?? throw new HubException("invite_profile_required", "Ask an administrator to assign an invitation profile");
        return await groups.WithInvitationTemplatesAsync(actor, profile.GroupId, (allowed, group) =>
        {
            if (!policies.Effective(actor, settings, allowed).Allowed) throw new HubException("forbidden", "Invitation creation is not allowed");
            var json = group?.PolicyJson ?? "{}";
            _ = Api.ManagedPolicy.Apply(new MediaBrowser.Model.Users.UserPolicy(), JsonSerializer.Deserialize<JsonElement>(json));
            var template = group is null ? new AccessTemplateSettings() : GroupPolicyStorage.Settings(group);
            return invitations.CreateAsync(actor, command, revision, selected, uses, expiry, json, profile.GroupId, note, authorize, ct,
                new(allowed, template.Seerr, template.SeerrAuthorizedBy));
        }, ct);
    }
}
