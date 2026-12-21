# Route authorization tracing and test coverage

## Scope and setup

Run `node scripts/audit-routes.mjs` from the repository root. The current inventory
records MVC actions, catch-all adapters and minimal-handler templates across the plugins and
the shared Security/Notifications modules. Eight legacy lifecycle controller files
are excluded by the active lifecycle project and are explicitly listed as inactive;
the example consumer is not shipped. Use the output from the current run rather
than a retained inventory from an earlier source revision.

This is a source trace, **not a count of executed runtime authorization tests**. It records
route declarations, class/action overrides, source lines and guard-call leads. Minimal
handlers are parameterized templates; the installed adapter/prefix determines the
actual route. Follow each named helper and validate its effects on a disposable server.

## Authority trace by route family

| Family | Authorization path and tests to retain |
|---|---|
| Hub administration, groups, invitations, Seerr and domain proxy | Native live administrator/elevation checks through `HubHost` and current native user state; appropriate command authorization, revisions and durable receipts. Domain proxy allowlists do not replace the domain's own checks. Test anonymous/ordinary/API-key, retained demoted/disabled sessions, stale revisions and replay/conflict. |
| Access template assignment | Native administrator and applicable proof on each command. A mixed protected or stale batch never writes partial assignments. The member worker rechecks the actor, target and saved revisions before applying managed permissions. |
| Provider connection views | Native administrator checks protect settings, status, previews and receipts containing internal addresses. Ordinary-user responses use purpose-specific projections. The optional public Seerr URL is set explicitly and never falls back to the internal connection address. |
| Hub integrated invitation redemption | Public lookup/redeem/resume are intentionally anonymous and token/claim/rate/origin bounded. Native creation ownership, reservation limits and safe provisioning remain authoritative. Static public pages contain no account state. Test invalid/expired tokens, interruption, duplicates and takeover boundaries. |
| Hub Discord link and self-service | Native signed-in account/session; reviewed account ID and explicit link confirmation. Bridge's optional policy checks the actual native user before confirmation. Recovery lookup does not authorize completion: same-browser/same-account Security verdict remains required. Scoped native reset/proof runtime evidence is recorded in current review; human Discord remains separate. |
| Hub profile and security email | Native caller owns profile, rename and link requests. Configuration and assigning a member address require current elevated administration and configuration proof. Only the newest unexpired, account-bound confirmation can change an address. Public confirmation requires same origin and the signed-out opt-in; otherwise the target session is required. Confirmation grants no password or factor authority. |
| Signed-out email reset | Separate default-off opt-in. Same-origin anonymous requests return a generic response, with IP, server, mailbox and account limits. Only a unique verified member mailbox can receive a five-minute link. Completion rechecks the account, lockout, configuration and token binding before claiming the effect. Administrator and Discord links still require a verified session. |
| Notifications private inbox/preferences/actions | `EndpointAdapter` hosts shared handlers at the owned prefix. Native `User`/management checks, current administrator/media/domain access, recipient ownership and live command revision/snapshot apply. Mutations enforce native same-origin/session policy; history/polling does not grant domain consent. |
| Notifications producer, live and asset routes | Public assets/service worker contain no private state. Producer routes authenticate scoped producer credentials, not request-body actor IDs. Live streaming uses a short-lived one-use bound ticket and current user/access checks; anonymous endpoint metadata is not an authentication bypass. Test scope misuse, expired/reused tickets and cross-account reads/actions. |
| Native Security management and signed ingress | Administrator/current-caller client, old-policy proof/confirmation where applicable, live target guards and no uncertain mutation retry. The webhook is token-free exact-byte HMAC with bounded replay/quarantine/receipt state. No broad native Security middleware exception. Full native transport/recovery tests stay late-stage. |
| Bridge administration and connection tests | `RequiresElevation` plus fresh native administrator checks, API-key denial and same-origin body filter. Transport configuration is operational with or without Hub: enrolling a native factor does not add a fresh-proof or typed-confirmation requirement. This does not bypass native authentication/elevation or protect other actions less strictly. Revisioned writes preserve explicit denials on legacy omission; denied/stale writes must not alter settings. Connection test is read-only and sends no Discord message. |
| Bridge announcement embed preview | Same elevated native administrator and origin checks as settings. Bounded JSON and an allowlist limit variables and attachment fields. Preview uses synthetic data, leaves the settings revision unchanged, and never contacts Discord. |
| Notifications library/defaults/studio administration | Native administrator/origin and management authorization, revisioned writes, bounded library selection and declarative text/image/font geometry. Examples never send; layouts cannot modify recipients/actions or inject executable markup/external URLs. |
| Bridge gateway commands and portable sends | `InteractionGate` checks configured guild, bot availability, durable interaction admission and duplicates before dispatch. Verified Hub identity precedes per-user action policy; Hub and SyncPlay independently retain native authority. Channel allowlist/disclosure and one-shot delivery receipts are separate checks. Trusted in-process delegates are not a sandbox for malicious plugins. |
| Queue ordinary users and admin adapters | Native live user, account authority, target visibility/verified Seerr ownership; own preferences/consent/Undo and separate live administrator routes. Current proposal revision/snapshot, activity, required viewers, approval and delay are rechecked. Notifications provider failure blocks new intake, not retained-request safety UI. |
| Queue presentation and removal execution | Native administrator and origin gates, bounded renderer and explicit presentation writes. Advance checks the reviewed revision and snapshot and re-evaluates eligibility. Remove now requires a confirmed ready Arr request, enabled effects, fresh access, provider preflight and a durable claim. Provider responses do not prove physical-file absence and uncertain effects are never resent. |
| Queue collection editor | Native administrator for bounded collection search and same-origin collection creation. Direct collection selection and legacy presets preserve the existing rule that only plugin-added memberships can be removed. |
| Automatic Deletion Requests | `NativeAccess.Require` checks live native administrator status/origin, not stale claims alone. Connection tests/import and dry-run/evidence paths are bounded; Arr reads stay GET-only. Rule submission uses current requester/authorizer plus Queue's own authority, never consent or an executor. |
| Private SyncPlay authenticated and owner API | Native authentication and exact user/device/session binding, current media/SyncPlay permissions, party admission and owner/admin checks. The public browser exposes only public parties and visible media. Viewer icons omit account identity if the queue is inaccessible or the account is hidden from the viewer. Private browsing and code-free administrator joining require server opt-in and live native administrator authority; neither bypasses blocks, admission, capacity, or media checks. The member view exposes owner actions and invitation details only to the owner. Adapter writes retain revision/receipt and administrator-exclusion rules. |
| Private SyncPlay guest and public player resources | Public pages/assets do not carry native credentials. HTTPS/same-origin redemption requires an explicit invitation; opaque scoped guest leases authorize only current party state/generated HLS/captions. Every delivery rechecks party/lease/media/permissions, including after asynchronous work. Guests cannot acquire native playback commands. |

## Runtime acceptance

Run final Linux root tests and new Linux packages, then use
`scripts/integration.mjs --permissions-check --wiring-check --v1-flows --library`
with those packages on a new disposable fixture. The permission matrix covers all
installed plugin admin entry points, anonymous/ordinary/API-key denial, demotion,
disable and personal-route restrictions. The Discord additions verify policy
persistence, unknown/legacy clients, stale/unauthorized updates and the native link
confirmation ceiling. Component/unit suites cover the detailed domain routes.

Passing these selected checks is not exhaustive fuzzing or a universal race guarantee.
Extend runtime cases for new routes; do not treat the inventory's guard candidates as
proof that a helper is called on every branch. Actual run results and failures belong
in current status, with final native Security checks deliberately later.

## References

- [Testing](testing.md) · [Discord integration](discord-suite-integration.md)
- [Safety and permissions](../main/safety-and-permissions.md)
- [Current validation](review-status.md) · [Release checklist](independent-plugin-releases.md#release-checklist)
## Push click item resolution

`GET /Notifications/api/v1/notifications/{id}/open` (and the legacy Hub prefix)
uses the existing native-session user boundary, recipient-owned row lookup, live
administrator/source/media checks and normal presentation projector. The row ID is
opaque routing metadata, not authority. Other-account or inaccessible rows return
404; no-store replies contain only the current recipient's audience. History strips
commands. Only an internally registered type can opt into the validated event link;
default behavior is inbox focus. The GET projects expiration, eligible blocked
rows and current declarative metadata without writing inbox/registration state,
marking read/dismissed, approving/consenting or executing a domain command. Normal
inbox maintenance remains separate. Producer-token registration remains forbidden; no
administrator navigation-policy control was added.

`POST /Notifications/api/v1/notifications/push/content` is intentionally anonymous
at the native middleware layer but requires timestamped device-subscription HMAC
proof for the exact inbox row. It cannot execute commands, open a native session
or return a destination. Global/IP ingress limits, a four-request work limit,
bounded request/response/image work and no-store replies apply. Current recipient,
account/admin/source/media access and preferences are rechecked, including after
artwork work. See the [proof/presentation contract](../main/notification-producer-api.md#push-system-presentation).
