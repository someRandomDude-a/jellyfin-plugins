# Deletion Requests maintenance decisions

See the [design](deletion-requests-design.md) for rule and workflow semantics and
[validation status](review-status.md) for installed evidence.

- One Jellyfin task owns rule intake, verification and scheduled removal. The
  separate re-evaluation worker restores pending state on startup and wakes on
  committed request, activity, rule or connection changes. A one-minute fallback
  covers pending deadlines and external changes with no Jellyfin event; it
  stops when verification has no pending work. Playback coverage and the daily
  scheduled tasks retain their own deadlines.
- Rule intake and rule-dependent checks can fail independently. Unavailable
  rules do not authorize a removal, imply a no-match, freeze the Queue's own
  storage, or prevent an unrelated manual Arr request.
- Arr transport edits preserve request identity. Before the next effect, the
  current endpoint must confirm the same target, exact remaining files and the
  confirmed monitoring change. Read-back for a sent effect uses its original
  connection. A 404 on a replacement endpoint cannot reconcile an unconfirmed
  record deletion; Arr does not expose a durable installation identity.
- Keep original Queue-owned consent, approval, policy, pinned target and effect
  records. Fresh bounded Jellyfin reads supply current saved playback and live
  sessions; coverage gaps, playback-start delay resets and consent invalidation
  still require Queue-owned evidence. Do not convert old stored activity before
  checking cleared history, read failures, overlapping sessions and published
  restart behavior.
- Notifications owns delivered notices and Seen state. Queue retains producer
  intent, durable receipts and local fallback only where needed. Delivery and
  Seen cannot authorize removal.
- Artwork intents remain valid across design edits with the same input
  signature and collection target. An incompatible edit requires new rule
  evidence; restoration touches only plugin-owned presentation.

For the operational path for older requests, see the
[published upgrade guide](migration-consolidation-review.md#upgrade-operation).
