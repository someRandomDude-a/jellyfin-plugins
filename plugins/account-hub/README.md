# Account Hub

## Dependencies and installation

Install Account Hub through the [combined platform catalog](../../README.md#installation-and-upgrades),
restart Jellyfin and open **Dashboard → Plugins → Account Hub** with a native
administrator session. Use a package matching the server ABI and architecture.
**Do not install legacy User Manager alongside Hub.** Back up existing plugin data
and original keys before upgrading.

- Core account administration does not require a Discord bot.
- Standalone **Notifications** owns the shared inbox, preferences and delivery worker.
- **Discord Bridge** supplies optional Discord delivery and account commands.
- Compatible native **Jellyfin Security** supplies supported factor/session verdicts.
- **Seerr** lifecycle features require a configured external Seerr connection.

## First steps

1. Open **People** to see Jellyfin users and edit their access.
2. Use **Access templates** to reuse a set of permissions. A user's own
   overrides take precedence over the template.
3. In **Invitation settings**, choose the default profile, who may invite, and
   when approval is required. Use **Invitations** to review pending requests.
   After approval, only the requester can open the signup link from Notifications.
4. For Seerr, open **Settings → Seerr connection**, save and test the connection,
   then use **Import Jellyfin account links from Seerr** to review existing links.

See [account setup and permissions](../../docs/main/account-management.md) for detailed
steps, including how to configure the public URL for links.

## Security and recovery limits

Access templates do not copy administrator status, credentials, factors or removal
consent. Discord roles never grant native administrator rights. Sensitive operations
retain their current-session, confirmation and audited authorization requirements.

Recovery requires the same browser's current native session for the link's account,
verified and unblocked by native Security, including its approved bypasses. There
is no fresh-code prompt, token-only or signed-out fallback. Password recovery
revokes native sessions without deleting factors or trusted-device records.

## Storage and upgrades

Hub stores `AccountHub/account-hub.db` and its sibling `keys/` directory under
Jellyfin's plugin configuration directory. Protect both and take consistent stopped
backups. Protected integration secrets do not make the whole SQLite database,
audit journal or backups encrypted. Missing/corrupt storage fails closed: never
delete databases or regenerate keys as a repair shortcut.

The Seerr **1 → 2** migration runs automatically and retains uncertain attempts
and verified identity snapshots. Live discovery must prove an existing connection
identity before rebinding it. See the
[1.0 upgrade inventory](../../docs/dev/migration-consolidation-review.md).

When upgrading embedded notifications, update Notifications and its consumers
together and follow its migration guide. Hub's retained compatibility routes must
not create a second inbox, bell or worker.

## Development and verification

From the repository root, use the declared .NET SDK, current stable Node.js and
PowerShell 7+. Install the shared frontend harness, then run:

```powershell
npm ci --ignore-scripts --prefix plugins/private-syncplay
pwsh -File scripts/test.ps1 -Plugin account-hub
```

Normal entry points resolve current stable upstream targets automatically. CI/release
freshness failures cannot be bypassed by using historical IDE settings. Passing
unit tests does not certify human recovery, physical devices or production services.

Plugin GUID: `bc9c3d3e-6da3-4ee5-91cd-c429d58ad901` (stable). Published package
versions and ABI come from the selected immutable release, not this README.

## References

- [Account configuration and permissions](../../docs/main/account-management.md)
- [Security/recovery contract](../../docs/main/security-recovery-integration.md)
- [Library notifications](../../docs/main/notifications.md#future-library-additions) · [Discord integration](../../docs/dev/discord-suite-integration.md)
- [Notifications upgrade guide](../notifications/README.md)
- [Storage recovery](../../docs/main/plugin-storage-recovery.md) · [Producer contracts](contracts/v1/README.md)
- [Testing](../../docs/dev/testing.md) · [Release policy](../../docs/dev/independent-plugin-releases.md)
- [Current evidence and blockers](../../docs/dev/review-status.md)
