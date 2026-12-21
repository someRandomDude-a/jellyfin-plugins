# Notifications

## Setup and ownership

[Install Jellyfin Manager](../../README.md#installation-and-upgrades) and open
**Dashboard → Jellyfin Manager → Notifications**. This module owns the shared
inbox, preferences, Web Push and library observer. Discord delivery needs Bridge;
personal DMs need a verified Hub identity link and an administrator-configured route.
Library capture is opt-in and never announces an existing library on installation.
See [producer contracts](notification-producer-api.md) for developer integration.

## Personal categories and delivery modes

Open **bell → Settings**. Delivery controls show the effective choice for that
scope. Use the separate enable switch to mute or restore delivery.

| Delivery mode | What it does | Saved `importance` value |
| --- | --- | --- |
| Silent | Keeps notices in the inbox without popups or push. | `silent` |
| Low priority | Inbox only; takes precedence over Silent when library interests overlap. | `low` |
| Push | Keeps notices in the inbox and allows push on enabled devices. | `normal` |
| Important Push | Requests higher device delivery urgency and is the only mode that can show a Jellyfin popup. | `high` |

By default, new movies, new episodes and watch-party activity use Low priority;
routine account changes use Silent. Invitations and removal request updates use
Push. Security, bot, delivery and unconfirmed removal alerts use Important Push.

New Push and Important Push assignments require browser permission and enrollment
on that browser. Saved choices remain visible if permission or enrollment is
lost; you can still choose an inbox-only mode. The server requires device push
to be enabled and an enrolled device for the account when it saves a new Push
assignment. Device permission, sound, vibration and Do Not Disturb remain under
device control. Fresh Important Push notices can show a website popup at the
top right on desktop or at the top on mobile, for six seconds by default or the
type's configured positive duration.
Discord direct messages and signed webhooks use separate delivery settings.

**Notifications by topic** lists each category once under its app. Single-category
apps show their controls directly. Apps with multiple categories use a Categories
expander; muting the app preserves its saved category choices. Historical Account Hub library aliases
map to that same Notifications control; explicit Notifications values win.
Saved rules for absent producers remain under that producer's saved settings,
not in a duplicate muted-source list. The Inbox, History and Blocked tabs stay
visible while the list scrolls. Use **Mark all read** in Inbox, or open Settings
from the header. Back returns to the same position in the list. Blocked
retention still applies.
Changes save automatically; failed saves restore the confirmed choice. Unavailable
Discord controls are hidden when unavailable without erasing saved preferences. Parent opt-out
overrides child opt-in. These settings affect only the current account, not server
routes, other users, registered layouts or device-enrollment policy.

Personal event-type choices take precedence over library-category importance;
overlapping enabled library categories use the highest selected importance, then
type-family/plugin/global defaults apply. Muted categories cannot elevate notices.
Critical alerts remain in the inbox and can use Important Push on enrolled devices.

### Library interests

Under **Notifications by topic → Library updates**, choose Requested,
Watchlisted and Favorited independently. Only enabled child categories deliver
library updates, and the Library updates master must also be enabled. No enabled
children means no library-update delivery. Enabling a master never enables an
unselected child. There is no All additions option, implicit catch-all or automatic
aggregate when every child is selected. Selection is channel-scoped and each child
saves its own rule. The registering plugin declares the direct nesting.

Historical All additions preferences remain stored for integrity but are not
displayed or used to authorize delivery/importance. Existing child choices remain
effective; accounts that previously relied only on All additions must explicitly
enable the desired categories. Notices without stored requested/watchlisted/favorite
evidence cannot match these filters; no interest evidence is invented and events
are not reclassified or externally replayed. No persisted format is rewritten.
Each category keeps its enable switch and has a separate **Group** switch
immediately to its left. **Group** / **Enable** column labels share the
**Categories** expander row rather than taking another row. Grouping is enabled only when it is
supported by the registering producer. Personal source/type grouping choices
override historical app-level grouping defaults without rewriting stored events.
Plugins with no available grouping capability omit the Group column and switches;
unsupported individual categories likewise have no grouping control.

### Browser choice on first visit

When the administrator permits Push and the browser supports it, the first
authenticated visit offers **Allow web push** and **Not now**. Only choosing
**Allow web push** opens the browser's permission prompt. Administrators
set the plain-text **Push consent message** (1–1000 printable characters); its default
is “Would you like to allow us to send you push notifications? You can turn this off
at any time”. Choosing **Not now**, refusing, or dismissing the browser prompt
keeps Push off for this browser and account without changing saved delivery
choices. You can ask again with **Enable web push notifications** in bell
Settings. If permission was denied, first change it in the browser's site
settings; the device status in bell Settings shows when permission is blocked.
When the administrator disables Push, device Push controls, the first-visit offer
and unavailable-browser guidance are hidden. Both Push choices are unavailable
for new assignments.

- Watchlisted reads native `Likes`, including the accessible parent series for
  episodes. It does not mean played, favorited or guessed request ownership.
- Favorited reads `IsFavorite`; the persisted `category.library.favourite` key is
  retained. Notifications never modify either interest flag.
- Requested requires verified requester evidence. All categories still require
  current native media and collection access. A notice is hidden if that access
  is revoked. Classification is frozen at intake: changing an interest does not
  reclassify or replay old publications/deliveries.

### Open, read, hide and delete notices

Movie posters and episode thumbnails appear to the left of the title, summary
and time when artwork is available. Open the card to visit its destination.
Select a group heading to expand its list. In **Blocked**, open the media or
use **Review notification settings** when the notice has no destination.

Short notices whose full message appears on the card, such as routine movie or
episode arrivals, can become read as you scroll. The full message must pass
through view; opening the inbox or leaving a group collapsed doesn't mark its
notices read. Cards with extra text or actions behind **Details** stay unread
until you open them, follow a link or use an action. Opening a notice from a
device notification also marks it read.

Use **Mark read** or **Mark all read** to clear unread status explicitly. The
three-dot menu also offers **Hide**, **Mute category**, **Mute app** and
**Settings** where applicable. Settings opens the most specific available topic
for the notice. In **History** and **Blocked**, the menu offers **Delete
permanently**. Hiding or deleting a notice only affects your inbox.

Options menus use the browser's top layer where supported, with viewport-bounded
positioning and internal scrolling rather than clipping to the inbox. Older
browsers use fixed positioning. Inbox scrolling, viewport resizing and dismissal
close the menu without executing an action; keyboard Escape/navigation and
authorized menu refresh behavior remain supported. Inbox/menu scrollbars are
thin, theme-inherited and translucent rather than permanently prominent.

Settings reserve a small status line so routine save feedback does not insert
space above the controls. Muting a topic leaves its selected delivery mode
visible on the disabled control.
Only the field being saved receives pending greying/busy feedback. Sibling controls
are not dimmed during a category save, and unchanged importance option text/values
are not reset. Parent opt-out still disables dependent controls once confirmed.

Swipe right in **Inbox** to mark a notice read, or left to move it to
**History**. In **History** or **Blocked**, swipe either way to delete it
permanently. Choose **Undo** within half a second when moving a notice to
**History**, or within five seconds when marking it read or permanently deleting
it. The same timing applies to the row menu. Removal consent remains on the
explicit **Allow** and **Keep** controls.

## Administrator defaults and layouts

### Discord/webhook queued delivery

Queued deliveries recheck current native recipients/access and route Source/Type,
administrator-only policy, channel/mode and shared destination before transport.
Narrowing a route cancels no-longer-eligible queued work; an equivalent filter or
secret rotation alone does not invalidate it. Webhooks use the current secret and
network approvals while preserving the original delivery ID and body.

Discord outcomes distinguish proven pre-dispatch unavailability from uncertainty.
Missing/busy local Bridge admission and an explicit Bridge pre-effect unavailable
response may retry. Once the handler is called, timeout, lost/malformed replies,
unknown results and explicit uncertain outcomes stay held, not automatically or
manually retryable. Caller cancellation leaves the durable claim for conservative
lease-expiry handling. Bridge receipts are preserved; no resend is used to discover
an outcome. Other Bridge API operations keep their existing behavior.

Retryable external deliveries use six attempts total, exponential baseline delays
of `60 × 2^(attempt−1)` seconds with bounded additive jitter up to that baseline,
and a one-day maximum. A provider Retry-After is a minimum within that one-day
limit, rounded up to whole seconds. Uncertain work is never made retryable by this
schedule. The consolidated published-schema-1 → 2 upgrade holds historical failed
and terminal jobs, plus pending jobs retaining earlier error/attempt/lease evidence.
Published Retry could reset attempts, so zero attempts alone does not authorize
dispatch. Genuinely untouched pending jobs remain eligible. IDs, body snapshots,
remaining attempt evidence and existing terminal timestamps are retained; held
jobs cannot be manually retried. Already-upgraded development schema-2 stores are
not replayed through that migration or automatically repaired. No extra revision
or historical job reset is introduced.

### Browser-notification delivery attention

Browser-notification status reports pending jobs, jobs in flight or needing review,
and rejected/exhausted jobs. A durable claim precedes each device batch. An uncertain
or partially accepted batch is not automatically resent, even if some devices did
not receive a signal. Disabling/re-enabling Push does not clear attempted-job records.
Explicit rate-limit rejection can retry within bounded limits when no device accepted.
There is no automatic resend/reset action for uncertain work.
Read the inbox for the actual notification content and review provider settings for
future signals; do not republish old events or clear claims to force another wake.

Consolidated notification storage revision 2 retains older queued signals as uncertain where prior
dispatch cannot be proved; the inbox remains available. Preserve original stopped
storage and keys. Interim unmarked schema 2 and interim schema 3 are unsupported;
do not renumber them to force an upgrade. Do not downgrade this storage, edit claim states or use an old backup
to repeat an uncertain delivery. Physical-device delivery has not been certified.

Use **Dashboard → Jellyfin Manager → Notifications → Notification types**, grouped
by plugin and type. Search by plugin or event name. Each row has a server-wide
availability switch, inbox and Discord DM defaults, and a delivery mode.
**Save defaults** applies that row. Open **Preview & layout** for the card editor.
**Save layout** controls presentation, including **Important Push popup duration (seconds)**.
Stale saves require reload. Studio previews never publish events or send messages.
Existing defaults and personal choices keep their saved values.

Notification Studio supports bounded text/image/font layers, movement/resizing,
alignment, snapping, keyboard editing and undo/redo. These visual behaviours are
checked [manually](../dev/ui-checklist.md), not by release geometry gates. Invalid inputs
must still be rejected. Completing an older save cannot mark newer edits saved.
Only native authorized thumbnails/plain text and allowlisted styles are supported:
no arbitrary CSS, HTML, scripts or external image URLs. Layout changes cannot alter
recipients/actions or grant permissions. Existing custom layouts are not silently
rewritten; **Reset studio → Save layout** applies current defaults explicitly.

## Future library additions

Library observation retries recoverable startup/dependency failures with bounded
exponential backoff and jitter. Failed storage initialization is not cached forever;
only successful initialization is reused. Retry never clears claims, recreates
established missing tables/keys or replays uncertain sends. A store already marked
unusable at construction, incompatible data or missing original keys may still
require restoration of a consistent stopped storage set and a server restart.
Observation is not a historical library scan: items added while capture was
unavailable are not promised to be recovered automatically.

## Local audit viewing and export

The standalone Notifications settings page includes **Notifications audit** for
current elevated native administrators. Select **Newest audit records**, then
**Older audit records**, or export the current 25-record page as JSON/CSV. There
is no automatic full-history download. CSV cells are formula-escaped, and
credentials remain in request headers rather than download URLs.

The API is `GET /Notifications/api/v1/audit?before=0&limit=25` and
`POST /Notifications/api/v1/audit/export` with `{before,limit,format}` in its JSON
body. Limits are 1–100 records, with bounded record/page bytes; use `nextBefore`
for older pages. Both operations recheck current native administrator authority
and elevation. Ordinary users, API keys and foreign-origin requests are denied.

This reads Notifications' existing protected local audit history, including when
Account Hub is absent. When Hub forwarding is configured, domain events forwarded
to Hub remain there; this page does not merge or copy that ledger. A missing Hub
acknowledgment is still a failure, not a successful local fallback. Read failures
do not reset history or keys. No local audit schema or protected-record revision
is changed by this feature; the existing shipped unversioned local ledger is read
as a legacy format. Its per-record hashes do not prove whole-ledger completeness
or absence of rollback. An absent ledger can mean no local history and cannot by
itself prove that history was never removed.

## Library capture settings and scope recovery

If an upgrade reports that an older migration lost the selected-library scope,
library events stay disabled. As an administrator, review **Notifications → Library
events**, select the intended libraries, then explicitly enable/save. The upgrade
preserves history and uncertain sends; it does not infer the old selection or replay
events. Missing/corrupt saved scope instead requires restoration of consistent
original storage, not saving over the damage. Schema revision 2 cannot be read by
older plugin versions; do not downgrade enabled notification storage.

Under **Notifications → Library events**, enable future additions and choose
movies, episodes or both. These event types apply to every library you select.
Use the switches for individual libraries or enable **All libraries** to include
future libraries too. Clearing every library blocks saving. Select **Save library
events** to apply the changes. Only future physical additions are captured;
series/season containers and virtual missing episodes are excluded. Metadata settles
briefly before capture. Enabled users need native access, rechecked at publication,
inbox/count reads and personal delivery. Revoked access hides later reads; already
viewed or externally delivered content cannot be recalled.

When both destinations are off, no new notices/recipient lists are retained.
Discord-only capture never resolves/stores a private audience. Notifications alone
observes; Hub and Bridge do not create fallback observers. Native IDs deduplicate
capture within bounded retention, not forever. Unfinished/exhausted work remains
visible in health. Migration preserves IDs, choices and terminal/uncertain states;
oversized imports fail rather than pruning history to fit.

### Shared Discord announcements

In **Discord Bridge**, configure the bot/guild/approved channels; explicitly choose
libraries and announcement channels, acknowledge disclosure to all channel members,
then enable future episode/movie announcements. Channels must be allowlisted.
Announcements need no public Jellyfin URL; party links require trusted HTTPS.

Cards show the media title, episode details when applicable, a movie or episode
accent colour and the time added. **Share artwork with all channel members** is a
separate opt-in, off for existing settings. Bridge uploads a resized JPEG of the
current item's local primary artwork: a movie poster thumbnail or an episode
image. Missing, unsupported or oversized artwork falls back to text. The bot
needs Discord's **Attach Files** permission when artwork is enabled.

Cards omit requester and audience identities, native item/library IDs, file
paths, Jellyfin URLs and invitation links. Media text is escaped and mentions are
disabled. Approve libraries whose titles and, if enabled, pictures are suitable
for every channel member. Uploaded artwork is held by Discord.

Bridge rechecks current library membership and persists a claim before sending.
Interrupted/ambiguous sends remain uncertain and are not automatically replayed;
multi-channel delivery can be partial. Inspect Discord before manual intervention.

## Blocked history and restoration

Preference-suppressed published notices remain in a recipient-scoped **Blocked**
view, bounded by administrator retention/count settings. This does not purge
domain journals or native history. Enabling a category restores only eligible
retained rows after current access/preference checks and immutable event-ID matching.
It preserves row identity and marks them retroactive, without replaying Discord,
webhook, Push or popup deliveries. Restored actions need fresh domain projections.
Unread counts exclude blocked rows. This cannot invent events a producer never
published or grant access absent at publication.

## Browser Web Push

1. An administrator enables **Allow device push**. Optional **Enable push on
   permitted devices by default** applies only to devices without an explicit opt-out.
2. On HTTPS or browser-supported localhost, choose **Allow web push** in the
   first-visit offer or **Enable web push notifications** in bell Settings.
   Already-granted permission can enroll without another prompt.
3. Turning it off removes the authenticated subscription, unsubscribes and unregisters
   only this plugin's worker. Administrator disabling clears subscriptions/pending
   pushes; later enabling requires enrollment again.

Opt-outs are scoped to browser/server/account and persist across reloads; declining
the prompt also records opt-out. Unavailable local preference storage defaults
automatic enrollment off. Browser site settings must clear denied permission; the
plugin cannot do that or override OS policy. iOS/iPadOS may require a home-screen
web app. Physical-device/vendor delivery remains a manual check, not guaranteed.

Opt-out cleanup is automatic; there is no user/admin cleanup command. Local
unsubscribe precedes server I/O. Each attempt makes at most one scoped DELETE with
a 15-second network timeout; retries use jittered exponential backoff, three attempts
per burst then a 15-minute cooldown, and bounded Retry-After support (up to one day).
The version-1 schedule is persisted before I/O so reloads do not reset the budget.
These are idempotent cleanup retries, never delivery resends. A version-1 cleanup marker
retains only a hashed subscription ID (or a local-cleanup flag), scoped to server
and account, with no endpoint, keys or session token. Without browser storage it
survives only in the current page. Automatic cleanup resumes for the same authenticated
account/server when available; it cannot bypass expired authorization, fix a permanently
unavailable server or run while the browser is closed. Re-enrollment waits for cleanup. Local cleanup
failures are reported as incomplete, not confirmed device disable. Failed enrollment
leaves the switch Off; an ambiguous server response also requires cleanup before
another enrollment. Other devices and account preferences are unchanged. Administrator
Push disable still hides device controls; pending revocation can finish automatically.
The consent-message field is additive in the existing versioned configuration:
historical records without it deserialize to the default; keys and schema stay intact.

Push uses VAPID and standard RFC 8291 encryption of an opaque inbox-row ID. System
notifications resolve a useful plugin-labelled title and description through a
device-subscription proof, with current recipient/access/preferences checked on
the server. Relevant, currently visible native artwork is resized and embedded as
a JPEG image/icon, never fetched from an arbitrary producer URL. Missing artwork
keeps the description; failed lookups use safe generic text without retry storms.
No media content, native identities, URLs, actions or native session tokens go to
Push services. The worker holds no native login credentials. Titles, descriptions
and artwork may appear on the lock screen; the offer and device settings explain
this. Browsers/operating systems may show a large image, only an icon or no image.
See the [scoped content/proof contract](notification-producer-api.md#push-system-presentation).
On click, the worker focuses an existing same-server web tab or opens Jellyfin's
native web entry under its BaseUrl. The current authenticated account then resolves
the item and its current visibility. By default the menu opens, its related group
expands and the clicked item is highlighted/focused, even outside the first page.
An internally registering plugin may instead opt a type into its validated event
link; new-movie/new-episode notices use the media-details page. This is an internal
plugin developer option, not an administrator preference. Unavailable/expired or
other-account items give inbox guidance, not private content or a stale redirect.
Old payload-free signals still open the inbox but cannot identify an individual
item. An expiring tab-local navigation hint supports native sign-in continuation;
it contains no credentials and grants no access. Server URL
selection uses native proxy/public-address handling; only an origin identifies the
VAPID server. An HTTPS-form identifier does not configure real HTTPS for local HTTP.

Only supported public Mozilla/Google/Apple endpoints are accepted; private/custom
destinations, redirects and proxies are rejected, with DNS connections pinned.
Subscription secrets/VAPID keys use Notifications' persistent key ring. Enrollment
is authenticated/recipient-bound; delivery rechecks current access and preferences.
Dead subscriptions expire, logout/account changes unsubscribe, and bounded queues,
work/retries apply. The narrow `/Notifications/api/v1/notifications/push/` worker
scope never replaces Jellyfin's worker. Push never grants consent/approval.

## Validation and references

- `scripts/integration.mjs --plugins=notifications --library --packages=<packages>`
  checks isolated capture/access behaviour; provider/native Security checks are
  separate. Do not load production credentials or call these passes live delivery.
- [Manual UI checklist](../dev/ui-checklist.md) · [Testing](../dev/testing.md) · [Validation limits](../dev/review-status.md)
- [Plugin installation/migration](../../plugins/notifications/README.md) · [Discord](../dev/discord-suite-integration.md)
- [RFC 8030](https://www.rfc-editor.org/rfc/rfc8030) · [RFC 8292](https://www.rfc-editor.org/rfc/rfc8292)
