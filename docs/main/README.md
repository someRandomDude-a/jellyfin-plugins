# Setup and integration contracts

Start with the [repository manifests and installation steps](../../README.md#installation-and-upgrades).
For an existing installation,
read the [replacement guide](manager-upgrade.md) before installing anything.
The [feature overview](../../README.md#features) maps each section to its guide.

| Install or configure | Guide |
|---|---|
| Choose optional services | [Dependency matrix](dependencies.md) |
| Manage access templates, users and invitations | [Account Hub](account-management.md) |
| Use native factors and recovery | [Security and recovery](security-recovery-integration.md) |
| Set up the inbox, library alerts and browser push | [Notifications](notifications.md) |
| Connect a Discord bot | [Discord Bridge](../../plugins/discord-bridge/README.md) |
| Request media removal or set up automatic rules | [Deletion Requests](../../plugins/deletion-queue/README.md) · [Automatic rules](../../plugins/automatic-deletion-requests/README.md) |
| Host private watch parties | [Private SyncPlay](../../plugins/private-syncplay/README.md) |
| Back up and restore plugin data | [Storage recovery](plugin-storage-recovery.md) |

**Maintain an integration:** [Jellyfin and optional plugins](jellyfin.md) ·
[Radarr, Sonarr and Seerr](media-providers.md) ·
[Discord, webhooks and browser push](delivery.md) ·
[Notification producer API](notification-producer-api.md) ·
[Security host contract](security-host-contract.md) ·
[Deletion Requests adapter](deletion-queue-hub-adapter.md) ·
[Private SyncPlay adapter](private-syncplay-hub-adapter.md)

See [safety and permissions](safety-and-permissions.md) for authority and operating limits.
