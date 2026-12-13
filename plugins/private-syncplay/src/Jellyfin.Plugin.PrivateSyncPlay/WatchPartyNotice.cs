namespace Jellyfin.Plugin.PrivateSyncPlay;

public static class WatchPartyNotice
{
    internal static bool ConfirmedInPlace(string type) => type is "party.created" or "party.invite.created" or "party.invite.revoked";

    public static (string Title,string Body) Text(string type,string? guestLabel=null,string? reason=null)
    {
        var guest=new string((guestLabel??"A guest").Where(c=>!char.IsControl(c)).Take(80).ToArray());
        if(string.IsNullOrWhiteSpace(guest))guest="A guest";
        return type switch {
            "party.created" => ("Watch party created","Your private watch party is ready. Start playback and use the SyncPlay menu to invite viewers."),
            "party.started" => ("Watch party started","Open SyncPlay to join playback."),
            "party.ended" => ("Watch party ended","Guest access for this party has ended."),
            "party.invite.created" => ("Watch-party invitation created","A new invitation was issued for your party. Only its configured uses, expiry and native access permissions apply."),
            "party.invite.revoked" => ("Watch-party invitation revoked","An invitation was revoked. It can no longer admit viewers, and guest access associated with it has ended."),
            "party.guest.joined" => ("Guest joined your watch party",guest+" joined the party."),
            "party.guest.left" => ("Guest left your watch party",guest+(reason=="lease_ended"?" disconnected when their guest session expired.":reason=="switched_party"?" switched to another party.":reason=="party_ended"?" disconnected when the party ended.":" left the party.")),
            "party.guest.revoked" => ("Guest access ended",guest+" can no longer join this watch party."),
            "party.moderation" => ("Watch-party permissions changed","Open SyncPlay to review viewer access and playback controls."),
            "party.settings.changed" => ("Watch-party settings changed","Open Private SyncPlay settings to review the changes."),
            _ => ("Watch-party activity","Your watch party changed. Open SyncPlay to review its current participants, invitation access and playback state.")
        };
    }
}
