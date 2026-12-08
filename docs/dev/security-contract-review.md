# Jellyfin Security compatibility reviews

## Security 2.8.1 (2026-12-06)

- Reviewed `v2.8.1` at `cecd27fadeea6d9c7a39414509a8c99f54563e97`.
  Source fingerprint: `94220ee4a75173efbe320f877f152c3f7673d2f73f8e31e044101f5192e3d2a6`.
  Official Jellyfin 12 ZIP SHA-256:
  `8b79ce835fe45db7c43c93e7bdf7d1d383dd55de4ad09be44a49ac82e0da539c`.
- `MyStatus` still reads the authenticated caller's data and returns the
  existing factor counts. Its sign-in-policy fields are informational for
  Account Hub; a password sign-in exemption does not supply fresh proof.
- `StepUp/Verify` still requires a current proof, rate-limits the caller, persists
  consumption and returns `verified: true` on success. Upstream now binds its
  subsequent grant to the caller's native access token. The suite already
  forwards that token and still requires proof for each protected command.
- The exact-token `ChallengeStore` verification/block checks are unchanged.
  Quick Connect and password-sign-in policy changes leave the recovery verdict
  under Security's control. Its blocked-session JSON marker remains
  `twoFactorRequired`; its Web sign-in redirects to the native Security portal.
- The suite's allowed administrator read, revocation, logout and notification
  routes retain their native authorization and consumed response shapes.
  OIDC, password reset and native self-service policy changes introduce no new
  suite forwarding or recovery behavior.

The reviewed source fingerprint authorizes this contract for matching builds.
See [review status](review-status.md) for installed evidence.

## Security 2.7.0 (2026-11-11)

Reviewed 2026-11-11 to unblock fresh Deletion Queue validation. This is a review
of consumed integration contracts, not certification of every upstream feature.

## Immutable source

- Previous reviewed release: `ZL154/JellyfinSecurity` `v2.6.5`, commit
  `548c19d5e2e091f78d45784a416ad83e825a6152`, source fingerprint
  `6cabd80b88d56ae4a911483b2b02192b7bb5e77fc21e35cf95457aaeb06db714`.
- Current stable release: `v2.7.0`, commit
  `1bc2be50cb5ee47b1b124c952caf01f0ca6953ff`, source fingerprint
  `01de8e83a514b25964866240440584d2a53ceed9cf584e9c739afd15a1f6b586`.
- Official Jellyfin 12 ZIP SHA-256:
  `5fc1a722bd94bf8e603b11caaeaa4b5bf1cd04e273f368d8731f01540df4b3ce`.
  Bootstrap must independently verify it and read its assembly version.
- Jellyfin stable remains `v12.4`, commit
  `83d0d0e7f76e23e2e085c8ff67d28b772d35967d`; native fingerprint unchanged.

Compared the immutable release trees and controller/service changes. Local
downloaded review evidence is under `artifacts/security-contract-review-20261111/`.

## Consumed boundaries

- `MyStatus` remains authenticated, selects the caller via native identity, reads
  the store without the Users-list zero-on-error fallback, and preserves existing
  factor/count fields. Added passkey/password-challenge policy fields are additive.
  The client continues to count an enrolled passkey as a fresh-proof factor even
  when its owner opts out of a password-login challenge; it must not confuse
  password challenge policy with proof availability.
- `StepUp/Verify` retains authenticated caller selection, bounded per-user attempt
  limiting, immediate proof validation, recovery/TOTP replay persistence and the
  `verified: true` response. `StepUpService` is unchanged. Missing proof cannot be
  replaced with an upstream session's remembered step-up marker.
- `ChallengeStore` and its `IsTokenVerified(string)` / `IsTokenBlocked(string)`
  methods are unchanged. Recovery still requires the target's exact same-browser
  native session and both checks; no API-key, administrator or signed-out fallback.
- Existing administrator device, summary, logout and notification-test routes
  retain their authorization and payload contracts. New sign-in/provider fields
  do not grant the suite native administrator authority.
- New proxy, password-suffix and app-code sign-in paths are upstream-owned opt-ins.
  Proxy sign-in checks raw-peer trust, origin, account role and access restrictions;
  suffix/app-code processing binds verification to the native account/request.
  New successful-token marks and Quick Connect fixes remain Security-owned session
  verdicts, not suite-invented proof. Passkey preference defaults preserve existing
  protection; reducing it requires proof. Suite fresh-command proof remains separate.
- Email/Telegram destination changes now require upstream self-service step-up;
  these are not exposed as generic forwarded commands by this integration.

Result: approve the current source fingerprint for the existing integration,
without loosening any runtime checks or approving future changed fingerprints.
No persisted suite-format migration is needed. Source review is not installed
factor, physical-device, proxy-provider or live-delivery acceptance. Test and
disposable-server outcomes belong in `docs/dev/review-status.md`.
