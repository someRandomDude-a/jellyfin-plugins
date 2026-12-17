# Jellyfin Manager

![Jellyfin Manager version][manager-version] ![Jellyfin server ABI][manager-abi]

Manage accounts, send invitations, host watch parties and review media removal
requests from one Jellyfin dashboard. Members get personal settings, a shared
notification inbox and actions directly on media pages.

[Install](#installation-and-upgrades) · [Features](#features) ·
[External integrations](#external-integrations) ·
[GitHub releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases) ·
[Documentation](docs/README.md)

## Installation and upgrades

### Repository manifests

Copy **one** URL for the machine running Jellyfin Server, not the device
you watch on. For Docker, use the container's OS and CPU architecture.

| Server platform | Repository URL |
|---|---|
| Linux x64 (AMD64) | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-x64.json> |
| Linux ARM64 (AArch64) | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-arm64.json> |
| Windows x64 | <https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-win-x64.json> |

### Install Jellyfin Manager

Already running plugins from this repository? Read the
[upgrade guide](docs/main/manager-upgrade.md) before installing.

1. Sign in as an administrator. Go to **Dashboard → Plugins → Repositories**
   and select **+**.
2. Name the repository **Jellyfin Manager**, paste the matching URL above
   into **Repository URL**, and save. Keep it enabled for updates.
3. Open **Dashboard → Plugins → Catalog → Jellyfin Manager → Install**.
4. Restart Jellyfin Server, refresh Jellyfin Web and check **Plugins → My Plugins**.
   Open **Dashboard → Jellyfin Manager** to configure the plugin.

Missing from the catalog? Check the [published releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases),
the server platform and the [compatible Jellyfin version](docs/main/jellyfin.md).
Use the raw JSON URL above, not a GitHub page or ZIP link.

## Features

| Dashboard section | What you can do |
|---|---|
| [Accounts](docs/main/account-management.md) | Manage people, groups, access templates, invitation profiles, approvals, verified account links and audit history. Optionally allow sign-in name changes and verified security email. |
| [Notifications](docs/main/notifications.md) | Customize notification layouts, library alerts, delivery routes and retention. Members choose inbox categories, browser push and Discord preferences. |
| [Watch parties](plugins/private-syncplay/README.md) | Create public or private parties, share codes or links, set viewer limits, manage permissions and customize the guest player. |
| [Deletion requests](plugins/deletion-queue/README.md) | Review movies, seasons or whole series. Track consent, separate administrator approval, playback checks, delays, Undo and history. Preview [automatic rules](plugins/automatic-deletion-requests/README.md), collections and artwork. |
| [Discord](plugins/discord-bridge/README.md) | Configure a bot, approved channels, library announcements and commands for linked accounts and watch parties. |
| [Diagnostics](docs/main/manager-upgrade.md#first-steps) | Select a section to check its health, scheduled tasks and error history. |

**For members:** Open the user menu for **My account** or **My invitations**,
the bell for messages and preferences, or **Watch parties** in the toolbar.
Eligible media pages offer removal requests. Availability depends on your
permissions and the server's settings.

**For administrators:** Start with **Accounts → Settings** to save your
public HTTPS address for shared links. See [first steps](docs/main/manager-upgrade.md#first-steps)
for the other sections.

## External integrations

All integrations are optional and configured by an administrator. Missing or
unhealthy services disable only their own features; core plugin functions remain
available and current Jellyfin permissions are always enforced.

| Integration | Used by | Adds |
|---|---|---|
| [Jellyfin Security](https://github.com/ZL154/JellyfinSecurity) | Accounts | Native factor status and supported same-browser account recovery. |
| [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced) | Deletion Requests | Full Requests-page integration and connection import. |
| [Seerr](https://github.com/seerr-team/seerr) | Accounts, Deletion requests | Account lifecycle management and verified requester details. |
| [Radarr](https://github.com/Radarr/Radarr) | Deletion Requests | Movie removal after explicit administrator opt-in. |
| [Sonarr](https://github.com/Sonarr/Sonarr) | Deletion Requests | Whole-series and season removal after explicit administrator opt-in. |
| [Discord](https://discord.com/developers/applications) | Discord | Announcements, notification delivery and account or party commands. |
| Web Push | Notifications | Browser push on supported browsers and devices. |
| Signed webhooks | Notifications | Send selected events to configured endpoints. |
| SMTP | Accounts | Verify addresses, send security notices, 2FA setup links and password reset links. Requires administrator setup. |

Password resets require a [verified native session](docs/main/security-recovery-integration.md)
for the same account in the same browser. An email link alone is insufficient.

Removal requests require consent and, where configured, administrator approval.
Destructive removal stays disabled until an administrator opts in, validates the
provider connection and path mappings, and all current safety checks pass. See
[media providers](docs/main/media-providers.md) and
[safety and permissions](docs/main/safety-and-permissions.md).

[manager-version]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.JellyfinManager.version&label=Manager&cacheSeconds=300
[manager-abi]: https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/releases.json&query=$.JellyfinManager.targetAbi&label=Jellyfin&cacheSeconds=300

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
