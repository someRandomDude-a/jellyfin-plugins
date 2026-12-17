import { invitationTime, watchInvitations } from './invite-live.mjs';

const el = (tag, text, className) => {
    const node = document.createElement(tag);
    if (text) node.textContent = text;
    if (className) node.className = className;
    return node;
};
const button = (text, action, primary = false) => {
    const node = el('button', text, 'emby-button ' + (primary ? 'raised button-submit' : 'raised'));
    node.type = 'button';
    node.addEventListener('click', action);
    return node;
};
function commandId() {
    if (crypto.randomUUID) return crypto.randomUUID();
    const bytes = crypto.getRandomValues(new Uint8Array(16));
    bytes[6] = (bytes[6] & 0x0f) | 0x40;
    bytes[8] = (bytes[8] & 0x3f) | 0x80;
    const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
    return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join('-');
}
const statusLabels = {active:['Active','success'], pending_approval:['Awaiting approval','warning'], redeemed:['Fully used','neutral'], denied:['Denied','error'], expired:['Expired','neutral'], revoked:['Revoked','neutral'], archived:['Archived','neutral'], disabled:['Disabled','neutral']};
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

export function openInvitations(base, opener = document.activeElement, profile = false) {
    if (activeDialog) return;
    const sheet = new URL('assets/invite-dialog.css', base).href;
    if (![...document.head.querySelectorAll('link[rel="stylesheet"]')].some(link => link.href === sheet)) {
        const css = el('link'); css.rel = 'stylesheet'; css.href = sheet; document.head.append(css);
    }
    const server = new URL('../', base), session = credential(server), life = new AbortController();
    const dialog = el('dialog', '', 'dialog paperList hubInviteDialog');
    const title = el('h2', profile ? 'My account' : 'My invitations', 'formDialogHeaderTitle');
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
    content.tabIndex = -1;
    body.append(navigation, status, issued, content);
    dialog.append(header, body);
    document.body.append(dialog); activeDialog = dialog;
    let options, actor, busy = false, reloadRequired = false, view = 'mine', page = 0, focusNext;
    let confirmation, updatePending = false, expiryTimer;
    const size = 25, ownPath = 'self/invites';
    const openedLinks = new Map(), attemptedLinks = new Set();
    const mine = button('Mine', () => changeView('mine'));
    const approvals = button('Pending approvals', () => changeView('approvals'));
    navigation.append(mine);

    function erase(container) {
        for (const input of container.querySelectorAll('input, textarea')) input.value = '';
        container.replaceChildren();
    }
    function dispose(restore = true) {
        if (life.signal.aborted) return;
        life.abort();
        clearTimeout(expiryTimer);
        confirmation?.dismiss(false);
        openedLinks.clear();
        attemptedLinks.clear();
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
        if (!session) throw Error('Sign in to Jellyfin, then reopen this window.');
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
            if (profile) {
                if (code === 'invalid_username') throw Error('Choose another username.');
                if (code === 'rate_limited') throw Error('Wait a minute before trying again.');
                if (code === 'invalid_request') throw Error('Check the email address.');
                throw Error(body ? 'Result unconfirmed. Check your account before trying again.' : 'Account details unavailable.');
            }
            if (response.status === 401 || response.status === 403) throw Error('You do not have permission for this action.');
            if (code === 'revision_changed' || code === 'command_conflict') throw Error('The invitation changed.');
            if (code === 'invite_link_unavailable') return null;
            if (code === 'invite_limits' || code === 'rate_limited' || code === 'invite_limit') throw Error('This invitation exceeds your allowed limits.');
            throw Error(body ? 'The change could not be confirmed.' : 'Invitations could not be loaded.');
        }
        return reply.data;
    }
    async function requireCurrentList() {
        if (!reloadRequired) return true;
        await load();
        status.textContent = 'Invitations updated.';
        return false;
    }
    async function write(path, body) {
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
        Promise.resolve().then(action).catch(async error => {
            if (life.signal.aborted) return;
            const message = error instanceof TypeError ? 'Connection interrupted.' : error.message;
            if (reloadRequired) {
                try { await load(); }
                catch { /* Block further writes until the list can be read. */ }
            }
            if (!life.signal.aborted) status.textContent = message;
        }).finally(() => {
            if (life.signal.aborted) return;
            busy = false;
            dialog.removeAttribute('aria-busy');
            controls.forEach(node => node.disabled = false);
            const target = focusNext || (origin && !origin.isConnected ? content : null);
            focusNext = null;
            target?.focus();
            if (updatePending && !confirmation) queueUpdate();
        });
    }
    function queueUpdate() {
        updatePending = true;
        if (busy || confirmation || life.signal.aborted) return;
        updatePending = false;
        const previousStatus = view === 'approvals' ? status.textContent : '';
        run(async () => {
            await load();
            if (!status.textContent) status.textContent = previousStatus;
        }, null, '');
    }
    function changeView(next) {
        if (busy || next === view) return;
        view = next; page = 0; erase(issued); erase(content);
        run(load, next === 'mine' ? mine : approvals, 'Loading…');
    }
    function signupLink(value) {
        const url = new URL(value, base);
        const signup = new URL('invite', base);
        if (url.origin !== signup.origin || url.pathname !== signup.pathname || url.search || !/^#token=[\w-]{43}$/.test(url.hash))
            throw Error('The link could not be displayed. Check My invitations before requesting another.');
        return url.href;
    }
    function showLink(container, url) {
        erase(container);
        const input = el('input', '', 'emby-input');
        input.readOnly = true; input.dataset.issued = 'true'; input.setAttribute('aria-label', 'Signup link'); input.value = url;
        const copy = button('Copy link', async () => {
            try { live(); await navigator.clipboard.writeText(input.value); live(); status.textContent = 'Link copied.'; }
            catch { if (!life.signal.aborted) { input.focus(); input.select(); status.textContent = 'Copy the selected link.'; } }
        }, true);
        const line = el('div', '', 'hubInviteLinkLine');
        line.append(input, copy); container.append(line);
        return input;
    }
    function linkResult(result) {
        if (result.oneTimeLink) {
            focusNext = showLink(issued, signupLink(result.oneTimeLink));
            status.textContent = 'Signup link ready.';
        } else if (!result.result?.linkInNotifications) {
            status.textContent = 'Awaiting approval.';
        }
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
        if (typeof answer.required !== 'boolean') throw Error('Verification is unavailable.');
        return answer.required;
    }
    function confirmAction(origin, {title, detail, label, proof, action, reason = false, tone, symbol}) {
        if (confirmation) return;
        const popup = el('dialog', '', 'hubInviteDialog hubInviteSmallDialog');
        popup.setAttribute('aria-label', title);
        const form = el('form', '', 'hubInvitePopupBody hubInviteConfirm');
        const password = el('input');
        password.type = 'password'; password.autocomplete = 'one-time-code'; password.required = true;
        const explanation = reason ? el('textarea') : null;
        if (explanation) { explanation.maxLength = 500; explanation.rows = 3; }
        const commit = button(label, () => {}, !tone); commit.type = 'submit';
        if (symbol) mark(commit, symbol, tone);
        const dismiss = (update = true) => {
            erase(form); popup.close(); popup.remove(); confirmation = null;
            if (origin.isConnected && !life.signal.aborted) origin.focus();
            if (update && updatePending) queueUpdate();
        };
        form.append(heading(title));
        if (detail) form.append(el('p', detail));
        if (explanation) form.append(field('Reason (optional)', explanation));
        if (proof) form.append(field('Verification code', password));
        const actions = el('div', '', 'hubInviteActions');
        const cancel = button('Cancel', () => dismiss());
        actions.append(commit, cancel); form.append(actions);
        popup.append(form); document.body.append(popup); popup.showModal();
        confirmation = { dismiss };
        popup.addEventListener('cancel', event => { event.preventDefault(); dismiss(); });
        let pressedOutside = false;
        const outside = event => {
            const box = popup.getBoundingClientRect();
            return event.target === popup && (event.clientX < box.left || event.clientX >= box.right || event.clientY < box.top || event.clientY >= box.bottom);
        };
        popup.addEventListener('pointerdown', event => { pressedOutside = outside(event); });
        popup.addEventListener('click', event => { if (pressedOutside && outside(event)) dismiss(); pressedOutside = false; });
        status.textContent = '';
        (explanation || (proof ? password : cancel)).focus();
        form.addEventListener('submit', event => {
            event.preventDefault();
            if (busy) return;
            const code = proof ? password.value.trim() : null, text = explanation?.value.trim();
            dismiss(false);
            run(() => action(code, text), origin);
        });
    }
    function createForm() {
        const section = el('section', '', 'hubInviteCreate');
        const admin = options.administrator ?? options.effective?.administrator;
        const legacy = admin && options.legacyCreation === true;
        const profiles = legacy
            ? [{ id: '', minUses: 1, maxUses: 100, defaultUses: 1, minExpiryMinutes: 15, maxExpiryMinutes: 43200, defaultExpiryMinutes: 10080 }]
            : admin ? options.profiles || [] : options.profile ? [options.profile] : [];
        if ((!legacy && !options.effective?.allowed) || !profiles.length) {
            return null;
        }
        const form = el('form'), fields = el('div', '', 'hubInviteFields');
        const profile = el('select'), template = el('select'), note = el('input');
        note.maxLength = 500;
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
        if (legacy) {
            const advanced = el('details'), choices = el('div', '', 'hubInviteActions');
            advanced.append(el('summary', 'Access template and note'), field('Access template', template), choices, field('Private administrator note (optional)', note));
            template.append(new Option('Native defaults', ''));
            let skip = 0;
            async function templates(offset) {
                const result = await request(`group-policy/groups?skip=${offset}&limit=100`);
                if (!template.isConnected) return;
                const saved = template.selectedOptions[0], selected = template.value;
                template.replaceChildren(new Option('Native defaults', ''), ...(result.items || []).map(item => new Option(item.name, item.id)));
                if (selected && ![...template.options].some(option => option.value === selected)) template.append(saved);
                template.value = selected; skip = offset;
                choices.replaceChildren();
                if (skip) choices.append(button('Previous templates', () => run(() => templates(skip - 100))));
                if (skip + 100 < result.total) choices.append(button('Next templates', () => run(() => templates(skip + 100))));
            }
            advanced.addEventListener('toggle', () => {
                if (!advanced.open || choices.dataset.loaded) return;
                choices.dataset.loaded = 'true';
                run(async () => {
                    try { await templates(0); }
                    catch (error) { delete choices.dataset.loaded; throw error; }
                });
            });
            fields.append(advanced);
        } else if (admin) fields.append(field('Profile', profile));
        else {
            fields.append(el('p', 'Profile: ' + profiles[0].name));
            // The locked profile isn't sent by regular users.
        }
        fields.append(field('Signup uses', uses), field('Expires in (minutes)', expiry));
        const create = button('Create', () => {}, true); create.type = 'submit';
        create.setAttribute('aria-label', 'Create invitation');
        form.append(fields, create); section.append(form);
        form.addEventListener('submit', event => {
            event.preventDefault();
            if (busy || confirmation) return;
            const expiresInMinutes = Number(expiry.value);
            const draft = legacy ? { maxUses: Number(uses.value), expiresInMinutes, groupId: template.value || null, note: note.value }
                : { uses: Number(uses.value), expiresInMinutes, ...(admin ? { profileId: profile.value } : {}) };
            run(async () => {
                if (!await requireCurrentList()) return;
                erase(issued);
                const submit = async code => {
                    const revision = (await request(ownPath + '/options')).revision;
                    const result = await write(legacy ? 'invites' : ownPath, { commandId: commandId(), revision, ...draft,
                        ...(admin ? {confirmation:'CONFIRM ACCOUNT HUB CHANGE', ...(code ? { stepUp: {code} } : {})} : {}) });
                    if (legacy && result.token) result.oneTimeLink = 'invite#token=' + result.token;
                    if (result.oneTimeLink) linkResult(result);
                    await load();
                    if (result.oneTimeLink) status.textContent = 'Signup link ready.';
                    else linkResult(result);
                };
                if (!admin || !await needsProof()) await submit(null);
                else confirmAction(create, { title:'Verify invitation creation', label:'Create invitation', proof:true, action:submit });
            }, create);
        });
        return section;
    }
    function row(entry, pendingLinks) {
        const review = view === 'approvals';
        if (['active','pending_approval'].includes(entry.status) && Number.isFinite(entry.expiresAt) && entry.expiresAt <= Date.now())
            entry = { ...entry, status: 'expired' };
        const node = el('li', '', 'hubInviteRow');
        node.dataset.tone = statusLabels[entry.status]?.[1] || 'neutral';
        const text = el('div');
        const rowTitle = el('div', '', 'hubInviteRowTitle');
        const name = review ? entry.createdByName || 'Unknown creator' : entry.profileName;
        if (name) rowTitle.append(el('strong', name));
        rowTitle.append(badge(entry.status));
        const meta = el('dl', '', 'hubInviteMeta');
        const add = (key, value) => { const pair = el('div'); pair.append(el('dt', key), el('dd', value)); meta.append(pair); };
        add('Signups', `${entry.completedUses ?? 0} / ${entry.maxUses}`);
        if (Number.isFinite(entry.createdAt)) add('Requested', invitationTime(entry.createdAt));
        if (Number.isFinite(entry.expiresAt) && entry.status !== 'denied') add('Expires', invitationTime(entry.expiresAt));
        if (review && entry.profileName) add('Profile', entry.profileName);
        text.append(rowTitle, meta);
        if (review && entry.dailyLimit != null) {
            const quota = mark(el('span', `${entry.dailyUsed} / ${entry.dailyLimit} today`, 'hubInviteBadge hubInviteQuota'), '◷',
                entry.dailyUsed >= entry.dailyLimit ? 'warning' : 'neutral');
            quota.title = 'Invitation requests in the last 24 hours';
            text.append(quota);
        }
        if (review && entry.note) text.append(el('p', entry.note, 'hubInviteNote'));
        if (!review && entry.denialReason) {
            const reason = el('p', '', 'hubInviteNote'); reason.append(el('strong', 'Denial reason: '), document.createTextNode(entry.denialReason)); text.append(reason);
        }
        const actions = el('div', '', 'hubInviteActions');
        let replacement;
        const change = async (operation, code, reason) => {
            if (!await requireCurrentList()) return;
            erase(issued);
            const { revision } = await request(ownPath + '/options');
            const path = (review ? 'invites' : ownPath) + '/' + encodeURIComponent(entry.id) + '/' + operation;
            let result;
            try {
                result = await write(path, {commandId:commandId(), revision, ...(operation === 'deny' && reason ? {reason} : {}),
                    ...(review ? {approvalSnapshot:entry.approvalSnapshot, confirmation:'CONFIRM ACCOUNT HUB CHANGE', ...(code ? {stepUp:{code}} : {})} : {})});
            } catch (error) {
                if (!review || life.signal.aborted) throw error;
                const current = await request('invites/' + encodeURIComponent(entry.id)).catch(() => null);
                const expected = operation === 'approve' ? 'active' : 'denied';
                await load().catch(() => {});
                status.textContent = current?.invitation?.status === expected ? `Invitation ${operation === 'approve' ? 'approved' : 'denied'}.`
                    : current?.invitation?.status === 'pending_approval' ? (current.invitation.approvalSnapshot !== entry.approvalSnapshot
                        ? 'The request changed. Review the updated details.' : error instanceof TypeError ? 'Connection interrupted.' : error.message)
                        : current?.invitation ? 'The request is no longer awaiting approval.' : 'The decision could not be confirmed.';
                return;
            }
            if (!review) {
                openedLinks.delete(entry.id);
                attemptedLinks.delete(entry.id);
            }
            if (operation === 'resend') linkResult(result);
            await load();
            if (operation === 'resend') {
                if (result.oneTimeLink) status.textContent = 'Signup link ready.';
            }
            else status.textContent = operation === 'approve' ? 'Invitation approved. The requester can copy the link from My invitations.' : operation === 'deny' ? 'Invitation denied.' : 'Invitation revoked.';
        };
        if (review) {
            const approve = mark(button('Approve', () => run(async () => {
                if (!await requireCurrentList()) return;
                if (await needsProof()) confirmAction(approve, {title:'Verify approval',
                    label:'Confirm approval', proof:true, symbol:'✓', tone:'success', action:code => change('approve', code)});
                else await change('approve');
            }, approve)), '✓', 'success');
            const deny = mark(button('Deny', () => run(async () => {
                if (!await requireCurrentList()) return;
                confirmAction(deny, {title:'Deny invitation?', detail:'The requester can see the reason.', label:'Deny invitation',
                    proof:await needsProof(), reason:true, symbol:'×', tone:'error', action:(code, reason) => change('deny', code, reason)});
            }, deny)), '×', 'error');
            actions.append(approve, deny);
        } else if (['active', 'pending_approval'].includes(entry.status)) {
            const act = mark(button('Revoke', () => run(() => confirmAction(act,
                {title:'Revoke invitation?', detail:'The signup link will stop working. Existing accounts are not removed.', label:'Revoke invitation', symbol:'×', tone:'error', action:() => change('revoke')}), act)), '×', 'error');
            actions.append(act);
        }
        if (!review && entry.status === 'active' && (!Number.isFinite(entry.expiresAt) || entry.expiresAt > Date.now()) && entry.reservedUses < entry.maxUses) {
            const rotate = button('Get new link', () => run(() => confirmAction(rotate, {
                title:'Replace signup link?', detail:'The previous link will stop working.', label:'Replace link', action:() => change('resend')
            }), rotate));
            replacement = rotate;
            if (!entry.linkReady || attemptedLinks.has(entry.id) || openedLinks.has(entry.id)) actions.prepend(rotate);
        }
        node.append(text, actions);
        if (!review && entry.status === 'active' && (!Number.isFinite(entry.expiresAt) || entry.expiresAt > Date.now()) && entry.reservedUses < entry.maxUses) {
            if (entry.linkReady && openedLinks.delete(entry.id)) attemptedLinks.delete(entry.id);
            const existing = openedLinks.get(entry.id);
            if (existing || entry.linkReady) {
                const link = el('div', '', 'hubInviteIssued');
                node.append(link);
                if (existing) showLink(link, existing);
                else pendingLinks.push({ entry, link, replacement, actions });
            }
        } else if (!review) openedLinks.delete(entry.id);
        return node;
    }
    let revealWhenVisible = false;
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
        const previousForm = content.querySelector('.hubInviteNew');
        previousForm?.remove();
        erase(content);
        const list = el('ul', '', 'hubInviteList');
        const pendingLinks = [];
        for (const entry of result.items) list.append(row(entry, pendingLinks));
        if (result.items.length) content.append(list);
        else if (view === 'approvals') content.append(el('p', 'Nothing to review.'));
        const pagination = el('div', '', 'hubInviteActions');
        const move = amount => { page += amount; run(load, null, 'Loading…'); };
        if (page) pagination.append(button('Previous', () => move(-1)));
        if (result.items.length === size) pagination.append(button('Next', () => move(1)));
        content.append(pagination);
        if (view === 'mine') {
            const form = previousForm?.querySelector('.hubInviteCreate') || createForm();
            if (form) {
                const create = el('div', '', 'hubInviteNew');
                if (result.items.length) {
                    const details = el('details');
                    details.open = previousForm?.firstElementChild?.open === true;
                    details.append(el('summary', 'New'), form);
                    create.append(details);
                } else create.append(form);
                content.prepend(create);
            } else {
                content.prepend(el('p', 'You can’t create invitations with this account.'));
            }
        }
        clearTimeout(expiryTimer);
        const nextExpiry = Math.min(...result.items.map(item => item.expiresAt).filter(value => Number.isFinite(value) && value > Date.now()), Infinity);
        if (Number.isFinite(nextExpiry)) expiryTimer = setTimeout(queueUpdate, Math.min(nextExpiry - Date.now() + 100, 2147483647));
        reloadRequired = false;
        revealWhenVisible = false;
        let failed = false;
        // Redeem the same protected, single-use display capsule as Notifications.
        // Do not repeat an uncertain reveal from the same open dialog.
        for (const { entry, link, replacement, actions } of pendingLinks) {
            if (document.hidden) { revealWhenVisible = true; break; }
            const { id } = entry;
            if (attemptedLinks.has(id)) { failed = true; continue; }
            attemptedLinks.add(id);
            if (!replacement.isConnected) actions.prepend(replacement);
            try {
                const result = await request(`${ownPath}/${encodeURIComponent(id)}/link/view`, {});
                if (!result?.oneTimeLink) { failed = true; continue; }
                const url = signupLink(result.oneTimeLink);
                openedLinks.set(id, url);
                showLink(link, url);
                if (!Number.isFinite(entry.expiresAt)) updatePending = true;
            } catch (error) {
                if (life.signal.aborted) throw error;
                failed = true;
            }
        }
        status.textContent = failed ? 'A link could not be displayed. Use Get new link to replace it.' : '';
    }
    function checkSession() { if (credential(server) !== session) dispose(false); }
    window.addEventListener('storage', checkSession, {signal:life.signal});
    document.addEventListener('visibilitychange', () => {
        checkSession();
        if (!document.hidden && view === 'mine' && revealWhenVisible) queueUpdate();
    }, {signal:life.signal});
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
    try { dialog.showModal(); }
    catch (error) { dispose(false); throw error; }
    close.focus();
    if (profile) {
        run(async () => {
            const data = await request('profile');
            status.textContent = '';
            dialog.classList.add('hubProfile');
            const edit = (caption, type, value, action, help, save) => {
                const group = el('section'), label = el('label', caption, 'inputLabel');
                const input = el('input', '', 'emby-input');
                input.type = type; input.id = label.htmlFor = 'profile-' + type;
                input.value = value || ''; input.maxLength = type === 'email' ? 254 : 64;
                input.autocomplete = type === 'email' ? 'email' : 'username';
                input.required = true;
                const submit = button(action, () => {
                    if (input.reportValidity()) run(() => save(input.value), submit);
                }, true);
                group.append(label, input, el('small', help), submit);
                content.append(group);
            };
            if (data.rename) edit('Username', 'text', data.username, 'Change username', 'Also changes your sign-in name.', async username => {
                await request('profile/username', {username, previous:data.username});
                data.username = username;
                status.textContent = 'Username changed. Use it next time you sign in.';
            });
            else content.append(el('strong', data.username));
            if (data.enabled) edit('Security email', 'email', data.email, 'Send confirmation',
                data.email ? 'Your verified address stays active until you confirm the new one.' : 'Optional · For 2FA and password resets only.',
                async email => {
                    await request('profile/email', {email});
                    status.textContent = 'Check your inbox. The confirmation link expires in 30 minutes.';
                });
            const security = el('section');
            security.append(el('strong', 'Two-factor authentication · ' + (data.factor == null ? 'Unavailable' : data.factor ? 'On' : 'Off')));
            if (data.factor != null) {
                const setup = el('a', 'Manage 2FA', 'button-link');
                setup.href = new URL('TwoFactorAuth/Setup', server).href;
                security.append(setup);
                if (data.enabled && data.email) {
                    const send = (kind, label) => button(label, () => run(async () => {
                        await request('profile/link', {kind});
                        status.textContent = 'Check your verified inbox.';
                    }));
                    security.append(send('setup', 'Email 2FA status and setup link'));
                    if (data.reset) security.append(send('reset', 'Email password reset link'), el('small', 'Reset requires a verified Jellyfin session.'));
                }
            }
            content.append(security);
        }, null, 'Loading…');
        return;
    }
    run(load, null, 'Loading…');
    watchInvitations(base, () => credential(server) === session ? session : null, life.signal, queueUpdate);
}

const fallback = document.getElementById('personal-invitations');
if (fallback) {
    const launcher = button('Open My invitations', () => openInvitations(new URL(document.baseURI), launcher), true);
    fallback.append(launcher);
    launcher.click();
}
