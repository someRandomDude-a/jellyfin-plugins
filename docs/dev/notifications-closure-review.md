# Notifications final cleanup and closure review

## Checkpoint closed — owner authorized, 2026-11-04

Notifications' reviewed audit/cleanup checkpoint is **closed** at the owner's
explicit request. C1–C3/T1 are complete and T2's hardening/promotion blockers are
resolved. Final evidence: **371 backend + 136 Node tests**, ten published-DLL
storage scenarios and four child guard groups, with both local-archive and HTTPS
acquisition validated. Detailed results and limitations below remain authoritative.

Closure is not release approval, manual UI acceptance, certification of untested
upgrade/provider/device/crash boundaries, or permission to commit/push/publish.
All remaining uncertainties and unsupported recovery cases are retained below.
Account Hub's remaining audit is next; it has not started as part of this closure.

Review date: 2026-11-04. **Owner approved C1–C3 and T1/T2 disposition.**
C1–C3 and T1 are implemented; the owner subsequently requested repair of the T2
promotion blockers. The hardened explicit fixture is implemented as recorded below.
No runtime feature, whole test, registry entry or container was removed. Unrelated
uncommitted suite work remains intact. This completes the approved local cleanup
batch, not release acceptance. Remaining installed/provider/device limits still apply.

## Approved batch result

- Removed the retired CI argument and replaced its positive source assertion with
  a scoped check retaining both standalone installed runs, library/restart options,
  package inputs and fail-fast handling. Rejects retired visual options and the
  incompatible Queue-dependent browser fixture in that job. No remote CI run.
- Corrected the library-interest README; marked superseded findings, proposals,
  explicit cleanup and aggregate-UI sections historical without deleting evidence.
- Removed exactly the two approved copy-only assertions; all containing safety
  tests and permanent registry entries remain.
- Deleted only T1's `Program.cs` and `Audit.csproj`. Adjacent outputs, other probes,
  upgrade assets/results/datasets and containers remain untouched.
- Post-edit checks passed **371 backend + 129 Node tests** in all independent groups,
  using the existing reviewed target snapshot. No fresh discovery, packaging,
  installed fixture, remote workflow or provider test. No visible/workflow runtime
  change, so no additional UI acceptance is claimed or requested for this batch.

## Approved inventory and original findings

### C1 — Replace a retired CI invocation and its stale contract assertion

`.github/workflows/tests.yml` creates `$studio = @('--notification-studio')` for
Notifications and passes it to the first standalone installed check.
`scripts/integration.mjs` explicitly rejects that option before fixture startup.
Consequently that Notifications CI invocation cannot reach installed checks.
`scripts/workflows.test.mjs` currently *requires* the retired flag, so its passing
result masks this wiring drift. This is a source-established invocation conflict,
not evidence that a remote GitHub run was executed in this review.

**Approved and applied:** remove only `$studio` and its argument from this job. Keep
both standalone installed runs, with/without native Security, `--library`, restart
checks, package inputs and fail-fast prerequisite handling. Replace the obsolete
positive assertion with a focused contract that rejects retired visual options
and retains these installed/API checks. Do not substitute `--browser-workflows`:
that fixture requires Queue plus Notifications, unlike this single-plugin job.
The broader GitHub workflow audit remains a later checkpoint.

### C2 — Replace stale guidance; retain dated evidence

`plugins/notifications/README.md` still says library additions support **All
additions**. Current registration, backend policy, personal UI and canonical
`docs/main/notifications.md` instead require explicitly selected Requested/Watchlisted/
Favorited children under Library updates plus the master gate. Historical All
additions records are preserved but cannot authorize delivery.

The [Notifications guide](../main/notifications.md) describes the current choices;
the [upgrade inventory](migration-consolidation-review.md) records the data
preserved on migration.

### C3 — Removed only two approved cosmetic assertions from mixed frontend tests

| Exact location | Proposed removal | Required retained coverage |
| --- | --- | --- |
| `scripts/notification-studio.test.mjs`, `notification preview renders plain placeholders and allowlisted styles without scripts or requests` | `assert(root.textContent.includes('Media image'))` | Hostile text stays literal; no script/image requests; unsafe font falls back to inherited typography. Keep the test and registry entry. |
| `scripts/notification-catalog.test.mjs`, `registered notifications navigate by registering plugin and exact reported type, including duplicate names` | Exact `No notification types reported` copy assertion | Exact source/type routing, empty producer identity, hostile source/name safety, no injected markup and no writes on navigation. Keep the test and registry entry. |

These assert placeholder/empty-state wording, not authorization or API behavior.
No whole test/file removal, CSS/geometry gate or feature removal is proposed.
Check empty/loading/preview copy manually instead.

## Keep inventory

| Group | Decision and distinct contract |
| --- | --- |
| Inbox, Push, Discord routes, webhooks, library observer, Studio and local audit | **Keep.** All remain supported features. |
| Shared `IntakeTests`, `RegistryTests`, `HttpTests`, `GroupingTests`, `BlockedAndImportanceTests`, `ViewedExpiryTests`, `UserErrorBoundaryTests`, remaining `SecurityTests` | **Keep.** Validation, scopes, current native identity/access, commands, preference precedence, retention, durable receipt acknowledgment and limiter boundaries. |
| `DeliveryTests`, `WebhookTests`, `WebPushTests`, `WebPushTargetTests` | **Keep.** Current route/recipient/link checks, network restrictions, real loopback signature/status behavior, protected data, crypto, claims, retry bounds, ambiguity and restart. Similar setup is not duplicate enforcement. |
| `StorageIntegrityTests`, standalone `StorageTests`, `MigrationRegistryTests`, migration cases in `WebPushTests` | **Keep.** Published format families, original keys, terminal/requeued uncertainty, source changes, five owned settings tables, rollback/checkpoint restart, unknown schemas and incomplete-extraction non-merge. One-time upgrade behavior is not a disposable test. |
| `ProducerRoutingTests`, `PermissionRoutingTests`, `LibraryRegistrationTests`, `LibraryOwnershipTests`, `LibraryRecoveryTests`, `DiscordBridgeTransportTests`, `AuditForwardingTests`, `LocalAuditTests`, `WebInjectionTests` | **Keep.** Different owner/load-order, privacy, live authority, independent acknowledgment, recovery, pagination/export, output bounds and failure boundaries. |
| `DefaultsAndStudioTests` and remaining Studio/catalog frontend cases | **Keep.** Numeric/font/layer limits validate payload/resource safety; snapshot/draft/revision and native-label initialization cases are workflow/runtime contracts, not appearance acceptance. |
| Bell suite, Push settings, audit frontend and Notifications-owned `scripts/web-ui.test.mjs` cases | **Keep.** Request bounds, deduplication, account switching, unsaved-secret disposal, command payloads, permission consent, device isolation and automatic cleanup. Menu dismissal/gesture tests retain no-command and consent constraints, not pixel gates. |
| Generic producer aggregate protocol and library alias tests | **Keep.** They establish other-producer compatibility and scoped ordered writes; they do not restore All additions in the native library UI. |
| `DiagnosticsTests` and cross-plugin Hub/Bridge/Security tests | **Keep.** Shared integrity and active-owner safety belong to their respective later audits too; location/overlap alone does not justify removal. |
| Public `MapNotificationAuditExport` helper in shared `Endpoints.cs` | **Keep for this closure.** Repository C# search finds its declaration only, but external implementation-library consumers are unknown. It maps a Hub URL and is not the standalone local audit API. Removal needs a separate public-compatibility decision, not a dead-code assumption. |
| Internal detached Push enable/disable buttons in `bell.js` | **Keep for now.** They are not appended controls, but their handlers are invoked by the visible device switch. They are not unused user cleanup commands; deleting them as dead DOM code would delete active enrollment/opt-out behavior. |

No new obsolete runtime-code removal is established by this pass. Previously
approved direct Discord/capsule/duplicate-ingress removals remain as documented;
their replacement safety coverage and persisted receipts are retained.

## Temporary probes: explicit disposition before release

- **T1 — Approved and removed:** only `Program.cs` and `Audit.csproj` in
  `notification-delivery-audit-20261104`.
  These reproduced pre-repair route/uncertainty defects. Current permanent worker,
  Bridge adapter/client and retry tests cover the repaired boundaries. Retain dated
  evidence; do not delete neighboring directories, containers or other probes.
- **T2 — Historical review; hardened replacement implemented:** released-binary upgrade harness
  `Program.cs` / `Audit.csproj` and asset-verification helper in
  `notifications-upgrade-audit-20261104`.
  It adds actual published-DLL execution and abrupt committed-checkpoint exits
  beyond permanent SQL/mock fixtures. Do not claim those are redundant. Promotion
  needs reviewed asset digests, isolated data/key ownership, current SDK/ABI binding,
  bounded child processes, combined failure reporting and an explicit entrypoint
  decision. Until promotion is approved/completed it stays outside permanent
  registries/workflows, and its release disposition remains open. Do not remove
  verified assets, result files or datasets through blanket directory cleanup.

### Historical T2 promotion review result — superseded by the repair below

Inspected `Program.cs`, `Audit.csproj`, `download-release.ps1` and safe published
metadata. The recorded asset digest is
`d052af98816f6b21b06b1798709dfd7ade6cea8566b3e2d7d0fbc1b8b0050b2c`
for `v0.3.16` / `531538f7dffb7dc16c2b21ba5f70345f72bd5e48`.
This review did not re-download or re-execute released DLLs.

Useful distinct contracts are ten real-published-DLL storage upgrades, protected
data/key preservation, cross-account isolation, held historical attempts and
abrupt committed extraction-checkpoint exits. Retain these for a hardened test;
the existing SQL fixtures alone do not replace this evidence class.

Do **not** promote this temporary program unchanged:

1. `Audit.csproj` has absolute developer-machine project references and no portable
   entrypoint binding discovery/toolchain/run evidence. Its current runs inherited
   the reviewed snapshot externally; the program itself does not establish it.
2. Caller-provided root/run paths and manifest database paths lack fixture ownership
   markers and containment validation. Refusing an existing scenario directory is
   useful but insufficient for a permanent mutation-capable fixture.
3. The console implements seed/crash/verify modes but no orchestration with bounded
   child-process execution, expected-exit validation and blocked-step reporting.
   Verification combines failures; seed setup is correctly fail-fast.
4. The downloader selects the newest stable release and refuses a changed anchor;
   historical fixtures must instead retain an immutable reviewed anchor independently
   of a newer release. It downloads to a reusable filename before validation, lacks
   explicit request deadlines/size/archive bounds and relies on live API/checksum
   agreement rather than enforcing the reviewed digest in code. Download/extraction
   must use a fresh fixture-owned location and preserve existing evidence.
5. Promotion needs a portable process clock instead of depending on a test fixture
   assembly solely for `Clock`, and an explicit supported execution platform. These
   win-x64 storage probes are not an older-host or cross-platform support matrix.

Recommended entrypoint: a separate explicit published-storage-upgrade command
using the repository bootstrap/run snapshot, not automatic normal-unit discovery
or a new visual gate. Register only after hardening and validating fixture-safety
failures and all independent scenarios. No such entrypoint was added by this batch.
T2 remains an explicit **pre-release blocker**: complete reviewed promotion or
obtain a separately reviewed removal/replacement decision. Preservation outside
CI is not promotion, a new release gate or a waiver of the temporary-test rule.

### Approved T2 hardening and promotion

The owner requested fixing these blockers. Added the portable production-referencing
project `tests/notifications-published-upgrade/PublishedUpgrade.csproj`, its own
process clock, and explicit `scripts/test-notifications-published-upgrade.ps1`
entrypoint using standard verified bootstrap/latest SDK/ABI/freshness/run evidence.
The command is Windows x64 only; it does not introduce an older-host matrix.

- An immutable historical anchor pins v0.3.16 tag/commit/asset/SHA-256 independently
  of GitHub Latest. Local read-only archive input still requires that exact digest.
  Runner and child independently check it before loading/extracting published DLLs.
- New owned artifact directories only; no caller storage/root/reset parameter.
  Children require owner marker, known protocol/fixed scenario, bounded metadata
  and link/reparse-free ancestors/fixture tree. Manifests contain identities/evidence,
  not operator-supplied database paths. Failed originals are never overwritten.
- Acquisition bounds the whole body, bytes and redirects; only approved GitHub
  HTTPS release hosts are allowed. Extraction rejects path traversal, duplicates,
  symlinks, excess entries/expansion and missing DLLs before writing fixed names.
- Build and child deadlines/output limits, process-tree termination, exact checkpoint
  exit validation and independent scenario failure aggregation are implemented.
  Dependent checks stay blocked after failed seed/checkpoint. Safety failures stop
  immediately; partial results and remaining not-run scenarios are retained.
- Safe results record run/target/props/dependency audit, fixture inputs and current
  runtime assembly fingerprints. No real credentials, provider sends or production
  storage are used. This is fixture containment, not a concurrent-operator sandbox.
- Seven focused Node guard tests are assigned to Notifications in `test-plan.mjs`.
  The actual published-DLL command remains explicit, outside normal solution/unit
  discovery and GitHub workflows. It adds no cosmetic or automatic visual gate.
  Child setup also checks wrong-owner/path-escape/future-protocol and hostile archive
  cases before running the ten storage scenarios. See the
  [fixture guide](../../tests/notifications-published-upgrade/README.md).

Initial focused validation passed all seven guard tests; the first compile found a
local-name collision in fixture code, corrected without runtime/plugin changes.
A fresh standard bootstrap discovered Jellyfin 12.4/Security 2.6.5, verified stable
tools and passed freshness for 78 declarations. Ten scenarios then passed with all
three expected abrupt checkpoint exits; initial promotion evidence is
`artifacts/notifications-published-upgrade-lIL2Xn/results.json`. Final post-recording
rerun passed all ten scenarios and four child guard groups, recorded at
`artifacts/notifications-published-upgrade-viqDG1/results.json` with final fixture
source, runtime assembly and run-input fingerprints. Only the old external
`Program.cs`, `Audit.csproj` and `download-release.ps1` were then retired. Earlier
external results/assets/datasets remain preserved as dated evidence. T2's reviewed
promotion/hardening blockers are resolved for this explicitly scoped fixture.

The default real HTTPS acquisition path also passed all ten scenarios and all four
child guard groups at `artifacts/notifications-published-upgrade-Cc5yxY/results.json`.
Final affected current-run checks passed **371 backend + 136 Node tests**, including
the seven new registered runner-safety cases; docs/registry/workflow checks retain
the separate explicit fixture boundary. No plugin/runtime/UI or migration changed.

## Evidence from this closure review

- **371 backend tests passed:** 213 shared + 158 standalone Notifications, using
  the existing reviewed Jellyfin target/toolchain snapshot with no restore. No
  fresh latest-version discovery, package or installed-upgrade run in this pass.
- **129 Node tests passed:** 86 bell + 35 owner frontend/docs/registry/workflow
  tests + 8 Notifications-owned mixed frontend tests. All independent groups ran.
  Pre-edit the workflow test passed despite C1; post-edit it enforces the repaired
  boundary. Green source contracts are not remote CI execution.
- The retained fresh-install fixture was running on a loopback port.
  It did not use upgraded storage or a live Discord Bridge.
- See [published upgrade coverage](migration-consolidation-review.md) and
  [validation status](review-status.md) for storage and installed checks.

## Closed checkpoint and remaining uncertainty

The approved **C1–C3/T1** cleanup is complete and checks pass. C1 no longer passes
the rejected flag; remote execution remains unverified. T2 has a hardened explicit
replacement as described above; final validation/disposition is in review-status.
The owner authorized this qualified checkpoint closure on 2026-11-04. Account Hub's
remaining audit is next; this is not complete release acceptance. No source
publication or remote workflow execution was performed.

Manual upgraded-UI checks, native permission/physical Push, connected Discord/Seerr,
every-earlier-release installed upgrades and inside-transaction kill/power loss
remain unverified. Already-completed incomplete extraction and prior development
schema-2 automatic recovery remain intentionally unsupported pending separate
recovery review. Owner transfer/recovery is not implemented. These limits must
remain visible; approving cleanup does not certify release readiness.
