# Jellyfin Manager releases

## Prerequisites and setup

Use a reviewed immutable source commit, an unused `vX.Y.Z` version, current
dependencies and the [latest-only acceptance policy](dependency-maintenance.md).
Enable Actions/Docker jobs and configure required reviewers on **plugin-release**;
a workflow declaration alone does not create human approval requirements.

Dependency freshness and final acceptance remain mandatory. See
[validation status](review-status.md) before attempting release.

## Release Jellyfin Manager

Run **Actions → Release plugins → Run workflow** on the default branch, select
`plugin=all` and enter `vX.Y.Z`. The workflow resolves a source commit already
merged into the default branch. It runs Windows/Linux root tests and
installed/browser/matrix/native Security/external acceptance, then builds one
Manager package for each of `linux-x64`, `linux-arm64` and `win-x64`.
Validation covers Manager identity, inventories, immutable URLs and checksums.
Linux x64 also checks a clean installation and published upgrade with restart.

Dependency maintenance uses this same engine with an exact tested merge SHA and
itemized release notes. A failed test/freshness check cannot fall back to older
software. A manual run creates its tag only after package validation and the
protected publication approval. Existing tags are never moved.

Select `validate_only` to run exact-source acceptance and validate all release
packages without creating a tag or release or updating the public catalogs.
Publication still requires a normal run with current dependencies and protected
environment approval.

Use the tested merge SHA for both `ref` and `expected_commit`. Manager requires
`plugin=all` and an unprefixed release tag. Pull requests do not publish releases.

## Gate ownership

- Every selected plugin runs `scripts/test.ps1 -Plugin <id>` on Windows/Linux,
  common contracts, package/inventory validation and disposable latest Linux amd64
  installation with/without this run's checksum-verified native Security package.
- Notifications runs its storage/migration/routing and shared backend/frontend
  tests. Queue also runs the notification backend it depends on. Hub/Discord run
  their shared Security/notification suites; lifecycle suites run with Hub.
- Private SyncPlay additionally checks native socket/playback/guest isolation and a
  separately compiled SDK consumer installed through a disposable catalog. Its SDK
  retains the independent 1.1.0.0 identity, not the plugin release version.
- Hub and Deletion Requests releases require the relevant real external-provider
  fixtures in external-only mode. Unrelated plugins do not acquire a full-suite
   matrix dependency. Suite releases require all 32 subsets, 64 with/without native
   Security, plus full root/core-workflow/external gates. Visual layout and skin
   checking is manual, not an additional release gate.
- Tests/packages share one current-run target/toolchain/source/image snapshot;
  publication rechecks freshness and rejects intervening upstream changes. Required
  environment approvals remain in place.

## Release checklist

1. Obtain authorization for publication and review the exact source commit and
   [validation limits](review-status.md). Never move a tag or replace published assets.
2. Verify the last actual published tag, commit and persisted formats against the
   release inventory. For each changed format keep one automatic step from its
   published revision. Retain shipped steps in order; local builds, drafts and
   unpublished tags are never migration baselines.
3. Validate ordered upgrades from published database/config/record revisions,
   interrupted migration, original keys/identities, old-request equivalence and
   safe re-evaluation/recreation paths. Preserve consent, claims and uncertain effects.
4. Pass current dependency/source-contract and selected/suite safety gates against
   the same target/toolchain/image/source snapshot. Never use stale fallback software.
5. Validate architecture packages, identities, ABI, archive safety, inventory/licenses,
   immutable URLs and checksums. Cross-packaging does not certify installed Windows/ARM.
6. Retain branch checks and `plugin-release` approvals. Provide affected manual UI
   checks and state whether they were performed; manual checking is not a new gate.
   Do not upload credentials, databases or secret-bearing fixture state.

## Immutable publication and catalog repair

After protected approval, the engine verifies or creates the immutable tag,
creates a draft, uploads validated assets and
publishes with GitHub's **Latest** marker without replacing existing versions/assets. Partial draft uploads fail
closed for operator review. History retrieval failures block publication rather
than discarding older entries. Cross-packaging is not native Windows/physical ARM
acceptance, and automated fixtures do not authorize human/live destructive tests.

**Update plugin manifests** downloads and validates an already published release,
then updates the three `catalog/manifest-<runtime>.json` feeds. Each must
contain only Jellyfin Manager with matching versions and ABI. Preserve
published Manager versions. The three feeds and derived
`releases.json` README metadata update in one
non-forced commit; races re-read/re-merge the latest parent up to four attempts.
Conflicting immutable metadata is rejected. README badges use the newest published
Manager entry in `releases.json`.
An existing catalog can gain the summary through an authorized catalog-only repair;
no source-branch README commit is needed. Badge caches may delay display briefly.

If publication succeeded but the catalog update failed, run **Update plugin manifests**
with `all` and the existing published tag `vX.Y.Z`. Rerunning a release action
for an already published version also performs catalog-only repair. It does not
rebuild, retest or replace published bytes; it is not new software certification.
Never delete/recreate a release or move a tag to fix a catalog.

Use only the [combined architecture installation feeds](../../README.md#installation-and-upgrades).
Legacy per-plugin branches remain bootstrap/history inputs, not additional updated
compatibility feeds. Missing URLs/versions are not yet published. Local packaging
never changes the public catalog or installed servers.

## Local verification

Use `scripts/test.ps1` for the full suite and `scripts/package.ps1 -Plugin manager`
for the unified package. See [testing](testing.md) for the installed fixtures.

## References

- [Project rules](../../AGENTS.md) · [Latest-only maintenance](dependency-maintenance.md)
- [Testing](testing.md) · [Dependencies](../main/dependencies.md)
- [Current validation](review-status.md)
