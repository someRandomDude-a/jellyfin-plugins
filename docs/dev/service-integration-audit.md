# Integration boundaries

| Flow | Ownership and enforcement |
|---|---|
| Account changes and invitations | Account Hub verifies live administrator or invitation authority, reserves disabled accounts before provisioning and publishes events after commit. Uncertain credential or external account effects are not repeated. |
| Recovery and account links | Jellyfin Security verifies the target's exact same-browser native session for recovery. Discord identities require an explicitly verified native link. |
| Seerr account lifecycle | Account Hub rechecks identity, role, connection and operation scope at dispatch. Seerr sends are distinct from media removal. |
| Removal intake and rules | Deletion Requests verifies native visibility, ownership, rule scope and current evidence. Notifications readiness gates new intake; a match never supplies consent or approval. |
| Removal execution | Deletion Requests dispatches through a reviewed Radarr/Sonarr contract after explicit provider opt-in, exact native target verification and a durable claim for each effect. Historical Seerr attempts use read-only reconciliation. |
| Inbox and delivery | Notifications owns preferences, inbox and library observation. It rechecks recipient access and delegate scope. HTTPS webhooks pin validated DNS answers, verify TLS and sign each payload. Discord Bridge owns allowlisted delivery and keeps separate durable claims. |
| Parties and guests | Private SyncPlay owns party admission. Guest leases are media-scoped and recheck native owner/session authority. |

## Open validation

- Security 2.7.0 retains a trusted-device row after native account deletion and
  restart. The old session was denied. Recheck this native cleanup boundary on
  the next reviewed Security release; Hub does not own native trust records.
- Provider timeout, process interruption and outcome reconciliation on
  installed Seerr account operations remain open. The disposable HTTPS and
  Discord checks are recorded in the
  [delivery audit](review-status.md#delivery-transport-audit-2026-12-02).
  Live Discord gateway registration/resume, real channel/DM permissions and
  human slash-command and redemption flows still require separate approval.
- Current Arr endpoint equivalence and changed-target rejection passed on
  [disposable Jellyfin and Radarr](review-status.md#playback-provider-changes-and-release-packages-2026-12-01).
  Seerr association equivalence and older provider fingerprints need separate
  evidence. Retain the original claims.
- Published storage, interrupted upgrade and mixed-package coverage as described
  in the [1.0 upgrade path](migration-consolidation-review.md).
- Installed physical device, supported host/architecture and manual theme checks
  still listed in [validation status](review-status.md).

See the [dependency matrix](../main/dependencies.md) and
[route authorization review](route-authorization-review.md) for operational scope.
