# Jellyfin Manager · Discord

Use one Discord bot for library announcements, notification delivery and optional
account and watch-party commands.

## Dependencies and installation

Use the [Manager repository manifest](../../README.md#installation-and-upgrades).
Account commands use verified account links. Party commands additionally
require access to Watch parties. Notifications owns shared delivery
routes. A Discord application/bot and the selected guild/channel permissions are
required for Discord features; secrets must never be pasted into reports.

## Setup and features

1. Install Jellyfin Manager and restart Jellyfin.
2. Create a bot in the [Discord Developer Portal](https://discord.com/developers/applications).
   Invite it to your Discord server with `bot` and `applications.commands`. Allow
   it to view and send messages only in the channels you want it to use.
3. In **Dashboard → Jellyfin Manager → Discord**, enter the server ID, approved
   channel IDs and bot token. To copy IDs in Discord, turn on **Developer Mode**
   under **Advanced**, then right-click the server or channel.
4. Turn on **Enable bot**, save, and use **Test connection**. The test checks the
   saved connection without posting a message. Leave the token field blank when
   saving unrelated edits; **Remove saved bot token** deletes it.

Commands: `/help [topic]`, `/link`, `/verify-signup`, `/unlink confirm:true`, `/reset`, `/status`, `/invite [uses] [expires-in-minutes] [profile-id] [user]`, `/watchparty [user] [uses] [expires-in-minutes] [guests] [share-playback]`.

Choose **My account**, **Signup invitations** or **Watch parties** in `/help`
to narrow the private reply. Help lists server commands, including commands
enabled for individual accounts. Jellyfin checks access when you use them.
For `/link`, choose **Review accounts** within five minutes and verify both
identities before confirming. Keep the button link private.

The bot replaces its command list in the configured server when it connects.
Use a dedicated Discord application. Disabled commands are omitted unless an
account override allows them. Help and signup verification use server defaults
because they can run before linking. Signup DMs require separate permission;
approval requests have no sendable link until approved.

**Discord permissions** provides per-action defaults and searchable native-user
Allow/Deny/Inherit overrides. It controls account commands, delegated invitation
creation, party/guest invitations and DM/channel sharing. Account invitations and
guest invitations default to Deny; channel sharing defaults to Allow, subject to
approved channels and preserved administrator overrides. All edits remain drafts until
Save; resetting a user's policy restores inheritance, not native permissions or
consent. Saved overrides for unavailable users remain visible and are not silently
deleted. At most 100 explicit user policies are supported; the selector shows the
first 500 native users plus saved overrides. No Discord-role grants are supported.

Allow never bypasses Hub invitation delegation/quotas or verified-session recovery,
native library access, SyncPlay guest policy or channel approval.
Initial link challenges do not prove identity; final linking enforces the signed-in
native user's policy. Discord Activities and embedded playback are removed.
Account signup defaults/maxima and party use/expiry/guest defaults have separate
sections in Bridge's own settings. Hub retains additional signup-owner ceilings,
creator delegation, templates and quotas.

Watch-party links need a public HTTPS Jellyfin URL, including any path such as
`/jellyfin`. Set it in **Invitation settings**, or leave it blank to use the
public URL configured in Account Hub. Configure other plugin delivery routes
in **Notifications**.

`/watchparty` requires a verified enabled Jellyfin account and prefers an active
playback device. The join button goes to the approved channel or, with `user`,
to the selected recipient by DM. Anyone receiving the link may try to redeem it
under native policy. Defaults are one join, 30 minutes and no guests. Inviters
can reduce these limits. Sharing a title and playback position requires both
permission and `share-playback:true`. Only the selected DM recipient can be
mentioned. Channel invitations never ping users or roles.

## New episodes and movies

Library announcements require Notifications, not Hub, and are disabled by default. Select libraries and approved channels, then acknowledge disclosure. Enable **Share artwork with all channel members** to add posters and episode images. The bot needs **Attach Files** in those channels. See [privacy and uncertainty limits](../../docs/main/notifications.md#shared-discord-announcements).

Open **Library announcements → Announcement embed** to preview the default card.
Choose **Load example**, edit the JSON, then preview it with a movie or episode.
The **JSON fields and variables** section lists every supported key. Save settings
to use the draft for future announcements; **Use default** clears it. A preview
never contacts Discord. If real media text exceeds the embed limits, that
announcement uses the default card.

## Recovery and limitations

Back up `plugins/configurations/DiscordBridge/discord-bridge.db` and its original `keys` directory together while Jellyfin is stopped. Wrong/missing credential keys fail closed. Interaction claims survive restart and uncertain actions are not automatically replayed.

Discord may reject DMs due to recipient privacy settings. Delivery failure does not prove an invitation was never created; inspect the native party before requesting another. See [validation limits](../../docs/dev/review-status.md) before live use.

## References

- [Full configuration and delivery contract](../../docs/dev/discord-suite-integration.md)
- [Account commands and recovery](../../docs/main/account-management.md)
- [Library privacy](../../docs/main/notifications.md#shared-discord-announcements)
- [Route authorization trace](../../docs/dev/route-authorization-review.md)
- [Current verification](../../docs/dev/review-status.md)
