# Validation status

This page tracks current evidence and open acceptance, not a release approval.
Use [Testing](testing.md) for commands and the [release checklist](independent-plugin-releases.md#release-checklist)
for required exact-source gates. Local reports are under `artifacts/` or the test
project's `TestResults/`; disposable runs use a machine-local temporary directory.

## Current suite

### Manager 3.2.1 provider compatibility

Removal and account management check the versioned Radarr/Sonarr v3 and
Seerr v1 APIs across application updates. Existing opt-ins still apply.
No storage, identity, migration or claim format changed from v3.2.0.
The release workflow now also checks a checksum-pinned v3.2.0 upgrade.

### Manager 3.2 publication (2026-12-21 UTC)

Verified v3.2.0 at `362db37eb311627583f5b58c31870c7005265404` after
[release run 50774732322](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/50774732322).
All 15 asset digests, three ZIP checksums and three catalog entries matched.
The external gate exercised metadata reads on Radarr 7.1.2.11103 and Sonarr
4.0.20.3014. Manager 3.2.0 excluded Radarr 7.1 from removal.
Queue SQLite/domain revisions
remain 2/4 and rules SQLite/domain revisions remain 1/2. No unpublished
migration suffix requires consolidation. New optional security email fields
default to disabled or empty on existing version 1 records.

Local Chromium exercised the six Manager pages at desktop and mobile widths,
including the separate light dashboard theme, keyboard navigation, notification
scope and preference restoration. Discord.Net built the command options offline.
Live Discord registration, physical devices and third-party skins remain unverified.

The [system checklist](manager-follow-up.md) records the scope. Docker Desktop
verified replacement of the pinned v3.1.0 Linux x64 package and a second
start, including party settings, inbox history, Discord revision and access
to Accounts and Deletion Requests. This exercises synthetic data and does
not certify every historical request or protected credential.

Installed permission and wiring checks passed, including ordinary-user,
API-key and stale-administrator denial. Chromium exercised all five
Diagnostics sources, selected clearing, unsaved Discord secret cleanup,
consent and approval commands and unsaved rule navigation. The installed
email request check simulated enabled availability and verified a generic
response and HTTP 429. A separate installation with native Security 2.8.1
passed verified-session recovery, revocation, enrollment and proof replay
checks. Signed-out mailbox recovery still needs end-to-end verification.
SMTP, Discord delivery and destructive provider
effects have synthetic evidence only. See [manual checks](ui-checklist.md).

### Manager 3.1 publication (2026-12-18 UTC)

Verified v3.1.0 at `a85301829f045142a08a5e901d6615baa525ed2a` after release
run 50352129419, attempt 2. All 15 asset digests, three ZIP checksums and
three catalog entries matched. Queue SQLite 2 and automatic rules SQLite 1
are now published baselines. Queue state remains at 4.

### Manager 3.1 storage and performance review (2026-12-18 UTC)

The upgrade tests used published v2.0.0 at
`ded9c80a30f0746c4a7653124de795df5bf0e84e`. See the
[migration review](migration-consolidation-review.md) for queue SQLite 1 → 2
and the rules JSON 0–2 → SQLite 1 import. Unpublished databases from
development builds are outside the upgrade path.

| Area | Work removed or reduced | Checks retained |
| --- | --- | --- |
| Accounts and Security | Empty session-revocation queries after an empty batch; repeated account lookups within a directory result | Bounded Account Hub audit, startup discovery, pending claims, native proof and session revocation |
| Notifications | Redundant event archive, catalog lookups per type, repeated fanout serialization and Discord lookups for inbox-only messages | Original acceptance hash/result, recipient and device checks at delivery, pending and uncertain work |
| Discord | Settings reads on disconnected paths and write reservations for duplicates | Native authority, current settings after awaited identity checks and delivery claims |
| Watch parties | Empty outbox transactions, repeated guest counts and empty lease sweeps | Active-party liveness, guest revocation and playback checks |
| Deletion requests | Accepted delivery copies, full-state journal appends, durable idle heartbeats and progress audit messages | Live coverage and activity, approval, scope, consent, failure evidence and effect claims |
| Rules and artwork | Rewriting the rule file on scans, proposal scans per rule, repeated library membership checks within a decision and repeated conflict writes | Revision, library, identity and artwork ownership checks |
| Diagnostics and web | Duplicate insert maintenance, scanning diagnostics for an exact ID, repeated account-menu requests on failure | Retention, account changes and bounded retries |

The queue still authenticates and materializes the full state for mutations.
An aggregate size check streams the serialized state before committing changes.
The 30-second collector deadline still checks writer contention, and active
Watch parties still check membership each second. Neither interval serves as
permission to execute work. No change to native Security factor verification.

Local package comparison against published Linux x64 v2.0.0, using
disposable databases and the same synthetic operations on the development
host. Each timing is for the whole row; allocations are per operation on
the calling thread. These measurements cover the storage APIs directly.

| Workload | v2 elapsed → candidate | Allocated bytes/op, v2 → candidate |
| --- | ---: | ---: |
| 50 notification catalog reads, 5 producers × 20 types | 234 → 67 ms | 469,008 → 154,952 |
| 100 duplicate lookups | 15 → 15 ms | 15,992 → 14,448 |
| 12 inbox fanouts to 50 recipients each | 68 → 54 ms | 547,512 → 301,112 |
| 100 empty Watch party outbox claims | 256 → 217 ms | 13,552 → 7,696 |
| 12 Watch party enqueues | 105 → 100 ms | 14,480 → 14,464 |

Small timing differences can be noise. These are single local runs, without
live Discord, SMTP or physical clients. They do not measure total filesystem
writes, whole-host CPU or resident memory. The active-party and inbox tests
use synthetic IDs and never send messages.

Queue comparison with 500 notices, median elapsed time across five alternating
runs of each package. The full read was slightly slower in this sample.

| Workload | v2 | Candidate |
| --- | ---: | ---: |
| 100 preference reads | 656 ms | 306 ms |
| 20 evaluation reads | 120 ms | 73 ms |
| 20 full reads | 131 ms | 138 ms |
| 12 idle observations | 373 ms | 171 ms |
| 12 policy changes | 713 ms | 321 ms |

Idle observations changed 12 records on v2 and zero on the candidate.
Policy changes wrote about 1.24 MB versus 109 KB of changed encrypted
payloads. Preference reads allocated about 503 KB versus 23 KB each.
Measurements predate the final audit and dispatch changes.

The installed Linux x64 storage recovery fixture reproduced a coupling
between audit dispatch and inbox initialization. After separating dispatch,
Watch party policy events reached Hub while Notifications was unavailable.
Missing Hub, Diagnostics replacement, missing rules, restoration and abrupt
restart checks also passed on that candidate.

Outcome review: failed checks before dispatch consume the removal claim but
do not produce an unknown outcome. A confirmed partial Arr plan remains
blocked against overlapping work. Missing replies, interrupted sends and
unverified provider effects retain their claims. A record lookup on a
different empty Arr installation cannot prove a lost record deletion.
Discord checks recipients before claiming a message. A failed webhook
connection before any stream exists can use bounded retries. Push preparation
failures are separate from lost replies. Password changes, SMTP submission
and Seerr imports cannot safely use another write as a completion check.

### Published Jellyfin Manager v2.0.0 (2026-12-17 UTC)

- [v2.0.0](https://github.com/someRandomDude-a/jellyfin-plugins/releases/tag/v2.0.0)
  points to `ded9c80a30f0746c4a7653124de795df5bf0e84e`. The protected
  [release workflow](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/50100178040)
  passed and published 15 assets. All three public catalogs list Manager
  `2.0.0.0` for Jellyfin ABI `12.4.0.0`. Downloaded Linux x64, Linux ARM64
  and Windows x64 ZIPs matched their catalog checksums and GitHub SHA-256 digests.
  See the [published format revisions](migration-consolidation-review.md).

- Compact controls: the local suite passed 2,202 .NET checks with one
  live Arr fixture skipped. After correcting the unread announcement and
  Security action label, all 648 registered JavaScript tests passed.
  An installed Chromium pass exposed two native text-field errors on the
  new account switches. Using plain checkbox inputs fixed both; 132 affected
  tests and the Linux x64 installed onboarding, permissions, Diagnostics,
  approval and navigation workflows passed on the rebuilt package.
  Temporary Chromium checks covered pointer and keyboard selection, request
  filtering, SMTP draft clearing and the member party picker, inbox and
  account dialog with captured skin CSS at phone width. This is not physical
  device or general theme acceptance.

- Account options: 466 Account Hub and 115 Security unit checks passed.
  Mock mail covered supersession, expiry, previous-address notice, single use,
  factor transitions, reset issuance, STARTTLS refusal and uncertain delivery.
  Linux x64 installed checks covered configuration denial, duplicate-name
  rejection, sign-in after rename with stable ID and native Security 2.8.1
  enrollment status and verified-session reset, including revocation.
  Chromium checked the SMTP controls and draft clearing; the member dialog
  opened with installed defaults and a mocked enabled profile at 390px with
  captured skin styles. No live SMTP delivery or provider acceptance.

- Upgrade input rechecked: v1.3.1 at `0134eb606936a83cb8ad34063eac41b069f43384`.
  The Linux x64 fixture verifies all five published ZIP digests before loading
  them, seeds party settings and inbox data, replaces only binaries while
  stopped, and checks the result on startup and again after restart. It checks
  the Discord revision and account and queue access, not all historical claims.
- Local Jellyfin 12.4 installed checks passed with the five modules together.
  A separate clean installation with Security 2.8.1 passed native authorization,
  signing, replay and tamper checks. Packaging checks covered three platforms;
  installed execution was Linux x64. This is pre-release evidence.
- Separate Linux x64 replacements from the published Accounts-only and
  Deletion Requests-only packages passed. Both resumed an interrupted initial
  module selection, retained the subset after restart and kept module routes
  unavailable on a future selection version without rewriting it. This is not
  an exhaustive subset or historical-data matrix. Previously disabled modules
  with retained stores require an explicit stopped-server selection.
- No live Discord, production, hardware or universal skin acceptance.
- Chromium opened all five dashboard sections and switched Diagnostics from
  deletion tasks to notifications. The inbox and party popouts opened and
  closed at 390 and 1280 CSS pixels with captured GlassFin 01.14.3 and Purple
  Stained Glass styles, external subresources blocked. No page errors were
  observed in that sample. The shared admin script now uses one resource URL.
  No whole-host performance comparison was performed.

### Published v1.3.1 (2026-12-16 UTC)

- [v1.3.1](https://github.com/someRandomDude-a/jellyfin-plugins/releases/tag/v1.3.1)
  is tagged at `0134eb606936a83cb8ad34063eac41b069f43384`.
  [Release validation and publication](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/49911911230)
  passed. Verified 63 assets and all five current entries in each public
  catalog (Linux x64, Linux ARM64 and Windows x64). Queue state remains `4`,
  rule-owned workflows `1`, automatic rules `2` and Diagnostics `1`.
- Installed Jellyfin 12.4 Linux x64 checks with all five plugins and no native
  Security passed for access controls, session revocation, invitation signup,
  Diagnostics, consent and approval scope, and draft navigation. Session-switch
  tests also cover stale guest player saves and administrator credential cleanup.

- In a synthetic jsdom catalog with 100 notification types, the catalog
  contained 407 elements on opening instead of 5,507, and 458 after opening
  one editor. Both runs used four mock reads. This measures DOM construction,
  not browser latency or server resource usage. Editors retain drafts on collapse.
- Diagnostics builds record details on demand, clears selections before a
  search and drops the previous account's search ID on session change.
  The Deletion Requests storage badge uses an administrator-only storage
  read without projecting accounts, proposals or journal entries.
- Diagnostics cleanup runs on startup and retained writes. It targets only
  the suite diagnostics database. See [retention](../main/plugin-storage-recovery.md#diagnostic-retention).
  No new persistence revision since v1.2.2.
- Removed fixed catalog counts for rules, library inputs, presets, access
  templates and invitation profiles. Per-request, graph complexity, execution,
  backup and authenticated state limits still apply. Automatic rule validation
  indexes rule identifiers once for library reference checks.
- With the GlassFin styles below the People list previously squeezed names
  into single-character columns beside the sidebar. The pane now switches
  between cards and a table based on available width. Redeemed links show
  “Fully used” instead of an unknown status.

### Suite usability and notification audit (2026-12-16 UTC)

- Installed Chromium with locally captured GlassFin 01.14.3 and Purple
  Stained Glass CSS (external subresources blocked): Inbox, Deletion Requests,
  Watch parties and My invitations opened and closed at 390 and 1280 CSS pixels.
  The Watch parties icon now has its own 24-pixel SVG instead of inheriting
  avatar sizing. In 60 animation frames with unrelated text updates, notification
  header queries fell from 30 to zero at both widths; idle samples went from
  one to zero. Neither sample issued plugin HTTP requests. This measures DOM
  queries and requests, not CPU, server storage or physical-device performance.
  A browser-model regression covers toolbar replacement and account switching.
- Follow-up: removed repeated invitation headings, redundant rule shortcuts
  and unavailable paging controls. Account actions use short visible labels
  with the target in the accessible name. Clearing errors requires selection
  before the confirmation field appears. The focused local browser-model suite
  passed 391 checks; an additional permission-import test verified the selected
  source, owner exclusion and draft-only behavior.
- Administrator switches now cover on/off settings in Account Hub, Deletion
  Requests (including Automatic rules and workflows), Discord Bridge,
  Notifications, and Private SyncPlay. Selection, tri-state inheritance and
  confirmation controls retain their distinct behavior. Deletion Requests
  members also have a themed switch for status notices. Workflow value blocks
  distinguish True and False from enable/disable settings.
- The Notifications bell labels warnings and critical notices, keeps its
  current toast while it is visible, and returns to first-page reads after a
  paged inbox closes. The Deletion Requests fallback clears obsolete delivery
  errors when the shared inbox takes over.
  Library additions are low importance by default; toast presentation requires
  recent, unread, high-importance events. This pass changes no delivery routes,
  subscriber preferences, persisted formats or claims.
- Queue runtime review: native media signals recheck connected inputs for
  affected existing work. The one-minute fallback runs only while existing work
  needs deadline or provider coverage; full discovery remains scheduled.
  Notifications still revalidate authorized reads and maintain a closed-inbox
  badge and toast feed. No whole-host performance benchmark was run.
- Test cleanup decisions are in the [grouped inventory](test-cleanup-inventory.md#suite-usability-cleanup).
  The previously scheduled library-notice check fired late; its fixture was
  stopped when inspected and no end-to-end expiry result was available.
- Installed review uses a local Linux x64 build targeting Jellyfin 12.4.
  Dependency freshness passed after refreshing the test-only Python image pin.
  Shell fixtures now check out with LF so Linux containers can run them from a
  Windows checkout.
- Standard packaging passed for all five Linux x64 plugins; the review
  instance's package DLLs matched those outputs by SHA-256. Installed
  Chromium imported the automatic-rule, workflow-block and artwork examples
  as drafts without saving or running them, verified keyboard operation of the
  scheduled-rule switch, and passed consent, approval, draft navigation and
  Diagnostics checks. Consent and approval browser effects were synthetic;
  separate installed API checks exercised the authorization boundaries.
- The focused frontend and route suites passed, including no extra closed-inbox
  page reads and no replacement of an active toast. The 22 local presentation
  tests passed, including owned collection membership and original artwork
  restoration. Local .NET runs also passed for Account Hub, Automatic Deletion
  Requests, Discord Bridge, Notifications and Private SyncPlay. The live Arr
  test was skipped in the local rules suite. The longer Deletion Queue rerun
  passed all 632 tests in 4.29 minutes. The standalone Docker smoke test now
  waits for wizard readiness and verifies that a synthetic Seerr metadata
  connection keeps credentials private and cannot enable Seerr execution.
- The earlier v1.3.0 build added wrapping tabs, narrow-screen touch targets and
  reduced-motion support. All 74 focused frontend, route and documentation
  checks passed, including explicit save of a disconnected draft workflow.
  All five packages validated for Linux x64, Linux ARM64 and Windows x64.
  On Linux x64, installed permissions, wiring, consent, approval, draft
  navigation and Diagnostics checks passed. Chromium opened each plugin's
  Diagnostics tab at 390 CSS pixels. With Ultrachromic base and light (390px)
  or dark (1280px) CSS at `ccbd43f3f0f107b8a4967e0a684553cfe60eed8f`,
  members opened and dismissed the inbox and Deletion Requests popover.
  External background images were excluded. This samples two skin layouts;
  physical devices and other skins remain unverified.
  Use the [manual checklist](ui-checklist.md#suite-settings-and-notices) for visual,
  touch and skin acceptance.

### Published v1.2.2: bounded metadata reevaluation (2026-12-15 UTC)

- [v1.2.2](https://github.com/someRandomDude-a/jellyfin-plugins/releases/tag/v1.2.2)
  is tagged at `1c62cf09ba2ff3ada670eb8ca2bfbcd890c873a1`. The
  [protected release run](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/49522320594)
  passed Windows and Linux tests, installed browser and native Security
  checks, disposable provider fixtures, and suite installation combinations.
  It published 63 assets and updated the three architecture catalogs.
- Local suites passed 632 Deletion Queue and 116 Automatic Deletion Requests
  tests; one real-provider test was skipped locally. On disposable Jellyfin
  12.4, native rewatch restored the original artwork and withdrew only
  rule-owned membership. Connected favorite and title changes also withdrew
  the rule-owned membership while preserving the independent member.
- Existing requests and rule-owned presentation use native playback, resume,
  user-rating, item metadata and episode changes to wake connected inputs on
  the affected media. Episode events stay within that episode, its season
  and its series. Jellyfin item updates identify the item and update reason,
  but do not provide a changed-property list. Time, off-host metadata and
  changes without a matching native signal still use the existing fallback.
- The worker merges repeated changes for up to 512 distinct targets, drains
  up to 32 in order per pass, and uses a ten-second pass budget and a 250 ms
  pause between event batches. Work beyond those limits is covered by the
  existing one-minute fallback for unresolved requests and presentation. The
  daily task still owns discovery and removal. Metadata events cannot
  dispatch removal or clear a durable claim.
- No stored version changed.

### Published v1.2.1: rule authoring and JSON exchange (2026-12-14 UTC)

- [v1.2.1](https://github.com/someRandomDude-a/jellyfin-plugins/releases/tag/v1.2.1)
  is tagged at `06ae90e5bef3d4d1d8c3c6ca2459d44a69b33523`. The merged tree
  matched the [tested PR head](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/49279764361).
  The first dispatch stopped at source verification because an existing tag
  did not match. The [successful protected run](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/49283518291)
  validated the release set, published it and updated all three catalogs.
  All 63 downloaded assets matched GitHub SHA-256 digests. The 15 ZIPs matched
  their SHA-256 companions, and all three public catalogs matched the download
  URLs, MD5 checksums and target ABI. GitHub reports the release as mutable.
- The Automatic Rules guides, import feedback and exports use rule-owned
  workflow terminology. JSON exchanges group import, export and format help.
  New automatic-rule exports omit the legacy handler ID; legacy import remains
  disabled and draft-only. No persisted format changed.
- All 138 focused JavaScript checks passed. The standalone Linux x64
  installation on Jellyfin 12.4 passed native authorization, disabled exchange,
  and confirmation/revision checks. Installed Chromium opened the grouped
  automatic-rule exchange and rendered the revised guide with highlighted JSON.
  Manual Light/Dark and narrow-width
  acceptance is tracked in the [UI checklist](ui-checklist.md#deletion-requests-authoring-review).

### Published v1.2.0: rule-owned workflows and playback (2026-12-14 UTC)

- [v1.2.0](https://github.com/someRandomDude-a/jellyfin-plugins/releases/tag/v1.2.0)
  was published at `1b526fb96a33954b6c92680f1ee2fc6bc7911812`.
  The [protected release run](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/49272793633)
  passed exact-source Windows and Linux tests, installed and external
  integrations, the release-set validator, and catalog publication. All 63
  downloaded assets matched GitHub's SHA-256 digests. The 15 ZIPs matched
  their SHA-256 companions, and all three public catalogs matched the package
  URLs, MD5 checksums and target ABI. GitHub reports the release as mutable.
- A confirmed no-match withdraws the rule's artwork and collection intent and
  clears its waiting delay when no independent origin can continue. Restoration
  uses the existing ownership receipts; it preserves administrator artwork edits
  and collection members added outside Deletion Requests.
- Playback start and stop wake request reevaluation. Existing artwork and
  collection intents are also rechecked in batches of at most 50 with a
  20-second budget; the existing one-minute fallback covers metadata changes
  without an event while there are outstanding effects. This does not scan the
  library for new candidates. Last-played conditions use Jellyfin's saved history
  and matching active native sessions. A rewatch can therefore invalidate a match
  before Jellyfin saves a new timestamp. An episode in another season does not
  change the selected season's last-played value. When playback stops, a short
  rewatch below Jellyfin's resume threshold may leave the saved date unchanged.
- Queue state advances from `3` to `4` at startup. A synthetic authenticated
  migration interrupted before commit left revision `3` and the original
  review snapshot intact. Retry/restart preserved a removal claim, consent
  and separate approval, switched the pending review to its rule's workflow
  fingerprint, and retained 100 manual and 50 automatic references to a
  large shared graph without copying the graph into each rule.
- Installed Linux x64 on Jellyfin 12.4: verified v1.1.1 archives created shared
  route settings, one enabled and one disabled automatic rule, and existing
  artwork and collection ownership. The prepublication build upgraded that stopped
  storage and retained the same settings and receipt behavior after a second
  boot. Each boot reported one migration. Native rewatch invalidated the
  14-day match, restored the exact original image and removed only the
  plugin-added member. A fresh match reapplied those effects. This exercised
  the native playback API for a movie; exact sibling-season and independent
  manual-origin behavior were covered by focused tests. The installed fixture
  did not send a destructive provider command or seed an in-flight removal.
- Installed Chromium loaded the migrated permissions and delay, the automatic
  rule test, and its inline request workflow. The clean installed API fixture
  also verified revision-bound saves, same-origin and native role checks and
  refusal of the former handler write URL. Physical devices, third-party skins,
  touch and live Discord were not exercised by these checks.
- The local Deletion Requests runner passed 988 .NET tests and 250 JavaScript
  tests, plus packaging and offline release checks. One real Arr provider test
  was skipped in that run. After the final UI copy changes, 119 web tests passed.
- Installed Chromium verified the full-size Routing overview, desktop
  connections, narrow destinations and navigation to the correct editor.
- The published Automatic Rules AI guide and import feedback still refer to
  choosing a handler. The Automatic Rules README and linked design also retain
  that guidance. Whole-rule exchange carries automatic conditions and library
  inputs; workflow blocks have their own exchange inside a rule.

### Published v1.1.1 (2026-12-14 UTC)

- Published [v1.1.1](https://github.com/someRandomDude-a/jellyfin-plugins/releases/tag/v1.1.1)
  at `84e0d1239922cf57051f191ec84b476612a4f0aa`. The
  [protected release run](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/49156716957)
  tested exact-source packages on Windows and Linux, ran installed and external
  integrations, and built 15 packages across three supported platforms. The
  catalog publication job passed. The Linux x64, Linux ARM64, and Windows x64
  catalogs each point to the five v1.1.1 suite packages. The five Linux x64
  archives staged for deployment matched both the release's SHA-256 digests
  and the Linux x64 catalog checksums. GitHub reports the release as mutable.
- The production Linux x64 upgrade passed Jellyfin's health check. Startup
  logs confirmed all five suite plugins loaded at `1.1.1.0`, and all five
  retired `1.1.0.0` package directories were retained. The stopped configuration
  archive passed verification and has a retained SHA-256 checksum. The saved
  automatic-rule store advanced from revision `1` to `2`; scheduling stayed
  enabled and two of the three saved rules remained enabled.
- A published v1.1.0 Linux x64 fixture preserved a saved rule across two
  boots on the season-target upgrade. The automatic-rule store is now revision
  `2`. Queue storage and claims, Account Hub core revision
  `202612090001_InvitationLinkLifetime`, and Notifications delivery revision `3`
  are unchanged.
- Installed Chromium verified the persistent routing overview, focus after
  loading a handler, and stable canvas toolbars when opening the JSON editor.
  Desktop Dark and narrow Light checks covered smooth and reduced-motion
  navigation. A fixture requester could reopen the existing owned season
  request; a sibling season and whole series remained blocked.

### Published v1.1.0 (2026-12-13 UTC)

- The [protected release run](https://github.com/someRandomDude-a/jellyfin-plugins/actions/runs/49095079456)
  passed Windows and Linux tests, installed and external integrations, and
  validation of 15 packages. It published `v1.1.0` at
  `b7a0d81171abafaba2f8215e930fbce0a1964f18` and updated the three catalogs.
  All 63 downloaded assets matched GitHub's SHA-256 digests. Each public
  catalog matched the published version, URL and checksum for all five plugins.
  GitHub reports `immutable: false` for this release.
- The published migration baseline is Account Hub core
  `202612090001_InvitationLinkLifetime` and Notifications delivery revision 3.
  Physical-device, broader skin and live-provider acceptance remain tracked
  in [the numbered review](1.1-tasklist.md).

### 1.1 release privacy review (2026-12-13 UTC)

- Reviewed diagnostic projection, invitation credential storage and command
  results, live handshakes, and Notifications Push and routing storage.
  Invitation credentials use hashes and protected delivery capsules where
  readback is required; Push subscriptions and delivery routing use protected
  records. Recipient notification content, audit history and operational
  metadata remain in their owning stores.
- Sampled installed x64 and emulated ARM64 server logs contained no matches
  for raw invitation fragments, credential query parameters, authorization
  values or fixture passwords. This covers the exercised disposable workloads;
  custom host/proxy logging and live providers were outside the review.
- Browser failure evidence keeps controlled phases, statuses and counts.
  It omits raw browser errors, assertion payloads, page state and the public
  link screenshot. Injected synthetic failures verified that arbitrary
  error content was absent from the emitted messages and evidence. The
  combination artifact includes only structured verdicts, and fixture failures
  do not create a separate copy of the raw Docker log.
- The revised installed Chromium checks passed for authorization, wiring,
  public signup, synthetic account linking, Diagnostics and scoped commands.
  The first protected release run stopped on a Sonarr registry rate limit.
  The retry passed external integrations, the suite and all three package
  builds, then stopped before publication when `jsdom` 31.3.0 became current.
  The refreshed test dependency and lockfile require acceptance on the new
  source commit.

### 1.1 Account Hub layouts and Notifications (2026-12-13 UTC)

- The [current Linux x64 review server](http://127.0.0.1:61738/suite/web/index.html#/home)
  (`jellyfin-suite-test-c1737e97`) runs the five validated
  `artifacts/1.1-invitation-live-focus/linux-x64/` packages on Jellyfin 12.4.
  Installed invitation, scoped consent/approval, Back/Forward and synthetic
  library checks passed. Each synthetic library addition produced one durable
  Bridge intake; no live Discord send was attempted.
- Account Hub now keeps the admin invitation scroll region mounted during
  refreshes. Installed Chromium at 320 and 390 CSS pixels kept keyboard
  focus and horizontal position when a second session submitted a request,
  and arrow-key scrolling continued afterward. On desktop, holding an actual
  list response until Details was open verified that Escape returned focus to
  the same invitation after its row was replaced. Previous/next pagination
  across 26 requests passed at 1440, 320 and 390 CSS pixels. The 92 focused
  invitation and general UI checks passed.
- Installed Chromium confirmed Discord Bridge's approved channel, embed
  editor, shared-editor links and independent route filters. At 320 and
  390 CSS pixels the member My invitations dialog and Notifications History
  passed with GlassFin. See [the numbered review](1.1-tasklist.md) for
  Notifications lifecycle, synthetic Push proof and the open elapsed-time
  observation.

### 1.1 end-to-end candidate review (2026-12-13 UTC)

- A fresh Linux x64 install of the same five packages passed the full
  permissions, wiring, library and v1 workflow groups, including native
  authorization and same-origin denial, policy drift/reset, concurrent
  account creation, consent and approval, and Back/Forward draft recovery.
  Abrupt restart preserved native identities and policies and the Hub
  revision. Eight databases passed read-only integrity, foreign-key and
  identity checks. Missing Hub, Diagnostics, Notifications and automatic-rule
  storage stayed contained, and restoring the original fixture files recovered
  each affected workflow.
- Installed Chromium passed public signup, synthetic native `/link` and
  Diagnostics across all five plugin tabs. It also verified the rules
  provider markers under native Light, Dark and GlassFin and tap-to-place
  in both canvases with touch emulation.
- On the retained review server, two isolated signed-in Chromium sessions
  created and joined a private party by code. Both decoded the synthetic
  movie and advanced their native players. A third account had no access to
  the movie and could not discover the party; ending the party cleared both
  memberships. Playback passed on desktop and at 390 CSS pixels in Chromium
  mobile emulation, with GlassFin loaded in the narrow member session.
- The latest five ARM64 packages passed validation and installed startup
  checks under QEMU. The Windows-backed bind-mount fixture authenticated
  the Queue journal before restart, then stopped Queue at `Startup/StorageBusy`
  after restart. The original `jellyfin-suite-test-c4f15649` is preserved
  and stopped. The byte-checked copy on Docker-managed Linux volumes,
  `jellyfin-arm-review-a51e7bb7`, passed two boots: the Queue authenticated
  the retained journal and registered exactly one removal maintenance task
  both times. Physical ARM64 remains unverified.

### 1.1 dialogs, actions and canvas scrolling (2026-12-12 UTC)

- The [dialog and canvas review server](http://127.0.0.1:50572/suite/web/index.html#/home)
  (`jellyfin-suite-test-b741f079`) runs the validated
  `artifacts/1.1-dialog-scroll/linux-x64/` packages. The installed invitation,
  scoped consent and approval, Back/Forward draft, and exact-source asset checks
  passed, along with 165 focused JavaScript checks.
- The Add rule or library input dialog now supports backdrop dismissal and
  restores opener focus. Rule and library-input removal now have explicitly
  labelled destructive actions and confirm the impact on connections. Installed
  Chromium verified Cancel, Escape and backdrop dismissal, focus restoration
  and no write on cancellation across the reviewed rule, handler, artwork and
  invitation dialogs. Narrow rule and invitation checks passed at 320 and
  390 CSS pixels. Confirming rule removal changed only the draft.
- Installed Chromium used real browser wheel input in both canvases: ordinary
  wheel scrolled the Jellyfin page, and Ctrl+wheel zoomed only the canvas.
  At 320 and 390 CSS pixels, emulated one-finger panning moved both axes without
  scrolling the page or changing zoom. Physical touch is tracked separately.

### 1.1 open-issue follow-up (2026-12-12 UTC)

- The five current Linux x64 and Linux ARM64 packages validated under
  `artifacts/1.1-open-issues/`. The [preceding Linux x64 review server](http://127.0.0.1:63321/suite/web/index.html#/home)
  (`jellyfin-suite-test-e8008633`) passed the installed invitation profiles,
  public onboarding, scoped consent/approval, native Back/Forward and
  Notifications checks. All 49 installed DLLs matched the five current
  Linux x64 archives by SHA-256.
- A separate installed run of the current Linux x64 packages passed native
  movie and episode announcements: separate grouping, account-specific
  preferences, current access and revocation, rescan deduplication, and one
  durable Discord Bridge intake per item. Live Discord was not exercised.
- Installed Chromium reproduced a settings-loading race and verified genuine
  Seerr, delivery and account-permission revision conflicts after the fix.
  The forms wait for their saved revisions before accepting edits. Seerr
  kept the URL draft and cleared the unsaved key; delivery merged a disjoint
  setting; each review focused the overlap or saved settings and did not replay
  the save.
- The People link marks expose separate accessible labels for verified Discord
  links and saved Seerr links. The focused JS run passed 187 checks, including
  delayed form initialization, protected administrator access, and a single
  rule save preserving the draft's input graph. Pointer placement remained
  covered by disposable Chromium review, including both canvases with touch
  emulation at 390 CSS pixels. Provider markers passed with native Light, Dark
  and GlassFin.
- The current installed candidate passed Chromium checks at 320 CSS pixels
  for People actions, Discord permission overrides and inheritance, and
  Deletion Requests Save controls. My invitations, Invitation Details and
  Deny restored focus on dismissal; cancelling the administrator dialogs
  made no write. Artwork-variable and handler-delete dialogs also passed
  Close or Cancel, Escape and backdrop dismissal with focus restoration.
- Queue now retries a busy read-only startup authentication once with the
  existing two-second replay budget per attempt, and reuses authenticated
  state between ordered startup migrations. All 39 focused checkpoint,
  migration and Arr API checks passed, including persistent busy failure
  without a journal or seal change. On QEMU (`aarch64`), the current packages
  authenticated the Queue store on boot and after stop/start of
  `jellyfin-arm-review-a4c58d69`. Both probes found the retained journal and
  exactly one removal maintenance task. Its Docker-managed volume was copied
  and byte-checked before boot; the original failure fixture
  `jellyfin-suite-test-cb8e0031` remains stopped. Physical ARM64 is unverified.

### 1.1 follow-up (2026-12-12)

- Earlier Linux x64 packages: `artifacts/1.1-review-revision3/linux-x64/`.
  [Review server](http://127.0.0.1:54268/suite/web/index.html#/home):
  `jellyfin-suite-test-666fbf35`. All five validated archives matched
  51 installed binaries by SHA-256; the seven reviewed embedded browser assets
  matched their local source. The freshness gate passed with Playwright 1.66.0
  and jsdom 31.2.0.
- Installed Chromium passed the direct approval-card signup link, copy fallback,
  one-time disclosure across both surfaces, native signup and reuse denial.
  The first visible My invitations open revealed the link at 320 CSS pixels
  on the current build and at 390 on the preceding build. A lost approval
  response produced one approval write, and replacement kept the started expiry.
  Installed library, scoped consent/approval and native Back/Forward workflow
  checks passed on the current build.
- Installed Chromium reproduced the reported generic artwork error on the
  preceding candidate by submitting a 26th preset. Queue returned
  `InvalidArtworkPreset`; the dashboard showed “This item changed. Refresh and
  review it.” The earlier fresh-save and revision-conflict checks still passed.
- Installed Chromium saved a new artwork preset, showed the precise capacity
  error, focused invalid layer text, and retained a draft through a real
  same-preset conflict until an explicit second Save. A real stale invitation
  policy save fetched the new revision, focused the overlapping profile choice,
  merged the unrelated field and did not replay the write. At 320 CSS pixels,
  Notifications saved and reloaded the personal archive interval, left the other
  account unchanged, and rejected eight days through the installed API.
- With a simulated connection reset before a Radarr write reached Jellyfin,
  the installed editor made a real read-only refresh, retained the URL draft,
  cleared the unsaved key, focused the review and made no second save.
- Browser mocks passed settings-draft preservation and read-only refresh after
  rejected or uncertain saves. The focused UI runs passed 241 checks (145
  suite, 96 Notifications). .NET runs passed 458 Account Hub, 244 Notifications
  module, and 174 standalone Notifications checks.
- Reverified the published baseline, `v1.0.0` at
  `a4f5e3d2c93ab1ffda55995607aff80a0158ad3c`. A stopped upgrade with the current
  packages passed two Linux x64 boots on `jellyfin-suite-test-58ca0839`.
  Notifications schema `2 → 3` preserved the archived notice and protected
  routing. A new personal preference survived restart. Account Hub preserved
  the published invitation's absolute expiry.
- The prior review server remains available at
  [the previous build](http://127.0.0.1:49914/suite/web/index.html#/home)
  (`jellyfin-suite-test-9ecace14`) after Docker reassigned its host port.

### 1.1 local review (2026-12-09)

- See the [numbered 1.1 inventory](1.1-tasklist.md) for implementation,
  evidence and outstanding checks. No 1.1 commit, tag or publication was made.
- The follow-up build refreshed dependencies after the freshness gate reported
  newer stable releases. The updater verified 98 declarations, and bootstrap
  verified .NET SDK 11.0.101. Private SyncPlay now resolves hls.js 1.7.5;
  syntax checks and 82 frontend tests passed. Physical playback acceptance
  remains open.
- Linux x64 installed suites passed invitation approval and denial, requester-only
  link retrieval, one-time use across views, native signup, History search,
  library additions, local Web Push configuration, preset conflict isolation,
  native collection creation, and scoped consent and approval. Chromium's
  native Jellyfin Back/Forward test retained the automatic-rule draft without
  submitting it.
- December 9 Linux x64 review packages: `artifacts/1.1-review-live/linux-x64/`.
  The installed invitation profiles, library and scoped browser workflows
  passed on [that disposable build](http://127.0.0.1:49914/suite/web/index.html#/home)
  (`jellyfin-suite-test-9ecace14`). This set updates Account Hub,
  Notifications and Deletion Requests and retains the preceding Discord
  Bridge and Private SyncPlay packages. The focused browser suites passed
  79 tests and the Notifications browser suite passed 96. Account Hub passed
  458 .NET tests and the focused Queue checkpoint, presentation and workflow
  tests passed 71. The focused Notifications expiry and Push presentation
  suite passed 21. Chromium measured the rule dialog's Cancel button text at
  11.84:1 in native Light and 7.68:1 in Dark, and checked People actions and
  the bare artwork variable example in both themes.
  At 390 CSS pixels, separate administrator and requester sessions confirmed
  live creation and denial, one approval POST despite losing its response,
  first-view expiry, and replacement without renewing that expiry. The
  installed Notifications bell showed the invitation details as labelled
  rows. At 320 CSS pixels, Chromium checked direct People actions, Discord
  permission edits and Deletion Requests Save controls. The final invitation
  subset passed 73 .NET tests. All five final Linux x64 archives matched their
  catalog checksums and SHA-256 sidecars.
  The stopped published upgrade passed two Linux x64 boots and preserved the
  expiry of a published pending invitation. The final package uses the same
  Account Hub migration assembly, verified by SHA-256.
- Previous packages: `artifacts/1.1-review-contrast/`. Compared with
  `artifacts/1.1-review-final/`, the source changes are the two link color rules
  in Account Hub and Discord Bridge. Archive entry hashes changed only for
  their respective plugin DLLs; the other nine archives are byte-identical.
  All 15 archives validated across Linux x64, Linux ARM64 and Windows x64;
  the release-set validator confirmed stable identities, version and ABI,
  catalog MD5, SHA-256 sidecars, SBOM and license inventories, and archive safety.
  The Windows x64 installation exposed Jellyfin's managed DLL scan attempting
  to load native SQLite in Notifications and Deletion Requests. Windows packages
  now declare their managed assembly allowlist, retaining the native SQLite
  library. The validator rejects an allowlist that includes the native DLL.
  Native Windows x64 Jellyfin 12.4 passed two boots on the contrast packages
  with all five plugins active, the same native administrator, Queue storage,
  Notifications readiness, and one removal task.
  The contrast build is running on the Linux x64
  [review server](http://127.0.0.1:64576/suite/web/index.html#/home)
  (`jellyfin-suite-test-d92889ff`).
- The contrast Linux ARM64 packages passed a clean boot in QEMU: all five
  plugins were active, and the authenticated checks confirmed Queue storage,
  Notifications readiness and one removal task. On the Windows bind-mounted
  restart, all five loaded but Queue stopped at `Startup/Operation` and
  preserved the fixture's original state. A restart from a stopped copy on a
  Docker-managed Linux volume reproduced the same Queue startup failure. The
  original Queue database contained eight journal records and passed
  SQLite's read-only `quick_check`; that check does not validate the plugin's
  authenticated journal replay. Native ARM64 restart remains unverified.
- Installed Chromium confirmed artwork draft conflict resolution after native
  navigation, a disjoint handler merge requiring another Save, and an overlapping
  rule edit that preserved the draft and newer server revision. The handler
  and rule conflicts passed again on the upgraded contrast fixture. Unsaved
  handler and artwork drafts also survived native Back and Forward without a
  settings write. Chromium also confirmed Discord settings deep links,
  independent delivery filters, announcement embed preview and Undo, and
  History search and focus on close.
- Installed Chromium verified Close or Cancel, Escape, backdrop dismissal and
  focus restoration for the artwork-variable dialog, My invitations, and
  administrator Invitation Details and Deny. The invitation dialogs passed at
  320 and 390 CSS pixels on the contrast build, with no write on
  administrator dismissal.
  Handler Save, Duplicate and Delete had
  distinct styling. Cancel, Escape and backdrop dismissal of the explicit
  Delete confirmation preserved the draft and restored focus without a save.
- At 320 and 390 CSS pixels on the contrast build, Chromium checked Account
  Hub People role labels and expanded member actions, and Discord permission
  search, overrides, inheritance and discard without a settings write. At both
  widths, the active handler Save remained reachable after scrolling, inactive
  Save controls were hidden, and the local entry-point and artwork saves fit
  the viewport.
  Earlier Chromium checks covered GlassFin Notifications History at 390 pixels.
  Desktop Dark review also found crowded invitation columns and unreadable
  default link colors. The Invitations table now keeps readable columns in
  its scrollable region, and Account Hub and Discord Bridge links use the
  current theme. Installed Chromium checked the table and creator ID in Details,
  Escape and focus restoration, keyboard scrolling on narrow screens, and
  previous/next pagination across 26 pending requests on a separate fixture.
  The contrast build passed the invitation layout and keyboard checks at
  1440, 320 and 390 CSS pixels. Both Discord Bridge links reached their shared
  editors and, with the Account Hub My invitations link, stayed underlined
  and measured 7.53:1 to 9.03:1 against their rendered surfaces in native Light
  and Dark.
- Installed Chromium verified drag, click-to-place, keyboard placement and
  cancellation, and distinct wheel and Ctrl+wheel behavior in both canvases.
  Tap-to-place passed in Chromium touch emulation at 390 CSS pixels.
  On the contrast build, the four rule metadata provider labels and markers
  stayed distinct in native Light, native Dark and GlassFin. Chromium also
  checked handler user-list authoring, the separate Hold request and mixed-unit
  Delay controls, and automatic-rule hour, day and absolute date/time
  comparisons. In both canvases, opening Disconnect from beside a wire exercised
  its wider hit area, and dropping beside an output port reconnected the wire.
  Missing artwork or collection targets focused the relevant handler block
  without a save request.
- Installed library notice reads confirmed the seven-day setting, one-time
  first-view timestamp, Inbox retention immediately after viewing, and
  independent recipient state. Elapsed expiry was covered by clock-driven
  Notifications tests. The retained `jellyfin-suite-test-cb4376a7` fixture
  began an installed observation on December 9 at 01:57 UTC. Its viewed
  episode first becomes eligible for auto-archive on December 16 at 01:57 UTC;
  the separate recipient's first-view state was unchanged. Keep this server's
  storage and clock intact until the post-deadline Inbox and History checks.
- The current installed Inbox returned compact library movie and episode titles
  and separate grouping identities for the two synthetic items. On the
  upgraded contrast fixture, installed Private SyncPlay audited party creation
  and invitation creation and revocation without sending their self-confirming
  notices. Ending the party produced one concise Inbox notice.
- Installed Chromium at 320 and 390 CSS pixels verified saving
  and reading back a personal viewed-expiry setting, recipient isolation,
  rejection of eight days, first read while still in Inbox, dismissal, History
  search, local-date headings and focus restoration. History was checked
  with GlassFin. All 96 bell JavaScript
  checks, 244 Notifications module checks and 174 standalone Notifications
  .NET checks passed.
- An installed synthetic Push subscription read a published episode notice
  with the same title as Inbox and the short fallback for its empty body.
  The endpoint denied invalid proofs, cross-account reads and a valid proof
  after the subscription was removed. The Notifications package contents
  match the current build byte-for-byte. No message was sent to a Push
  provider; real-device delivery remains open.
- Under concurrent local review, the Deletion Requests store stopped at
  `Read/ReplayBudget` and preserved the original fixture state. The replay
  budget is unchanged. A timeout before an append now denies access with
  `429 QueueBusy` and `Retry-After`; a timeout after commit still freezes
  access. Neither path exposes unauthenticated state or repairs storage.
  The 19 checkpoint tests passed, including both timeout paths. The earlier
  fixture (`jellyfin-suite-test-caf203d3`) retains its original state.
- On the current package, installed automatic-rule preview and handler preview
  against a synthetic Sonarr-backed request separated native Favorites, Likes,
  partial and complete episode playback. Revoking TV-library access removed the
  user's matching watchlist and episode entries. The Sonarr connection had
  removal disabled.
- Installed presentation checks rendered a committed typed artwork value,
  changed the item's poster, and added it to the configured collection for a
  viewer with library access. A viewer whose library access was revoked could
  not see the item. Artwork sync did not change the request revision or Delay
  start time. Handler preview showed the elapsed Delay without a removal claim.
  After Undo, both the manually triggered artwork task and a native Jellyfin
  interval run restored the original poster in separate fixtures. The interval
  fixture first ran the task once to establish the completion record Jellyfin
  uses to schedule subsequent runs. Collection sync removed the owned membership
  while retaining the collection. The current package also passed the installed
  Sonarr-backed handler preview, artwork and collection sync, and manual task
  restoration after Undo.
- A separate Linux x64 installed fixture used the same Deletion Requests and
  Notifications archives (verified by SHA-256), disposable Radarr and Sonarr,
  synthetic files and explicit path mappings. The task waited for native
  consent, separate administrator approval and the real 45-second handler
  Delay. It removed the exact Radarr movie, only the selected Sonarr season,
  and the selected whole Sonarr series with per-file claims. Settled claims
  survived restart without repeating work. A second fixture withheld the
  response after Radarr removed a file and force-stopped only the disposable
  Jellyfin process. Restart retained the uncertain claim without another
  provider write. Read-only reconciliation verified the removed file and left
  the unexecuted remainder of the plan untouched.
- The published `v1.0.0` Linux x64 [two-boot upgrade](migration-consolidation-review.md#11-from-v100)
  to `artifacts/1.1-review-contrast/linux-x64/` preserved the sampled settings
  and history on both boots (`jellyfin-suite-test-4832e446`). No format
  migration was added.
- The full local suite passed after the replay-budget and layout changes:
  2,170 .NET tests across nine projects, all registered Node test and syntax
  groups, and offline packaging and catalog checks. One opt-in Arr read test
  was skipped by the suite; the separate installed fixture exercised real
  disposable provider instances. Live Discord and device Web Push delivery,
  physical touch and playback, and wider skin acceptance remain open. After the
  link color changes, 40 focused invitation, Discord permission and UI safety
  tests passed, along with 19 Queue checkpoint tests and 20 viewed-expiry and
  Push presentation tests.

### 1.0.0 publication and catalog repair (2026-12-08)

- `v1.0.0` at `a4f5e3d2c93ab1ffda55995607aff80a0158ad3c` published all 15
  platform ZIPs with checksum, SBOM and license assets plus the three suite
  manifests.
- Catalog publication failed after asset validation because the combined
  catalog publisher still required six identities per platform. The suite
  publishes five; the standalone Automatic Deletion Requests is retired.
- The publisher now compares the exact released identity set from
  `scripts/catalog-plugins.ps1`, rejects missing, extra or retired identities
  before any API call, and removes retired identities from newly published
  feeds and `releases.json`. Retired entries stay in git history only.
- Offline catalog tests cover the five-identity suite, single and suite
  publication, missing/extra/retired identities, retired-entry removal,
  immutable versions and idempotence.
- Re-dispatching `update-manifest` for `v1.0.0` from `368ed49` published
  `catalog` commit `5f4efb8bf4d2244c78ebf805ec672baf4528e22e`. All three public
  feeds list exactly the five current identities at `1.0.0.0` with ABI
  `12.4.0.0`, carry no Automatic Deletion Requests entry, and derive a five-key
  `releases.json`. A spot-checked catalog asset matched its published MD5, so
  the 1.0.0 packages are installable from the catalog again.

### 1.0 release workflow cleanup (2026-12-08)

- The Windows workflow test now handles CRLF. The installed storage fixture
  checks the consolidated rules API's `503 OperationUnavailable` response,
  isolation from Queue History, and recovery with the original rules file.
- The Seerr acceptance fixture installs Account Hub into a Docker-owned volume
  so Linux runners do not need to unlink Jellyfin-owned configuration files.
  The local Seerr 3.5.2 API and installed lifecycle run completed and removed
  both containers and their network.
- The public signup browser fixture retrieves the approved link from the
  requester's Notifications inbox. The installed Hub and Notifications check
  passed existing-session detection, validation before reservation, native
  sign-in, and used-link denial.
- The verified published anchor remains `v0.3.16` at
  `531538f7dffb7dc16c2b21ba5f70345f72bd5e48`. These test and workflow changes
  introduce no persisted format or migration revision.
- The GitHub-managed Automatic Dependency Submission job restores NuGet
  projects without the current Jellyfin target snapshot. It is separate from
  the repository's tests and release workflow. The snapshot requirement
  remains enforced.
- `plugin-release` now requires repository-owner approval in GitHub before
  publication. Required release jobs and catalog validation still run through
  the release workflow.

### Queue storage contention (2026-12-08)

- On a disposable copy of the stopped Queue store, the original 1.0 build
  returned `503 IntegrityUnavailable` when an exclusive SQLite lock blocked
  journal authentication. History still returned 503 after the lock cleared.
  The preserved sequence-127 copy authenticated with its closed request intact
  and crossed the 128-record checkpoint boundary on an ordinary boot. The
  original member-review incident did not record its first exception, so the
  injected lock does not establish what triggered that incident.
- SQLite `BUSY` and `LOCKED` while opening or authenticating storage, before a
  request can append a record, now return `429 QueueBusy` with `Retry-After: 2`.
  A blocked heartbeat records a coverage gap on recovery and still requires
  fresh native playback verification. Integrity failures and uncertain commits
  continue to stop storage access. The first storage stop logs only the
  operation, stage, error type and SQLite code when available.
- No stored format changed. The contention regression verifies the journal and
  seal are unchanged, and that the request, consent, approval and durable claim
  remain intact. Checkpoint interruption and tampering tests continue to cover
  the fail-closed paths. On the rebuilt Jellyfin 12.4.0 fixture, the same lock
  returned 429, appended no records while held, and released History to HTTP
  200 without a restart. The collector stayed running, recorded the coverage
  gap without treating it as verified activity, and preserved the request and
  authenticated history through a subsequent restart.
- An invalid seal on a separate fixture copy still returned
  `503 IntegrityUnavailable`, left the seal unchanged and kept Jellyfin
  available. The server logged one `Startup/HeadVerification` failure.
- `scripts/test.ps1 -Plugin deletion-queue` passed 968 .NET tests, 241
  web/tooling checks and the three-platform package and catalog fixtures.
  One opt-in Arr test was skipped.
- The rebuilt Linux x64 Queue package passed archive validation and all nine
  installed DLLs matched its checksums. The review fixture completed all 49
  mixed API requests. Chromium passed Queue History and keyboard refresh in
  GlassFin and native themes on desktop and emulated touch. Enhanced's optional
  Seerr metadata endpoint returned a separate 503 in the phone menu checks.
- Draft PR #4's previous commit failed hosted Windows workflow assertions and
  the installed-browser missing-rule-store scenario. That browser scenario
  deliberately removes Automatic Deletion Requests' rule file and expects
  409; its 503 is separate from the authenticated Queue journal contention.

### 1.0 member dialogs (2026-12-08)

- The updated Linux x64 packages are installed on `jellyfin-suite-test-da28fcdd`
  at `http://127.0.0.1:60437/suite/web/index.html#/home`. Sign in with the
  synthetic administrator `suite-admin` or member `suite-user` and the fixture
  password from the handoff. The member has **Sample inbox notice**; the
  read-only movie provider is `suite-radarr-review-54e93223`.
- Chromium checked the Watch parties visibility selector and public directory,
  the Notifications inbox and History, the Queue History keyboard refresh, and
  the simplified member My invitations view. It also created a private party,
  opened the member list, cancelled the end confirmation, and left the party.
  Both exact GlassFin imports returned HTTP 200 on desktop and emulated phone.
  A separate pass verified native Dark desktop and native Light phone with
  Branding CSS suppressed only in those browser sessions.
- Enhanced's four Calendar views, native refresh, Requests navigation,
  retained History and local Queue fallback passed again on the updated
  GlassFin install, with synthetic Calendar and Seerr read responses.
- The full `scripts/test.ps1 -Plugin all` run passed 2,161 .NET tests, 436
  root Web/tooling tests, separate plugin Web groups and package/catalog
  fixtures. One opt-in Arr test was skipped. Loading, error handling and
  retry coverage passed in the existing frontend suites.
- Workflow lint passed. The complete 1.0 package set passed archive, version,
  ABI, catalog, checksum, SBOM and license checks for all 15 ZIPs and three
  catalogs (Linux x64, Linux ARM64 and Windows x64). All five validated Linux
  x64 packages were reinstalled on the review server, and the GlassFin member
  pass confirmed successful History reads and both branding imports again.
- The Queue collector stopped again during the member review and the Queue
  returned `503 IntegrityUnavailable`. The stopped storage copy authenticated at
  journal sequence 127 and retained its request. A normal restart restored
  access without changing saved data; Chromium then received successful
  History and refresh responses in both theme passes. The failure trigger
  remains unconfirmed.
- The fresh installed suite upgrade verified all six `v0.3.16` Linux x64
  archive digests against GitHub before installation, upgraded to the five
  updated 1.0 packages, and passed after restart. See the
  [migration review](migration-consolidation-review.md#published-storage-samples-2026-12-08)
  and [manual checks](ui-checklist.md#installed-suite-10-review).

### Installed suite and storage follow-up (2026-12-08)

- Installed the five Linux x64 packages on Jellyfin 12.4.0 with Security 2.8.1
  and Enhanced 12.19.0.0. Chromium checked native Dark at desktop width and
  native Light at 390 px, then repeated the suite pass with GlassFin. Both exact
  Jellyfin branding imports below returned HTTP 200 on desktop and emulated touch.
  Account Hub showed a local Seerr load failure and retry. Discord Bridge's
  **Test connection** and its separate help worked by keyboard; its announcement
  editor restored the draft after **Use default → Undo**. Fresh Private SyncPlay
  settings made one directory read when opening **User overrides** and none
  on entry. Members could reach Notifications, Active and History, Watch
  parties and My invitations.

  ```css
  @import url("https://cdn.jsdelivr.net/gh/KBH-Reeper/GlassFin@latest/Theme/GlassFin-Theme-latest-stable.css");
  @import url("https://cdn.jsdelivr.net/gh/KBH-Reeper/GlassFin@main/Theme/Styling/BadgeStyling/PurpleStainedGlass.css");
  ```

- The current Windows `scripts/test.ps1 -Plugin all` run passed 2,161 .NET
  tests, 436 root Web/tooling checks, package and catalog fixtures, and the
  separate plugin Web groups. One opt-in Arr test was skipped; the separate
  disposable Seerr, Radarr and Sonarr provider checks used read-only requests.
- The local 1.0 release set passed validation for all 15 archives and three
  catalogs across Linux x64, Linux ARM64 and Windows x64. The review server’s
  installed suite binaries matched the validated Linux x64 packages by SHA-256.
- Installed GlassFin inbox checks measured 544 ms on desktop and 550 ms on
  emulated touch from **Move to History** to dispatch. Undo prevented the write;
  a committed move appeared in History. Reduced motion skipped the slide, and
  the compact popout kept long lists within the viewport. Mark read and permanent
  deletion retain five seconds.
- Matched 12-second member runs made seven or eight observed plugin requests
  while exercising the shortcuts and zero during settled idle, on each tested
  width and theme. After the Queue rebuild, the sequential GlassFin runs
  made seven on desktop and nine on phone, including one in-memory live inbox
  handshake. Both settled idle runs made zero. The authenticated Queue journal
  showed one scheduled heartbeat in the desktop active window and no entries in
  the other three windows. These samples are not whole-host benchmarks.
- In a separate installed API sample, equal 35-second idle and active windows
  each logged one Queue heartbeat and no other Queue write. The active window
  completed all 49 requests with 239 ms median and 601 ms p95 response time on
  the local disposable host. Queue storage and collector health held throughout.
- On the rebuilt install, Enhanced passed all four Calendar views, native
  filters and refresh, opening and retaining the matching Requests view, and
  cold-load fallback using synthetic read responses. The native media menu
  offered **Request removal** on the fixture movie and omitted it on the
  collection. A member created and cancelled a request through those menus:
  the authenticated journal recorded the creation and owner Undo. The mock
  Radarr endpoint received only metadata reads.
- The Queue write contention regression verified that a busy writer cannot
  execute a command or append a journal entry before the transaction begins.
  The API returns `429 QueueBusy` with `Retry-After: 2`. A busy heartbeat leaves
  the worker running but makes coverage incomplete. Recovery commits a gap and
  still requires fresh native playback verification. The 24 targeted storage,
  API and collector checks passed, including commit/seal interruption cases.
  A separate installed run returned `503 IntegrityUnavailable` after the
  collector stopped under mixed load. Its stopped copy authenticated and a
  normal restart restored health. The 49-request follow-up did not reproduce
  the incident; its original trigger remains unconfirmed.
- The checksum-verified installed upgrade from `v0.3.16` preserved settings,
  History and ownership through two boots. Published-binary storage probes
  also covered early Notifications layouts, Queue revisions 1 and 2, standalone
  and imported library notices, and published Private SyncPlay outbox leases
  and receipts. See the [migration review](migration-consolidation-review.md#published-storage-samples-2026-12-08)
  for the tested starting points and limitations.
- Physical touch, other skins, installed Windows, physical ARM64, live Discord
  and Push, and final-candidate destructive Arr effects remain unverified.
  Hosted exact-source acceptance, protected publication, and approval of the
  [proposed permanent test removals](test-cleanup-inventory.md#current-grouped-proposal)
  remain open.

### 1.0 release candidate review (2026-12-07)

- The published migration anchor remains `v0.3.16`,
  `531538f7dffb7dc16c2b21ba5f70345f72bd5e48`; this review did not change the
  planned 1.0 revisions.
  All ten [published Notifications storage scenarios](../../tests/notifications-published-upgrade/README.md)
  passed from the checksum-verified published binaries, including the three
  interrupted extraction checkpoints.
- The full Windows `scripts/test.ps1` run passed, including 2,154 .NET tests,
  436 root Web/tooling checks and the package and catalog fixtures. The opt-in
  Arr test was skipped in that run and passed separately with disposable Radarr
  7.0.3.10918 and Sonarr 4.0.20.3014. Those current-provider checks were read-only.
  The dependency freshness audit and workflow lint passed.
- Installed Account Hub passed its Seerr 3.5.2 lifecycle checks: discovery,
  native provisioning/sign-in, verified links, template quotas, drift and
  request reads, and native-deletion follow-up. All five plugins loaded
  together on Jellyfin 12.4.0 with native Security 2.8.1. The installed checks
  verified startup, dependency wiring, native permission boundaries and
  synthetic library notifications without configuring live Discord.
- Deletion Requests now rechecks on startup and committed changes, with a
  one-minute fallback while verification is pending. A damaged automatic-rule store cannot
  supply rule evidence or hold an independent manual Arr request. The shared
  diagnostics reader no longer starts a write transaction to check an existing
  schema.
- The full candidate set passed local validation: 15 archives, three catalogs,
  version/ABI, checksums, license inventories and archive safety. This is
  cross-packaging evidence, not installed Windows or physical ARM64 acceptance.
  Hosted exact-source acceptance and protected publication have not run.
- The rebuilt Deletion Requests-only Linux x64 package passed startup wiring,
  native authorization, workflow, rule and presentation checks without optional
  plugins. On the combined install,
  Enhanced 12.19.0.0 passed Chromium checks using the rebuilt Queue package:
  desktop Dark as an administrator and 390 px Light with touch emulation as a
  member. Synthetic removal dates and Seerr cards exercised all four Calendar
  views, explicit refresh, opening and focusing a request before Requests was
  loaded, retaining History after an Enhanced redraw, returning to All, native
  card permissions, and opening and closing the local queue. An injected
  Requests loader failure opened the selected request in the local Queue, and
  Escape dismissed it. The phone-width header shortcut now stays reachable
  when Enhanced's account controls overflow.
- The review server is `jellyfin-suite-test-138c725c`. See the newer
  [Enhanced controls review](#enhanced-calendar-and-requests-controls-2026-12-07)
  for the current URL. Physical touch, third-party skins, live Discord and Push,
  and destructive calls to current removal providers remain unverified.
- The published Notifications fixture covers its own migration and interruption
  cases. It does not establish every plugin's historical upgrade path or close
  the Queue connection-revision fences tracked in the project rules.
- Current contracts and update locations are in the [integration docs](../main/README.md).
  The [test cleanup inventory](test-cleanup-inventory.md#current-grouped-proposal)
  records the remaining proposed removals for approval.

### Enhanced Calendar and Requests controls (2026-12-07)

- The removal date filter, dated events and Requests tab share a removal accent.
  The filter sits in Enhanced's native legend. The Enhanced views use native
  refresh; the standalone Queue keeps its own refresh button.
- The root Web/tooling group passed 436 checks. Focused coverage distinguishes
  a same-period Calendar refresh from browsing or changing filters, and checks
  that a full Requests refresh reloads the open History view without resetting it.
- Installed Chromium checks and visual inspection covered the 1,280 px Dark
  administrator and 390 px Light member views. Native Calendar and Requests
  refreshes updated removal data, and one enabled Requests auto-refresh
  updated the open History view once. The Calendar test used a synthetic
  removal date; physical touch and third-party skins were not checked.
- The rebuilt Linux x64 package is installed on `jellyfin-suite-test-138c725c`
  at `http://127.0.0.1:57671/suite/web/index.html#/home`. See the
  [Enhanced manual checks](ui-checklist.md#enhanced-requests-and-calendar).

### Deletion Requests canvases (2026-12-07)

- The generated default handler uses **Administrator approved** for current,
  snapshot-bound native approval. When approval is optional, the block is
  unwired. Existing saved constant blocks keep their wiring and display as
  switches. No stored format or migration revision changed.
- Handlers and Automatic rules can name typed artwork wires on the canvas.
  A design uses those values through matching `{name}` tokens set to
  **From canvas**. Declared preset types still have to match. A change to the
  design’s variable scope requires a fresh rule evaluation before queued
  artwork can use it.
- Both canvases use compact True/False switches and distinct logic gates.
  Deletion Requests and Automatic rules passed 716 .NET tests with one
  opt-in live Arr test skipped. The focused Web and documentation groups
  passed 78 checks.
- Installed Chromium on Jellyfin 12.4.0 verified the false approval preview
  without an approval, keyboard switch operation in both canvases, and distinct
  AND, OR, XOR and Invert symbols in Automatic rules. It saved a named Boolean
  wire in a handler before the design used it, verified its value in the
  read-only preview, connected a named input in an automatic-rule draft, and
  saved the matching artwork token as **From canvas**.
- The canvas review server is `jellyfin-suite-test-e27da439` at
  `http://127.0.0.1:51261/suite/web/index.html#/home`. The separate Notifications
  and native removal-menu fixture remains available below. For manual review,
  see the [canvas checklist](ui-checklist.md#deletion-requests-canvases).
  Light/Dark and physical touch acceptance for these canvas changes remain open.

### Notification inbox and Deletion Requests controls (2026-12-07)

- Inbox cards show Jellyfin artwork with concise media text and a direct
  destination. Blocked notices without a destination link to topic settings.
  See the [compact popout review](#compact-notification-popout-2026-12-07)
  for the current Undo timing.
  Swipes do not submit consent. Permanent deletion checks recipient,
  visibility, archive state and the exact event ID. No stored format changed.
- New Push selections require browser permission and enrollment. Only fresh
  Important Push notices can raise a website popup. Chromium verified permission
  refusal, disabled Push choices and popup placement at desktop and phone
  widths with simulated permission and notice responses.
- On the five-plugin Jellyfin 12.4.0 fixture, native library intake and
  access checks passed. Installed Chromium rendered uploaded synthetic primary
  artwork for a movie and an episode, removed redundant legacy text and
  opened the native media page. The native menu excluded the collection;
  the eligible movie exposed request creation to the administrator and member.
  The member created and cancelled a real fixture request through the menus.
  The synthetic Radarr service supplied only metadata and file identity;
  automatic removal was disabled.
- Installed Chromium expanded a group and opened its media destination on a
  phone viewport with simulated group metadata. Blocked notices opened topic
  settings and returned to Blocked, or linked directly to the movie. Both
  mouse-left and emulated-touch-right Blocked deletion reached the installed API.
  A synthetic Seerr failure displayed allowlisted text beside the administrator
  connection control. Desktop mouse and paced Chromium touch emulation both
  verified Inbox read, hide, Undo, and History deletion against the installed
  API, with opposite swipe directions tested for History and Blocked.
  Revalidating unchanged rows leaves the active gesture in place; changed
  projections still refresh the list.
  Updated Chromium checks verified fixed-size swipe controls, the animated and
  reduced-motion highlights, a larger Undo button, and the grey pending state.
  Mouse clicks and emulated taps on Undo cancelled the History move before any
  write. The row menu dispatched the move about 1.6 seconds after activation.
  Quick swipes and subsequent taps still need a physical-device review.
- 1,026 .NET tests passed across Notifications and Deletion Requests.
  The root Web/contract group passed 435, the bell passed 96, and Private
  SyncPlay UI passed 81. Live browser push delivery, live Discord, live
  removal providers, third-party skins and physical devices were not verified.
- The retained fixture is `jellyfin-suite-test-7c35655a` at
  `http://127.0.0.1:53851/suite/web/index.html#/home`; the read-only provider is
  `suite-radarr-review-666026ce`. The member has disposable examples in Inbox,
  History and Blocked. See the [manual checklist](ui-checklist.md).

### Compact notification popout (2026-12-07)

- Swiping or choosing **Hide** gives half a second to Undo a move to History.
  Marking a notice read or permanently deleting it still gives five seconds.
  The pending row centers Undo; a confirmed dismissal slides out and collapses.
  The popout sizes to the list with a compact minimum for empty views and
  scrolls long lists within the viewport.
- The compact popout passed 436 root Web/tooling checks. After the timing
  follow-up, all 96 bell tests and 15 focused Web and documentation checks
  passed. Installed Chromium checked Dark with a mouse and Light with emulated
  touch, including Undo cancelling before any write, dispatch after about
  half a second, the slide and reduced motion, a shrinking empty Inbox and a
  scrollable long list. Physical touch and third-party skins remain unverified.
- The current Notifications review fixture is `jellyfin-suite-test-88fe2359`
  at `http://127.0.0.1:49208/suite/web/index.html#/home`. The member has a
  **Sample inbox notice** to swipe or hide from its menu.

### Enhanced and native Security integration review (2026-12-06)

- Enhanced 12.18.0.0 and Security 2.8.1 (assembly 2.8.1.1) loaded alongside
  all five suite plugins on Jellyfin 12.4.0. The native Security source review
  is recorded in [Security compatibility reviews](security-contract-review.md).
- The installed Security run verified native TOTP enrollment, mandatory
  factor challenge, fresh TOTP and recovery proof, completed-command replay
  handling, trusted-device revocation and force logout. Account Hub recovery
  required a verified, unblocked native session for the same account and
  browser; pending, wrong-account and revoked sessions were denied.
- The installed browser also completed a synthetic same-tab Account Hub link
  through real Security TOTP and returned to explicit, exact-account consent.
  No handoff was consumed before verification; there was no automatic link.
- Enhanced redraws reuse the open Deletion Queue and the Calendar’s loaded
  dates. The Calendar refreshes on entry, after a local request change or
  with **Refresh removal dates**. Requests renders a Deletion queue even
  when Enhanced has no Seerr section. With the Requests page disabled, the
  local queue remains available. Account Hub waits for navigation on the
  native sign-in screen; a bounded recheck is reserved for a pending return.
- The reviewed target build passed 2,148 .NET tests (one opt-in live Arr skip).
  All 419 root Web/contract checks passed after the mobile navigation correction.
- Installed Chromium passed the administrator workflow at 1,280 px in Dark
  and the touch member workflow at 390 px in Light and the default theme.
  Checks covered Calendar Day, Week, Month and Agenda, the removal filter,
  explicit refresh, opening the matching request, History retained through an
  Enhanced redraw, returning to Enhanced's All tab, and native card permission
  visibility. Calendar dates and Seerr cards used synthetic read responses
  with the installed Enhanced renderer. The matched Calendar runs made one
  initial queue read each and no further queue reads over 34 seconds at rest
  or on the tested upstream redraw.
  The focused regression also covers redraws with an expired cache age.
- Live providers, external Custom Tabs and Plugin Pages, third-party skins,
  and physical devices were outside these checks.
- The current disposable review server is `jellyfin-suite-test-b173aa31` at
  `http://127.0.0.1:51148/suite/web/index.html#/home`. Its served Deletion Requests
  asset matches the current source. It has no provider credentials or seeded
  scheduled removal. See the [manual checklist](ui-checklist.md).

### Suite polling, storage and settings review (2026-12-06)

| Plugin | Change and remaining timed work |
|---|---|
| Account Hub | Reading Seerr status no longer updates the store. Current-schema reads use a read transaction and unchanged operations leave the stored state alone. Committed work wakes the worker; retries, audit backlog and retention still have deadlines. Verified links and pending native deletions keep the 15-second fallback for account changes outside Hub. The native Web continuation no longer starts a timer on ordinary pages; navigation wakes it, with bounded rechecks only for a pending sign-in. |
| Notifications | An empty delivery batch does not start a write transaction. Renewing an identical Push subscription keeps the existing protected record. Administrator settings show a retry action if the page controls fail to load. The shared inbox retains its periodic permission and visibility checks. |
| Discord Bridge | Failed gateway starts use jittered exponential backoff capped at five minutes. Saving settings wakes the retry immediately. The Discord SDK handles liveness after startup. Connection status appears beside **Enable bot**, and **Test connection** still reads only. |
| Private SyncPlay | **Save settings** is enabled when a draft has edits. Waiting guest players check twice as slowly; active playback still uses its existing synchronization cadence and live access checks. The newer installed pass verifies deferring the user directory for fresh settings. |
| Deletion Requests | The Web client uses navigation, focus, visibility and session changes instead of a one-second interval. Timed refreshes remain only for the visible local bell, since the shared inbox has its own delivery path. Local notices check live access for candidate proposals only, once per proposal in the response. Scheduled coverage, approval, consent and dispatch safeguards are unchanged. |

No persisted format, authorization rule or published migration changed. The Seerr
regression observes SQL updates on synthetic storage: a status read and idle
tick issued none; committing a queued job issued one and woke the waiting worker.
This is statement-level evidence, not a comparison of physical disk bytes.

With the shared inbox installed, comparable disposable Jellyfin sessions made
two Deletion Requests notice/integration calls on the previous build and zero
on the current build over 34 seconds at rest. Opening **Active** and **History**
still made two proposal reads on each build. This measures browser requests
only; whole-host CPU, memory and latency were not benchmarked.

The focused Jellyfin-only run passed 2,148 solution tests with one opt-in live
Arr skip; 81 focused Seerr tests passed on the final store implementation. The
root Web/contract group passed 427, the Notifications bell passed 95, and the
Private SyncPlay UI and guest-state groups passed 81 and four respectively.
The five-plugin Jellyfin 12.4.0 install passed synthetic invitation,
authorization, library intake, consent and approval checks. Chromium exercised
all five administrator pages at 1,280 px Dark and 390 px Light, including a
Private SyncPlay save and recovery from a failed Notifications settings asset.
A Deletion Requests-only install verified the local bell's 30-second refresh,
touch opening and Escape dismissal.
The current review fixture is `jellyfin-suite-test-1b726710` at
`http://127.0.0.1:60644/suite/web/index.html#/home`; see the
[manual checks](ui-checklist.md).
Live Discord, live removal providers, native Security compatibility, skins and
physical devices were outside this run.

### Deletion Requests settings and wiring (2026-12-06)

- Requests applies status filters before paging. Overview exposes a
  revision-checked pause/resume, and Connections loads provider and delivery
  settings on demand. Radarr and Sonarr keep separate mappings and removal
  controls. Seerr is optional requester metadata; removing the saved local
  connection lets Account Hub supply it again when available.
- Connections, Automatic rules, Handlers, Manual Requests and Artwork expose
  authoring help and draft exchange. Connection examples contain synthetic
  paths only. Rule and handler testing uses read-only traces that distinguish
  active, inactive and unavailable paths. Collection blocks can search for a
  native collection and retain its identity in the draft.
- Presentation-only rules can update verified artwork and collection membership
  without submitting removal requests. Unrelated preset changes preserve the
  evaluated actions; compatible design edits can reuse the verified inputs.
  Pause restores plugin-owned presentation; it does not replay uncertain
  removal effects. No persisted format changed in this pass.
- The Deletion Requests .NET suite passed 612 tests. The Automatic Deletion
  Requests suite passed 101 tests and skipped one opt-in live Arr check.
  The focused Web and documentation run passed 232 tests.
- The isolated Jellyfin 12.4.0 install with standalone Notifications passed
  exact-source asset, native authorization, consent and approval checks. A
  synthetic library walkthrough showed that Test changed neither artwork nor
  collection membership nor removal requests. Running the saved
  presentation-only rule applied both effects with zero removal submissions.
  An unrelated preset save kept the artwork; a compatible design edit rerendered
  it without rerunning the rule. Pause restored the original image bytes and
  collection membership, a stale resume was rejected, and a current resume
  reapplied the presentation.
- Installed Chromium exercised the administrator workspace at 1,280 px with
  Jellyfin's Dark dashboard theme and 390 px with its Light dashboard theme.
  Checks covered Active/Closed filters, keyboard help, connection draft exchange,
  delivery settings without Account Hub, rule traces and Clear trace, collection
  search with mouse and emulated touch, handler preview, manual permissions,
  Artwork and Diagnostics. The 390 px member run checked Active, History and
  Escape dismissal. Physical devices and third-party skins were not checked.
- Review fixture: `jellyfin-suite-test-6d164c0b` at
  `http://127.0.0.1:49417/suite/web/index.html#/configurationpage?name=DeletionQueueAdmin`.
  See the [manual UI checks](ui-checklist.md) for administrator and member review.
- The repository-wide wrapper remains blocked on the changed optional Security
  contract; focused fixture builds used a fresh Jellyfin-only target. Release
  packaging also has outstanding Playwright and `actions/setup-node` freshness
  checks. Live-provider acceptance remains separate.

### Suite desktop and phone UI (2026-12-05)

- The five plugin settings pages share tab, help, and feedback styling while
  retaining their existing sections. Account Hub People and Private SyncPlay
  user overrides stack by account at narrow widths. Discord embed example and
  default actions use draft Undo. Notifications separates topic defaults from
  advanced routing and shows save feedback beside the edited type. Deletion
  Requests keeps post-submit feedback in its existing dialog.
- Shared administrator enhancement handles changed DOM subtrees instead of
  rescanning the full page for each status update. Notification card previews
  render on demand. No new polling, storage revision, or API permission changes.
  This pass did not benchmark whole-host performance.
- 372 focused Web and documentation tests and 95 inbox Web tests passed.
  An isolated Jellyfin 12.4.0 install of all five plugins passed permission and
  wiring checks. Installed Chromium exercised administrator pages and member
  dialogs at 320, 390, and 1,200 px, using Jellyfin's Light and Dark themes.
  The member run included the inbox, personal preferences, My invitations,
  Deletion Requests history, and creating and ending a watch party. Consent and
  approval browser scenarios used synthetic request effects. One rapid
  navigation run also hit a native Jellyfin scroll-button callback after
  detachment; the same plugin views passed on rerun. The
  [manual UI checks](ui-checklist.md) cover the changed controls and roles.
- Review fixture: `jellyfin-suite-test-937c5965` at
  `http://127.0.0.1:56511/suite/web/index.html#/home`. Third-party skins,
  physical phones, live provider delivery, and the optional native Security
  integration were outside this fixture.

### Notifications read behavior and scoped settings (2026-12-05)

- Inline notices can be marked read when their full message passes through view
  during inbox scrolling. Notices with more behind **Details** require an
  interaction or an explicit read action. Collapsed groups do not mark their
  notices read. Read updates check current access and the notification version.
- The same four delivery modes appear in personal and administrator settings.
  Per-notice **Settings** reveals the most specific available topic. Existing
  saved modes and producer type keys are retained; no storage revision changes.
- The 412 Notifications .NET checks, 95 inbox Web checks, and 57 related
  Web, documentation and fixture-runner checks passed. The disposable
  Jellyfin 12.4.0 five-plugin install passed the permission and wiring checks.
  Installed Chromium at 1,100 px and 320 px checked scrolling, keyboard
  **Details**, scoped settings, return focus and unread counts using synthetic
  notices. Third-party skins and physical devices were not checked.
- Review fixture: `jellyfin-suite-test-620039b9` at
  `http://127.0.0.1:57088/suite/web/index.html#/home`, with unread sample notices
  for the synthetic ordinary-user login provided in the review handoff.
- The repository-wide wrapper stopped on the unreviewed optional Security
  contract. Focused build and fixture evidence used a fresh Jellyfin-only
  target snapshot; this is not release or native Security acceptance.

### Notification delivery labels (2026-12-05)

- The administrator type catalog and personal settings read the same delivery-mode
  labels from the server. Existing `importance` values and event type IDs remain
  valid; there is no storage migration for these labels.
- A disposable Jellyfin 12.4.0 server with all five local plugin builds passed
  installed integration checks. Chromium verified producer labels, administrator
  default saves, and ordinary-user preference saves, inheritance and keyboard
  Back at 320 px. The Notifications backend (411 tests), notification Web suite
  (93 tests) and related Web/doc suites (130 tests) passed. Physical push
  delivery and third-party skins were not checked.
- Review fixture: `jellyfin-suite-test-04c82318` at
  `http://127.0.0.1:57842/suite/web/index.html#/home`.

### Notifications inbox and preferences (2026-12-04)

- Installed standalone Notifications on disposable Jellyfin 12.4.0. Chromium
  checked the inbox and preferences at desktop, 390 px, 320 px and a short
  landscape viewport. Native Light and Dark checks covered the panel and
  importance dropdown contrast.
- The installed browser checked keyboard navigation, scroll and focus
  restoration, marking read, hiding, History and Blocked. A touch-capable
  browser profile using an ordinary account checked preferences and recovery
  from a simulated inbox load error. The notification Web tests and related
  settings tests passed. Physical devices and third-party skins remain for
  manual review.
- The isolated review fixture is `jellyfin-suite-test-a8fc5959` at
  `http://127.0.0.1:54757/suite/web/index.html#/home`. Use the synthetic
  credentials provided in the review handoff.

### Watch parties permission autosave (2026-12-04)

- Party-wide permissions save after a short pause or on normal popup dismissal.
  Guest disable requires inline confirmation; clicking the former switch
  position cancels. All 81 Private SyncPlay Web tests passed. Installed
  integration checks passed on Jellyfin 12.4.0. Installed Chromium checked
  the debounce, the original-position cancel target at desktop and narrow
  widths, reduced motion, keyboard cancellation, and saving the final draft on
  Escape. Third-party skins remain unverified.
- A follow-up installed Chromium check at desktop, 360 px and 320 px verified
  equal side-by-side confirmation buttons with the warning below, cancellation
  at the former switch position, and the centered **Leave party** and **End party**
  row. Button and switch motion, reduced motion and end-party confirmation were
  also checked. All 81 Web tests passed after the layout change.
- The Watch parties header and compact end-party confirmation were checked in
  installed Chromium at desktop and 320 px. The review covered the badge colours
  and spacing, centered footer labels, native settings handoff, and backdrop
  and Escape dismissal with focus restoration. All 81 Web tests passed.

### Compact Watch parties invitations (2026-12-04)

- Installed Chromium checked the inline **Link options** controls and larger,
  centered guest switch. The generated link uses a 4:1:1 layout with **Copy**
  and **Revoke**, and **Done** is centered below. The review covered desktop
  and narrow widths, relative minute/hour/day expiries, and direct revoke.
  The 71 Private SyncPlay Web tests and installed integration checks passed.

### Watch parties browser and live members (2026-12-03)

- The Web dialog has one party browser, with separate member and permission
  sections. The same browser includes badged private parties for eligible
  administrators when enabled. Discovery exposes native playback state and
  only media the requesting account can access. Administrator browsing is
  disabled by default; existing configurations need no migration.
- The open Web dialog waits for scoped server change signals. The 20-second wait
  deadline renews native session and role checks without refreshing unchanged
  snapshots. The browser cancels its wait on close, navigation or when hidden.
  Native wait-timeout playback updates use the existing active-party safety tick
  only while a party is waiting; smooth progress uses a local display timer.
- On disposable Jellyfin 12.4.0, installed checks verified private discovery
  isolation, opt-in and same-origin administrator joining, public ordering,
  restricted-media redaction, playback state and live membership. The native
  playback/queue handoff, moderation and guest isolation checks passed.
  Chromium exercised keyboard guest-link creation and revocation, live
  roster updates with an unsaved viewer-limit draft, the native SyncPlay
  settings editor, and public progress updates. Third-party skins and
  physical devices were not exercised.
- Focused checks passed: 272 .NET tests, 70 Web tests, and 4 documentation
  tests. Installed Chromium verified that toggling administrator browsing updates
  the same open table, that only eligible administrators see the private row
  and badge, and that the row joins through native SyncPlay. The unmanaged-group
  Web test confirms that the recovery action leaves via Jellyfin without
  exposing the plugin's invitation or owner controls.
- Installed Chromium verified that **Create party** prefills the signed-in
  user's `username's party` and saves a custom name when edited.
- The refreshed popup keeps creation in place and hides discovery on devices
  that have joined a party. Discovery shows the viewer count and at most four
  icons per row. Restricted queues show generic icons. The .NET and Web
  suites passed 272 and 71 checks respectively, including the avatar limit
  and recovery from a lost create response without repeating it. Installed
  Chromium covered the stock Dark and Light themes, the visibility switch,
  click-away dismissal without background scrolling, and creation from Home
  and from the native player without closing the dialog or stopping playback.

### Shared Seerr requester connection (2026-12-03)

- Deletion Requests uses Account Hub's effective Seerr connection for read-only
  requester evidence when no separate Queue endpoint is saved. Account Hub
  retains the credential and applies its network restrictions. Existing Queue
  settings, pending-request decline and historical reconciliation keep their
  own connection. No database or settings format revision changed.
- The .NET solution passed 2,142 tests with one opt-in Arr test skipped;
  the root JavaScript suite passed 416. The requester regression covers local
  precedence, a cleared local key, and rechecking verified ownership without
  granting consent or pending-request decline access.
- On installed Jellyfin 12.4.0 with a synthetic HTTP provider, the Queue test
  used the Hub key without copying it, picked up endpoint and key changes,
  rejected the wrong Jellyfin association and honored Hub's private-network
  setting. Ordinary users were denied the settings and test APIs. Chromium
  checked the administrator Connections tab, read-only address, blank local
  key and keyboard-accessible test result. Deletion Requests and Notifications
  also passed the installed checks without Hub. Live Seerr and third-party
  skins were not exercised in this pass. Local evidence is under
  `artifacts/seerr-sharing-run/`.

### Access templates, invitations and workflow settings (2026-12-03)

- People uses a debounced name filter and offers per-user and bulk template
  assignment. Native administrator/owner protection, assignment and template
  revisions, existing overrides and queued effect claims remain enforced.
  The focused regression rejects a protected batch atomically and processes
  committed work after reopening the store.
- Authorized administrators can view saved internal provider addresses in
  settings. Ordinary-user APIs and links do not include those addresses. Hub
  stores an optional public Seerr address separately; Deletion Requests uses
  its Seerr connection for server-side metadata only.
- Collection blocks accept Jellyfin collection IDs in manual and automatic
  workflows. Existing versioned documents and pending work still resolve
  saved collection-preset references. The Artwork editor creates artwork
  presets only; mixed legacy imports are rejected there as a whole. No
  database migration or existing collection-membership authority changed.
- The .NET solution passed 2,141 tests with one skip. The root JavaScript
  run passed 416 tests; the Notifications bell run passed 92. Jellyfin
  12.4.0 installed permissions, wiring and invitation profiles passed.
  Chromium passed administrator/member address visibility, template save and
  assignment, decision icons in Accounts and Notifications, entry-point focus
  and scroll, artwork layout tabs and collection create/search. It also
  checked wrapped permission labels, narrow-width fit, and settings controls
  in Light and Dark. The temporary browser helper was retired.
  The optional latest native Security source contract changed during
  rediscovery; the local UI fixture uses Jellyfin without native Security
  and does not claim new Security compatibility.

### Usability and idle work (2026-12-03)

| Area | Change and verification boundary |
|---|---|
| Account Hub | People loads membership and Seerr link summaries in parallel. Approval notices and invitation-related Seerr handoffs wake after commit and read the durable queue on startup. Timers cover retry deadlines or the next due handoff. The installed invitation flow covered approvals, native signup, the queued Seerr handoff and requester-only inbox access. |
| Notifications | Notification types and delivery history load on demand. Delivery history moved to Diagnostics. A normal settings open now requests settings, library and Push; the old mount also fetched types and delivery history. The installed browser checked the three initial requests and one request when opening each disclosure. |
| Notifications and Discord Bridge | The library workers wait for committed intake or the next stored deadline. An already-due Bridge job still uses the five-second fallback while the gateway is unavailable. The installed library scenario covered one durable Bridge intake per synthetic movie/episode, interest filtering, access changes and rescan deduplication. |
| Discord Bridge | Settings retain an unchanged encrypted token without re-encrypting it, and legacy settings clients preserve a saved embed. The optional Hub audit follows a successful local commit. Library preview uses synthetic data and stays within native administrator/origin authorization. |
| Deletion Requests and Automatic rules | User controls inherit Jellyfin styles and supported semantic colors; safety states retain labels. The visible-client fallback reuses its session lookup. The coverage heartbeat and native authorization, activity, consent, approvals and claims remain in place. |
| Private SyncPlay | The designer shows loading, error, unsaved and saved feedback. Maintenance reuses each user's native lookup within a single sweep; expiry, revocation and per-delivery checks remain in place. |

The idle comparison concerns work-discovery queries: the old library loops woke
every five seconds, and the Hub invitation work loop every thirty seconds.
With healthy storage and empty queues, those loops now do a startup read and wait
for work or cancellation. This is a scheduling comparison, not a CPU, memory or
latency benchmark. No database schema or shipped migration changed for this pass;
the optional v1 Discord template defaults to the previous card when absent.

The worktree scan found no personal home-directory reference in 800 tracked or
non-ignored source and documentation files. Candidate builds were local Linux x64
archives on the reviewed Jellyfin target, not exact-source GitHub release evidence.
The [test cleanup inventory](test-cleanup-inventory.md#current-grouped-proposal)
lists the remaining proposed cosmetic assertions and superseded local helpers.

- The full .NET pass before the final Bridge changes passed 2,138 tests with one
  skip. The final Bridge pass passed 90 tests, including an intake wakeup and
  due-work pacing regression. Account Hub passed 456 and standalone Notifications
  passed 172 tests on the final source.
  The JavaScript runs passed 432 root, 92 Notifications bell and 68 Private
  SyncPlay UI tests, plus registered component checks.
- The standalone Account Hub `--v1-flows` run passed after template copying
  started accepting Jellyfin's compact user ID format. The fixture rejects an
  invalid ID with HTTP 400 and checks that the workspace revision stays unchanged.
- Installed Jellyfin 12.4.0 checks on the final local packages covered native
  authorization, Discord embed validation and preview, legacy settings writes,
  movie/episode intake, deduplication and requester-only one-time signup links.
  Chromium checked all five settings surfaces in Light and Dark, including the
  Discord example, validation, save, reopen and reset. A separate fixture on the
  same packages passed abrupt restart and read-only integrity, foreign-key and
  native identity checks across eight databases. The temporary browser helper
  was retired after recording the run.
- The read-only release gate still reports Playwright 1.65.1 → 1.65.2 and
  `actions/setup-node` v7.1.0 → v7.2.0 drift. Live Discord, third-party skins
  and physical-device acceptance were not run.

### Native Security and Account Hub audit (2026-12-01)

- Installed the current Account Hub Linux x64 package with Jellyfin 12.4.0 and
  the checksum-verified Security 2.7.0 release. Native TOTP enrollment and sign-in,
  fresh administrator proof, one-use recovery-code consumption, trusted-device
  revocation and force logout passed. Invalid proof and reuse on a new command
  were denied; replay of a completed command kept the original result.
- Installed API and Chromium checks used synthetic recovery links. A verified
  target-account session enabled password reset without a second factor prompt.
  Signed-out or separate browsers, a different account, an API key, and
  unverified, pending and revoked sessions did not authorize recovery. Denials
  preserved the link; completion consumed it, rejected the old password,
  revoked sessions and preserved native factor enrollment.
- Native `/Users/New` and Hub invite redemption completed concurrent distinct-
  and same-name checks on the same host. Native queue saturation and abandoned
  requests passed. With one committed client's reply withheld and one partial
  request still open, a forced container kill left exactly the committed account
  after restart; further creation succeeded. The reported spontaneous
  account-creation crash did not reproduce. This did not interrupt the native
  account and password commits mid-write or exercise third-party direct callers.
- The installed native sender reached Hub's token-free HMAC receiver through an
  isolated HTTPS proxy under `/suite`. Default private-target policy and an
  untrusted certificate each blocked delivery. With private targets explicitly
  allowed and the fixture certificate trusted, native test sends reached the
  audit. The old signing secret, tampered bytes and expired timestamps were
  rejected. Both sides resumed delivery after rotation. The audit found and fixed
  an incorrect HTTP 500 for over-limit bodies. Fixed-length and chunked bodies
  above 64 KiB now return 413. The receiver enforced its ingress rate limit and
  classified the same signed body as a duplicate after restart.
- Native user deletion revoked access and removed the Jellyfin account, but
  Security 2.7.0 still listed the deleted account's trusted-device row, including
  after restart. Hub reflected the same row in its administrator view. The old
  session was denied. Native administrator device revocation removed the
  retained row; complete factor cleanup was not established.
- Account Hub, Security, lifecycle and Notifications suites passed 886 .NET
  tests; 33 focused web and route checks passed. Hub also passed a separate
  installed run without Security. Local reports: `artifacts/native-security-audit/`.

### Deletion Requests authoring and previews (2026-12-01)

- Automatic rules and library inputs, handlers and handler blocks, manual entry
  points, and artwork and collection presets have native JSON exchange and
  downloadable AI guides. Imports accept compact and hyphenated Jellyfin IDs,
  validate without saving, and put new work in drafts. Rule-bundle append remaps
  internal connections without replacing existing rules. Importing blocks into
  an enabled handler opens a disabled copy.
- The automatic rule starter reviews media added over 90 days ago and starts
  disabled and disconnected. Manual starters cover selected accounts,
  administrators, non-administrators, and fallback, all disabled and denied.
  Saved workflows and the published upgrade path are unchanged.
- Test reports separate results, block signals, evidence, and presentation
  actions, with collapsible rows, highlighted JSON and an exact raw YAML
  download. No persisted format changed.
- The final Linux x64 package passed package and catalog validation. On the
  final source, 126 JavaScript and documentation checks, 39 focused Queue
  checks, and 101 Automatic Deletion Requests checks passed. The opt-in live
  Arr metadata check was skipped.
- Installed Chromium on disposable Jellyfin exercised JSON paste, file import,
  guide and JSON downloads, and structured handler and automatic-rule previews
  at desktop width and at 400 CSS pixels with touch emulation. The workflow
  made no save, run or sync calls. Native-theme visual review and physical
  touch are still manual checks.

### Artwork variables and canvas overview cards (2026-11-30)

- Canvas overview cards wrap their contents and grow with their rows. Wires
  follow the row centers. Artwork text highlights default and user-defined
  variables; **Add variable** inserts a typed variable into the selected
  text layer. The canvas type picker updates the preset draft across both
  layouts. Only variables used in text become block inputs.
- The installed Jellyfin 12.4.0 Linux x64 build passed Chromium checks for
  unclipped overview cards in Light desktop and Dark at 400 CSS pixels.
  Desktop checks saved a variable reused across both layouts. The touch
  emulation opened the canvas variable popup within the narrow viewport.
  There were 124 passing focused JavaScript and documentation checks.
- The compact variable menu opens beside tokens in **Layer text** and on the
  canvas. Installed Chromium verified clicks, keyboard focus restoration and
  Escape in Light desktop, and taps and outside dismissal in Dark at 400 CSS
  pixels. Changing a type through the menu made no save request.

### Deletion Requests preset editors (2026-11-30)

- **Collections & artwork** lists saved artwork and collection presets with
  direct Edit and New actions. Back to presets keeps draft edits in the page.
  A confirmed save applies only to the open preset. Sync and legacy controls
  are under Artwork and collection maintenance.
- Chromium on disposable Jellyfin 12.4.0 opened saved presets over an insecure
  HTTP origin without `crypto.randomUUID`. The installed Linux x64 package
  saved and reopened artwork in Dark desktop, then created, reopened and saved
  a collection draft in Light at 400 CSS pixels. The browser checked keyboard
  focus, both artwork layouts, the maintenance disclosure and confirmed deletion.
- 51 focused JavaScript checks passed. The refreshed local three-platform
  release set passed validation for all 15 ZIPs and three catalogs. No persisted
  format changed. User visual review and physical touch remain open.

### Deletion Requests release cleanup (2026-11-29)

- Request detail, its status alias and item context no longer run or persist
  verification during a read. The background worker owns re-evaluation;
  interrupted checks cannot replace a newer request revision. Startup claim
  recovery has one owner and retains original claims.
- Normal and Enhanced Seerr saves both verify the authenticated Jellyfin
  association before committing. New intake requires Notifications even on
  route spellings with optional trailing slashes and mixed case. Date and
  requester conditions distinguish confirmed absence from unavailable evidence.
- Notifications and audit dispatch wake after committed work and at persisted
  retry, expired lease and receipt deadlines. A separate one-minute readiness
  check does not scan the outbox or reopen Queue storage when idle and health
  is steady.
  The web fallback checks only while visible. Rule evaluation serializes only
  selected native metadata. No whole-host CPU or latency comparison was run.
- The administrator workspace omits journal and bulk playback diagnostics
  from its normal status read. The bounded request journal loads on disclosure;
  request details and highlighted technical data render on demand. Disposable
  Jellyfin 12.4.0 and Chromium verified this at 1320 and 390 CSS pixels, along
  with Connections, rule preview and consistent denial from both request
  detail routes for inaccessible fixture media. No write command was sent.
- 594 Deletion Requests .NET checks, 101 automation .NET checks (one live Arr
  test skipped) and 197 JavaScript checks passed. No persisted revision changed.
  Automatic removal remains fenced pending uninstrumented installed acceptance.
- The official freshness check passed the Node.js 26.13.1 toolchain and still
  reported suite blockers: Dapper 2.1.89 versus 2.1.100, and cloudflared
  2026.11.1 versus 2026.11.2 with a stale digest. The local publish build is
  not exact-source release packaging evidence.

### Deletion Requests administrator UI (2026-11-29)

- The administrator dashboard uses action shortcuts, active/closed request
  filters, provider-specific saves and removal opt-ins, and a compatible
  output picker in both graph editors. Reference details are disclosed where
  needed; Diagnostics stays last.
- On disposable Jellyfin 12.4.0, all eight administrator sections loaded
  under native Light and Dark palettes at 1320 and 390 CSS pixels. The
  desktop check opened both wire pickers; the touch-emulated check opened the
  rule picker. Checks also covered review dismissal and focus, manual route
  navigation, portrait/landscape selection and a read-only presentation
  preview. The installed checks issued no request, save or removal commands.
- 197 JavaScript checks passed, including draft-only wiring and explicit
  provider opt-in payloads. Physical touch, custom skins and user visual
  acceptance were not verified.

### Manual intake and presentation presets (2026-11-28)

- Targeted checks covered manual save payloads, existing permission overrides,
  typed preset authoring, rule and handler presentation without a removal
  outcome, and preservation of administrator-added collection memberships.
- On disposable Jellyfin 12.4.0, the workflow API rejected duplicate
  priorities. Browser checks opened a named Manual Requests entry with its
  description and priority, opened a centred New card dialog, and verified
  that the keyboard block inspector had selectable JSON, no buttons and
  closed when focus moved away.
- An installed rule with its removal output disconnected previewed read-only,
  rendered an unwired input as `Unavailable`, changed actual Jellyfin artwork
  and collection membership for synthetic media, and created no request.
  Disabling the rule restored the original artwork and removed the membership
  added by the plugin. Automatic media removal remained unavailable. Native
  Light/Dark and narrow/touch acceptance remain open.

### Deletion Requests canvas and presentation (2026-11-28)

- The Deletion Requests suite passed 589 .NET tests; 158 targeted JavaScript
  checks passed. The presentation fixture covered verified collection actions,
  native account revocation, preservation of administrator-added memberships,
  and restoration of original artwork.
- On disposable Jellyfin 12.4.0, Chromium verified keyboard reconnect, cross-tab
  handler selection, stable request review sizing, and a revisioned per-handler
  artwork save. The installed read-only workflow API previewed a Delay →
  Add to collection graph. Actual collection and artwork mutations were tested
  with synthetic native-service adapters; installed effect and narrow/theme
  acceptance remain open. Automatic media removal remains unavailable.

### Administrator settings simplification (2026-11-21)

- Reviewed the five shipping settings pages against the UI rules. Accounts
  People supports Enter-to-search and clears selection without refetching.
  Deletion Requests Overview leads to the request list; the Automatic rules
  wiring remains the first view. Discord shows connection setup first and
  moves integration health to its own Diagnostics tab. Notifications makes
  local audit an optional disclosure with a readable, exportable table.
  Private SyncPlay shows party defaults first and groups secondary settings.
- The 421 registered JavaScript checks passed, including search deduplication,
  local selection clearing, optional Discord integration states, and safe
  handling of audit content and exports. The five-plugin installed integration
  checks passed on Jellyfin 12.4. A current-build Chromium smoke check passed
  People search by Enter, Requests navigation and automatic rules entry,
  Notifications audit loading, Discord integration diagnostics, and reopening
  collapsed invalid fields in Discord and SyncPlay. No change to API authority,
  migration formats, or removal opt-in. See the [manual UI checklist](ui-checklist.md)
  for Light, Dark, keyboard and narrow-viewport review.

### Plugin-local Diagnostics, inbox and rule wiring (2026-11-21)

- Each plugin's settings ends with its own administrator **Diagnostics** tab.
  No standalone Jellyfin page is registered. Error history is scoped to the
  plugin; storage and recording level remain shared. Deletion Requests keeps
  its safety checks, transitions and task links together in that tab. The
  standalone automation wrapper and page no longer build; published package
  history and the in-place rules migration are retained. No persisted revision
  changed in this pass.
- On Jellyfin 12.4, installed Chromium passed all five Diagnostics tabs and a
  separate Discord-only installation: last-tab placement, no standalone page,
  scoped error lookup, selected clearing, revisioned recording level, ordinary
  user denial and Discord unsaved-token/proof cleanup. No page errors were
  reported. No live Discord or native Security enrollment was used.
- Earlier installed Chromium passed native artwork/item navigation, default
  library wiring, editor focus and persistence of a disabled sample rule.
  The current installed Accounts People and Audit checks passed separate service
  badges, administrator action protection, timestamps and raw event disclosure.
  Installed inbox checks passed card-title navigation with no separate action,
  accessible read state, and a successful type-mute write with confirmation.
  Automated checks passed: 2,084 .NET tests (one live Arr metadata test skipped),
  420 registered JavaScript checks and 92 inbox tests. Manual theme, physical
  touch and third-party skin review remain open.
- Official packaging is blocked by current Node.js and Dapper freshness
    findings. Installed evidence uses local fixture-only packages, not release
    artifacts. No publication occurred. Automatic removal remains disabled;
    see the Deletion Requests provider and installed-host evidence below.
- A focused Deletion Requests rerun passed 57 Arr tests, including exact
  movie/series/season scope, authorization races, durable claims and lost
  responses without replay. These are adapter, local journal and host-fixture
  tests, not destructive acceptance against installed Radarr/Sonarr.

### Earlier suite UI and wiring pass (2026-11-20)

- Shared integration badges distinguish loaded plugins from verified features.
  The dashboard no longer probes the retired Automatic Deletion Requests
  settings API or advertises its old scheduled task. Removed its unregistered
  task, controller and settings markup; the handoff page and the rule editor
  scripts consumed by Deletion Requests remain. The fixture accepts an aggregate
  catalog containing the retired package without installing a second owner.
- Account Hub invite details show the same state badge as the table. Deletion
  Requests labels request state, consent and activity; its dashboard
  confirmations and Private SyncPlay popouts support safe backdrop dismissal.
  Notifications labels unread items; Discord Bridge separates bot state from
  settings and test feedback.
- Local builds of all six packages succeeded against Jellyfin 12.4. The
  solution tests passed (2,084 passed; one live Arr read test skipped), along
  with 285 selected frontend checks and eight fixture regression checks.
- The five-runtime installed integration run passed without native Security
  enrollment or live Discord. A separate browser review verified the installed
  retired package handoff to Deletion Requests and opened the Discord Bridge
  settings, Notifications inbox and Private SyncPlay launcher in Dark. The
  extended combined invitation-profile run did not complete; the earlier
  Hub-only invitation results remain separate.
- Official packaging stopped at the PowerShell archive download deadline; the
  review server uses disposable packages built with the verified 12.4 snapshot.
  No published artifacts, migrations or removal opt-in changed. See
  [manual checks](ui-checklist.md#what-to-check) for theme, touch and skin acceptance.

### Account Hub invitation dialog (2026-11-20)

- Follow-up: added matching status badges and direct **Approve** / **Deny**
  actions to the profile popout and dashboard. Denial is terminal and never
  issues a signup link. The optional, bounded reason is shown to the requester,
  not other regular users or as a replacement for the private administrator note.
  Outside-click dismissal clears the draft and returns focus.
- Passed 447 Account Hub .NET tests (including injected migration interruption
  and reopen), 63 selected JavaScript checks, and installed Jellyfin 12.4 denial
  checks for authority, visibility, validation, retries and no reissue. In
  Chromium Dark, an administrator denied a request and the requester saw the
  reason in the profile popout. Outside-click and fresh proof were exercised in
  JavaScript tests; touch, Light, third-party skins, the dashboard walkthrough
  and an enrolled Security fixture still need review.

- Added **My invitations** to the Jellyfin 12.4 Web profile dropdown. The
  dialog handles personal creation and link management, and offers a separate
  pending-approval view to current native administrators. Profile and
  permission settings remain in the dashboard; the direct URL is a fallback
  when a skin replaces the supported menu markup.
- Passed 447 Account Hub .NET tests, 59 selected JavaScript checks, and the
  disposable installed invitation-profile scenario. Installed API checks
  rejected anonymous and regular-user approval-queue reads; a confirmed
  approval removed the request from that queue.
- In installed Chromium with Jellyfin's Dark theme, verified personal request
  creation, administrator approval without displaying the link, unchanged
  page navigation, and Escape returning focus to the avatar. Fresh proof was
  covered by the frontend contract test, not an enrolled Security fixture.
  Light, narrow/touch and other skins remain manual checks.

### Account Hub shared creation queue (2026-11-20)

- Replaced the temporary native creation override with a bounded queue shared
  by native **Add User** and Hub invitations. Jellyfin runs the native handler
  and its authorization after admission; invitation provisioning remains
  disabled-first. The change adds no storage format, schema, or repair action.
- Local validation against Jellyfin 12.4: 447 Account Hub .NET tests and 79
  selected frontend/contract tests passed. Tests cover queue saturation,
  deadline, cancellation, nested Hub admission, and the admission-versus-
  recovery distinction. A disposable installed root-URL probe verified the
  case/trailing-slash route and denial after a queued administrator was demoted.
  The `/suite` fixture passed same- and different-name native/native and
  native/Hub races, rejected anonymous native creation, and returned 404 for the
  removed override and the older lifecycle creation route. After an abrupt
  restart **following completed work**, identities and policies were unchanged
  and the stopped fixture had no duplicate internal IDs. A separate installed
  Hub + Security 2.7.0 smoke run passed, without factor enrollment.
- The normal release tooling's dependency-freshness check was blocked by
  upstream GitHub API rate limits; local validation used the reverified 12.4
  target and a local fixture build, not a release artifact. Visual acceptance
  and an installed crash during an unsettled native create remain unverified.
  See the [manual checklist](ui-checklist.md#what-to-check).

### Suite re-audit: polling and native storage (2026-11-20)

Source review of all six plugin projects and the shared modules. This is an
inventory of current behavior, not a new installed run or proof that a plugin
cannot affect its host.

| Project | What already avoids idle work | Remaining optimization work | Jellyfin database boundary |
| --- | --- | --- | --- |
| Account Hub | Invitation delivery wakes after committed issuance; group drift wakes on native user updates and reads bounded pages. | Wake approval notices, Seerr handoffs/re-authorization, lifecycle revocations and Seerr reconciliation from their own commits. Keep retry and reconciliation deadlines. Replace startup checks where a supported readiness signal exists; move the five-minute integrity scan toward startup/explicit or event-triggered diagnostics after verifying coverage. | **Direct native access found:** `NativeUserWrites` writes through the host-supplied context, including `InviteNativeProvisioner`'s disabled-first insert; `NativeUserIntegrity` queries that context read-only. Most other native changes go through native services. |
| Automatic Deletion Requests | Retired compatibility package registers no runtime. The consolidated owner evaluates bounded rule work on its schedule or administrator request and reuses evidence within a decision. | Keep the schedule for time-based rules, not as a second owner or periodic full-library cache. Measure scheduled workloads before expanding them. | No direct native database access found; native reads and read-only Arr metadata feed proposals. |
| Deletion Requests | Native activity events and a coverage heartbeat drive the collector; coalesced signals wake re-evaluation. An unchanged activity scan does not write a journal entry. Claim recovery runs once at startup. | The Hub dispatcher still reads Queue state and probes Notifications every minute. Wake delivery from committed outbox work and retain a separate health deadline. The browser uses a one-second session fallback and a visible 30-second notice fallback; preserve account-switch and missed-event protection. Keep the coverage heartbeat and removal schedule. | No direct native database access found. Native media and playback reads use Jellyfin services; scoped collection changes use native services. Keep the plugin's authenticated store and effect records separate. |
| Discord Bridge | Disabled and connected transport waits for a committed settings change; gateway events handle interactions. | The shared library transport still checks every five seconds, including when disconnected. Wake it on committed notice intake and gateway readiness; keep claim recovery, retry and expiry deadlines. Review fixed reconnect pacing separately. | No direct native database access found. Bridge-owned persistence is separate; shared announcements receive no native recipient list. |
| Notifications | Delivery waits for a committed write or a durable deadline. Live inbox changes update a recipient-scoped in-memory revision; sockets share the recipient's next expiry. Native session checks and the browser fallback remain bounded. Library intake observes native `ItemAdded`. | Wake the library worker from committed intake and keep its settlement window, retry deadlines and readiness checks. | No direct native database access found. Notifications reads users and libraries through native services and persists its own inbox, deliveries and preferences. |
| Private SyncPlay | Hub outbox wakes on enqueue; the native safety sweep runs only while there are active parties or cleanup is pending. Jellyfin Web's launcher follows navigation and toolbar changes; only a pending invitation schedules bounded realtime readiness reads. | Live-device playback, proxy and third-party skin checks remain deployment-specific. | No direct native database access found. Party state is process-local; the optional integration outbox is a plugin-owned SQLite store. |

**Native storage priority:** Account Hub's current adapter checks the reviewed
provider/schema contract and serializes its own writes. That does not serialize
all Jellyfin or third-party writers and does not eliminate native corruption
risk. Keep the narrow reviewed adapter where supported Jellyfin services cannot
preserve disabled-first creation, atomic authority and target checks, or
managed-field updates. Require explicit review before expanding context access;
native schema changes and automatic repair remain out of bounds. The
[Jellyfin 12.4 account API comparison](native-account-api-review.md) records what
can use the native service today and why bulk writes are not a drop-in replacement.

### Live Notifications inbox (2026-12-01)

- The initial socket update and three-second native session check remain.
  On each check, the socket consumes any committed change for its recipient
  and checks the cached expiry deadline. Normal intake, upsert, read, dismiss,
  restore, preference and retention changes invalidate the affected inbox.
  Shared presentation settings also invalidate open inboxes. Replays and
  unchanged reads do not invalidate them.
- Tabs for one recipient share the expiry calculation; archival writes run only
  at a known due deadline or when an inbox API read discovers an overdue item.
  The last tab's disconnect drops the in-memory state. Reconnect sends an
  initial invalidation and rebuilds expiry from persisted rows; no persisted
  format changed. The browser's existing fallback still covers visibility and
  access changes outside the Notifications store.
- In an instrumented TestServer run with two synthetic recipients, two sockets
  each and 1,000 inbox rows per recipient, each sample ran for about 12 seconds
  after the initial connection. Idle storage opens went **16 → 0**. With three
  identical publications, opens went **37 → 21**; the remaining 21 were from
  the publication path. In both workloads, digest rows went **16,000 → 0** and
  archival UPDATE attempts went **16 → 0**. Each sample kept 16 native-auth
  adapter checks. Both intended tabs received every publication; the other
  recipient received none. Restoring an existing blocked row went from zero
  updates to one. These counts describe the Notifications store and synthetic
  auth calls. Opens count `SqliteConnection.Open` calls, including pooled
  connections; they do not measure native Jellyfin I/O, CPU, memory or latency.
- Both Notifications test groups passed (409 .NET tests), including shared
  expiry, restore, grant replay and recipient isolation. The installed
  five-plugin Jellyfin 12.4.0 fixture confirmed two tabs for one recipient
  received publication, read, dismiss, preference and restore changes.
  Duplicate publication sent no new update, the other account received none
  of the changes, and disabling that account closed its open socket.
- The standalone installed fixture also retained the inbox and unread state
  across restart. The full registered suite passed 2,112 .NET tests and
  its tooling and JavaScript groups; the opt-in Arr metadata test was skipped.
  Latest-only discovery checked 77 declarations with Node 26.14.0.
  The checksum-verified v0.3.16 Notifications DLL passed ten upgrade
  scenarios. Archive and catalog checks passed for all 15 refreshed ZIPs
  across Linux x64, Linux ARM64 and Windows x64. All 64 Linux x64 subsets
  passed with and without Security. The first matrix run hit its harness
  timeout; a second run completed the 18 unreported cases.
  Local candidate packages and reports: `artifacts/notifications-live-audit/`.
- Installed Chromium smoke: **Mark read** lowered the bell count, and
  **Hide notification** moved the synthetic row from the inbox to **History**.
  **History** also opened with the native Light theme selected. Full manual
  visual and other-device checks remain in [the checklist](ui-checklist.md).
- The first HTTPS delivery control reached `delivery_uncertain` without an
  accepted request. The cause and recheck are recorded in
  [Delivery transport audit](#delivery-transport-audit-2026-12-02).
- Next: the shared library worker still opens its queue every five seconds,
  even if there are no jobs. Notifications also runs its read-only storage
  health check on that path; the Discord path can revisit due rows while the
  gateway is disconnected. Separate committed intake from the 30-second
  settlement, retry, readiness and reconnect deadlines. Keep startup
  recovery and never retry a claimed uncertain send.
- Source follow-up: the SyncPlay launcher queries the toolbar every second
  without an invitation. With an invitation, repeated not-ready responses
  can also keep reading indefinitely because only a ready response advances
  its attempt count. In Hub, the 30-second maintenance pass reads pending
  session revocations; the Seerr 15-second pass still opens update paths to
  look for jobs and audit work. Keep native revocation, interrupted-job
  reconciliation and expiry as separate safety deadlines when replacing these
  scans. These are source findings; they have not been measured in this pass.

### Delivery transport audit (2026-12-02)

- The HTTPS fixture resolved a dual-stack hostname with IPv6 first. The
  receiver listened on IPv4 only: .NET attempted the first answer and got a
  TCP refusal, while curl reached the receiver over IPv4. The sender now
  validates the entire DNS answer before connecting and can try up to eight
  addresses from that answer within its existing connection deadline. The
  fallback ends at TCP connect; it does not repeat TLS or the POST after a
  response is lost.
- On disposable Jellyfin 12.4.0, the receiver accepted one HTTPS test POST
  with the correct HMAC over its body and the durable delivery's ID. A
  private destination without opt-in, an untrusted CA and a mismatched
  hostname each resulted in zero accepted POSTs. A POST accepted before
  the receiver closed the connection stayed uncertain; the retry endpoint
  left it unchanged. In a second fault, Jellyfin was killed after the
  receiver accepted the POST. The persisted claim expired after restart
  and became `delivery_uncertain`; neither fault sent a second POST.
- Reviewed the pinned Discord.Net 3.20.2 REST and gateway paths. Discord.Net
  defaults to retrying timeout and HTTP 502 failures; Bridge now explicitly
  disables SDK retries for outbound messages and interaction responses. The
  connection test performs an uncached authenticated read. A saved settings
  revision invalidates its previous gateway for new sends and interactions.
  Sends check the exact channel/guild or DM recipient and recheck the gateway
  and secret expiry where applicable. Library sends recheck the item's current
  library scope; only the worker that durably claims the announcement can send.
- The Discord.Net REST fixture returned a 502 from a message POST and observed
  exactly one POST. Synthetic tests also cover interaction scope and duplicate
  claims, wrong/unapproved routes, secret delivery, announcement disclosure,
  and retained uncertainty. In installed Jellyfin, synthetic movie and episode
  intake produced one durable Bridge job each. With current local DLLs,
  settings and connection tests denied ordinary users, other-origin writes
  failed, a fixture token saved while disabled was encrypted and omitted from
  replies, and enabling after clearing it reported `token_required`. After a
  stopped-fixture library claim was seeded, restart showed one uncertain job
  and left the other pending. No Discord provider or human session was used.
  Installed Chromium revealed that **Test connection** sent no JSON and
  stopped at HTTP 400. It now reaches the connection test and shows the
  expected unavailable result (HTTP 503) in the offline fixture with
  either native dashboard theme. The frontend regression test verifies
  the JSON request and that the unsaved token stays local. The broader
  diagnostics browser runner stopped at settings navigation on this fixture.
- All three affected .NET groups passed: **238** Notifications module,
  **172** Notifications plugin, **75** Discord Bridge. Across all nine .NET
  groups, **2,114** tests passed and the opt-in Arr metadata test was skipped.
  Three groups were rerun separately after the combined run hit its deadline.
  Evidence is under `artifacts/notifications-live-audit/`. The refreshed release
  archive gate is blocked by separate freshness drift in Playwright and
  `actions/setup-node`; the installed recheck used local DLLs on the reviewed
  Jellyfin ABI. Earlier matrix/ZIP results apply to the preceding candidate.

### Account Hub and Discord settings (2026-12-02)

- Account Hub separates creation, existing invitations and invitation policy.
  Groups shows a paged member table with native usernames. Security settings
  live under **Security** and audit retention under **Audit**. The installed
  Jellyfin 12.4.0 fixture exercised group navigation, invitation request and
  approval, and confirmed the active invitation did not expose its link on
  reopening. Chromium checked the settings in native Dark and Light.
- Discord settings explain links, private status replies and guest invitation
  requirements. Library announcements use per-kind colours, formatted media
  titles, timestamps and a separate, default-off artwork option. The installed
  dashboard saved the option and read it back after reload. Synthetic tests
  cover bounded local JPEG processing, the embed attachment reference, no
  mentions and a single multipart POST on a Discord.Net 502. Live Discord
  rendering and attachment permissions remain unverified.
- The option defaults off when absent in stored Bridge settings. No published
  migration was rewritten or new database revision added.

### Private invitation link delivery (2026-12-02)

- Approval queues a protected requester link and returns no credential. The
  inbox worker resumes pending notices on startup and wakes on committed
  issuance or invalidation. It also wakes for the next link expiry or a bounded
  provider retry. Notices are recipient-scoped and carry no signup token.
- Installed Jellyfin 12.4.0 checks rejected cross-account and wrong-inbox-row
  requests. Two concurrent views returned exactly one link; a repeat returned
  none. A replacement invalidated the preceding link and still supported
  redemption with the saved template.
- Chromium verified that **Accept** showed only confirmation to the reviewer,
  the requester could open the link once, and the view action disappeared after
  closing. The retained Docker fixture has a fresh synthetic request for review.
  Passed 456 Account Hub, 172 Notifications and 239 shared Notifications .NET
  tests, plus 171 JavaScript tests. The fixture did not install native Security.
- Reverified the published `v0.3.16` source anchor; this change is inside the
  consolidated `202611040001_InvitationProfiles` revision. Existing invitation
  and legacy delivery state is preserved.
- The independent `--v1-flows` fixture initially stopped at `group.copy-user`
  with HTTP 500. The December 3 rerun above resolved this. The separate
  `--invitation-profiles` fixture ran successfully.

### Account Hub invitation review (2026-12-02)

- Installed Jellyfin 12.4.0 with Account Hub and Notifications verified
  administrator-only approval notices, five separate detail fields, stale
  decision rejection, no generic inbox mutation for interactive decisions,
  exact invitation links, and disjoint invitation lists. The disposable server
  exercised saved template signup and pending Seerr intent without a live provider.
- The consolidated Hub core migration backfills archive time only from committed
  archive commands. Tests cover missing archive evidence, interrupted migration,
  90-day retention and preserving unresolved reservations and delivery claims.
- Passed 455 Account Hub, 172 Notifications and 238 shared notification .NET
  tests. Passed 170 JavaScript tests before the final decision styling change;
  99 affected JavaScript tests passed again afterward.
- Installed Chromium confirmed the green check and red cross in expanded
  invitation notices, dismissal and focus return from the rejection popup,
  and scrolling, focusing and fading the exact linked row. The dashboard was
  opened in Light and Dark. Physical devices and third-party skins were not checked.

### Account Hub access templates (2026-12-02)

- Verified published anchor `v0.3.16` at
  `531538f7dffb7dc16c2b21ba5f70345f72bd5e48`. The group store retains shipped
  `202610240001_GroupIntent` and advances to `202612020001_AccessTemplates`.
  Migration fixtures retain memberships and old policy; new template settings
  default off. The unpublished Seerr `1 → 2` step retains previously started
  policy-write uncertainty and supports template-scoped jobs.
- Installed Jellyfin 12.4.0 verified that an issued invitation retains its template,
  grants its saved permissions, and enrolls the account after the profile's
  selection changes. A later invitation uses the replacement. Approval,
  recipient isolation, one-time links and absent-Seerr handoff were exercised.
- Against disposable Seerr 3.5.2 HTTP APIs, Hub imported verified links, copied
  quotas, applied a template edit to an existing member, and provisioned an account
  that authenticated through Jellyfin. Synthetic tests covered ambiguous
  identities, stale membership, and read-only reconciliation after a lost write.
- Installed Chromium opened the profile table, template picker/editor and Seerr
  editor, restored focus on Escape, excluded the owner from import sources and
  saved a template. Dark and Light dashboard checks used synthetic accounts.
  Physical devices and third-party skins were not checked.

### Private SyncPlay admission and playback (2026-12-02)

- Tested the current build on disposable Jellyfin 12.4.0. Native sockets
  confirmed exact-session admission, private code and account-invitation join,
  and a fresh native `PlayQueue` on active join and rejoin. The native queue
  owns the guest item and clock; unrelated session progress could not switch
  the guest's media or keep the old stream available.
- Installed checks covered HTTPS-only guest leases, denial of native account
  access, transcoding and native HLS reuse, subtitle delivery while synchronized,
  owner moderation, guest leave and revocation, and encoder failure containment.
  Read-only SQLite integrity and foreign-key checks passed after shutdown.
- Passed 272 .NET tests and 98 JavaScript tests, including coverage for native
  playback handoff and the player-controls launcher. The separate installed
  consumer exercised the typed SDK and its owner and participant boundaries.
- Installed Chromium joined an active public party from the list and followed
  a private account invitation through native sign-in into active playback.
  In separate host, member and signed-out guest profiles, Enter joined the
  correct private video; leaving from the player's party panel and rejoining
  in the same tab reopened the unchanged queue. Pause, seek, resume and changing
  videos reached both signed-in players and the guest. Guest leave and host
  link revocation each invalidated the guest session.
- Switching Jellyfin's app and dashboard between Light and Dark verified the
  party panel's theme and Escape focus return. Administrator settings, user
  overrides and the isolated designer preview opened in both themes, including
  the narrow designer layout.
- The party panel puts joining and invitation creation first; **Link options**,
  **Existing links** and **Manage party** hold secondary controls. **Watch
  parties** is available from the native player controls during playback. No
  persisted revision changed. Physical devices, third-party skins,
  reverse-proxy deployments and GPU/HDR playback remain unverified.

### Follow-up: activity reconciliation, SyncPlay outbox, and library notices (2026-11-20)

- Queue reuses the caller's detached preflight snapshot for activity
  reconciliation and skips journal writes for unchanged native evidence. A
  scan that races new target activity, coverage changes, or a playback capture
  cannot overwrite the newer evidence. Cleared history still leaves a revision
  tombstone; no playback fields, session IDs, claims, or schema revisions were
  removed. Direct Arr execution remains disabled.
- Private SyncPlay wakes its Hub outbox after a committed enqueue (not duplicate
  submission). Startup and a bounded dependency-health check remain; persisted
  retry, lease expiry, event expiry and retention deadlines can wake it sooner.
  Dispatch still checks live provider readiness, keeps the five-second batch
  pace and preserves the existing idempotent claim/acknowledgment protocol.
- The five-plugin Jellyfin 12.4 `--library` failure reproduced. Both items were
  captured and published, but the fixture expected the retired All additions
  category to authorize inbox delivery. The fixture now selects explicit
  interests. The same investigation found that the native standalone visibility
  check could omit collection permission filtering for these items. Notifications
  now requires a current collection grant at capture and when reading or
  delivering a library notice. The repaired full-suite fixture passed native
  movie/episode capture, recipient preferences, grouping, revocation, Bridge
  intake and rescan deduplication. No live Discord delivery was exercised.
- Local tests: **579 Queue**, **271 SyncPlay**, **172 Notifications** and
  **74 Discord Bridge** passed. The final Queue reconciliation adjustment
  passed its **91** gateway tests. The final standalone Notifications package
  passed the installed `--library` run without Hub, Discord or native Security.
  Local package evidence: `artifacts/suite-audit-next-20261120/`.
- On two disposable Jellyfin 12.4 containers with only SyncPlay installed, the
  outbox database opened **15 → 2 times in 75 idle seconds** compared with the
  preceding callback build. In a 22-second sample with 30 administrator status
  requests per build, opens fell **34 → 30**. Neither sample observed a
  database or WAL modification. The calibrated probe observed the outbox on
  Linux tmpfs; the earlier bind-mount probe missed known accesses and was
  discarded. File opens are not SQL statement counts. The short whole-container
  CPU, memory, and latency samples do not establish a performance improvement
  in those measures. Raw counters: `artifacts/suite-audit-next-20261120/syncplay-sample.json`.
- Remaining idle-work review: the SyncPlay browser timer combines skin launcher
  discovery with invite readiness. Separate DOM/navigation signals from bounded
  pending-invite reads without replaying Join. For Account Hub, approval notice
  creation, Seerr handoff creation/re-authorization, and lifecycle revocation
  enqueue are owned commit points. Keep persisted deadlines and read-only
  reconciliation for uncertain handoffs; do not use a wakeup as evidence of
  provider readiness, transfer, or revocation.

### Idle work and duplicate reads (2026-11-20)

- Deletion Requests now waits for native activity events or the existing
  30-second coverage deadline, replacing the 100 ms idle loop without raising
  the saturated write-rate limit. Native verification indexes the target's
  recorded activity once per scan. Automatic rules reuse the evidence plan and
  read each connected library once per membership decision, without reusing
  membership results across awaited evidence reads at submission time.
- Account Hub wakes invitation delivery after the issuance transaction commits.
  An empty queue no longer opens a write transaction every five seconds.
  Startup, secret expiry, bounded send pacing and uncertain-send recovery remain
  independent of that signal. Group drift uses one integrity-checked context per
  page of up to 100 assignments, with fresh native policy reads and no writes.
- Discord Bridge observes committed settings changes instead of rereading and
  decrypting settings every five seconds while disabled or connected. Request
  policy still comes from live store reads; failure and missing-token recovery
  retain timed waits. Private SyncPlay starts its one-second native safety sweep
  on the first party and stops it when the last party is gone and resources are
  reaped. Notifications wakes delivery after a committed receipt, queued
  delivery or manual retry, and otherwise waits for a persisted retry, lease
  expiry, or scheduled retention. Its batch pacing is unchanged. Delivery
  reuses one preference read per recipient decision and one type-default
  lookup per Push decision, without caching policy across jobs.
- These are reductions in work by construction, not CPU or memory benchmarks.
  Browser readiness and session-change detection, separate durable outbox
  workers, and time-based retry, expiry and coverage checks are not all
  callback-driven. Queue still retains playback and session evidence used for
  consent invalidation, delay resets and restart verification. This pass makes
  no storage schema change and does not enable destructive provider execution.
- Final local synthetic .NET groups passed: **440 Account Hub**, **102 automatic
  rules** (one live Arr test skipped), **578 Queue**, **74 Discord Bridge**,
  **171 Notifications** and **267 Private SyncPlay**.
- Final Linux x64 package inventories and dependency freshness (77 declarations)
  passed. A disposable Jellyfin 12.4 server passed the five-active-plugin
  authorization, wiring and invitation-profile checks, including a shared
  administrator notice and synthetic signup. The retired automatic-rules
  compatibility package was inventoried but not installed. This run did not
  use native Security, live Discord, live Arr, or physical-device Push.
  Local packages: `artifacts/suite-idle-work-20261120-b/`.

### 1.0 published upgrade checks

- The published Queue and standalone rules writers seeded an isolated Jellyfin
  12.4.0 upgrade. Deletion Requests migrated automatically, preserved the enabled
  rule and its revision, and imported the protected Radarr connection without
  authorizing removal or exposing the key. A restart retained the same claims
  and single migration record; the original protected connection file was unchanged.
- Published Queue storage checks cover journal and checkpoint migration,
  pre-commit restart, and fail-closed commit/seal interruption. Retained consent,
  approval, target identity and uncertainty are checked independently of the
  connection handoff. See the [1.0 published upgrade path](migration-consolidation-review.md).
- The installed 1.0 Deletion Requests package also passed fresh-start, asset,
  authorization and workflow checks. This is not installed upgrade coverage
  for all plugins, platforms or published layouts.
- The SDK-bound solution passed **2,092 .NET tests**; the opt-in real Arr
  metadata test was skipped. All **424 registered root Node tests** passed.
  The **172 Notifications tests** passed again after restricting Hub extraction
  to the published source schema. Manual dashboard theme and keyboard checks
  remain open.
- The official Notifications published-binary fixture stopped at the freshness
  gate before running scenarios: Dapper and the cloudflared tag/digest are stale.
  The official stable toolchain bootstrap passed.

## Deletion Requests

### Playback, provider changes and release packages (2026-12-01)

- Each Arr effect now checks current native playback before its durable claim,
  in addition to the collector and preflight checks. A known active session
  supplies a false playback-clear signal even when saved history is unavailable.
  Unknown history does not supply either a playback-clear signal or a reset.
- A connection edit no longer lets the remainder of a plan use the old
  transport. Verify the current provider's mapping, reviewed contract and
  confirmed prefix before continuing. An equivalent endpoint preserves the
  original request and claims. A different target stops dispatch; only reads
  may repeat before an individual effect claim exists.
- Installed Jellyfin 12.4.0 and Radarr 7.0.3.10918 verified that a remaining
  live session blocked removal after another session stopped and saved history
  was cleared. A disposable proxy held the real unmonitor response while the
  administrator switched endpoints. An equivalent endpoint handled only the
  remaining effects. A replacement without the target stopped them; an abrupt
  restart and reconnect did not replay the durable claim.
- The local suite runner passed 2,111 .NET tests; the opt-in live Arr metadata
  test was skipped. The refreshed release set passed archive and catalog
  validation for 15 ZIPs across Linux x64, Linux ARM64 and Windows x64.
- All 64 Linux x64 plugin subsets with and without native Security passed on
  the refreshed package set. The five-plugin run also passed installed
  invitation profiles, native permissions, library notices, and suite wiring.
- A checksum-verified v0.3.16 binary writer and the current Queue runtime passed
  journal and checkpoint upgrades, interruption before the migration commit,
  and failure after commit but before the seal. The pre-commit case retried
  once; the seal-gap case kept the original store frozen. These process-level
  checks preserved history, approvals and claims without any provider call.
  This pass did not change a persisted format. Evidence:
  `artifacts/deletion-dispatch-audit/`.

### v1.0.0 dispatch and provider compatibility (2026-11-30)

- The standard Linux x64 build ran the scheduled removal task on disposable
  Jellyfin 12.4.0 with Notifications, Radarr 7.0.3.10918 and Sonarr 4.0.20.3014.
  A member route waited for the viewer's Allow, separate administrator approval
  and a real 25-second handler delay. Keep and provider opt-in off blocked
  dispatch. The administrator route used a different handler without implicit
  consent, approval or delay. Active native playback blocked it until stopped.
- The installed task removed the exact movie, single season and whole series
  using explicit cross-mount path mappings and individual durable file claims.
  The other season remained monitored with its file intact. A saved automatic
  rule submitted its matching movie through the chosen handler and the same
  task removed it. Unmapped files remained intact.
- A fixture proxy held the real Radarr response after a file deletion, while the
  request journal still showed the effect claimed. The test killed the disposable
  Jellyfin container from outside the process. Restart and explicit read-only
  reconciliation did not resend the file attempt or delete the remaining Arr
  record. No plugin time override or crash hook was used. An earlier Windows
  bind-mounted storage run failed later in the walkthrough; the complete rerun
  used Docker-managed Jellyfin storage.
- Nine separate provider/adapter checks passed against the oldest reviewed
  Radarr 6.0.4.10291 and Sonarr 4.0.16.2944. Intermediate releases are
  source-reviewed; see [API compatibility](arr-contract-review.md)
  for the exact stable builds and contract limits.
- The official local suite runner passed all registered groups, including
  2,100 .NET checks (596 Deletion Requests and 101 rule checks). The default
  rule suite skipped one opt-in live metadata check. The 197 focused
  JavaScript and 92 inbox tests also passed separately. The inbox
  fixture now exercises real pointer movement and checks nested grouped rows
  while keeping the consent-command and session boundaries. Ten official
  Windows published Notifications DLL upgrade scenarios passed.
- The authenticated freshness gate passed 77 declarations after updating
  Dapper to 2.1.100 and cloudflared to 2026.11.2 with its current image digest.
  The image's `--version` passed in a network-disabled container. The complete
  local 1.0.0 package set passed validation: 15 ZIPs and three catalogs for
  Linux x64, Linux ARM64 and Windows x64. Deletion Requests also passed
  independent package validation. These are working-tree and archive checks;
  immutable-source release acceptance and installed tests on other platforms
  are separate.
- Installed the packaged Linux x64 build over copies of the published Queue
  revision 2 and standalone rules fixtures. It preserved the request and
  approval snapshots, original claims, enabled rule and rule revision, imported
  the protected Radarr connection with removal off, and wrote migration 3 once
  across restart. No schema revision was added for handler or compatibility work.
- On the updated disposable review server, desktop Chromium opened Connections
  with both removal toggles off and changed an entry-point match to
  Non-administrator as a draft. Reload saved asked before discarding the draft.
  A failed read-only connection test showed loading and a local error. Review
  of an older request showed the recreation path and restored focus on close.
  Manual Light/Dark and third-party skin/device review remain separate.
- The local packaged Account Hub passed installed Seerr 3.5.2 discovery,
  ordinary-user provisioning, quota and permission round-trips, request
  listing, and verified native-deletion follow-up. Both 3.5.1 and 3.5.2
  are supported; instance fingerprints are unchanged. Enhanced 12.18.0.0's
  consumed settings were source-reviewed. Discovery markers are current.
  The Seerr fixture used native Jellyfin account creation and deletion, not a
  recreation of the previously reported native account-creation crash.

### Installed request walkthrough (2026-11-21)

- Follow-up settings build: Radarr and Sonarr Save records provider-scoped
  authorization without a second prompt. The installed Jellyfin test verified
  disabled defaults, native administrator and same-origin enforcement, saved
  mappings, isolated provider changes, and unchanged Seerr settings and request
  policy. The installed build still reports dispatch unavailable. The 86
  focused JavaScript checks passed; dashboard theme and keyboard review is manual.
- Installed Jellyfin reproduced a mismatch: native target preview used the
  account policy but did not apply the selected handler entry point’s
  own-request restriction. Submission correctly denied the same request.
  Both preview routes, the item action, and commit now apply the same live
  entry point and target authority checks. **30** focused Queue tests passed.
- The installed API walkthrough passed on Jellyfin **12.4.0** with Notifications,
  Radarr **7.0.3.10918**, and Sonarr **4.0.20.3014**. Separate native member
  sessions requested removal and consented using saved viewing history.
  The task did not claim work without viewer consent, a separate native
  administrator approval, or while the configured **48-hour** delay was pending.
  An ordinary member could not submit the approval.
- After advancing only the fixture’s delay comparison, Jellyfin’s scheduled task
  recorded the workflow and per-file claims and removed the exact Radarr movie,
  Sonarr season, and Sonarr whole series. Independent disk checks found the other
  movie, adjacent season, and unmapped files intact. A second Jellyfin process
  start recovered a request after forced exit between the durable file claim and
  dispatch. A new task run and read-only reconciliation preserved the claim,
  left the file intact, and did not record a successful outcome.
- The fixture used an isolated build with the effect fence opened, a controlled
  delay comparison, and a one-shot exit hook. None of those changes are in
  shipping code. This closes the installed API/scheduler/restart walkthrough for
  the tested handler, not browser acceptance or rollout. The test containers
  and their synthetic data were removed. No production data or releases changed.

### Disposable provider effects (2026-11-21)

- Current Arr client and authenticated journal passed nine synthetic effect
  scenarios against the pinned Radarr **7.0.3.10918** and Sonarr
  **4.0.20.3014** Docker instances. The movie, whole-series and single-season
  plans recorded individual claims. Independent disk inspection found the
  selected files absent and the other movie, adjacent season and unmapped
  files intact. A same-size movie at a different path was rejected.
- The fault runs dropped file and final-record replies after the real provider
  performed the effect, and separately exited the worker process immediately
  after a durable file claim and before dispatch. Reopening the store and
  running recovery sent no mutation. File reconciliation confirmed only the
  attempted effect. Final-record loss stayed uncertain despite independent
  provider absence; an empty instance cannot prove the original outcome.
- This is installed **provider** evidence, with synthetic host authorization,
  not a Jellyfin scheduled-effect or live native consent/approval acceptance.
  The focused Queue run passed **138** tests; the rules project passed **102**
  and skipped its separate live metadata case. The full Queue run did not
  return a summary and is not counted as a pass.
  The scheduler and opt-in remain disabled. No schema, production data or
  published artifacts changed. The temporary runner under
  `artifacts/arr-effect-review/` is outside normal tests and release gates.

- Lifecycle follow-up: **576 Queue**, **100 rule**, and **144 frontend** checks
  passed. The default rule suite skipped one live test; that test passed
  separately on fresh Docker fixtures for Sonarr **4.0.20.3014**
  (`cab419ade8ac7fcab5bf80394ee492abd35d5f5a`) and Radarr **7.0.3.10918**
  (`af772b051ac27a0615c7f8b7f78622b6dc183be0`). Fixtures used synthetic
  records and read-only provider verification. Radarr is newer than the
  previous metadata evidence; this is not an effect-contract review.
  Packaging, latest-only dependency freshness and standalone installation on
  Jellyfin 12.4 passed. No destructive provider effects, disk checks or
  installed library-notification acceptance were run in this follow-up.
- [Lifecycle review server](http://127.0.0.1:50207/suite/web/): disposable
  `jellyfin-suite-test-c8f31a50`. Installed desktop Chromium checked the
  expiry default, invalid value and draft-only edit in **Automatic rules**.
  Theme and installed request/notification lifecycle checks remain manual and
  need matching synthetic library data. The earlier upgrade fixture remains
  separate.

- Canvas-gestures build: 104 frontend checks passed, including atomic group
  Undo/Redo and unchanged wiring in the save payloads. Freshness (77 declarations),
  package inventory and the standalone installed Deletion Requests suite passed.
  Artifacts: `artifacts/deletion-requests-gestures-20261120-a/`.
- Desktop Chromium on the installed build verified Ctrl selection, group moves,
  Undo/Redo, middle-button panning over ports and empty-space marquee selection
  in both editors. The rule editor's repeated rejection cue restarted and cleared,
  with animation suppressed under reduced motion. Cmd was covered by mocked
  input, not a Mac. Narrow/touch and both dashboard themes remain manual checks.
- The [current review server](http://127.0.0.1:56651/suite/web/) is
  `jellyfin-suite-test-2763a2da`, a loopback-only disposable fixture running
  Deletion Requests without native Security or production media.

- Canvas-controls build: 152 focused frontend, 4 documentation/tooling, 571
  Queue and 98 rule checks passed (one live Arr skip). The earlier aggregate
  backend invocation did not complete; the full Queue/rule retry passed and
  wrote `canvas-controls.trx`. The package and freshness checks passed.
- Browser smoke verified Overview links, both right-side block libraries,
  sticky Save controls, a visible collapsed metadata output, and the
  fading guidance for a rejected delete. Full box selection, narrow/touch
  interaction and both dashboard themes remain manual acceptance for this build.
- Updated the installed suite to assert the removed batch-preview route is
  absent and retained selected-media testing rejects ordinary users and API
  keys. Earlier installed attempts failed on the superseded route assertion
  and an invalid test payload before the native authorization check; neither
  attempt counts as a full pass.
- The corrected installed five-plugin suite passed using that build's
  unchanged package.

- Canvas-only build passed 138 frontend, 114 focused Queue and 98 rule tests
  (one live Arr skip); the preceding full Queue run passed 570. Final runtime
  reports: `canvas-final.trx`. The five-plugin install verified shared ownership,
  byte-for-text assets, authorized settings, read-only tests and disabled native
  imports. Artifacts: `artifacts/deletion-requests-canvas-20261119-b/`.

## Remaining acceptance boundaries

- Current installed checks do not cover all plugin subsets, Windows hosts,
  physical ARM, or production provider/device behavior.
- Native Security acceptance is scoped to the cases above. Physical factors
  and other approved bypass providers remain unverified; native trust retention
  after user deletion is an open upstream finding.
- Live Discord fixtures, broader proxy/fault tests and per-change theme/skin
  review are separate. Do not run human/live fixtures without explicit permission.
- Reports and documentation do not authorize production mutation, storage/key
  replacement, source publication or release.
