# Jellyfin Manager: installation and upgrade

## Updating Jellyfin Manager

Stop Jellyfin and back up the complete installation together, including data,
configuration and keys. Start Jellyfin, update Manager through the existing
catalog and restart. Check Deletion requests and Diagnostics. Version 3.1
automatically releases redundant delivery copies before upgrading old queues.
Requests and automatic rules move to indexed SQLite storage. Keep the original
backup. Earlier versions cannot read these databases; do not downgrade binaries
or use a backup to repeat an uncertain action.

Account Hub keeps 15–90 days of audit history. Older settings above 90 days
are capped at 90. Export older history before upgrading if you need it.
Startup and daily maintenance remove expired entries. A 16 MiB budget for
event data and estimated row overhead can expire the oldest entries earlier.
SQLite reuses freed pages; the shared database and temporary journal can be
larger. Up to 1,024 additional event receipts retain IDs and hashes for duplicate
checks. Commands, approvals and delivery claims have independent lifetimes.

When final checks stop a removal before dispatch, the request closes without
sending a command. A new request requires fresh checks. **Removal incomplete**
means the provider confirmed some steps and the remaining steps were never
sent. Review monitoring and file records in the provider. A lost reply after
dispatch requires a read-only check; the queue never resends the command.

## Moving from separate plugins

Manager has a new plugin ID. Jellyfin cannot update five plugin identities
into one. For an existing server, replace the binaries during one maintenance
window. **Do not run Manager alongside the old plugins.**

## Fresh installation

1. In Jellyfin Web, sign in as an administrator and open **Dashboard → Plugins
   → Repositories → +**. Use **Jellyfin Manager** as the repository name.
2. Copy the **link address** for your Jellyfin Server into **Repository URL**:
   [Linux x64](https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-x64.json),
   [Linux ARM64](https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-linux-arm64.json)
   or [Windows x64](https://raw.githubusercontent.com/someRandomDude-a/jellyfin-plugins/catalog/manifest-win-x64.json).
   For Docker, match the container. Save one repository only. If you already
   have that URL, reuse it.
3. Open **Dashboard → Plugins → Catalog → Jellyfin Manager → Install**.
   Restart the server and refresh the browser. Verify **Jellyfin Manager**
   under **Plugins → My Plugins**.
4. Leave the repository enabled for compatible Manager updates. Back up
   before updating and restart to activate a new version.

If the catalog is empty, check that the server can retrieve the raw JSON,
that the chosen platform matches, and that the [release](https://github.com/someRandomDude-a/jellyfin-plugins/releases)
supports your [Jellyfin version](jellyfin.md). Do not install a different
platform's package to bypass a missing version.

## First steps

Open **Dashboard → Jellyfin Manager**. Pick a task or use a shortcut.
Guest access, Discord, security email and media removal require explicit setup.

| First task | Open |
| --- | --- |
| Set the public HTTPS URL, username policy and security email | [Accounts](account-management.md) → Settings |
| Choose access templates and issue signup links | Accounts → Access templates or Invitations |
| Test the inbox, configure push, library alerts and routes | [Notifications](notifications.md) |
| Choose Public or Private, set guest limits and preview the guest player | [Watch parties](../../plugins/private-syncplay/README.md) |
| Review requests, set permissions, preview automatic rules or test providers | [Deletion requests](../../plugins/deletion-queue/README.md) |
| Connect a bot and approve channels | [Discord](../../plugins/discord-bridge/README.md) |
| Check health, scheduled tasks or errors | Diagnostics → Section |

Members use **My account** and **My invitations** in the user menu, the
notification bell, **Watch parties** and eligible media actions in Jellyfin Web.
Check access with a normal member account after setup.

## Replace an existing installation

Use the matching release ZIP while Jellyfin is stopped. A catalog update
cannot merge separate installations.

1. Record active modules, permissions, scheduled tasks, pending work and
   unresolved effects. Stop Jellyfin. Back up the entire stopped configuration,
   data and plugin directories together, including keys and installation IDs.
2. Move only the **binary directories** of Account Hub, Notifications, Discord
   Bridge, Private SyncPlay and Deletion Requests outside the plugin discovery
   directory. Include any retired Automatic Deletion Requests binaries.
   Keep `plugins/configurations`, all plugin data, keys and identity files
   in place. Keep Jellyfin Security if installed.
3. From [GitHub Releases](https://github.com/someRandomDude-a/jellyfin-plugins/releases),
   choose the published Manager ZIP matching your server architecture.
   Verify its SHA-256 against the matching `.sha256` file and extract it into
   its own new folder under `plugins`. **Check the module selection below
   before starting Jellyfin.** The modules open their
   existing storage locations and run their ordered upgrades. The original
   `Jellyfin.Plugin.PrivateSyncPlay.xml` remains the watch-party configuration.
4. Verify one active Manager, account permissions, existing requests, approvals,
   notification preferences and job schedules. Check provider mappings before
   enabling new work. A loaded plugin does not prove a provider is connected.

If a storage check fails, stop Jellyfin and preserve the failed files. Follow
[storage recovery](plugin-storage-recovery.md). Do not reset a key or delete
a journal to get past startup. An older backup cannot tell you whether a
message, password change or deletion was already dispatched.

An old removal request may require recreation when its exact target cannot be
verified. Review the new scope and obtain fresh consent and applicable approval.
Keep previous decisions and uncertain attempts for reconciliation.

### Select modules

On first startup Manager looks for existing module data. When it finds some,
it starts only the matching modules. With no recognizable data, it treats the
server as a fresh install and starts all five. Old data can outlive a disabled
plugin. **If you ran a subset, disabled a plugin or have missing data**, set
the selection explicitly before the first start. Restore missing stores and
keys before enabling a module.

Create `plugins/configurations/JellyfinManager/modules.json` while stopped.
For example, to use Accounts and Notifications only:

```json
{"Version":1,"Accounts":true,"Notifications":true,"Requests":false,"Parties":false,"Discord":false}
```

Keep all five switches. `Requests` includes automatic rules; `Parties` controls
watch parties. Manager saves its initial selection here and reuses it on
restart. To change it, stop Jellyfin, back up the file, edit the switches and
restart. A missing file inside an existing Manager configuration folder,
invalid settings or an unsupported version keeps all sections off. Restore
the correct file rather than deleting the folder.
