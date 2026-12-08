# Jellyfin plugins

Five plugins for a Jellyfin 12.4 server: account administration and invitations,
a shared notification inbox, Discord integration, media removal requests with
automatic rules, and private watch parties. Install only what you need from one
repository manifest per server platform.

[Install](#installation-and-upgrades) · [Plugins](#plugins) ·
[External integrations](#external-integrations) ·
[GitHub releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases) ·
[Documentation](docs/README.md)

## Installation and upgrades

### Install from Jellyfin

1. Sign in as a Jellyfin administrator.
2. Open **Dashboard → Plugins → Repositories** and add a repository named
   **Jellyfin plugins** using the manifest URL for your **server's** platform.

   | Server platform | Repository manifest |
   |---|---|
   | Linux x64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-x64.json> |
   | Linux ARM64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-arm64.json> |
   | Windows x64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-win-x64.json> |

3. Open **Dashboard → Plugins → Catalog**, pick the plugins you want and install
   them. Creating removal requests requires Notifications; the other plugins work
   on their own. See [dependencies](docs/main/dependencies.md) for feature-specific
   requirements.
4. Restart Jellyfin when prompted, then confirm the installed versions under
   **Dashboard → Plugins → My Plugins** and open each plugin's settings.

Each URL is a repository manifest (`manifest-<platform>.json`) that lists every
plugin and published version for that platform, so keep it in Jellyfin to receive
updates. Use the same platform for plugins that work together. In Docker, match
the Jellyfin container's architecture rather than the host's; on Windows, use the
Windows manifest.

Without a repository URL, the [GitHub releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases)
page provides per-platform ZIPs for every version. Install a ZIP the same way as
any other Jellyfin plugin.

### Upgrade an existing installation

1. Back up the Jellyfin configuration, plugin data and original keys, and check
   that the new packages match your Jellyfin version and server platform.
2. Update plugins that work together from the same platform manifest. If you
   install Account Hub, retire the legacy User Manager plugin.
3. Restart Jellyfin. Published plugin data migrates automatically; check each
   plugin's installed version and **Diagnostics** tab afterward.

> [!IMPORTANT]
> **Deletion Requests 1.0** replaces the standalone **Automatic Deletion Requests**
> plugin. Remove its binaries before the first restart and **keep its data and
> keys**: saved rules and metadata connections migrate automatically. Automatic
> rules now live in Deletion Requests.

An old removal request may need to be recreated if its exact target can no longer
be verified; a replacement needs fresh consent and any applicable approval.
Existing Keep decisions and records of uncertain removal attempts are preserved.
See [inbox migration](plugins/notifications/README.md#upgrade-and-migration) and
[storage recovery](docs/main/plugin-storage-recovery.md) for upgrade help.

## Plugins

The badges below show the latest published version and target Jellyfin ABI for
each plugin.

| Plugin | Version | Jellyfin ABI |
|---|---|---|
| [Account Hub](plugins/account-hub/README.md) | ![Account Hub version][hub-version] | ![Account Hub ABI][hub-abi] |
| [Notifications](plugins/notifications/README.md) | ![Notifications version][notifications-version] | ![Notifications ABI][notifications-abi] |
| [Discord Bridge](plugins/discord-bridge/README.md) | ![Discord Bridge version][discord-version] | ![Discord Bridge ABI][discord-abi] |
| [Deletion Requests](plugins/deletion-queue/README.md) | ![Deletion Requests version][queue-version] | ![Deletion Requests ABI][queue-abi] |
| [Private SyncPlay](plugins/private-syncplay/README.md) | ![Private SyncPlay version][syncplay-version] | ![Private SyncPlay ABI][syncplay-abi] |

### Account Hub

Manage native Jellyfin accounts with groups, access templates, invitations and a
central audit trail. Invitations can carry access profiles and approval steps,
and verified identity links connect accounts to Discord and supported recovery
flows. Core account administration works on its own; **Jellyfin Security** adds
factor status and supported recovery, **Seerr** adds account lifecycle features,
and **Discord Bridge** adds account commands. Do not install the legacy User
Manager alongside Hub.

### Notifications

Give members a shared inbox with per-user preferences, optional library-addition
notices, browser push and Discord delivery. Notifications owns the inbox and the
active delivery worker and does not require Account Hub. Discord channel delivery
needs Discord Bridge; personal Discord DMs additionally need Hub's verified
identity links.

### Discord Bridge

Connect one Discord bot for approved announcements, notification delivery and,
together with other plugins, account and watch-party commands. Basic transport
needs only a configured Discord application and bot. Account commands need Account
Hub; watch-party commands also need Private SyncPlay, a signed-in linked account
and a public HTTPS Jellyfin URL.

### Deletion Requests

Request, review and track media removal with consent, administrator approval,
activity and delay checks, Undo and history. Automatic rules evaluate on a
schedule or on request and submit through the same workflow. New requests need
Notifications. Actual file removal is optional and disabled until an administrator
opts in and saves validated **Radarr** (movies) or **Sonarr** (series and seasons)
connections; **Seerr** can supply requester details, and **Jellyfin Enhanced** can
host its Requests page.

### Private SyncPlay

Host private watch parties with native Jellyfin playback, share codes or links,
scoped guest access over HTTPS, and controls for members, permissions and existing
links. Parties do not require other suite plugins. **Notifications** adds shared
notices, **Account Hub** adds central audit, and **Discord Bridge** adds watch-party
commands.

## External integrations

All integrations are optional and configured by an administrator. Missing or
unhealthy services disable only their own features; core plugin functions remain
available and current Jellyfin permissions are always enforced.

| Integration | Used by | Adds |
|---|---|---|
| [Jellyfin Security](https://github.com/ZL154/JellyfinSecurity) | Account Hub | Native factor status and supported same-browser account recovery. |
| [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced) | Deletion Requests | Full Requests-page integration and connection import. |
| [Seerr](https://github.com/seerr-team/seerr) | Account Hub, Deletion Requests | Account lifecycle management and verified requester details. |
| [Radarr](https://github.com/Radarr/Radarr) | Deletion Requests | Movie removal after explicit administrator opt-in. |
| [Sonarr](https://github.com/Sonarr/Sonarr) | Deletion Requests | Whole-series and season removal after explicit administrator opt-in. |
| [Discord](https://discord.com/developers/applications) | Discord Bridge, with Notifications, Account Hub or Private SyncPlay | Announcements, notification delivery and account or party commands. |
| Web Push | Notifications | Browser push on supported browsers and devices. |

Common setups:

- **Inbox and alerts only** — Notifications.
- **Removal requests and automatic rules** — Notifications and Deletion Requests;
  add Radarr or Sonarr to allow removal, Seerr for requester details, and Jellyfin
  Enhanced for the Requests page.
- **Accounts and Discord** — Account Hub, optionally with Jellyfin Security for
  factors and recovery, Seerr for account lifecycle, and Discord Bridge for
  commands and delivery.
- **Watch parties** — Private SyncPlay, optionally with Notifications for notices
  and Discord Bridge for party commands.

Removal requests require consent and, where configured, administrator approval.
Destructive removal stays disabled until an administrator opts in, validates the
provider connection and path mappings, and all current safety checks pass. See
[media providers](docs/main/media-providers.md) and
[safety and permissions](docs/main/safety-and-permissions.md).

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

## Documentation and development

- [Setup guides](docs/main/README.md) · [Dependencies](docs/main/dependencies.md) ·
  [Safety and permissions](docs/main/safety-and-permissions.md)
- [Development](docs/dev/README.md) · [Run tests](docs/dev/testing.md) ·
  [Current validation and limits](docs/dev/review-status.md)
- [Release process](docs/dev/independent-plugin-releases.md) ·
  [Repository license](LICENSE)

Built for [Jellyfin](https://github.com/jellyfin/jellyfin). [Maintainerr](https://github.com/Maintainerr/Maintainerr)
(copyright © 2026 Maintainerr, MIT) inspired the automatic rules, collections
and artwork overlays.
