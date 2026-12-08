# Changelog

Published notes are maintained in [GitHub releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases).

## [Unreleased] — 1.0.0

- Integrate automatic rules into Deletion Requests. Published rules and their
  protected metadata connections migrate without a settings action. Migrated
  credentials do not authorize removal.

- Require fresh Jellyfin native playback history and live-session verification for
  activity eligibility; remove the continuous-observation-window fallback. A
  successful native read with no saved playback history means unplayed at that
  check; failed/incomplete checks still withhold verification.

- Add administrator-controlled activity filtering for personal request lists and
  voting. Default to allowing any enabled user with current media access to vote.
- Bound Keep rejections to an administrator-set duration (default 30 days) or new
  activity, then apply normal activity protection. Keep uninvolved voters' personal
  delay preferences out of permanent request floors; preserve existing floors,
  history and durable claims in the consolidated state 2 → 3 upgrade (shipped 1 → 2 unchanged).

- Bound parallel media-status reads, retain failed lookups and honour rate-limit
  cooldowns so DOM updates cannot generate an automatic retry storm. Keep consent,
  proposal and execution checks unchanged; expose safe Retry-After responses.
- Verify concrete media identifiers instead of treating saved connection revisions
  as persistent identity; preserve matching consent/approval fingerprints.
- Explain administrator blockers and media-identifier mismatches.
- Show immediate loading states, concise context actions and compact timelines.
- Default administrators to Active when no approval decision is pending.
- Replace Requests polling with explicit, reopen and change-event refreshes.
- Present backlog, journal, coverage and diagnostics in themed tables.

Deletion remains opt-in, consent-bound and freshly verified. Uncertain dispatches
are never resent automatically. See [safety limits](../../docs/main/safety-and-permissions.md).
