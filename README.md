# Jellyfin plugins — 1.0

Five current plugins for account management, notifications,
Discord integration, consent-driven media removal and private watch parties.

> **1.0 release candidate.** The badges show the versions available to install.

## Published releases

See [GitHub releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases)
for changes and downloads.

| Plugin | Version | Jellyfin ABI |
|---|---|---|
| [Account Hub](plugins/account-hub/README.md) | ![Account Hub version][hub-version] | ![Account Hub ABI][hub-abi] |
| [Notifications](plugins/notifications/README.md) | ![Notifications version][notifications-version] | ![Notifications ABI][notifications-abi] |
| [Discord Bridge](plugins/discord-bridge/README.md) | ![Discord Bridge version][discord-version] | ![Discord Bridge ABI][discord-abi] |
| [Deletion Requests](plugins/deletion-queue/README.md) | ![Deletion Requests version][queue-version] | ![Deletion Requests ABI][queue-abi] |
| [Private SyncPlay](plugins/private-syncplay/README.md) | ![Private SyncPlay version][syncplay-version] | ![Private SyncPlay ABI][syncplay-abi] |

[hub-version]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.AccountHub.version&label=&cacheSeconds=300
[hub-abi]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.AccountHub.targetAbi&label=&cacheSeconds=300
[notifications-version]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.Notifications.version&label=&cacheSeconds=300
[notifications-abi]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.Notifications.targetAbi&label=&cacheSeconds=300
[discord-version]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.DiscordBridge.version&label=&cacheSeconds=300
[discord-abi]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.DiscordBridge.targetAbi&label=&cacheSeconds=300
[queue-version]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.DeletionQueue.version&label=&cacheSeconds=300
[queue-abi]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.DeletionQueue.targetAbi&label=&cacheSeconds=300
[syncplay-version]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.PrivateSyncPlay.version&label=&cacheSeconds=300
[syncplay-abi]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.PrivateSyncPlay.targetAbi&label=&cacheSeconds=300

## Dependencies

Use packages matching your **Jellyfin server version and architecture**.

| Plugin | Required for its main features | Optional integrations |
|---|---|---|
| **Account Hub** | Notifications for the shared notification center; compatible native Jellyfin Security for supported factor/recovery workflows | Discord Bridge for Discord delivery and self-service; Seerr for account lifecycle integration |
| **Notifications** | Jellyfin; no other suite plugin is needed for the standalone inbox | Discord Bridge for Discord delivery; Account Hub for verified personal-DM identity links and central audit |
| **Discord Bridge** | A Discord application/bot for Discord features | Account Hub for verified identity/recovery commands; Hub + Private SyncPlay for watch-party creation commands |
| **Deletion Requests** | Notifications for new removal requests | Radarr/Sonarr connections for native media mapping and automatic-rule metadata; Seerr for requester details; Account Hub audit, Discord delivery and Enhanced views |
| **Private SyncPlay** | Jellyfin; core parties do not require another suite plugin | Notifications for shared notices; Account Hub for identity/audit; Discord Bridge for Discord commands and delivery |

Install only the plugins you need. Missing optional integrations disable their
dependent features, not unrelated functions. **Do not install the legacy User
Manager alongside Account Hub.** Invitations remain integrated in Account Hub.
Each plugin owns its connection settings; a shared registry is not required.

## Installation and upgrades

### Install from the Jellyfin catalog (recommended)

You do **not** need to build from source or install development tools. You need
administrator access to Jellyfin and a server compatible with the package's target
ABI. Check the table above and your architecture's catalog; do not force packages
onto an incompatible server.

1. Back up Jellyfin's configuration and plugin data.
2. Check your **server's** architecture, not your browser/client device. On Linux,
   `uname -m` reports `x86_64` for x64 or `aarch64` for ARM64. With Docker, check the
   Jellyfin container's architecture. Windows packages are x64 only; these feeds
   do not provide ARM32 or macOS packages.
3. Sign in as an administrator. Open **Dashboard → Plugins → Repositories**, add
   a repository named **Jellyfin plugins**, paste the appropriate URL and save:

   | Server platform | Repository URL |
   |---|---|
   | Linux x64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-x64.json> |
   | Linux ARM64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-arm64.json> |
   | Windows x64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-win-x64.json> |

4. Open **Dashboard → Plugins → Catalog**. Install your chosen plugins at
   a compatible published version, together with its required dependencies above.
   You only need the packages for the features you use:
   - **Shared inbox:** Notifications alone.
   - **Private parties:** Private SyncPlay alone; Hub/Bridge are optional integrations.
   - **Account management:** Account Hub; add Notifications for its notification
     center and compatible upstream Jellyfin Security for factor/recovery workflows.
    - **Removal requests and automatic rules:** Notifications + Deletion Requests.
   - **Discord:** Discord Bridge plus your own Discord bot. Add the integrations
     listed above for account commands, library announcements or watch parties.
5. **Restart Jellyfin** after installing the selected plugins and dependencies.
   Confirm their installed versions under **Dashboard → Plugins → My Plugins**.
6. Open each plugin's settings under **Dashboard → Plugins**. Use the
   [setup guides](docs/main/README.md) to configure the features you need.

The three URLs above are updateable feeds; keep the catalog URL rather than a version-specific release manifest
to receive future updates. Jellyfin does not automatically choose architecture
from one universal feed. If a URL returns 404 or a version is missing, check the
URL, architecture and server compatibility; do not bypass compatibility checks.
Published catalogs preserve earlier versions and reference immutable release ZIPs.

### Upgrade an existing installation

1. Back up configuration and plugin data, including the original keys. Verify
   Jellyfin and architecture compatibility.
2. Update interacting suite plugins together through the matching combined
   catalog. If you used standalone **Automatic Deletion Requests**, retire
   its old plugin binaries before the first 1.0 restart. Keep its data and keys:
   Deletion Requests takes over the saved rules and metadata connections.
3. Restart Jellyfin. The plugins migrate published data in order. Check the
   installed versions and each plugin's Diagnostics tab after the restart.

An older media removal request may need to be cancelled and recreated if its
exact target cannot be verified. This requires fresh consent and any applicable
approval. Existing Keep decisions and uncertain removal attempts still apply.
See [Notifications migration](plugins/notifications/README.md#upgrade-and-migration)
for a Hub-owned inbox and [storage recovery](docs/main/plugin-storage-recovery.md)
if a migration cannot complete.

## What the plugins offer

### Account Hub

- Account onboarding and invitations, user/group administration and policy management.
- Verified account links, supported native Security integration and session-bound recovery.
- Seerr account lifecycle integration through its HTTP API and a central audit provider.
- Opt-in future library-addition notifications through Notifications.

Hub is an **account workspace**, not the suite's universal administration screen.
Configure Discord transport, Deletion Queue and Private SyncPlay in their own settings.
Native Security remains a separate upstream integration, not a replacement authentication system.

### Notifications

- A shared notification bell/inbox with read, dismiss, History and Blocked views.
- Personal app/category switches and delivery modes: **Silent (inbox only)**, **Low priority (inbox only)**, **Standard push**, and **High-priority push**.
- Separate **Watchlisted** and **Favorited** filters for future accessible library additions.
- Browser Push enrollment and optional Discord delivery, with server routing controlled by administrators.
- Mobile swipes and desktop dragging reveal notification actions. Removal consent
  uses the explicit **Allow** and **Keep** controls.

Watchlisted and Favorited are separate filters. Changing notifications does not
change either list or your viewing history.

### Discord Bridge

- One bot/transport with encrypted Discord credentials and scoped library announcements.
- Optional verified account linking, self-service/recovery commands and targeted watch-party invitations.
- `/invite` signup uses/expiry with administrator limits, and `/watchparty [user]` native links with approved-channel or DM delivery.

Discord Activities and embedded video are removed. Shared library announcements
require Notifications, explicit library/channel selection and disclosure consent.
Basic Bridge transport works independently of Hub.

### Deletion Requests

- Reviewable removal requests with recipient consent, administrator approval where required,
  safety delays, Undo and preserved history.
- Fresh access, playback, policy and target checks before advancement or deletion.
- Optional collections and reversible portrait/landscape artwork overlays with native editors.
- Integrated [automatic rules](plugins/automatic-deletion-requests/README.md), with
  library scope, read-only tests and submission through the same request workflow.

Rules cannot grant consent, approve requests or remove files. Radarr owns movie
removal; Sonarr owns season and series removal. Seerr supplies requester details
and read-only reconciliation. Automatic dispatch requires explicit administrator
opt-in for a reviewed Radarr or Sonarr release.

### Private SyncPlay

- Private watch parties and invitations for native Jellyfin accounts.
- Isolated anonymous guest playback with owner-controlled permissions.
- Optional shared notifications, central identity/audit and Discord invitations.
- A separately versioned developer SDK and consumer example.

Core parties work without Hub or Bridge. Human multiplayer hosting and
the complete owner plugin/skin combination still have acceptance limits.

## Development and release policy

Use the SDK declared in `global.json`, current stable Node.js and PowerShell **7+**;
Docker is required for disposable installed/browser/external fixtures.

```powershell
npm ci --ignore-scripts --prefix plugins/private-syncplay
pwsh -File scripts/test.ps1
# Or test one plugin and its shared contracts:
pwsh -File scripts/test.ps1 -Plugin notifications
```

Normal test/package entry points discover current stable Jellyfin/Security and
generate matching SDK/ABI/database settings. CI shares a concrete target/toolchain
snapshot across jobs and fails if evidence is missing or incompatible.

Dependency maintenance discovers updates hourly, groups them into a tested PR and
can dispatch a patch release after protected acceptance. Every release path
requires latest-only freshness checks; suite releases also require full
root/browser/matrix/external acceptance. Publication rechecks upstream freshness.
**A local freshness pass does not certify upgrades or hosted workflows.** See
[current evidence](docs/dev/review-status.md) for actual acceptance and gaps. Existing branch
rules and `plugin-release` approvals remain mandatory. Ordinary pushes do not publish releases.

## References

### Installation, configuration and feature guides

- [Documentation index](docs/README.md)
- [External API and plugin compatibility](docs/main/README.md#setup-and-integration-contracts)
- [Dependency and feature matrix](docs/main/dependencies.md)
- [Notifications installation, upgrades and migration](plugins/notifications/README.md)
- [Notifications: categories, library additions, privacy and browser Push](docs/main/notifications.md)
- [Account management](docs/main/account-management.md) · [Security and recovery](docs/main/security-recovery-integration.md)
- [Discord integration](docs/dev/discord-suite-integration.md)
- [Automatic Deletion Requests](plugins/automatic-deletion-requests/README.md)

### Verification, development and releases

- [Current validation and limits](docs/dev/review-status.md)
- [Safety and permissions](docs/main/safety-and-permissions.md) · [Notification producer API](docs/main/notification-producer-api.md)
- [Testing commands](docs/dev/testing.md) · [Manual UI checklist](docs/dev/ui-checklist.md)
- [Independent and suite releases](docs/dev/independent-plugin-releases.md) · [Dependency maintenance and latest-only gates](docs/dev/dependency-maintenance.md)
- [Release checklist](docs/dev/independent-plugin-releases.md#release-checklist)
- [Owner compatibility profile](test-profiles/owner-server.json) — an observed profile, not blanket certification

### Upstream projects and credits

- [Jellyfin](https://github.com/jellyfin/jellyfin)
- [Jellyfin Security](https://github.com/ZL154/JellyfinSecurity)
- [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced)
- [Seerr](https://github.com/seerr-team/seerr) · [Sonarr](https://github.com/Sonarr/Sonarr) · [Radarr](https://github.com/Radarr/Radarr)
- [Maintainerr](https://github.com/Maintainerr/Maintainerr) inspired the automatic-rule
  and collection/overlay work (copyright © 2026 Maintainerr, MIT). This implementation
  targets Jellyfin and Seerr rather than complete Maintainerr parity.
- [Repository license](LICENSE)
