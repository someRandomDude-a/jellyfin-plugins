# Published upgrade path

## Manager 3.2 published baseline

The published v3.2.0 tag resolves to `362db37eb311627583f5b58c31870c7005265404`.
Queue SQLite revision 2 and domain revision 4, automatic rules SQLite revision 1
and domain revision 2, and security email record version 1 are unchanged from
v3.1.0. Absent recovery fields leave signed-out recovery disabled. No migration
suffix required consolidation. The Linux x64 release checks included replacement
and restart from the checksum-verified v3.1.0 package.

## Manager 3.1 indexed storage

The previous published anchor was **v3.1.0**,
`a85301829f045142a08a5e901d6615baa525ed2a`. It ships queue SQLite revision 2
and automatic rules SQLite revision 1. Both transitions below are published.

Rechecked the published release inventory and v2.0.0 tag at
`ded9c80a30f0746c4a7653124de795df5bf0e84e`. The published journal uses
full-state and heartbeat events (SQLite revision 1). After authenticating
the journal, startup releases redundant delivery copies and finishes the
published queue state upgrades through revision 4. SQLite revision 2 replaces
the journal and checkpoint with indexed, encrypted records in one transaction.
Both sides of that commit authenticate against the same head. Subsequent
changes advance the head after the database commit. An interrupted head
replacement still freezes the store. Never roll a seal back.

The encrypted index preserves list order, the last 200 history entries and
the hashes of the record groups and command receipt buckets. All published
command IDs migrate; internal observations without a caller-supplied command
do not accumulate new replay receipts. Durable external claims stay with their
requests. Point reads authenticate the selected group and record. Startup and
full reads verify the queue; command buckets are checked at startup and the
applicable bucket is checked again before accepting a caller command.
Proposals, user preferences and connection settings have individual keys.
Activity, notices and delivery metadata use ordered pages of at most 32, 64
and 64 entries respectively. JSON is still used inside encrypted records.
The database transaction rolls back if the aggregate queue exceeds 4 MiB.

Published rules JSON revisions 0 and 1 follow the existing ordered upgrade to
2. A validated revision 2 catalog is imported into `rules.sqlite3` revision 1
with separate settings, ordered rules, filters and submission receipts. A
committed temporary database is moved into place before marking installation.
A missing established database cannot fall back to an old JSON catalog.

Queue state 4, rule-owned workflows 1, automatic rules 2, Diagnostics 1,
module selection 1 and security mail 1 remain unchanged. Each database has
one new revision. Unpublished development formats are not upgrade inputs.

## Jellyfin Manager v2.0.0

The previous published anchor was **v2.0.0**,
`ded9c80a30f0746c4a7653124de795df5bf0e84e`. Queue state remains at `4`,
rule-owned workflows at `1`, automatic rules at `2` and Diagnostics at `1`.
Module selection and protected account security mail both ship at `1`.

The replacement changes the Jellyfin plugin identity, not the store formats.
The five modules open their original stores and retain the published revisions
below. No new migration suffix is introduced. The Manager host keeps the native
party settings file location, validation and revision checks. Standalone binary
removal is a stopped-server prerequisite; see the
[replacement guide](../main/manager-upgrade.md).

Manager introduces `modules.json` revision `1` with no published predecessor.
It commits the initial selection before registering workers. A staged file
is not an active selection. Missing or invalid active settings and future
versions block registration without rewriting the configuration.

Account security email introduces optional version `1` protected records in
the existing Account Hub secret store. No v1.3.1 mail records exist to import.
Absent records grant no rename permission, signed-out confirmation or SMTP
access. A future version is rejected rather than overwritten.

## v1.3.1 settings, notifications and diagnostic retention

The preceding published anchor was **v1.3.1**,
`0134eb606936a83cb8ad34063eac41b069f43384`. Compared with v1.2.2, it changes web
assets, validation, diagnostic cleanup and test infrastructure. Diagnostics
continues to use schema `1`. No database, record or configuration version
changes. Queue state stays at `4`, rule-owned workflows at `1` and automatic
rules at `2`. There is no unpublished migration suffix to consolidate.

## v1.2.2 metadata reevaluation

The v1.2.2 published source is
`1c62cf09ba2ff3ada670eb8ca2bfbcd890c873a1`. The preceding published baseline
was v1.2.1. Metadata events, queue limits and connected-input evaluation change
only runtime behavior. No migration or consolidation was needed; all persisted
versions below remain unchanged.

## v1.2.1 rule authoring

The v1.2.1 published source is
`06ae90e5bef3d4d1d8c3c6ca2459d44a69b33523`. This patch changes documentation,
the Deletion Requests authoring UI and the fields emitted in automatic-rule
exports. It adds no persisted migration: Queue state stays at `4`, SQLite journal
and authenticated checkpoint stay at `1`, rule-owned workflows stay at `1`,
automatic submission reviews retain support for versions `1` and `2`, and the
automatic-rule store stays at `2`. Account Hub core and Notifications delivery
retain `202612090001_InvitationLinkLifetime` and revision `3`.

Automatic-rule exchange still accepts the published native document versions.
New exports omit the legacy handler ID; published files carrying it can still
be imported as disabled drafts. Workflow blocks are exchanged separately in
each rule. These draft operations are separate from upgrading installed storage.

## v1.2.0 rule-owned workflows

The v1.2.0 published source is
`1b526fb96a33954b6c92680f1ee2fc6bc7911812`. The tag and release assets were
verified after publication. The preceding published source was **v1.1.1**,
`84e0d1239922cf57051f191ec84b476612a4f0aa`.

| Format | v1.1.1 → v1.2.0 |
|---|---|
| Queue state | `3 → 4`, one startup step |
| Rule-owned workflow configuration | Introduced at version `1`; the published legacy workflow configuration and request binding remain readable at version `1` |
| Automatic submission reviews | Equivalent pending reviews advance from `1` to `2`; historical decided reviews retain their original format and proof |
| SQLite journal and authenticated checkpoint | Remain at version `1` |
| Automatic-rule store | Remains at revision `2` |
| Account Hub core and Notifications delivery | Remain at `202612090001_InvitationLinkLifetime` and revision `3`, respectively |

Each manual rule owns its selector, priority, proposal authority and graph.
Each automatic rule keeps its scope, predicate and submission-review choice and
owns its request workflow and precedence. Migrated graphs retain their delays,
notification nodes and presentation references.

Upgrade validation needs a shared handler used by several manual routes and
automatic rules, an unbound historical request, a request with both origins,
and a disabled or missing handler reference. It must also exercise a waiting
delay, snapshot-bound consent and separate administrator approval, an
automatic submission awaiting review, a delivered notice and its history, an
owned artwork/collection effect, and a durable removal claim. A legacy handler
ID can remain as historical identity for notices, consent, or a claim; it must
not remain a configurable dispatch route. If an upgraded request cannot prove
equivalent scope and authority, keep its history and make recreation or fresh
consent actionable. A claim remains available only to its existing
reconciliation path.

Startup applies Queue `3 → 4` once. Unchanged graphs use immutable
references to the published graphs so shared workflows fit within the existing
journal limits; editing a rule stores its own graph. The old configuration is
read-only and still supplies historical bindings with no identifiable rule.
Equivalent pending submission reviews move to review record version `2`, bind
to the workflow's execution fingerprint, and require a refreshed snapshot.
Other pending reviews are superseded and can be recreated by a fresh match.
Decided reviews and removal claims keep their original proof. If the automatic
rule inventory is unreadable, the upgrade waits for the matching data to be
restored; existing manual requests stay available under their published settings.

## v1.1.1 season targets

The v1.1.1 published source is commit
`84e0d1239922cf57051f191ec84b476612a4f0aa`. It ships automatic-rule store
revision `2`, Account Hub core revision `202612090001_InvitationLinkLifetime`,
and Notifications delivery revision `3`.

The published upgrade input for this change was **v1.1.0**, commit
`b7a0d81171abafaba2f8215e930fbce0a1964f18`. The automatic-rule store advances
from revision `1` to `2`, retaining the shipped unversioned-to-`1` step.
The migration preserves enabled state, revisions, library bindings, handlers,
receipts and timestamps. Missing scope continues to mean movies and whole
series for published rules. The season default applies to new rule drafts.
Rule exchange documents with explicit targets use version 2 so an older
importer cannot silently ignore the target. Queue storage, consent, approval
and claim formats are unchanged.

## 1.1 from v1.0.0

The release for this upgrade was **v1.1.0**, tag commit
`b7a0d81171abafaba2f8215e930fbce0a1964f18`. It ships Account Hub core revision
`202612090001_InvitationLinkLifetime` and Notifications delivery revision 3.
The other published format revisions listed below are unchanged.

The preceding published release is **v1.0.0**, commit
`a4f5e3d2c93ab1ffda55995607aff80a0158ad3c`. The GitHub tag and release record
were checked, and the Linux x64 manifest and all five archives matched the
published SHA-256 digests.

The Account Hub core revision in v1.0.0 is `202611040001_InvitationProfiles`. The
v1.1.0 step, `202612090001_InvitationLinkLifetime`, adds a nullable
unstarted lifetime to invitations. Published rows keep their absolute expiry,
token and protected link capsule. New approval-required web links record a
duration until first reveal; replacement preserves any started expiry.
Notifications standalone delivery storage ships at revision 2 in v1.0.0.
Its v1.1.0 step, `2 → 3`, adds recipient-owned
viewed-expiry preferences. It leaves first-view timestamps, inbox and History
rows, existing type defaults and delivery claims untouched. Published
revision-1 migration inputs still apply the shipped `1 → 2` step first.
Per-preset comparison and metadata IDs use the published records. History
search, library copy and retention use the existing formats.

On a disposable Jellyfin 12.4 Linux x64 server, the published packages
initialized plugin storage. With Jellyfin stopped, all five packages were
replaced with the current `artifacts/1.1-review-contrast/linux-x64/`
packages and storage was retained (`jellyfin-suite-test-4832e446`). Two boots
verified the five active versions, the same native administrator, an
archived/read notice searchable after the
upgrade, the existing protected webhook destination and signing material, Hub
retention, Discord and SyncPlay settings, a renamed handler, a saved disabled
rule, and one Queue task owner. This sample did not cover old in-flight removal
claims, interrupted format migrations, or upgrades on Windows or ARM64. Native
Windows x64 clean install and restart passed separately on the contrast packages.

A second stopped upgrade (`jellyfin-suite-test-be28fd03`) installed the Linux x64
invitation candidate with the lifetime migration. Both boots passed the same
state checks and preserved a published pending invitation's status and absolute
expiry. The new lifetime field stayed unset on that row.

The current revision-3 packages were installed over a fresh copy of the five
published archives with Jellyfin stopped (`jellyfin-suite-test-58ca0839`). Both
Linux x64 boots preserved the invitation's absolute expiry, archived notice,
protected routing, retained plugin settings and task ownership. The personal
viewed-expiry setting started unset, accepted a change after the first boot and
retained it on the second. The synthetic interrupted migration test verified
that revision 2 and its data remain intact until revision 3 commits.

## v0.3.16 to 1.0

The migration target is **v1.0.0**, published at
`a4f5e3d2c93ab1ffda55995607aff80a0158ad3c`. The last published upgrade input is
**v0.3.16**, commit `531538f7dffb7dc16c2b21ba5f70345f72bd5e48`, verified against
the GitHub release inventory and immutable source. Local builds, unreleased tags
and drafts are never upgrade sources.

Each release implements one complete next step per changed persisted format
from the preceding published format. Older published installs can upgrade
directly when the current runtime can apply the retained published steps in
order; a storage format shared by several releases needs no extra step.
Migrations run automatically, commit the revision only after the step succeeds,
and skip completed revisions on restart.

| Storage | Published baseline → 1.0 |
|---|---|
| Account Hub core | Retain Foundation, Discord Link Challenges and `20261024170000_InviteOnboarding`; apply consolidated `202611040001_InvitationProfiles` once. It adds profiles, invitation approval notices, private requester link delivery and archive timestamps. |
| Account Hub access templates | Retain `202610240001_GroupIntent`; automatically apply `202612020001_AccessTemplates` once. Preserve memberships, permissions and snapshots, and initialize invitation creation and Seerr management off for published templates. |
| Account Hub Seerr | `1 → 2`; retain deletion attempts and conservatively fence previously started policy changes when a target was already selected. Existing link identities and job payloads are preserved. |
| Account Hub managed policy | Implicit `1 → 2` for new writes; historical snapshots remain readable. A missing rating cannot be inferred for a replay or new grant. |
| Notifications | Delivery `1 → 2`; extract published revision-1 Hub layouts if the store has not already moved. Preserve inbox state, protected settings and held delivery attempts. |
| Library notices | `1 → 2`; retain scope and delivery claims. If the original scope was lost, the migration completes with capture disabled. |
| Deletion Requests | Retain shipped `1 → 2`, then apply `2 → 3` to preserve claims, consent, approval and existing Keep decisions. Queue revision 3 includes workflow presentation blocks, optional named presets and revision-bound rule presentation intents. Previously configured collection and artwork defaults are preserved. Default intake routing projects published account overrides into disjoint manual entry points with unique priorities and unchanged match precedence. SQLite and checkpoint formats stay at `1`. |
| Automatic rules | Adopt the published unversioned store in place as `1`. Retain saved enablement, scope, actor, rule data, receipts and last run. Published circuit formats remain readable. |
| Arr metadata connections | Import the published unversioned source into Queue connection format `1` in the Queue `2 → 3` transaction. Preserve the endpoint, credential and revision with removal authorization off. Leave source files and key ring intact. |
| Private SyncPlay integration outbox | Preserve the shipped `1 → 2` chain. |
| Discord Bridge and shared Diagnostics | No new migration step. Discord Bridge's settings JSON can omit the optional `LibraryEmbedTemplateV1` value; existing data uses the default embed automatically. |

## Upgrade operation

Follow [installation and upgrades](../../README.md#installation-and-upgrades).
Replace the standalone Automatic Deletion Requests runtime before starting
Jellyfin with Deletion Requests, retaining its data and keys. Installing the
replacement is the handoff; there is no settings action to adopt connections,
restore previously enabled rules or advance the schema.

Migration does not grant new permissions or replay uncertain operations.
Historical removal requests without exact target proof stay in history with a
safe withdrawal and recreation path. A library scope that was never retained
and a provider's new removal permission require separate operational decisions;
neither prevents migration from completing.

Account Hub backfills archive timestamps only from completed `invite.archive`
commands with a matching invitation ID. Archives without a provable timestamp
are retained. The daily maintenance pass deletes eligible invitations 90 days
after archive; it preserves unresolved provisioning and delivery effects and
bound Discord verification evidence.

Existing issued invites and legacy delivery claims retain their state. The
migration does not create inbox links from old approvals or replay a disclosure.
An explicit replacement invalidates the old link and queues a new one for the
same requester.

## Validation

Keep the published binary fixtures and interruption tests. Earlier published
Queue and rules-writer checks covered retained requests and receipts across
published storage layouts. Installed Jellyfin 12.4.0 verified automatic Arr
handoff, saved rule enablement and claims across restart from the published
baseline. The dispatch-enabled Linux x64 package repeated the v0.3.16 upgrade
and restart with the provider opt-in off and no new effect claim. The
[Notifications binary fixture](../../tests/notifications-published-upgrade/README.md)
checks extraction and restart using an immutable published writer. See
[review status](review-status.md) for remaining evidence.

The December dispatch audit repeated v0.3.16 journal and checkpoint reads and
injected process exits before the Queue migration commit and after its commit
but before its seal. The former resumed once; the latter failed closed with
the original records intact. These storage checks did not change the published
anchor or any migration revision.

### Published storage samples (2026-12-08)

| Published input | Storage evidence |
|---|---|
| `v0.1.0` (`9b79d859887a17dab60970d72b8d400381249874`) | The Account Hub archive wrote the embedded Notifications revision-1 layout, before Push or the layout registry. The Deletion Queue archive wrote Queue revision 1. |
| `v0.1.7`, `v0.1.15`, `v0.2.0`, `v0.3.7` | For each tag, the Account Hub and Notifications archives wrote both the embedded and standalone revision-1 layouts. The samples include early summary settings and a later saved canvas. |
| `v0.3.16` | The Deletion Queue archive wrote Queue revision 2. The six published packages were also installed on Jellyfin 12.4.0, upgraded to the five current packages, and opened across two boots. |

The Linux x64 input archives matched their GitHub asset digests. The storage
probes used published managed writers with the current runtime and synthetic data.
All nine Notifications samples preserved inbox identity and read state, isolated
the recipient, retained the original protection keys and protected route, and
prevented an in-flight delivery from being claimed again. The two Queue samples
retained the original Keep, approval snapshot and uncertain claim across the
ordered migration and restart. The old unclaimed media request still requires
review, and neither Arr effect opt-in was granted.

The installed `v0.3.16` upgrade also preserved Hub retention, Discord settings
and revision, Private SyncPlay configuration, Notifications History and read
state, and single ownership of Queue and automatic rules. The installed upgrade
and restart passed again with the updated 1.0 member UI packages and all six
published input archive digests reverified. The UI changes did not change any
stored format.

Additional managed-writer probes used `v0.1.0` Account Hub for embedded library
notices and `v0.3.16` Notifications for both a scoped standalone store and a
completed published import that lost its original scope. The first two retained
their authorized settings. The completed import disabled capture pending scope
review. All three retained notice IDs and held Discord claims through a second
open, without a new claim or edits to the legacy source. Private SyncPlay
outbox writers from `v0.1.0` and `v0.3.16` retained original audit and
notification IDs, honored the existing lease, and reopened with independent
delivery receipts.

These probes establish storage behavior for the sampled writers. They do not
cover every historical plugin store, intermediate cutover state, or an
installation on an older Jellyfin runtime.
