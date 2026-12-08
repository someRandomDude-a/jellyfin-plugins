# Jellyfin and optional plugins

The suite builds against the **latest stable Jellyfin** (currently **12.4.0**,
ABI **12.4.0.0**). Use the catalog package that matches your host and architecture.
A Jellyfin update requires matching build references and an installed check.
There is no independent runtime version list for ordinary host services.

| Surface | Why it is used | Update here |
|---|---|---|
| Native identity, policy and user events | Verify current users, roles and changes before acting. Account Hub's disabled-first provisioning uses a separately reviewed, matching host database adapter. | [Queue identity](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/TargetResolver.cs) · [Provisioning adapter](../../plugins/account-hub/src/AccountHub/InviteNativeProvisioner.cs) |
| Library, media sources, playback, sessions, tasks and collections | Match exact media, observe activity, schedule work and manage reversible presentation. | [Arr target mapping](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/ArrTargetResolver.cs) · [Activity collector](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/ActivityWorker.cs) · [Scheduled work](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/RemovalMaintenanceTask.cs) |
| Native SyncPlay, sessions and media | Admit current users and issue isolated media access for invited guests. | [Party manager](../../plugins/private-syncplay/src/Jellyfin.Plugin.PrivateSyncPlay/PrivateSyncPlayManager.cs) · [Guest media](../../plugins/private-syncplay/src/Jellyfin.Plugin.PrivateSyncPlay/GuestMedia.cs) |
| Jellyfin web pages and navigation | Add native removal controls and the inbox. Unsupported markup can disable the enhancement; the plugin APIs and own pages remain separate. | [Removal web integration](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/integrated.js) · [Notifications web injection](../../plugins/notifications/src/Jellyfin.Plugin.Notifications/WebInjection.cs) |
| Jellyfin Security | Uses native `TwoFactorAuth` routes for factor status, fresh proof, device/session actions and verified same-browser recovery. The current reviewed release is **2.8.1**, assembly **2.8.1.1**. Missing or incompatible Security disables its dependent operations. | [Compatibility gate](../../shared/Jellyfin.Security.Api/Compatibility.cs) · [Source review](../dev/security-contract-review.md) · [Recovery](security-recovery-integration.md) |
| Jellyfin Enhanced | Optional Seerr discovery uses enabled public settings. Requests/Calendar use feature flags, the renderer and the on-demand loader added in **12.19.0.0**. The native Queue remains available if Enhanced cannot open Requests. | [Enhanced settings adapter](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/EnhancedConnection.cs) · [Requests/Calendar adapter](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/integrated.js) · [Source review](../dev/arr-contract-review.md#seerr-and-jellyfin-enhanced) |
| Suite plugin contracts | Optional integrations exchange versioned, scoped messages through host-registered services. A missing Notifications provider blocks new removal intake; existing consent, Undo and history remain available. | [Wire contract](../../shared/AccountHub.Api/Contract.cs) · [Dependency matrix](dependencies.md) |

[Target discovery](../../scripts/prepare-test-targets.mjs) binds tests and builds
to one host/SDK snapshot. [Reviewed source fingerprints](../../scripts/reviewed-contracts.mjs)
cover the sensitive native database and Security interfaces. Review changed
fingerprints before accepting the update; missing permission or factor evidence
cannot be replaced with a compatibility guess. Recheck only the affected plugin
surface in an owned fixture alongside the suite startup/wiring check.
