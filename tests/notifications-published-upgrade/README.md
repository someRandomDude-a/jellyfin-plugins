# Published Notifications storage upgrade fixture

Explicit **Windows x64** storage check, using actual immutable v0.3.16 win-x64
storage DLLs with current framework/SQLite dependencies. This is not an installed
old-host upgrade, live-provider test, cross-platform runtime matrix or power-loss
certification. It never dispatches webhook, Discord or Push effects.

From the repository root:

```powershell
pwsh -File scripts/test-notifications-published-upgrade.ps1
# Or read an existing package; the exact same digest is still required:
pwsh -File scripts/test-notifications-published-upgrade.ps1 -Archive C:/path/Notifications-0.3.16.0-win-x64.zip
```

The wrapper uses standard bootstrap/latest target, ABI/freshness and per-run
snapshot checks. No manual SDK/IDE-baseline fallback. The historical release tag,
commit, asset URL and digest in `scripts/notifications-published-upgrade-anchor.json`
are immutable fixture inputs, **not latest-host defaults**. A newer release must
not silently replace this published upgrade starting point. Preserve historical
anchors when adding future scenarios after separate compatibility review.

Each run creates a new `artifacts/notifications-published-upgrade-*` directory.
It owns synthetic data, key rings, archive copy and output. There is no caller
database/root/reset option, no production credentials and no automatic cleanup.
Retain failed originals. Owner markers, fixed scenario names, bounded metadata and
link/reparse checks are enforced before child mutations. This is not a sandbox
against an operator modifying files concurrently on the same machine.

Acquisition is GET-only with a whole-body deadline, 64 MiB cap and bounded HTTPS
redirects restricted to GitHub release hosts. Files are create-new, never resumed
or overwritten. Both runner and child verify the reviewed SHA-256 before archive
extraction/assembly loading. Extraction checks paths, duplicate names, symlinks,
entry/expansion bounds and completeness before writing six fixed storage DLLs.
Current SQLite/framework dependencies come from the matched build, not the old zip.

Build runs have a 180-second bound; scenario/safety children have 30 seconds and
1 MiB output bounds. Windows termination targets the child process tree. Checkpoint
children must exit **73**, not merely any failure. Independent scenarios continue
after behavioral failures; failed seed/checkpoint prerequisites block dependent
checks. Ownership/setup failures stop immediately. `results.json` retains target,
run and runtime-assembly fingerprints, passed/failed/blocked steps and unrun modes.

Seven standalone states cover untouched pending, failed, in-flight, sent, terminal
transient/denied and manually requeued deliveries. Three legacy-location cases exit
abruptly at committed staged/cutover/retired checkpoints, then reopen in another
process. Checks retain inbox identities, cross-account isolation, protected routes,
Push keys/subscriptions/defaults, attempts/body/terminal evidence, saved layouts,
defaults/grouping and unrelated Hub data. Ambiguous work cannot be claimed/retried;
untouched pending remains eligible. No resend is used as an outcome probe.

Focused runner guard tests live in `scripts/notifications-published-upgrade.test.mjs`
and are registered to Notifications' normal unit/tooling plan. The published-DLL
command itself is deliberately separate: not in the solution, normal unit registry,
GitHub workflows or visual gates. Its children also test invalid owner/protocol/
scenario requests and hostile synthetic archives before running published inputs.

Reviewed promotion supersedes the temporary external harness's executable sources;
dated assets/results/datasets remain evidence, not permanent test entrypoints.
See [closure review](../../docs/dev/notifications-closure-review.md) for execution
evidence and remaining installed/provider/device/upgrade acceptance limits.
