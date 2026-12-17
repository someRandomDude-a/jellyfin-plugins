# Jellyfin Manager: installation and upgrade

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

## Replace a full v1.3.1 installation

This is a manual replacement, not a catalog update. If you use only some
of the five plugins, wait for partial-installation support: Manager starts
all five modules. See [upgrade coverage](../dev/review-status.md).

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
   its own new folder under `plugins`. Start Jellyfin. The modules open their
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
