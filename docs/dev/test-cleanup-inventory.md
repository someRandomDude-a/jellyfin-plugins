# Remaining test cleanup inventory

## Suite usability cleanup

| Group | Decision | Reason |
|---|---|---|
| Rule exchange, workflow blocks, artwork and collection ownership | Keep | Verify disabled imports, atomic rejection, typed wiring, explicit saves, and restoration of rule-owned effects without disturbing independent media or requests. |
| Inbox history, recipient isolation, grouping, retries and gesture commands | Keep | Verify exposure and delivery decisions, bounded reads, explicit Undo and no replay of uncertain writes. Closed-inbox paging now has a regression check. |
| Invitation, recovery, scoped approval and SyncPlay admission | Keep | Verify real role, factor, session and media boundaries. Retain the legacy User Manager compatibility tests for code Account Hub still uses. |
| Workflow movement draft test in `scripts/deletion-workflows-ui.test.mjs` | Replaced | Verify Undo cancels disconnection and Redo saves exactly the wire removal on explicit save. Typed wire gestures retain their own coverage. Review canvas movement manually. |
| Literal block type-lock test in `scripts/deletion-workflows-ui.test.mjs` | Updated | Assert that a wired Boolean exposes only True/False choices while an unwired literal can still change its type. The old absence-of-select assertion no longer represents the contract. |
| Legacy `plugins/deletion-queue/test-infrastructure/smoke.py` dashboard text assertions | Replaced | Check controller loading and private state exclusion in both resources. Retain standalone startup and API checks. Verify synthetic Seerr settings before saving and reject unsupported execution. |

The artwork editor's unused checkbox branch and retired collection-preset import
limit branch were removed. Legacy mixed preset documents still reject atomically
in the editor. No permanent test was removed.

Notifications closure follow-up, 2026-11-04: approved promotion/hardening replaced
the temporary published-binary probe with the explicit repository storage fixture
and seven focused registered tooling guard tests. The obsolete external probe's
three executable source files were retired after passing local-archive/HTTPS runs;
assets/datasets/results remain evidence. The ten scenario contracts and abrupt
checkpoint exits were retained, not replaced by source-shaped mocks. See the
[closure review](notifications-closure-review.md) and
[fixture guide](../../tests/notifications-published-upgrade/README.md). No runtime
feature or published migration was removed and no new visual gate was introduced.

Review: 2026-11-02. This supplements the previously approved cosmetic-suite
cleanup; it is not approval to discard runtime safety tests.

Wider audit follow-up: keep the added Hub replay/uncertainty/equivalence tests,
Notifications scope-import/damage/review tests and the administrator explicit-save
workflow regression. These establish identity, non-resendability, upgrade privacy,
failure containment and API payloads. No further removals were made or proposed.

Wiring follow-up: keep both-order Notifications/Bridge container and worker-isolation
tests, Queue audit/inbox independence tests and SyncPlay stale-publisher/damaged-
outbox tests. They establish component ownership, privacy, acknowledgment and
failure containment. Keep the three optional-Seerr/core containment regressions;
they establish that damaged optional data is neither reset nor allowed to disable
unrelated account administration. Review of the remaining studio font/geometry-number cases
found API/style allowlisting and invalid-payload bounds, not cosmetic screenshot
gates; retain them. No additional removal group is proposed in this pass.

Push follow-up: replace the old HTTP 503 automatic-replay expectation with explicit
429 rejection retry bounds, while adding separate HTTP 503/network uncertainty and
partial-device acceptance regressions. Keep durable claim/restart/concurrency,
stale-generation, cancellation, Retry-After, access/privacy and ordered extraction
tests. The administrator status test establishes no auto-resend/reset requests and
safe settings payloads, not visual appearance. No files or test groups were removed.

Approved notification consolidation: replace interim-schema upgrade expectations
with unmarked-2/interim-3/future rejection assertions that preserve original jobs.
Keep published schema-1 rollback tests at Push transformation and revision-commit
boundaries, plus all three extraction interruption phases. The complete-suffix
consolidation is explicitly owner-approved and now standing policy; no shipped
migration fixture was removed or renumbered.

| Group | Decision | Reason |
|---|---|---|
| Temporary `artifacts/service-audit-probes/Program.cs` and `AuditProbes.csproj` | Remove temporary fixture sources | Six original defect probes now have focused permanent regressions in Hub Seerr lifecycle/storage, notification delivery, rule storage and Arr metadata suites. Retain audit logs as dated evidence, not test entry points. |
| Queue gateway, target/ownership, activity, claim/reconciliation and endpoint tests | Keep | Establish authorization, correct external target, durable uncertainty, bounded reads and credential isolation. The five routing-fixture failures were corrected by supplying upstream evidence, not by dropping scenarios. |
| Hub Seerr lifecycle/storage and credential-binding tests | Keep | Establish dispatch authority, native-deletion semantics, protected credentials, schema rejection and crash/retry constraints. |
| Notification transport/delivery tests | Keep/replace old replay expectation | Keep stale-worker, identity/body, bounded retry and failure containment coverage. Expired claims must retain uncertainty instead of becoming automatically sendable. |
| Maintainerr enabled-draft acceptance | Replace policy-conflicting happy path | Keep valid/hostile input atomicity, unsupported metadata/scope/action rejection and no-write assertions; assert the approved import hold. Native JSON round-tripping remains separate. |
| Remaining `scripts/presentation-ui.test.mjs` cases | Keep | Preview request payloads, confirmation, revisions, blob cleanup and stale-response cancellation are workflow/resource contracts, not screenshot geometry gates. |
| Remaining `scripts/admin-ui.test.mjs` cases | Keep | Safe diagnostic rendering, draft preservation, bounded pagination, provider/task contracts and prevention of accidental setting changes. Do not remove the whole file because it also exercises help rendering. |
| Remaining guest/player designer suites | Keep | Preview sandbox isolation, no native/media credential requests, untrusted preview messages, safe settings payloads and failed-draft preservation. Cosmetic geometry was already removed in the earlier cleanup. |
| `guest-player.test.mjs`: standalone viewport/margin/object-fit and fullscreen source-spelling test | Approved remove/replace, 2026-11-02 | Owner approved removing the CSS geometry/source-spelling assertions. Runtime fullscreen entry remains in the player workflow; runtime exit was added there before removal. Admission, playback authority, isolation and retry coverage stays. |
| Fresh installed/provider, native recovery and core browser workflows | Keep | Build/source scans cannot replace installed API, session and integration evidence. |

No additional permanent whole-file removals are proposed from these reviewed
groups. The owner-approved guest-player test cleanup above changes no registry,
script or workflow entries because the containing safety suite stays registered.
Additional removals require a specific grouped keep/remove/replace
inventory and owner approval. Manual appearance, themes and geometry remain user
acceptance checks, not automated release gates.
## 1.0 release cleanup

The 1.0 member UI pass updates the existing party creation and Queue refresh
tests for the native visibility selector and the refresh control's accessible
name. Both retain their command, loading, and retry checks.

| Group | Decision | Retained coverage |
|---|---|---|
| `scripts/deletion-workflows-ui.test.mjs`: pan/zoom and group-drag cases | Move viewport and coordinate assertions to the [manual canvas review](ui-checklist.md#deletion-requests-canvases). | Keyboard focus, Undo/Redo, cancellation without a write, explicit saves and unchanged wiring. |
| `artifacts/` browser acceptance helpers from prior review runs | Keep outside the permanent test registry; reuse installed workflow tests for release acceptance. | Installed invitation navigation, playback synchronization, authorization and guest isolation. |
| Private SyncPlay catalog/SDK jobs | Share one reusable job. Tests runs it for suite and independent Private SyncPlay releases. Direct integration runs still include it. | Native guest/playback behavior, archive validation and an independently compiled consumer installed from the catalog. |
| Shared inbox drag check in `scripts/notification-studio.test.mjs` | Keep the existing test until a replacement exercises real DOM event propagation. | Mouse and touch propagation, explicit Undo, one scoped mutation, and no automatic replay of uncertainty. |
| `scripts/assert-release-source.mjs` and its unit case | Replace the unused helper with direct tests of the release workflow's actual selector. | Require the exact source on the default branch, reject mismatched or missing immutable tags, and accept matching annotated tags. |
| Installed missing automatic-rule state | Assert the consolidated API's `503 OperationUnavailable` for reads and writes. | Preserve the installation marker and saved rules without creating replacements. Native Jellyfin and Queue History stay available; the original rules reopen after restoration. |

## 1.0 migration coverage

- Keep encrypted settings, credential-change authorization, endpoint validation,
  exact provider lookups, malformed metadata and optional disposable-provider tests.
- Replace the standalone settings and manual adoption fixtures with startup checks
  for the published protected source, committed-once handoff, missing source
  detection and unsupported format rejection. Metadata tests use the current reader.
- Remove the retired standalone Enhanced Arr import fixture. The current settings
  path still checks URL and key validation; the separate Seerr import is unchanged.
- Seed Notifications extraction tests with the published Hub schema. Retain the
  checkpoint, source-change, protected-data and delivery-uncertainty checks; reject
  local schema-2 data in Hub without cutting over or deleting the source.
