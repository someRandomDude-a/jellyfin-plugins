# Account Hub: Jellyfin 12.4 account API review

Use native services where they preserve the required behavior. Keep the reviewed
host-context adapter only for guarantees those services do not yet provide.
This is source-contract evidence, not a new installed test or performance result.

| Operation | Jellyfin 12.4 contract | Fit for Account Hub |
| --- | --- | --- |
| Account reads, password changes, session revocation | `IUserManager` and `ISessionManager` own these operations. The password service uses the configured authentication provider. | Already use these services. Retain Hub's admission, session/factor proof, durable command boundaries and revocation handling. |
| New accounts and invitation signup | `CreateUserAsync(name)` commits a default user and publishes its creation before returning. It accepts no initial disabled policy, chosen password, or reserved ID. `POST /Users/New` sets an optional password in a separate call after creation. | Not equivalent to a disabled, hidden, non-admin first commit with the pre-reserved identity. Creating then disabling, even inside Hub's own queue, leaves an intermediate native state. Do not use that sequence as an onboarding fallback. |
| Editing existing users | `UpdatePolicyAsync` locks the target and loads it inside that lock but applies a full `UserPolicy` supplied by the caller. `UpdateUserAsync` copies entity values, permissions, preferences, schedules and profile image rather than applying a narrow patch. Neither accepts an expected revision or executes Hub's live actor and target checks in the same native transaction. | Not equivalent for managed-field policy changes, presets, groups, resets or rollback. Reading and merging immediately before invoking either method still permits a concurrent native edit between the read and write. Do not substitute either for the managed write adapter today. |
| Enable and disable | The policy endpoint has its own rules (for example, it rejects disabling an administrator) and runs separate session revocation for disabling. The underlying policy service still takes a full policy. | It is not a flag-only replacement for Hub's live authority, self/last-enabled-administrator checks, or durable revocation handling. Keep the narrow adapter for the flag and native service for revocation. |
| Rename and deletion | Native services exist, and the native HTTP delete route also revokes tokens and removes playlists. | Use the appropriate native service for any supported, authorized operation. Do not add a feature, bypass route-level orchestration, or replace deletion with direct row removal merely to standardize the implementation. |

## Bulk changes and existing risks

- Hub applies policy to at most 100 selected users. The group path processes
  users individually, excludes administrators, checks revisions, and records
  per-user snapshots and outcomes. Group rollback is target-specific and
  restores only managed fields; a failed or uncertain user does not undo an
  entire batch. There is no native bulk transaction in the reviewed user
  service. A future compatible patch operation could be invoked once per user
  without changing the bulk UI or promising all-or-nothing behavior.
- Keep writes bounded and scoped per user. Do not parallelize full-policy
  replacements, hold one native write lock across the whole batch, or
  automatically repeat an uncertain write. Improve previews and shared
  read-only lookups first. Measure wall time and native transactions for 1, 25
  and 100 synthetic targets before making throughput claims.
- The older lifecycle `JellyfinUserService.CreateUserAsync` wrapper creates
  through native services before setting `IsDisabled`. Its comment about there
  being no empty-password window does not establish disabled-first behavior.
  It is not a replacement for Account Hub's invitation provisioner; review
  any remaining exposed routes and their admission before relying on it.
- Native `CreateUserAsync` also calculates a legacy internal ID from the
  current maximum before saving. Calling it through Hub's own queue does not
  serialize unrelated native or third-party callers. Do not change native
  constraints, repair IDs live, or widen the existing context adapter to
  compensate for an upstream gap.

## What would make a swap acceptable

Look for upstream support for atomic creation with initial disabled policy and
recovery-safe identity, and a managed-field mutation that supports conflict
detection and the required live authority checks. Before switching, exercise
isolated creation/interruption, concurrent native edits, actor demotion and
target promotion, last-admin protection, session revocation, native events,
and mixed-success/restart behavior in a bulk fixture. Never treat a
check-then-write sequence as an atomic authorization boundary.

## Keeping native dashboard creation available

`UserCreationQueue` replaces the five-minute override. Native `POST /Users/New`
and Hub redeem/resume share one in-process gate: one operation at a time,
16 total slots including the active operation, and at most ten seconds waiting
for admission. Full or expired waits return a busy response without starting
creation. The native request first checks eligibility using Jellyfin's uncached
authorization service; the ordinary Security and Jellyfin pipelines run after
admission. A check on the reviewed native MVC action refuses execution without
the gate, including unexpected path aliases. Hub validates its input and rate
limit before waiting and rechecks its password policy and invitation admission
afterward. Once started, the gate waits for the operation to finish even if the
client disconnects. Neither path persists request passwords or automatically
retries a creation whose outcome is unknown.

The gate needs to cover identity allocation through commit, not just lock by
username. Both creation paths select a legacy internal ID from a shared
maximum; two different usernames can collide. Do not acquire a separate native
database transaction around `IUserManager.CreateUserAsync`: it opens its own
context. Two transactions do not make one atomic operation and can block each
other. Do not modify Jellyfin's schema or repair existing IDs as part of this
change.

This prevents overlap **between the enrolled paths**, not all callers of
`IUserManager`. Other plugins' direct calls can bypass an HTTP gate. A complete
solution is an upstream allocation guarantee shared by all native creation
callers. The queue also does not change the upstream dashboard flow's separate
account and password commits. If disabled-first behavior is required for
dashboard-created accounts too, use a reviewed shared disabled-first operation
behind the dashboard entry point or wait for upstream support. Preserving the
UI and endpoint is distinct from leaving the implementation untouched.

Keep existing-user policy edits separate. A per-account gate can order enrolled
writers, but cannot make a stale full-form policy safe: a later write can still
overwrite fields it never intended to change. Field-level patches, live
authorization and either a conflict check or a merge inside the native write
boundary are needed. A bulk edit should keep per-account outcomes rather than
hold the creation lock or a single native transaction across all targets.

The acceptance plan uses disposable Jellyfin to verify simultaneous
native/native and native/Hub creates (same and distinct names), unique internal
IDs, unaffected existing accounts, and native routes with and without a BaseUrl.
Check authorization after queueing, saturation, cancellation before admission,
disconnect after a write starts, and restart after an ambiguous result. Inventory
other enabled creation callers and report any that cannot share the gate. See
[review status](review-status.md) for the evidence and outstanding checks.

Reviewed upstream source: [`IUserManager`](https://github.com/jellyfin/jellyfin/blob/v12.4/MediaBrowser.Controller/Library/IUserManager.cs),
[`UserManager`](https://github.com/jellyfin/jellyfin/blob/v12.4/Jellyfin.Server.Implementations/Users/UserManager.cs),
and [`UserController`](https://github.com/jellyfin/jellyfin/blob/v12.4/Jellyfin.Api/Controllers/UserController.cs).
