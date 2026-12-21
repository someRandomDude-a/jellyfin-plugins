# Manual UI checks

Visual acceptance belongs to the user on a per-build/change basis. This checklist
is not an additional automated release gate. Security/API/core workflow tests
remain mandatory; see [testing](testing.md) and [project rules](../../AGENTS.md).

## Required change handoff

After any visible or flow change, the change summary must identify affected pages
and user/admin roles, what changed, automated evidence and unverified boundaries.
Provide the relevant checks below rather than claiming every UI/theme was accepted.
Backend changes also need this handoff when they alter frontend behaviour.

## Suite settings and notices

- **Manager:** In light and dark themes, check that Manager opens Accounts,
  all six navigation links work and Diagnostics lists each module.
  Try Tab and arrow keys, a touch screen and reduced
  motion. Short choices should show their selected value without opening a
  menu. Check narrow screens with larger text and a long account name.
  In People, expand **Manage** with Enter and confirm the secondary actions
  belong to the selected row. Switch Diagnostics sources by keyboard and touch.
- **Discord:** Review the account, signup and watch party permission groups.
  Check defaults, inherited values, explicit overrides and discarded drafts.
  In an authorized test guild only, check private `/help` topics, `/link`
  account review, signup buttons, party join limits and relative expiration.
  Verify playback remains absent unless explicitly shared.
- **Watch parties:** Change Public / Private, save, then reopen. Check
  disallowed combinations, bulk overrides and guest limits. In the guest
  designer, switch Fit / Wide / Narrow without changing the saved layout.
  As a member, try creating a private party with GlassFin and Purple Stained
  Glass. Confirm the selected visibility before inviting another tester.
- **Deletion requests:** Switch Active / Closed / All and filter by source.
  Check the empty result, a long title and a populated queue at phone width.
  Verify that Refresh status and Refresh requests each update their own section.
  Check Manual & permissions, then Automatic. Review mixed targets, matches,
  exclusions, the shared canvas and the stacked artwork editors. Verify the
  exact scope and delay on a synthetic request. Check and advance must retain
  unmet safety checks. Never point a test at a real removal provider.
- **Playback:** As a member, check for a single Watch parties launcher, no
  removal actions during playback and consistent pause, seek, join and leave.
  As an administrator, check All requesters in the request menu title bar.
- **Discord:** Check command defaults and individual overrides. Discard a
  draft and verify channel and announcement switches. Keep the bot offline.
- **Sign-in:** With email recovery enabled on a synthetic mail fixture,
  try Reset password by email. Confirm the same response for unknown and
  verified addresses, rate limiting, expiry and single use.
- **Delivery:** Check Discord's bot status beside Test connection. In
  Discord and Notifications, check that toggles stay inside their tracks.
  Search notification types by plugin and name, clear the search and verify
  an unsaved layout remains intact. Check the delivery defaults beside each
  type and expand Preview & layout to edit its appearance. In Library events,
  switch movies, episodes and individual libraries, then save and reopen.
  Clearing every library must block saving until a library or All libraries
  is selected. Check that Discord announcements still require explicit libraries. In
  Notifications, switch between Discord and signed webhook drafts and verify
  unavailable destinations stay disabled. Check inbox controls at phone width.

- **Accounts → Settings:** Check light and dark themes. Expand security
  email, change TLS mode, enter a dummy password and switch sections. The
  password should clear. Try an incomplete configuration and check the
  message beside Save. Use only a disposable mail service for delivery.
- **User menu → My account:** Check the username, 2FA status and optional
  email at mobile width and with member skins. Change the sign-in name on a
  disposable account; check the same rejection for invalid and taken names.
  Check Escape, outside click and keyboard focus after closing.
- **Address confirmation:** With SMTP configured, try the signup field,
  People editor and personal form. Verify the previous inbox receives a
  notice only after confirmation. Test the signed-out switch and an expired
  link. Password changes must still require the verified native session.

- **Account changes:** With a disposable administrator, edit a watch party
  override or guest player layout. Switch accounts and return to the page.
  Check that a previous draft cannot be saved under the new login. In
  Discord Bridge and Notifications, enter dummy credentials and open
  Diagnostics. Check they are cleared and the settings explain why.
- **Toolbar:** Check Home and Account Hub with and without a profile picture.
  Watch parties should fit beside the native buttons, including with GlassFin
  and Purple Stained Glass. On a phone, check that the party name uses the
  available width. Switch accounts and check the bell shows only the new inbox.
- **People:** Toggle the dashboard sidebar. Check that each username, access
  template and action remains readable in both the cards and the wide table.
  A redeemed invitation should show **Fully used** in both views.
- **Notifications:** Expand one notification type. Edit its layout, collapse
  and reopen it, then check the draft survived. Explicitly reload saved types
  and check the saved layout returns.
- **Diagnostics:** In each plugin, open **Error history** and **Inspect** a
  record. Check the shared level and retention under **Recording settings**.
  Use only disposable diagnostic records.
- **Account Hub:** In Access templates, create a draft and choose **Import from user**.
  Search for a member. Each row should show one name and **Import**; a screen
  reader should identify the source. Check the changes before saving or discard
  the draft. In People and Seerr, verify that compact actions identify the right
  account, including long or similar names.
- **Diagnostics:** Select an error to reveal the clearing controls. Changing
  selection must clear the typed confirmation. Check an empty search and a
  failed search. Check that switching accounts clears the previous search ID.
- **Deletion Requests:** use the active count to return to
  active requests, then open automatic and manual rules under Rules.

- **Administrators:** In Jellyfin Light and Dark, try the switches in Account
  Hub → Invitation settings, Deletion Requests → Rules
  and Connections, Discord Bridge, Notifications, and Private SyncPlay settings
  and Player Designer. Check narrow layouts, label clicks, Tab and Space, saved
  values after reopening, and the disabled states for missing integrations.
  Check that multi-select and secret-removal confirmations remain distinct.
- **Members:** Try Deletion Requests → Preferences and the shared Notifications
  bell in the Jellyfin web skin you use. Check that a burst of important notices
  leaves the current toast in place while you use it, notices remain in the inbox,
  and normal library additions do not interrupt playback. Check Inbox and History
  navigation, keyboard dismissal, and warnings or errors beside affected actions.

## Deletion Requests authoring review

- **Administrators, Automatic rules:** Open **Import / export rules** and compare
  the AI-guide example to the exported JSON. In Light and Dark, check the import
  editor, export tools, and copy/download controls on desktop and at a narrow
  width. With the keyboard, open the guide and reach its example.
- **Administrators, Manual rules and Automatic rules:** Open a rule's
  **Workflow blocks**. Export a graph or selected blocks and import into a
  disabled draft. Check the guidance for an enabled draft, malformed JSON and
  an unavailable reference. Existing rules stay as saved until you confirm Save.
- **Administrators, Artwork and Connections:** Check that the same exchange
  layout still provides the relevant guide and draft actions for presets and
  paths. Check that exported examples contain no saved connection credentials.

## 1.1 review

- **Administrators, Deletion Requests:** Select automatic and manual rules
  from the Rules overview. Check that the overview
  stays below the tabs, retains its scroll position and highlights the selection
  while the page scrolls gently to the editor. Switch tabs and return to your
  draft. Open the JSON tools in both editors and check that the toolbar stays
  the same size. Repeat with a narrow window, keyboard navigation, Light and
  Dark, and the system reduced-motion setting.
- **Administrators, Deletion Requests → Rules:** Create an automatic rule and check
  that **Target** starts at **Individual seasons**. Connect a TV library and use
  **Test rule** on two seasons of the same series with different viewing history.
  Verify the displayed series and season, the separate values, and the empty
  results when a rule's target does not exist in its selected library. Check
  **Whole series** and **Movies** as separate targets and open a previously saved
  rule to verify its existing scope. Use light and dark themes.
- **Members and administrators, TV details and media menus:** Open **Request
  removal** on a series, season or episode. Turn on **Whole series** above the
  cards and check that they all highlight. Select a season and check that the
  switch turns off and only that card stays highlighted.
  Check real artwork and the fallback for a season without artwork. Use both
  the keyboard and touch. The confirmation message should identify the exact
  scope beside **Confirm**, and choosing another card should replace it. An
  active request should open for its own scope. Try an owned
  season, a season owned by someone else, and a whole series that exceeds your
  ownership. Check loading, permission errors, Close and Escape, and native light
  and dark themes plus any installed skin used for media menus.
- **Administrators, Account Hub → People and Access templates:** Preview access
  changes and confirm them once from the preview. If native Security requires
  verification, complete its prompt before any access changes take effect.
- **Hosts, Private SyncPlay → Members:** Check the compact confirmation
  for kicking a member or revoking a guest link. Cancel or press Escape before
  confirming and verify the participant stays connected.

Use the [current disposable server](http://127.0.0.1:61738/suite/web/index.html#/home)
(`jellyfin-suite-test-c1737e97`) and the synthetic accounts in the handoff.
The [numbered inventory](1.1-tasklist.md) records automated evidence and gaps.

- **Members:** Open **My invitations** from the user menu and create a profile
  request without a second confirmation. Close the dialog while the disposable
  administrator approves it. Reopen it and check that the copyable link appears
  automatically and expiry starts. Try **Copy link** over HTTP, then **Get new
  link**; the replacement should keep the same expiry. For another approval,
  click **View link** directly on the Notifications card before opening **My
   invitations**. Both views share the same one-time reveal. Check Escape,
   returned focus and link cleanup. Open **Revoke** on a disposable invitation;
   **Cancel** should take focus, and dismissing the dialog should leave the
   invitation unchanged. In Notifications, move an inbox notice to
   **History**, search by title, clear the query, and page to older dates. In
   **Notification settings → General**, set **Move viewed notices to History**
   to a shorter interval, reopen the settings and check the saved value. Check
   that a different account still uses its own setting.
  Check movie/episode grouping and the available read and undo actions.
- **Administrators, Deletion Requests:** Create a draft rule, handler and
  artwork preset. Use Back and Forward, edit one from a second tab, and check
  which changes can merge and which require review. Save with a missing artwork
  or collection target; the blocking block or input should take focus. In the
  artwork editor, try saving a layer with an incomplete variable such as
  `{title`. The editor should open the affected layout and focus the text.
  Check **Hold request**, the mixed-unit **Delay** fields, rule date comparisons, and
  the four metadata providers. In both canvases, drag or tap to place a block,
   reconnect a wire near its port, and try ordinary wheel scrolling, Ctrl+wheel
   zoom and one-finger panning from an empty part of the canvas. In long and
   narrow views, check that Save stays visible in the active editor and local
   entry-point and artwork saves are reachable. Open **Delete
  handler** on a draft: **Cancel** should take focus, and Cancel, Escape or a
  backdrop click should return focus to the opener and preserve the draft.
   The confirmation button names the action. In **Add automatic rule**,
   check Cancel, Escape and backdrop dismissal and confirm focus returns to
   **Add automatic rule**. In **Manage rule**, check that **Remove rule**
   asks before removing the rule and its connections from the draft. Check the
   `remaining_days` example in **Add variable**. Verify
   that collection entries and artwork update for a viewer with access,
   including restoring the original artwork. In **Connections**, **Account
   permissions** and the delivery settings, save a different value in another
   tab. While Seerr, account permissions or delivery settings are loading,
   check that editing waits for saved values. A stale save should load the
   latest values, keep your draft and wait for review. A stale Radarr, Sonarr
   or Seerr save should clear the unsaved API key.
- **Administrators, Hub, Discord and Notifications:** In **People**, check the
   link ticks and crosses, the accessible **Discord: Verified link** and
   **Seerr: Saved link** labels, **Edit access** beside **Create template**, and the
  protected administrator controls. In **Pending approvals**, check the quota
  badge, relative age, and compact **Deny** popup. Check the invitation details
  layout in Notifications. Open **Invitations** and expand its settings. At narrow widths, focus the
   invitation table and use the arrow keys to see later columns. While it
   has focus, create a profile invitation in a second session. Check that
   the new row appears without moving focus or resetting horizontal scroll. Open
   **Details** to find the creator ID; close it and check that focus returns
   to that invitation. Use **Next requests** and **Previous requests** to
   review the seeded pages.
  Edit the same invitation profile in two tabs. Check that the stale tab
  compares overlapping edits, keeps changes made to other profiles, and
  waits for an explicit Save after review.
   Check the underlined **My invitations** link in Account Hub and follow the
   shared-editor links from Discord Bridge in Light and Dark. Check approved
   announcement channel selection, preview the example movie and episode embed, and use **Use
  default** and **Undo**. Add two delivery routes with different filters and
  check their feedback and field labels. Use synthetic destinations only.
- **Layouts and appearance:** Check desktop and physical touch with native
   Light and Dark and, for member interactions, GlassFin if installed. Review
   loading and inline errors at narrow widths. Check that primary, neutral and
   destructive actions remain distinguishable, and that dialogs dismiss with
   Escape, Close or the backdrop and return focus when appropriate. The server
   settings pages follow Jellyfin's selected theme.
- **Private SyncPlay:** Open **Watch parties**, create a private party and join
   using its code from a second account that can see the synthetic playback
   movie in **DisposableMovies**. Start playback with Jellyfin's player and
   check both devices advance. End the party and verify both memberships clear.

## Installed suite 1.0 review

Open the [disposable GlassFin server](http://127.0.0.1:60437/suite/web/index.html#/home)
(`jellyfin-suite-test-da28fcdd`). Sign in as `suite-admin` or `suite-user` with
the fixture password from the review handoff. Use Jellyfin's display
settings to compare Light and Dark. Compare the branded setup with native
Jellyfin by temporarily clearing and then restoring Dashboard → Branding →
Custom CSS using the [two exact imports](review-status.md#installed-suite-and-storage-follow-up-2026-12-08).

- **Administrators:** Open Account Hub's Seerr settings and check loading and
  retry beside the connection controls. In Discord Bridge, use Tab and Enter
  on **Test connection** and its separate help, then close help with Escape.
  With the bot off, keep the result beside the control. Edit the announcement
  embed, use **Use default** and **Undo**, then check that the draft returns.
  In Private SyncPlay, open **User overrides** on a phone and check that
  loading and save feedback remain beside the controls. Open Deletion Requests'
  Automatic rules and Handlers and confirm the canvases and their controls
  stay usable. If Queue reports it is busy, wait briefly and retry manually.
- **Members:** Open **Watch parties** on desktop and phone. Check the private
  code field, the visible public-party list, and the **Visibility** selector
  under **Create party**. Create and leave a disposable party, and check how the
  member and permission sections wrap. **My invitations** should show the list
  without an extra tab for members, while administrators can switch to pending
  approvals. Check where focus returns after Close or Escape. Use a mouse and
  physical touch on **Sample inbox notice** and check the half-second History
  move, grey pending row, large centered Undo and reduced-motion behavior.
  Check the five-second Undo for mark read and permanent deletion with
  disposable notices.
- **Both roles:** Check the queue popout’s **Refresh requests** icon by keyboard
  and confirm that the selected tab stays open. Check the native media menu,
  Enhanced's four Calendar views with native filters and refresh, and switch
  between the native All tab and Deletion queue's Active and History. Review the
  [Enhanced steps](#enhanced-requests-and-calendar), including focus and the
  local queue close action. Use disposable media for request creation and cancellation.

## What to check

For the Notifications and Deletion Requests review:

- **Notifications bell, as a member or administrator:** open a group, then open
  a movie or episode card. Check artwork on the left, concise copy and time on
  the right, and the correct media page. In **Blocked**, try a media link and a
  notice with **Review notification settings**. Open Settings and go back to the
  same inbox tab and scroll position.
- **Inbox gestures:** use mouse and touch. Swipe right to mark an unread notice
  read, or left to move it to **History**. Check that the swipe label and icon
  keep their size as the highlight sweeps across, with a static highlight when
  reduced motion is enabled. Check the grey pending row and centered **Undo**
  button in Light and Dark. Moving to History waits half a second; marking read
  and permanent deletion wait five. A removed row should slide away (without
  motion when reduced motion is enabled), and the popout should shrink to fit
  short lists and empty states. After Undo, check that the row menu is back in
  place and that vertical scrolling does not stage an action. In
  **History** and **Blocked**, try both swipe directions on disposable notices.
  Verify that **Undo** cancels deletion and that a committed delete removes
  only the notice. Try the same actions from the row menu with a keyboard.
  Use **Allow** or **Keep** explicitly for consent.
- **Bell → Settings:** choose **Not now** on first visit and verify that the
  native permission prompt waits for **Allow web push** or the device switch.
  Without permission and enrollment, neither Push mode should be selectable as
  a new delivery choice. Only a fresh Important Push notice should show a
  website popup: top right in desktop Jellyfin and at the top on mobile.
- **Deletion Requests:** open the native media menu on an eligible disposable
  movie (**Future** in the review fixture) and on a collection (**Pending removal**).
  Where a disposable removal provider is configured,
  create a request and cancel it with **Undo removal request** in the native
  menu. Compare a member and administrator. Check that a provider or settings
  failure appears next to the affected administrator control and that member
  errors omit configuration details.
- **Frequently used settings:** in Light and Dark, check that feedback stays
  beside the action in Account Hub's Seerr connection, Discord Bridge's
  **Test connection**, and Private SyncPlay's **Save settings**.

For the Enhanced and Security integration review:

- **Enhanced → Calendar:** switch Day, Week, Month and Agenda. With a dated
  removal request, check its local date and **Earliest removal** label. On a
  narrow screen, use the chevron below the calendar to expand the filters.
  Toggle **Removal dates** alongside the other filters. Refresh the page after
  a change made in another browser. Open the event by touch or keyboard and
  check that Requests focuses the matching removal request.
- **Enhanced → Requests:** as a member, open **Deletion queue**, switch between
  **Active** and **History**, and return to Enhanced’s **All** tab. Use Enhanced's
  refresh while the queue is open and check that the selected view updates in place.
  As an administrator, also check **Needs approval**. The Jellyfin header
  queue still has separate open-in-Requests and close buttons; try Escape
  and check that focus returns to the shortcut.
- **Account Hub / Jellyfin Security:** use a disposable factor-enabled account
  to review the transition from native sign-in through Security verification
  back to Jellyfin or a pending link. Do not enroll a production account for
  fixture review.

For the suite polling and settings review:

- **Account Hub → Settings:** open the Seerr connection section and check that
  saved status and job history still load. Complete a disposable native
  account-link return from sign-in if an isolated link fixture is available.
- **Notifications:** if the settings controls fail to load, use **Retry loading
  settings**. As a member, check that the shared inbox and read state still
  update while leaving the Deletion Requests shortcut available.
- **Discord Bridge:** check the status beside **Enable bot**. With the
  disposable bot off, **Test connection** should report that it cannot verify
  the saved connection. No live bot is needed.
- **Private SyncPlay:** confirm **Save settings** starts disabled, becomes
  available after an edit and is disabled again once the save succeeds. When
  testing guest playback, check the waiting screen and the transition when
  the host starts a video.
- **Deletion Requests:** as a member, open the header shortcut after signing
  in, switch between **Active** and **History**, and dismiss it with Escape.
  In a build without standalone Notifications, also check the local bell.

For the suite-wide desktop and phone pass:

- **Account Hub → People:** On a phone, check that each account shows its
  access template and actions without sideways scrolling. Select a user to
  reveal bulk actions, then clear the selection. Open **More actions** and
  check that account changes still show the required review or verification.
  As a member, open **My invitations** from the Jellyfin profile menu and
  check that closing it returns focus to the profile button.
- **Deletion Requests:** From Overview, open **View active requests**. Check
  that the canvas and its controls stay together when switching between
  Automatic rules, Handlers, and Manual Requests. At phone width, check that
  path mapping fields give each path room and the review dialog keeps decisions
  reachable. As a member, check Active and History; after requesting removal
  on disposable media, use the inline **View requests** action.
- **Notifications:** Find delivery modes under **Notification types**, and
  open **Delivery routes and retention** only when you need it. Save a type
  default and check feedback next to the button. In the bell, check topic
  settings, a notice with **Details**, and the return and close controls.
- **Discord Bridge:** Open **Library announcements → Announcement embed**,
  edit a draft, then choose **Use default** and **Undo**. Check that the draft
  returns without a prompt, preview it, and check that errors appear beside
  the editor. Use the disposable connection test without connecting a live bot.
- **Private SyncPlay:** Open **User overrides** on a phone and check that each
  user’s permission labels and controls stay together. Check the guest-player
  preview. As a member, open **Watch parties**, try **Join by code** and
  **Create party**, and close it using the visible close button or Escape.
- Repeat in Jellyfin Light and Dark and check loading and permission errors.
  For a skin you use, check that the native profile, navigation and playback
  controls still work alongside the plugin shortcuts.

For the administrator settings simplification pass (November 21):

- **Accounts → People:** type a name and verify that the list updates after a
  short pause. Try an empty result and a failed search. Change one user's
  **Access template** from their row. Select members across pages, choose a
  template and select **Apply template**. Verify administrator rows stay
  protected and access updates appear under the template's **Members**.
- **Deletion Requests → Overview:** **View active requests** opens Requests,
  applies the Active filter and moves focus to its tab. Try the shortcuts to
  Automatic rules and Manual Requests, and follow a setup warning to its tab.
- **Discord Bridge:** check the bot connection fields and feedback first.
  Open permission, invitation and announcement settings; confirm draft edits
  survive closing and reopening a section. Save with an invalid field in a
  collapsed section and check it expands to show the error. Check missing
  integrations next to the affected controls. Bot and library health are under
  **Diagnostics**. Do not connect a live bot for manual review.
- **Discord Bridge → Library announcements → Announcement embed:** switch
  between movie and episode, load the example, change the JSON and preview it.
  Try an unknown variable, then fix it and save; reopen to verify the saved
  template. Check that **Use default** restores the default preview. Try with
  artwork off and on. All previews use synthetic data.
- **Accounts:** use **My invitations** → **New** for the form when links already
  exist, **Invitations** to
  review existing entries, and **Invitation settings** for defaults and profiles.
  Open a table row with Enter. Choose, create or edit an access template and
  open its **Seerr permissions and quotas** dialog. Check Escape and focus return,
  save the profile, and verify that previous invitations keep their original template.
  In **Access templates**, open **Members** to review queued updates. Copy access
  from a synthetic user and reopen the template. The invitation owner should be
  absent from the source picker. **Save access template** saves directly; test
  native Security verification separately. In **Invitation settings → Individual
  user overrides**, assign a profile and verify the permission label and color
  reflect its access template's default. Save without losing your place.
  In **Settings → Seerr connection**, check **Import Jellyfin account links from
  Seerr** against a disposable provider. Check that administrators can see
  the saved internal address, while ordinary users cannot read connection
  settings. Only the optional public address appears as a link.
- **Notifications:** open **Audit history** and load records explicitly.
  Check the empty state or timestamps and outcomes, expand an event ID, and
  verify that CSV/JSON exports remain available. Open **Notification types**
  to edit a default; find **Delivery history** in **Diagnostics**.
- **Private SyncPlay:** check creation mode, guest invitations and the designer
  link in the default view. Open **Guest limits**, **Notifications and audit**
  and **User overrides**. Check a draft survives collapse and that Save reopens
  an invalid section without writing settings.
- Repeat in native Light and Dark, using keyboard and a narrow viewport.
  These changes affect administrator settings; ordinary-user inbox, invitation
  and party controls should continue to work unchanged.

For the live Notifications inbox:

- In two tabs signed in as the same disposable account, open the bell. Mark
  a notification read in one tab, then dismiss it. The other tab should update
  its unread count and move the item to **History** without a manual refresh.
- Re-enable a notification type with a saved **Blocked** item. Open the inbox
  to restore the item, then check it appears in both tabs. A tab signed in as
  a different account should never show the item.
- Check the bell in native Light and Dark. After a disconnect or account
  switch, check that the inbox refreshes for the current account.

For the suite wiring and state presentation:

- In each plugin's administrator settings, open its last **Diagnostics** tab.
  There should be no standalone Jellyfin diagnostics menu item. A loaded plugin
  is not a verified connection. Deletion Requests task links should open Jellyfin's
  task details. Search a retained error by ID in its own plugin; a different
  plugin's tab should not find it. Regular users must not see administrator diagnostics.
- In **Deletion Requests**, compare the Manager navigation with Accounts and
  Notifications in Light and Dark. Check **Automatic removal** against the
  saved pause state. Cancel resume and verify the switch stays off.
  In **Rules**, check both groups at desktop and phone widths.
  Open a card with mouse or keyboard; its editor opens and the card is
  highlighted. In **Manual rules**, search for synthetic accounts,
  change a rule's **Match**, and check its permission and delay. In an automatic
  rule, test a selected item and review **Removal request settings**. Check that
  changing its delay or advanced blocks does not change a different rule.
  Check that **New card** is centred, **Arrange blocks** keeps the wires, and the
  block inspector closes when focus leaves. Open the inspector from a block
  with Enter and copy selectable JSON using the keyboard.
  Click or tap a block input and choose a compatible output without dragging.
  Check Escape closes the picker and returns focus. Drop an existing wire in
  empty space and verify it stays connected. Try editing library connections
  from the rule's **Jellyfin libraries** section. Check **Discard changes**
  independently for workflow and automation drafts.
  Check **Save automation** and Ctrl/Cmd+S: renaming a draft saves directly;
  changing enabled automation or a live route prompts before applying. In the
  rule and handler test panels, check that active blocks and wires glow, inactive
  paths dim, unavailable inputs remain distinguishable, and **Clear trace**
  restores the normal canvas. **Run now** uses a saved enabled rule and requires
  confirmation. Check the editor in both Light and Dark using Jellyfin's
  **Settings → Display → Server Dashboard theme**.
- From **Overview**, pause and resume automatic removal. Check the status and
  the resume confirmation. In **Requests**, switch between Active and Closed
  and use the page buttons when there are more than 25 matching rows. Open
  **Review request**, expand the safety evidence, and
  verify the dialog and decision buttons stay in place. Check dates, Escape,
  outside-click dismissal and focus return. Expand **Technical details** and
  check the request JSON is readable and selectable. In **Connections**, check each
  provider has its own **Save connection** and **Test saved connection**.
  Check the path mapping count, `?` help, and metadata-only status. Open
  **Connection guides and path mapping JSON**. Export an example and import it
  into the draft. Check that it changes only that provider's mapping rows,
  cannot change credentials or enable removal, and requires a separate Save.
  Check optional Seerr status and remove-confirmation on a fixture-owned
  connection. Open **Request notifications and audit** on a server with
  Notifications and no Account Hub. Verify the removal and Notifications status in
  **Diagnostics**. Expand **Request history journal** and check the loading
  state, table and **Refresh journal** button.
  On a disposable request with active playback, confirm the request says it is
  waiting for playback to stop in the administrator and member views. Stop only
  one of two sessions; the request should still be blocked. In a handler preview,
  distinguish a known active session from history that cannot be verified.
- In **Artwork**, open **Edit** on a saved preset and verify both layouts
  have loaded. Try **New artwork preset**. Switch between Portrait and
  Landscape and verify edits survive. Use **Back to presets** to keep an unsaved
  draft, then reopen it. Save a different preset and verify the draft stays
  unsaved. New and compatible presets should save without a second prompt.
  Changing a saved preset's input types or deleting a preset still asks first.
  Find **Sync / restore now** under **Artwork and collection maintenance**.
  Use **Add variable** to insert `score` as a Number at the caret. Insert a
  **Default variable**, then add `releaseDate` as a Date. Check highlighted
  tokens in **Layer text**. Click or tap a variable in the textbox or on the
  canvas to open its small type menu. Press Escape or click outside to close
  it. In the textbox, put the caret inside a token and press Alt+Enter to open
  its menu by keyboard. Open **User-defined variables** and reuse a variable
  in Landscape.
  In a rule or handler, select the artwork preset in **Update artwork**. Wire a true
  trigger and a number, leaving Date unwired. Check **Test / Preview** is read-only
  and that a saved rule can then update synthetic artwork and collections with
  the removal output disconnected. Choose an existing Jellyfin collection
  directly in a collection block, or use **Find a collection** or **Create
  collection**. Removal should affect only memberships added by this plugin.
  The Date renders as **Unavailable**. Use
  Light and Dark themes and narrow widths for these settings checks. Open
  **AI guide** next to each JSON exchange. Try **Copy guide**, **Download guide**,
  and exporting JSON. Check that reading a guide does not save or run anything.
- In the **Canvas overview**, check a manual entry with a description. Its
  routing details and status badge should fit inside the card and its wire
  should meet the card at mid-height. Repeat on a narrow dashboard.
- As a requester and administrator, check the Deletion Requests popout:
  request states identify themselves in text; consent and activity have visible
  captions; safety help remains accessible. Dismiss a dashboard confirmation
  by clicking outside and verify it did not submit. Check rule and handler
  tabs retain unsaved drafts when switching between sections.
- Check the Notifications inbox with unread/read and custom-layout cards.
  The title and artwork should open the same item; distinct links and the options
  menu should remain separately usable. Check keyboard tabs, focus, missing
  artwork and link navigation. Unread items should have a subtle tint and a
  stronger title, not a large label. **Mute this type** should confirm the saved
  scope and refresh the inbox.
- On desktop, drag an inbox card left from both its title and its blank area.
  A short drag returns the whole card. A full drag reveals the Hide symbol
  and deepens the colour; after a successful hide the card fades, then the list
  closes the gap. Check Light and Dark, reduced motion, and that an ordinary
  click still opens the item. On touch, the existing Hide action still appears.
- In **Accounts → People**, check the role/status symbols, separate Discord
  and Seerr badges, keyboard-scrollable table and action colours. In **Audit**,
  check local timestamps, outcomes (including pending and unconfirmed), event
  codes under the sequence disclosure, filtering and exact CSV/JSON export.
- In Discord Bridge settings, distinguish bot state from settings-save/test
  feedback. In a disposable server without a token, check **Test connection**
  in Light and Dark: it reports that the connection cannot be verified and
  leaves the saved settings intact.
- In two browser profiles, create a private **Watch parties** group and start a
  video. Check that the suggested `username's party` name can be edited.
  Turn **Public** off for a private party. After creation, the dialog should
  stay open with the party controls.
  Join by code with Enter, then open **Watch parties** from the player
  controls to leave. Rejoin without reloading. Check that the group opens the
  same video and follows pause, seek, resume and queue changes. Repeat with a
  public party and an account invitation.
- Check **Public parties** under **Join by code**: it opens by default,
  keeps owned parties at the top, and shows viewer counts, up to four icons,
  playback state and progress. It should be hidden while you're in a party.
  With administrator browsing enabled, check that the same list includes
  private parties with a **Private** badge.
- In an active party, check that the type badge, viewer-count badge, and
  **SyncPlay settings** share one row. Check the green **Public** and grey
  **Private** badges, and open Jellyfin’s editor from the settings button.
- As the host, open **Members** and **Permissions**. Join and leave
  in the second profile and check the roster updates without losing the host's
  draft or scroll. Change several party permissions, then close immediately
  and reopen to check that the final values saved. Check that an invalid viewer
  limit keeps the dialog open with an error. Turn off guest access and click
  the old switch position to cancel, then repeat and choose **Disable guests**
  to confirm. Check the equal buttons with the warning below, the centered
  **Leave party** and **End party** labels, and keyboard focus at narrow widths.
  Open the compact **End party** confirmation and click outside or press
  Escape to cancel; focus should return to **End party**.
  Check button and switch motion with reduced motion turned on and off.
- In **Link options**, check the inline controls and create a
  guest link. Check the compact **Copy** and **Revoke** controls, centered **Done**,
  and time remaining under **Existing links**. Revoke a generated and saved link.
  In a signed-out browser over HTTPS, check **Watch as guest**, playback,
  mute and captions. Confirm guests cannot control the group and revoked
  guests are returned to an actionable status.
- Check Escape and clicking outside restore focus and leave the background
  scroll position alone. In native Light and Dark and at a narrow width, check
  switch highlights, **SyncPlay settings**, **Leave party**, and administrator **User
  overrides**, and **Guest player designer**. Check any skins the installation uses.

For **My invitations** in Jellyfin Web:

- As a regular user, open the avatar menu and select **My invitations**.
  Check for one title and a directly usable form on an empty list when allowed.
  With existing links, expand **New** and check that the link actions are reachable.
  The dialog should open without changing pages. Create a request, verify its
  pending badge, then close with Escape, **Close** or a click outside and check
  focus returns to the avatar. Native Profile, Settings and Sign Out must still work.
- As an administrator, open **Pending approvals** and verify the ✓ and × controls
  have accessible names **Approve** and **Deny**. Approval submits directly unless verification
  is required. **Deny** opens an optional reason and a confirmation. Cancel or
  dismiss it to discard the draft. A decision removes the request from the queue:
  the requester can get a signup link only when approved and sees the reason, if
  supplied, when denied. Check the matching badges and actions under Account Hub
  dashboard **Invitations**.
- Check Light and Dark and a narrow viewport, including scrolling, loading,
  empty results and a failed request. Unsupported profile markup keeps its
  native menu; the direct invitation URL remains a fallback.

For shared account creation on the disposable review server:

- As an administrator, open Jellyfin **Dashboard → Users → Add User**. Create a
  synthetic user, check it appears once, and confirm the form still handles a
  duplicate name without creating another account.
- Check **Account Hub → Settings**, **Security** and **Audit → Retention
  settings** in Light and Dark.
- Request an invitation in **Account Hub → Invitations**. If approval is required,
  accept it and have the requester copy the link from **Notifications → Signup
  link ready**. Open the copied link in a private window as the invitee. Confirm
  signup and sign-in work without changing a dashboard setting. If signup reports
  busy, it should keep the current action and wait for an explicit retry.

For automatic rule expiry, open **Deletion Requests → Automatic rules** as an
administrator. Select a rule and check **Expire after days without a match**:
the default is 30, the valid range is 1–365, and the edit is a draft until saved.
Check in Light and Dark that an invalid value is explained and **Test** stays
read-only. In **Requests**, check that a rule miss does not promise a removal
date and that an expired request does not appear as removed. A fresh fixture
starts with no requests; these lifecycle states require synthetic rule/media data.

For a published Deletion Requests upgrade:

- In the administrator workspace, verify unclaimed historical media shows
  **New request needed**, not a removal date or an approval action. Existing
  claims should show review/uncertainty, not a retry action.
- With an accessible synthetic item, its request owner can use **Undo** and then
  submit a new request from the item page. Other viewers cannot withdraw it;
  previous approvals do not carry over. A still-active **Keep** blocks the new
  request. The standard upgrade review fixture has no matching library items.
- After restart, check that **Automatic rules** retains the published rules and
  their saved enabled or disabled setting. Under **Connections**, verify the
  migrated URL appears automatically, the API key field stays blank, and a
  read-only test leaves removal authorization unchanged.

For the Deletion Requests administrator’s **Connections** page:

- In Jellyfin Light and Dark, verify Radarr, Sonarr, and Seerr share the
  connection grid and wrap on narrow screens. Open API key help by keyboard
  and touch. Expand Remote path mappings, fill both columns, and remove one
  row using its labelled × button.
- With fixture-only settings, verify Save checks the connection before storing
  changes, a failed check leaves the old settings intact, and Test connection
  makes no settings changes. Check **Allow … to remove** defaults off and is
  provider-specific. On an unreviewed version, Test should explain why removal
  is unavailable; metadata-only saves should still work. An unchanged connection
  can be opted out while offline.
- With Seerr configured in **Account Hub** and no separate Deletion Requests
  endpoint, check that **Seerr** shows Account Hub as the source, displays the
  read-only internal URL and tests it without asking for the key. Reopen after
  changing Hub's settings and verify the new URL. With a separate connection
  saved, verify the local fields and test still use that connection. Ordinary
  users should see neither the internal URL nor these controls.

For administrator and member request routing:

- In **Manual Requests**, compare explicit accounts, **Administrator**,
  **Non-administrator** and **Default**. Use a disposable member and administrator
  to open the same media request preview and verify it names the selected handler.
- In **Requests → Review request**, verify removal approval is offered for a handler
  wired to the approval fact, including when legacy approval is off. A handler
  without approval or delay should not show those as completed stages in history.
  Review loading and blocked messages in Jellyfin Light and Dark.

For the Deletion Requests canvas controls:

- Open **Manual entry points**, then add, change the match type, and remove a
  draft entry. The section stays open and keyboard focus stays in it. Save
  and reload are above Import / export and the metadata reference.
- For an account-list entry or a Users block, open **Choose accounts**. Search,
  scroll, and select across filters. Cancel or press Escape to discard picker
  changes. **Use selection** returns focus to the button and updates only the
  handler draft. Check keyboard and narrow-screen use in both themes.
- **Request policy** is under **Overview**, not in the handler editor.
- Overview reports status and links to editors. Edit handler and global settings
  in **Handlers**. Confirm the removal blocker is still visible.
- Open and collapse **Add blocks** on the right, and add a block by keyboard
  and pointer. Two or more connected metadata outputs stay visible when the
  metadata list collapses, including long labels and user-source connections.
- Middle-drag to pan from empty space, blocks, ports and wires. Left-drag from
  empty space to box-select; Ctrl/Cmd+click toggles individual blocks. Drag a
  selected block and check the group moves together; Undo and Redo should each
  take one step without changing the wires. Pan and zoom before Redo; check the
  viewport stays where you left it. Cancel a drag with Escape.
- Delete and Undo a group in a disposable draft; the required rule result stays.
  Dragging must not select block text, but editing text still allows selection.
  Repeat the same rejected action and check the feedback restarts and clears.
  Repeat with reduced motion enabled.
- Use **Ctrl/Cmd+S** on each canvas and check the normal confirmation, revision
  and save status. Verify **Test** is still read-only and **Run now** is separate.
  Check both dashboard themes and narrow/touch use.

For the shared readable-reference update, as an administrator:

- In Deletion Requests, open the JSON exchange for **Automatic rules**,
   **Handlers**, **Manual Requests**, and **Artwork**.
  Paste JSON and load a file. Check the labelled, resizable editor and the
  highlighted export. Download a rule, handler, entry point, or preset and
  re-import it as a new draft. Adding a draft must not change saved settings.
- Open **Metadata defaults & unavailable reads**. Compare “When missing”
  with “When a read fails”; field names, types and sources should be readable
  without relying on colour. Check **AI guide** headings, lists, highlighted
  examples and the original Markdown download.
- In **Test rule** and **Test handler**, open **Full preview report**. Expand
  sections and individual block rows; check their names and signal labels.
  Collapse the sections, then open **Raw YAML** and download it. Repeat in
  Jellyfin’s Light and Dark themes and a narrow window. Keyboard users should
  be able to read and scroll code without losing access to adjacent controls.

### Enhanced Requests and Calendar

- As an administrator and a member, open **Calendar** before opening **Requests**.
  Check that **Removal dates** sits beside Enhanced's filters, with the same
  removal color as its dated events and the **Deletion queue** tab in Requests.
  Toggle it by keyboard and touch in Light and Dark. In Calendar, refreshing the
  page should update dates without a separate removal refresh button.
  If the fixture has a dated request, open its event and check that Requests loads
  and focuses that request. With Requests disabled, it should open the local Queue.
- In a narrow Light and Dark viewport, check that the **Deletion queue** shortcut
  is reachable, opens the local dialog, and closes with **Close** or Escape.
  In Requests, use Enhanced's refresh with **History** open and check that it
  reloads the same view. Switch back to Enhanced's **All** tab. A member should
  not see **Needs approval**.

### Deletion Requests canvases

Review these controls as an administrator:

- Open **Automatic rules**, a **library filter**, a **custom circuit**, and
  **Handlers**. Check the canvas opens directly, existing wires and draft Undo
  still work, and there is no view switch.
- In **Handlers**, preview **Administrator approved** with no approval and with
  a current approval. An unwired approval block should show **Approval not
  required** and should not produce a true approval signal by default.
- In **Handlers** and **Automatic rules**, toggle a **Fixed switch** by click,
  touch and keyboard. Run a read-only preview through AND, OR, XOR and Invert.
  Check the gate symbols, plain-language labels, and wire states in Light and Dark.
- Wire a scalar output to **+ Artwork input** in both canvases. Name it, then
  use `{name}` with **From canvas** in a text layer under **Artwork**. Check
  Cancel, duplicate-name feedback, draft Undo, and that existing typed preset
  inputs stay connected. A missing value should show **Unavailable**.
- Add **XOR** and connect three different Boolean outputs. Test zero, one, and
  multiple true inputs. Check **Last played** with one user and a user list;
  play history for unrelated media must not change the result.
- Hover or inspect metadata and its wire for **Default:**. Check **Is Unknown**
  on date/requester fields. An unavailable observation must not appear as an
  actual timestamp or account. Try the inspection controls with keyboard and touch.
- Open **AI guide** beside native JSON exchange. Download the Markdown and check
  it contains schemas and example placeholders, not server records or secrets.
  Import a handler block group into an enabled handler and check that it opens
  a disabled copy. Import an automatic custom circuit and place it from the
  palette. Invalid or unsupported JSON should leave the draft intact.
- Start a new automatic rule: it should be disabled, disconnected and set to
  review matches for media added over 90 days ago. In **Manual Requests**, try
  the selected-account, role and fallback starters. Each new route is disabled
  and set to **Denied** until you configure it.
- Check the same screens in Jellyfin’s native dashboard Light and Dark themes.
  The rest of the suite’s accepted layouts were not changed.

For the suite-wide simplicity pass (November 18–19), use the newest fixture in
review-status:

- Administrators: open **Integrations**, field help and labelled explanations
  with keyboard and touch. Closing help must not change a draft or send a command.
- Deletion Requests: **Shared request priorities** contains both priority fields
  and short tie-resolution guidance. The disabled removal control and save feedback
  must still say removal is unavailable. Rules must distinguish Test from Run now.
- Accounts: check People/Edit access, invitation permissions/profiles and Seerr.
  Identity checks, quota bypass, permanent owner claims, unsaved changes and
  cancellation consequences must remain understandable without opening help.
- Notifications: names replace routine type IDs; defaults/layout saves must still
  target the selected type. Browser permission and unconfirmed-delivery warnings
  remain visible. Check library selection, error states and discarded secret drafts.
- Discord and Private SyncPlay: permission help, invitations, optional integration
  blockers, version disclosure and player editing help remain discoverable.
  Guest-player limits and shared-link removal consequences must stay clear.
- Check Jellyfin's selected **dashboard** Light and Dark themes, including help
  surfaces and dialogs. Preserve the accepted Accounts and canvas editor
  layouts. Automated checks do not establish visual, touch or third-party skin
  acceptance.

For the 2026-11-06 Account Hub sizing follow-up, check administrator group deletion,
other confirmations and copy-template dialogs stay compact; People/group/invitation
editors fit their content up to the viewport cap, scroll only when necessary and
have no empty trailing scroll area or nested vertical scrollbars. Test small windows,
browser zoom, long labels and the actual skins/themes used. Confirmation cancellation,
Escape, proof cleanup and detached-control safety must remain unchanged. In Invites,
**Actions** is beside the invitation name with an icon-only red **X** (Remove),
and no pause/play control, per the owner's final choice. Check accessible
names/hover descriptions and native-theme contrast. Approval/Edit/link rotation
remain separate existing actions. Removal archives nonarchived rows without erasing
history/uncertain work; repeated clicks must not dispatch duplicate removal. Use the newest fixture
in review-status, not the previous expanded-editor server; report a packaging/setup
blocker rather than presenting a stale build as current.

For the expanded Account Hub editor, use the newest current-build disposable server
in review-status (older AH3/prompt servers lack these changes):

- Administrators: People primary-group badges must match saved assignment. Edit
  access follows native Profile/Access/Parental-control grouping, with named library
  choices and one maximum-rating dropdown. Check loading/catalog errors, unavailable
  saved references, explicit unlimited choice, and distinct same-score ratings.
- Groups: table paging, Edit/Members modals, Escape/outside dismissal, discarded
  drafts and cancellation of pending confirmation. Group/template/override library
  and rating controls must preserve intent. Unknown historical sub-ratings need an
  explicit new override/access change, not an attempted old reset/rollback.
- Invitations: uses/maximum/reservations, creator name plus retained native ID,
  creation/expiry and saved template; Edit/details local validation and the red-X
  Remove/archive action (no pause/play control). Archive must not imply erased history or cancelled uncertain
  effects. Saved permission templates cannot be changed through invitation Edit.
- Seerr: compact permission/quota tables and grouped numeric limits; nearby errors
  and disabled unavailable-provider actions must remain understandable.
- Ordinary invitees: a legacy incomplete rating explains that an administrator
  must issue a reviewed replacement; it must not silently choose a rating.

Check native and actually used third-party themes/skins, keyboard labels/focus,
navigation, loading/error copy and local red feedback. Modal dismissal cannot undo
an already dispatched command. Browser/synthetic evidence is not manual acceptance
of every skin, live Seerr/Discord or native factors.

For the administrator verification-prompt and Groups follow-up: in Account Hub
People, Groups, invitations and Settings, code fields appear only when the current
administrator's native Security factors and the action's configured risk require
fresh proof. Missing/disabled Security or verified no-factor accounts use normal
confirmation. Operational domain changes do not require extra proof. Unknown or
failed status reads must show an error and send no command, not guess no factors.
The embedded Security actions follow the same account-scoped rule; commands always
recheck authorization. Leaving a view or switching accounts must clear proof drafts.
Live/native-factor evidence requires its separately authorized fixture.

In Groups, check the group/description/type/actions table, one clear action row per
group, Edit/Members/Delete-unused navigation, and system-group delete protection.
Check left/right pagination arrows, boundary disabling, editable Page and Go/Enter
jumps on Groups, members, assignments, group choices and snapshots. Invalid or
out-of-range pages must not request another page. Verify horizontal scrolling and
native controls in the themes actually used; this is manual acceptance, not a
permanent visual release gate. Use the newest disposable server in review status.

For Account Hub AH3, ordinary users and administrators should see safe invalid-input
feedback for malformed link/recovery requests, not an internal HTTP-500 error. Normal
native sign-in, reviewed-account link confirmation and verified same-browser recovery
requirements remain unchanged; no token-only or administrator recovery substitute
was added. Do not use a live Discord or native-factor workflow without its separately
authorized fixture. API/stub evidence is not manual acceptance of those providers.

As an administrator on the disposable server, open **Invitations**. Verify
creation appears first and that **Pending approvals**, **Current** and
**Archived** update after a decision or archive. Try paging and opening an
invitation from Notifications. Check that it scrolls to the correct row, flashes,
then fades under pointer movement. Expand **Details** on a notice and try
**Accept** and **Reject**.
After accepting, verify the administrator sees no link. Sign in as the requester,
expand **Signup link ready** and use **View link once**. Close and reopen
Notifications to confirm the link cannot be displayed again.
Dismiss the denial popup with Escape and by clicking outside; the table should
stay in place. In **Invitation settings → Individual user overrides**, try
searching and applying a draft to a selection across pages before saving. Check
the dashboard in Jellyfin Light and Dark, and the notification controls in the
Web theme you use.

Administrators: check **Access templates** list/preview/apply/reset/history and navigation
in actual skins/themes. A separately controlled disposable damaged-store scenario
must show **Group storage needs recovery**, consistent stopped-set restore guidance
and no empty replacement/create controls. Do not damage the retained review fixture
or remove markers/claims as a UI workaround. **Audit** should label new forwarded
domain denials as denied, failures/uncertainty as failure, and only confirmed adapter
success as success; previously stored audit entries are not rewritten. Use the fresh
AH3 server recorded in review status when available; AH2 binaries lack these fixes.

For Account Hub AH2, as a native administrator use **Access templates** to review/apply/reset
or roll back synthetic account access. Repeated clicks while confirmation or a
request is pending must not open additional proof dialogs or send new commands.
In a controlled synthetic lost-response/unknown-result scenario, check **Operation
needs review**, the command reference and read-only inspection links. The unchanged
confirmation must not reissue the command; a separate new action requires review.
Do not infer completion merely because current drift matches intent. Leaving the
view or changing sessions must clear proof drafts and suppress stale responses.

In **Audit**, check JSON/CSV page downloads, explicit partial-export feedback,
**Export next JSON/CSV page**, disabled completed/pending controls and **Start new
JSON/CSV export**. Continuation must be explicit; navigation/session changes during
a pending export must not download into the next view/account. Check inherited
native controls and the skins/themes actually used. Use the fresh AH2 disposable
server recorded in [review status](review-status.md), not an older layout-review
server. Synthetic fault tests are not a claim that these states were manually
accepted or that every historical upgrade/provider was exercised.

For the published Notifications upgrade repair, administrator delivery health/history
should show ambiguous old failures/requeues as held, without resend eligibility.
An untouched never-attempted pending job may still proceed when authorized. On a
reviewed legacy extraction fixture, check that Notification Studio's saved layout
and defaults, source grouping and each user's grouping choices survived. No
controls/copy/navigation or bell theme styles were changed; existing skin checks
still apply. Error guidance for a changed/incomplete source must preserve both
storage sets rather than suggest deleting markers or resetting jobs. Fresh-server
installed checks alone do not establish an upgraded UI or full legacy-host upgrade.

For the queued Discord/webhook repair, as an elevated administrator in Notifications
server settings, narrow a synthetic route's Source/Type or change a personal DM
route to administrator-only: no-longer-eligible queued work must not dispatch.
Equivalent route filters and webhook secret rotation should retain eligible work.
Ordinary recipients retain existing inbox/history/settings; no controls, copy,
navigation or loading layouts were changed. Delivery health should hold uncertain
outcomes without permitting resend; temporary Bridge absence may defer fresh work.
These settings pages are theme-exempt; bell/inbox checks retain inherited themes.
Do not use live Discord/webhook providers for this checklist without explicit
permission. A standalone review fixture without Bridge cannot establish connected
Discord acceptance. Use synthetic automated fixtures for transport failures.

For the Push cleanup repair, as ordinary user/admin in bell → Settings, check
that failed enrollment leaves Push Off. With controlled request failure, opt-out
must distinguish server cleanup failure from incomplete local cleanup and finish
automatically, without any Retry cleanup control. Reopen/reload: retained cleanup
must resume for that account only, respecting cooldown. Switching accounts must
not run the previous account's cleanup with the new session. Re-enrollment waits
for cleanup; administrator-disabled Push still hides device controls.
Check inherited themes and mobile layout. Permission grants and physical delivery
require an eligible real browser/device; mocks and installed API checks do not
establish them. Do not run live-provider fixtures without explicit permission.

For the Notifications follow-up, use the disposable server and synthetic login in
the latest [review status](review-status.md). As ordinary user and administrator,
open the bell on desktop and a narrow phone in Jellyfin Light and Dark. Scroll a
populated inbox and check that its title, tabs and actions stay reachable. Check
the loading, empty and retry states and **Mark all read**. Open Settings and use
Back to verify the inbox returns to the same scroll position and Settings keeps
keyboard focus. Close with the close button, Escape or by clicking outside.
Scroll a short notice fully into view and check that its unread badge clears.
A card with **Details** should stay unread until opened or acted on. Notices in
a collapsed group stay unread until their cards can be seen or acted on. Check
**Details** with the keyboard.
In Settings, check the General, This device and Notifications by topic sections.
Check the importance dropdowns and the separate **Group** switch immediately left
of the enable switch. Changing grouping must not change delivery preferences.
Plugin master-off must collapse and disable its Categories expander; restoring
the master must preserve saved category choices. Requested, Watchlisted and
Favorited are directly under Library updates; All additions must not appear,
including for accounts with old saved values. Only selected children may deliver;
no selected children means no library updates. Enabling the master must not enable
unchecked categories. Check save errors and retained choices;
library aliases must not duplicate categories.
With administrator Push disabled, check that no device Push controls or
unavailable-browser guidance appear. For a producer without grouping (such as
test.notification), check that Group switches and its column heading are absent
while Enable remains usable. Open a notification's options near the inbox edges:
the menu should overlay the inbox boundary without clipping and remain usable
by keyboard. Check Escape/outside dismissal and closing on inbox scroll/resize,
without unintended commands. Use the notice's **Settings** action to reveal
**New movies**, **New episodes** or the app's single inline category; Back should
return focus to the notice. Check thin scrollbars in your actual themes.
Check that Categories, Group and Enable share one row. Toggle category delivery
on/off while scrolled down: routine saving must not shift the panel, headings or
scroll position. Plugin-master-off still intentionally collapses its categories.
In both personal settings and **Dashboard → Jellyfin Manager → Notifications → Notification types**,
check that the dropdown shows **Silent**, **Low priority**, **Push** and
**Important Push**. Check that a
personal app-wide choice is inherited by its categories, and that an administrator's
saved default appears beside the type name. Use the delivery-mode help on mobile
and desktop. Device push permission, popup duration and Discord routing are separate.
During an enable/importance/group save, only the changed control should grey out;
sibling controls and unchanged dropdown values should not flash or reset.
On a fresh browser profile, check the desktop top-left consent window, automatic
opening of notification settings, direct native permission request and refusal persistence,
and **Enable web push notifications** switch. Check disabled/loading/error states,
keyboard use and the actual skins/themes and mobile devices used. A native browser
permission grant and physical Push delivery still need real-device evidence.
As administrator, change Push consent message in Notifications server settings;
check autosave/failure state and that a fresh browser sees the saved text as text,
not HTML. Check the default wording. There should be no additional plugin Yes/No
step; if the browser suppresses a gesture-less prompt, the settings switch remains
available for an explicit request. Confirm the custom window disappears on response.

For standalone Notifications audit access, open the Notifications settings page
as an administrator and ordinary user. Check explicit loading, empty/error states,
Newest/Older paging, JSON/CSV page downloads and the local-only/Hub-forwarding
explanation. Switch accounts or leave the page while a read/export is pending;
old audit content must not appear or download in the next session. Use the
actual native theme and applicable native Security configuration. Automated API
and synthetic UI checks are not manual acceptance.

For the invitation-profile change, check **Account Hub → Invitation settings** as owner and
non-owner administrator: explicit first owner confirmation, inherited/global
permission, individual allow/deny/inherit, administrator protection, one assigned
profile, global profile, limits, mandatory approval and profile overrides. Check
**My invitations** and the public signup page as an ordinary user: native drawer
navigation (or the direct `/AccountHub/invitations` URL on unsupported markup),
profile-fixed creation, pending/approved states, explicit link rotation and
one-time disclosure, page loading/errors and account switching. Check private
Discord code review, expiry and temporary provider unavailability, and queued or
blocked Seerr status and explicit authorizer reapproval. Use the actual themes and
skins in use for personal/signup and approval interactions. These checks have not
been manually accepted by the implementation's automated runs.

- Open affected pages with ordinary-user and administrator accounts as applicable.
  Check navigation, labels, selected values and saved versus unsaved state.
- Exercise loading, empty, denied, unavailable-provider, stale-data, failed-save and
  rate-limited states. Confirm actions do not repeat themselves or report false success.
- Preview/review changes before applying. Verify consent, administrator approval,
  Undo, recovery and invitations remain distinct actions for the correct account.
- Check narrow/wide layouts, scrolling, dialogs, keyboard/focus/Escape and touch
  where relevant. Studio movement, resizing, snapping, fonts and imagery are manual.
- For all frontend interactions, including administrator approval/review pages,
  check native themes and the skins actually used. Text, controls and backgrounds
  should inherit the surrounding UI. Do not claim support for every arbitrary skin.
- Server configuration pages are exempt from skin/theme compatibility, but still
  need usable controls and must preserve authorization, secrets and draft values.
- Navigate away, reopen, switch accounts and reload. Check drafts, secret cleanup,
  stale-response handling and that unavailable controls do not erase saved settings.
- For physical-device Push/media/party behaviour, check the actual device/provider
  separately. An automated browser or API pass does not certify delivery/playback.
- Push click navigation: test both a new web tab and an existing same-server tab;
  confirm native sign-in/2FA when needed, the correct item/group/highlight for default
  types, and direct media navigation only for producer-opted types. Check an older
  item, History, expired/inaccessible items and account switching. Verify no consent,
  approval, dismissal or other domain command executes merely from opening a Push.
  Check highlighting/focus/Escape in the native theme and skins actually used.

Use a disposable environment for uncertain effects. Production operations and human
Discord fixtures require separate explicit authorization. Record actual observations
and failures without uploading credentials, databases or private account/media data.
