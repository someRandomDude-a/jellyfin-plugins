(function () {
    'use strict';
    const page = document.getElementById('deletionQueueAdmin'), root = page?.querySelector('[data-rule-settings]'); if (!root || root.dataset.bound) return; root.dataset.bound = 'true';
    // Static application markup only. Imported rule names, descriptions and evidence
    // are rendered by the editor using textContent/native values, never HTML.
    root.innerHTML = `<div id="automaticDeletionAdmin">
      <p id="arStatus" class="dq-page-status" role="status" aria-live="polite">Loading rules…</p>
      <button is="emby-button" type="button" class="raised" id="arRetry" hidden>Try again</button>
      <details id="arConnections" hidden></details>
      <form id="arForm" novalidate><input id="arHours" type="hidden" value="24" />
        <div class="dq-editor-toolbar"><button is="emby-button" id="arAddRule" type="button" class="raised">Add rule or library input</button><label class="checkboxContainer"><input is="emby-checkbox" id="arEnabled" type="checkbox" /><span>Run rules on a schedule</span></label></div>
        <div id="arRuleCards"></div>
        <details id="arRuleReviews" class="dq-settings-card"><summary>Matches awaiting review</summary></details>
        <div data-rule-exchange></div>
        <div class="dq-savebar dq-sticky-save"><button is="emby-button" type="submit" class="raised button-submit dq-primary-save" aria-keyshortcuts="Control+S Meta+S">Save automation</button><button is="emby-button" type="button" id="arReload" class="button-flat">Reload saved</button><span data-rule-draft role="status"></span></div>
      </form>
      <dialog id="arNewCard" class="dialog" aria-labelledby="arNewHeading"><h2 id="arNewHeading">Add a rule or library input</h2><div class="selectContainer"><label for="arNewType">Add</label><select is="emby-select" id="arNewType"><option value="rule">Rule</option><option value="filter">Library input</option></select></div><div class="inputContainer"><label for="arNewTitle">Name</label><input is="emby-input" id="arNewTitle" maxlength="100" required /></div><div class="inputContainer"><label for="arNewDescription">Description (optional)</label><input is="emby-input" id="arNewDescription" maxlength="1000" /></div><div class="dq-actions"><button is="emby-button" type="button" id="arNewCreate" class="raised button-submit">Create card</button><button is="emby-button" type="button" id="arNewCancel">Cancel</button></div></dialog>
    </div>`;
    const inner = root.firstElementChild;
    // Never synthesize Jellyfin lifecycle names: native document listeners expect
    // their own routing payload and observe even non-bubbling captured events.
    let visible = true;
    function show() { visible = true; inner.dispatchEvent(new Event('dq-rules-show')); }
    function hide() { visible = false; inner.dispatchEvent(new Event('dq-rules-hide')); }
    for (const event of ['viewhide', 'pagehide', 'viewdestroy']) page.addEventListener(event, hide);
    for (const event of ['viewshow', 'pageshow']) page.addEventListener(event, show);
    // Jellyfin can show a history entry before Chromium emits hashchange.
    // Only native view events indicate a departure inside the web client.
    const browserLifecycle = new AbortController();
    page.addEventListener('viewdestroy', () => browserLifecycle.abort(), { once: true });
    window.addEventListener('pagehide', event => {
        if (event instanceof PageTransitionEvent && visible) inner.dispatchEvent(new Event('dq-rules-hide'));
    }, { signal: browserLifecycle.signal });
    window.addEventListener('pageshow', event => {
        if (event instanceof PageTransitionEvent && event.persisted && visible) show();
    }, { signal: browserLifecycle.signal });
})();
