# Development

Start with the [project rules](../../AGENTS.md).

| Topic | Current decisions and evidence |
|---|---|
| Account Hub | [Invitations](account-hub-invitation-design.md) · [Native account writes](native-account-api-review.md) |
| Deletion Requests | [Request and rule design](deletion-requests-design.md) · [Maintenance decisions](deletion-requests-maintenance.md) · [Metadata and imports](metadata-source-parity.md) |
| Integration boundaries | [Ownership](service-integration-audit.md) · [Route authorization](route-authorization-review.md) · [Arr source reviews](arr-contract-review.md) · [Security source reviews](security-contract-review.md) · [Private SyncPlay review](private-syncplay-security-review.md) |
| Changes to stored data | [Published upgrade baselines and migrations](migration-consolidation-review.md) |
| Tests | [Commands](testing.md) · [Manual UI checks](ui-checklist.md) · [Keep/remove/replace inventory](test-cleanup-inventory.md) |
| Release engineering | [Checklist and publication](independent-plugin-releases.md) · [Dependency maintenance](dependency-maintenance.md) · [GitHub workflow map](../../.github/README.md) |

Keep dated results in [validation status](review-status.md) and update or retire a
decision when its replacement is adopted. Keep published migration and reviewed
contract evidence while those versions remain relevant.
