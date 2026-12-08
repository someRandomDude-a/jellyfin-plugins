# Account Hub invitation permissions: design review

This records the owner's approved behavior and the current local integration.
Runtime APIs, a shared Web/Discord issuer, setup/profile controls, personal
invitations, Discord signup proof, approval notice outbox and Seerr handoff are
now wired. Validation and remaining acceptance limits are recorded in
`review-status.md`; the installed Web workflow is checked separately from live
Discord/Seerr and theme acceptance.

## Authority and defaults

- One explicitly confirmed owner is recorded against a live native administrator
  identity during initial Hub setup. The first administrator to access setup may
  confirm themselves; an unverified Seerr mapping must not grant authority. Claiming
  the owner must be atomic, require a current native administrator session and
  applicable fresh proof, and must not be possible again merely because setup is
  opened or restarted. Owner recovery or transfer needs a separately reviewed,
  safe procedure; loss or corruption must not silently assign another owner.
- The owner controls individual invitation permissions for administrators. Other
  administrators cannot change another administrator's permission, including via
  bulk operations or the global default. Owner and administrator permissions
  start enabled; explicit owner-controlled overrides remain effective. Recheck
  native roles and enabled status at mutation and issuance boundaries.
- Ordinary users inherit invitation permission from their one access template.
  Without membership or an explicit override, creation is off. Individual
  overrides win. The invitation owner cannot hold template membership or be an
  import source. Template edits affect current members without changing owner
  permissions.
- Administrators manage invitation profiles and assign at most one profile per
  user. An unassigned user inherits the global default profile. Administrators can
  choose a configured profile at issuance; ordinary users cannot choose or modify
  their effective profile. No request body, Discord role or browser flag supplies
  authority.

## Profiles and issuance

- Profiles specify bounded invitation uses, expiry and other approved limits, and
  select the access template that supplies Jellyfin and Seerr settings. Server validation
  must reject unsupported or privilege-escalating settings rather than silently
  dropping them. Existing rules prohibiting copied administrator privileges,
  credentials and factors remain in force. Seerr capability and quota semantics
  require explicit compatibility review.
- Jellyfin Web and Discord must call the same domain policy for live permission,
  effective profile, limits and issuance. Discord additionally requires its own
  current verified identity, command authorization and transport limits. Personal
  invitation management must be scoped to the issuing user; administrative
  visibility and actions require live native administrator authorization.
- Approval has an administrator-configured global default, a separate mandatory
  server-wide switch, and a per-invite-profile override. When the mandatory switch
  is on, all profiles require approval regardless of their overrides. Otherwise a
  profile override applies, or the global default if it inherits. When approval is
  required, notify administrators and do not issue the credential until an
  authorized administrator approves. Web and Discord follow the same effective
  decision. Existing pending approvals and already-authorized Discord invitations
  must not be silently approved, invalidated or reinterpreted.
- Snapshot the authorized profile, template ID and relevant settings for each
  invitation. At redemption the account joins that template with the issued
  permissions. Changing the profile's selection affects new invitations. Test how later
  permission revocation, profile edits and invitation revocation affect issuance
  and redemption, without inventing authority for old requests.

## Discord verification at redemption

- Discord verification is a profile option when Discord Bridge is installed. A
  verified proof must bind the invitee's Discord identity to the specific
  redemption, with expiry, one-time use, identity uniqueness and explicit user
  confirmation. The current signed-in account-link flow cannot simply be reused
  for an account that does not yet exist. Do not accept an asserted Discord ID as
  proof or link it to a different account.
- If Bridge is absent or disabled, the requirement is temporarily not enforced;
  preserve the configured setting so it can become effective again. If Bridge is
  installed and temporarily unavailable, wait with an actionable status rather
  than bypass verification. Unknown provider state is not evidence of absence.
  Existing `DiscordBridgeClient.CallAsync` returns null for multiple states and
  cannot make that distinction by itself.
- Check the requirement at appropriate reservation and enable boundaries. Any
  account created before a failed or interrupted proof must not be enabled as if
  proof had succeeded. Preserve durable claims and resumability; do not create a
  second native account or repeat an uncertain external effect.

## Seerr and persistence

See the [1.0 upgrade inventory](migration-consolidation-review.md) for the
published invitation schema and its migration.

- Jellyfin signup can complete while Seerr is unavailable; retain the requested
  Seerr provisioning as queued work until it becomes available. Use Hub's existing
  Seerr lifecycle and durable reconciliation boundaries for
  profile-driven provisioning. Preserve target identity, permission and quota
  checks, effect claims and uncertainty across failure and restart; no blind
  import retry or guessed success. An uncertain effect must remain in explicit
  reconciliation or administrator remediation rather than being automatically
  resent. Communicate pending or remediation status to administrators without
  suggesting Seerr provisioning has succeeded.
- The current `SeerrLifecycle.EnqueueAsync` requires both a native user and a
  discovered instance fingerprint; its worker also rechecks that the initiating
  actor remains an administrator. It therefore cannot directly enqueue an ordinary
  user's invitation while Seerr has never been configured. A durable, bounded Hub
  onboarding handoff now retains the approved profile intent until an authorized
  Seerr job can be created. Synthetic tests cover offline waiting, transfer identity
  and unknown-transfer containment; original effect claims remain in the existing
  worker. A pre-transfer authorizer block can be explicitly reauthorized by a
  current native administrator with applicable proof, without changing the desired
  policy. Unknown transfers cannot use that action to erase uncertainty.
- The existing `account.invite.requested` notification is emitted by a lifecycle
  sink, whereas the current Hub invitation creation path creates its own pending
  record. The new profile path persists notice intent in the domain transaction and
  publishes a stable administrator-only event after commit. The installed fixture
  checks the real standalone inbox contract; pending requests remain accessible
  when Notifications is unavailable.
- Preserve published invitation records, outbox credentials, reservations,
  approvals, protected data and native identity links.
- Test ordered published upgrades and interruption/restart, including old active
  invitations and in-flight provisioning. Record the verified baseline and
  remaining installed-binary evidence gaps in the migration review/status guides.

## Minimum behavior coverage

Exercise owner claim races and administrator demotion; owner-only administrator
permission changes; inherited and explicit user settings; Web/Discord parity;
profile selection and cross-account isolation; tampered limits and privileged
settings; pending approval and old invitations; Discord proof replay, identity
collision, absent/disabled versus unhealthy Bridge; Seerr failure and uncertain
effects; and crash/restart and migration integrity. Test UI request deduplication,
session changes and safe payloads separately from manual theme acceptance. Group
any proposed test removals or replacements for owner approval before applying them.

## Current implementation boundaries

- Explicitly saving the new policy activates profile-based issuance for both Web
  and Discord. Until then, published administrator Web and delegated Discord
  creation retain their existing behavior. Existing invitations keep their original
  policy, approval and claims; the new migration does not assign them a profile.
- The next Hub EF migration is `202611040001_InvitationProfiles`; it adds nullable
  profile snapshots, approval notice intent, Discord signup proofs and Seerr
  handoffs. This is the sole unpublished Hub EF suffix after the verified published
  onboarding migration. Owner and policy protected records and per-invitation
  snapshots each declare version 1. No shipped migration is rewritten.
- Admins confirm the first owner in **Invitation settings**, then configure
  approval, profiles and overrides. Invitation creation defaults live on access
  templates, which can also be created and edited from the profile or settings
  page. Ordinary users access
  `/AccountHub/invitations` (also linked from the reviewed native drawer). Only
  administrators can select a profile; ordinary-user payloads cannot select even
  their assigned profile explicitly.
- Discord signup verification uses a five-minute private code and the bot's
  `/verify-signup code:… confirm:true` command. The page separately displays the
  verified Discord ID for explicit review. Proof is bound to the invitation and
  browser's random signup claim, and the native account remains disabled until
  final admission and identity-link checks succeed. Codes and chosen passwords
  are not persisted in browser storage. No signed-out native session is minted.
- Discord Bridge provides explicit configured availability. An incompatible or
  unreadable installed provider is unavailable, not absent. Absent/explicitly
  disabled providers bypass only the profile's optional Discord requirement; the
  configured requirement is retained.
- Seerr work uses the approving native administrator, or the template-saving native
  administrator when no separate approval was required, as its recorded authorizer;
  never a request-body administrator or the inviting ordinary user. Link rotation
  preserves the original approver.
  The configured API key authenticates upstream calls. Before any handoff the
  authorizer must still be enabled and an administrator; existing Seerr execution
  checks and durable effect claims remain intact. Unknown cross-store transfer is
  inspected, not resent. Blocked handoffs and uncertain upstream jobs remain
  administrator remediation, not automatic success.
- Discord administrator profile selection defers to Jellyfin Web when the configured
  Security mirror requires fresh proof for configuration changes. Discord never
  accepts a native factor code as a substitute for that Web authorization.
- Setup currently uses explicit native administrator confirmation, not automatic
  owner assignment from Seerr. Owner transfer/recovery remains unavailable rather
  than silently granting another account authority.
