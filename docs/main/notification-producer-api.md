# Notification producer and host integration

## Declarative personal category controls

Registration can include optional `preferenceCategories`
(`NotificationPreferenceCategory`) alongside ordinary event `types`. Each declares
`type`, `name`, `defaultEnabled` for pseudo categories, `channels` (in-app/Discord),
and `disabledBy` keys from the same registration. Known, bounded, acyclic
relationships drive disabled controls while preserving personal choices. Ordinary
event-type delivery defaults still come from their registered `defaults`.

`GET .../notifications/categories` and `GET .../settings/notifications/types`
return `deliveryModes` (`value`, `label`, `description`) from the same server
definitions. Save the stable `value` in the existing `importance` field:
`silent` and `low` are inbox-only, `normal` permits standard push, and `high`
permits high-priority push. These modes do not configure Discord or webhook
routes. A personal rule with `importance: null` inherits. Producer `name` and
`trigger` are display text; keep the registered `type` key stable.

`parentType` optionally names a category in the same registration for nesting.
Parents must support the child's channels; unknown/self/cyclic nesting is rejected.
`aggregateChildren: true` declares a parent whose child selection first disables
the aggregate and whose complete child selection enables it again, per channel.
Aggregate children must remain selectable (do not also put their aggregate parent
in `disabledBy`). The bell serializes these bounded preference writes, narrowing
first, stops on failure and shows confirmed partial state. This is not an atomic
multi-rule API transaction; no automatic broadening or rollback is attempted after
failure. Existing producers without these optional declarations are unchanged.

Notifications itself now declares Requested/Watchlisted/Favorited directly beneath
Library updates, not an aggregate All additions category. The native library
delivery boundary requires explicit per-channel child opt-in plus the master gate;
historical All additions values and positive wildcard masters cannot supply that
opt-in. Generic aggregate declarations remain supported for other producers and
their compatibility fixtures; they are not the current library UI contract.

`groupable` requires the producer's existing `grouping` metadata contract. For
pseudo categories, `appliesTo` lists registered event types and optional
`matchMetadataKey`/`matchMetadataValue` scopes grouping to a comma-delimited
producer metadata value. Keys cannot contain secrets. The hub does not infer new
delivery/authorization semantics from arbitrary category labels; the producer
still owns event classification and live recipient/access authority.

Per-event/type-family grouping overrides applicable enabled, non-dominated pseudo
category choices; any explicit false among applicable pseudo choices keeps rows
separate. Historical source-level grouping remains the fallback. Missing grouping
metadata never invents a group, and critical alerts remain separate.

The personal categories endpoint exposes definitions and each category's scoped
grouping capability/choice. `PUT .../notifications/grouping/category` accepts
`{source,type,enabled}`; null clears the override. Current native recipient,
registration and administrator-type visibility checks apply server-side. Health
advertises `category-controls` and `category-grouping`. Older producers remain
usable without these optional declarations.

Category grouping uses a new independently versioned revision-1 format in
`notification_category_grouping_format` and `notification_category_grouping`.
Existing source-level choices, events, receipts and claims are not rewritten.
Partial/future category schemas fail safely instead of resetting choices.

## Dependencies and ownership

Use `shared/AccountHub.Api` and the current standalone Notifications plugin. The
SDK is framework-only and has no plugin identity; it does not require installing
Account Hub. The implementation in `modules/notifications` is a shared library,
not a second inbox/worker/bot. Do not embed a new Hub-owned `nh_*` database using
retired module-only setup instructions.

## Producer contract

Use `NotificationsClient`, lazy provider discovery and `Notifications.Api.1` with
the framework signature `Func<string,CancellationToken,Task<string>>`. Check
capabilities/readiness, not installation metadata alone. Portable registrations
declare source/types, recipient rules, layouts and allowed domain commands.
See the [plugin API examples](../../plugins/notifications/README.md#internal-plugin-interface).

Publish only after the domain change commits. Preserve event IDs and identical
payloads on retries; never substitute a request ID for an event ID. Conflicting
payloads for the same source/event are rejected. Do not assume arbitrary JSON
reordering produces the same receipt hash. Upsert uses a stable source-scoped
logical dedupe key and a new event ID for each change; replay does not change history.
Batches retain order and return per-event results that must each be inspected.

The v1 envelope contains `apiVersion`, `operation`, `requestId` and `payload`.
Supported operations include hello/health, registration, publish, publishBatch,
upsert and audit publication. Limits include 64 KiB/event, 256 KiB/request,
1–50 batch events and a default host audience bound of 1,000; larger audiences
are rejected rather than silently truncated. Registered sources/actions and
producer scopes constrain what can be published.

External producers use `Authorization: Bearer <producer-token>` on the producer
routes, not a Jellyfin administrator token. Administrator-only token issuance
returns credentials once; there is no credential readback. A producer cannot
impersonate native Security or acquire management/recipient access through a token.

### Internal exact inbox/Seen receipts

Standalone Notifications also registers the read-only framework delegate
`Notifications.InboxReceipt.1`, accessed through `NotificationsClient.InboxReceiptAsync`.
This is **not** a generic producer operation, HTTP route or producer-token capability.
It accepts `{version:1,source,eventId,userId}` and returns only version, status
(`created`/`unavailable`), `inboxCreatedAt` and optional `seenAt`. No notification
content, recipient directory, delivery state or native session/proof is returned.

The exact source/event/recipient must identify an unsuppressed inbox row; logical-key
duplicates and overwritten upserts do not prove another inbox was created. Current
enabled identity, administrator-only visibility and producer access are rechecked.
Native view timestamps are observations, never affirmative consent or device-display
evidence. Missing/unsupported capability has no fallback owner/inbox. Client reads
have a two-second deadline, bounded response and one in-flight call retained when a
provider ignores cancellation. Read-only receipt reconciliation cannot resend effects.

Deletion Requests commits frozen workflow intents before publication and counts a
distinct notice only after this receipt; publish acknowledgment alone may represent
preference suppression. Notices for one request/consent-block/recipient share native
Allow/Keep answers, scoped to request revision, target and current consent graph.
An unrelated reminder preserves the original scope; changed consent/user-selection
scope retains old answers without treating them as new consent. Historical unbound
requests are not automatically converted. Handler outcomes still do not authorize
removal in the incomplete consolidated implementation.

This trusted in-process delegate is not a sandbox against a malicious plugin; the
host's native recipient/access enforcement remains authoritative.

Account Hub's invitation decision controls are projected only for current
administrators while the saved approval details match the notice. Interactive
controls open the registered Web integration from the notification surface;
the generic notification action endpoint refuses them. Account Hub's own
decision endpoint checks the native administrator session, applicable fresh
verification, current revision and reviewed invitation snapshot. Approval returns
no credential. Hub queues a protected link and publishes a separate recipient-only
notice. The **View link once** operation checks the current native requester and
an active receipt for the exact inbox row, event and recipient. Hub atomically
erases the protected copy before returning the only browser disclosure. The
notification event, its history, and generic notification command responses
never carry the link. An exact receipt can include `activeInboxRowId` to exclude
hidden, suppressed or expired rows without changing historical receipt semantics.

### Push click destinations (internal plugin registration only)

`NotificationTypeDefinition.PushNavigation` is a developer registration policy,
**not an administrator setting**. Omit it (or use `"notification"`) to open the
notification menu, locate the current authorized inbox item, expand its related
group and highlight/focus that item, including an item outside the first page.

An internally registering plugin can explicitly opt a type into navigation:

```csharp
new NotificationTypeDefinition("request.available", "Media available", "Media becomes available",
    "explicit-users", new(), []) { PushNavigation = "link" }
```

Publish the destination in that event's existing `Link`, for example
`web/index.html#/details?id=<native-media-id>`. This lets the creating plugin choose
the relevant media/request page per event. The link must pass the normal link rules;
an absent link falls back to inbox highlighting. Built-in new-movie/new-episode
notifications opt into their media-details links. Existing types remain inbox-first.
External producer tokens cannot register/change this policy, and layout/default
preference editors do not provide a Push destination control.

Push carries only an RFC 8291-encrypted opaque inbox-row ID, not the URL, media
content, native identity or credentials. Clicking resolves
`GET notifications/{id}/open` under the current native session, recipient ownership,
role and current source/media access. That read projects the current registered
policy and link without writing inbox state or executing a command, consent or
approval. Expired and newly eligible blocked rows are projected as they would appear
after normal inbox maintenance; the ordinary inbox path retains that maintenance.
Opening does not mark the clicked item read. History items have no
projected commands. Missing/inaccessible items open the inbox
with unavailable guidance instead of navigating to a stale private destination.

### Push system presentation

The worker resolves the opaque row through `POST notifications/push/content`.
This is a narrowly scoped device read, not native-session authentication: SHA-256
of the subscription endpoint identifies the enrolled device; HMAC-SHA256 with its
existing 16-byte subscription auth key proves possession over the exact UTF-8
`jellyfin-push-content-v1\n<lowercase-row-guid>\n<unix-seconds>` message. Proofs
are accepted within 90 seconds of server time. The key is never sent or persisted
by the worker. Proofs travel only in a no-store POST body, never URLs, notification
data or provider payloads. Replays within that window can only repeat this read.
Device removal, Push disablement, disabled/deleted users, current administrator
status, recipient ownership, dismissed/blocked rows, current source/media access
and category/importance choices are enforced. Native/producer tokens alone cannot
authorize this endpoint. It exposes only bounded title/body/inline JPEG, no
audience, commands, snapshots, credentials, links or other inbox rows.

Every producer uses its existing registered/published title and description,
prefixed with a readable plugin name. Automatic Deletion Requests uses Queue's
proposal notifications rather than inventing another worker or removal authority.
Non-media account, Security, transport and party notices remain useful text-only
notifications; no unrelated media image is invented.

Optional `metadata.imageItemId` identifies **native Jellyfin artwork**, not a URL
or file path. The host independently checks current item visibility (including for
administrators), uses Jellyfin's image processor, and bounds input dimensions,
encoder concurrency, output size and resolution. Library movie/episode events
already provide this field; new Queue proposal/approval/playback notices do too.
Artwork is embedded as a JPEG data URI in `image` and `icon`, without remote
tracking fetches or native tokens. Browser/OS support controls whether a large
image, small icon or neither is displayed. Missing/unsupported art keeps the text;
lookup failures show a generic safe fallback with no automatic lookup retry.
Click resolution still requires the current native session described above.
Push opt-in/settings explain that content can appear on the lock screen.

## Host and command requirements

The host supplies current native user/admin existence and authorization, current
source/media access, verified DM identity, protected settings and durable audit
adapters. API keys, request-body user IDs and browser flags cannot substitute for
native-session identity. Missing access or command projectors fail closed.
No permissive production host implementation should replace missing dependencies.

Domain commands are allowlisted and projected live for each recipient. Mutation
requires current inbox ownership/access, command revision and snapshot; the domain
must recheck them atomically at its own boundary. Published events do not contain
precomputed private commands. A successful notification action is not a cross-store
transaction: preserve uncertain effects and native ownership rules.

Notifications management audit is independent; forwarding to a configured Hub audit
owner requires explicit durable accepted/duplicate acknowledgment. Framework-only
JSON/delegates must cross plugin load contexts, not DTO-typed implementation delegates.
Audit retention/checkpoint integrity remains the audit owner's responsibility.

## Delivery, privacy and retention

In-app notices and personal preferences remain recipient-scoped. Generic shared
administrator routes must not leak private user event content. Library announcements
use their separately consented media-only Bridge path; interest/requester/viewer
audiences must be removed before that shared boundary. Current role/access/link,
destination and preferences are rechecked before queued delivery.

Webhook connections pin validated DNS addresses, refuse redirects/proxies, retain
TLS checks and require explicit approval for HTTP/private destinations. Secret
readback is redacted; rotating a route uses the existing protected settings gate.
External delivery is not exactly-once; Bridge receipts distinguish duplicate,
retryable, terminal and uncertain outcomes. Do not blindly resend ambiguous work.

Presentation history defaults to 90 days (7–365); terminal delivery/dead-letter
retention is 30 days. Source/event and logical dedupe survive for a supported
400-day producer retry horizon. Security receipts/quarantine retain their independent
bounds and are never reinterpreted automatically after a mismatch. These bounds are
not infinite deduplication or event backfill guarantees.

Protected destinations and Push keys are not whole-database encryption. Back up the
owned database and original key ring consistently. Account Hub owns protected,
expiring invitation-delivery state and its durable claim, expiry/revocation and
secret erasure; Notifications does not issue invitations or replay their delivery.
Never include secret links or plaintext credentials in generic notices, audit or logs.

## Web integration

The standalone hosted-Web bootstrap owns one bell/settings view. Preserve BaseUrl,
native authenticated `ApiClient` handling, generation/navigation cleanup and text-only
rendering. Do not mount on login/challenge/invite/reset/link-token pages or hide another
plugin's controls without an explicit handoff. Native non-Web clients do not acquire
browser controls by installing a library. Domain fallback UI must not become a second
shared inbox/worker.

## References

- [Notifications installation/migration and API examples](../../plugins/notifications/README.md)
- [Categories, gestures, library capture and Push](notifications.md)
- [Security ingress](security-recovery-integration.md) · [Discord delivery](../dev/discord-suite-integration.md)
- [Storage](plugin-storage-recovery.md) · [Safety](safety-and-permissions.md)
