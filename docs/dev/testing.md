# Testing and compatibility

Permanent tests target API/SDK compatibility, adversarial inputs, authorization,
secrets, concurrency, bounded resources, host failure containment, durable effects,
migrations and immutable releases. Keep a small core browser workflow set. Visual
layout, themes, resizing, dragging and pixel geometry belong to the
[manual UI checklist](ui-checklist.md), not automated release gates. The approved
long-term policy lives in [AGENTS.md](../../AGENTS.md).

## Setup and commands

Use current stable Node.js, PowerShell 7+, Docker and the declared .NET SDK. Install
frontend dependencies without lifecycle scripts:

```powershell
npm ci --ignore-scripts --prefix plugins/private-syncplay
pwsh -File scripts/test.ps1
pwsh -File scripts/test.ps1 -Plugin notifications
pwsh -File scripts/test.ps1 -Plugin notifications -List
```

For the unified v2 build, use a fresh output directory. The module test
projects still exercise their isolated service boundaries. Run Manager itself
through the installed fixture:

```powershell
./scripts/package.ps1 -Plugin manager -Tag v2.0.0 -OutputDirectory artifacts/manager-review
node scripts/integration.mjs --manager --packages=artifacts/manager-review --permissions-check --wiring-check --browser-workflows --diagnostics-ui --public-onboarding-ui
```

For the full replacement test, also pass `--manager-upgrade=<directory>` with
the five original v1.3.1 Linux x64 ZIPs. The fixture checks pinned digests,
creates a new isolated installation, replaces binaries while stopped and
checks persisted behavior on two starts. Never supply a server data directory.
For a unified Manager baseline, use `--from-manager-v31` or `--from-manager-v2`
with `--manager-upgrade=<directory>` containing the corresponding published
Linux x64 Manager ZIP. Run each baseline separately.
Add `--upgrade-only=AccountHub` or `--upgrade-only=DeletionQueue` in separate
runs to check partial replacement, interrupted selection, unavailable routes,
restart and rejection of a future module configuration.

`scripts/test-plan.mjs` registers suite and owner/dependency tests through
`scripts/run-tests.ps1`. Listing is offline and does not start fixtures. Suite runs
compile the solution once; selected-plugin runs cover that owner and its actual
dependencies. Registry checks prevent accidentally dropping projects or test files.
Temporary development tests stay outside permanent registries/CI/release gates.

Hosted Tests runs on pull requests, pushes to `main`, and manual dispatch.
Suite and independent Private SyncPlay acceptance share one catalog-consumer job.
Direct Disposable Jellyfin integration runs include that job; release and
dependency acceptance already run it through Tests.

### Consolidated Deletion Requests owner

Use `-Plugin deletion-queue` for requests, handlers and automatic rules. Both retained
.NET test projects reference `Jellyfin.Plugin.DeletionQueue`; the old
`-Plugin automatic-deletion-requests` command aliases the same complete plan. Rule
editor tests mount the consolidated dashboard and the shared components embedded
by that assembly, not the retired administrator page. Original project/source
paths remain compatibility identifiers, not separate runtime ownership.

Installed fixtures now select five runtime owners. `--plugins=automatic` aliases
`deletion`; it must not install the retired automation assembly/task/API. Queue
fixtures compare every shipped settings asset against the tested source, so rebuild
stale archives rather than accepting half-updated markup/scripts. They also exercise
workflow authorization/origin boundaries, pure preview/disabled exchange and
confirmation/revision persistence. These do not establish live handler execution,
direct-Arr removal, published-binary migration or browser/theme acceptance; see
[maintenance decisions](deletion-requests-maintenance.md).

`WorkflowRequestIntegrationTests` uses real authenticated Queue and Notifications
stores with synthetic native identity/library adapters; it covers persisted intents,
inbox/Seen confirmation, suppression/lost acknowledgments, shared native answers,
scope changes, restart, claim races and worker fairness. It is cross-component
unit/synthetic evidence, not installed Jellyfin, real Arr or browser evidence.
Installed workflow checks separately verify handler settings and per-rule selection,
native/same-origin boundaries, revision persistence and exact-source shipped assets.
Neither path currently establishes handler removal authority or published upgrades.

## Failure reporting

Run independent test groups to completion, print all failed commands/groups and
exit non-zero. Node/.NET retain individual reports. Setup, identity, authorization
and fixture-safety prerequisites fail fast. Dependent scenario steps stop after
their prerequisite fails; do not count them as executed. A combined report never
permits a failed required gate to merge or release.

## Latest stable targets

Root wrappers discover stable Jellyfin/Security and generate matching SDK/ABI and
server-owned EF/SQLite/renderer properties. `Jellyfin.Target.props` is an IDE
baseline, not evidence of current acceptance. Raw CI builds without generated
properties fail rather than falling back.

Each run retains a target/toolchain/image/source snapshot, generated properties and
run identity under `artifacts/test-runs/<run-id>/`. Children inherit
`SUITE_TEST_TARGETS`, `SUITE_TEST_RUN_ID` and `SUITE_JELLYFIN_PROPS`; hosted graphs
bind the same run attempt. Snapshots expire and are not permanent pins or cross-run
fallbacks. Start a fresh run without inherited `SUITE_TEST_*` values to rediscover.
Image/checksum/discovery, source-contract or SDK/runtime mismatch blocks acceptance.
Publication refreshes freshness again; a newly changed upstream target requires
new coherent evidence. See [dependency maintenance](dependency-maintenance.md).

## Upgrade coverage

Historical published plugin formats are valid fixtures, not older-host support.
Version databases/configs/records and exercise every missing migration in order,
including interrupted runs, original keys/identities, unknown-schema rejection,
request equivalence/re-evaluation and preservation of claims/uncertainty.

For each changed format, validate one automatic, restart-safe step from the
last published format. Retain published steps so older releases can use the
same chain in order. Record the verified tag, commit and formats in the
[upgrade inventory](migration-consolidation-review.md). Local builds are not
upgrade fixtures. Record actual coverage and gaps separately from unit results.

### Explicit published Notifications storage upgrades

On Windows x64, `pwsh -File scripts/test-notifications-published-upgrade.ps1`
runs ten immutable published-DLL storage scenarios with fresh owned data and
bounded checkpoint child processes. `-Archive <zip>` accepts a read-only local
input only if its digest matches the reviewed published asset. This uses current
bootstrap/SDK/ABI evidence, not an old-host matrix or a new visual gate. The
published fixture is separate from normal CI; focused runner-safety tests are in
the Notifications unit/tooling plan. See the [fixture guide](../../tests/notifications-published-upgrade/README.md).

## Disposable installed checks

`--invitation-profiles` adds a disposable Hub profile/permission/approval/signup
workflow and retained Seerr handoff check. Run it without native Security, live
Discord, or stopped-storage options, optionally with Notifications to verify the
administrator notice. It does not establish live Discord proof or Seerr effects:

```powershell
node scripts/integration.mjs --packages=artifacts/current-candidate --plugins=hub,notifications --invitation-profiles
```

Build new packages from the exact source/run snapshot; never overwrite a published
archive or change a tag:

```powershell
# Substitute an authorized unused candidate version.
pwsh -File scripts/package.ps1 -Tag vX.Y.Z -OutputDirectory artifacts/current-candidate
node scripts/integration.mjs --packages=artifacts/current-candidate --permissions-check --wiring-check --library --v1-flows --database-safety --storage-recovery --browser-workflows --public-onboarding-ui --public-link-ui --diagnostics-ui
node scripts/integration.mjs --packages=artifacts/current-candidate --security=latest --proof --reset-session --extended-security --permissions-check --wiring-check
node scripts/test-combinations.mjs --packages=artifacts/current-candidate --security=latest --wiring-check --output=artifacts/current-combinations --jobs=2
```

- `--browser-workflows` checks installed consent/approval command scope with synthetic
  domain effects. Backend enforcement is independently tested by permission/domain
  tests; a browser route stub is not proof of server authorization.
- Public onboarding/link and diagnostics check real isolated workflows, denial,
  replay and privacy. Onboarding uses Account Hub and Notifications to reveal
  the approved signup link in the requester's inbox. Onboarding and diagnostics
  currently exclude native Security;
  `--public-link-factor --public-link-ui --security=latest` separately exercises real
  enrolled-factor continuation on the owned account. Synthetic link issuance is
  never described as human Discord issuance. Temporary factor/challenge inputs are
  removed and omitted from uploaded evidence.
- Native Security checks use a separate compatible fixture. Plugin subset runs
  retain independent startup, missing-provider, API and failure checks, not visual
  assertions or certification of arbitrary mixed plugin DLL versions.
- `node scripts/seerr-api-integration.mjs --packages=<linux-x64-package-directory>`
  checks current Seerr/Jellyfin APIs and the installed Account Hub lifecycle.
  `node scripts/metadata-arr-acceptance.mjs` exercises GET-only provider reads
  on isolated latest Sonarr/Radarr with synthetic data. The Radarr test image
  uses the LinuxServer base pinned by digest and the official GitHub stable
  Linux musl x64 application archive. The run verifies the archive SHA-256
  before building, checks the running API version, and removes the temporary
  image after the test. Publication rechecks both upstream digests. This fixture
  does not approve a Radarr version for removal.
- Queue artwork tests retain original bytes/pointers, restoration, administrator
  conflicts, hostile-template bounds and disk exhaustion. Renderer safety is not
  visual acceptance. SyncPlay retains actual guest/session/media/SDK boundaries.

## Evidence and permissions

Default commands never load `.env`, contact production services or start human
fixtures. Live Discord requires separate explicit authorization and the
[dedicated credential/destination policy](discord-suite-integration.md#disposable-credentials).
Never upload databases, keys, fixture credentials or unsanitized logs. Preserve
failed attempts as well as successful evidence under the owned artifact directory.

Record current results and limitations in [validation status](review-status.md).
Builds/mocks/cross-packaging do not certify installed Windows/physical ARM,
physical-device Push, production behaviour, trusted proxy/TLS paths or live
provider delivery. Manual visual acceptance is reported separately, not made a
new release gate. See [release procedures](independent-plugin-releases.md).
