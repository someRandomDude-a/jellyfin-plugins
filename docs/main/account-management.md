# Accounts

## My account

Open the Jellyfin user menu → **My account**. When allowed, changing the
username changes both the display and sign-in name. The native account ID
and history stay with the account. Invalid and duplicate names have the
same response.

Administrators: open **Accounts → Settings → My account**. Username changes
and security email are independent and off by default.

1. Save the public HTTPS Jellyfin URL, including its base path.
2. Enable security email. Enter the SMTP hostname, sender, username and
   password. Choose TLS (465) or required STARTTLS (587). Use a publicly
   resolvable server with a trusted certificate and SMTP AUTH over TLS.
   Manager prefers PLAIN and supports LOGIN when PLAIN is unavailable.
3. Choose whether the recipient can confirm an email address while signed
   out. Save to check authentication and envelope sender acceptance.
   This does not test inbox delivery. Disabling mail clears the SMTP password.

Members can add an optional email at signup or in **My account**. An
administrator can send a confirmation from **Accounts → People → Security
email**. The most recent confirmation expires after 30 minutes. Saving
account options invalidates pending confirmations. The existing address
remains active until the new one confirms, then receives a change notice.

The verified address is for account security only. Members can request a
2FA status and setup link or a five-minute password reset link. Setup and
password changes stay with Jellyfin and Security. By default, completing a
reset requires the same account's verified session in that browser.
**Allow members to reset passwords by email while signed out** is a separate
opt-in. On the sign-in screen choose **Reset password by email** and enter
the verified address. The response does not disclose whether the address
matched. Shared addresses cannot identify a single account. Requests are
limited to five per client IP and 30 overall per minute, with at most one
anonymous reset email per account every five minutes. Anyone who
obtains that link can use it once within five minutes, even in another
browser. Keep the mailbox private. Changing the verified address or saving
mail settings withdraws this permission for outstanding links. Administrator
and Discord links always require a verified session. Native lockouts and
second factors still apply. No factor secrets or recovery codes are emailed.
Status alerts depend on observing a change in native Security. Changes
outside the signed-in flow may only be detected when My account next opens.

## Dependencies and setup

[Install Jellyfin Manager](../../README.md#installation-and-upgrades) and open
**Dashboard → Jellyfin Manager → Accounts** with a native administrator session.
Notifications supplies the shared inbox; Discord Bridge is needed only for Discord
delivery/commands. Supported native Security is required for its factor/session
workflows; Seerr lifecycle features require a configured Seerr connection.

## Overview

Hub provides account onboarding, access templates, managed policy changes, audit
and verified identities. It does not replace native authentication, grant removal
consent through templates or own other plugins' administration screens.

## Access and invitations

### Invitation permissions and profiles

In **Invitation settings**, the first native
administrator confirms that they are the server owner. The owner alone can change
administrators' invitation permissions; all administrators can manage ordinary
users and profiles. There is no automatic owner reassignment if the owner becomes
unavailable.

Saving the policy enables shared Web/Discord profile-based issuance. Ordinary
users inherit invitation permission from their access template unless they have
an individual override. Administrators start allowed. Each user has one assigned
profile or inherits the global default. Profiles define uses, expiry, daily
limits, an access template, and optional Discord verification. The template defines
Jellyfin permissions and optional Seerr permissions and quotas. Only administrators
may choose another profile when creating an invitation.

Approval has a global default and a profile override; **mandatory approval** forces
all profiles to request approval. Expand **Details** on an **Invitation request**
to see the creator, creation date, expiry, maximum uses and access template.
Administrators can use **✓ Accept** or **× Reject** there. Selecting the notice opens and
highlights the exact request in Account Hub. Pending requests remain available
in Account Hub if Notifications is unavailable.
Approval never shows a signup link to the reviewer. The requester opens
**Notifications → Signup link ready → Details → View link once** and copies it
before closing. If needed, **My invitations → Get new link** invalidates the old
link and sends a fresh one to the requester's inbox. These links require
Notifications. If it is temporarily unavailable, approval is saved and an
unexpired link is queued for the requester.

Open **My invitations** in the Jellyfin Web profile menu to manage your own
invites without leaving the page. Administrators can also open **Pending
approvals** inside that dialog; profile and permission settings remain in the
dashboard. If a skin does not expose the supported profile menu, open
`/AccountHub/invitations` directly. Discord `/invite` also uses the Hub policy; Bridge's
command permissions and tighter transport limits still apply. The optional
`profile-id` command argument is restricted by Hub to current native admins.

When a profile requires Discord, the invitee verifies a private code with
`/verify-signup` and explicitly reviews the displayed Discord ID before signup.
Temporarily unavailable or incompatible Bridge blocks verification. An absent or
explicitly disabled Bridge temporarily bypasses that requirement without erasing
the profile setting. Seerr unavailability does not block native signup: the
approved intent stays queued and uses the configured API key when available.
Uncertain effects or invalidated authorizers require administrator review, never
blind retries.

Published invitations keep their saved access, approval and reservations. Until
the new policy is explicitly saved, the legacy invitation defaults below remain
active. See [implementation and validation boundaries](../dev/account-hub-invitation-design.md).

- **People → Edit access** opens a per-person modal without leaving People. Playback, remote access, downloads, libraries and rating appear first; expand **All additional Jellyfin access settings** for transcoding/remuxing, session limits, login visibility, all-device/channel access, conversion, sharing, live TV, collection/subtitle/lyric management, remote/shared-device control and preference access. **Seerr account, permissions and quotas** is another expandable section in that same modal. Search, enable/disable, revocation and Discord unlink remain separate account actions. Bulk editing selects up to 100 non-administrators and changes only explicitly selected fields; Seerr identities are edited one person at a time. Preview before applying; draft edits invalidate preview. Rollback snapshots remain. Administrator status, authentication/factors, native media deletion and removal consent are not generic access fields.
- **Access templates** manages shared permissions, assignments, overrides, and rollback. Each person has at most one template. Edits queue updates for current members; individual Jellyfin overrides still take priority. Use **Members** to check queued or blocked updates. Read-only drift checks do not overwrite native changes. New manual assignments still have a separate review-and-apply step for Jellyfin access.
- **Import from user** in the template editor copies supported Jellyfin permissions and verified Seerr permissions and quotas. The invitation owner cannot join a template or be an import source. A different administrator may be a source for the supported settings. Templates exclude administrator status, passwords, authentication providers, linked identities and 2FA. Supported Jellyfin fields: playback, remote access, downloading, transcoding, remuxing, session limit, library access and parental rating.
- **Settings** holds the public URL and Seerr connection. **Security** holds Jellyfin Security and Hub security settings. **Audit → Retention settings** controls how long audit history is kept.
- **Invitations** starts with the creation form, followed by **Pending approvals** and the paginated **Current** and **Archived** lists. Expand **Closed invitations** to review or archive a denied, expired, revoked or used-up invitation. Archiving revokes the link. Archives are deleted after 90 days when the archive date is known and no unresolved provisioning or delivery remains. Link rotation invalidates the previous link; credentials are disclosed once.
- **Invitation settings** lists profiles in a table. Open a profile to edit all its settings and choose, create or edit its access template. Changing the selected template affects future invitations; an issued invitation keeps its original template and its saved permissions at signup. The resulting account joins that template and receives future member updates.
- **Allow invitation creation by default** is set on the creator's access template. Expand **Individual user overrides** to search for users and edit invitation permission or assigned profiles. Select users across pages, apply changes to the selection, then save invitation settings. Only the owner can change an administrator's invitation permission.
- Before activating profiles, **Invitation settings → Invitation defaults** controls the default template and Discord delegation. Legacy Web requests need separate approval; with profiles, the effective approval setting decides.
- Provisioning creates the reserved native identity disabled, establishes the invitee's chosen password, applies managed access, then enables the account. Uncertain operations require inspection/resume rather than blind creation retries. New accounts are non-administrators and hidden from public login tiles.

## Native user creation

Use Jellyfin’s **Dashboard → Users → Add User** to create an account directly,
or **Account Hub → Invitations → Create invitation** to let someone set up their own account. Both
remain available; there is no override to enable. They share a short creation
queue, and Jellyfin still handles the dashboard request and its permissions.
If the server reports it is busy, wait briefly and try again. If the connection
drops or the outcome is unclear, check the Users list before trying again.
Hub never redirects POSTs or silently resubmits credentials.

This does not intercept internal `IUserManager` calls or direct database writes.
No native schemas, binaries or private locks are modified. Duplicate internal IDs
require reviewed offline remediation; the guard cannot reconstruct ambiguous old
cache/ownership state. See [safety limits](safety-and-permissions.md).

## Selection and confirmation

Account selection includes a page-level select-all checkbox that excludes
administrators. Access editing opens a centred modal; drag its heading to move it.
Confirmation uses review buttons, not a typed phrase. Required verification codes
and native authorization remain enforced.

### Access template command outcomes

Access templates permits one pending mutation/proof flow at a time. If a response is lost or
the durable command outcome is unknown, it shows **Operation needs review** with
the command reference instead of treating an empty outcome list as success. The
original confirmation is consumed; another click does not create a replacement
command. Inspect current access, the saved template and snapshots before
reviewing a separate new action. A drift read does not establish whether the original
operation completed, and it never clears the durable claim or resends the operation.

### Audit downloads

Administrators download JSON or CSV from **Account Hub → Audit**. Each download is
a separate page bounded to **1 MiB of UTF-8 content and 10,000 rows**, whichever
comes first. A partial download explicitly says more retained rows remain; use
**Export next JSON/CSV page** to continue, or **Start new JSON/CSV export** to start
again at the latest rows. Each JSON page is a standalone array and each CSV page
has its own header. The page filename is not a whole-history completeness claim.

The response retains `format`/`content` and adds `rowCount`, `contentBytes`,
`hasMore` and `nextBefore`. Send a positive `before: nextBefore` for the next page;
it is an exclusive sequence boundary, not an authorization token. Newer rows do
not shift that boundary. Retention may remove older rows between downloads, so
pages are not an immutable full-history snapshot. Only one export runs per store;
busy/cancelled exports are not automatically retried. The compatibility export
adapter shares these bounds and reports a bounded first page, not an unlimited array.

## Discord

Discord Bridge owns the only bot. Enable account self-service there, configure a trusted HTTPS public URL, and use `/link` followed by authenticated, explicit Jellyfin confirmation to verify a link.

- `/reset` sends a five-minute, one-time recovery link privately to the linked Discord account. Disabled/unlinked accounts and disabled local-password policy cannot recover this way. Issuance checks the effective native sign-in policy, validates the configured HTTPS URL, and is rate-limited. **Completing a reset requires this browser's existing native session for the same account, with its exact token marked verified and not blocked by Jellyfin Security. No fresh code is requested.** The link alone, an API key, another account's session or a browser verification flag is insufficient. Native configured bypasses count when Security marks the session verified; Hub does not impose a separate enrolled-factor requirement. Missing/incompatible/unreadable verification and unknown/locked account status fail closed, even when the administrator step-up mirror is Off.
- The page checks session readiness before showing two password fields; completion rechecks authorization under the reset-effect fence before consuming the link or changing the password. A user without a remaining verified session cannot complete Hub recovery while locked out. Hub does not read private factor records, create provisional sessions, verify a fresh factor or patch Security. Recovery revokes native sessions but preserves factors and trusted-device records. See [session integration contract](security-recovery-integration.md).
- Unlinking (from Discord or administrator account management) atomically revokes unused recovery links. Recovery issuance rechecks the exact Discord link in the same database transaction; delegated invitation issuance also rechecks it at commit. Already-claimed password effects and required session-revocation work are preserved, never replayed or discarded by unlinking. If private recovery delivery fails or is uncertain, its unused link is revoked; no automatic resend occurs.
- `/invite [uses] [expires-in-minutes] [profile-id]` follows the shared profile policy after activation; administrator profile selection requiring native fresh proof must be completed in Jellyfin Web. Before activation, legacy Discord delegation is denied by default and administrators select allowed linked creators and a default template. Hub's bounds are 1–100 signup uses and 15–43200 minutes; Discord Bridge independently exposes tighter command ceilings. Both owners' limits and live permission checks apply. Each signup reserves a use. The rolling per-creator limit is 1–20 invitations, not signups; expiry/revocation does not refund it. Local sign-in policy must permit creation. Discord roles grant neither invitation nor administrator rights. Revoking creation permission blocks new issuance; existing links must be revoked separately.
- **Discord backup 2FA is deferred by owner choice.** Discord delivers the recovery link, not an additional factor. Native Security owns authentication and the verified-session verdict.

## Notifications and Library events

There is no Notifications administration tab in Account Hub. Use **Dashboard →
Plugins → Notifications** for delivery routes, notification types/layouts, browser
notifications and **Library events**. Notifications owns the native addition
observer, library-event store and worker; Hub does not need a duplicate settings
panel or observer. Removing the duplicate tab does not disable the shared bell,
Hub account-event production, queued notifications or historical compatibility APIs.
Native recipient visibility and explicit category opt-ins still apply.

## Seerr linked accounts

The lifecycle adapter uses Seerr API v1 across compatible builds. Reviewed examples include
[3.5.1](https://github.com/seerr-team/seerr/tree/564bfb08b54caa374bddaf820abfd226e5e69151)
and [3.5.2](https://github.com/seerr-team/seerr/tree/18a90b4ed962cc56abc9087e305da5c18a3c7275)
releases. The `/api/v1` status/settings, immutable-user lookup, paging, native
import, ordinary-user quota and permissions writes, and user deletion contracts
are compatible. Seerr 3.5.2 adds role restrictions to settings writes; Account
Hub already prohibits lifecycle changes to upstream administrators. Existing
link and job fingerprints identify the verified instance and are unchanged by
this update. An incompatible status or missing owner evidence blocks lifecycle actions.

**People → Linked accounts** shows each person's Jellyfin ID, verified Discord
identity and saved Seerr link. Saved links are not a claim of current upstream
readiness; expand **Edit access → Seerr account, permissions and quotas** to verify
and manage the current account without leaving People. There is no Seerr tab or
separate Manage Seerr action. Native
administrators and disabled people cannot be provisioned or synchronized.

- **Settings → Seerr connection** owns the endpoint and explicit HTTP/private-network
  approvals. Save these separately from API-key replacement. Keys are never shown;
  blank fields do not erase them, and leaving Settings clears unsaved drafts.
  Replacement is bound to the reviewed endpoint. Clear the old key before changing
  the URL, then explicitly enter the new endpoint's key.
- **Import Jellyfin account links from Seerr** records existing verified links in
  Hub. It imports only unambiguous Jellyfin-backed accounts with the same immutable
  native ID. Existing links and unresolved jobs are preserved. The import does
  not create Seerr accounts or change any Seerr permissions.
- The **per-person Seerr section** owns connection discovery, directory review,
  named non-Admin permissions, movie/TV quotas and that person's durable jobs. Queued acceptance
  is not upstream completion. Unknown upstream permission bits remain upstream-owned.
  Leave both quota fields blank to inherit; zero is unlimited. Remove Manage users
  and wait for completion before editing quotas, since that permission bypasses them.
  **Settings → Seerr maintenance jobs** retains access to all jobs, including those
  for deleted native people, without a separate navigation tab.
- There is at most **one Seerr ID per Jellyfin user**. Identity resolution uses
  `userType: 3` and Seerr's exact `jellyfinUserId`; provisioning calls `/api/v1/user/import-from-jellyfin` with the
  dashless Jellyfin ID. This matches Jellyfin Enhanced's reviewed mapping at
  commit `a8f8f666dcfec438b6f6fb3a96d965db0e75fed9`, not username matching.
  **Review linked Seerr ID** exposes explicit verification. To replace a link,
  unlink without upstream deletion first; the replacement must prove that exact
  native identity. Owner/Admin upstream accounts remain protected. Provisioned
  accounts sign in through Jellyfin; Hub doesn't create local Seerr credentials
  or enable local sign-in.
- **Access templates → Seerr permissions and quotas** opens a separate editor.
  Members use their own verified native IDs. Turning off Seerr management stops
  template sync; existing accounts and permissions stay in Seerr. Review
  outstanding work under **Seerr maintenance jobs**.
- Hub retains durable import claims and uncertainty fences rather than copying
  Enhanced's automatic import retries. Review uncertain jobs; refresh is read-only
  and never authorizes blindly resending an effect.

## Removal and automation permissions

Account access templates retain their original supported field set; the expanded
per-person editor does not broaden invitation templates. Templates do **not** copy
or grant Deletion Queue permissions, administrator status, native deletion rights,
consent or approval. Configure removal authority through Deletion Queue itself;
Account Hub no longer shows a Plugin permissions placeholder in Settings.

| Control | Owner and scope |
| --- | --- |
| Removal proposals | Deletion Queue's global default plus per-user `Denied`, `OwnRequests` or `AnyAccessibleItem` override. Native item/library visibility and verified Seerr ownership still apply. |
| Viewer consent | Each enabled viewer acts only for themselves. Denying proposal permission does not discard that viewer's playback history or consent protection. Native permission changes cannot manufacture a Yes vote. |
| Administrator approval | A current enabled native administrator approves the current request snapshot. Approval does not replace required viewer consent, playback checks or delays. |
| Automatic request rules | Only a current native administrator session can manage rules; API keys and ordinary users cannot. The stored automation authorizer is bound by the server, not chosen by the browser. A verified singular requester remains the request owner and must satisfy their own current Queue authority and native access. A known disabled requester is rejected, not relabeled as the administrator. Explicit Queue denial of the automation authorizer also blocks intake/execution; an administrator role alone does not override it. |
| Destructive execution | Deletion Requests alone owns Radarr movie and Sonarr series/season removal. Runtime enablement is pending validation and requires explicit opt-in, live authority and rule rechecks, exact target evidence, durable claims, and applicable consent, approval, activity and delay safeguards. Automatic rules only submit requests. |

These are separate permission boundaries, not another administrator role supplied by Discord or an Account Hub template. Missing or ambiguous requester metadata is not invented; library automation without a singular verified requester still needs the automation account's own removal authority.

## Scope and verification

These workflows are inspired by jfa-go, not full jfa-go parity. They do not implement its entire notification/provider ecosystem, arbitrary account-setting copying or every bulk account action. Production-handler tests exercise actual link confirmation, private recovery issuance/failed-delivery cleanup, native account/policy gates, unlinking and delegated invitations over real plugin SQLite state with a synthetic transport and native-user adapter.

See [validation status](../dev/review-status.md) for current checks and remaining live-service acceptance.

## References

- [Dependency matrix](dependencies.md) · [Native user creation](#native-user-creation)
- [Security/recovery contract](security-recovery-integration.md)
- [Discord integration](../dev/discord-suite-integration.md)
- [Current evidence and limitations](../dev/review-status.md)
