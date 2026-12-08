# Safety, permissions and operational limits

## Prerequisites

Install compatible packages using the [installation guide](../../README.md#installation-and-upgrades).
Keep stopped, consistent backups with original keys and installation identities.
Configure each provider explicitly. Loaded metadata is not evidence of readiness,
delivery or permission. A failed safety check must not be repaired by clearing history.

## Authority boundaries

| Owner | Authoritative decisions |
|---|---|
| Account Hub | Native-session account administration, managed access, invitations, verified identities and central audit. Templates never copy administrator rights, credentials, factors or removal consent. |
| Notifications | Recipient-scoped inbox/preferences/delivery; current administrator/media access and domain command projections are rechecked. Missing access providers fail closed. |
| Discord Bridge | One bot and allowlisted transport. Discord roles, display names and delivery receipts never establish native authority or consent. |
| Deletion Requests | Proposal authority, verified target/ownership, viewer consent, separate administrator approval, activity, delay, durable claims and Radarr/Sonarr dispatch once accepted and enabled. |
| Deletion Requests automatic rules | Administrator-authorized bounded rule evaluation/submission only. A verified requester retains their own identity/authority; no substitution for a disabled requester. Arr reads are GET-only. |
| Private SyncPlay | Native party/session/media authorization plus restrictive guest policies. Invitations do not grant general library access or party-control rights. |

Existing-session password recovery requires the same browser/account's exact native
Security-verified, unblocked session, including native-approved bypasses. No fresh
reset code, API-key, token-only or signed-out fallback replaces that verdict.
Operational administrator permissions and security-sensitive proof gates remain
distinct; native Security's global enforcement is never disabled by Hub settings.

## Native account-write boundary

Account Hub's existing reviewed adapter uses Jellyfin's database context for
disabled-first creation and managed account writes. It uses a bounded single-writer
queue and immediate SQLite transactions, publishes events after commit, and
reserves new identities disabled, hidden and non-admin before native password/policy
completion. Native HTTP creation and Hub onboarding share a bounded in-process
queue. Native authentication and Security still run after admission; Hub
onboarding keeps its disabled-first boundary.

This does not intercept direct internal user-manager calls from other plugins or
arbitrary native writes. Earlier reviews identified native internal-ID allocation
and full-policy lost-update races. Last-second rechecks and finite concurrency
fixtures are not global atomicity proofs. No native schema constraints, migrations,
private locks or automatic duplicate-ID reassignment may be introduced as a workaround.
Duplicate-ID detection requires reviewed offline remediation; cache/legacy ownership
cannot be reconstructed merely by changing a number. One host must own its data.

Builds require reviewed native source-contract fingerprints and a matching SDK/ABI.
Prefer supported Jellyfin services. Keep the reviewed context adapter where a
required guarantee has no equivalent; any expansion needs explicit review.
The existing duplicate-ID diagnostic is read-only and must never perform a live
repair. See the [API comparison](../dev/native-account-api-review.md) and
[project rules](../../AGENTS.md#runtime-efficiency-and-jellyfin-ownership).

## Removal and restore limits

Radarr owns movie removal; Sonarr owns series and season removal. Deletion
Requests must check the exact provider record and pinned files against Jellyfin
and use separate claims for unmonitoring, individual file removal, and any
empty-record cleanup. Season removal retains the series record. The plugin
does not have an atomic remote file-set precondition, delete directly from the
filesystem, or infer physical-file absence from a provider response. Seerr is
not a media removal fallback and request history is never deleted. Pending
Seerr request decline remains a separately authorized action.

A durable claim precedes destructive dispatch. Timeout/crash/uncertain outcomes
must not be resent automatically or retried by restoring an older backup. Explicit
read-only provider outcome reconciliation may record FilesDeleted only for the
recorded effects. Historical Seerr claims retain their original read-only path.
Completing that checkpoint does not send another deletion. A date, rule match,
gesture or administrator approval never supplies another viewer's consent or
bypasses delay.

For historical Seerr work, read-only maintenance also checks for external changes. A verified
external deletion or pending-request decline closes unclaimed work as cancelled,
with an explicit external-change explanation, not queue-performed completion.
A confirmed missing upstream record is interpreted only after checking the saved
Jellyfin–Seerr server association; it is never proof that files were deleted.
Authentication/network failures and mismatched media identity or quality fail closed.
Identity uses the Jellyfin media ID and its verified current provider mapping, not
connection revisions as fences. Some existing runtime checks still reject connection
revision changes; removing those requires behavioural target-switch coverage, not
deleting safety tests alone. Stale notification actions cannot reopen closed work.
Claimed or uncertain work is not automatically cancelled, reopened or dispatched
again; explicit read-only reconciliation remains separate.

Authenticated local journals/checkpoints detect tampering and partial/mismatched
restores, **not rollback of an entire valid database/key/seal set**. No independent
off-host rollback witness is implemented. Preserve claims/history and reconcile
external outcomes before recovery. Bounded journals, replay ledgers, receipts and
outboxes can reach capacity; representative long-running/disk-full testing remains
necessary. Failed outbox writes cannot manufacture event backfill.

Collections/artwork are opt-in native presentation writes, not removal authority.
Original artwork and pre-existing memberships are preserved; administrator conflicts
must not be overwritten. Native image-pointer changes do not provide a universal
atomic compare-and-swap against simultaneous administrator edits. Restore owned
presentation before uninstalling and retain its backups until pointers are safe.

## Host, UI and transport limits

Plugins run in-process, not a security sandbox. Failure containment cannot promise
zero host crashes, corruption or resource exhaustion. Privileged filesystem races,
all crash/effect boundaries, sustained load and every platform/proxy remain outside
bounded fixture guarantees. Use least-privilege hosting and resource limits.

Native configuration-page hosting is administrator-oriented. Public static resources
must contain no private state; every API separately enforces live sessions, role,
scope, same-origin mutation policy and API-key rejection where required. Ordinary
controls use authenticated hosted-Web adapters without persistent Web-file changes;
DOM-replacing skins/native non-Web clients are not automatically supported.

External sends are not exactly-once. Preserve stable IDs and durable uncertainty;
do not replay consumed Discord interactions, ambiguous secret delivery or claimed
removals. TLS, DNS/private-target policy, HMAC signing and narrow ingress checks
must never be weakened to turn a failing test green.

## References

- [Accounts and permissions](account-management.md) · [Creation ownership](account-management.md#native-user-creation)
- [Security/recovery and webhook validation](security-recovery-integration.md)
- [Storage recovery](plugin-storage-recovery.md) · [Discord delivery](../dev/discord-suite-integration.md)
- [Testing](../dev/testing.md) · [Current validation](../dev/review-status.md)
