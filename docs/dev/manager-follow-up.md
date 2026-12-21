# Manager follow-up checklist

Work in order. Check off a category after focused verification. Record installed
and live acceptance separately. Numbers refer to the original issue list.
Use isolated synthetic fixtures on local Docker Desktop only. Remote access
requires fresh explicit approval, including read-only browser and API checks.

## Interface refresh — review order

1. Shared navigation, focus, controls, tables and Diagnostics source selection.
2. Accounts: people, access, invitations, templates and recovery settings.
3. Notifications: delivery defaults, library scope and layout editing.
4. Watch Parties: defaults, guest limits and individual access.
5. Deletion Requests: review, rules, workflow canvas and save controls.
6. Discord settings: connection, permissions and announcement previews.
7. Member screens: profile, sign-in, invitations, recovery, inbox, preferences,
   party creation and joining, request history and consent.
8. Discord interactions: command discovery, private replies and invitation cards.
9. Installed review: desktop and narrow windows, keyboard, themes, errors and
   settings persistence. Use synthetic Discord payloads only.

## Original issues

1. **Watch parties and playback**
   - [x] One header entry in place of native SyncPlay; no bottom player entry (3, 4).
   - [x] Remove deletion controls from playback (5). Verified player entry and return to the library in Chromium.
   - [x] Reconcile player controls on create, invite, join and leave through the shared party service (17).
     Verified native invite sockets, rejoin, and two Chromium sessions. Live
     Discord and physical devices remain unverified.
     A clean Jellyfin 12.4 Docker Desktop fixture reproduced the empty native
     playlist and ignored seek during playback. Keep synchronization in SyncPlay.
2. **Manager navigation and shared controls**
   - [x] Open settings directly, remove quick actions, consolidate Diagnostics (6).
   - [x] Shared icon navigation with accessible labels and theme-aware selected state (13).
     Chromium exercised all six links and five diagnostic sources. Review
     module-specific actions with each remaining category.
3. **Accounts and email**
   - [x] SMTP AUTH (RFC 4954), stacked credentials and clear transport choices (7).
   - [x] Separate default-off signed-out completion for verified member mailboxes (7).
   - [x] Sign-in email recovery form, generic responses, bounded queue and
     rate limits per client, address, account and server (7).
     Synthetic SMTP dialogues and recovery tests passed. Installed native Security
     and real mailbox delivery remain separate checks.
4. **Notifications**
   - [x] Compact server availability switches and personal preferences (8).
   - [x] Searchable type tables and a switch for every library and event type.
     Chromium verified saving and reopening movie-only, selected-library and
     all-library settings. Clearing the last library blocks saving.
   - [x] Separate consent and approval, collapse addressed notices (2).
5. **Deletion requests**
   - [x] Trace handler and activity checks; display blockers, evidence and deadlines (14).
   - [x] Compact request navigation and all-requesters title switch (5, 11).
   - [x] Responsive request rows, source filters and separate status and queue refresh controls.
   - [x] Mixed movie, season and series targets with scope-safe evaluation (9).
   - [x] Shared canvas for conditions, actions and request workflow, with compatible blocks (15).
   - [x] Match review, exclusions, next dates and confirmed, authorized stage transitions (10).
   - [x] Stacked portrait and landscape artwork editors (12).
     Chromium verified source filtering, manual/automatic navigation, linked
     workflow blocks and zoom. Rule matches are paged by saved rule; workflow
     progress is shown on requests. Dates require observed evidence. Rule and
     workflow saves remain separate. Synthetic removal tests cover stale review,
     revoked access, disabled effects, completion and replay. No live Arr effects.
6. **Discord**
   - [x] Shared switch styling and explicit library announcement selections.
   - [x] Compact notification switches and bot settings (1).
   - [x] Per-command access, options, defaults and enforced limits (18).
   - [x] Reconcile guild commands and add interactive invites, media details and scoped joins (16).
     Synthetic checks cover command selection, limits, permission inheritance,
     HTTPS buttons and DM mention restrictions. Actual Discord registration,
     client rendering and delivery require separate live approval.
7. **Integrated verification**
   - [x] Upgrade from published v3.1.0; test installed workflows, permissions and restart.
   - [x] Disposable review server and [manual checklist](ui-checklist.md); distinguish external-provider and device evidence.
     Native Security 2.8.1 passed the verified-session reset, enrollment and
     proof checks on a separate disposable installation. The review server
     has synthetic media and no external delivery credentials or native Security.
     End-to-end signed-out email delivery and completion remain unverified.
