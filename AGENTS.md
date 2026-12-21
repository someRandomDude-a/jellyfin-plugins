# Project rules

These are the owner's approved long-term development rules. Apply them across this
repository. Detailed guides explain mechanisms and commands; dated evidence and
temporary blockers belong in `docs/dev/review-status.md`, not here. If a guide or an
existing test conflicts with these rules, flag the drift and reconcile it within
the approved task rather than treating the old implementation as the policy.

## Working boundaries

- Preserve unrelated work. Obtain explicit permission before committing/pushing,
  tagging/publishing releases, changing remote settings/secrets, running human/live
  Discord fixtures, or mutating production systems.
- Never include personal names, email addresses, account identifiers or personal
  home/workspace paths in repository docs, comments, examples or checked-in
  diagnostics. Use relative paths, generic placeholders and synthetic identities.
  Sanitize copied logs and screenshots before sharing or storing them.
- Local edits and isolated synthetic tests are allowed within the requested task.
  Fixtures must own their temporary data, accounts, containers and networks. Never
  use production data, mounts or credentials as test fixtures.
- Do not read `.env`, secret stores or credential values unnecessarily. Never put
  secrets in source, URLs, workflow inputs, logs, diagnostics or uploaded artifacts.
  Use protected application stores and narrowly scoped GitHub secrets. Separate
  privileged automation from candidate-controlled code, artifacts and caches.
- Preserve TLS validation, endpoint/DNS restrictions, signature checks, replay
  protections and resource limits. Do not weaken safety to make a test pass.

## Test purpose and scope

- Permanent tests must establish meaningful behaviour: API contracts and payloads,
  adversarial inputs, authorization, factor proof, cross-account isolation, consent,
  approvals, identity, quotas, concurrency, resource bounds, failure containment,
  crash/restart recovery, migrations, secret handling, packaging or release integrity.
- Keep a small set of core end-to-end invitation, recovery, consent and approval
  workflows. Keep focused frontend safety tests for deduplicated requests, bounded
  retries, session switching, unsaved-secret cleanup and safe command payloads.
  Backend/API enforcement is required even if the UI hides an action.
- Prefer observable behaviour to source spelling. Keep source-text assertions only
  for meaningful boundaries that cannot reasonably be tested at runtime. Keep
  fixtures/snapshots only when they establish a distinct compatibility or failure
  contract. Do not retain obsolete tests simply because they already exist.
- Do not make visual appearance, spacing, positions, colours, responsive geometry,
  dragging, snapping or cosmetic theme checks permanent automated release gates.
  Extract security/API/core-workflow checks from mixed visual suites before removing
  their visual scaffolding; never discard unique safety coverage with a whole file.
- Temporary development tests are allowed, but must remain outside permanent test
  registries, normal build/test entry points, release gates and GitHub workflows.
  Before release, remove them or explicitly review/promote useful focused tests.
- Run all independent tests/groups, collect failures and print a combined failure
  summary before exiting non-zero. Setup, authorization and fixture-safety failures
  remain fail-fast. Stop dependent scenario steps after their prerequisite fails;
  report them as blocked/not run, never as passed or executed.
- Distinguish unit/mock, installed, live-provider and physical-device evidence.
  Do not claim compatibility or UI acceptance from a build or source scan alone.
- Test removal requires an approved grouped keep/remove/replace inventory. Update
  registries, scripts, workflows and guides coherently after approval.

## UI simplicity and content

- Apply these rules to **all plugins and all user-facing text**, including
  administrator dashboards, settings, editors, dialogs, notifications and errors.
  Keep interfaces simple, intuitive and visually consistent; preserve accepted
  layouts unless the requested change requires otherwise.
- Show only information needed to understand the current state, choose an option
  or complete the next action. Omit redundant instructions, repeated reassurance,
  implementation terminology and explanations of obvious controls.
- Keep development status, architectural details, test evidence and integration
  acceptance commentary in project documentation or optional diagnostics, not in
  routine page introductions. If a feature is unavailable, show a short, honest
  status beside the affected control and an actionable next step where one exists.
- Use progressive disclosure for optional detail: labelled expandable sections,
  help icons, contextual help or context-menu explanations. Keep help discoverable,
  keyboard-accessible and usable on touch; never rely on hover or a context menu
  as the only way to discover an essential action.
- Use short, plain-language labels and outcome-focused copy. Explain technical
  settings with a brief summary first; put defaults, examples, precedence rules
  and edge cases in optional help rather than long paragraphs beside every field.
- Design around the user's first action. Put the main content and its next action
  in the default view; do not put the primary canvas, preview or navigation
  behind another disclosure. Make clickable regions visibly interactive and use
  native links and buttons with keyboard focus and clear destinations. Keep
  plugin health, its scheduled tasks and error history in that plugin's final
  Diagnostics tab, not on a shared Jellyfin sidebar page or repeated across
  other settings sections. Keep actionable local failures and
  warnings by the controls they affect.
- Use formatting to make information easy to scan: group related values, align
  labels and controls, and use consistent badges for state. Syntax-highlight
  structured samples and diagnostic output without changing the exact text users
  copy, and pair colour with text or a symbol.
- When explanations are useful, present them with clear headings, concise lists,
  grouped controls and restrained visual hierarchy using shared, theme-aware UI
  patterns. Prefer a well-placed explanation over another permanent banner or
  decorative card. Do not redesign unrelated UI merely to restyle its text.
- Make status and purpose understandable at a glance. Put short, consistently
  placed status badges next to the item they describe, and pair each semantic
  colour with a familiar symbol and readable label. Use theme-aware success,
  warning, error and neutral treatments; never rely on colour, icons, hover or
  position alone. Align related actions beside their item and visually
  distinguish positive, neutral and destructive actions without adding
  unnecessary confirmation steps. Preserve required proof, consent and
  confirmations. Dismissible popouts should support Close, Escape and clicking
  outside, restore focus, and protect unsaved or uncertain actions.
- Across all plugins, present reference material as structured, scannable content:
  use labelled tables or definition lists for fields/defaults, and headings, lists
  and separate examples for guides. Render JSON, YAML and other code as read-only,
  syntax-highlighted text with theme-aware contrast; labels and text must still
  convey meaning without colour. Keep long examples and diagnostics in bounded,
  keyboard-accessible regions. Code editors must have a clear label, fill the
  available width, allow vertical resizing and remain usable on small screens.
  Preserve exact copy/download text and render untrusted content as text, never
  HTML. Prefer the shared presentation helpers over plugin-specific formatters.
- Do not hide information necessary for informed consent or safe operation:
  destructive consequences, scope, required confirmations, security warnings,
  material limitations, unsaved changes and actionable failures must remain clear
  at the point of decision. Simplifying copy must not conceal disabled execution,
  imply success or readiness, weaken safeguards or change command semantics.
- For a straightforward action, show the scope and consequences beside a
  single confirmation control. When an action already has a reviewed summary,
  confirm it there without a second confirmation prompt. Keep required preview
  evidence, security proof, consent and independent approvals.

## Frontend changes and manual acceptance

- All frontend interactions must support skins/themes, including administrator
  interactions such as Deletion Queue approval pages. Server configuration/settings
  pages are exempt from third-party skin compatibility, but must still honor
  Jellyfin's selected light/dark theme and all security requirements.
- Prefer native controls, inherited typography and theme variables. Avoid fixed
  foreground/background palettes, global overrides and dependence on a particular
  skin's DOM. Fail safely on unsupported markup without replacing native commands.
  Do not promise compatibility with every third-party skin.
- After any visible or workflow change, summarize what changed, affected pages and
  roles, and what the user should check manually. Include changed controls/copy,
  navigation, loading/error states and affected skins/themes as appropriate.
- Whenever handing off manual review, start an isolated disposable Docker test
  server with the relevant current plugin build and provide its URL and test login.
  Use fixture-owned data and synthetic credentials only; never mount production
  data or use live provider credentials. Leave the server running for review and
  identify its container. If Docker or setup is unavailable, report the blocker
  and do not imply that a review server or manual acceptance exists.
- Report automated checks run and remaining uncertainty. Manual visual acceptance
  is a user checklist, not an additional release gate. Never claim it passed unless
  it was actually checked. Backend-only work needs UI checks when it changes
  frontend behaviour.

## Runtime compatibility and versioned upgrades

- Target the latest stable supported Jellyfin and external providers. Do not add an
  older-host runtime matrix without an explicit support-policy change. Historical
  plugin data/configuration are supported upgrade inputs, not old server defaults.
- Bind builds, tests and packages to matching SDK/ABI and reviewed upstream
  contracts. Keep server-owned packages aligned with the host. Freshness/discovery
  failures must not silently select older targets or rewrite immutable release
  source. Use the documented bootstrap/run snapshot rather than an IDE baseline.
- Version every database, configuration and persisted record format. Discover each
  stored revision and automatically apply every missing migration in order,
  including any cross-store prerequisites. Advance a revision only after its
  step succeeds; skip completed steps on restart. Migration must not require a
  settings action or grant permissions absent from the published data.
- Preserve upgrade paths from every published GitHub release to the current
  release, including configurations, protected data and old requests. Development
  and candidate deployments are not supported upgrade starting points. Do not
  add compatibility code or a recovery path for interim local formats.
- Use one coherent migration set per logical major change/revision. A migration
  revision is not automatically a SemVer major release. Always consolidate the
  entire unpublished migration suffix since the verified last published GitHub
  release into one next revision per independently versioned store/format. This is
  the owner's standing approval for local consolidation; do not accumulate interim
  development revisions or ask again merely to consolidate that unpublished suffix.
- Never consolidate across the published boundary or rewrite shipped migrations.
  Establish the actual last published release and each format's shipped revision
  from the published release inventory and immutable source, not GitHub's Latest
  marker or an unpublished local tag. Record the release tag, commit, format
  baselines and final consolidated revisions in the migration review/status guides.
  The recorded release anchor is **v3.1.0**, commit
  **a85301829f045142a08a5e901d6615baa525ed2a**; reverify it before consolidation and
  update this anchor when a newer actual release is published. Details belong in
  `docs/dev/migration-consolidation-review.md` and `docs/dev/review-status.md`.
- After every authorized release is actually published, update the recorded anchor
  in this `AGENTS.md` to that release's verified tag and immutable source commit,
  and update the migration baseline/status records coherently. Do not advance the
  anchor for a draft, candidate, local tag or failed publication. If publication
  fails, retain the previous published anchor. This bookkeeping requirement does
  not authorize committing, pushing or publishing without explicit permission.
- Migrations may rewrite persisted safety fingerprints and reviewed upstream
  compatibility fingerprints after explicit compatibility review establishes
  equivalence. An unknown upstream contract or a new version number is not approval.
- Include old requests and old safety blocks in migration/re-evaluation planning.
  Preserve original consent/approval only when target and authorized scope remain
  equivalent. If equivalence cannot be established, present an actionable
  recreation/reconsent path rather than an unexplained permanently stalled request.
- Re-evaluation must not manufacture authorization, invent an external outcome,
  clear a durable claim or turn uncertain work into a fresh dispatch.

## Authority and component ownership

- Recheck live native identities, roles, visibility, ownership, scope, revisions and
  applicable proof at API/domain boundaries. Request-body identities, browser
  flags, stale claims, Discord roles and delivery receipts are not native authority.
  Preserve same-origin mutation controls and scoped producer/recipient access.
- Jellyfin and native Security own authentication/factors. Recovery requires the
  target account's exact same-browser native session marked verified and unblocked
  by Security, including its own approved bypasses. The sole signed-out exception
  is separately enabled, single-use, five-minute verified-mailbox recovery for
  non-administrators with live native lockout checks. Discord links always require
  the verified session. API keys cannot substitute. Operational administrator checks
  and applicable fresh-proof requirements remain distinct from this recovery flow.
- Account Hub owns managed accounts, invitations, verified identity links and its
  audit. Templates do not copy administrator privileges, credentials, factors or
  removal consent. Publish domain events only after the domain change commits.
- Standalone Notifications owns the shared inbox, preferences and active worker.
  Discord Bridge owns allowlisted Discord transport, not native identity/consent.
  Keep recipient privacy and current access checks through queued delivery.
- Deletion Queue owns removal authority, evidence, consent, separate administrator
  approval, activity/delay, claims and destructive dispatch. Notifications readiness
  gates new intake, not access to existing consent, Undo and history.
- Automatic Deletion Requests evaluates/submits bounded proposals; it cannot
  execute removal or manufacture consent/approval. Arr metadata reads are GET-only.
  Imports stay disabled pending review and reject unsupported semantics atomically,
  rather than silently dropping conditions. Unknown evidence is not permission or
  a successful match, including under Boolean negation/composition.
- Private SyncPlay owns party/session/media admission and scoped guest access.
  Missing optional integrations cannot grant membership, general library access or
  native playback authority.
- Keep plugins independently usable within their declared dependencies. Installation
  metadata is not readiness. Missing providers must not create permissive fallbacks,
  duplicate owners/inboxes/workers, guessed identity links or replacement credentials.

## Media identity, effects and retries

- Connection details and connection revisions are **not** verification/dispatch
  fences or persistent media identity. Connection edits alone must not invalidate
  equivalent work. Verify the Jellyfin media ID against its current removal-provider
  mapping; verify Seerr associations separately where requester metadata or
  pending-request decline is used.
- Retain quality/edition, whole-series scope, request ownership, live permissions,
  consent, administrator approval, activity and delay checks. A date, rule match,
  gesture or approval cannot supply someone else's consent.
- Radarr is the removal boundary for movies; Sonarr is the removal boundary for
  whole series and seasons. Only Deletion Requests may dispatch these operations,
  after explicit administrator opt-in and validation of the supported provider
  contracts. Verify the exact provider record, edition, scope and individual files
  against current Jellyfin evidence and explicit path mappings. Persist each
  effect's claim before dispatch. Never broaden a season request, bulk-delete
  unverified files, delete directly from the filesystem, or infer physical-file
  absence from a provider response.
- Seerr is optional requester metadata, not a fallback for media removal. Keep
  pending-request decline separately authorized; do not delete Seerr request
  history. Preserve historical Seerr claims for read-only reconciliation.
- Persist a durable claim before an external effect. Preserve original snapshots,
  quotas, history and uncertainty. Do not blindly retry claimed/uncertain deletion,
  password or delivery effects after timeout, crash, restart, migration or restore.
  Explicit read-only reconciliation is separate from resending an operation.
- Use bounded exponential backoff with jitter and Retry-After support for retryable
  reads/transient failures. Bound attempts, delays and concurrent work. Do not let
  DOM changes, polling, refreshes or cache eviction cause request/retry storms.

## Runtime efficiency and Jellyfin ownership

- Prefer supported Jellyfin events, plugin invokers and explicit commit callbacks
  over polling. When the plugin owns the change and no signal exists, add one
  after its transaction commits. Coalesce signals, keep callbacks short and
  non-blocking, unsubscribe or cancel on shutdown, and re-read durable work on
  startup. A wakeup is not evidence of authorization, readiness or delivery.
- No recurring scan, provider probe, or database transaction just to discover
  whether plugin-owned work exists. Keep timers only for a defined deadline or
  fallback: coverage, expiry, retention, health, scheduled rules, bounded retry
  or state for which no reliable event exists. Document the reason, cadence and
  stop condition. Bound and serialize work; do not open a write transaction for
  an unchanged result. Retain required liveness, revocation and restart checks;
  replace data polling separately from those safety checks.
- In web clients, use navigation, session, visibility and scoped DOM events
  where supported. Make fallback reads active-only where feasible, deduplicate
  in-flight work, and cancel or discard stale responses on navigation or account
  changes. Bound retries and never replay an uncertain mutation.
- Read authoritative data through supported owner services. Reuse reads within
  one decision, batch and page expensive work, and do not persist a second copy
  merely for convenience. Preserve pinned evidence, policy, consent, approvals,
  revisions, durable claims and history the plugin owns. Never reuse cached
  authority for a new authorization or external-effect check.
- Jellyfin owns its database, schema, migrations and recovery. Keep plugin
  data and migrations in plugin-owned storage; never add plugin tables, triggers
  or constraints to native storage, open the native database file directly,
  or repair, reset, rekey or change its settings. Prefer supported Jellyfin
  APIs and services for authorized native changes. If those cannot preserve a
  required account-management guarantee, narrowly scoped access through
  Jellyfin's own database context is allowed only in an explicitly reviewed
  adapter for the matching host contract. Justify and test any new operation
  or expansion; keep it transactional, bounded and limited to necessary
  fields, with live native authority checked at the effect boundary and events
  after commit. Preserve disabled-first provisioning, conflict protection,
  native events and recovery when replacing an adapter. Unknown native
  contracts fail closed.
- For optimization claims, compare equivalent disposable idle and active
  workloads. Distinguish wakeups, database opens, reads/writes and requests
  from whole-host CPU, memory and latency. Report what was measured and its
  limits; do not weaken integrity, authorization or durability for a benchmark.

## Storage integrity and failure containment

- Migrations preserve keys, installation identities, protected data, history,
  consent/approval and claims. Do not bypass integrity failures by resetting stores,
  repairing seals, regenerating keys, editing native identity/schema constraints or
  clearing journals/checkpoints. Unknown/future schemas fail safely with actionable
  compatibility/recovery instructions.
- Restore consistent stopped storage/key/identity sets; preserve failed originals.
  Do not use an old backup to authorize repeating an uncertain effect. Local seals
  do not prove absence of rollback of an entire valid older installation.
- Contain plugin/provider failures without granting unsafe access or intentionally
  stopping the host. Test malformed input, exhaustion, corruption, cancellation and
  restart boundaries. In-process plugins are not a sandbox; never promise zero
  possible host crashes or universal race safety from bounded tests.

## Releases and reporting

- Require explicit permission for source publication and release/remote operations.
  Preserve exact-source acceptance, immutable tags/assets, branch protections and
  release-environment approvals. Failed gates must not merge or release.
- Before release, confirm the intended migration revision, consolidation decision
  and actual published baseline. Validate ordered upgrades from supported published
  revisions and old-request re-evaluation, including config/data integrity and
  interrupted-migration behaviour. Never rewrite shipped migration history.
- Report migration changes, unsupported development-state recovery limitations,
  test evidence and affected manual UI checks. Temporary tests must be removed or
  explicitly promoted before release. Manual UI checking is not a new release gate.

## Detailed references

- Ownership: [dependencies](docs/main/dependencies.md), [notification contracts](docs/main/notification-producer-api.md).
- Safety: [permissions](docs/main/safety-and-permissions.md), [route authorization](docs/dev/route-authorization-review.md), [native recovery](docs/main/security-recovery-integration.md).
- Persistence: [storage recovery](docs/main/plugin-storage-recovery.md).
- Operations: [testing](docs/dev/testing.md), [dependency maintenance](docs/dev/dependency-maintenance.md), [release checklist](docs/dev/independent-plugin-releases.md#release-checklist), [manual UI checks](docs/dev/ui-checklist.md).
- Optimization and native storage findings: [current review status](docs/dev/review-status.md).

Existing runtime connection-revision fences and incomplete historical migration
paths need separate reviewed implementation work. Do not remove their safety
tests or claim migration compatibility merely to make the code match this policy.
