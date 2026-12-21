# Deletion Requests

Review media removal requests and author automatic rules in one Jellyfin plugin.

## Setup

[Install Jellyfin Manager](../../README.md#installation-and-upgrades) and open
**Dashboard → Jellyfin Manager → Deletion requests**. Notifications is included and
must be ready for new requests; existing consent, Undo and history remain
available when it is unavailable. See the [upgrade guide](../../docs/main/manager-upgrade.md)
for published upgrades.

1. Open **Connections** and save only the providers you use. Test each saved
   connection before configuring removal. Add path mappings if Jellyfin and the
   provider use different folders for the same files.
2. Open **Rules → Manual & permissions** to choose who can make a request and what happens next.
3. Select a rule in **Rules → Automatic** to choose Jellyfin libraries and test
   matches. Configure delays and checks under **Removal request settings**.
4. Use **Requests** to review requests and their status, and **Diagnostics** to
   troubleshoot failures.

| Page | Purpose |
|---|---|
| **Requests** | Active requests, consent, required administrator approval and history |
| **Rules** | Choose libraries, test automatic matches, set manual permissions and configure request workflows |
| **Connections** | Configure Radarr, Sonarr and optional Seerr |
| **Artwork** | Edit artwork presets and sync or restore presentation |
| **Diagnostics** | Review coverage, task status and failures |

Filter **Requests** by status and source. A request can have both manual and
automatic sources. Open **Review request** for safety evidence, deadlines
and scope. **Check and advance** rechecks eligibility immediately. Required
consent, approval and delays still apply. **Remove now** permanently removes
verified files through the configured provider after a fresh safety check.
It requires an eligible ready request and enabled removal. If the outcome
is uncertain, review the request and provider before any further action.

**Test** reads selected media evidence. **Run now** evaluates a saved rule and
can submit a request. Native JSON imports start disabled. See
[Automatic rules](../automatic-deletion-requests/README.md).

### Authoring and AI help

Open **AI guide** beside the exchange you want to use for a copyable format and
synthetic example.

| Exchange | What it moves |
|---|---|
| **Rules → Import / export rules** | Matching rules and library selections. [Restore the request workflow separately](../automatic-deletion-requests/README.md#move-rules-between-installations). |
| **Workflow blocks → Import / export workflow blocks** | The current rule's graph or selected blocks. Import adds blocks to a disabled draft; it does not copy rule permissions or save the draft. |
| **Artwork → Import / export presets** | Preset designs for review. Check references on the destination before using them. |

In **Connections**, use the Radarr or Sonarr example to draft path
mappings. Enter real paths, internal URLs, API keys, and removal permissions in
Jellyfin. The connection exchange does not export saved connection details or
accept credentials or removal settings.

The test legend distinguishes active Boolean signals, available values,
inactive paths, and unavailable evidence. **Clear trace** returns to editing.
The full report remains available to inspect or download while the trace is
shown.

## Removal and safety

Radarr handles movies; Sonarr handles seasons and whole series. Save the
connection in **Connections**, add path mappings if Jellyfin and the provider use
different folders for the same files, and turn on removal for the provider you
want to use. Removal is off by default, including on migrated connections.
Seerr can identify requesters and reconcile historical claims.
If you remove a separate Seerr connection, requester details can fall back to
Account Hub. Historical Seerr attempts may need the original connection for
read-only reconciliation.

**Manual rules** match explicit accounts first, then Administrator or
Non-administrator, then the default. Each matching rule owns its workflow.
Its blocks decide whether to require consent,
separate administrator approval, inactivity or a delay. In either path the
scheduled task always rechecks native permissions, exact files, live playback,
the provider contract and opt-in before dispatch. An uncertain attempt is never
resent. Existing requests without exact file evidence keep their history and
can be withdrawn and recreated by their owner where applicable.

The task runs daily at 03:00 by default. Change that schedule in Jellyfin's
**Scheduled Tasks**. A rule’s delay sets the earliest possible removal time.
Playback can invalidate an inactivity match and withdraw artwork or collection
membership applied by that rule. A new match can reapply those changes.
Switching **Automatic removal** off stops new removal effects across both
providers. An effect already sent can finish. Switching it back on allows fresh safety
checks; it does not resend an uncertain effect.

- [Jellyfin and optional plugins](../../docs/main/jellyfin.md)
- [Radarr, Sonarr and Seerr contracts](../../docs/main/media-providers.md)
- [Safety and permissions](../../docs/main/safety-and-permissions.md)
- [Storage backup and recovery](../../docs/main/plugin-storage-recovery.md)
- [Maintenance decisions](../../docs/dev/deletion-requests-maintenance.md)
- [Tests](../../docs/dev/testing.md) · [Integration contract](../../docs/main/deletion-queue-hub-adapter.md)
