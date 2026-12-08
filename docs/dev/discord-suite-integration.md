# Discord Bridge integration

## Dependencies and setup

Install Discord Bridge from the [platform catalog](../../README.md#installation-and-upgrades)
and restart Jellyfin. Create a Discord application/bot and invite it with `bot` and
`applications.commands` scopes and only the required channel permissions. Configure
it in **Dashboard → Plugins → Discord Bridge**. Never disclose the bot token.

Generic transport works without Hub. Account commands require Account Hub's verified
identity provider; party commands additionally require Private SyncPlay. Notifications
owns shared notification routes. HTTPS public URLs are required for account/party
links, not plain library announcements. Discord Activities and embedded video are
removed; watch parties open the native Private SyncPlay invitation link.

## Overview and ownership

Discord Bridge owns the single bot connection and Discord transport. The other
plugins retain their native authorization, records and safety decisions.

| Owner | Integration |
| --- | --- |
| Notifications | Routes registered plugin events to approved channels or opted-in, currently linked users. Channel messages remain generic; DMs recheck native media access, account status, link and preferences. |
| Deletion Queue | Publishes consent/review/status notifications through Notifications. Discord does not approve, consent to or execute deletion. |
| Automatic Deletion Requests | Evaluates rules and submits through Deletion Queue. Its registered notices can use Notifications routes; Bridge does not evaluate rules or call Arr deletion APIs. |
| Account Hub | Owns verified Discord links, account recovery and invitations. Discord roles never grant Jellyfin access. |
| Private SyncPlay | Owns sessions, invitations, guest permissions and media authorization. Bridge requests an invite only for the verified user's real active device. |
| Library notifications | Notifications alone observes additions, owns private audience/configuration and forwards audience-free notices to Bridge's approved-channel outbox. No Hub or Bridge observer fallback. |

## Configuration

Bridge's **Discord permissions** editor uses per-action defaults and native-user
Allow/Deny/Inherit overrides. It does not use guild roles or delegate native admin
rights. Account invitation creation and guest invitations default to Deny.
Channel sharing defaults to Allow but saved administrator denials still win;
approved channels and native Hub/SyncPlay authority remain mandatory.
See [setup](../../plugins/discord-bridge/README.md).

Configure bot token, guild and approved channels in Discord Bridge. Configure
notification sources/categories and delivery routes in Notifications. Missing Hub
disables linked-account features, not generic channel delivery; missing SyncPlay
disables party features, not the bot. Bridge settings show the optional
Notifications integration separately.

**Test connection** performs a fresh authenticated Discord API read. It does
not post a message or test command registration, channel permissions or DM
delivery. Bot status and command registration remain separate from this test.

**Library announcements → Announcement embed** edits the JSON for shared movie
and episode cards. Movie and episode previews use example data. Template variables
expose only the announcement heading, media title, episode title, media type,
added time, and the optional attached image. Delivery still needs the configured
libraries, approved channels, and disclosure permissions. See the
[setup guide](../../plugins/discord-bridge/README.md#new-episodes-and-movies).

Bridge's public HTTPS URL is an optional override. With no override, party links
use Account Hub's administrator-configured public URL,
preserving BaseUrl. Resolution uses a framework-only optional delegate, not an
implementation reference, browser Host header or arbitrary forwarding header.
An invalid explicit override fails closed. Account linking/recovery continue to
use Hub's own configured URL; Bridge never rewrites it or native authentication.

Behind a reverse proxy, configure that proxy in **Jellyfin → Networking → Known
proxies** so native middleware can establish the original HTTPS scheme. Strict
same-origin account POSTs deliberately reject mismatched HTTP/HTTPS origins; do
not bypass this by trusting arbitrary forwarded headers or opening proxy ranges.
The disposable Cloudflare-tunnel harness trusts only `127.0.0.1`, its explicit
shared-network-namespace upstream. That setting is not applied to production.

Account commands include `/link`, `/unlink`, `/reset`, `/status` and the separately
administrator-delegated `/invite`. The global account-command switch is not an
invitation grant: Hub also checks the current native account/link, explicit
creator allowlist, default template, effective sign-in policy and persisted daily
limit. See [account management](../main/account-management.md). Account failures use fixed
privacy-safe guidance rather than forwarding provider errors. Request cancellation
and the bounded request deadline propagate to Hub; uncertain work is not replayed.

`/invite [uses] [expires-in-minutes]` creates account signup invitations. Discord
Bridge exposes defaults and maxima in its own settings; Hub independently enforces
its owner-side maxima, template/delegation and daily invitation quota. The tighter
ceiling wins. `/watchparty [user]` chooses the caller's most recently active native
device, posts the native link in the current approved channel by default, or DMs
the explicitly selected @user. Party use/expiry/guest defaults live in Bridge;
native party and guest permissions are never granted by those defaults.

Open Jellyfin on a real playback device before using `/watchparty`; the command
prefers an active playing session, then the most recently active device. Known
missing-device/provider or policy failures use fixed safe guidance. An ambiguous
invitation or delivery result is not automatically resent: inspect the selected
destination and native party before trying again.

Recovery-link possession alone cannot change a password. Hub requires this
browser's current native session for the linked target account, with its exact
token marked verified and not blocked by native Security. Configured native
bypasses count; there is no fresh-code prompt or independent factor-count gate.
Completion repeats authorization before claiming the reset or changing the
password. Missing/unreadable verification and unknown/locked account status block
completion irrespective of the administrator step-up mirror. There is no
signed-out recovery fallback; see [account management](../main/account-management.md).

Invoke commands inside the configured Discord guild. Recovery links are sent by
DM, but a bot DM or another guild is not an authorized command context. Those
contexts now receive explicit guidance rather than the ambiguous “unavailable or
already handled” response. Duplicate gateway events are ignored without sending
a competing response; the original durable claim owns dispatch and acknowledgment.
Completed/uncertain receipts remain consumed after restart. Admission uses SQLite's
statement-local `changes()` result rather than a provider aggregate row count.

## Delivery semantics

Notifications sends stable delivery IDs. Bridge now stores bounded durable
receipts containing only ID, SHA-256 payload fingerprint, state and creation time:
never message text, native credentials, recovery links or invitation tokens.
Completed delivery retries are acknowledged without another network send. Reusing
an ID for different content is rejected. Claimed/interrupted/uncertain sends are
not replayed automatically. Offline work does not consume a new receipt.

Message sends and interaction replies do not use the client's automatic
timeout/502 retries. Channel sends verify the exact approved channel and guild;
DMs verify the exact recipient. Shared library announcements recheck current
library scope before disclosing media. Optional artwork uses a bounded,
resized JPEG attachment in the same message as the card, with no Jellyfin URL.
An interrupted announcement claim is not resent to any of its channels.

Receipts are bounded at 100,000 and are not silently pruned into replayable IDs;
capacity exhaustion blocks new claimed delivery. Back up the Bridge database
with its original keys. Legacy requests without a delivery ID retain their old
contract, including owner-controlled secret delivery; this is not a claim of
provider-level exactly-once delivery for all Discord operations. Standalone
Notifications now preserves Bridge's permanent-versus-retryable error policy.

## Live acceptance

Human invitation testing requires separate owner approval after non-human gates.
The `--human-invitations` mode requires explicit interactive/live authorization and a
unique private readiness file. It checks actual handler outcomes (including an
over-limit rejection), the exact linked native identity and two completed signups
from a two-use/60-minute invite. Native channel/DM party redemption, third-use
denial and recipient privacy need explicit human confirmation; counters are not
substitutes. Never launch its server/tunnel merely to prepare for that later test.

### Disposable credentials

Live tests require explicit permission, a dedicated non-production bot/guild and
approved destinations. Store local test values only in the ignored root `.env`,
never in chat/source/artifacts. Ordinary tests do not load it. Use
`--live-discord --load-test-env`, not Node's conflicting `--env-file` spelling.

| Setting | Purpose |
| --- | --- |
| `DISCORD_TEST_BOT_TOKEN` | Dedicated bot token, not a user token/client secret/webhook |
| `DISCORD_TEST_GUILD_ID` | Owned test guild |
| `DISCORD_TEST_CHANNEL_ID` | Approved test channel |
| `DISCORD_TEST_RECIPIENT_ID` | Consenting guild member for optional DM checks |
| `DISCORD_LIVE_TESTS=true` | Explicit live-mode opt-in; authorization is still required |

Invite the bot with `bot`/`applications.commands`; grant only View Channel, Send
Messages, Embed Links and Read Message History in approved channels. No
Administrator, privileged member/message-content intents, user passwords or
personal Discord tokens. Live mode forbids `--keep`, withholds sensitive response
bodies/logs and removes credential-bearing fixture state, including failure paths.
Cleanup only owns the bot/time-window/invitation-prefix/fixture-URL scope; inspect
Discord manually if history/deletion fails. Never blindly replay ambiguous sends.

`--interactive-discord` requires live mode and a consenting recipient. A private
readiness file hands off human account/invitation checks; wait windows are bounded
by the runner. Use the real approved `/watchparty user:@user` and channel
`/watchparty` paths, not synthetic personal-account interactions. A generated
`--discord-tunnel` exposes only the newly owned disposable fixture through temporary
trusted HTTPS; it is mutually exclusive with an explicit public base URL. Never
point the tunnel at retained or production state. Human confirmation, not aggregate
command counters, establishes recipient/privacy/redemption outcomes.

No live Discord CI job is configured or required. Any future job must be manual,
trusted-branch-only and approved through a protected `discord-integration`
environment. Use an environment secret for the bot token and variables for IDs;
inject credentials only at the trusted step, never through arguments, job outputs
or PR-controlled scripts. Upload only allowlisted sanitized results, never `.env`,
databases, keys or raw HTTP/gateway/server logs. Rotate any exposed token promptly.

## References

- [Bridge setup](../../plugins/discord-bridge/README.md) · [Dependency matrix](../main/dependencies.md)
- [Account management](../main/account-management.md) · [Security/recovery](../main/security-recovery-integration.md)
- [Library disclosure and privacy](../main/notifications.md#shared-discord-announcements)
- [Current acceptance](review-status.md)
