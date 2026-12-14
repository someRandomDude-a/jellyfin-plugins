# Unified Deletion Requests — owner design decisions

This records current design decisions. See [maintenance decisions](deletion-requests-maintenance.md)
for runtime boundaries and [validation status](review-status.md) for evidence.

## Product and ownership

- Combine Deletion Queue and Automatic Deletion Requests into one plugin named
  **Deletion Requests**, incorporating the rule system and both editors.
- Display the complete pipeline: rule inputs, expansion, metadata, matching,
  proposal creation, request workflow, consent, approval, activity/delay checks,
  claim, execution and outcome. Show which originating rules contributed.
- Provide relevant request-creator metadata and consent/approval blocks. Owner
  selects configurable rule workflows rather than mandatory consent/approval/activity/
  delay blocks. Owner explicitly authorizes administrators to omit these stages.
  This task-specific policy change must be reconciled across domain enforcement,
  tests and documentation; do not silently retain or silently bypass old policy.
  Native identity/access, exact target, durable claims and uncertainty remain fences.
- Subsequent owner instruction changes the destructive boundary to direct Radarr/
  Sonarr unmonitoring and deletion. Seerr is optional request metadata only; do not
  use its requests or file endpoint for new removal/unmonitor dispatch. Add protected
  connection configuration and read-only connection/target test interfaces. This
  is the standing repository policy for media removal. Automatic rules and other
  Arr metadata consumers stay read-only. Preserve TLS/DNS restrictions and exact
  edition/scope. Policy approval does not enable the executor before acceptance.
- Update dependent plugins, integrations, packaging and documentation coherently.
  Retire the separate automation plugin after migration. Historical upgrade
  references and necessary compatibility identifiers must remain where required.
- No release/publication, production operation or permanent-test removal is
  authorized by this design. Preserve unrelated local work.

## Rule lifecycle

- Per-rule choice: administrator review before submission or automatic submission
  through the normal request safeguards.
- A nonmatching proposal remains blocked for a per-rule duration, default 30 days,
  measured from when it became blocked; then cancel it. Later qualifying matches
  automatically create a fresh proposal through the configured submission mode,
  with fresh required consent/approval and full delay. This does not authorize
  recreating user-denied/cancelled or claimed/uncertain work.
- Disabling/deleting a rule removes its contribution to active proposals. Keep a
  proposal if another originating rule independently qualifies it. Preserve manual
  requests, history and durable claims/uncertain outcomes; removal from the active
  queue is not deletion of historical records or proof an in-flight effect stopped.
- Multiple requester behavior is conditional on verified Seerr support. Evaluate
  applicable requester activity/consent conservatively; native Queue protection
  for other eligible viewers remains independent.
- Confirmed absent/unavailable users are represented conservatively at the metadata
  level, not by an extra blanket requester block. No-request owner checks may be
  inapplicable; no missing identity provides consent or native authority.

## Inputs, evaluation and scheduling

- Owner withdrew episode-only expansion. Use whole-series or season scope, with
  direct Sonarr handling under the subsequent boundary change. Do not introduce
  episode-only proposals. Verify season/file membership before effects; never
  broaden a season request into whole-series deletion.
- Connected library inputs combine their matching media; overlapping items execute
  once per rule. Preserve target identity and dependency relationships.
- Paginate the entire library. Track required parent/sibling/aggregate dependencies;
  incomplete/failed evidence cannot be treated as an empty successful result.
- No total proposal-count cap. Bounded paging, concurrency, response sizes, request
  rates and cancellation still apply. Define stable traversal/resumption semantics.
- All rules share the Jellyfin scheduled task. Per-rule **Run now** performs the
  same full evaluation and submits according to the configured submission mode.

## Metadata and logic

- Fixed defaults per metadata field, displayed as readable text, numbers or symbols
  with units where applicable; distinguish confirmed absence from lookup failure.
- Confirmed-absence false results participate normally in comparisons and NOT.
- An independently true OR branch may qualify a rule despite an unavailable branch.
  Do not use a global any-unknown veto. Failed reads remain unavailable rather than
  becoming affirmative evidence under negation/negative comparisons.
- Per-field absence/error semantics and all aggregate quantifiers still need an
  explicit compatibility table. Do not silently coerce dates/identities to zero or
  empty values that manufacture a positive match or authorization.

## Editors, import/export and previews

- Manual rules match native accounts or account properties such as Administrator
  or Non-administrator. Account permissions and native library visibility still
  bound intake. The default manual rule starts with consent, approval, activity,
  delay and target checks. Manual rules own their permissions and graph;
  automatic rules that submit requests own their request workflow.
- Manual entry-point precedence: default < property/group target < individual user
  list. Multiple group matches use explicit priority order. No matching entry point
  hides creation controls and must also deny creation server-side. Current role,
  origin, workflow, visibility and any required ownership proof are verified
  again before each effect. A revoked entry point does not fall through to a new
  route on an existing request. Its owner can withdraw unclaimed work and submit
  again through a currently eligible route. Shared priorities do not grant access.
- Timeline, notifications and other request surfaces show the selected rule and
  its actual relevant stages, including omitted stages; never imply omitted consent,
  approval, activity or delay checks occurred.
- Notification blocks can send custom text for consent requests or informational
  notices. After creating the notification they expose pending/seen state and let
  the current evaluation finish; they do not hold an evaluation thread open.
  Seen supports boolean and date projections; the requested default is false.
  A missing seen date needs typed absence semantics, not a fabricated date.
  Notification creation must be idempotent across runs/restarts. Delivery/seen state
  is not affirmative consent, approval or native authority.
- No implicit duplicate notification/resend policy: administrators explicitly add
  notification blocks. Notification kind is consent or informational. New consent
  notifications route to the same consent state block; expose a notification count
  and a decoder whose configured numeric outputs trigger when that count reaches
  their number. Deduplicate logical nodes/effects; use fan-out rather than duplicate
  nodes when one signal needs several consumers. Exact counter scope/reset/counting
  semantics are refined below.
- User-facing consent notices expose only Allow / Keep actions. Owner clarifies
  that the output named `consent` means all input users were requested, NOT that all
  users allowed removal. Input accepts one user or a user list. Provide separate
  response/user-list outputs for downstream per-user evaluation. Never reinterpret
  the requested signal as affirmative consent; exact lists/projections need review.
- Every node supports multiple inputs and outputs. Multiple incoming connections
  combine as OR without an explicit selector; outgoing connections fan out the same
  output. AND/NOT and other explicit logic blocks remain available. Typed scalar/list
  fan-in semantics still need definition; boolean OR is not arbitrary value coercion.
- User-list fan-in is a deduplicated union. Per-user conditions can produce matching
  and nonmatching user lists; boolean fan-in remains OR.
- Counter is per request, consent block AND recipient, counting distinct created
  consent notifications, not deliveries/views/evaluations. Explicit graph logic may
  send another notice to a user who has seen the first while leaving an unseen
  recipient at their existing count. No automatic repeat is implied.
- Decoder nodes offer a small pulse/step switch. Pulse emits once when its condition
  becomes true and then stays latched on subsequent evaluations. Step emits true on
  every evaluation where the counter EQUALS the configured number, not >= threshold.
  Preserve per-user pulse latches across restart. Owner requests that rule changes
  reset pulse latches; exact semantic-versus-layout edit boundary and atomic
  downstream effect consumption still need definition. Latch reset alone must not
  clear durable effect claims or resend an already claimed notification.
- All consent notices for the same request/block/user share one internal answer;
  Allow/Keep on any corresponding notice updates that state. Users can change their
  answer while active and unclaimed; re-evaluate current workflow checks and delays.
- Feedback connections are allowed only across persisted state/event boundaries;
  immediate execution loops and infinite recursion are forbidden. Validate graph
  cycles and bound dispatch work rather than relying only on recursive depth limits.
- Keep sets that recipient's consent response false; the graph decides whether to
  wait, cancel or continue another branch. It does not automatically cancel.
- Provide explicit Remove, Cancel request and Wait/pending terminal blocks. Remove
  still enforces native authority, fresh live-playback/coverage checks, exact
  targets, explicit provider opt-in, durable claims and no replay of uncertainty.
  The request submission itself records no viewer consent or deletion approval.
  Approval controls follow a connected approval block in the selected workflow.
- Delay starts when any incoming boolean becomes true (OR fan-in) and resets only
  when all incoming booleans are false. Expose elapsed and remaining time; persist
  timing across restart. Define unavailable input semantics without assuming false.
- Metadata failures appear in logs and block inspection. Evaluation uses fixed,
  conservative per-field defaults visibly documented during configuration, rather
  than requiring an error-routing branch for every metadata node. Defaults must not
  silently turn failed reads into affirmative evidence through NOT/comparisons.
  The field/operator table must establish which defaults are safe and where typed
  unavailable remains necessary.
- Conflicting terminal outcomes use conservative precedence; exact ordering must
  reflect the owner's separate requirement that Wait cannot veto an independent
  terminal branch. Proposed resolution: Cancel wins over Remove; Wait applies when
  neither wins. Resolve the evaluation before dispatch, never by traversal order.
- Wait ends that branch's evaluation and does not prevent another branch reaching
  a terminal outcome.
- Owner requests periodic notification retries with exponential backoff and error
  logs until sent, with updated state observed at the next rule evaluation. Separate
  idempotent notification creation from external delivery. Failed creation does not
  increment count; retry the same logical operation, not a new notification. Use
  persisted bounded retry batches, capped delays, jitter and Retry-After support;
  never interpret uncertain non-idempotent external delivery as safe to resend.
  Owner defines sent as notification created/delivered to the inbox or Web Push;
  durable inbox availability is sufficient rather than requiring every external
  channel. Track Push delivery independently; provider acceptance is not proof of
  device display or Seen. Failed Push retries must not recreate the inbox row or
  increment its consent-notification counter. No native token/device receipt is
  user consent.
- Only execution-affecting rule edits reset pulse latches. Names, descriptions,
  layout changes and switching editor views leave them intact. Resetting a latch
  must not clear durable external-effect claims or bypass uncertainty handling.

- Use the canvas for graph editing. Native JSON round-trips supported semantics
  and layout; external translation is not supported. The automatic-rule set
  exchanges match conditions and library inputs separately from request
  workflow graphs. Rule imports are disabled drafts; imported workflow blocks
  are added to a disabled draft without connecting to existing blocks.
  Unresolved blocks are non-executable; never silently drop their conditions.
- Test/preview never submits. Show evaluated media and each condition/workflow result.
  The canvas highlights the evaluated route and provides block details plus a
  formatted report. Distinguish evaluated, skipped, unavailable, pending human
  action and blocked steps. Do not fabricate execution.

## Canvas semantics

- The canvas is the graph editor for automatic rules, library filters, nested
  circuits and request workflows. Remove the structured editor, shared rendering helpers
  and structured-only styles/controls. Do not flatten or reinterpret existing
  graphs. Keep native import/export; Maintainerr compatibility and external
  translation are no longer goals. External input must not become executable.
- Metadata has fixed defaults, not administrator-written error branches. Node
  and wire help show `Default: {value}`. Preserve keyboard/touch access and
  distinguish unavailable authority from real consent, identity and observations.
- An explicit date or user condition can match a confirmed missing value.
  A failed read or an unverified identity stays unavailable, including under
  negation. Missing values do not equal real values or each other. A missing
  user cannot carry access, receive a notice or supply consent.
- NOT receives a Boolean signal, not raw metadata. XOR is n-ary and true only
  when exactly one input is true, not parity. Keep existing graph resource
  bounds. Unresolved Boolean inputs cannot prove that a known true is unique.
- Conditions can receive a user or user list and test the requested metadata
  for that user or for every user in the list (AND). Keep per-user results
  separate from the aggregate and do not treat missing user evidence as proof.
  **Last played** means the last play of the media being evaluated, not the
  user's most recent play anywhere on the server. For a series or season, use
  the latest play of an episode within the selected scope. An empty user list
  does not qualify a removal condition.
- Add a small in-editor help button opening shareable native authoring documents
  for each importable part. Describe formats, allowed fields/units, wires,
  defaults, evaluation, validation limits, and safe native examples. Do not
  include installation data or credentials, or imply an integration with an AI
  provider. Imported drafts still require administrator review and enablement.

## Live changes and published requests

- Execution-affecting workflow edits apply live to existing **unclaimed** requests.
  Re-evaluate current checks; reset affected timers/pulses and require fresh
  consent/approval when the authorized scope changes. Cosmetic names/layout do not
  reset execution state.
- After an execution claim, continue through edits only when equivalence for that
  request is positively verified and every remaining authority check passes.
  Otherwise stop before the next effect and retain claims, confirmed effects and
  uncertainty for read-only reconciliation. A revision change alone is neither
  persistent target identity nor proof of equivalence; no edit clears claims or
  authorizes replay.
- Shared/overlapping target contributions use **explicit request priority**, not
  an AND of every contributing workflow. Seed manual rules above automatic
  rules; priorities remain administrator-editable. Lower-priority Remove/Cancel
  outcomes do not override the selected rule. Equal-priority conflicting
  workflows block removal until resolved. Retain all origins and any surviving
  manual contribution; selecting a rule cannot broaden the verified target.
- Adopt published-release unclaimed requests through a workflow equivalent to
  the published handler. Preserve existing consent/approval only after target and authorized
  scope equivalence is established; otherwise require fresh proof with an
  actionable path. Historical claimed/uncertain work retains its original claims
  and reconciliation path.
- Add Arr-style explicit path-mapping rows: provider, Arr path and Jellyfin path.
  Defaults are **empty**: equal paths continue to work without a mapping, and no
  mount prefixes or filenames are guessed. Reject ambiguous/overlapping or
  traversing translations and retain exact provider/file/size/scope verification.
- Delay retains the recorded reset semantics: all inputs false resets it; a later
  true input starts the full configured delay. Unavailable input is not false and
  cannot authorize removal. Do not introduce pause/resume elapsed-time semantics.

- Each rule owns its workflow. Omitted conditions are shown as not required.
  An affirmative consent or approval always needs current evidence. Submission
  review authorizes creating a request and is distinct from removal approval.
- Follow the [published upgrade path](migration-consolidation-review.md) and
  retain [published compatibility and restart evidence](review-status.md).
  Live workflow changes re-evaluate saved requests but do not introduce an
  upgrade path from development builds.
