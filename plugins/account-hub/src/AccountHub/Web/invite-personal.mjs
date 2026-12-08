const el = (tag, text, className) => {
    const node = document.createElement(tag);
    if (text) node.textContent = text;
    if (className) node.className = className;
    return node;
};
const button = (text, action, primary = false) => {
    const node = el('button', text, 'emby-button ' + (primary ? 'raised button-submit' : 'button-flat'));
    node.type = 'button';
    node.addEventListener('click', action);
    return node;
};
const formatDate = value => Number.isFinite(value) ? new Date(value).toLocaleString() : 'Unknown';
const statusLabels = {active:['Active','success'], pending_approval:['Awaiting approval','warning'], denied:['Denied','error'], expired:['Expired','neutral'], revoked:['Revoked','neutral'], archived:['Archived','neutral'], disabled:['Disabled','neutral']};
function mark(node, symbol, tone) {
    const icon = el('span', '', 'hubInviteGlyph');
    icon.dataset.symbol = symbol;
    icon.setAttribute('aria-hidden', 'true');
    node.prepend(icon);
    if (tone) node.dataset.tone = tone;
    return node;
}
function badge(state) {
    const [label, tone] = statusLabels[state] || ['Unavailable','neutral'];
    return mark(el('span', label, 'hubInviteBadge'), {success:'✓',warning:'◷',error:'×',neutral:'–'}[tone], tone);
}
let activeDialog;

function credential(server) {
    const matches = address => { try { return new URL(address).href.replace(/\/+$/, '') === server.href.replace(/\/+$/, ''); } catch { return false; } };
    try {
        const client = window.ApiClient;
        if (client) return matches(client.serverAddress()) ? client.accessToken() || null : null;
    } catch { return null; }
    const found = new Set();
    for (const name of ['sessionStorage', 'localStorage']) try {
        const saved = JSON.parse(window[name].getItem('jellyfin_credentials') || '{}');
        for (const row of saved.Servers || saved.servers || []) {
            if ([row.ManualAddress, row.LocalAddress, row.RemoteAddress, row.manualAddress, row.localAddress, row.remoteAddress].some(matches)) {
                const value = row.AccessToken || row.accessToken;
                if (value) found.add(value);
            }
        }
    } catch { /* An unavailable or ambiguous session cannot make commands. */ }
    return found.size === 1 ? [...found][0] : null;
}

export function openInvitations(base, opener = document.activeElement) {
    if (activeDialog) return;
    const sheet = new URL('assets/invite-dialog.css', base).href;
    if (![...document.head.querySelectorAll('link[rel="stylesheet"]')].some(link => link.href === sheet)) {
        const css = el('link'); css.rel = 'stylesheet'; css.href = sheet; document.head.append(css);
    }
    const server = new URL('../', base), session = credential(server), life = new AbortController();
    const dialog = el('dialog', '', 'dialog paperList hubInviteDialog');
    const title = el('h2', 'My invitations', 'formDialogHeaderTitle');
    title.id = 'hub-invitations-title'; dialog.setAttribute('aria-labelledby', title.id);
    const header = el('header', '', 'formDialogHeader formDialogHeader-clear hubInviteHeader');
    const close = button('', () => dispose());
    close.className = 'paper-icon-button-light hubInviteClose';
    close.setAttribute('aria-label', 'Close');
    close.title = 'Close';
    const icon = el('span', 'close', 'material-icons');
    icon.setAttribute('aria-hidden', 'true');
    close.append(icon);
    header.append(title, close);
    const body = el('div', '', 'hubInviteBody');
    const navigation = el('nav', '', 'hubInviteNav');
    navigation.hidden = true;
    navigation.setAttribute('aria-label', 'Invitation views');
    const status = el('p', '', 'hubInviteStatus');
    status.setAttribute('role', 'status');
    const issued = el('div', '', 'hubInviteIssued');
    const content = el('div', '', 'hubInviteContent');
    body.append(navigation, status, issued, content);
    dialog.append(header, body);
    document.body.append(dialog); activeDialog = dialog;
    let options, actor, busy = false, reloadRequired = false, view = 'mine', page = 0, focusNext;
    const size = 25, ownPath = 'self/invites';
    const mine = button('My invites', () => changeView('mine'));
    const approvals = button('Pending approvals', () => changeView('approvals'));
    navigation.append(mine);

    function erase(container) {
        for (const input of container.querySelectorAll('input, textarea')) input.value = '';
        container.replaceChildren();
    }
    function dispose(restore = true) {
        if (life.signal.aborted) return;
        life.abort();
        erase(issued); erase(content);
        dialog.remove(); activeDialog = null;
        if (restore && opener?.isConnected) opener.focus();
    }
    function live() {
        if (life.signal.aborted || credential(server) !== session) {
            dispose(false);
            throw new DOMException('Session changed', 'AbortError');
        }
    }
    async function request(path, body) {
        live();
        if (!session) throw Error('Sign in to Jellyfin, then reopen My invitations.');
        const response = await fetch(new URL('api/v1/' + path, base), {
            method: body ? 'POST' : 'GET', credentials: 'omit', cache: 'no-store',
            signal: life.signal,
            headers: { Authorization: 'MediaBrowser Token="' + session + '"', ...(body ? {'Content-Type':'application/json'} : {}) },
            ...(body ? { body: JSON.stringify(body) } : {})
        });
        live();
        const reply = await response.json().catch(() => null);
        live();
        if (reply?.data?.userId) {
            if (actor && actor !== reply.data.userId) { dispose(false); throw new DOMException('Account changed', 'AbortError'); }
            actor = reply.data.userId;
        }
        if (!response.ok || !reply?.ok) {
            const code = reply?.error?.code;
            if (response.status === 401 || response.status === 403) throw Error('You do not have permission for this action. Refresh or sign in again.');
            if (code === 'revision_changed' || code === 'command_conflict') throw Error('Invitations changed. Refresh before trying again.');
            if (code === 'invite_limits' || code === 'rate_limited' || code === 'invite_limit') throw Error('This invitation exceeds your allowed limits.');
            throw Error(body ? 'The change could not be confirmed. Refresh and check before trying again.' : 'Invitations could not be loaded. Try Refresh.');
        }
        return reply.data;
    }
    function requireCurrentList() {
        if (reloadRequired) throw Error('Refresh and check the invitation before submitting another change.');
    }
    async function write(path, body) {
        requireCurrentList();
        reloadRequired = true;
        return request(path, body);
    }
    function run(action, origin, loading = 'Working…') {
        if (busy || life.signal.aborted) return;
        busy = true;
        const controls = [...dialog.querySelectorAll('button, input, select, textarea')].filter(node => node !== close && !node.disabled && !node.readOnly);
        controls.forEach(node => node.disabled = true);
        status.textContent = loading;
        dialog.setAttribute('aria-busy', 'true');
        Promise.resolve().then(action).catch(error => {
            if (!life.signal.aborted) status.textContent = error instanceof TypeError ? 'Connection interrupted. Refresh and check before trying again.' : error.message;
        }).finally(() => {
            if (life.signal.aborted) return;
            busy = false;
            dialog.removeAttribute('aria-busy');
            controls.forEach(node => node.disabled = node.hasAttribute('data-invite-confirming'));
            const target = focusNext || (origin && !origin.isConnected ? content.querySelector('h3') : null);
            focusNext = null;
            target?.focus();
        });
    }
    function changeView(next) {
        if (busy || next === view) return;
        view = next; page = 0; erase(issued); erase(content);
        run(load, next === 'mine' ? mine : approvals, 'Loading invitations…');
    }
    function linkResult(result) {
        erase(issued);
        if (!result.oneTimeLink) {
            status.textContent = result.result?.linkInNotifications
                ? 'Open Notifications to view your replacement link once.'
                : 'Request saved. Your signup link will appear in Notifications after approval.';
            return;
        }
        const url = new URL(result.oneTimeLink, base);
        const signup = new URL('invite', base);
        if (url.origin !== signup.origin || url.pathname !== signup.pathname || url.search || !/^#token=[\w-]{43}$/.test(url.hash))
            throw Error('The link could not be displayed. Check My invitations before requesting another.');
        const input = el('input', '', 'emby-input');
        input.readOnly = true; input.dataset.issued = 'true'; input.setAttribute('aria-label', 'Signup link'); input.value = url.href;
        const copy = button('Copy link', async () => {
            try { live(); await navigator.clipboard.writeText(input.value); live(); status.textContent = 'Link copied.'; }
            catch { if (!life.signal.aborted) { input.focus(); input.select(); status.textContent = 'Copy the selected link.'; } }
        }, true);
        issued.append(el('strong', 'Signup link'), el('p', 'Copy it now. Getting a new link replaces this one.'), input, copy);
        status.textContent = 'Signup link ready.';
        focusNext = input;
    }
    function field(caption, input) {
        const label = el('label', '', 'hubInviteField');
        input.classList.add(input.localName === 'select' ? 'emby-select' :
            input.localName === 'textarea' ? 'emby-textarea' : 'emby-input');
        label.append(el('span', caption), input);
        return label;
    }
    function heading(text) {
        const node = el('h3', text); node.tabIndex = -1; return node;
    }
    async function needsProof() {
        const answer = await request('security/verification?risk=Configuration');
        if (typeof answer.required !== 'boolean') throw Error('Verification is unavailable. Try Refresh.');
        return answer.required;
    }
    function confirmAction(container, origin, {title, detail, label, proof, action, reason = false, tone, symbol}) {
        requireCurrentList();
        if (dialog.querySelector('.hubInviteConfirm')) throw Error('Finish or cancel the open confirmation first.');
        const form = el('form', '', 'hubInviteConfirm');
        const password = el('input');
        password.type = 'password'; password.autocomplete = 'one-time-code'; password.required = true;
        const explanation = reason ? el('textarea') : null;
        if (explanation) { explanation.maxLength = 500; explanation.rows = 3; }
        const commit = button(label, () => {}, !tone); commit.type = 'submit';
        if (symbol) mark(commit, symbol, tone);
        const dismiss = () => { erase(form); form.remove(); origin.removeAttribute('data-invite-confirming'); if (origin.isConnected) { origin.disabled = false; origin.focus(); } };
        form.append(heading(title), el('p', detail));
        if (explanation) form.append(field('Reason (optional)', explanation));
        if (proof) form.append(field('Verification code', password));
        const actions = el('div', '', 'hubInviteActions');
        actions.append(commit, button('Cancel', dismiss)); form.append(actions);
        container.append(form); origin.dataset.inviteConfirming = ''; origin.disabled = true; status.textContent = '';
        focusNext = explanation || (proof ? password : commit);
        form.addEventListener('submit', event => {
            event.preventDefault();
            if (busy) return;
            const code = proof ? password.value.trim() : null, text = explanation?.value.trim();
            password.value = '';
            if (explanation) explanation.value = '';
            run(async () => {
                try { await action(code, text); }
                catch (error) {
                    // An uncertain command must not be resubmitted from this
                    // confirmation. Refresh the durable invitation first.
                    form.remove();
                    origin.removeAttribute('data-invite-confirming');
                    if (origin.isConnected) origin.disabled = false;
                    throw error;
                }
            }, commit);
        });
    }
    function createForm() {
        const section = el('section', '', 'hubInviteCreate');
        section.append(heading('Create an invitation'));
        const admin = options.administrator ?? options.effective?.administrator;
        const profiles = admin ? options.profiles || [] : options.profile ? [options.profile] : [];
        if (!options.effective?.allowed || !profiles.length) {
            section.append(el('p', 'Invitation creation is not enabled for your account.')); return section;
        }
        const form = el('form'), fields = el('div', '', 'hubInviteFields');
        const profile = el('select');
        for (const p of profiles) profile.append(new Option(p.name, p.id));
        profile.value = options.profile?.id || profiles[0].id;
        profile.disabled = !admin;
        const uses = el('input'), expiry = el('input');
        uses.type = expiry.type = 'number'; uses.required = expiry.required = true;
        const bounds = () => {
            const p = profiles.find(p => p.id === profile.value); if (!p) return;
            uses.min = p.minUses; uses.max = p.maxUses; uses.value = p.defaultUses;
            expiry.min = p.minExpiryMinutes; expiry.max = p.maxExpiryMinutes; expiry.value = p.defaultExpiryMinutes;
        };
        bounds(); profile.addEventListener('change', bounds);
        if (admin) fields.append(field('Invite profile', profile));
        else {
            fields.append(el('p', 'Profile: ' + profiles[0].name));
            // The locked profile isn't sent by regular users.
        }
        fields.append(field('Signup uses', uses), field('Expires in (minutes)', expiry));
        const create = button('Create invitation', () => {}, true); create.type = 'submit';
        form.append(fields, create); section.append(form);
        form.addEventListener('submit', event => {
            event.preventDefault();
            if (busy || section.querySelector('.hubInviteConfirm')) return;
            const draft = { uses: Number(uses.value), expiresInMinutes: Number(expiry.value), ...(admin ? { profileId: profile.value } : {}) };
            run(async () => {
                requireCurrentList();
                erase(issued);
                const submit = async code => {
                    const revision = (await request(ownPath + '/options')).revision;
                    const result = await write(ownPath, { commandId: crypto.randomUUID(), revision, ...draft,
                        ...(admin ? {confirmation:'CONFIRM ACCOUNT HUB CHANGE', ...(code ? { stepUp: {code} } : {})} : {}) });
                    await load();
                    linkResult(result);
                };
                if (!admin) await submit(null);
                else confirmAction(section, create, { title:'Confirm invitation', detail:'Create this invitation with the selected profile and limits.',
                    label:'Confirm creation', proof:await needsProof(), action:submit });
            }, create);
        });
        return section;
    }
    function row(entry) {
        const review = view === 'approvals';
        const node = el('li', '', 'hubInviteRow');
        const text = el('div');
        const rowTitle = el('div', '', 'hubInviteRowTitle');
        rowTitle.append(el('strong', review ? entry.createdByName || 'Unknown creator' : entry.profileName || 'Signup invitation'), badge(entry.status));
        const meta = el('dl', '', 'hubInviteMeta');
        const add = (key, value) => { const pair = el('div'); pair.append(el('dt', key), el('dd', value)); meta.append(pair); };
        add('Signups', `${entry.completedUses ?? 0} / ${entry.maxUses}`);
        if (Number.isFinite(entry.createdAt)) add('Requested', formatDate(entry.createdAt));
        if (entry.status !== 'denied') add('Expires', formatDate(entry.expiresAt));
        if (review && entry.profileName) add('Profile', entry.profileName);
        text.append(rowTitle, meta);
        if (review && entry.note) text.append(el('p', entry.note, 'hubInviteNote'));
        if (!review && entry.denialReason) {
            const reason = el('p', '', 'hubInviteNote'); reason.append(el('strong', 'Denial reason: '), document.createTextNode(entry.denialReason)); text.append(reason);
        }
        const actions = el('div', '', 'hubInviteActions');
        const change = async (operation, code, reason) => {
            requireCurrentList();
            erase(issued);
            const { revision } = await request(ownPath + '/options');
            const path = (review ? 'invites' : ownPath) + '/' + encodeURIComponent(entry.id) + '/' + operation;
            const result = await write(path, {commandId:crypto.randomUUID(), revision, ...(operation === 'deny' && reason ? {reason} : {}),
                ...(review ? {confirmation:'CONFIRM ACCOUNT HUB CHANGE', ...(code ? {stepUp:{code}} : {})} : {})});
            await load();
            if (operation === 'resend') linkResult(result);
            else status.textContent = operation === 'approve' ? 'Invitation approved. The requester can view the link in Notifications.' : operation === 'deny' ? 'Invitation denied.' : 'Invitation revoked.';
        };
        if (review) {
            const approve = mark(button('Approve', () => run(async () => {
                requireCurrentList();
                if (dialog.querySelector('.hubInviteConfirm')) throw Error('Finish or cancel the open confirmation first.');
                if (await needsProof()) confirmAction(node, approve, {title:'Verify approval', detail:'Enter your verification code to approve this invitation.',
                    label:'Confirm approval', proof:true, symbol:'✓', tone:'success', action:code => change('approve', code)});
                else await change('approve');
            }, approve)), '✓', 'success');
            const deny = mark(button('Deny', () => run(async () => {
                requireCurrentList();
                confirmAction(node, deny, {title:'Deny invitation?', detail:'The requester can see the reason you enter.', label:'Deny invitation',
                    proof:await needsProof(), reason:true, symbol:'×', tone:'error', action:(code, reason) => change('deny', code, reason)});
            }, deny)), '×', 'error');
            for (const [decision, label, symbol] of [[approve, 'Approve', '✓'], [deny, 'Deny', '×']]) {
                const icon = el('span', symbol, 'hubInviteGlyph'); icon.setAttribute('aria-hidden', 'true');
                decision.replaceChildren(icon);
                decision.setAttribute('aria-label', label); decision.title = label;
                decision.classList.add('hubInviteIcon');
            }
            actions.append(approve, deny);
        } else if (['active', 'pending_approval'].includes(entry.status)) {
            const act = button('Revoke', () => run(() => confirmAction(node, act,
                {title:'Revoke invitation?', detail:'The signup link will stop working. Existing accounts are not removed.', label:'Revoke invitation', symbol:'×', tone:'error', action:() => change('revoke')}), act));
            actions.append(act);
        }
        if (!review && entry.status === 'active') {
            const rotate = button('Get new link', () => run(() => confirmAction(node, rotate, {
                title:'Replace signup link?', detail:'The previous link will stop working.', label:'Replace link', action:() => change('resend')
            }), rotate));
            actions.append(rotate);
        }
        node.append(text, actions);
        return node;
    }
    async function load() {
        options = await request(ownPath + '/options');
        const admin = options.administrator ?? options.effective?.administrator;
        if (!admin && view === 'approvals') { view = 'mine'; page = 0; }
        if (admin && !approvals.isConnected) navigation.append(approvals);
        if (!admin) approvals.remove();
        navigation.hidden = !admin;
        mine.setAttribute('aria-pressed', String(view === 'mine'));
        approvals.setAttribute('aria-pressed', String(view === 'approvals'));
        const path = view === 'mine' ? ownPath : 'invites/pending';
        let result = await request(path + '?skip=' + page * size + '&limit=' + size);
        if (page && !result.items.length) { page--; result = await request(path + '?skip=' + page * size + '&limit=' + size); }
        erase(content);
        if (view === 'mine') content.append(createForm());
        const listHead = el('div', '', 'hubInviteListHead');
        const refresh = button('Refresh', () => run(load, refresh, 'Loading invitations…'));
        listHead.append(heading(view === 'mine' ? 'Your invitations' : 'Awaiting approval'), refresh);
        content.append(listHead);
        const list = el('ul', '', 'hubInviteList');
        for (const entry of result.items) list.append(row(entry));
        if (result.items.length) content.append(list);
        else content.append(el('p', view === 'mine' ? 'No invitations yet.' : 'No invitations are waiting for approval.'));
        const pagination = el('div', '', 'hubInviteActions');
        const move = amount => { page += amount; run(load, null, 'Loading invitations…'); };
        if (page) pagination.append(button('Previous', () => move(-1)));
        if (result.items.length === size) pagination.append(button('Next', () => move(1)));
        content.append(pagination);
        reloadRequired = false;
        status.textContent = '';
    }
    function checkSession() { if (credential(server) !== session) dispose(false); }
    window.addEventListener('storage', checkSession, {signal:life.signal});
    document.addEventListener('visibilitychange', checkSession, {signal:life.signal});
    document.addEventListener('viewshow', checkSession, {signal:life.signal});
    window.addEventListener('hashchange', checkSession, {signal:life.signal});
    window.addEventListener('pagehide', () => dispose(false), {signal:life.signal});
    dialog.addEventListener('cancel', event => { event.preventDefault(); dispose(); });
    dialog.addEventListener('close', () => dispose());
    const outside = event => {
        if (event.target !== dialog) return false;
        const box = dialog.getBoundingClientRect();
        return event.clientX < box.left || event.clientX >= box.right || event.clientY < box.top || event.clientY >= box.bottom;
    };
    let startedOutside = false;
    dialog.addEventListener('pointerdown', event => { startedOutside = event.button === 0 && outside(event); });
    dialog.addEventListener('pointercancel', () => { startedOutside = false; });
    dialog.addEventListener('click', event => {
        if (startedOutside && outside(event)) dispose();
        startedOutside = false;
    });
    const retry = button('Refresh', () => run(load, retry, 'Loading invitations…'));
    content.append(retry);
    try { dialog.showModal(); }
    catch (error) { dispose(false); throw error; }
    close.focus();
    run(load, retry, 'Loading invitations…');
}

const fallback = document.getElementById('personal-invitations');
if (fallback) {
    const launcher = button('Open My invitations', () => openInvitations(new URL(document.baseURI), launcher), true);
    fallback.append(launcher);
    launcher.click();
}
