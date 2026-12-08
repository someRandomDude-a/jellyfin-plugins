# Jellyfin plugins

Add account invitations, a shared inbox, Discord integration, media removal
requests, and private watch parties to your Jellyfin server. Install the plugins
you need from a single repository URL for your platform.

[Install or upgrade](#installation-and-upgrades) · [Plugin guides](#plugins) ·
[GitHub releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases) ·
[Documentation](docs/README.md)

## Installation and upgrades

### Install from Jellyfin

1. Sign in as a Jellyfin administrator and open **Dashboard → Plugins → Repositories**.
2. Add a repository named **Jellyfin plugins** using the URL for your **server's**
   platform. If you use Docker, match the Jellyfin container's architecture.

   | Server platform | Repository URL |
   |---|---|
   | Linux x64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-x64.json> |
   | Linux ARM64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-arm64.json> |
   | Windows x64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-win-x64.json> |

3. Open **Dashboard → Plugins → Catalog**. Choose a release compatible with your
   Jellyfin server. See the [dependency matrix](docs/main/dependencies.md) for
   the features you want to use. Creating a removal request requires
   Notifications; the standalone inbox and core watch parties each work on
   their own.
4. Restart Jellyfin, confirm the versions under **Dashboard → Plugins → My Plugins**,
   then follow the [setup guide](docs/main/README.md) for each plugin.

Keep the repository URL in Jellyfin to receive future updates. The
[GitHub releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases)
page has release notes and ZIP downloads.

### Upgrade an existing installation

> [!IMPORTANT]
> When upgrading to **Deletion Requests 1.0**, retire the standalone
> **Automatic Deletion Requests** plugin binaries before the first restart.
> **Keep its data and keys.** Deletion Requests migrates the saved rules and
> metadata connections.

1. Back up your Jellyfin configuration, plugin data, and original keys. Check
   that the new packages match your Jellyfin version and server platform.
2. Update plugins that work together from the same platform catalog. If you
   install Account Hub, retire the legacy User Manager plugin.
3. Restart Jellyfin. Published plugin data migrates automatically. Check each
   plugin's installed version and **Diagnostics** tab afterward.

An old removal request may need to be recreated if its exact target can no
longer be verified. A replacement requires fresh consent and any applicable
approval. Existing Keep decisions and records of uncertain removal attempts are
preserved. See [inbox migration](plugins/notifications/README.md#upgrade-and-migration)
and [storage recovery](docs/main/plugin-storage-recovery.md) for upgrade help.

## Plugins

The badges show the latest published version and target Jellyfin ABI for each
plugin. Check your platform catalog for earlier compatible releases.

| Plugin | What it does | Version | Jellyfin ABI |
|---|---|---|---|
| [Account Hub](plugins/account-hub/README.md) | Manage users, groups, access templates, and invitations. Connect compatible Jellyfin Security for recovery or Seerr for account lifecycle management. | ![Account Hub version][hub-version] | ![Account Hub ABI][hub-abi] |
| [Notifications](plugins/notifications/README.md) | Give members a shared inbox, personal preferences, library alerts, and optional browser push or Discord delivery. | ![Notifications version][notifications-version] | ![Notifications ABI][notifications-abi] |
| [Discord Bridge](plugins/discord-bridge/README.md) | Connect your Discord bot for approved announcements and, with the relevant plugins, account commands and watch-party invitations. | ![Discord Bridge version][discord-version] | ![Discord Bridge ABI][discord-abi] |
| [Deletion Requests](plugins/deletion-queue/README.md) | Request media removal with consent, approval where required, and Undo. [Automatic rules](plugins/automatic-deletion-requests/README.md) can submit requests through the same workflow. | ![Deletion Requests version][queue-version] | ![Deletion Requests ABI][queue-abi] |
| [Private SyncPlay](plugins/private-syncplay/README.md) | Host private watch parties, invite Jellyfin members, and control guest access. | ![Private SyncPlay version][syncplay-version] | ![Private SyncPlay ABI][syncplay-abi] |

Automatic rules submit requests. File removal requires an administrator to opt
in and configure the supported [Radarr or Sonarr integration](docs/main/media-providers.md).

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

Built for [Jellyfin](https://github.com/jellyfin/jellyfin) with optional integrations
for [Jellyfin Security](https://github.com/ZL154/JellyfinSecurity),
[Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced),
[Seerr](https://github.com/seerr-team/seerr), [Sonarr](https://github.com/Sonarr/Sonarr),
and [Radarr](https://github.com/Radarr/Radarr).
[Maintainerr](https://github.com/Maintainerr/Maintainerr) (copyright © 2026
Maintainerr, MIT) inspired the automatic rules, collections, and artwork overlays.
