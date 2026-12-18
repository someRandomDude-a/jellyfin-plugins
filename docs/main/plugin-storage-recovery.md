# Plugin storage backup and recovery

## Prerequisites

Identify the affected plugin and its storage location, retain the failed originals,
and obtain a consistent backup with its **original keys and installation identity**.
Use compatible plugin versions and stop Jellyfin before restoration. There is no
safe empty-database, new-key or identity-reset substitute for a missing backup.

## Diagnostic retention

**Diagnostics → Error history** reads `SuiteDiagnostics/diagnostics.db`.
Each source retains the newest records in each category for up to 90 days:

| Debug | Info | Warning | Error | Critical |
| ---: | ---: | ---: | ---: | ---: |
| 64 | 128 | 512 | 768 | 128 |

New records omit stack frames if the serialized entry would exceed 8 KiB.
Repeated background warnings and errors are sampled; user-facing failures
still get individual IDs. Startup applies the limits to existing history.
New writes prune expired records and enforce the affected category's limit.
SQLite reuses freed pages. Startup compacts this database only when more
than half its pages are free and at least 4 MiB can be reclaimed.

These limits do not prune configurations, audit chains, approvals, recovery
evidence or delivery claims. Jellyfin and the container runtime manage their
own log files and rotation. Do not delete their files to clear plugin history.

## Backup and restore

Stop Jellyfin before making a filesystem backup or restoring plugin state. Back up the complete plugin-owned directories, including database sidecars, encryption keys, `installation.id`, and Deletion Queue's authenticated head/checkpoint artifacts. Keep backups private: they contain credentials and user data. Do not upload them as test evidence.

Hub and Bridge bind their plugin database to an adjacent installation identity marker. A missing database, mismatched marker, or unreadable original keys requires recovery; it must not silently reset command history or create replacement credentials. Embedded Hub modules share its database and must not recreate it independently.

Restore the database, marker and original keys from the same consistent backup. Never delete the marker, regenerate keys, edit identity rows, modify authentication seals, or copy an unrelated database to bypass recovery checks. Preserve the failed originals separately before a reviewed restoration. A malformed/partial marker fails closed rather than being overwritten automatically.

On first successful initialization, the identity is committed inside the plugin database before the marker is durably created. An interruption before marker creation can resume using the existing database identity. Older installations enroll only after their existing validation succeeds; enrollment is not proof that a pre-upgrade incomplete restore was complete.

Manager 3.1 converts Deletion Queue checkpoints and journal entries to authenticated SQLite records. Keep the database and its head seal together. The indexed store retains request state, the latest 200 history entries and prior command IDs. Do not downgrade to a build that cannot read it. Never remove a checkpoint or a seal to force recovery.

Deletion Requests returns `429 QueueBusy` with `Retry-After: 2` when it cannot
admit a request or start its write transaction. Wait before trying the action
again. This response needs no storage restore. If a write times out or its
outcome is unknown, check its current state before taking another action.

These are plugin-owned storage operations, not instructions to edit Jellyfin's native database. Seerr integration uses HTTP API only; no Seerr database or private configuration manipulation is part of recovery. Restore native Jellyfin and Seerr themselves according to their supported backup procedures.

Installed path-loss/restore tests and long-running checkpoint growth acceptance remain release gates; see [safety and operational limits](safety-and-permissions.md).

## Storage sets and component-specific recovery

| Component | Stopped backup set |
|---|---|
| Account Hub | Complete plugin configuration `AccountHub/` directory, `account-hub.db`, SQLite sidecars, original `keys/`, installation marker and migration history/build version |
| Notifications | Owned `Notifications/` database/key ring and migration checkpoints; initial extraction also requires the intact original Hub backup until migration is validated |
| Discord Bridge | Complete Bridge database, original key ring and installation marker |
| Deletion Queue | Complete `DataPath/deletion-queue/`, including `queue.sqlite3`, SQLite sidecars, `keys.json`, head/checkpoint seals, initialization artifacts and preserved artwork/receipts |
| Automatic rules | Complete `DataPath/automatic-deletion-requests/`, including `rules.sqlite3`, sidecars, installation markers and any original `rules.json`. After migration, editing the JSON file has no effect. Never remove the marker to force a new import. |
| Private SyncPlay | Native XML settings plus `DataPath/private-syncplay/integration-v1.db` and sidecars; parties/invitations/guest leases are in memory and intentionally expire on restart |

Hub migration history is forward-only; future/unknown schemas and invalid audit
chains are rejected. Startup recovery is not permission to downgrade schemas, repair
audit chains or regenerate encryption keys. Local hash chains/seals are not independent
off-host witnesses against restoring a whole consistent older installation.

### Account Hub access templates and protected state

Access templates retains the shipped `GroupIntent` migration and applies
`202612020001_AccessTemplates` for template settings and pending member updates.
The module records a separate protected **version-1 group ownership** document
inside Hub's protected core store.
It reserves first initialization before DDL, then marks the module established only
after schema/constraint checks succeed. An empty reserved first initialization or
intact historical group schema may resume enrollment; partial schemas, unsupported
ownership/history and missing established group tables must not be reinitialized.
Current groups, assignments, baselines and rollback snapshots are validated before
use. A missing referenced group is corruption, not permission to apply an enrollment
baseline. Group failure does not itself reset or intentionally stop unrelated Hub
or Jellyfin functionality.

On **Group storage needs recovery**, stop Jellyfin, preserve the failed complete
Hub set, and restore its consistent original database/sidecars/keys/installation
identity. Do not delete the ownership document or EF history, reset assignments,
recreate snapshots or clear a command claim. A prepared snapshot or unknown command
still represents uncertainty; inspection and restoration do not authorize a resend.
The template worker resumes unstarted rows at startup and wakes after a template
change commits. If a Seerr handoff was already claimed, it first checks for the
original job. Known active-job or capacity rejections wait on a bounded backoff
deadline; interrupted native effects stay available for review.
An intact historical enrollment cannot prove that all pre-enrollment data survived,
and no local witness detects rollback of an entire consistent older installation.

An established Hub missing its command-fingerprint key, including complete loss of
the protected-secret rows, is a recovery failure, not fresh initialization. Original
protected key material and receipts must remain together. A replacement key cannot
recover old command identity or credentials. Unpublished/candidate storage remains
unsupported as an upgrade anchor; no automatic repair/reset path is promised.

### Notifications extraction and held deliveries

The [published upgrade](../dev/migration-consolidation-review.md) preserves delivery
uncertainty and the evidence needed to review it. Use delivery health and history
for review; never resend a provider operation to probe its outcome.

New Hub-location extractions include the reviewed optional producer registrations,
saved layouts/defaults, source grouping and personal grouping tables. These join
the source fingerprint and transactional retirement set; supported older lazy
table absence remains valid, but partial/unknown table shapes fail before cutover.
Changes to those settings while extraction is in progress block source retirement.
Stop Jellyfin and preserve **both** complete storage/key/checkpoint sets if that
happens; do not delete the destination or edit hashes/markers to force a retry.

If extraction reports mismatched checkpoints, preserve both complete stopped sets.
Do not copy rows, remove markers, or restore a backup to repeat an uncertain delivery.

Queue payload-format upgrades preserve keys, consent, history, claims and existing
ciphertext. Older binaries may reject newer formats. Keep automatic deletion disabled
through a reviewed restore and reconcile Seerr outcomes before permitting work. An
uncertain claim is never released for another dispatch; **Recheck Seerr outcome
(never resend deletion)** reads status and may record FilesDeleted, after which the
scheduler may complete the checkpoint without another deletion. Never manufacture
success from an empty path or restore old claims as a retry mechanism.

Restore original artwork pointers and only plugin-owned collection memberships
before uninstalling presentation features; do not delete backups while native
pointers reference them. Resolve administrator conflicts rather than overwriting them.
For SyncPlay rollback, disable optional integration and retain its outbox dormant
with a compatible XML/binary backup; do not resurrect parties or replay stale notices.

Break-glass access remains a local native administrator and Security's own recovery
codes. Hub/module failure never justifies disabling 2FA or editing factor records.

## References

- [Installation and upgrade prerequisites](../../README.md#installation-and-upgrades)
- [Notifications migration](../../plugins/notifications/README.md)
- [Safety and operational limits](safety-and-permissions.md) · [Current evidence](../dev/review-status.md)
