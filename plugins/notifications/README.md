# Notifications

## Dependencies and installation

[Install Jellyfin Manager](../../README.md#installation-and-upgrades) and open
**Dashboard → Jellyfin Manager → Notifications** for server settings.
Signed-in users configure their own categories through the bell's **Settings**.
Discord delivery needs a configured bot in **Discord**. Personal DMs also
require a verified account link in **Accounts**.

## First steps

1. Select **Send test notification** and open the Jellyfin notification bell.
2. Open the bell's **Settings** to choose which notices you receive.
3. In **Library events**, switch on future additions, choose movies or episodes
   and switch on the libraries to include. **All libraries** includes future
   libraries. Select **Save library events**. Members receive notices only for titles they
   can access and library categories they enabled.
4. To customize a card, open **Notification types**, choose a plugin and
   notification type, then open **Preview & layout → Notification Studio**. Examples are never sent.
5. To set up Discord or webhook delivery, use **Delivery routes**. Check
   **Diagnostics → Delivery history** if a notification does not arrive.

See [library setup](../../docs/main/notifications.md#future-library-additions) and
[notification defaults and layouts](../../docs/main/notifications.md#administrator-defaults-and-layouts).

## Upgrade and migration

Follow the [Manager upgrade guide](../../docs/main/manager-upgrade.md).
Keep the existing inbox, preferences and keys. Do not mix old and new DLLs.

Unknown schemas, missing keys and changed source data require
[storage recovery](../../docs/main/plugin-storage-recovery.md#notifications-extraction-and-held-deliveries).
Preserve checkpoints and delivery history. Never resend an uncertain delivery
based on an older backup.

## Verification

`pwsh -File scripts/test.ps1 -Plugin notifications` runs the notification backend,
frontend and migration tests. See [Manager testing](../../docs/dev/testing.md)
for installed checks.

## Optional Web Push and live updates

Administrators enable **Allow device push** and optionally **Enable push on permitted devices by default**. Devices enroll through bell Settings on HTTPS/localhost, respecting opt-out and browser permission. See [setup, privacy and limitations](../../docs/main/notifications.md#browser-web-push).

Open pages also receive content-free socket invalidations using short-lived single-use grants, with native reauthentication and polling fallback. Native session tokens never appear in socket URLs. Actual browser-vendor-to-device Push delivery remains subject to OS/browser support and has not been physically certified by the local fixtures.

Notification layouts can optionally archive after the first server-recorded view (`ExpireAfterViewHours`, 1–8760). Repeated views do not renew the clock; History retains archived rows without executable commands. Library additions require explicitly enabled Requested, Watchlisted or Favorited children under Library updates, with the master also enabled; no selected children means no delivery. Historical All additions preferences remain stored but do not authorize delivery. Native-authorized cached thumbnails are supported; private interest/requester audiences are never forwarded to shared Discord channels.

Personal category switches and delivery modes apply only to the signed-in account. Eligible muted history can return without replaying delivery; native permissions still apply. Removal consent gestures use current domain revisions/snapshots and never bypass approval/delay. See [categories, gestures and blocked history](../../docs/main/notifications.md).

## Compact inbox and producer presentation

### Updating an existing notification

Use `NotificationsClient.UpsertAsync(entry)` or operation `notifications.upsert` in the v1 JSON envelope (including `/Notifications/api/v1/producer/notifications` with the usual producer credential). Supply a stable, source-scoped `DedupeKey` for the logical thread, and a new `EventId` for each change. Retries reuse their event ID and identical payload. `ReadyForUpsertAsync` checks operation support.

Upsert preserves each recipient's inbox row ID, replaces its content, moves it to the top and restores unread/undismissed state. Recipient existence, preferences, registered types/actions, access callbacks and producer scopes are rechecked on new changes. Older occurred-at values cannot replace newer content. Replayed events remain idempotent. Separate security events should continue using normal Publish; its existing deduplication behavior is unchanged. Updates do not edit or resend already-issued Discord/webhook messages. Deletion Queue uses one logical update thread per removal request; existing historical rows are not destructively migrated or deleted.

The inbox uses compact expandable rows and loads older pages as you scroll (with a keyboard-accessible load-more fallback). Expanded text is plain text, not HTML. Producers can optionally supply `details` (up to 8,000 characters) and up to five `actions`, each with `label`, a validated `link`, and a `size` of `compact` (default) or `normal`. No executable action, arbitrary CSS or client-side permission grant is supported. A link still requires native authorization at its destination. Omitted presentation fields are not serialized, preserving legacy event hashes.

Routine UI feedback does not automatically open the menu. Transient client feedback is account-bound, never persisted and cleared at authentication/account boundaries. Consent, destructive operations and security confirmation remain explicit. Administrator events require the administrator producer scope, resolve recipients through the host, and are filtered again on reads/counts/delivery after demotion. Deletion Queue request notices additionally recheck live native media access through the owning plugin; missing ownership adapters fail closed.

Arbitrary rich-media embeds and audio remain out of scope; native library thumbnails and bounded opt-in toasts are supported. This work does not certify real Discord delivery or the owner's Enhanced right-click markup.

## Internal plugin interface

### Inline domain commands and short notices

`NotificationTypeDefinition.Commands` declares an allowlist of command IDs. `RegisterNotificationCommands(source, factory)` registers a framework-only delegate receiving `(nativeUserId, immutableEventJson, commandRequestJsonOrNull, cancellationToken)`. A null request projects current, per-user `NotificationCommand` controls (label, selected state, revision and snapshot); a request invokes a declared command after Notifications verifies inbox ownership, current access and the projected revision/snapshot. The producer must recheck live domain permissions and snapshot/revision atomically during mutation. Commands are not executable HTML, producer-supplied URLs or administrator-authored scripts. A failed projector leaves the notice readable and exposes no mutating controls.

Deletion Queue uses this for inline **Allow / Keep / Undo**, with Undo offered only to the owner. Selections use green/red tints and accessible pressed state; no request modal is opened by these controls. `KeepNavigationActions` allows a type to retain navigation alongside commands, as used by playback-reset notices with **View request / Cancel request**. Published events cannot contain precomputed per-recipient commands.

Layout overrides include an optional bounded plain-text `MessageTemplate` (`{media}` and `{days}` substitutions) and `ToastSeconds` (0–10; 0 disables). Only fresh unread opted-in notices create a short, non-modal toast; historical rows stay in the inbox. Toast timers pause during hover/focus. The desktop menu is capped at half the viewport height and aligned to the right edge; compact single-line titles/excerpts expand through Details when needed.

The original navigation/layout registration contract below remains supported. Arbitrary executable commands or rich media remain out of scope.

The portable SDK currently lives in `AccountHub.Api` for binary compatibility; it does **not** require the Account Hub plugin. `NotificationsClient` publishes through `Notifications.Api.1`. Plugins can register types during service registration:

```csharp
services.RegisterNotificationTypes(new NotificationRegistration("example-plugin", "1", [
    new("request.updated", "Request updates", "A request changes", "explicit-users",
        new NotificationLayout("compact", 140, true),
        [new NotificationActionDefinition("Review request", "compact")]),
    new("system.alert", "Administrator alerts", "A service needs attention", "administrators",
        new NotificationLayout("standard", 180, true), [])
]));
```

Registering describes the producer's triggers; it does not execute code, create arbitrary timers or subscribe to Jellyfin events automatically. The producer still owns when its domain event fires. Publish a `NotificationEvent` with the matching source/type through `NotificationsClient.PublishAsync` (or `PublishRequiredAsync` when an acknowledged result is required). Dynamic registration is also available through `RegisterAsync`. Registration uses only framework JSON/delegates across plugin load contexts. New plugin sources need no hard-coded Notifications change. Existing legacy publication remains compatible when no type catalog exists; registered sources must use declared types and actions.

For Push clicks, an internal producer can set `PushNavigation = "link"` on a type
and provide each event's validated `Link` (for example the native media-details
route). Omitting it opens and highlights the notification in the inbox. This is
producer registration, not an administrator preference; current recipient/source
access is rechecked before navigation. See the [producer contract](../../docs/main/notification-producer-api.md#push-click-destinations-internal-plugin-registration-only).

Recipient rules are `explicit-users` (producer supplies exact native user IDs), `administrators` (empty audience; Notifications resolves current administrators), or `event` (a compatibility type may support either, with normal producer scopes still enforced). A definition cannot turn a user event into an administrator event or vice versa. Private user content is not automatically copied to administrators. Use a separately declared sanitized administrator alert instead. Discord Bridge now reports sanitized connection/command-registration failures this way, with throttling and daily/configuration deduplication.

For domain-specific permissions, register `RegisterNotificationAccess(source, factory)`. The returned framework delegate receives `(nativeUserId, eventJson, cancellationToken)` and must check live domain/native visibility. Do not trust a client-supplied username, title or role. Deletion Queue implements this for removal request notices. Normal authorization, current administrator checks and native library notification checks remain authoritative.

Administrators use **Notifications → Notification types** to edit defaults and
layouts. These settings do not grant access to more recipients or change their
permissions. Configure administrator Discord or webhook routing under **Delivery routes**.

The menu groups effective High-importance notices under **Important**, other recent notices under **Other**, and notices at least seven days old under **Older**. Exact localized timestamps appear on hover/accessibility labels alongside relative time. Primary notification links open the source; registered actions remain inline, with Hide/read/source-mute options in the per-row menu. Noncritical administrator notices can be muted; critical alerts remain mandatory and High.

## References

- [Installation and dependency matrix](../../docs/main/dependencies.md)
- [Preferences, consent gestures, library capture and Push](../../docs/main/notifications.md)
- [Manual UI checklist](../../docs/dev/ui-checklist.md) · [Current evidence](../../docs/dev/review-status.md)
