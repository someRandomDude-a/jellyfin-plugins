(async () => {
    'use strict';
    if (window.privateSyncPlayLoaded) return;
    window.privateSyncPlayLoaded = true;
    const root = new URL('../', document.currentScript.src);
    const inviteKey = 'PrivateSyncPlay.Invite:' + root.pathname;
    // Capture before awaiting UI loading or login navigation. Never use an unknown route hash for new links.
    let pending, inviteAttempts = 0, inviteExpires = 0, retryAt = 0, twoFactorPending = false;
    try {
        const legacy = new URLSearchParams(location.hash.slice(1)).get('privateSyncPlayInvite');
        if (legacy && /^[a-f0-9]{64}$/i.test(legacy)) {
            sessionStorage.setItem(inviteKey, JSON.stringify({ token: legacy, expires: Date.now() + 30 * 60000 }));
            history.replaceState(null, '', location.pathname + location.search);
            // Older bookmarked account links may already have been parsed as a missing app route.
            location.replace(new URL('../web/index.html', root).href);
            return;
        }
        const saved = JSON.parse(sessionStorage.getItem(inviteKey) || 'null');
        if (saved?.expires > Date.now() && /^[a-f0-9]{64}$/i.test(saved.token)) {
            pending = saved.token;
            inviteExpires = saved.expires;
        }
        else sessionStorage.removeItem(inviteKey);
    } catch { /* Storage failure must not break the normal Jellyfin web app. */ }
    const UI = await (window.privateSyncPlayUILoading ||= new Promise((resolve, reject) => {
        if (window.PrivateSyncPlayUI) { resolve(window.PrivateSyncPlayUI); return; }
        const script = document.createElement('script'); script.src = new URL('assets/ui.js', root).href;
        script.onload = () => resolve(window.PrivateSyncPlayUI); script.onerror = reject; document.head.append(script);
    }));
    let current, launcher, playerLauncher, joining = false, activeClient, activeToken;
    let inviteTimer, shellQueued = false;
    const toolbarButtons = ['button[aria-controls="app-sync-play-menu"]', '.headerSyncButton', '.btnSyncPlay',
        '.skinHeader .headerRight button.paper-icon-button-light', 'header .MuiToolbar-root button.MuiIconButton-root'];
    const toolbarRoots = 'header, .skinHeader, .headerRight, .MuiToolbar-root';
    const playerControls = '#videoOsdPage .videoOsdBottom-maincontrols .buttons';
    const shellRoots = toolbarRoots + ', #videoOsdPage';
    const normalize = x => Array.isArray(x) ? x.map(normalize) : x && typeof x === 'object'
        ? Object.fromEntries(Object.entries(x).map(([k, v]) => [k[0].toLowerCase() + k.slice(1), normalize(v)])) : x;
    function api() { return window.ApiClient; }
    async function request(path, method = 'GET', body) {
        const epoch = UI.navigationEpoch;
        const client = api(), token = client?.accessToken();
        if (!token) throw UI.localError('authentication');
        if (new URL(client.getUrl('PrivateSyncPlay/Me')).href !== new URL('Me', root).href) throw UI.localError('authentication');
        const stale = () => epoch !== UI.navigationEpoch || client !== api() || client.accessToken() !== token;
        try {
            const result = await client.ajax({ url: client.getUrl(path), type: method,
                data: body === undefined ? undefined : JSON.stringify(body), contentType: 'application/json',
                dataType: method === 'GET' || path.endsWith('/Invites') || path.endsWith('/Groups') ? 'json' : undefined });
            if (stale()) throw new DOMException('View closed', 'AbortError');
            return normalize(result);
        } catch (error) {
            if (stale() || error?.name === 'AbortError') throw new DOMException('View closed', 'AbortError');
            throw UI.authError ? UI.authError(error) : error;
        }
    }
    function error(message,detail) {
        if (!current?.dialog.open) { current = UI.dialog('Watch parties'); current.dialog.showModal(); }
        UI.message(current.feedback, message, true,detail);
    }
    function action(label, parent, run, kind = 'default', id) {
        const button = UI.button(label, parent, run, kind);
        button.classList.remove('block');
        if (id) button.dataset.pspAction = id;
        return button;
    }
    function description(text, parent) { return UI.element('p', text, parent, 'fieldDescription'); }
    function disclosure(label, content, open = false) {
        const details = UI.element('details', null, content, 'privateSyncPlayDisclosure');
        UI.element('summary', label, details);
        details.open = open;
        return details;
    }
    function joinError(e, path) {
        if (e.name === 'AbortError') return;
        const status = e.status;
        let message = e.message;
        if (e.code !== 'two_factor_required') {
            if (status === 404 || status === 410) message = path.endsWith('JoinCode')
                ? 'Check the join code and try again.' : path.endsWith('JoinInvite')
                    ? 'Ask the host for a fresh invitation.' : 'That party is no longer available.';
            else if (status === 403) message = 'Could not join. Ask the host to check access for your account.';
            else if (status === 409) message = 'Could not join. Ask the host to check for an open seat.';
            else if (!status || status >= 500) message = 'Could not confirm the change. Check your current party before trying again.';
        }
        error(message, e.errorId ? 'Error ID: ' + e.errorId : undefined);
        if (!current.workspace) action('Open Watch parties', current.content, show, 'primary');
    }
    async function joinSession(path, body) {
        if (joining) return;
        const panel = current;
        joining = true;
        try {
            const me = await request('PrivateSyncPlay/Me');
            if (!panel?.dialog.open) return;
            if (!me.realtimeReady) throw UI.localError('device_connecting');
            if (panel.finishPermissions && !await panel.finishPermissions()) return;
            if (!panel.dialog.open) return;
            UI.disposeDialogs();
            current = null;
            try { await request(path, 'POST', body); }
            catch (e) { joinError(e, path); }
        } finally { joining = false; }
    }
    async function createSession(panel, submit, body) {
        if (joining) return;
        joining = true;
        try {
            const me = await request('PrivateSyncPlay/Me');
            if (!panel.dialog.open) return;
            if (!me.realtimeReady) throw UI.localError('device_connecting');
            UI.message(panel.feedback, 'Creating party…');
            let created;
            try {
                created = await request('PrivateSyncPlay/Groups', 'POST', body);
            } catch (error) {
                if (error.name === 'AbortError' || !panel.dialog.open) return;
                if (error.status && error.status < 500) throw error;
            }
            if (!panel.dialog.open) return;
            // Creation does not need to hand away the dialog. Refresh authoritative
            // membership even if the response was lost, without resending the create.
            submit.hidden = true;
            try {
                const view = await reloadView(panel);
                if (!panel.dialog.open) return;
                submit.hidden = false;
                const party = view?.me.party;
                if (created?.groupId && party?.id === created.groupId) {
                    UI.message(panel.feedback, 'Party created.');
                } else if (created) {
                    UI.message(panel.feedback, 'The party was created but is no longer active on this device.', true);
                } else if (party) {
                    UI.message(panel.feedback, 'Your party is active.');
                } else {
                    UI.message(panel.feedback, 'Could not confirm creation. Check your current party before trying again.', true);
                }
                if (party && !panel.dialog.contains(document.activeElement)) panel.title.focus({ preventScroll: true });
            } catch (error) {
                if (error.name !== 'AbortError' && panel.dialog.open)
                    UI.message(panel.feedback, created ? 'Party created. Reopen Watch parties to load it.' : 'Could not confirm creation. Reopen Watch parties to check.', true);
            }
        } finally { joining = false; }
    }
    function confirm(title, text, run, label = 'Confirm') {
        let pending = false;
        const popup = UI.dialog(title, () => !pending);
        const warning = description(text, popup.content);
        const actions = UI.element('div', null, popup.content, 'privateSyncPlayConfirmActions');
        const cancel = action('Cancel', actions, () => popup.dialog.close());
        popup.dialog.classList.add('privateSyncPlayCompactConfirm');
        popup.close.remove();
        cancel.autofocus = true;
        warning.id = popup.dialog.id + '-warning';
        popup.dialog.setAttribute('aria-describedby', warning.id);
        action(label, actions, async () => {
            pending = cancel.disabled = true;
            try {
                await run();
                popup.dialog.close();
            } finally {
                pending = cancel.disabled = false;
            }
        }, 'delete');
        popup.dialog.showModal();
    }
    function switchField(label, checked, parent) {
        const row = UI.element('label', null, parent, 'privateSyncPlaySwitch');
        const input = UI.element('input', null, row);
        input.type = 'checkbox';
        input.setAttribute('role', 'switch');
        input.checked = checked;
        UI.element('span', null, row, 'privateSyncPlaySwitchTrack').setAttribute('aria-hidden', 'true');
        UI.element('span', label, row);
        return input;
    }
    function tableFor(parent, label, columns) {
        const scroll = UI.element('div', null, parent, 'privateSyncPlayTableScroll');
        scroll.tabIndex = 0;
        scroll.setAttribute('role', 'region');
        scroll.setAttribute('aria-label', label);
        const table = UI.element('table', null, scroll, 'detailTable privateSyncPlayTable');
        table.setAttribute('aria-label', label);
        const head = UI.element('tr', null, UI.element('thead', null, table));
        for (const title of columns) UI.element('th', title, head, 'detailTableHeaderCell').scope = 'col';
        return UI.element('tbody', null, table);
    }
    function updateRows(body, records, keyOf, updateRow) {
        const focus = body.contains(document.activeElement) ? document.activeElement : null;
        const previous = new Map([...body.children].map(row => [row.dataset.key, row]));
        const present = new Set(records.map(keyOf));
        for (const [key, row] of previous) if (!present.has(key)) row.remove();
        let next = body.firstElementChild;
        for (const record of records) {
            const key = keyOf(record);
            const row = previous.get(key) || UI.element(body.tagName === 'TBODY' ? 'tr' : 'div');
            row.dataset.key = key;
            updateRow(row, record);
            if (row !== next) body.insertBefore(row, next);
            next = row.nextElementSibling;
        }
        if (focus && document.activeElement !== focus) {
            if (focus.isConnected && !focus.closest('[hidden]')) focus.focus({ preventScroll: true });
            else (body.closest('[role="region"]') || body.closest('details')?.querySelector('summary'))?.focus({ preventScroll: true });
        }
    }
    function ownerManagement(panel, me, content) {
        const base = 'PrivateSyncPlay/Groups/' + me.party.id;
        const epoch = UI.navigationEpoch, client = api(), token = client?.accessToken();
        const active = () => content.isConnected && panel.dialog.open && UI.navigationEpoch === epoch
            && api() === client && client?.accessToken() === token;
        const debounce = 400;
        const grid = UI.element('div', null, content, 'privateSyncPlayFieldGrid');
        const joins = switchField('Accept new viewers', false, grid);
        const guestAccess = UI.element('div', null, grid, 'privateSyncPlayGuestAccess');
        const guests = switchField('Allow guest access', false, guestAccess);
        const guestLabel = guests.closest('label');
        const guestConfirmation = UI.element('div', null, guestAccess, 'privateSyncPlayGuestConfirm');
        guestConfirmation.hidden = true;
        const cancelGuest = action('Cancel', guestConfirmation, () => showGuestConfirmation(false, true));
        const disableGuests = action('Disable guests', guestConfirmation, () => {
            if (!active() || guestAccess.hidden || guestConfirmation.hidden || failure === 'uncertain') return;
            showGuestConfirmation(false, true);
            guests.checked = false;
            schedule('AllowGuests');
        }, 'delete');
        const guestWarning = UI.element('div', 'Guests will disconnect and guest links will be revoked permanently.',
            guestConfirmation, 'privateSyncPlayGuestWarning');
        guestWarning.id = panel.dialog.id + '-guest-access';
        cancelGuest.setAttribute('aria-describedby', guestWarning.id);
        disableGuests.setAttribute('aria-describedby', guestWarning.id);
        panel.cancelGuestConfirmation = () => {
            if (guestConfirmation.hidden || !guestAccess.contains(document.activeElement)) return false;
            showGuestConfirmation(false, true);
            return true;
        };
        const control = switchField('Participants control playback', false, grid);
        const queue = switchField('Participants edit the queue', false, grid);
        const capacity = UI.field('Viewer limit', 'number', '', grid);
        capacity.min = 1; capacity.required = true;
        const fields = { AllowJoins: joins, AllowGuests: guests, ParticipantsControlPlayback: control,
            ParticipantsEditQueue: queue, MaxViewers: capacity };
        const edits = new Set();
        let saved, timer, pending, sending, failure;
        const feedback = UI.status(content);
        feedback.hidden = true;
        const report = (text, error) => {
            feedback.hidden = !text;
            UI.message(feedback, text, error);
        };
        const valueOf = field => field === 'MaxViewers' ? Number(capacity.value) : fields[field].checked;
        function showGuestConfirmation(show, focus = false) {
            if (show) {
                // Keep the old switch position over Cancel as the warning makes the dialog taller.
                panel.dialog.style.setProperty('--psp-guest-confirm-top', panel.dialog.getBoundingClientRect().top + 'px');
            }
            guestConfirmation.hidden = !show;
            guestLabel.toggleAttribute('inert', show);
            if (focus) (show ? cancelGuest : guests).focus({ preventScroll: true });
        }
        function showValues() {
            for (const [key, input] of Object.entries(fields)) {
                if (edits.has(key)) continue;
                if (input === capacity) {
                    if (Number(input.value) !== saved[key]) input.value = saved[key];
                } else input.checked = saved[key];
            }
            queue.closest('label').hidden = !control.checked;
        }
        function stopTimer() {
            clearTimeout(timer);
            timer = undefined;
        }
        function schedule(field) {
            edits.add(field);
            failure = undefined;
            discard.hidden = true;
            report('');
            queue.closest('label').hidden = !control.checked;
            stopTimer();
            timer = setTimeout(() => { timer = undefined; void save(); }, debounce);
        }
        function save() {
            if (pending) return pending;
            if (!active()) return false;
            if (failure) return false;
            if (edits.has('MaxViewers') && !capacity.validity.valid) {
                report(`Enter a whole viewer limit from 1 to ${capacity.max}.`, true);
                discard.hidden = false;
                return false;
            }
            for (const key of edits) if (saved[key] === valueOf(key)) edits.delete(key);
            if (!edits.size) return true;
            const changed = new Set(edits);
            sending = { ...saved };
            for (const key of changed) sending[key] = valueOf(key);
            report('Saving permissions…');
            pending = request(base + '/Policy', 'POST', sending).then(() => {
                if (!active()) return false;
                saved = sending;
                for (const key of changed) if (saved[key] === valueOf(key)) edits.delete(key);
                showValues();
                report(edits.size ? '' : 'Permissions saved.');
                void reloadView(panel).catch(() => {});
                return true;
            }, error => {
                if (!active()) return false;
                stopTimer();
                failure = [400, 401, 403, 404, 409, 429].includes(error.status) ? 'rejected' : 'uncertain';
                if (failure === 'uncertain') {
                    showGuestConfirmation(false);
                    for (const input of Object.values(fields)) input.disabled = true;
                    report('Could not confirm the save. Close and reopen Watch parties to check.', true);
                } else {
                    report('Permissions weren’t saved. ' + error.message, true);
                    discard.hidden = false;
                }
                return false;
            }).finally(() => {
                pending = sending = undefined;
                // The debounce can expire while a previous save is still running.
                if (edits.size && timer === undefined && !failure && active()) void save();
            });
            return pending;
        }
        panel.finishPermissions = async () => {
            if (failure === 'uncertain') return true;
            do {
                stopTimer();
                if (!await save()) {
                    if (active()) {
                        content.open = true;
                        if (edits.has('MaxViewers') && !capacity.validity.valid) capacity.reportValidity();
                    }
                    return false;
                }
            } while (edits.size && active());
            return true;
        };
        grid.oninput = ({ target }) => {
            const key = Object.keys(fields).find(key => fields[key] === target);
            if (!key || !active() || failure === 'uncertain') return;
            if (target === guests) {
                if (guestAccess.hidden || !guestConfirmation.hidden) return;
                if (!guests.checked && (saved.AllowGuests || sending?.AllowGuests)) {
                    guests.checked = true;
                    showGuestConfirmation(true, true);
                    return;
                }
                // Switching off an unsaved enable just cancels that edit.
                if (!guests.checked) {
                    schedule(key);
                    edits.delete(key);
                    return;
                }
            }
            schedule(key);
        };
        const actions = UI.element('div', null, content, 'privateSyncPlayActionRow');
        const discard = action('Discard edits', actions, () => {
            stopTimer();
            edits.clear();
            failure = undefined;
            discard.hidden = true;
            showValues();
            report('');
            capacity.focus({ preventScroll: true });
        });
        discard.hidden = true;
        panel.disposePermissions = stopTimer;
        return (next, data) => {
            saved = { AllowJoins: data.policy.allowJoins, AllowGuests: data.policy.allowGuests,
                ParticipantsControlPlayback: data.policy.participantsControlPlayback,
                ParticipantsEditQueue: data.policy.participantsEditQueue, MaxViewers: data.capacity };
            guestAccess.hidden = !next.canInviteGuests;
            if (!next.canInviteGuests) {
                edits.delete('AllowGuests');
                showGuestConfirmation(false);
            }
            capacity.max = next.maxViewers;
            showValues();
        };
    }
    function memberTable(panel, me, content) {
        const owner = me.party.isOwner;
        const base = 'PrivateSyncPlay/Groups/' + me.party.id;
        const body = tableFor(content, 'Party members', owner ? ['Member', 'Devices', 'Permissions', 'Actions'] : ['Member', 'Devices']);
        const blocked = UI.element('section', null, content, 'privateSyncPlaySection');
        UI.element('h4', 'Blocked members', blocked, 'sectionTitle');
        const list = UI.element('div', null, blocked);
        const editors = new WeakMap();
        return data => {
            updateRows(body, data.participants, p => p.id || p.kind + ':' + p.name, (row, p) => {
                const path = base + '/Participants/' + p.id;
                let editor = editors.get(row);
                if (!editor) {
                    row.dataset.participant = p.id || '';
                    row.classList.toggle('privateSyncPlayOwned', p.isOwner);
                    const name = UI.element('th', null, row, 'detailTableBodyCell');
                    name.scope = 'row';
                    const devices = UI.element('td', null, row, 'detailTableBodyCell');
                    editor = { name, devices };
                    editors.set(row, editor);
                    if (owner) {
                        const permissions = UI.element('td', null, row, 'detailTableBodyCell');
                        const actions = UI.element('td', null, row, 'detailTableBodyCell');
                        if (p.kind === 'guest') action('Kick and revoke link', actions, () => {
                            const count = editor.participant.sharedInviteViewers;
                            confirm('Revoke guest link?', `This disconnects ${count} ${count === 1 ? 'guest' : 'guests'} and stops anyone else from using the link.`,
                                () => change(panel, path, 'DELETE'));
                        }, 'delete', 'kick-guest');
                        else if (!p.isOwner) {
                            const playback = switchField('Playback', p.playbackAllowed, permissions);
                            const queue = switchField('Queue editing', p.queueAllowed, permissions);
                            const save = action('Save', actions, () => change(panel, path + '/Permissions', 'POST',
                                { Kind: 'account', ControlPlayback: playback.checked,
                                    EditQueue: queue.closest('label').hidden ? editor.participant.queueAllowed : queue.checked },
                                () => { editor.dirty = false; }), 'default', 'save-member-permissions');
                            editor.permissions = () => {
                                playback.closest('label').hidden = !editor.policy.participantsControlPlayback;
                                queue.closest('label').hidden = playback.closest('label').hidden || !playback.checked || !editor.policy.participantsEditQueue;
                                save.hidden = playback.closest('label').hidden;
                            };
                            permissions.oninput = () => { editor.dirty = true; editor.permissions(); };
                            Object.assign(editor, { playback, queue });
                            action('Kick and block', actions, () => confirm('Remove ' + editor.participant.name + '?',
                                'All their devices will leave. They cannot rejoin until unblocked.', () => change(panel, path, 'DELETE')), 'delete', 'kick-member');
                        }
                    }
                }
                editor.participant = p;
                editor.name.textContent = p.name + (p.isOwner ? ' · Host' : '');
                editor.devices.textContent = p.kind === 'guest' ? 'Guest' : p.sessions;
                if (editor.permissions) {
                    editor.policy = data.policy;
                    if (!editor.dirty) {
                        editor.playback.checked = p.playbackAllowed;
                        editor.queue.checked = p.queueAllowed;
                    }
                    editor.permissions();
                }
            });
            const accounts = data.blocked || [];
            blocked.hidden = !accounts.length;
            updateRows(list, accounts, p => p.id, (row, p) => {
                if (row.firstChild) return;
                row.className = 'privateSyncPlaySavedLink';
                UI.element('span', p.name, row);
                action('Allow rejoining', row, () => change(panel, base + '/Blocked/' + p.id + '/Unblock', 'POST', {}));
            });
        };
    }
    function inviteEditor(panel, parent) {
        const { dialog, feedback } = panel;
        const invitation = UI.element('section', null, parent, 'privateSyncPlaySection');
        const controls = UI.element('div', null, invitation, 'privateSyncPlayInviteOptions');
        const options = disclosure('Link options', controls);
        const fields = UI.element('div', null, options, 'privateSyncPlayInviteFields');
        const uses = UI.field('Max uses', 'number', '', fields);
        uses.min = 1; uses.required = true;
        const expiry = UI.field('Expiry (minutes)', 'number', '', fields);
        expiry.min = 1; expiry.max = 525600;
        expiry.placeholder = 'No expiry';
        const guests = switchField('Allow guests', false, fields);
        const httpsHelp = description('Use HTTPS to create guest links.', options);
        const result = UI.element('div', null, invitation, 'privateSyncPlayInviteResult');
        const links = disclosure('Existing links', invitation);
        const guestWarning = description('Revoking a guest link disconnects its guests.', links);
        const list = UI.element('div', null, links);
        const rows = new WeakMap();
        let generated, expiryTimer, invites = [];
        const relativeTime = new Intl.RelativeTimeFormat('en', { numeric: 'always' });
        const copy = async (input, message) => {
            try { await navigator.clipboard.writeText(input.value); if (dialog.open) UI.message(feedback, message); }
            catch { if (dialog.open) { input.focus(); input.select(); UI.message(feedback, 'Copy the selected link manually.'); } }
        };
        const effect = (invite, parent) => {
            if (invite.allowGuests) description('Revoking disconnects guests using this link.', parent);
        };
        function clearGenerated(restoreFocus) {
            if (!generated) return;
            generated.output.value = '';
            generated = null;
            result.replaceChildren();
            controls.hidden = false;
            renderLinks();
            if (restoreFocus) create.focus();
        }
        async function revoke(id) {
            await change(panel, 'PrivateSyncPlay/Invites/' + id, 'DELETE', undefined, () => {
                const inSavedLinks = links.contains(document.activeElement);
                invites = invites.filter(i => i.id !== id);
                if (generated?.id === id) clearGenerated(true);
                renderLinks();
                if (inSavedLinks && !links.contains(document.activeElement))
                    (links.hidden ? create : links.querySelector('summary')).focus();
                UI.message(feedback, 'Link revoked.');
            });
        }
        function showExpiries() {
            clearTimeout(expiryTimer);
            const now = Date.now();
            const minute = 60_000, hour = 60, day = 24 * hour;
            let nextUpdate = Infinity;
            for (const time of list.querySelectorAll('time[datetime]')) {
                const remaining = Date.parse(time.dateTime) - now;
                if (!Number.isFinite(remaining)) continue;
                if (remaining <= 0) {
                    time.textContent = 'Expired';
                    continue;
                }
                const minutesLeft = Math.ceil(remaining / minute);
                const [size, unit] = minutesLeft >= day ? [day, 'day'] : minutesLeft >= hour ? [hour, 'hour'] : [1, 'minute'];
                time.textContent = 'Expires ' + relativeTime.format(Math.floor(minutesLeft / size), unit);
                nextUpdate = Math.min(nextUpdate, remaining, minute);
            }
            if (Number.isFinite(nextUpdate) && links.open && links.isConnected && !links.hidden && dialog.open && !document.hidden)
                expiryTimer = setTimeout(showExpiries, nextUpdate);
        }
        links.addEventListener('toggle', showExpiries);
        dialog.addEventListener('close', () => clearTimeout(expiryTimer), { once: true });
        function renderLinks() {
            const saved = invites.filter(invite => invite.id !== generated?.id);
            if (!saved.length && links.contains(document.activeElement) && !controls.hidden) create.focus();
            links.hidden = !saved.length;
            guestWarning.hidden = !saved.some(invite => invite.allowGuests);
            updateRows(list, saved, i => i.id, (row, invite) => {
                let label = rows.get(row);
                if (!label) {
                    row.className = 'privateSyncPlaySavedLink';
                    const text = UI.element('span', null, row);
                    label = UI.element('span', null, text);
                    if (invite.expiresAt) {
                        text.append(' · ');
                        UI.element('time', null, text).dateTime = invite.expiresAt;
                    }
                    rows.set(row, label);
                    action('Revoke', row, () => revoke(invite.id), 'delete');
                }
                label.textContent = `${invite.allowGuests ? 'Guest link' : 'Account link'} · ${invite.uses}/${invite.maxUses}`;
            });
            showExpiries();
        }
        const create = action('Create invite link', controls, async () => {
            if (!uses.validity.valid || !expiry.validity.valid) { options.open = true; uses.reportValidity(); expiry.reportValidity(); return; }
            const allowGuests = !guests.closest('label').hidden && guests.checked;
            await change(panel, 'PrivateSyncPlay/Invites', 'POST', { AllowGuests: allowGuests, MaxUses: Number(uses.value),
                ExpiresAt: expiry.value ? new Date(Date.now() + Number(expiry.value) * 60000).toISOString() : null }, async invite => {
                if (!invitation.isConnected) return;
                controls.hidden = true;
                const row = UI.element('div', null, result, 'privateSyncPlayInviteRow');
                const output = UI.field('Invite link', 'text', new URL('Watch', root).href + '#' + invite.token, row);
                output.readOnly = true;
                generated = { id: invite.id, output };
                const copyButton = action('Copy', row, () => copy(output, 'Link copied.'));
                action('Revoke', row, () => revoke(invite.id), 'delete');
                effect({ allowGuests }, result);
                action('Done', result, () => clearGenerated(true)).classList.add('privateSyncPlayInviteDone');
                copyButton.focus();
                await copy(output, 'Link copied.');
            });
        }, 'primary', 'create-invite');
        return me => {
            const mayInvite = me.canInviteGuests && me.party.allowGuests;
            httpsHelp.hidden = !mayInvite || location.protocol === 'https:';
            guests.closest('label').hidden = !mayInvite || !httpsHelp.hidden;
            if (guests.closest('label').hidden) guests.checked = false;
            if (!uses.max || uses.value === uses.max) uses.value = me.maxInviteUses;
            uses.max = me.maxInviteUses;
            invites = me.party.invites;
            if (generated && !invites.some(i => i.id === generated.id)) clearGenerated(result.contains(document.activeElement));
            renderLinks();
        };
    }
    function clock(seconds) {
        const value = Math.max(0, Math.floor(seconds));
        const minutes = Math.floor(value / 60);
        return (minutes >= 60 ? Math.floor(minutes / 60) + ':' + String(minutes % 60).padStart(2, '0') : minutes)
            + ':' + String(value % 60).padStart(2, '0');
    }
    function updateProgress(cell) {
        const position = Number(cell.dataset.position);
        const elapsed = cell.dataset.playing ? (performance.now() - Number(cell.dataset.updated)) / 1000 : 0;
        const duration = Number(cell.dataset.duration);
        const time = Math.min(position + elapsed, duration || Infinity);
        const output = cell.querySelector('small');
        output.textContent = clock(time) + (duration ? ' / ' + clock(duration) : '');
        const progress = cell.querySelector('progress');
        if (duration) { progress.max = duration; progress.value = time; }
        progress.hidden = !duration;
    }
    function viewerIcons(cell, avatars) {
        cell.replaceChildren();
        for (const avatar of avatars) {
            const icon = UI.element('span', null, cell, 'privateSyncPlayAvatar');
            icon.setAttribute('role', 'img');
            icon.setAttribute('aria-label', avatar.name || 'Viewer');
            if (avatar.name) {
                icon.title = avatar.name;
                UI.element('span', [...avatar.name][0].toLocaleUpperCase(), icon).setAttribute('aria-hidden', 'true');
            } else UI.element('span', null, icon, 'material-icons person').setAttribute('aria-hidden', 'true');
            if (avatar.imageId) {
                const image = UI.element('img', null, icon);
                image.alt = ''; image.loading = 'lazy';
                image.onerror = () => image.remove();
                image.src = api().getUrl('Users/' + avatar.imageId + '/Images/Primary?maxWidth=48');
            }
        }
    }
    function browserTable(parent) {
        const heading = UI.element('h3', 'Public parties', parent, 'sectionTitle');
        const body = tableFor(parent, heading.textContent, ['Party', 'Viewers', 'State', 'Now playing', '']);
        const table = body.closest('table');
        const scroll = table.parentElement;
        const empty = description('', parent);
        const controls = new WeakMap();
        return (parties, canBrowsePrivateParties) => {
            const label = canBrowsePrivateParties ? 'Parties' : 'Public parties';
            heading.textContent = label;
            heading.hidden = !parties.length;
            scroll.setAttribute('aria-label', label);
            table.setAttribute('aria-label', label);
            scroll.hidden = !parties.length;
            empty.textContent = canBrowsePrivateParties ? 'No active parties.' : 'No public parties.';
            empty.hidden = !!parties.length;
            updateRows(body, parties, p => p.id, (row, p) => {
                let cells = controls.get(row);
                if (!cells) {
                    const name = UI.element('th', null, row, 'detailTableBodyCell'); name.scope = 'row';
                    const title = UI.element('span', null, name);
                    if (p.mode === 'Private') {
                        name.append(' ');
                        UI.element('span', 'Private', name, 'privateSyncPlayBadge');
                    }
                    const viewers = UI.element('td', null, row, 'detailTableBodyCell');
                    const viewerCount = UI.element('span', null, viewers, 'privateSyncPlayViewerCount');
                    const avatars = UI.element('div', null, viewers, 'privateSyncPlayAvatars');
                    const state = UI.element('td', null, row, 'detailTableBodyCell');
                    const badge = UI.element('span', null, state, 'privateSyncPlayState');
                    const media = UI.element('td', null, row, 'detailTableBodyCell');
                    const actions = UI.element('td', null, row, 'detailTableBodyCell');
                    const join = action('Join', actions, () => p.mode === 'Private'
                        ? joinSession('PrivateSyncPlay/Groups/' + p.id + '/AdministratorJoin')
                        : joinSession('SyncPlay/Join', { GroupId: p.id }));
                    cells = { title, viewerCount, avatars, badge, media, join, status: UI.element('span', null, actions, 'privateSyncPlayRowStatus') };
                    controls.set(row, cells);
                }
                row.classList.toggle('privateSyncPlayOwned', p.isOwner);
                cells.title.textContent = p.name + (p.isOwner ? ' · Yours' : '');
                cells.viewerCount.textContent = `${p.viewers}/${p.capacity}`;
                cells.viewerCount.setAttribute('aria-label', `${p.viewers} of ${p.capacity} viewers`);
                const avatars = (p.avatars || []).slice(0, 4);
                const iconKey = JSON.stringify(avatars);
                if (iconKey !== cells.iconKey) {
                    viewerIcons(cells.avatars, avatars);
                    cells.iconKey = iconKey;
                }
                const symbol = { Playing: '▶', Paused: 'Ⅱ', Idle: '○' }[p.state];
                cells.badge.textContent = symbol + ' ' + p.state;
                cells.badge.dataset.state = p.state;
                cells.join.hidden = !p.canJoin;
                cells.status.textContent = p.canJoin ? '' : 'Unavailable';
                const media = cells.media;
                const key = p.media ? `${p.media.id}/${p.media.name}/${p.media.hasImage}/${p.state}` : '';
                if (key !== cells.mediaKey) {
                    cells.mediaKey = key;
                    media.replaceChildren();
                    if (p.media) {
                        const card = UI.element('div', null, media, 'privateSyncPlayMedia');
                        const thumb = UI.element('span', null, card, 'privateSyncPlayThumb');
                        if (p.media.hasImage) {
                            const image = UI.element('img', null, thumb);
                            image.alt = ''; image.loading = 'lazy';
                            image.onerror = () => image.remove();
                            image.src = api().getUrl('Items/' + p.media.id + '/Images/Primary?maxWidth=96');
                        }
                        const state = UI.element('span', symbol, thumb);
                        state.dataset.state = p.state; state.setAttribute('aria-hidden', 'true');
                        const text = UI.element('span', null, card);
                        UI.element('span', p.media.name, text, 'privateSyncPlayMediaTitle');
                        UI.element('small', null, text);
                        UI.element('progress', null, text).setAttribute('aria-label', 'Playback progress');
                    } else media.textContent = '—';
                }
                if (!p.media) { delete media.dataset.playing; return; }
                media.dataset.position = p.media.position;
                media.dataset.duration = p.media.duration || '';
                media.dataset.updated = performance.now();
                media.dataset.playing = p.state === 'Playing' ? 'true' : '';
                updateProgress(media);
            });
        };
    }
    function joinByCode(panel, parent) {
        const row = UI.element('form', null, parent, 'privateSyncPlayActionRow privateSyncPlayCode');
        row.noValidate = true;
        const code = UI.field('Private join code', 'text', '', row);
        code.placeholder = '8-character code';
        code.maxLength = 8; code.required = true; code.pattern = '[A-HJ-NP-Za-hj-np-z2-9]{8}';
        code.autocomplete = 'off'; code.spellcheck = false;
        action('Join by code', row).type = 'submit';
        row.onsubmit = async event => {
            event.preventDefault();
            code.value = code.value.trim().toUpperCase();
            if (!code.reportValidity()) return;
            try { await joinSession('PrivateSyncPlay/JoinCode', { Code: code.value }); }
            catch (e) { if (e.name !== 'AbortError') UI.message(panel.feedback, UI.authError(e).message, true); }
        };
        return row;
    }
    function createParty(panel, me, open) {
        if (!me.canCreatePublic && !me.canCreatePrivate) return;
        const create = disclosure('Create party', panel.partyPane, open);
        const grid = UI.element('div', null, create, 'privateSyncPlayFieldGrid privateSyncPlayCreateGrid');
        const name = UI.field('Party name', 'text', me.defaultPartyName ?? '', grid);
        name.maxLength = 200; name.required = true;
        const modes = ['Public', 'Private'].filter(mode => me['canCreate' + mode]);
        const visibility = modes.length > 1 ? UI.select('Visibility', modes, me.defaultMode, grid) : null;
        if (visibility && !visibility.value) visibility.value = modes[0];
        if (visibility && window.CSS?.supports?.('selector(:has(option:checked))')) {
            const track = UI.element('div', null, visibility.parentElement, 'pspVisibility');
            track.setAttribute('aria-hidden', 'true');
            for (const mode of modes) {
                UI.element('span', mode, track).onclick = () => {
                    if (visibility.matches(':disabled') || visibility.value === mode) return;
                    visibility.focus({preventScroll:true});
                    visibility.value = mode;
                    visibility.dispatchEvent(new Event('change', {bubbles:true}));
                };
            }
        }
        const actions = UI.element('div', null, create, 'privateSyncPlayActionRow privateSyncPlayCreateActions');
        const capacity = UI.field('Viewer limit', 'number', me.maxViewers, actions);
        capacity.min = 1; capacity.max = me.maxViewers; capacity.required = true;
        const submit = action('Create', actions, async () => {
            name.value = name.value.trim();
            if (!name.reportValidity() || !capacity.reportValidity()) return;
            const isPublic = (visibility?.value ?? modes[0]) === 'Public';
            await createSession(panel, submit, { Name: name.value, Mode: isPublic ? 0 : 1,
                MaxViewers: Number(capacity.value) });
        }, 'primary', 'create-party');
    }
    const nativeSyncPlayButton = 'button[aria-controls="app-sync-play-menu"], button.headerSyncButton, button.btnSyncPlay';
    const modernSettingsIcon = 'M3 17v2h6v-2zM3 5v2h10V5zm10 16v-2h8v-2h-8v-2h-2v6zM7 9v2H3v2h4v2h2V9zm14 4v-2H11v2zm-6-4h2V7h4V5h-4V3h-2z';
    async function openNativeSettings(panel) {
        const native = document.querySelector(nativeSyncPlayButton);
        if (!native) return;
        const epoch = UI.navigationEpoch, client = api(), token = client?.accessToken();
        const currentSession = () => UI.navigationEpoch === epoch && api() === client && client?.accessToken() === token;
        if (panel.finishPermissions && !await panel.finishPermissions()) return;
        if (!panel.dialog.open || !currentSession()) return;
        panel.dialog.addEventListener('close', () => {
            if (!native.isConnected || !currentSession()) return;
            const observer = new MutationObserver(() => {
                const legacy = document.querySelector('.syncPlayGroupMenu button[data-id="settings"]');
                // Jellyfin's Modern menu exposes the Tune icon but no stable settings item ID.
                const modern = document.querySelector(`#app-sync-play-menu [role="menuitem"] path[d="${modernSettingsIcon}"]`)?.closest('[role="menuitem"]');
                const settings = [legacy, modern].find(node => node?.getClientRects().length && !node.closest('[aria-hidden="true"]'));
                if (!settings) return;
                observer.disconnect();
                clearTimeout(timeout);
                if (currentSession()) settings.click();
            });
            const timeout = setTimeout(() => observer.disconnect(), 2000);
            observer.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['aria-hidden', 'aria-expanded'] });
            native.click();
        }, { once: true });
        panel.dialog.close();
    }
    function renderView(panel, view) {
        const { me, members } = view;
        panel.title.textContent = me.party?.name || 'Watch parties';
        panel.settings.hidden = !(me.party || me.unmanagedGroup) || !document.querySelector(nativeSyncPlayButton);
        panel.partyMeta.hidden = !me.party && panel.settings.hidden;
        panel.partyMode.hidden = panel.partyViewers.hidden = !me.party;
        panel.partyClosed.hidden = me.party?.acceptingJoins !== false;
        if (me.party) {
            panel.partyMode.textContent = me.party.mode;
            panel.partyMode.dataset.mode = me.party.mode;
            panel.partyViewers.textContent = `${me.party.viewers}/${me.party.capacity} viewers`;
        }
        panel.discovery.hidden = !!me.party;
        panel.joinAnother.hidden = !me.party;
        if (me.party && panel.codeForm.parentNode !== panel.joinAnother) panel.joinAnother.append(panel.codeForm);
        else if (!me.party && panel.codeForm.parentNode !== panel.discovery) panel.discovery.prepend(panel.codeForm);
        panel.browseParties(view.parties, view.canBrowsePrivateParties);
        const key = me.party ? `${me.party.id}/${me.party.isOwner}` : `${me.unmanagedGroup}/${me.canCreatePublic}/${me.canCreatePrivate}/${me.defaultMode}/${me.maxViewers}`;
        if (panel.partyKey !== key) {
            panel.disposePermissions?.();
            panel.disposePermissions = panel.finishPermissions = panel.cancelGuestConfirmation = undefined;
            for (const input of panel.partyPane.querySelectorAll('input')) input.value = '';
            const restoreFocus = panel.partyPane.contains(document.activeElement);
            panel.partyKey = key;
            panel.partyPane.replaceChildren();
            panel.updateParty = null;
            if (me.party) {
                const access = description('', panel.partyPane);
                if (me.party.code) {
                    const codeRow = UI.element('div', null, panel.partyPane, 'privateSyncPlayActionRow privateSyncPlayShareCode');
                    const code = UI.field('Join code', 'text', me.party.code, codeRow);
                    code.readOnly = true;
                    action('Copy code', codeRow, async () => {
                        try { await navigator.clipboard.writeText(code.value); UI.message(panel.feedback, 'Join code copied.'); }
                        catch { code.focus(); code.select(); }
                    });
                }
                const updateInvites = me.party.isOwner ? inviteEditor(panel, panel.partyPane) : null;
                const updateMembers = memberTable(panel, me, disclosure('Members', panel.partyPane));
                const updatePermissions = me.party.isOwner ? ownerManagement(panel, me, disclosure('Permissions', panel.partyPane)) : null;
                const footer = UI.element('div', null, panel.partyPane, 'privateSyncPlayFooter');
                action('Leave party', footer, async () => { await request('SyncPlay/Leave', 'POST'); panel.dialog.close(); }, 'delete', 'leave-party');
                if (me.party.isOwner) action('End party', footer, () => confirm('End this party?',
                    'Everyone will leave, guest streams will end, and links will stop working.', async () => {
                        await request('PrivateSyncPlay/Groups/' + me.party.id, 'DELETE');
                        panel.dialog.close();
                    }, 'End party'), 'delete', 'end-party');
                panel.updateParty = (next, data) => {
                    const party = next.party;
                    access.textContent = party.isOwner || party.canEditQueue ? '' : party.canControlPlayback ? 'Queue is read only.' : 'Playback is read only.';
                    access.hidden = !access.textContent;
                    updateInvites?.(next);
                    updateMembers(data);
                    updatePermissions?.(next, data);
                };
            } else {
                if (me.unmanagedGroup) {
                    description('You’re in a Jellyfin SyncPlay group that Watch parties doesn’t manage.', panel.partyPane);
                    action('Leave SyncPlay group', panel.partyPane, () => change(panel, 'SyncPlay/Leave', 'POST'));
                }
                createParty(panel, me, !view.parties.length);
            }
            if (restoreFocus) panel.title.focus({ preventScroll: true });
        }
        panel.updateParty?.(me, members);
        panel.updateClocks();
    }
    function readView(panel) {
        if (panel.read) return panel.read;
        const revision = panel.mutation;
        panel.read = request('PrivateSyncPlay/View').then(view => {
            if (!panel.dialog.open || panel.mutation !== revision) return;
            panel.cursor = view.cursor;
            renderView(panel, view);
            return view;
        }).finally(() => { panel.read = null; });
        return panel.read;
    }
    async function change(panel, path, method, body, onSuccess) {
        const result = await request(path, method, body);
        if (!panel.dialog.open) return;
        await reloadView(panel, () => onSuccess?.(result));
    }
    async function reloadView(panel, onChange) {
        panel.mutation++;
        await onChange?.();
        // Keep mutations single-shot. A failed follow-up read cannot replay a successful effect.
        await panel.read?.catch(() => {});
        if (panel.dialog.open) return readView(panel);
    }
    function watch(panel) {
        const client = api(), token = client?.accessToken();
        if (panel.watch || !panel.cursor || !panel.dialog.open || document.hidden || !client?.setRequestHeaders) return;
        const controller = new AbortController();
        panel.watch = controller;
        const alive = () => !controller.signal.aborted && panel.dialog.open && !document.hidden && api() === client && client.accessToken() === token
            && new URL(client.getUrl('PrivateSyncPlay/Me')).href === new URL('Me', root).href;
        const delay = ms => new Promise(resolve => {
            const timer = setTimeout(done, ms);
            function done() { clearTimeout(timer); controller.signal.removeEventListener('abort', done); resolve(); }
            controller.signal.addEventListener('abort', done, { once: true });
        });
        void (async () => {
            let failures = 0, needsView = false;
            try {
                while (alive()) {
                    try {
                        if (needsView) {
                            await readView(panel);
                            if (!alive()) return;
                            needsView = false;
                        }
                        const headers = {};
                        client.setRequestHeaders(headers);
                        const url = new URL('Changes', root);
                        url.searchParams.set('cursor', panel.cursor);
                        const response = await fetch(url, { headers, signal: controller.signal, redirect: 'error', cache: 'no-store' });
                        if (!alive()) return;
                        if (!response.ok) throw response;
                        const update = normalize(await response.json());
                        failures = 0;
                        if (update.changed) {
                            needsView = true;
                            await delay(350);
                        }
                    } catch (e) {
                        if (!alive()) return;
                        if (e.status === 401 || e.status === 403) { panel.dialog.close(); return; }
                        if (++failures >= 4) {
                            UI.message(panel.feedback, 'Live updates paused. Reopen Watch parties to reconnect.', true);
                            return;
                        }
                        const retryAfter = e.headers?.get?.('Retry-After');
                        const indicated = /^\d+$/.test(retryAfter || '') ? Number(retryAfter) * 1000 : Date.parse(retryAfter) - Date.now();
                        await delay(Math.min(30000, Math.max(1000 * 2 ** (failures - 1), indicated || 0)) + Math.random() * 350);
                    }
                }
            } finally { if (panel.watch === controller) panel.watch = null; }
        })();
    }
    function show() {
        current?.dialog.close();
        const panel = current = UI.dialog('Watch parties', reason => {
            if (reason === 'escape' && panel.cancelGuestConfirmation?.()) return false;
            return panel.finishPermissions?.() ?? true;
        });
        panel.dialog.classList.add('paperList', 'privateSyncPlayWorkspace');
        panel.title.parentElement.classList.add('formDialogHeader-clear');
        panel.close.className = 'paper-icon-button-light privateSyncPlayClose';
        panel.close.replaceChildren();
        UI.element('span', 'Close', panel.close, 'pspCloseLabel');
        UI.element('span', null, panel.close, 'material-icons close').setAttribute('aria-hidden', 'true');
        const heading = UI.element('div', null, null, 'privateSyncPlayHeading');
        panel.title.before(heading);
        heading.append(panel.title);
        panel.title.tabIndex = -1;
        panel.title.autofocus = true;
        panel.partyMeta = UI.element('div', null, heading, 'privateSyncPlayPartyMeta');
        panel.partyMeta.hidden = true;
        panel.partyMode = UI.element('span', null, panel.partyMeta, 'privateSyncPlayBadge');
        panel.partyViewers = UI.element('span', null, panel.partyMeta, 'privateSyncPlayBadge');
        panel.settings = action('SyncPlay settings', panel.partyMeta, () => openNativeSettings(panel), 'primary');
        panel.settings.classList.add('privateSyncPlayNativeSettings');
        panel.partyClosed = UI.element('span', 'Closed to new viewers', heading, 'privateSyncPlayBadge');
        panel.partyClosed.hidden = true;
        panel.mutation = 0;
        panel.workspace = UI.element('div', null, panel.content, 'privateSyncPlayWorkspaceBody');
        panel.workspace.hidden = true;
        panel.discovery = UI.element('div', null, panel.workspace, 'privateSyncPlayWorkspaceBody privateSyncPlayDiscovery');
        panel.codeForm = joinByCode(panel, panel.discovery);
        panel.browseParties = browserTable(UI.element('section', null, panel.discovery, 'privateSyncPlayPartyBrowser'));
        panel.partyPane = UI.element('div', null, panel.workspace, 'privateSyncPlayWorkspaceBody');
        panel.joinAnother = disclosure('Join another party', panel.workspace);
        panel.joinAnother.hidden = true;
        const visibility = () => {
            if (document.hidden) { panel.watch?.abort(); panel.watch = null; clearTimeout(clockTimer); clockTimer = null; }
            else if (panel.dialog.open) void connect();
        };
        let clockTimer;
        panel.updateClocks = () => {
            clearTimeout(clockTimer);
            if (document.hidden || !panel.dialog.open) return;
            const clocks = panel.discovery.hidden ? [] : panel.discovery.querySelectorAll('[data-playing="true"]');
            if (!clocks.length) return;
            for (const cell of clocks) updateProgress(cell);
            clockTimer = setTimeout(panel.updateClocks, 1000);
        };
        document.addEventListener('visibilitychange', visibility);
        panel.dialog.addEventListener('close', () => {
            panel.watch?.abort();
            panel.disposePermissions?.();
            document.removeEventListener('visibilitychange', visibility);
            clearTimeout(clockTimer);
        }, { once: true });
        panel.dialog.showModal();
        UI.message(panel.feedback, 'Loading…');
        async function connect() {
            try {
                await readView(panel);
                if (!panel.dialog.open) return;
                if (panel.workspace.hidden) UI.message(panel.feedback, '');
                panel.workspace.hidden = false;
                watch(panel);
            } catch (e) {
                if (e.name !== 'AbortError' && panel.dialog.open) UI.message(panel.feedback, e.message, true);
            }
        }
        void connect();
    }
    function placeLauncher(native, button) {
        if (!native) return button;
        if (button?.isConnected && button.parentNode === native.parentNode) return button;
        button?.remove();
        // Keep the native skin classes, but do not bind or duplicate a native command.
        button = native.cloneNode(false);
        for (const attr of ['id', 'style', 'aria-controls', 'aria-expanded', 'aria-pressed', 'data-testid']) button.removeAttribute(attr);
        button.classList.remove('headerSyncButton', 'btnSyncPlay', 'btnVideoOsdSettings');
        button.classList.add('privateSyncPlayLauncher');
        button.type = 'button';
        button.title = 'Watch parties';
        button.setAttribute('aria-label', 'Watch parties');
        button.setAttribute('aria-haspopup', 'dialog');
        if (native.querySelector('svg')) {
            // An avatar fallback uses percentages relative to its missing avatar wrapper.
            const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
            svg.setAttribute('viewBox', '0 0 24 24');
            svg.setAttribute('width', '24');
            svg.setAttribute('height', '24');
            svg.setAttribute('fill', 'currentColor');
            svg.setAttribute('aria-hidden', 'true');
            const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
            path.setAttribute('d', 'M9 11a3 3 0 1 0 0-6 3 3 0 0 0 0 6M3 20v-3c0-4 12-4 12 0v3zM17 7h6v2h-6zM19 5h2v6h-2z');
            svg.append(path); button.append(svg);
        }
        else UI.element('span', null, button, 'material-icons group_add').setAttribute('aria-hidden', 'true');
        button.onclick = () => { if (!joining && !current?.dialog.open) show(); };
        native.after(button);
        return button;
    }
    function refresh() {
        clearTimeout(inviteTimer);
        const client = api(), token = client?.accessToken();
        if (activeClient !== client || activeToken !== token) {
            if (activeToken) {
                UI.disposeDialogs(); current = null;
                pending = null;
                try { sessionStorage.removeItem(inviteKey); } catch { }
            }
            activeClient = client; activeToken = token;
        }
        if (!token || new URL(client.getUrl('PrivateSyncPlay/Me')).href !== new URL('Me', root).href) {
            launcher?.remove(); launcher = null;
            playerLauncher?.remove(); playerLauncher = null;
            return;
        }
        const native = toolbarButtons
            .flatMap(selector => [...document.querySelectorAll(selector)])
            .find(node => !node.classList.contains('privateSyncPlayLauncher') && node.getClientRects().length);
        launcher = placeLauncher(native, launcher);
        playerLauncher = placeLauncher(document.querySelector(playerControls + ' button.btnVideoOsdSettings'), playerLauncher);
        const visible = document.visibilityState !== 'hidden';
        if (pending && !joining && (Date.now() >= inviteExpires || inviteAttempts >= 12)) {
            pending = null;
            try { sessionStorage.removeItem(inviteKey); } catch { }
            if (native && visible && !current?.dialog.open) error('Open the invitation link again to join.');
        }
        if (pending && visible && !twoFactorPending && !joining && Date.now() < retryAt)
            inviteTimer = setTimeout(refresh, retryAt - Date.now());
        if (pending && (native || document.querySelector('.page')) && visible && !twoFactorPending && !joining && Date.now() >= retryAt) {
            // A web client can manage more than one server. Never send this secret to another server.
            if (new URL(api().getUrl('PrivateSyncPlay/JoinInvite')).href !== new URL('JoinInvite', root).href) return;
            const token = pending; pending = null;
            const actorToken = client.accessToken();
            // Jellyfin 12's SDK socket is separate from the legacy ApiClient.isWebSocketOpen flag.
            // Check the actual server-side session controller, not that stale client flag.
            let joinSent = false;
            inviteAttempts++;
            joining = true;
            void request('PrivateSyncPlay/Me').then(me => {
                if (!me.realtimeReady) { pending = token; retryAt = Date.now() + 1000; return false; }
                UI.disposeDialogs(); current = null;
                joinSent = true;
                // A native navigation may arrive before the HTTP response. Never
                // replay this mutation on refresh/reload after an uncertain result.
                try { sessionStorage.removeItem(inviteKey); } catch { }
                return request('PrivateSyncPlay/JoinInvite', 'POST', { Token: token }).then(() => true);
            }).then(joined => {
                if (!joined) return;
                try { sessionStorage.removeItem(inviteKey); } catch { }
                // Core GroupJoined/PlayQueue messages drive Jellyfin's normal player/navigation.
                // Do not replace that with a plugin dialog or a full-page redirect (which drops the socket).
                current?.dialog.close();
            }).catch(e => {
                if (e.name === 'AbortError') {
                    if (!joinSent && client === api() && actorToken === client.accessToken()) pending = token;
                    else if (!joinSent) { try { sessionStorage.removeItem(inviteKey); } catch { } }
                    return;
                }
                if (e?.code === 'two_factor_required') { pending = token; twoFactorPending = true; error(e.message); return; }
                if (!joinSent && (!e?.status || e.status >= 500) && inviteAttempts < 3) {
                    pending = token; retryAt = Date.now() + 2000 * inviteAttempts;
                } else {
                    try { sessionStorage.removeItem(inviteKey); } catch { }
                    joinError(e, 'PrivateSyncPlay/JoinInvite');
                }
            }).finally(() => {
                joining = false;
                if (pending && !twoFactorPending && document.visibilityState !== 'hidden')
                    inviteTimer = setTimeout(refresh, Math.max(250, retryAt - Date.now()));
            });
        }
    }
    function scheduleShell() {
        if (shellQueued) return;
        shellQueued = true;
        queueMicrotask(() => { shellQueued = false; refresh(); });
    }
    const observer = new MutationObserver(records => {
        if (records.some(record => record.target.closest?.(toolbarRoots) || record.target.matches?.(playerControls) ||
            [...record.addedNodes, ...record.removedNodes].some(node => node.matches?.(shellRoots) || node.querySelector?.(shellRoots))))
            scheduleShell();
    });
    observer.observe(document.body, {childList:true, subtree:true});
    for (const event of ['hashchange','popstate','pageshow','storage']) window.addEventListener(event, scheduleShell);
    document.addEventListener('viewshow', scheduleShell, true);
    document.addEventListener('visibilitychange', scheduleShell);
    window.addEventListener('focus', () => { twoFactorPending = false; scheduleShell(); });
    window.addEventListener('pagehide', () => clearTimeout(inviteTimer));
    refresh();
})();
