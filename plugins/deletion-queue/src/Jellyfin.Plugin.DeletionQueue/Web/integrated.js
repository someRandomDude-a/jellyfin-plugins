(function () {
    'use strict';
    if (window.__deletionQueueWeb) return;
    window.__deletionQueueWeb = true;
    const script = document.getElementById('dq-web-client');
    if (!script) return;
    const root = new URL('../', script.src);
    const serverRoot = new URL('../', root).href.replace(/\/$/, '');
    const get = (o, name) => o?.[name] ?? o?.[name[0].toUpperCase() + name.slice(1)];
    const guid = value => /^[\da-f]{32}$|^[\da-f]{8}(-[\da-f]{4}){3}-[\da-f]{12}$/i.test(value || '') ? value : null;
    const command = () => {
        const b = crypto.getRandomValues(new Uint8Array(16)); b[6] = (b[6] & 15) | 64; b[8] = (b[8] & 63) | 128;
        const s = [...b].map(v => v.toString(16).padStart(2, '0')).join('');
        return s.slice(0, 8) + '-' + s.slice(8, 12) + '-' + s.slice(12, 16) + '-' + s.slice(16, 20) + '-' + s.slice(20);
    };
    let sessionKey = '', epoch = 0, frame = 0, notices = [], noticeProblem = '', context = null;
    let noticeRead, noticeTimer, noticeRetryAt = 0, noticeFailures = 0, lastNoticeRead = 0;
    const requests = new Set();
    const safeErrors = new WeakSet();
    const capabilities = new Map();
    const itemStates = new Map();
    let mediaReads = 0, mediaReadAfter = 0;
    const mediaWaiters = [];
    let requestsNavigation, enhancedQueue, calendarView;
    let twoFactorPending = false, authenticationBlocked = false, integration = { deviceBell: true }, linkedProposal = '';
    function session() {
        try {
            const client = window.ApiClient;
            if (!client || new URL(client.serverAddress(), location.href).href.replace(/\/$/, '') !== serverRoot) return null;
            const token = client.accessToken(), user = client.getCurrentUserId();
            return token && guid(user) ? { token, user, key: token + '|' + user } : null;
        } catch { return null; }
    }
    function node(tag, text, cls) {
        const n = document.createElement(tag); if (text !== undefined) n.textContent = text; if (cls) n.className = cls; return n;
    }
    function resetPrivate() {
        epoch++; notices = []; noticeProblem = ''; context = null; capabilities.clear(); itemStates.clear();
        clearTimeout(noticeTimer); noticeTimer = undefined; noticeRead = undefined;
        noticeRetryAt = lastNoticeRead = noticeFailures = 0;
        mediaReadAfter = 0;
        finishRequestsNavigation();
        closeEnhancedQueue();
        closeCalendar();
        twoFactorPending = authenticationBlocked = false; integration = { deviceBell: true }; linkedProposal = '';
        requests.forEach(c => c.abort()); requests.clear();
        document.querySelectorAll('.dq-web-owned').forEach(n => { if (n.open) n.close(); n.remove(); });
    }
    function syncSession(current = session()) {
        const key = current?.key || '';
        if (key !== sessionKey) {
            resetPrivate(); sessionKey = key;
        }
        return Boolean(key);
    }
    async function api(path, method = 'GET', body, signal) {
        const s = session();
        syncSession(s);
        const requestEpoch = epoch;
        if (!s) throw new Error('Sign in to this Jellyfin server first.');
        const controller = new AbortController(); requests.add(controller);
        const cancel = () => controller.abort();
        if (signal?.aborted) cancel();
        else signal?.addEventListener('abort', cancel, { once: true });
        const timeout = setTimeout(() => controller.abort(), 15000);
        try {
            const response = await fetch(new URL(path, root), { method, cache: 'no-store', credentials: 'omit', signal: controller.signal,
                headers: { Authorization: 'MediaBrowser Token="' + encodeURIComponent(s.token) + '"', ...(body ? { 'Content-Type': 'application/json' } : {}) },
                body: body ? JSON.stringify(body) : undefined });
            if (requestEpoch !== epoch || session()?.key !== s.key) { syncSession(); throw new Error('Session changed. Reopen this action.'); }
            if (!response.ok) {
                let data; try { data = await response.json(); } catch { /* Never render upstream error prose. */ }
                if (requestEpoch !== epoch || session()?.key !== s.key || controller.signal.aborted) throw new Error('Request no longer active.');
                if ((response.status === 401 || response.status === 403) && get(data, 'twoFactorRequired') === true) {
                    resetPrivate(); twoFactorPending = true; schedule();
                    throw new Error('Complete 2FA to see notifications.');
                }
                if (response.status === 401) { resetPrivate(); authenticationBlocked = true; schedule(); }
                const code = get(data, 'code');
                const messages={authorization:'You do not have permission to perform this action.',authentication:'Your session needs attention. Sign in through Jellyfin to continue.',validation:'Some details are invalid. Check your entries and try again.',expired:'This item or link is unavailable or has expired.',changed:'This item changed. Refresh and review it before trying again.',rate_limited:'Too many attempts. Please wait before trying again.',unavailable:'This service is currently unavailable. Contact an administrator if the problem continues.',action_unavailable:'This action is unavailable for this item. Contact an administrator if you need help.',uncertain:'We could not confirm the result. Check the current state or contact an administrator before trying again.'};
                const legacyNature=new Map([['ProposalNotPermitted','authorization'],['SeerrNotConfigured','unavailable'],['NotificationsRequired','unavailable'],['UpstreamUnavailable','unavailable'],['IntegrityUnavailable','unavailable'],['TargetUnavailable','action_unavailable'],['TargetEditionUnverified','action_unavailable'],['SeerrTargetNotManaged','action_unavailable'],['SeerrServerAssociationUnverified','action_unavailable']]);
                const nature=get(get(data,'error'),'nature')||get(data,'nature')||legacyNature.get(code);const generic=(Object.hasOwn(messages,nature)?messages[nature]:null)||(response.status===403?messages.authorization:response.status===401?messages.authentication:response.status===409?messages.changed:response.status===429?messages.rate_limited:response.status>=500?messages.unavailable:'This action is unavailable. Contact an administrator if the problem continues.');
                const id=get(data,'errorId')||get(get(data,'error'),'errorId')||response.headers?.get?.('X-Suite-Error-Id');
                 const details = new Map(Object.entries({
                     TargetUnavailable: 'This media item is missing or is not accessible to your account. Refresh the library page and select an accessible movie or series.',
                     HistoricalTargetReviewRequired: 'An older request covers this media. The owner can withdraw it if no removal was attempted. An uncertain attempt must be reviewed, not repeated.',
                     HistoricalKeepActive: 'A Keep decision from an older request still applies. Try again after it expires.'
                 }));
                 const detail = details.get(code) || generic;
                const failure = new Error(detail+(typeof id==='string'&&/^[a-f0-9-]{36}$/i.test(id)?' Error ID: '+id:'')); failure.code = code; failure.status = response.status;
                const retryAfter = Number(response.headers?.get?.('Retry-After'));
                if (response.status === 429) failure.retryAfter = Number.isFinite(retryAfter) && retryAfter > 0 ? Math.min(retryAfter, 300) * 1000 : 30000;
                safeErrors.add(failure);throw failure;
            }
            if (path === 'me/notices') noticeProblem = response.headers.get('X-DeletionQueue-Notice-Delivery') === 'incomplete'
                ? 'Notification delivery is incomplete. Check Deletion Requests for updates.' : '';
            const result = response.status === 204 ? undefined : await response.json();
            if (requestEpoch !== epoch || session()?.key !== s.key) { syncSession(); throw new Error('Session changed.'); }
            return result;
        } finally { clearTimeout(timeout); signal?.removeEventListener('abort', cancel); requests.delete(controller); }
    }
    function button(label, action, cls = 'emby-button raised') {
        const b = node('button', label, cls); b.type = 'button';
        const generation = epoch;
        b.addEventListener('click', async e => {
            e.preventDefault(); e.stopPropagation();
            if (!syncSession() || generation !== epoch) return;
            b.disabled = true;
            try { await action(); } catch (err) { showError(err, b.closest('dialog')); } finally { b.disabled = false; }
        });
        return b;
    }
    function dialog(title) {
        window.dispatchEvent(new Event('suite-notification-dismiss'));
        // One plugin modal at a time; the native element supplies focus trapping and Escape dismissal.
        document.querySelectorAll('dialog.dq-web-owned').forEach(d => { d.close(); d.remove(); });
        const d = node('dialog', undefined, 'dialog dq-panel dq-web-owned');
        const h = node('h2', title); h.id = 'dq-panel-title'; d.setAttribute('aria-labelledby', h.id);
        const header = node('div', undefined, 'formDialogHeader');
        header.append(h, button('Close', () => d.close(), 'emby-button button-flat dq-close'));
        const content = node('div', undefined, 'formDialogContent dq-panel-content');
        const error = node('p', '', 'dq-error'); error.setAttribute('role', 'alert');
        d.append(header, error, content); document.body.append(d);
        const focus = document.activeElement;
        let outside = false;
        const backdrop = event => { const r = d.getBoundingClientRect(); return event.target === d && (event.clientX < r.left || event.clientX > r.right || event.clientY < r.top || event.clientY > r.bottom); };
        d.addEventListener('pointerdown', event => { outside = event.button === 0 && backdrop(event); });
        d.addEventListener('pointercancel', () => { outside = false; });
        d.addEventListener('click', event => { if (outside && backdrop(event)) d.close(); outside = false; });
        d.addEventListener('close', () => { d.remove(); if (focus?.isConnected) focus.focus(); });
        d.showModal(); return { d, content, generation: epoch };
    }
    function showError(error, d) {
        if (twoFactorPending) return;
        if (!syncSession()) return;
        const message=error&&safeErrors.has(error)?error.message:'We could not confirm the result. Check the current state or contact an administrator before trying again.';
        if (!d?.isConnected) {
            const panel = dialog('Removal request'); panel.content.append(node('p', message));
            return;
        }
        d.querySelector('.dq-error').textContent = message;
    }
    function confirmModal(message) {
        const panel = dialog('Confirm request change'); panel.content.append(node('p', message));
        return new Promise(resolve => {
            let accepted = false;
            panel.content.append(button('Undo request', () => { accepted = alive(panel); panel.d.close(); }, 'emby-button raised button-submit'));
            panel.d.addEventListener('close', () => resolve(accepted && panel.generation === epoch), { once: true });
        });
    }
    const alive = panel => panel.d.isConnected && panel.generation === epoch && syncSession();
    function explanation(content) {
        const help = node('details', undefined, 'dq-schedule');
        help.append(node('summary', 'Consent required · minimum 2-day delay'),
            node('p', 'Recent viewers must allow removal. New activity requires fresh approval. Seerr request history is retained.'));
        content.append(help);
    }
    function removalPanel() {
        const panel = dialog('Request removal');
        const route = location.href;
        const reads = new AbortController();
        panel.d.dataset.dqRemovalRoute = route;
        panel.d.addEventListener('close', () => reads.abort(), { once: true });
        panel.signal = reads.signal;
        panel.current = () => panel.d.open && alive(panel) && route === location.href;
        return panel;
    }
    function seasonArtwork(choice) {
        const artwork = node('span', undefined, 'dq-season-art');
        artwork.setAttribute('aria-hidden', 'true');
        artwork.append(node('span', 'tv', 'material-icons'));
        if (choice.imageType === 'Primary' || choice.imageType === 'Thumb') {
            const image = node('img');
            image.alt = '';
            image.loading = 'lazy';
            image.decoding = 'async';
            image.addEventListener('load', () => { artwork.dataset.loaded = 'true'; }, { once: true });
            image.addEventListener('error', () => image.remove(), { once: true });
            image.src = serverRoot + '/Items/' + choice.itemId + '/Images/' + choice.imageType + '?maxWidth=320&maxHeight=240';
            artwork.append(image);
        }
        return artwork;
    }
    function choiceList(panel, legend, choices, wholeSeries) {
        const fields = node('fieldset', undefined, 'dq-scope-choices');
        fields.append(node('legend', wholeSeries ? 'Individual seasons' : legend));
        const rows = node('div', undefined, wholeSeries ? 'dq-season-grid' : undefined);
        fields.append(rows);
        const name = 'dq-choice-' + command();
        const confirmation = proposalConfirmation(panel, 200);
        const select = confirmation.select;
        const whole = node('input'); whole.type = 'checkbox';
        for (const choice of choices) {
            const row = node('label', undefined, wholeSeries ? 'dq-scope-choice dq-season-choice' : 'dq-scope-choice');
            const control = node('input'); control.type = 'radio'; control.name = name;
            control.addEventListener('change', () => { whole.checked = false; select(choice); });
            const copy = node('span', undefined, 'dq-choice-copy');
            copy.append(node('strong', choice.label));
            if (choice.existing) copy.append(node('span', 'Request in progress', 'dq-choice-status'));
            const marker = wholeSeries ? node('span', 'check', 'dq-season-selected material-icons') :
                node('span', undefined, 'dq-scope-marker');
            marker.setAttribute('aria-hidden', 'true');
            row.append(control, marker, copy);
            if (wholeSeries) row.append(seasonArtwork(choice));
            rows.append(row);
        }
        if (!wholeSeries) {
            panel.content.replaceChildren(fields, confirmation.content);
            fields.querySelector('input')?.focus();
            return;
        }
        const allSeasons = node('label', undefined, 'dq-whole-choice');
        const allCopy = node('span', undefined, 'dq-choice-copy');
        allCopy.append(node('strong', 'Whole series'), node('span', wholeSeries.existing ? 'Request in progress' : 'Include every season', 'dq-choice-status'));
        whole.setAttribute('role', 'switch');
        const slider = node('span', undefined, 'dq-whole-slider'); slider.setAttribute('aria-hidden', 'true');
        allSeasons.append(whole, slider, allCopy);
        whole.addEventListener('change', () => {
            const activeSeason = fields.querySelector('input:checked');
            if (activeSeason) activeSeason.checked = false;
            select(whole.checked ? wholeSeries : null);
        });
        const title = node('h3', legend, 'dq-scope-title');
        panel.content.replaceChildren(title, allSeasons);
        if (choices.length) panel.content.append(fields);
        panel.content.append(confirmation.content);
        whole.focus();
    }
    async function chooseRemoval(itemId) {
        const panel = removalPanel();
        panel.content.append(node('p', 'Loading removal options…'));
        try {
            const result = await api('targets/items/' + itemId + '/removal-choices', 'GET', undefined, panel.signal);
            if (!panel.current()) return;
            const choices = (get(result, 'choices') || []).map(option => {
                const number = get(option, 'seasonNumber'), existing = guid(get(option, 'proposalId'));
                return { itemId: guid(get(option, 'itemId')), existing, number, imageType: get(option, 'imageType'),
                    label: number === 0 ? 'Specials (Season 0)' : 'Season ' + number };
            }).filter(option => option.itemId);
            if (choices.length) choiceList(panel, get(result, 'title') || 'Choose what to remove',
                choices.filter(option => option.number != null), choices.find(option => option.number == null));
            else panel.content.replaceChildren(node('p', 'No removal options are available.'));
        } catch (err) {
            if (!panel.current()) return;
            panel.content.replaceChildren(button('Try again', () => chooseRemoval(itemId)));
            showError(err, panel.d);
        }
    }
    function proposalConfirmation(panel, delay = 0) {
        const content = node('div', undefined, 'dq-confirm-selection');
        const message = node('p'); message.setAttribute('role', 'status');
        const details = node('div');
        let selected, ready, timer, read;
        const confirm = button('Confirm', () => {
            if (ready && content.isConnected && panel.current()) return ready();
        });
        const retry = button('Try again', () => select(selected), 'emby-button button-flat');
        confirm.disabled = true; retry.hidden = true;
        content.append(message, details, confirm, retry);
        const cancel = () => { clearTimeout(timer); read?.abort(); };
        panel.signal.addEventListener('abort', cancel, { once: true });
        function select(choice) {
            cancel();
            selected = choice;
            ready = undefined;
            confirm.textContent = 'Confirm';
            confirm.disabled = true;
            retry.hidden = true;
            message.textContent = '';
            details.replaceChildren();
            panel.d.querySelector('.dq-error').textContent = '';
            if (!choice) return;
            if (choice.existing) {
                message.textContent = 'A removal request is already in progress.';
                confirm.textContent = 'Open request';
                confirm.disabled = false;
                ready = () => proposal(choice.existing);
                return;
            }
            message.textContent = 'Checking this selection…';
            const check = read = new AbortController();
            if (delay) timer = setTimeout(() => void verify(choice, check.signal), delay);
            else void verify(choice, check.signal);
        }
        async function verify(choice, signal) {
            if (signal.aborted || !panel.current()) return;
            try {
                const preview = await api(choice.selection ? 'targets/preview' : 'targets/items/' + choice.itemId + '/preview',
                    'POST', choice.selection || {}, signal);
                if (signal.aborted || !panel.current()) return;
                const selection = get(preview, 'selection'), season = get(preview, 'seasonNumber');
                const isSeries = get(preview, 'kind') === 1 || get(preview, 'kind') === 'Series';
                const requestOnly = get(preview, 'requestOnly');
                if ('number' in choice && (guid(get(selection, 'itemId'))?.replaceAll('-', '').toLowerCase() !== choice.itemId.replaceAll('-', '').toLowerCase()
                    || (season ?? null) !== (choice.number ?? null) || !isSeries || requestOnly)) {
                    const error = new Error('This selection changed. Select the target again.');
                    safeErrors.add(error); throw error;
                }
                const scope = isSeries && season == null && !requestOnly ? ' (whole series)' : '';
                const edition = get(preview, 'is4K') ? ' · 4K' : '';
                message.textContent = `${requestOnly ? 'Request decline for' : 'Request removal of'} ${get(preview, 'title')}${scope}${edition}?`;
                const handler = get(preview, 'handlerName');
                if (handler) details.append(node('p', `Rule: ${handler}`, 'dq-hint'));
                else if (!requestOnly) explanation(details);
                if (requestOnly) details.append(node('p', 'Automatic decline is unavailable. Request history is kept.', 'dq-warning'));
                else if (!get(preview, 'executionAvailable')) details.append(node('p', 'Automatic removal is unavailable for this item.', 'dq-warning'));
                confirm.disabled = false;
                ready = () => submit(preview);
            } catch (err) {
                if (signal.aborted || !panel.current()) return;
                message.textContent = '';
                retry.hidden = err.status === 403;
                showError(err, panel.d);
            }
        }
        async function submit(preview) {
            ready = undefined;
            panel.content.replaceChildren(node('p', 'Submitting request…'));
            try {
                const p = await api('proposals', 'POST', { commandId: command(), selection: get(preview, 'selection'),
                    fingerprint: get(preview, 'fingerprint'), snapshot: get(preview, 'snapshot') });
                if (panel.current()) {
                    const feedback = node('p', get(preview, 'requestOnly') ? 'Decline requested.' : 'Removal requested.');
                    feedback.setAttribute('role', 'status');
                    panel.content.replaceChildren(feedback, button('View requests', () => queue('active', get(p, 'id'))));
                    panel.d.querySelector('.dq-close').focus();
                }
                window.dispatchEvent(new Event('suite-removal-changed')); await loadNotices();
            } catch (err) {
                if (!panel.current()) return;
                panel.content.replaceChildren(button('View requests', () => queue('active')));
                showError(err, panel.d);
            }
        }
        return { content, select };
    }
    function propose(itemId) {
        const panel = removalPanel();
        const confirmation = proposalConfirmation(panel);
        panel.content.append(confirmation.content);
        confirmation.select(typeof itemId === 'object' ? { selection: itemId } : { itemId });
    }
    function statusHelp(text) {
        const wrap = node('span', undefined, 'dq-help'), control = node('button', '?', 'emby-button button-flat dq-help-button'); control.type = 'button';
        control.setAttribute('is', 'emby-button');
        const tip = node('span', text, 'dialog dq-help-text'); tip.id = 'dq-status-help-' + command(); tip.setAttribute('role', 'tooltip'); tip.hidden = true;
        control.setAttribute('aria-label', 'About removal status'); control.setAttribute('aria-describedby', tip.id); control.setAttribute('aria-expanded', 'false');
        const hide = () => { tip.hidden = true; control.setAttribute('aria-expanded', 'false'); };
        const show = () => {
            tip.hidden = false; control.setAttribute('aria-expanded', 'true'); tip.style.insetBlockStart = '100%'; tip.style.insetBlockEnd = 'auto';
            const bounds = wrap.closest('dialog')?.getBoundingClientRect();
            if (bounds && tip.getBoundingClientRect().bottom > bounds.bottom - 8) { tip.style.insetBlockStart = 'auto'; tip.style.insetBlockEnd = '100%'; }
        };
        wrap.addEventListener('mouseenter', show); wrap.addEventListener('mouseleave', () => { if (!wrap.contains(document.activeElement)) hide(); });
        control.addEventListener('focus', show); wrap.addEventListener('focusout', event => { if (!wrap.contains(event.relatedTarget)) hide(); });
        control.addEventListener('click', event => { event.preventDefault(); event.stopPropagation(); show(); });
        wrap.addEventListener('keydown', event => { if (event.key === 'Escape' && !tip.hidden) { hide(); event.preventDefault(); event.stopPropagation(); control.focus(); hide(); } });
        wrap.append(control, tip); return wrap;
    }
    function date(value) { const at = value ? new Date(value) : null; return at && Number.isFinite(at.getTime()) ? at : null; }
    function renderTimeline(p, content) {
        if(window.DeletionQueueTimeline?.render(p,content))return;
        const original = get(p, 'timeline') || [{ key: 'requested', label: 'Check permission', state: 'complete', at: get(p, 'createdAt') }];
        const crossedDelay = ['Ready', 'Claimed', 'Uncertain', 'FilesDeleted', 'Completed'].includes(get(p, 'status'));
        const terminal = ['Completed', 'Cancelled', 'Expired'].includes(get(p, 'status'));
        const checks = original.find(point => get(point, 'key') === 'checks');
        const checkpoints = original.filter(point => {
            const key = get(point, 'key');
            if (key === 'confirmed') return false;
            if (key === 'removing') return crossedDelay || date(get(point, 'at'));
            if (key === 'closed') return crossedDelay || terminal || date(get(point, 'at'));
            if (key === 'approval') return get(point, 'state') !== 'pending' || get(checks, 'state') === 'complete';
            return true;
        }).map(point => {
            const key = get(point, 'key');
            if (key === 'closed' && terminal) return { ...point, state: get(p, 'status') === 'Completed' ? 'complete' : 'cancelled', label: get(p, 'status') === 'Completed' ? 'Completed' : get(p, 'status'), at: get(point, 'at') || get(p, 'closedAt') || get(original.find(step => get(step, 'key') === 'confirmed'), 'at') };
            if (key === 'closed' && !['Cancelled', 'Expired'].includes(get(p, 'status'))) return { ...point, label: 'Confirm removal & completed', at: get(point, 'at') || get(original.find(step => get(step, 'key') === 'confirmed'), 'at') };
            if (key === 'checks' && !['Inactive', 'Consent and activity'].includes(get(point, 'label'))) return { ...point, label: 'Consent and activity' };
            if (key === 'requested') {
                const requestedAt = date(get(point, 'at')), checkedAt = date(get(checks, 'at')) || date(get(p, 'evaluatedAt'));
                if (requestedAt && checkedAt && Math.abs(checkedAt - requestedAt) < 86400000) return { ...point, label: 'Check permission' };
            }
            return point;
        });
        if (!checkpoints.length) return;
        const timeline = node('div', undefined, 'dq-timeline'); timeline.setAttribute('aria-label', 'Removal request timeline'); timeline.tabIndex = 0;
        const dated = checkpoints.map((point, index) => ({ point, index })).filter(({ point }) => date(get(point, 'at')));
        const evaluated = date(get(p, 'evaluatedAt'));
        const ended = ['Completed', 'Cancelled', 'Expired'].includes(get(p, 'status'));
        const stopped = checkpoints.find(point => get(point, 'state') === 'cancelled');
        const end = date(get(checkpoints.find(point => get(point, 'key') === 'closed'), 'at')) || date(get(stopped, 'at'));
        const now = ended ? end : evaluated;
        const dates = dated.map(({ point }) => date(get(point, 'at')).getTime());
        const start = dates.length ? Math.min(...dates) : 0, finish = dates.length ? Math.max(...dates) : start;
        const last = Math.max(1, checkpoints.length - 1);
        const low = dated.length ? dated[0].index / last * 100 : 0, high = dated.length ? dated[dated.length - 1].index / last * 100 : 100;
        const position = at => finish === start ? low : Math.max(low, Math.min(high, low + (at - start) / (finish - start) * (high - low)));
        const positions = checkpoints.map(point => date(get(point, 'at')) ? position(date(get(point, 'at')).getTime()) : null);
        // Keep stage order even when a cancelled request retains an abandoned future date.
        let previous = 0; positions.forEach((x, i) => { if (x !== null) { positions[i] = Math.max(previous, x); previous = positions[i]; } });
        if (positions[0] === null) positions[0] = 0;
        if (positions[last] === null) positions[last] = 100;
        for (let left = 0; left < positions.length - 1;) {
            let right = left + 1; while (right < positions.length && positions[right] === null) right++;
            for (let i = left + 1; i < right; i++) positions[i] = positions[left] + (positions[right] - positions[left]) * (i - left) / (right - left);
            left = right;
        }
        const track = node('div', undefined, 'dq-time-track');
        const datedNodes = node('ol', undefined, 'dq-dated-nodes'); datedNodes.setAttribute('aria-label', 'Recorded and scheduled dates'); track.append(datedNodes);
        const occupied = [];
        const icons = { requested: 'verified_user', checks: 'fact_check', approval: 'call_split', delay: 'hourglass_top', removing: 'auto_delete', closed: 'task_alt' };
        for (const [index, point] of checkpoints.entries()) {
            const step = node('li'); step.dataset.state = get(point, 'state'); step.dataset.checkpoint = get(point, 'key');
            if (['current', 'cancelled'].includes(get(point, 'state'))) step.setAttribute('aria-current', 'step');
            const glyph = node('span', get(point, 'state') === 'cancelled' ? 'cancel' : icons[get(point, 'key')] || 'radio_button_unchecked', 'material-icons dq-checkpoint-icon'); glyph.setAttribute('aria-hidden', 'true'); step.append(glyph);
            step.append(node('span', get(point, 'label'), 'dq-checkpoint-label'));
            if (get(point, 'key') === 'approval') {
                const fork = node('div', undefined, 'dq-approval-fork');
                const decision = get(point, 'decision');
                fork.append(node('span', 'Yes → Safety delay', decision === 'approved' ? 'dq-branch-selected' : ''), node('span', decision === 'expired' ? 'Timed out → Cancelled' : 'Denied → Cancelled', ['denied', 'expired'].includes(decision) ? 'dq-branch-selected' : ''));
                step.append(fork);
            }
            const at = date(get(point, 'at'));
            {
                const x = positions[index]; let lane = 0;
                const spacing = checkpoints.some(step => get(step, 'key') === 'approval') ? 32 : 22;
                while (occupied.some(previous => previous.lane === lane && Math.abs(previous.x - x) < spacing)) lane++;
                occupied.push({ x, lane }); step.style.setProperty('--dq-position', x + '%'); step.style.setProperty('--dq-lane', lane);
                step.tabIndex = 0;
                if (at) {
                    const days = Math.round((at - (evaluated || new Date())) / 86400000);
                    const time = node('time', index === 0 ? at.toLocaleDateString() : ended && get(point,'key')!=='closed' && ['cancelled','stopped','pending'].includes(get(point,'state')) ? 'Stopped' : days === 0 ? 'Today' : days > 0 ? 'In ' + days + ' days' : Math.abs(days) + ' days ago');
                    time.dateTime = at.toISOString(); time.title = (get(point,'dateLabel') ? get(point,'dateLabel')+' · ' : '')+at.toLocaleString(); step.title = time.title;
                    const relative = time.textContent;
                    const showDate = () => { time.textContent = at.toLocaleString(); }, hideDate = () => { time.textContent = relative; };
                    step.addEventListener('mouseenter', showDate); step.addEventListener('mouseleave', hideDate); step.addEventListener('focus', showDate); step.addEventListener('blur', hideDate);step.append(time);
                } else step.append(node('span', get(point, 'state') === 'cancelled' ? 'Complete' : ended ? 'Stopped' : get(point, 'state') === 'current' ? 'Pending' : get(point, 'state') === 'complete' ? 'Complete' : 'Pending', 'dq-checkpoint-date'));
                datedNodes.append(step);
            }
        }
        track.style.setProperty('--dq-lanes', Math.max(1, ...occupied.map(point => point.lane + 1)));
        {
            timeline.append(track);
            let pendingIndex = checkpoints.findIndex(point => get(point, 'state') === 'current');
            if (pendingIndex < 0) pendingIndex = checkpoints.findIndex(point => get(point, 'state') === 'pending');
            const followStage = !ended && pendingIndex >= 0 && (!now || dated.length < 2 || finish === start || !date(get(checkpoints[pendingIndex], 'at')));
            const markerPosition = ended ? 100 : followStage ? positions[pendingIndex] : now ? position(now.getTime()) : null;
            const completedIndex = checkpoints.reduce((last,point,index)=>['complete','cancelled'].includes(get(point,'state'))?index:last,0);
            const progress = ended ? 100 : markerPosition ?? positions[completedIndex];
            const travelled = node('div',undefined,'dq-travelled');travelled.style.width=progress+'%';travelled.dataset.cancelled=String(ended&&get(p,'status')!=='Completed');track.append(travelled);
            if (markerPosition !== null && (followStage || Math.abs(markerPosition - positions[0]) >= 8)) {
                const completed = get(p, 'status') === 'Completed';
                const marker = node('div', undefined, 'dq-media-marker'); marker.dataset.stopped = String(ended && !completed); marker.dataset.completed = String(completed); marker.style.setProperty('--dq-position', markerPosition + '%');
                if (followStage) { marker.dataset.checkpoint = get(checkpoints[pendingIndex], 'key'); marker.style.setProperty('--dq-marker-lane', occupied[pendingIndex].lane); }
                const closedIndex = checkpoints.findIndex(point => get(point, 'key') === 'closed');
                if (ended && closedIndex >= 0 && Math.abs(markerPosition - positions[closedIndex]) < 8) { marker.dataset.checkpoint = 'closed'; marker.style.setProperty('--dq-marker-lane', occupied[closedIndex].lane); }
                marker.title = followStage ? 'Now · ' + get(checkpoints[pendingIndex], 'label') : (ended ? 'Request ended · ' : 'Current date · ') + (now ? now.toLocaleDateString() : 'Date not recorded'); marker.setAttribute('aria-label', marker.title); track.append(marker);
            }
        }
        const closed = get(p, 'closureExplanation');
        if (closed) timeline.setAttribute('aria-description', closed);
        content.append(timeline);
        const centerMarker = () => {
            const marker = timeline.querySelector('.dq-media-marker');
            if (!timeline.isConnected || !marker || !timeline.clientWidth) return;
            const box = marker.getBoundingClientRect(), viewport = timeline.getBoundingClientRect();
            timeline.scrollLeft += box.left - viewport.left - timeline.clientWidth / 2 + box.width / 2;
        };
        requestAnimationFrame(centerMarker);
        if (typeof ResizeObserver === 'function') {
            let width = timeline.clientWidth;
            const observer = new ResizeObserver(() => {
                if (!timeline.isConnected) { observer.disconnect(); return; }
                if (timeline.clientWidth !== width) { width = timeline.clientWidth; centerMarker(); }
            });
            observer.observe(timeline);
        }
    }
    function renderProposal(p, content,onDecision, approvalView = false) {
        const id = get(p, 'id'), status = get(p, 'status'), revision = get(p, 'revision');
        const heading = node('div', undefined, 'dq-request-heading');
        const label = get(p, 'statusLabel') || ({ Blocked: 'Blocked', Waiting: 'Waiting', Ready: 'Ready for removal', Claimed: 'Removing', Uncertain: 'Needs review', FilesDeleted: 'Removal confirmed', Completed: 'Completed', Cancelled: 'Cancelled', Expired: 'Expired' })[status] || 'Pending checks';
        const help = get(p, 'statusHelp') || ({ ActivityCoverageIncomplete: 'Viewing-activity checks are not complete yet.', ConsentRequired: 'Required consent is missing or no longer current.', AdministratorApprovalRequired: 'Administrator approval is required.', DelayRequired: 'The safety delay must pass before removal.', RequestExpired: 'This request was not accepted within 30 days.', AdministratorDenied: 'This request was denied and closed.' })[get(p, 'reason')] || 'Removal is waiting for safety checks. No removal time is confirmed.';
        const badge = node('span', label, 'dq-status'); badge.dataset.status = status;
        const glyph = node('span', undefined, 'dq-status-glyph');
        glyph.setAttribute('aria-hidden', 'true');
        glyph.dataset.symbol = ({Blocked:'!', Waiting:'◷', Ready:'✓', Claimed:'◷', Uncertain:'!', FilesDeleted:'✓', Completed:'✓', Cancelled:'×', Expired:'–'})[status] || '•';
        badge.prepend(glyph);
        heading.append(node('h3', get(p, 'title')), badge, statusHelp(get(p,'closureExplanation') || help)); content.append(heading);
        const reasons={ConsentRequired:'Waiting for consent.',AdministratorApprovalRequired:'Waiting for approval.',ActivityCoverageIncomplete:'Waiting for verified history.',VerificationUnavailable:'Verification unavailable.',PlaybackActive:'Waiting for playback to stop.',Suspended:'Removal paused.',ClockUnverified:'Waiting for timing checks.',OwnerNotAuthorized:'Access review needed.',AutomaticRuleVerificationRequired:'Waiting for rule verification.',TargetVerificationRequired:'Waiting for media verification.',LocalCheckpointRequired:'Waiting for storage verification.',SeerrDelegationRequired:'Removal service unavailable.',DelayRequired:'Waiting for the safety delay.'};
        const reason = reasons[get(p,'reason')];
        if (reason && !(approvalView && get(p,'reason') === 'AdministratorApprovalRequired')) content.append(node('p',reason,'dq-check-explanation'));
        if(!approvalView && get(p,'checkRefreshHelp')){
            const checked=date(get(p,'lastCheckedAt'));
            const hint=node('p',checked?'Last checked: '+checked.toLocaleString():'Not checked yet.','dq-hint');hint.append(statusHelp(get(p,'checkRefreshHelp')));content.append(hint);
        }
        const badges=node('div',undefined,'dq-request-badges');
        for (const [key, title] of [['requesterLabel','Requester'],['consentStatus','Consent'],['activityStatus','Activity']]) {
            const value = get(p,key);
            if (!value) continue;
            const chip = node('span', `${title}: ${value}`, 'dq-request-badge');
            chip.dataset.kind = key;
            chip.dataset.state = ['Allowed','Not needed','Inactive'].includes(value) ? 'complete' : ['Kept','Playing'].includes(value) ? 'blocked' : value === 'Awaiting consent' ? 'waiting' : 'neutral';
            badges.append(chip);
        }
        if (badges.children.length) content.append(badges);
        if (!approvalView && get(p, 'stage') && get(p, 'stage') !== 'History') content.append(node('span', get(p, 'stage'), 'dq-stage'));
        const scheduled = date(get(p, 'scheduledFor'));
        if (scheduled && !['Completed','Cancelled','Expired'].includes(status)) { const days=Math.ceil((scheduled-(date(get(p,'evaluatedAt'))||new Date()))/86400000);const summary=node('p',days>0?'Earliest removal in '+days+' days':'Safety delay elapsed','dq-schedule');summary.title=scheduled.toLocaleString();content.append(summary); }
        else if (!approvalView && get(p, 'reason') !== 'RemovalIncomplete' && !['Claimed', 'Uncertain', 'FilesDeleted', 'Completed', 'Cancelled', 'Expired'].includes(status)) content.append(node('p', 'Not scheduled yet', 'dq-hint'));
        const answer = get(p, 'ownAnswer');
        const rejectionUntil = date(get(p, 'ownRejectionUntil'));
        if (rejectionUntil) content.append(node('p', 'Your Keep blocks removal until '+rejectionUntil.toLocaleString()+' or your next activity on this media. New activity uses normal consent and safety-delay protection.'));
        if (!['Claimed', 'Uncertain', 'FilesDeleted', 'Completed', 'Cancelled', 'Expired'].includes(status)) {
            const actions = node('div', undefined, 'dq-actions');
            if(get(p,'canApprove'))for(const [label,approved]of [['Approve deletion',true],['Deny request',false]])actions.append(button(label,async()=>{
                await api('admin/proposals/'+id+(approved?'/approval':'/deny'),'POST',{commandId:command(),revision,snapshot:get(p,'administratorApprovalSnapshot'),approved});
                if(onDecision)await onDecision();window.dispatchEvent(new Event('suite-removal-changed'));void loadNotices();
            }, approved ? 'emby-button raised button-submit' : 'emby-button raised'));
            if (get(p, 'canConsent') !== false) for (const [label, value] of [['Allow', 0], ['Keep', 1]]) {
                const control = button(label, async () => {
                     const updated = await api('proposals/' + id + '/consent', 'POST', { commandId: command(), revision, snapshot: get(p, 'ownSnapshot'), answer: value });
                     if (content.isConnected) { content.replaceChildren(); renderProposal(updated, content); }
                    window.dispatchEvent(new Event('suite-removal-changed')); void loadNotices().catch(()=>{});
                }, 'emby-button button-flat');
                control.dataset.answer = value === 0 ? 'allow' : 'keep';
                control.setAttribute('aria-pressed', String(answer === value || answer === (value === 0 ? 'Yes' : 'No'))); actions.append(control);
            }
            if (get(p, 'canUndo')) actions.append(button('Undo request', async () => {
                await api('proposals/' + id + '/undo', 'POST', { commandId: command(), revision });
                window.dispatchEvent(new Event('suite-removal-changed')); await loadNotices();
                 const updated = await api('proposals/' + id); if (content.isConnected) { content.replaceChildren(); renderProposal(updated, content); }
            }, 'emby-button button-flat'));
            content.append(actions);
        }
        renderTimeline(p, content);
    }
    async function proposal(id) {
        return queue('active', id);
    }
    async function queue(initialView = null, focusId = null) {
        initialView??=get(integration,'isAdministrator')?'auto':'active';
        const panel = dialog('Deletion Requests');
        panel.d.classList.add('paperList', 'dq-queue-popover');
        const anchor = document.querySelector('[data-notifications-bell], [data-account-hub-bell], .dq-local-shortcut, .dq-bell, .headerUserButton');
        const position = () => { const bounds = anchor?.getBoundingClientRect(); panel.d.style.setProperty('--dq-anchor-top', Math.max(8, bounds?.bottom || 64) + 'px'); };
        position(); window.addEventListener('resize', position);
        panel.d.addEventListener('close', () => window.removeEventListener('resize', position), { once: true });
        const control = panel.d.querySelector('.dq-close');
        const header = control.parentElement;
        header.classList.add('formDialogHeader-clear');
        control.className = 'paper-icon-button-light dq-close';
        const closeIcon = node('span', 'close', 'material-icons');
        closeIcon.setAttribute('aria-hidden', 'true');
        control.replaceChildren(closeIcon);
        control.setAttribute('aria-label', 'Close Deletion Requests');
        control.title = control.getAttribute('aria-label');
        if (get(integration, 'enhancedRequestsEnabled')) {
            const popout = button('', () => { panel.d.close(); return openRequests(focusId); }, 'paper-icon-button-light dq-close');
            popout.setAttribute('aria-label', 'Open Deletion Requests in Requests');
            popout.title = popout.getAttribute('aria-label');
            const icon = node('span', 'open_in_new', 'material-icons'); icon.setAttribute('aria-hidden', 'true');
            popout.append(icon); control.before(popout);
        }
        let focused;
        if (focusId) {
            try {
                 focused = await api('proposals/' + focusId); if (!alive(panel)) return;
                initialView = ['Completed', 'Cancelled', 'Expired'].includes(get(focused, 'status')) ? 'history' : 'active';
            } catch (error) { if (!alive(panel)) return; showError(error, panel.d); }
        }
        await queueView(panel.content, initialView, () => alive(panel), panel.d, focused);
    }
    function finishRequestsNavigation() {
        clearTimeout(requestsNavigation?.timer);
        requestsNavigation = undefined;
    }
    async function openRequests(id = null) {
        if (!get(integration, 'enhancedRequestsEnabled')) { await queue('active', id); return; }
        finishRequestsNavigation();
        const enhanced = window.JellyfinEnhanced;
        const pluginPage = document.querySelector('a[data-itemid="Jellyfin.Plugin.JellyfinEnhanced.DownloadsPage"]');
        const sidebar = document.querySelector('.je-nav-downloads-item');
        const nativeTab = document.getElementById('je-native-tab-btn-requests');
        const origin = location.hash;
        let openPage;
        if (!enhancedQueue || !activeSurface(enhancedQueue.owner)) {
            if (enhanced?.pluginConfig?.DownloadsUsePluginPages && pluginPage) openPage = () => pluginPage.click();
            else if (enhanced?.pluginConfig?.DownloadsUseNativeTab && activeSurface(nativeTab)) openPage = () => nativeTab.click();
            // Open the standalone page without synthesizing a click inside a
            // hidden mobile drawer, which can put the app behind a modal.
            else if (typeof enhanced?.downloadsPage?.showPage === 'function') openPage = () => enhanced.downloadsPage.showPage();
            else if (enhanced?.pluginConfig?.DownloadsPageEnabled && typeof enhanced.loader?.openPage === 'function')
                openPage = () => enhanced.loader.openPage('requests-page', () =>
                    requestsNavigation === attempt && syncSession() ? enhanced.downloadsPage?.showPage : undefined);
            else if (activeSurface(sidebar)) openPage = () => sidebar.click();
            else { await queue('active', id); return; }
        }
        const attempt = { id };
        requestsNavigation = attempt;
        const fallback = () => {
            if (requestsNavigation !== attempt) return;
            finishRequestsNavigation();
            if (syncSession() && (location.hash === origin || onRequestsRoute())) void queue('active', id);
        };
        // One deadline for asynchronous page mounting; no navigation polling.
        attempt.timer = setTimeout(fallback, 5000);
        try { await openPage?.(); }
        catch { fallback(); }
        schedule();
    }
    function onRequestsRoute() {
        return /^#\/downloads(?:$|[?#])/.test(location.hash)
            || /(?:[?&])(?:name=Jellyfin\.Plugin\.JellyfinEnhanced\.DownloadsPage|jeTab=requests)(?:&|$)/i.test(location.hash);
    }
    async function queueView(host, initialView = 'active', valid = () => host.isConnected && syncSession(), scrollRoot = host, focused = null, showRefresh = true) {
        const generation=(host.dqQueueViewGeneration||0)+1,originalValid=valid;
        host.dqQueueViewGeneration=generation;
        valid=()=>host.dqQueueViewGeneration===generation&&originalValid();
        host.querySelector(':scope > .dq-loading')?.remove();
        host.dqQueueViewCleanup?.();
        const events=new AbortController();host.dqQueueViewCleanup=()=>events.abort();
        host.closest('dialog')?.addEventListener('close', host.dqQueueViewCleanup, { once: true });
        const tabs = node('div', undefined, 'dq-tabs'); tabs.setAttribute('role', 'tablist'); tabs.setAttribute('aria-label', 'Deletion requests');
        const toolbar = showRefresh ? node('div', undefined, 'dq-queue-tools') : tabs;
        if (showRefresh) toolbar.append(tabs);
        const rows = node('div', undefined, 'dq-queue-rows'); rows.setAttribute('role', 'tabpanel'); host.append(toolbar, rows);
        let loading = false, refreshed = 0, offset = 0, more = true, view = initialView==='auto'?'approvals':initialView, revision = 0, first = true, lastSnapshot = '',chooseDefault=initialView==='auto';
        rows.append(node('p','Loading removal requests…','dq-loading'));rows.setAttribute('aria-busy','true');
        const seen = new Set(), sameId = (a, b) => String(a).replaceAll('-', '').toLowerCase() === String(b).replaceAll('-', '').toLowerCase();
        const historyGroups=new Map();let allUsers=false,allToggle;
        if(get(integration,'isAdministrator')){
            allToggle=button('All requesters',async()=>{
                allUsers=!allUsers;
                allToggle.setAttribute('aria-checked',String(allUsers));
                revision++;
                await refresh();
            },'emby-button button-flat dq-requester-switch');
            allToggle.setAttribute('role','switch');
            allToggle.setAttribute('aria-checked','false');
            const title=host.closest('.dq-queue-popover')?.querySelector('.formDialogHeader h2');
            if(title) title.after(allToggle);
            else host.insertBefore(allToggle,toolbar);
            events.signal.addEventListener('abort',()=>allToggle.remove(),{once:true});
        }
        for (const [key, label] of [...(get(integration,'isAdministrator')?[['approvals','Needs approval']]:[]),['active', 'Active'], ['history', 'History']]) {
            const tab = button(label, async () => { if(view===key)return;chooseDefault=false;view = key; revision++; await refresh(); }, 'emby-button button-flat');
            tab.dataset.view = key; tab.setAttribute('role', 'tab'); tabs.append(tab);
        }
        async function refresh(append = false) {
            if (loading || !valid()) return; loading = true; const started = revision;
            rows.setAttribute('aria-busy','true');
            if(allToggle)allToggle.hidden=view==='approvals';
            rows.setAttribute('aria-label',view==='approvals'?'Removal approvals':'Removal requests');
            try {
                const start = append ? offset : 0;
                if (focused && !append && !first) focused = await api('proposals/' + get(focused, 'id'), 'GET', undefined, events.signal);
                if (!valid() || revision !== started) return;
                let proposals = await api(view==='approvals'?'admin/approvals?skip='+start+'&take=50':'proposals?skip=' + start + '&take=50&view=' + view+(allUsers?'&scope=all-users':''), 'GET', undefined, events.signal); if (!valid() || revision !== started) return;
                if(chooseDefault){chooseDefault=false;if(!proposals.length){view='active';if(allToggle)allToggle.hidden=false;rows.setAttribute('aria-label','Removal requests');proposals=await api('proposals?skip=0&take=50&view=active', 'GET', undefined, events.signal);if(!valid()||revision!==started)return;}}
                const snapshot = JSON.stringify([view,allUsers,Number(get(integration,'recentHistoryDays'))||7,Math.floor(Date.now()/86400000), proposals, focused], (key, value) => key.toLowerCase() === 'evaluatedat' ? undefined : value);
                if (!append && snapshot === lastSnapshot) { refreshed = Date.now(); return; }
                lastSnapshot = append ? '' : snapshot;
                if (!append) { rows.replaceChildren(); seen.clear();historyGroups.clear(); }
                const records = [...proposals];
                const focusedView = focused && ['Completed', 'Cancelled', 'Expired'].includes(get(focused, 'status')) ? 'history' : 'active';
                if (!append && focused && focusedView === view && !records.some(p => sameId(get(p, 'id'), get(focused, 'id')))) records.unshift(focused);
                let selected;
                for (const p of records) {
                    const key = String(get(p, 'id')).replaceAll('-', '').toLowerCase(); if (seen.has(key)) continue; seen.add(key);
                     const row = node('article', undefined, 'dq-queue-row'); renderProposal(p, row,async()=>{lastSnapshot='';},view==='approvals');
                    row.dataset.requestId = get(p, 'id');
                    if (focused && sameId(get(p, 'id'), get(focused, 'id'))) { row.classList.add('dq-highlight'); row.tabIndex = -1; row.setAttribute('aria-label', 'Selected removal request'); selected = row; }
                    if(view==='history'){
                        const cutoff=Number(get(integration,'recentHistoryDays'))||7,closed=(get(p,'timeline')||[]).find(s=>get(s,'key')==='closed'),at=date(get(closed,'at')),recent=at&&at>=new Date(Date.now()-cutoff*86400000),group=recent?'recent':'older';
                        if(!historyGroups.has(group)){const section=node('section');section.dataset.historyGroup=group;section.append(node('h3',recent?'Recent · '+cutoff+' days':'Older'));historyGroups.set(group,section);if(recent)rows.prepend(section);else rows.append(section);}historyGroups.get(group).append(row);
                    }else rows.append(row);
                }
                if (first && selected) requestAnimationFrame(() => { if (valid() && selected.isConnected) { selected.focus({ preventScroll: true }); selected.scrollIntoView({ block: 'nearest', behavior: 'auto' }); } });
                first = false;
                offset = start + proposals.length; more = proposals.length === 50; refreshed = Date.now();
                if (!seen.size) {
                    const empty = node('p', view==='approvals'?'No requests need approval.':view==='history'?'No past requests.':'No active requests.', 'dq-queue-empty');
                    const icon = node('span', undefined, 'material-icons ' + (view==='approvals'?'task_alt':view==='history'?'history':'inbox'));
                    icon.setAttribute('aria-hidden','true');
                    empty.prepend(icon);
                    rows.append(empty);
                }
                for (const tab of tabs.querySelectorAll('[role=tab]')) { tab.setAttribute('aria-selected', String(tab.dataset.view === view)); tab.tabIndex = tab.dataset.view === view ? 0 : -1; }
            } catch (error) { if (valid() && revision === started) { lastSnapshot='';rows.replaceChildren(node('p', error.message || 'Requests unavailable.')); seen.clear(); focused = null; more = false; showError(error, host.closest('dialog')); } }
            finally { loading = false;rows.setAttribute('aria-busy','false'); if (valid() && revision !== started) void refresh(); }
        }
        tabs.addEventListener('keydown', event => { if (['ArrowLeft','ArrowRight','Home','End'].includes(event.key)) { event.preventDefault(); const controls = [...tabs.querySelectorAll('button')]; const current = controls.indexOf(document.activeElement); const index = event.key === 'Home' ? 0 : event.key === 'End' ? controls.length - 1 : (current + (event.key === 'ArrowRight' ? 1 : controls.length - 1)) % controls.length; controls[index].focus(); controls[index].click(); } });
        if (showRefresh) {
            const reload = button('', () => refresh(), 'paper-icon-button-light dq-queue-refresh');
            reload.setAttribute('aria-label', 'Refresh requests');
            reload.title = 'Refresh requests';
            const icon = node('span', 'refresh', 'material-icons');
            icon.setAttribute('aria-hidden', 'true');
            reload.append(icon);
            toolbar.append(reload);
        }
        const refreshVisible=()=>{if(!valid()){if(!host.isConnected)events.abort();return;}if(activeSurface(host)&&!document.hidden){if(loading)revision++;else void refresh();}};
        window.addEventListener('suite-removal-changed',refreshVisible,{signal:events.signal});
        host.addEventListener('dq-refresh',refreshVisible,{signal:events.signal});
        scrollRoot.addEventListener('scroll', () => { if (more && scrollRoot.scrollTop + scrollRoot.clientHeight >= scrollRoot.scrollHeight - 120) void refresh(true); },{signal:events.signal});
        await refresh();
    }
    async function preferences() {
        const panel = dialog('Deletion Requests preferences');
        try {
            const pref = await api('me/preferences'); if (!alive(panel)) return;
            const label = node('label', undefined, 'dq-preference-switch');
            const notifications = node('input'); notifications.type = 'checkbox'; notifications.checked = get(pref, 'notifications');
            notifications.setAttribute('role', 'switch');
            const track = node('span', undefined, 'dq-whole-slider'); track.setAttribute('aria-hidden', 'true');
            label.append(notifications, track, node('span', 'Show request status notices'));
            const hoursRow = node('div', undefined, 'inputContainer'), hoursLabel = node('label', 'Minimum removal delay (hours)', 'inputLabel');
            const hours = node('input', undefined, 'emby-input'); hours.type = 'number'; hours.min = '48'; hours.max = '8760'; hours.value = get(pref, 'delayHours'); hours.required = true;
            hours.id = 'dq-delay-' + command(); hoursLabel.htmlFor = hours.id; hours.setAttribute('is', 'emby-input'); hours.labelElement = hoursLabel;
            hours.addEventListener('focus', () => hoursLabel.classList.add('inputLabelFocused')); hours.addEventListener('blur', () => hoursLabel.classList.remove('inputLabelFocused')); hoursRow.append(hoursLabel, hours);
            const personalRows = [], personalInputs = {};
            for (const [key, text] of [['activityDays', 'Playback lookback (days)'], ['administratorApprovalDays', 'Administrator decision limit (days)'],['recentHistoryDays','Recent history (days)']]) {
                const container = node('div', undefined, 'inputContainer'), caption = node('label', text, 'inputLabel'), input = node('input', undefined, 'emby-input');
                input.type = 'number'; input.min = '0'; input.max = '365'; input.step = '1'; input.value = get(pref, key) || 0; input.id = 'dq-personal-' + command(); caption.htmlFor = input.id; input.setAttribute('is', 'emby-input'); container.append(caption, input); personalRows.push(container); personalInputs[key] = input;
            }
            const olderRequests = node('details');
            olderRequests.append(node('summary', 'Timing for older requests'), hoursRow, personalRows[1],
                node('p', 'Requests use their rule’s delay and approval settings. Reducing these defaults never shortens an existing removal deadline.'));
            panel.content.append(label, node('p', 'For fields in days, 0 uses the server default.', 'fieldDescription'), personalRows[0], personalRows[2], olderRequests, button('Save preferences', async () => {
                if (!hours.checkValidity() || !personalInputs.administratorApprovalDays.checkValidity()) olderRequests.open = true;
                if (!hours.reportValidity()) return;
                if (!Object.values(personalInputs).every(input => input.reportValidity())) return;
                await api('me/preferences', 'PATCH', { commandId: command(), revision: get(pref, 'revision'), delayHours: Number(hours.value), notifications: notifications.checked, activityDays: Number(personalInputs.activityDays.value), administratorApprovalDays: Number(personalInputs.administratorApprovalDays.value),recentHistoryDays:Number(personalInputs.recentHistoryDays.value) });
                if (alive(panel)) panel.d.close(); await loadNotices();
            }));
        } catch (err) { if (alive(panel)) showError(err, panel.d); }
    }
    function updateBadges() {
        const count = notices.filter(n => !get(n, 'isRead')).length;
        document.querySelectorAll('.dq-bell').forEach(b => {
            const label = noticeProblem ? 'Notifications unavailable or incomplete' : 'Notifications: ' + count + ' unseen';
            if (b.getAttribute('aria-label') !== label) { b.setAttribute('aria-label', label); b.title = label; }
            const badge = b.querySelector('.dq-badge'); const text = noticeProblem ? '!' : count >= 100 ? '100+' : String(count);
            if (badge.textContent !== text) badge.textContent = text;
            badge.hidden = !noticeProblem && count === 0;
        });
    }
    function hostedNotifications() {
        return !!document.querySelector('[data-notifications-bootstrap]')
            || [...document.querySelectorAll('[data-account-hub-bell]')].some(b => b.getClientRects().length > 0);
    }
    function scheduleLocalNotices() {
        if (document.hidden || twoFactorPending || !document.querySelector('.dq-bell')) {
            clearTimeout(noticeTimer); noticeTimer = undefined; return;
        }
        if (noticeTimer || noticeRead) return;
        // Only a visible local bell needs fallback reads. The shared inbox has its
        // own live updates, and authentication/navigation are handled by events.
        noticeTimer = setTimeout(() => {
            noticeTimer = undefined;
            if (document.querySelector('.dq-bell')) void loadNotices();
        }, Math.max(0, lastNoticeRead + 30000 - Date.now(), noticeRetryAt - Date.now()));
    }
    function loadNotices() {
        if (!syncSession() || document.hidden || twoFactorPending || authenticationBlocked || Date.now() < noticeRetryAt) return;
        if (noticeRead) return noticeRead;
        clearTimeout(noticeTimer); noticeTimer = undefined;
        lastNoticeRead = Date.now();
        const generation = epoch;
        noticeRead = (async () => {
            try {
                const mode = await api('me/integration');
                if (generation !== epoch) return;
                integration = mode;
                schedule();
                const useLocalBell = !hostedNotifications() && get(mode, 'deviceBell') !== false;
                const result = useLocalBell ? await api('me/notices') : [];
                if (generation !== epoch) return;
                if (!useLocalBell) noticeProblem = '';
                notices = result; noticeRetryAt = noticeFailures = 0;
                updateBadges();
            } catch (error) {
                if (generation !== epoch) return;
                notices = []; noticeProblem = 'Could not load notifications. Try again shortly.';
                noticeFailures = Math.min(noticeFailures + 1, 4);
                noticeRetryAt = Date.now() + Math.max(error.retryAfter || 0, 30000 * 2 ** (noticeFailures - 1) * (1 + Math.random() / 4));
                updateBadges();
            } finally {
                if (generation === epoch) { noticeRead = undefined; scheduleLocalNotices(); }
            }
        })();
        return noticeRead;
    }
    async function center() {
        const panel = dialog('Notifications');
        await loadNotices(); if (!alive(panel)) return;
        if (noticeProblem) panel.content.append(node('p', noticeProblem));
        const actions = node('div', undefined, 'dq-actions');
        actions.append(button('Deletion Requests', queue), button('Preferences', preferences), button('Refresh', center)); panel.content.append(actions);
        if (!notices.length && !noticeProblem) panel.content.append(node('p', 'No notifications.'));
        for (const n of notices) {
            const row = node('article', undefined, 'listItem dq-notice');
            row.append(node('p', (get(n, 'isRead') ? '' : 'Unseen · ') + get(n, 'text')),
                button('Review request', () => proposal(get(n, 'proposalId'))));
            if (!get(n, 'isRead')) row.append(button('Mark read', async () => {
                await api('me/notices/' + get(n, 'id') + '/read', 'POST', { commandId: command() }); await center();
            }));
            panel.content.append(row);
        }
    }
    function mediaButton(id, cls) {
        const b = button('Request removal', () => {
            const card = b.closest('.card[data-id]'), request = b.closest('.je-request-card');
            if (card && card.dataset.id !== id || request && request.querySelector('[data-media-id]')?.dataset.mediaId !== id ||
                b.closest('.mainDetailButtons') && routeId() !== id) {
                schedule(); throw new Error('This media changed. Reopen its removal action.');
            }
            const data = itemStates.get(id)?.data;
            if (get(data, 'chooseScope')) return chooseRemoval(id);
            const queued = get(data, 'proposals')?.[0];
            return queued ? proposal(get(queued, 'id')) : propose(guid(get(data, 'targetItemId')) || id);
        }, cls + ' dq-media-action dq-web-owned');
        b.dataset.dqItem = id; b.disabled=true; b.hidden = b.classList.contains('detailButton');
        b.setAttribute('aria-busy','true'); b.setAttribute('aria-label', 'Checking removal status'); b.title = 'Checking removal status';
        b.replaceChildren(node('span', 'hourglass_top', 'material-icons'),node('span','Checking removal status…','dq-action-label')); b.firstChild.setAttribute('aria-hidden', 'true');
        void updateMediaState(b, id);
        return b;
    }
    function stageAppearance(p) {
        const status = get(p, 'status');
        const icon = ({ Blocked: get(p, 'reason') === 'ConsentRequired' ? 'how_to_vote' : 'pending_actions', Waiting: 'hourglass_top', Ready: 'event_available', Claimed: 'auto_delete', Uncertain: 'warning_amber', FilesDeleted: 'task_alt', Completed: 'task_alt', Cancelled: 'undo', Expired: 'event_busy' })[status] || 'delete_outline';
        const short={TargetVerificationRequired:'Waiting for verification',VerificationUnavailable:'Verification unavailable',ActivityCoverageIncomplete:'History incomplete',ConsentRequired:'Waiting for consent',AdministratorApprovalRequired:'Waiting for approval',DelayRequired:'Waiting for delay',PlaybackActive:'Playback active'};
        return { icon, label: short[get(p,'reason')] || get(p, 'statusLabel') || 'Pending checks', status };
    }
    function unavailableReason(code) {
        return ({ NotYourRequest: 'Not your request', ProposalNotPermitted: 'Permission required', TargetUnavailable: 'Item unavailable',
            SeerrNotConfigured: 'Service not configured', NotificationsRequired: 'Notifications required', UpstreamUnavailable: 'Service unavailable',
            TargetEditionUnverified: 'Edition not verified', SeerrTargetNotManaged: 'Item not managed', IntegrityUnavailable: 'Storage unavailable',
            WorkflowHandlerUnavailable: 'Review the request’s rule', WorkflowHandlerPriorityConflict: 'Review the rules’ shared request priorities',
            HistoricalTargetReviewRequired: 'Review the older request', HistoricalKeepActive: 'Earlier Keep decision still applies' })[code] || 'Verification unavailable';
    }
    function paintStage(control, p) {
        const stage = stageAppearance(p); control.dataset.removalStatus = stage.status;
        const icon = control.querySelector('.material-icons'); if (icon) icon.textContent = stage.icon;
        const label = 'Removal · ' + stage.label;
        control.setAttribute('aria-label', label); control.title = label;
        let text = control.querySelector('.dq-action-label'); if (!text) { text = node('span', undefined, 'dq-action-label'); control.append(text); }
        text.textContent = label;
    }
    async function readMedia(path, generation) {
        if (mediaReads >= 2) await new Promise(resolve => mediaWaiters.push(resolve));
        else mediaReads++;
        try {
            if (generation !== epoch) throw new Error('Session changed. Reopen this action.');
            if (Date.now() < mediaReadAfter) {
                const error = new Error('Too many attempts. Please wait before trying again.');
                error.status = 429;
                error.retryAfter = mediaReadAfter - Date.now();
                safeErrors.add(error);
                throw error;
            }
            return await api(path);
        } catch (error) {
            if (error.status === 429 && generation === epoch) mediaReadAfter = Math.max(mediaReadAfter, Date.now() + (error.retryAfter || 30000));
            throw error;
        } finally {
            const next = mediaWaiters.shift();
            if (next) next();
            else mediaReads--;
        }
    }
    async function mediaState(id){
        const generation=epoch;
        let cached=itemStates.get(id);
        if(!cached||!cached.pending&&Date.now()-cached.at>Math.max(30000,cached.error?.retryAfter||0)){
            if(itemStates.size>=200){for(const [key,entry]of itemStates)if(!entry.pending&&Date.now()-entry.at>30000)itemStates.delete(key);}
            if(itemStates.size>=200&&!cached)throw new Error('Too many media lookups. Reopen this action after the current lookups finish.');
            cached={at:Date.now(),pending:true};itemStates.set(id,cached);
            cached.promise=readMedia('targets/items/'+id+'/removal', generation).then(data=>{cached.data=data;cached.at=Date.now();return data;}).catch(error=>{
                cached.error=error;cached.at=Date.now();
                throw error;
            }).finally(()=>{cached.pending=false;});
        }
        if(cached.error)throw cached.error;
        const data=cached.data||await cached.promise;
        return generation===epoch&&itemStates.get(id)!==cached?mediaState(id):data;
    }
    async function updateMediaState(control, id) {
        const capturedEpoch=epoch;
        try {
            const data=await mediaState(id);
            if (!control.isConnected || control.dataset.dqItem !== id||epoch!==capturedEpoch) return;
            const cached={data};control.removeAttribute('aria-busy');
            control.hidden = get(cached.data, 'reason') === 'TargetUnavailable';
            const p = get(cached.data, 'proposals')?.[0];
            const choose = get(cached.data, 'chooseScope');
            control.disabled = !choose && !p && get(cached.data, 'canPropose') === false;
            const signature = choose ? 'choose-scope' : p ? JSON.stringify([get(p, 'id'), get(p, 'revision'), get(p, 'status'), get(p, 'reason'), get(p, 'statusLabel')]) : JSON.stringify([get(cached.data, 'canPropose'), get(cached.data, 'reason')]);
            if (control.dataset.removalSignature === signature) return;
            control.dataset.removalSignature = signature;
            if (p && !choose) paintStage(control, p);
            else { control.removeAttribute('data-removal-status'); control.setAttribute('aria-label', 'Request removal'); control.title = 'Request removal'; control.replaceChildren(node('span', 'delete_outline', 'material-icons'), node('span', 'Request removal', 'dq-action-label')); }
            if (control.disabled) { const reason = unavailableReason(get(cached.data, 'reason')); control.setAttribute('aria-label', reason); control.title = reason; control.querySelector('.dq-action-label').textContent = reason; }
            const host = control.closest('.je-request-card') || control.closest('.mainDetailButtons')?.parentElement;
            if (host) {
                host.querySelector(':scope > .dq-item-progress')?.remove();
            }
        } catch (error) { if (control.isConnected&&epoch===capturedEpoch) { control.removeAttribute('aria-busy');control.hidden = error.code === 'TargetUnavailable'; control.disabled = true;
            const reason = error.status===429?'Too many requests. Wait before reopening this action.':unavailableReason(error.code),signature='error:'+String(error.status||'')+':'+String(error.code||'');
            if(control.dataset.removalSignature===signature)return;
            control.dataset.removalSignature=signature;control.title = reason; control.setAttribute('aria-label', reason); control.replaceChildren(node('span', 'info_outline', 'material-icons'), node('span', reason, 'dq-action-label')); } }
    }
    function routeId() {
        const route = location.hash.slice(1) || location.pathname + location.search;
        if (!/\bdetails\b/i.test(route)) return null;
        return guid(new URLSearchParams(route.split('?')[1] || '').get('id'));
    }
    async function requestRemoval(card, requestKey) {
        const native = guid(card.querySelector('[data-media-id]')?.dataset.mediaId);
        const metadata = card.querySelector('[data-tmdb-id][data-media-type]');
        const tmdb = Number(metadata?.dataset.tmdbId), type = metadata?.dataset.mediaType;
        if (native || type + ':' + metadata?.dataset.tmdbId !== requestKey || !activeSurface(card)
            || !Number.isSafeInteger(tmdb) || tmdb <= 0 || !['movie','tv'].includes(type)) {
            throw new Error('This request changed. Reopen its removal action.');
        }
        const captured = epoch;
        for (let skip = 0; skip < 1000; skip += 100) {
            const page = await api('requests?skip=' + skip + '&tmdbId=' + tmdb + '&mediaType=' + type);
            if (!activeSurface(card) || !syncSession() || captured !== epoch
                || card.querySelector('[data-tmdb-id][data-media-type]') !== metadata
                || type + ':' + metadata.dataset.tmdbId !== requestKey) return;
            const candidates = get(page, 'requests') || [];
            if (candidates.length === 1) return propose({ requestId: get(candidates[0], 'requestId'), is4K: get(candidates[0], 'is4K') });
            if (candidates.length > 1) {
                const panel = removalPanel();
                const choices = candidates.map(request => ({ label: get(request, 'is4K') ? '4K request' : 'Standard request',
                    selection: { requestId: get(request, 'requestId'), is4K: get(request, 'is4K') } }));
                choiceList(panel, 'Choose a request', choices);
                return;
            }
            if (!get(page, 'hasMore')) break;
        }
        throw new Error('No matching unfulfilled request owned by your account was found.');
    }
    function activeSurface(element) {
        // Jellyfin's mobile menus can put aria-hidden on the entire app
        // while the current page is mounting. Use the page/tab lifecycle.
        return element?.isConnected && !element.closest('[hidden], .hide, .tabContent:not(.is-active)');
    }
    const requestsHost = '#je-downloads-container, #je-downloads-container-tab';
    function closeEnhancedQueue() {
        if (!enhancedQueue) return;
        const { view, section, tab, nativeTab, controller } = enhancedQueue;
        controller?.abort();
        view.dqQueueViewCleanup?.();
        section?.classList.remove('dq-deletion-selected');
        nativeTab?.classList.add('active');
        tab?.remove();
        view.remove();
        enhancedQueue = undefined;
    }
    async function selectEnhancedQueue(queuePage, id) {
        const { view, section, tab } = queuePage;
        view.hidden = false;
        section.classList.add('dq-deletion-selected');
        tab.classList.add('active');
        tab.setAttribute('aria-pressed', 'true');
        queuePage.nativeTab = section.querySelector('.je-requests-tab.active:not(.dq-deletion-tab)') || queuePage.nativeTab;
        queuePage.nativeTab?.classList.remove('active');
        if (!id && view.children.length) {
            view.dispatchEvent(new Event('dq-refresh'));
            return;
        }
        queuePage.controller?.abort();
        view.dqQueueViewCleanup?.();
        const controller = new AbortController();
        queuePage.controller = controller;
        const valid = () => syncSession() && enhancedQueue === queuePage && !controller.signal.aborted && activeSurface(queuePage.owner);
        view.replaceChildren(node('p', 'Loading removal requests…', 'dq-loading'));
        let focused, unavailable = false;
        if (id) {
            try { focused = await api('proposals/' + id, 'GET', undefined, controller.signal); }
            catch { unavailable = true; }
        }
        if (!valid()) return;
        if (unavailable) view.append(node('p', 'This removal request is no longer available.'));
        await queueView(view, focused && ['Completed', 'Cancelled', 'Expired'].includes(get(focused, 'status')) ? 'history'
            : !id && get(integration, 'isAdministrator') ? 'auto' : 'active', valid, view, focused, false);
    }
    function mountEnhancedRequests() {
        const enabled = get(integration, 'enhancedRequestsEnabled');
        const tabs = enabled ? [...document.querySelectorAll('.je-requests-section > .je-requests-tabs')].find(activeSurface) : undefined;
        let section = tabs?.closest('.je-requests-section');
        const owner = section?.closest(requestsHost) || section?.parentElement
            || (enabled && [...document.querySelectorAll(requestsHost)].find(activeSurface));
        if (!owner || enhancedQueue?.owner !== owner) closeEnhancedQueue();
        if (!owner) return;
        if (!enhancedQueue) {
            const view = node('div', undefined, 'dq-enhanced-view dq-web-owned');
            view.hidden = true; view.id = 'dq-enhanced-queue';
            enhancedQueue = { owner, view };
        }
        const page = enhancedQueue;
        if (!section) {
            // Enhanced omits its Seerr request section when Seerr is disabled.
            section = owner.querySelector(':scope > .dq-requests-fallback');
            if (!section) {
                section = node('section', undefined, 'dq-requests-fallback dq-web-owned');
                owner.append(section);
            }
        } else owner.querySelector(':scope > .dq-requests-fallback')?.remove();
        if (page.section !== section) {
            page.section = section;
            page.nativeTab = undefined;
            page.tab = button('Deletion Requests', () => {
                if (tabs || page.view.hidden) return selectEnhancedQueue(page);
                hide();
            }, 'je-requests-tab emby-button dq-deletion-tab dq-web-owned');
            const icon = node('span', 'auto_delete', 'material-icons dq-removal-glyph');
            icon.setAttribute('aria-hidden', 'true');
            page.tab.replaceChildren(icon, node('span', 'Deletion Requests'));
            page.tab.setAttribute('aria-controls', page.view.id);
            page.tab.setAttribute('aria-pressed', String(!page.view.hidden));
            const hide = () => {
                page.controller?.abort();
                page.refreshPending = false;
                page.view.dqQueueViewCleanup?.();
                page.view.replaceChildren();
                page.view.hidden = true;
                section.classList.remove('dq-deletion-selected');
                page.tab.classList.remove('active');
                page.tab.setAttribute('aria-pressed', 'false');
                page.nativeTab?.classList.add('active');
            };
            tabs?.addEventListener('click', event => {
                const control = event.target.closest('button');
                if (control && control !== page.tab && !page.view.hidden) hide();
            }, true);
            (tabs || section).append(page.tab);
            section.append(page.view);
            // Enhanced replaces the section on refresh. Reattach the existing
            // view without reopening it or replaying its list reads.
            if (!page.view.hidden) {
                page.nativeTab = tabs?.querySelector('.je-requests-tab.active:not(.dq-deletion-tab)');
                page.nativeTab?.classList.remove('active');
                page.tab.classList.add('active');
                section.classList.add('dq-deletion-selected');
            }
        }
        // A full Enhanced refresh changes its loading state; a filter redraw does not.
        const loading = window.JellyfinEnhanced?.downloadsPage?._state?.isLoading;
        if (loading && !page.view.hidden) page.refreshPending = true;
        if (loading === false && page.refreshPending && !document.hidden) {
            page.refreshPending = false;
            page.view.dispatchEvent(new Event('dq-refresh'));
        }
        if (requestsNavigation) {
            const { id } = requestsNavigation;
            finishRequestsNavigation();
            page.tab.focus();
            void selectEnhancedQueue(page, id);
        }
    }
    const removalCalendarPrefix = 'dq-removal:';
    const isRemovalEvent = event => String(event.id).startsWith(removalCalendarPrefix);
    function closeCalendar() {
        if (!calendarView) return;
        const { state, owner, controller } = calendarView;
        controller?.abort();
        if (Array.isArray(state.events)) state.events = state.events.filter(event => !isRemovalEvent(event));
        owner.querySelectorAll('[data-event-id^="dq-removal:"], .dq-calendar-filter, .dq-calendar-status').forEach(element => element.remove());
        calendarView = undefined;
    }
    async function loadCalendar(view) {
        if (view.controller || !view.dirty || document.hidden || Date.now() < view.retryAt) return;
        view.dirty = false;
        view.error = false;
        const controller = new AbortController();
        view.controller = controller;
        const active = () => syncSession() && calendarView === view && activeSurface(view.owner) && !controller.signal.aborted;
        const events = [];
        try {
            for (let skip = 0; ; skip += 100) {
                if (skip >= 10000) throw new Error('Calendar capacity');
                const page = await api('proposals?view=active&skip=' + skip + '&take=100', 'GET', undefined, controller.signal);
                if (!active()) return;
                for (const proposal of page) {
                    const id = guid(get(proposal, 'id')), scheduled = date(get(proposal, 'scheduledFor'));
                    if (!id || !scheduled) continue;
                    events.push({ id: removalCalendarPrefix + id, title: get(proposal, 'title'), releaseDate: scheduled.toISOString(),
                        releaseType: 'DeletionDate', type: 'Movie', source: 'Deletion Requests', monitored: true, hasFile: false });
                }
                if (page.length < 100) break;
            }
            if (!view.dirty) view.events = events;
        } catch (error) {
            if (active()) {
                view.events = [];
                view.error = true;
                view.retryAt = Date.now() + (error.retryAfter || 0);
            }
        } finally {
            if (calendarView === view) {
                view.controller = undefined;
                schedule();
            }
        }
    }
    function mountCalendar() {
        const calendar = [...document.querySelectorAll('.je-calendar-layout')].find(activeSurface);
        const owner = calendar?.closest('#je-calendar-container, #je-calendar-container-tab') || calendar?.parentElement;
        const enhanced = window.JellyfinEnhanced;
        const state = enhanced?.internals?.calendarPage?.state, renderer = enhanced?.calendarPage;
        // Enhanced owns the renderer, local date grouping and filter composition.
        if (!owner || !Array.isArray(state?.events) || !(state.activeFilters instanceof Set)
            || typeof renderer?.renderPage !== 'function' || typeof renderer.toggleFilter !== 'function') {
            closeCalendar();
            return;
        }
        if (calendarView?.owner !== owner || calendarView?.state !== state) {
            closeCalendar();
            calendarView = { owner, state, dirty: true, retryAt: 0, events: [] };
        }
        const view = calendarView;
        if (!state.isLoading && state.rangeStart && view.rangeStart !== state.rangeStart) {
            // The native loader stamps a new range even when refreshing the same
            // period. Browsing another period can reuse the same removal dates.
            const period = [state.viewMode, +state.rangeStart, +state.rangeEnd].join(':');
            if (view.period === period) view.dirty = true;
            view.period = period;
            view.rangeStart = state.rangeStart;
        }
        void loadCalendar(view);
        const existing = state.events.filter(isRemovalEvent);
        if (!state.isLoading && (existing.length !== view.events.length || existing.some((event, index) => event !== view.events[index]))) {
            state.events = state.events.filter(event => !isRemovalEvent(event)).concat(view.events);
            renderer.renderPage();
            schedule();
            return;
        }
        const legend = calendar.querySelector('.je-calendar-legend');
        if (legend) {
            let filter = legend.querySelector('.dq-calendar-filter');
            if (!filter) {
                filter = button('Removal dates', () => {
                    renderer.toggleFilter('DeletionDate');
                    schedule();
                    requestAnimationFrame(() => {
                        if (calendarView === view) owner.querySelector('.dq-calendar-filter')?.focus({ preventScroll: true });
                    });
                }, 'je-calendar-legend-item dq-calendar-filter dq-web-owned');
                const icon = node('span', 'event_busy', 'je-msym-rounded dq-removal-glyph');
                icon.setAttribute('aria-hidden', 'true');
                filter.replaceChildren(icon, node('span', 'Removal dates'));
                legend.insertBefore(filter, legend.querySelector(':scope > .je-calendar-unmonitored-toggle'));
            }
            const pressed = state.activeFilters.has('DeletionDate');
            filter.setAttribute('aria-pressed', String(pressed));
            filter.classList.toggle('active', pressed);
            filter.classList.toggle('inactive', !pressed && state.activeFilters.size > 0);
            let status = legend.parentElement.querySelector(':scope > .dq-calendar-status');
            if (!status) {
                status = node('p', undefined, 'dq-calendar-status dq-web-owned');
                status.setAttribute('role', 'status');
                legend.after(status);
            }
            const text = view.controller ? 'Loading removal dates…' : view.error ? 'Removal dates unavailable. Refresh the page to try again.' : '';
            if (status.textContent !== text) status.textContent = text;
        }
        const events = new Map(view.events.map(event => [event.id, event]));
        for (const element of calendar.querySelectorAll('[data-event-id^="dq-removal:"]:not(.dq-calendar-event)')) {
            const event = events.get(element.dataset.eventId);
            if (!event) { element.remove(); continue; }
            const control = button(event.title, () => openRequests(event.id.slice(removalCalendarPrefix.length)), 'dq-calendar-event dq-web-owned');
            control.dataset.eventId = event.id;
            const icon = node('span', 'event_busy', 'material-icons dq-removal-glyph'); icon.setAttribute('aria-hidden', 'true');
            control.prepend(icon);
            control.append(node('span', 'Earliest removal: ' + new Date(event.releaseDate).toLocaleDateString(), 'dq-calendar-date'));
            element.replaceWith(control);
        }
    }
    function inPlayer() {
        return /^#\/?video(?:osd)?(?:[/?&]|$)/i.test(location.hash) || activeSurface(document.getElementById('videoOsdPage'));
    }
    function mount() {
        frame = 0;
        if (!syncSession()) return;
        if (inPlayer()) {
            context = null;
            document.querySelectorAll('.dq-context-section, .dq-bell, .dq-local-shortcut, .dq-two-factor').forEach(n => n.remove());
            return;
        }
        if (authenticationBlocked || /login|selectserver|twofactor|two-factor|invite|reset|setup|link-token/i.test(location.hash)) {
            closeCalendar(); closeEnhancedQueue();
            document.querySelectorAll('.dq-bell, .dq-local-shortcut, .dq-two-factor').forEach(n => n.remove()); return;
        }
        // Never use the Enhanced tray: it intentionally collapses its children into a More menu.
        const anchors = [...document.querySelectorAll('.headerUserButton, [aria-controls="app-user-menu"]')]
            .filter(n => n.getClientRects().length && !n.closest('.videoOsdBottom'));
        const userAnchor = anchors.find(n => [...n.getClientRects()].some(rect => !(rect.right <= 0 || rect.left >= window.innerWidth)));
        // A compact Enhanced header can leave the account controls off-screen.
        // Put our only shortcut at the reachable edge of the toolbar in that case.
        const compactHeader = !userAnchor && anchors.length > 0;
        const preferredHeader = userAnchor?.parentElement || [...document.querySelectorAll('.headerRight, .MuiToolbar-root')]
            .find(n => n.getClientRects().length && !n.closest('.videoOsdBottom'));
        const headers = preferredHeader ? [preferredHeader] : [];
        document.querySelectorAll('.dq-bell, .dq-local-shortcut').forEach(n => { if (n.parentElement !== preferredHeader) n.remove(); });
        for (const header of headers.filter(h => !h.closest('.videoOsdBottom') && !h.querySelector('.headerRight'))) {
            const place = item => {
                const first = header.firstElementChild;
                const before = userAnchor?.parentElement === header ? userAnchor
                    : compactHeader ? (first === item ? item.nextElementSibling : first) : null;
                if (item.parentElement !== header || item.nextSibling !== before) header.insertBefore(item, before);
            };
            if (twoFactorPending) {
                header.querySelectorAll('.dq-bell, .dq-local-shortcut').forEach(n => n.remove());
                if (!header.querySelector('.dq-two-factor')) {
                    const a = node('a', 'Complete 2FA to see notifications', 'dq-two-factor dq-web-owned'); a.href = '#/login'; header.append(a);
                }
                continue;
            }
            header.querySelectorAll('.dq-two-factor').forEach(n => n.remove());
            const hosted = hostedNotifications();
            if (hosted || get(integration, 'deviceBell') === false) {
                header.querySelectorAll('.dq-bell').forEach(n => n.remove());
                if (!header.querySelector('.dq-local-shortcut')) {
                    const shortcut = button('', queue, 'paper-icon-button-light headerButton dq-local-shortcut dq-web-owned');
                    shortcut.title = 'Deletion Requests'; shortcut.setAttribute('aria-label', 'Deletion Requests'); shortcut.setAttribute('aria-haspopup', 'dialog');
                    const icon = node('span', 'auto_delete', 'material-icons'); icon.setAttribute('aria-hidden', 'true'); shortcut.append(icon); place(shortcut);
                }
                place(header.querySelector('.dq-local-shortcut'));
                continue;
            }
            header.querySelectorAll('.dq-local-shortcut').forEach(n => n.remove());
            const existing = header.querySelector(':scope > .dq-bell');
            if (existing) { place(existing); continue; }
            const b = button('', center, 'emby-button button-flat headerButton dq-bell dq-web-owned');
            b.setAttribute('aria-haspopup', 'dialog');
            const icon = node('span', 'notifications', 'material-icons'); icon.setAttribute('aria-hidden', 'true');
            const badge = node('span', '', 'dq-badge'); badge.hidden = true; badge.setAttribute('aria-hidden', 'true');
            b.append(icon, badge); place(b);
        }
        updateBadges();
        if (twoFactorPending) return;
        if (!lastNoticeRead) void loadNotices();
        scheduleLocalNotices();
        mountEnhancedRequests();
        mountCalendar();
        const deepLink = guid(new URLSearchParams(location.hash.split('?')[1] || '').get('deletionQueueProposal'));
        const approvalLink=new URLSearchParams(location.hash.split('?')[1]||'').get('deletionQueueApprovals')==='1';
        if(approvalLink&&get(integration,'isAdministrator')&&linkedProposal!=='approvals'){linkedProposal='approvals';void queue('approvals');}
        if (deepLink && linkedProposal !== deepLink) { linkedProposal = deepLink; proposal(deepLink).catch(() => {}); }
        // Keep thumbnails untouched: library-card actions belong to the native menu.
        document.querySelectorAll('.card .dq-card-action').forEach(action => action.remove());
        const id = routeId();
        for (const group of [...document.querySelectorAll('.mainDetailButtons')].slice(0, 5)) {
            const existing = group.querySelector('.dq-media-action');
            if (existing?.dataset.dqItem === id) { if (!existing.dataset.removalSignature) void updateMediaState(existing, id); continue; }
            existing?.remove(); if (id) group.append(mediaButton(id, 'emby-button button-flat detailButton'));
        }
        // Enhanced's available-request title/watch elements contain the authoritative native media ID.
        // No dependence on private renderer functions, card titles, usernames or third-party request IDs.
        for (const card of [...document.querySelectorAll('.je-request-card')].slice(0, 500)) {
            if (!activeSurface(card) || card.closest('.dq-deletion-selected')) continue;
            const id = guid(card.querySelector('[data-media-id]')?.dataset.mediaId);
            const metadata = card.querySelector('[data-tmdb-id][data-media-type]');
            const requestKey = id || (metadata ? metadata.dataset.mediaType + ':' + metadata.dataset.tmdbId : '');
            const existing = card.querySelector('.dq-request-action');
            if (existing?.dataset.dqItem === requestKey) {
                if (id && !existing.dataset.removalSignature) void updateMediaState(existing, id);
                else if(capabilities.get(requestKey)===false)existing.remove();
                else if(capabilities.get(requestKey)===true){existing.disabled=false;existing.removeAttribute('aria-busy');existing.querySelector('.material-icons').textContent='delete_outline';existing.querySelector('.dq-action-label').textContent='Request removal';}
                continue;
            }
            existing?.remove();
            if (!requestKey) continue;
            if (!id) {
                const tmdb = Number(metadata?.dataset.tmdbId), type = metadata?.dataset.mediaType;
                if (!Number.isSafeInteger(tmdb) || tmdb <= 0 || !['movie', 'tv'].includes(type)) continue;
                if (!capabilities.has(requestKey)) {
                    capabilities.set(requestKey, null); const generation = epoch;
                    readMedia('requests?skip=0&tmdbId=' + tmdb + '&mediaType=' + type, generation).then(result => {
                        if (generation === epoch) { capabilities.set(requestKey, (get(result, 'requests') || []).some(request => Number.isSafeInteger(get(request, 'requestId')) && get(request, 'requestId') > 0)); schedule(); }
                    }).catch(() => {if(generation===epoch){capabilities.set(requestKey,false);schedule();}});
                }
                if (capabilities.get(requestKey)===false) continue;
            }
            const b = id ? mediaButton(id, 'emby-button button-flat dq-request-action') : button('Request removal', () => requestRemoval(card, requestKey), 'emby-button button-flat dq-request-action dq-web-owned');
            b.dataset.dqItem = requestKey;
            if (!id) { const icon = node('span', 'delete_outline', 'material-icons'); icon.setAttribute('aria-hidden', 'true'); b.replaceChildren(icon, node('span', 'Request removal', 'dq-action-label')); }
            if(!id&&capabilities.get(requestKey)===null){b.disabled=true;b.setAttribute('aria-busy','true');b.querySelector('.material-icons').textContent='hourglass_top';b.querySelector('.dq-action-label').textContent='Checking removal status…';}
            (card.querySelector('.je-request-actions') || card.querySelector('.je-request-info') || card).append(b);
        }
        if (context && Date.now() - context.at < 15000) {
            for (const menu of document.querySelectorAll('.actionSheet')) {
                if (!menu.getClientRects().length || menu.tagName === 'DIALOG' && !menu.open || context.before.has(menu) || menu.querySelector('.dq-context-section')) continue;
                const scroller = menu.querySelector('.actionSheetScroller'); if (!scroller) continue;
                const captured = context; context = null;
                void mountContextSection(menu, scroller, captured); break;
            }
        }
    }
    async function mountContextSection(menu, scroller, captured) {
        const section = node('section', undefined, 'dq-context-section dq-web-owned');
        section.hidden = true;
        section.setAttribute('aria-label', 'Deletion Requests');
        const content = node('div'); content.setAttribute('aria-busy','true');
        section.append(content); scroller.append(section);
        const valid = () => section.isConnected && (menu.tagName !== 'DIALOG' || menu.open) && syncSession() && epoch === captured.epoch;
        function action(label, icon, run, selected) {
            const b = node('button', undefined, 'listItem listItem-button actionSheetMenuItem dq-context-action'); b.type = 'button'; b.setAttribute('is', 'emby-button'); b.setAttribute('aria-label', label);
            const glyph = node('span', icon, 'listItemIcon material-icons actionSheetItemIcon'); glyph.setAttribute('aria-hidden', 'true');
            const body = node('span', undefined, 'listItemBody'); body.append(node('span', label, 'listItemBodyText actionSheetItemText'));
            b.append(glyph, body);
            if (selected !== undefined) { b.setAttribute('aria-pressed', String(selected)); b.dataset.answer = icon === 'block' ? 'keep' : 'allow'; }
            b.addEventListener('click', () => {
                if (b.disabled || !valid()) return; section.querySelectorAll('button').forEach(control => { control.disabled = true; });
                // Cancel the native sheet; never invoke its destructive Delete command.
                let done = false;
                const watch = new MutationObserver(() => { if (!menu.isConnected || !menu.getClientRects().length) open(); });
                const cleanup = () => { watch.disconnect(); clearTimeout(timeout); };
                const open = () => { if (done) return; done = true; cleanup(); if (syncSession() && epoch === captured.epoch) Promise.resolve().then(run).catch(err => showError(err)); };
                const timeout = setTimeout(() => { done = true; cleanup(); }, 15000);
                menu.addEventListener('close', open, { once: true });
                watch.observe(document.body, { childList: true, subtree: true });
                const nativeDialog = menu.closest('dialog');
                if (nativeDialog?.open) { nativeDialog.addEventListener('close', open, { once: true }); nativeDialog.close(); }
                else {
                    const dismiss = menu.querySelector('.btnCancel, .actionSheetClose, [data-action="cancel"]');
                    if (dismiss) dismiss.click();
                    else menu.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
                }
                if (!menu.isConnected) open();
            });
            content.append(b);
        }
        try {
            const result = await mediaState(captured.id); if (!valid()) return;
            content.replaceChildren();
            const proposals = get(result, 'proposals') || [];
            if (get(result, 'chooseScope')) action('Choose removal scope', 'delete_outline', () => chooseRemoval(captured.id));
            if (!proposals.length) {
                if (get(result, 'canPropose')) { action('Request removal', 'delete_outline', () => propose(guid(get(result,'targetItemId'))||captured.id)); section.hidden = false; }
                else if (content.querySelector('button')) section.hidden = false;
                else section.remove();
                return;
            }
            for (const p of proposals) {
                if (!get(p, 'canUndo') && get(p, 'canConsent') === false) continue;
                const id = get(p, 'id'), status = get(p, 'status'), answer = get(p, 'ownAnswer');
                const stage = stageAppearance(p);
                action('Removal · ' + stage.label, stage.icon, () => proposal(id));
            const stateAction = content.lastElementChild; stateAction.dataset.removalStatus = stage.status;
                if (get(p, 'canConsent') !== false && !['Claimed', 'Uncertain', 'FilesDeleted'].includes(status)) {
                    for (const [label, value, icon] of [['Allow removal', 0, 'check_circle_outline'], ['Keep item (reject removal)', 1, 'block']]) {
                        action(label, icon, async () => {
                            await api('proposals/' + id + '/consent', 'POST', { commandId: command(), revision: get(p, 'revision'), snapshot: get(p, 'ownSnapshot'), answer: value });
                            window.dispatchEvent(new Event('suite-removal-changed')); await loadNotices();
                        }, answer === value || answer === (value === 0 ? 'Yes' : 'No'));
                    }
                }
                if (get(p, 'canUndo')) action('Undo removal request', 'undo', async () => {
                    if (!await confirmModal('Cancel this removal request?')) return;
                    await api('proposals/' + id + '/undo', 'POST', { commandId: command(), revision: get(p, 'revision') });
                    window.dispatchEvent(new Event('suite-removal-changed')); await loadNotices();
                });
            }
            if (!content.querySelector('button')) section.remove();
            else section.hidden = false;
        } catch (error) {
            if (!valid()) return;
            if (error.status === 404 || error.code === 'TargetUnavailable') section.remove();
            else if (captured.knownMedia) {
                content.replaceChildren(node('div', 'Removal status unavailable. Reopen this menu to try again.', 'dq-context-message'));
                section.hidden = false;
            } else section.remove();
        }
        finally{content.setAttribute('aria-busy','false');}
    }
    function schedule() { if (!frame) frame = requestAnimationFrame(() => { try { mount(); } catch { /* Isolate unsupported Web markup. */ } }); }
    function captureContext(e) {
        if (!syncSession() || e.target.closest('.dq-web-owned')) return;
        const card = e.target.closest('.card[data-id], [data-itemid], .itemAction[data-id]');
        const more = e.target.closest('.cardMenuButton, .btnMoreCommands, .btnMore, [data-action="menu"]');
        context = null;
        if (inPlayer() || e.target.closest('.videoOsdBottom, .videoOsdHeader, #videoOsdPage')) return;
        if (e.type !== 'contextmenu' && !more) return;
        const type = card?.dataset?.type || card?.dataset?.itemtype;
        const knownMedia = /^(movie|series|season|episode)$/i.test(type || '');
        // Skip known non-media cards without probing the server. The lookup
        // remains authoritative when a skin does not expose an item type.
        const id = card ? guid(card.dataset.id || card.dataset.itemid) : more || e.type === 'contextmenu' ? routeId() : null;
        document.querySelectorAll('.dq-context-section').forEach(section => section.remove());
        if (type && /^[a-z]+$/i.test(type) && !knownMedia) return;
        if (id) { context = { id, knownMedia, at: Date.now(), epoch, before: new Set([...document.querySelectorAll('.actionSheet')].filter(menu => menu.getClientRects().length && (menu.tagName !== 'DIALOG' || menu.open))) }; schedule(); }
    }
    document.addEventListener('contextmenu', captureContext, true);
    document.addEventListener('click', event => {
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        const link = event.target.closest?.('a[href]'); if (!link) return;
        let destination; try { destination = new URL(link.href, location.href); } catch { return; }
        const web = new URL(serverRoot + '/web/');
        if (destination.origin !== web.origin || ![web.pathname, web.pathname + 'index.html'].includes(destination.pathname)) return;
        if(new URLSearchParams(destination.hash.split('?')[1]||'').get('deletionQueueApprovals')==='1'&&syncSession()&&get(integration,'isAdministrator')){event.preventDefault();event.stopPropagation();void queue('approvals').catch(error=>showError(error));return;}
        const id = guid(new URLSearchParams(destination.hash.split('?')[1] || '').get('deletionQueueProposal'));
        if (!id || !syncSession()) return;
        event.preventDefault(); event.stopPropagation(); void proposal(id).catch(error => showError(error));
    }, true);
    document.addEventListener('click', captureContext, true);
    // Observe the places Jellyfin/Enhanced mount or replace. Ignore changes
    // produced by our own controls and unrelated updates elsewhere in Web.
    const mountPoints = '#videoOsdPage, .headerRight, .MuiToolbar-root, .headerUserButton, [aria-controls="app-user-menu"], .mainDetailButtons, .je-requests-tabs, .je-request-card, .je-calendar-layout, ' + requestsHost;
    new MutationObserver(records => {
        for (const record of records) {
            const target = record.target;
            if (target.closest?.('.dq-web-owned')) continue;
            if (record.type === 'attributes') {
                if (target.id === 'videoOsdPage') { schedule(); return; }
                if (target.matches('.mainAnimatedPage, .tabContent, .je-request-card, .je-request-card [data-media-id], .je-request-external-links')
                    && (record.attributeName !== 'class' || target.matches('.mainAnimatedPage, .tabContent'))) { schedule(); return; }
                continue;
            }
            const selector = context ? mountPoints + ', .actionSheet, .actionSheetScroller' : mountPoints;
            const changes = [...record.addedNodes, ...record.removedNodes].filter(element => element.nodeType === 1 && !element.matches('.dq-web-owned'));
            if (changes.length && target.matches(requestsHost)) {
                // Capture fast native loads that may finish before the next paint.
                if (enhancedQueue?.owner === target && !enhancedQueue.view.hidden && window.JellyfinEnhanced?.downloadsPage?._state?.isLoading)
                    enhancedQueue.refreshPending = true;
                schedule();
                return;
            }
            if (changes.some(element => element.matches(selector) || element.querySelector(selector))) { schedule(); return; }
        }
    }).observe(document.body, { childList: true, subtree: true, attributes: true,
        attributeFilter: ['class', 'hidden', 'data-media-id', 'data-tmdb-id', 'data-media-type'] });
    function refreshVisible() {
        if (!document.hidden && syncSession() && document.querySelector('.dq-bell')
            && Date.now() - lastNoticeRead >= 30000) void loadNotices();
        schedule();
    }
    function navigate() {
        context = null;
        const removal = document.querySelector('dialog.dq-web-owned[data-dq-removal-route]');
        if (removal?.open && removal.dataset.dqRemovalRoute !== location.href) removal.close();
        if (requestsNavigation && !onRequestsRoute()) finishRequestsNavigation();
        refreshVisible();
    }
    window.addEventListener('hashchange', navigate);
    window.addEventListener('popstate', navigate);
    window.addEventListener('storage', refreshVisible);
    window.addEventListener('resize', schedule);
    document.addEventListener('viewshow', schedule);
    document.addEventListener('viewhide', schedule);
    document.addEventListener('visibilitychange', () => { if (document.hidden) scheduleLocalNotices(); else refreshVisible(); });
    window.addEventListener('focus', refreshVisible);
    window.addEventListener('pagehide', event => { if (event instanceof PageTransitionEvent) { resetPrivate(); sessionKey = ''; } });
    window.addEventListener('pageshow', refreshVisible);
    window.addEventListener('suite-removal-changed', () => {
        itemStates.clear();
        document.querySelectorAll('.dq-media-action').forEach(control => delete control.dataset.removalSignature);
        if (calendarView) calendarView.dirty = true;
        schedule();
    });
    schedule();
}());
