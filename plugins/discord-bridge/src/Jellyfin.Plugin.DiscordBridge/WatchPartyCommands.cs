using Jellyfin.Plugin.PrivateSyncPlay.Api;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DiscordBridge;

public sealed class WatchPartyCommands(IServiceProvider services)
{
    internal static (int Uses, int Minutes, bool Guests) Options(Configuration settings, Guid user,
        int? uses, int? minutes, bool? guests, bool details)
    {
        var count = uses ?? settings.WatchPartyUses;
        var duration = minutes ?? settings.WatchPartyExpiryMinutes;
        var allowGuests = guests ?? settings.WatchPartyGuests;
        if (count < 1 || count > settings.WatchPartyUses || duration < 1 || duration > settings.WatchPartyExpiryMinutes)
            throw new AccountCommandException($"Choose 1–{settings.WatchPartyUses} uses and 1–{settings.WatchPartyExpiryMinutes} minutes.", "party_limits");
        if (!BridgePermissions.Permitted(settings,"party.invite",user) ||
            allowGuests && (!settings.WatchPartyGuests || !BridgePermissions.Permitted(settings,"party.guests",user)) ||
            details && !BridgePermissions.Permitted(settings,"party.details",user))
            throw AccountCommandException.FromCode("party_permission_denied");
        return (count,duration,allowGuests);
    }

    public async Task<WatchPartyInvitation> InviteAsync(Guid linkedUser, CancellationToken ct,
        int? uses = null, int? minutes = null, bool? guests = null, bool details = false)
    {
        var snapshot = services.GetRequiredService<BridgeStore>().Read(); var settings=snapshot.Settings;
        if (!settings.EnableWatchPartyCommands) throw AccountCommandException.FromCode("party_commands_disabled");
        var limits = Options(settings,linkedUser,uses,minutes,guests,details);
        var sessions = services.GetRequiredService<ISessionManager>().Sessions.Where(s => s.UserId == linkedUser && s.SessionControllers.Any(c=>c.IsSessionActive))
            .OrderByDescending(s => s.NowPlayingItem is not null).ThenByDescending(s=>s.LastActivityDate).ThenBy(s=>s.Id,StringComparer.Ordinal).ToArray();
        if (sessions.Length == 0) throw AccountCommandException.FromCode("active_device_required");
        var publicUrl=await BridgePublicUrl.ResolveAsync(services,settings,ct)??throw AccountCommandException.FromCode("party_public_url_required");
        var parties = services.GetRequiredService<IWatchPartyService>();
        if (!parties.IsAvailable) throw AccountCommandException.FromCode("party_provider_missing");
        var session = sessions[0];
        var expires = DateTimeOffset.UtcNow.AddMinutes(limits.Minutes);
        var options = new CreateInviteOptions(publicUrl, AllowGuests: limits.Guests, MaxUses: limits.Uses, ExpiresAt: expires);
        var playing = details ? session.NowPlayingItem : null;
        var title = playing?.Name;
        var position = TimeSpan.FromTicks(Math.Max(0, session.PlayState?.PositionTicks ?? 0));
        var current = await parties.GetCurrentPartyAsync(linkedUser, session.Id, ct);
        if (services.GetRequiredService<BridgeStore>().Read().Revision != snapshot.Revision || session.UserId != linkedUser)
            throw new UnauthorizedAccessException();
        var invite = current is null
            ? (await parties.CreatePartyWithInviteAsync(linkedUser, session.Id, new CreatePartyOptions("Watch party", WatchPartyVisibility.Private), options, ct)).Invite
            : await parties.CreateInviteAsync(linkedUser, session.Id, current.PartyId, options, ct);
        return new(invite.InviteUrl,snapshot.Revision,expires,limits.Uses,limits.Guests,title,position,
            () => session.UserId == linkedUser && session.SessionControllers.Any(c => c.IsSessionActive) &&
                (!details || playing?.Id == session.NowPlayingItem?.Id));
    }
}
public sealed record WatchPartyInvitation(Uri Url,long BridgeRevision,DateTimeOffset Expires,int Uses,bool Guests,
    string? Title,TimeSpan Position,Func<bool> StillCurrent);
