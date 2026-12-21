(function () {
    'use strict';
    const page = document.getElementById('deletionQueueAdmin');
    if (!page) return;
    // Local, accessible dialogs only: no browser alert/confirm/prompt or OS notices.
    let pendingDialog = null;
    function modal(message, { title = 'Deletion Requests', confirm = false, confirmLabel = 'Continue', destructive = false, input = false, value = '', accounts, review } = {}) {
        if (pendingDialog) return Promise.resolve(input || accounts ? null : false);
        const token = ApiClient.accessToken(), focus = document.activeElement;
        return new Promise(resolve => {
            const dialog = document.createElement('dialog'); dialog.className = 'dq-modal';
            const heading = document.createElement('h2'); heading.id = 'dq-workspace-dialog-title'; heading.textContent = title; dialog.setAttribute('aria-labelledby', heading.id);
            const text = document.createElement('p'); text.textContent = message; text.id = heading.id + '-message'; dialog.setAttribute('aria-describedby', text.id);
            const actions = document.createElement('div'); actions.className = 'dq-actions'; dialog.append(heading);
            if (review) {
                dialog.classList.add('dq-review-dialog');
                review.content.className = 'dq-review-content'; review.content.tabIndex = 0;
                review.content.setAttribute('role', 'region'); review.content.setAttribute('aria-label', 'Request details');
                dialog.append(review.content, review.status);
                actions.append(review.actions);
            } else dialog.append(text);
            let field, readAccounts;
            if (input) { field = document.createElement('input'); field.type = 'text'; field.maxLength = 100; field.value = value; field.setAttribute('aria-label', message); field.className = 'emby-input'; dialog.append(field); }
            if (accounts) {
                dialog.classList.add('dq-account-picker');
                const searchLabel = document.createElement('label'); searchLabel.textContent = 'Search accounts';
                field = document.createElement('input'); field.type = 'search'; field.maxLength = 200; searchLabel.append(field);
                const list = document.createElement('div'); list.className = 'dq-user-choices'; list.tabIndex = 0;
                list.setAttribute('role', 'group'); list.setAttribute('aria-label', 'Available accounts');
                const feedback = document.createElement('p'); feedback.setAttribute('role', 'status');
                const selected = new Map(accounts.ids.map(id => [accountKey(id), id]));
                const matches = accounts.choices.map(({ id, label }) => {
                    const row = document.createElement('label'), check = document.createElement('input'), key = accountKey(id);
                    check.type = 'checkbox'; check.checked = selected.has(key);
                    check.addEventListener('change', () => { if (check.checked) selected.set(key, id); else selected.delete(key); filter(); });
                    row.append(check, document.createTextNode(label)); list.append(row);
                    return { row, text: label.toLowerCase() };
                });
                function filter() {
                    const query = field.value.trim().toLowerCase();
                    let shown = 0;
                    for (const { row, text } of matches) { row.hidden = !text.includes(query); if (!row.hidden) shown++; }
                    feedback.textContent = (shown ? '' : 'No matching accounts. ') + selected.size + ' selected';
                }
                field.addEventListener('input', () => { list.scrollTop = 0; filter(); });
                filter(); dialog.append(searchLabel, list, feedback);
                readAccounts = () => [...selected.values()];
            }
            let finished = false;
            const finish = accepted => {
                if (finished) return; finished = true; pendingDialog = null;
                const answer = field?.value;
                if (field) field.value = '';
                if (dialog.open) dialog.close(); dialog.remove();
                const sameSession = token === ApiClient.accessToken();
                if (sameSession && focus?.isConnected && !focus.closest('[hidden]')) focus.focus();
                resolve(accounts ? accepted && sameSession ? readAccounts() : null : input ? accepted && sameSession ? answer : null : accepted && sameSession);
            };
            const add = (label, accepted) => { const b = document.createElement('button'); b.type = 'button'; b.className = 'emby-button raised'; b.textContent = label; b.onclick = () => finish(accepted); actions.append(b); return b; };
            const cancel = confirm || input || accounts ? add('Cancel', false) : null;
            const accept = add(accounts ? 'Use selection' : confirm ? confirmLabel : input ? 'Use name' : 'Close', true);
            if (destructive) accept.dataset.tone = 'danger';
            else if (confirm || input || accounts) accept.classList.add('button-submit');
            dialog.append(actions);
            dialog.addEventListener('cancel', event => { event.preventDefault(); finish(false); }); dialog.addEventListener('close', () => finish(false));
            const outside = event => {
                if (event.target !== dialog) return false;
                const {left, right, top, bottom} = dialog.getBoundingClientRect();
                return event.clientX < left || event.clientX >= right || event.clientY < top || event.clientY >= bottom;
            };
            let pressedOutside = false;
            dialog.addEventListener('pointerdown', event => { pressedOutside = event.button === 0 && outside(event); });
            dialog.addEventListener('pointercancel', () => { pressedOutside = false; });
            dialog.addEventListener('click', event => {
                if (pressedOutside && outside(event)) finish(false);
                pressedOutside = false;
            });
            pendingDialog = () => finish(false); page.append(dialog);
            if (typeof dialog.showModal !== 'function') { finish(false); return; }
            if (review) dialog.removeAttribute('aria-describedby');
            dialog.showModal(); (accounts ? field : cancel || field || accept).focus();
        });
    }
    function failure(error, fallback = 'Could not confirm the result. Check the saved settings before retrying.') {
        const data = error?.responseJSON || error?.data || error || {}, code = data.code || data.Code;
        const status = error?.status;
        const messages = {
            QueueBusy: 'Deletion Requests is busy. Wait a moment before retrying.',
            RateLimited: 'Too many requests. Wait before retrying.',
            RevisionChanged: 'These settings changed. Review your draft and refresh before saving again.',
            DisableRuleBeforeChangingTarget: 'Save the rule disabled before enabling it with a different target.',
            TargetUnavailable: 'Choose another movie or series. This item is missing or inaccessible.',
            ArtworkInputsChanged: 'Refresh the artwork inputs or choose another preset.',
            InvalidArtworkPreset: 'Check the artwork preset name and layouts.',
            InvalidArtworkInputs: 'Check the names and data types of the artwork variables.',
            InvalidOverlayTemplate: 'Check the artwork text, colours and layout values.',
            InvalidOverlayLayers: 'Keep at most 12 distinct layers per layout.',
            InvalidOverlayLayer: 'Check that each layer fits inside the image and that its text and style are valid.',
            InvalidWorkflowAction: 'Choose a valid action and its target.',
            CollectionUnavailable: 'Choose an existing collection you can access.',
            PresentationStorageLimit: 'Artwork and collection settings reached their storage limit. Remove unused presets.',
            RuleWorkflowStorageLimit: 'Request storage is near its limit. Remove unused rule workflows before adding more.',
            RuleWorkflowUnavailable: 'Save and enable this rule’s request workflow first.',
            RuleMigrationPending: 'Rule settings could not be upgraded. Restore the matching automatic-rule data, then restart Jellyfin.',
            SubmissionReviewChanged: 'The rule or item changed. Run the rule again to review a fresh match.',
            WorkflowHandlerUnavailable: 'A rule used by this request is unavailable. Restore the rule, or withdraw and recreate the request.',
            WorkflowHandlerPriorityConflict: 'Rules share the highest request priority. Give them different shared request priorities to continue.',
            IntegrityUnavailable: 'Request storage failed its integrity check. Restore the matching storage and keys before making changes.',
            ConnectionVerificationFailed: 'Could not verify the provider URL or API key. For Seerr, also check its Jellyfin association.',
            SeerrNewEndpointNeedsKey: 'Enter the API key for this URL.',
            SeerrNotConfigured: 'Save a Seerr connection first.',
            InvalidSeerrSettings: 'Check the Seerr URL and API key.',
            EnhancedConnectionUnavailable: 'Enhanced did not expose one enabled Seerr connection. Enter the connection here instead.',
            UpstreamUnavailable: 'The provider did not respond. Check the saved connection and provider status.',
            ArrEffectContractUnreviewed: 'This provider version has not been reviewed for automatic removal.',
            InvalidPolicy: 'Check the selected policy values.'
        };
        const message = Object.hasOwn(messages, code) ? messages[code] : status === 429 ? messages.QueueBusy :
            status === 401 || status === 403 ? 'Sign in as an administrator and complete verification.' :
            fallback + (Number.isInteger(status) && status >= 400 && status < 600 ? ` (HTTP ${status})` : '');
        // Keep the diagnostic ID, but prefer an actionable message for known
        // Queue errors over the shared category inferred from the HTTP status.
        const details = Object.hasOwn(messages, code) ? { errorId: data.error?.errorId ?? data.errorId } : data;
        return window.SuiteAdminUI?.failure?.(details, error, message) || message;
    }
    const accountKey = id => id.replaceAll('-', '').toLowerCase();
    function commandId() {
        // getRandomValues is also available on Jellyfin servers using plain HTTP.
        const bytes = crypto.getRandomValues(new Uint8Array(16));
        bytes[6] = (bytes[6] & 15) | 64;
        bytes[8] = (bytes[8] & 63) | 128;
        const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
        return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
    }
    async function responseCode(error) {
        const data = error?.responseJSON ?? error?.data ?? await error?.clone?.().json().catch(() => null) ?? error;
        return data?.code ?? data?.Code;
    }
    function mergeDraft(base, draft, saved, lists) {
        const conflicts = [];
        const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
        function choose(before, edited, current, label) {
            if (same(edited, before)) return current;
            if (same(current, before) || same(current, edited)) return edited;
            conflicts.push(label);
            return edited;
        }
        const result = {};
        for (const key of Object.keys(draft)) {
            const label = lists[key];
            if (!label || ![base[key], draft[key], saved[key]].every(Array.isArray)) {
                result[key] = choose(base[key], draft[key], saved[key], label || key);
                continue;
            }
            const [before, edited, current] = [base[key], draft[key], saved[key]].map(items => new Map(items.map(item => [item.id, item])));
            const ids = new Set([...current.keys(), ...edited.keys()]);
            result[key] = [...ids].map(id => choose(before.get(id), edited.get(id), current.get(id),
                edited.get(id)?.name || current.get(id)?.name || label)).filter(item => item !== undefined);
        }
        return { result, conflicts };
    }
    // Jellyfin can destroy and recreate configuration pages during native navigation.
    // Retain only editor data, in memory, for the exact current sign-in.
    const editorDraft = window.DeletionRequestsUI?.editorDraft ?? (() => {
        const drafts = new Map();
        let session;
        function checkSession() {
            const current = window.ApiClient?.accessToken?.();
            if (current !== session) { drafts.clear(); session = current; }
        }
        window.addEventListener('storage', checkSession);
        window.addEventListener('hashchange', checkSession);
        return function draft(name, owner, value) {
            checkSession();
            if (!session || owner !== session) return;
            if (value === null) drafts.delete(name);
            else if (value !== undefined) drafts.set(name, value);
            return drafts.get(name);
        };
    })();
    function reveal(target) {
        if (!target?.isConnected || target.closest('[hidden]')) return;
        target.focus({ preventScroll: true });
        const reducedMotion = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
        target.scrollIntoView?.({ block: 'nearest', inline: 'nearest', behavior: reducedMotion ? 'instant' : 'smooth' });
    }
    window.DeletionRequestsUI = { confirm: (message, options) => modal(message, { ...options, confirm: true }), prompt: (message, value) => modal(message, { input: true, value }), chooseAccounts: accounts => modal('Choose the accounts to include.', { title: 'Choose accounts', accounts }), review: (title, content, actions, status) => modal('', { title, review: { content, actions, status } }), failure, responseCode, mergeDraft, commandId, editorDraft, reveal };
    for (const event of ['viewhide', 'viewdestroy', 'pagehide']) page.addEventListener(event, () => pendingDialog?.());
    window.addEventListener('hashchange', () => pendingDialog?.());
    window.addEventListener('storage', () => pendingDialog?.());
    page.addEventListener('dq-section', event => {
        pendingDialog?.();
    });
    const nav = page?.querySelector('[data-workspace-nav]'); if (!nav || nav.dataset.bound) return; nav.dataset.bound = 'true';
    const tabs = [...nav.querySelectorAll('[data-workspace-tab]')], panels = [...page.querySelectorAll('[data-workspace-panel]')];
    const diagnosticPanel=page.querySelector('[data-dq-diagnostics]');let disposeDiagnostics,diagnosticsSelected=false;
    const syncDiagnostics=()=>{
        if(!diagnosticPanel)return;
        if(diagnosticsSelected)disposeDiagnostics??=window.SuiteAdminUI?.mountDiagnostics(diagnosticPanel,'deletion-queue');
        diagnosticPanel.dispatchEvent(new Event(diagnosticsSelected?'suite-diagnostics-show':'suite-diagnostics-hide'));
    };
    page.addEventListener('viewshow',syncDiagnostics);
    page.addEventListener('viewhide',()=>diagnosticPanel?.dispatchEvent(new Event('suite-diagnostics-hide')));
    page.addEventListener('viewdestroy',()=>{disposeDiagnostics?.();disposeDiagnostics=undefined;});
    nav.setAttribute('role', 'tablist');
    let editor = 'rules';
    function showEditor(kind) {
        const manual = page.querySelector('[data-manual-settings]');
        if (!manual) return;
        editor = kind;
        manual.hidden = kind !== 'manual';
        page.querySelector('[data-rule-settings]').hidden = !manual.hidden;
        for (const button of page.querySelectorAll('[data-editor]'))
            button.setAttribute('aria-pressed', String(button.dataset.editor === kind));
        page.dispatchEvent(new CustomEvent('dq-section', { detail: { section: kind } }));
    }
    for (const button of page.querySelectorAll('[data-editor]'))
        button.addEventListener('click', () => showEditor(button.dataset.editor));
    page.addEventListener('dq-select-editor', event => showEditor(event.detail));
    function select(tab, focus) {
        if (focus) tab.focus({ preventScroll: true });
        if (tab.getAttribute('aria-selected') === 'true') return;
        for (const item of tabs) { const selected = item === tab; item.setAttribute('aria-selected', String(selected)); item.tabIndex = selected ? 0 : -1; }
        for (const panel of panels) panel.hidden = panel.dataset.workspacePanel !== tab.dataset.workspaceTab;
        const routes = page.querySelector('[data-rule-overview]');
        if (routes) routes.hidden = !['rules','manual'].includes(tab.dataset.workspaceTab);
        diagnosticsSelected=tab.dataset.workspaceTab==='diagnostics';syncDiagnostics();
        if (tab.dataset.workspaceTab === 'rules' && page.querySelector('[data-manual-settings]')) return showEditor(editor);
        // Section changes are not page navigation: preserve drafts, requests and
        // secret cleanup lifecycle instead of firing Jellyfin viewhide/hashchange.
        page.dispatchEvent(new CustomEvent('dq-section', { detail: { section: tab.dataset.workspaceTab } }));
    }
    for (const tab of tabs) {
        const panel = panels.find(p => p.dataset.workspacePanel === tab.dataset.workspaceTab); if (!panel) { tab.disabled = true; continue; }
        tab.id = 'dq-tab-' + tab.dataset.workspaceTab; panel.id = 'dq-panel-' + tab.dataset.workspaceTab;
        tab.className = 'emby-button button-flat';
        tab.setAttribute('role', 'tab'); tab.setAttribute('aria-controls', panel.id); panel.setAttribute('role', 'tabpanel'); panel.setAttribute('aria-labelledby', tab.id);
        tab.addEventListener('click', () => select(tab, false));
        tab.addEventListener('keydown', event => { const i = tabs.indexOf(tab); const target = event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : event.key === 'ArrowRight' ? (i + 1) % tabs.length : event.key === 'ArrowLeft' ? (i + tabs.length - 1) % tabs.length : null; if (target !== null) { event.preventDefault(); select(tabs[target], true); } });
    }
    function openSection(section) {
        const tab = tabs.find(item => item.dataset.workspaceTab === section);
        if (!tab || tab.disabled) return;
        select(tab, false);
        reveal(tab);
    }
    for (const button of page.querySelectorAll('[data-workspace-open]')) button.addEventListener('click', () => {
        if (button.dataset.workspaceOpen === 'requests') {
            const filter = page.querySelector('#dqRequestFilter');
            if (filter.value !== 'active') {
                filter.value = 'active';
                if (tabs[0].getAttribute('aria-selected') === 'true') filter.dispatchEvent(new Event('change'));
            }
        }
        openSection(button.dataset.workspaceOpen);
    });
    page.addEventListener('dq-status', event => {
        const root = page.querySelector('[data-workspace-summary]'); if (!root) return; root.replaceChildren();
        const { activeCount, notificationsReady, removalAvailable, paused, providerConfigured } = event.detail;
        const count = page.querySelector('[data-active-requests]');
        count.hidden = !Number.isFinite(activeCount) || activeCount === 0;
        count.textContent = activeCount === 0 ? 'No active requests' : activeCount === 1 ? '1 active request' : activeCount + ' active requests';
        function notice(text, label, section) {
            const row = document.createElement('div'), action = document.createElement('button');
            row.className = 'dq-setup-notice';
            const badge = window.SuiteAdminUI?.badge?.(text, 'warning');
            action.type = 'button'; action.className = 'emby-button button-flat'; action.textContent = label;
            action.onclick = () => openSection(section);
            row.append(badge || document.createTextNode(text), action);
            root.append(row);
        }
        if (!notificationsReady) notice('New requests are paused: Notifications is unavailable', 'Check setup', 'diagnostics');
        if (!removalAvailable) notice('Automatic removal is unavailable', 'View diagnostics', 'diagnostics');
        else if (paused) notice('Removal processing paused', 'View diagnostics', 'diagnostics');
        else if (!providerConfigured) notice('No removal provider configured', 'Open connections', 'connections');
    });
    const linkedSection = () => new URLSearchParams(location.hash.split('?')[1] || '').get('deletionQueueSection');
    const openLinkedSection = () => {
        const section = linkedSection();
        if (['requests', 'connections', 'rules'].includes(section)) {
            const tab = tabs.find(item => item.dataset.workspaceTab === section && !item.disabled);
            if (tab && tab.getAttribute('aria-selected') !== 'true') select(tab, false);
            return !!tab;
        }
        return false;
    };
    page.addEventListener('viewshow', openLinkedSection);
    if (!openLinkedSection()) select(tabs[0], false);
})();
