# Plugin and feature dependencies

This document describes which components each plugin and feature needs. An arrow
means **the feature at the tail consumes the component at the head**; it does not
mean that installing a plugin automatically installs its dependencies. All five
plugins run on Jellyfin and can be installed independently. Feature dependencies,
configuration, authorization and runtime readiness still apply.

## Dependency graph

```mermaid
flowchart LR
    J[Jellyfin]
    N[Notifications]
    B[Discord Bridge]
    H[Account Hub]
    Q[Deletion Requests]
    P[Private SyncPlay]
    S[Jellyfin Security]
    D[Discord service and bot]
    R[Seerr]
    ARR[Sonarr / Radarr]
    E[Jellyfin Enhanced]
    W[Web Push service and browser]

    N & B & H & Q & P -->|host| J
    N -.->|Discord delivery| B
    N -.->|verified personal Discord links| H
    N -.->|browser Push| W
    B -.->|Discord transport| D
    B -.->|account commands and identity| H
    B -.->|party commands| P
    H -.->|Discord delivery and commands| B
    H -.->|factor status and recovery| S
    H -.->|Seerr lifecycle| R
    Q -->|new intake| N
    Q -.->|requester details| R
    Q -.->|shared Seerr requester reads| H
    Q -.->|media mapping and rule metadata| ARR
    Q -.->|central audit| H
    Q -.->|full queue and connection import| E
    P -.->|shared notices| N
    P -.->|central audit| H
```

Solid arrows identify the host or a requirement for a named workflow; they are not
blanket installation requirements. Dashed arrows identify feature-specific or
optional integrations. The apparent cycles represent different features consuming
one another, not a startup-order requirement. Queue intake and automatic submissions
also have transitive dependencies shown in the tables below.

**Readiness is not installation:** a discovered plugin, service or bot must also be
configured and healthy for the relevant feature. Missing dependencies do not grant
authority or substitute another plugin for the owner. All features continue to use
current native Jellyfin identity, permissions and applicable safety checks.

## Per-plugin and per-feature dependencies

### Notifications

Standalone Notifications owns the shared inbox, preferences, delivery worker, Web
bell and native library observer. It does not require Account Hub.

| Feature | Dependencies beyond Jellyfin and Notifications | If unavailable |
|---|---|---|
| Inbox, preferences, registered producers and library-addition notices | None. Producers must register and supply their own events and access checks; library capture is opt-in. | Other plugins can be absent; only their own events and integrations are unavailable. |
| Requested library-interest classification | Verified requester evidence from the relevant source; current native media access. | Missing requester evidence is not guessed. Other interest categories remain independent. |
| Web Push | Enabled Push, a supported browser/device with permission, HTTPS or browser-supported localhost, and a reachable supported Push service. | Inbox remains available; device delivery is unavailable. |
| Discord channel delivery and library announcements | Discord Bridge, a configured/connected bot, approved routes or channels and applicable disclosure/opt-in settings. | Inbox and other delivery routes remain independent. |
| Personal Discord DMs | Discord Bridge and bot, Account Hub's verified identity link, a configured route, recipient preference and current access. | No guessed identity or personal Discord delivery; inbox remains available. |
| Central Hub audit forwarding | Account Hub's audit provider when configured. | Does not make Hub the owner of the inbox or its worker. |

### Discord Bridge

Bridge owns the Discord bot and allowlisted transport. Its configuration does not
require another suite plugin; sending requires a configured Discord application,
bot, guild, connectivity and appropriate Discord permissions.

| Feature | Dependencies beyond Jellyfin and Bridge | If unavailable |
|---|---|---|
| Generic Discord transport | Discord service and configured bot/guild; approved channel or recipient as applicable. | Bridge settings remain available; transport cannot deliver. |
| Registered notification routes | Notifications and its configured routes; Discord bot and applicable channel/recipient permissions. | Generic bot transport remains independent. |
| Library announcements | Notifications' enabled library capture, configured approved libraries/channels and disclosure; Discord bot. | Bridge does not replace Notifications' library observer. Hub is not required. |
| Account linking, status, recovery and invitation commands | Account Hub and its identity/account providers, configured Discord bot and applicable native account, link and delegation policy. Link/recovery pages need Hub's configured public HTTPS URL; completing recovery also requires native Security as described under Account Hub. | Account-dependent commands are unavailable; generic transport remains independent. |
| Watch-party command | Account Hub's verified enabled native-user link, Private SyncPlay, a real active native playback device, configured bot and a public HTTPS Jellyfin URL. The URL may be Bridge's override or Hub's configured URL. | Party commands are unavailable; the bot and native web invitations remain independent. |
| Central audit forwarding | Account Hub's audit provider. | Bridge configuration and transport do not require Hub audit. |

### Account Hub

Hub owns managed accounts, invitations, verified identity links and central audit.
It does not require Discord Bridge or Notifications for core account administration.

| Feature | Dependencies beyond Jellyfin and Account Hub | If unavailable |
|---|---|---|
| Account directory, managed access, invitations and Hub audit | None; native accounts, sessions and permissions remain authoritative. | Other suite plugins can be absent. |
| Shared inbox and notification delivery | Standalone Notifications; additional delivery providers depend on the selected route. | Hub does not create a replacement inbox or worker. |
| Discord delivery and account commands | Discord Bridge and configured Discord bot; a verified Hub identity link where a linked account is required. | Native account administration remains available. |
| Native factor status and supported Security integrations | Compatible Jellyfin Security and its current session/factor verdicts. | Dependent controls are unavailable; core authorization remains enforced. |
| Password-recovery completion | Compatible native Security and the **target account's exact same-browser native session**, verified and unblocked by Security, including its approved bypasses. | Recovery cannot be completed using a token, administrator/API key or signed-out session instead. |
| Seerr account lifecycle | Configured and available Seerr connection. | Seerr-dependent operations are unavailable; core account administration remains independent. |

### Deletion Requests

Queue owns removal requests, consent, administrator approval, activity/delay checks,
claims and destructive dispatch. Hub, Discord Bridge and Jellyfin Enhanced are not
blanket dependencies.

| Feature | Dependencies beyond Jellyfin and Deletion Requests | If unavailable |
|---|---|---|
| Policy, evidence and existing consent, Undo and history | None of Notifications, Hub, Bridge or Enhanced is required simply to access these Queue functions. | Existing requests remain subject to their own current authorization and safety gates. |
| New removal intake and previews | Ready standalone Notifications owner with `registered-types`, `scoped-access` and `commands` capabilities. | New intake is blocked; existing consent, Undo and history remain accessible. |
| Automatic media removal | Configured, validated Radarr for movies or Sonarr for whole series/seasons; exact native scope and files, explicit destructive opt-in and all applicable current authority, evidence and claim checks. Runtime enablement is pending acceptance. | Removal cannot proceed. Neither Seerr nor direct filesystem deletion is a fallback. |
| Automatic-origin requests | Current enabled rule, authorized native automation administrator, matching library scope and the metadata required by that rule. New submissions also require Notifications. | The rule cannot submit or authorize progression without verified evidence. |
| Seerr requester details | A saved Queue connection or the effective Seerr connection from Account Hub, plus verified Jellyfin server, media and requester mappings. | Missing or unverified requester evidence stays unknown. |
| Full Requests-page integration and full-page shortcut | Jellyfin Enhanced with its relevant Requests page enabled. | Native Queue functionality remains independent; the full-page integration is unavailable. |
| Enhanced connection import | An enabled, unambiguous Enhanced connection for the relevant service. | Import is unavailable; direct Queue configuration remains possible. |
| Central audit / shared notification delivery | Account Hub for central audit; Notifications for shared notices; Discord Bridge and configured Discord transport additionally for Discord delivery. | Audit and notification delivery have separate readiness paths. |

Rules are part of Deletion Requests. Arr metadata reads are GET-only, and
missing evidence cannot authorize a match. Native JSON imports start disabled.

Configure Seerr once in **Account Hub → Settings → Seerr connection** to share
requester details with Deletion Requests when it has no separate saved connection.
**Deletion Requests → Connections → Seerr** shows and tests the effective connection.
Account Hub keeps the API key and applies its HTTP/private-network settings. Changing
the connection in Hub applies to the next lookup. An existing or newly saved Queue
connection takes precedence. Pending-request declines and historical Seerr
reconciliation require the separate Queue connection; the shared connection is
read-only and never supplies a public link.

### Private SyncPlay

Private SyncPlay owns party/session admission, invitations and scoped guest access.
Core parties do not require Account Hub, Notifications or Discord Bridge.

| Feature | Dependencies beyond Jellyfin and Private SyncPlay | If unavailable |
|---|---|---|
| Native parties and signed-in web invitations | Current native session, party and media authorization. | Optional suite integrations do not grant membership or library access. |
| Guest viewing | HTTPS, an eligible guest-enabled invitation, current owner media/conversion permissions, supported local media and Jellyfin's compatible FFmpeg/conversion capabilities. | Guest viewing is unavailable; signed-in party use remains separate. |
| Shared notification delivery | Notifications; Discord delivery additionally requires Bridge and its configured transport and applicable links/routes. | Core parties remain independent. |
| Central audit | Account Hub's audit provider. | Core parties remain independent; Hub does not authorize party membership or guest playback. |
| Discord watch-party command | Discord Bridge, configured Discord bot, Account Hub's verified identity link and the requirements listed under Bridge. | Native web party invitations remain independent. |

## Related dependency boundaries

- `AccountHub.Api`, `DiscordBridge.Api`, `Jellyfin.Security.Api` and the native
  SyncPlay SDK provide portable integration boundaries; using a client library is
  not equivalent to installing or having a ready implementation plugin.
- Notifications alone observes Jellyfin library additions. Bridge owns its separate
  audience-free Discord transport outbox; Hub is not a second observer.
- Standalone Notifications owns the active inbox, bell and worker. Hub's legacy
  routes are compatibility adapters, not a second owner.
- Jellyfin does not automatically install optional providers. Use matching host ABI
  and architecture packages, and coordinate Notifications with consumers for the
  initial extraction upgrade. Legacy User Manager must not be installed alongside Hub.

For installation and upgrade procedures see the [plugin overview](../../README.md#installation-and-upgrades)
and [Notifications upgrade instructions](../../plugins/notifications/README.md#upgrade-and-migration).
For wiring and verified limits see the [integration boundaries](../dev/service-integration-audit.md) and
[review status](../dev/review-status.md).
