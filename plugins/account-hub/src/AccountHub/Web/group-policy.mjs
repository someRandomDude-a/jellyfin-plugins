// Parent supplies its authenticated request/proof transport. No tokens or proof are retained here.
const node = (tag, text) => { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; return e; };
const button = (text, action) => { const b = node('button', text); b.type = 'button'; b.className = 'emby-button raised'; b.setAttribute('is', 'emby-button'); b.onclick = action; return b; };
const fields = { EnableMediaPlayback: 'boolean', EnableRemoteAccess: 'boolean', EnableContentDownloading: 'boolean', EnableAudioPlaybackTranscoding: 'boolean', EnableVideoPlaybackTranscoding: 'boolean', EnablePlaybackRemuxing: 'boolean', MaxActiveSessions: 'number', EnableAllFolders: 'boolean', EnabledFolders: 'array', MaxParentalRating: 'nullable' };
const labelText = name => name.replace(/([a-z])([A-Z])/g, '$1 $2');
function table(label, columns) {
    const wrap = node('div'), element = node('table'), head = node('thead'), headings = node('tr'), body = node('tbody');
    wrap.className = 'hubTableWrap hubGroupList'; wrap.tabIndex = 0; wrap.setAttribute('role', 'region'); wrap.setAttribute('aria-label', label);
    element.className = 'tbl hubTable';
    for (const column of columns) { const th = node('th', column); th.scope = 'col'; headings.append(th); }
    head.append(headings); element.append(head, body); wrap.append(element);
    return { wrap, add: (...values) => {
        const row = node('tr');
        for (const value of values) { const cell = node('td'); cell.append(value); row.append(cell); }
        body.append(row);
    } };
}
function input(label, value = '', tag = 'input') {
    const wrap = node('div'), title = node('label', label), control = node(tag); control.id = 'hub-group-' + crypto.randomUUID(); title.htmlFor = control.id;
    title.className = tag === 'select' ? 'selectLabel' : 'inputLabel';
    control.className = tag === 'select' ? 'emby-select' : 'emby-input'; control.setAttribute('is', tag === 'select' ? 'emby-select' : 'emby-input'); control.value = value;
    wrap.className = tag === 'select' ? 'selectContainer' : 'inputContainer'; wrap.append(title, control);
    control.labelElement = title;
    control.addEventListener('focus', () => title.classList.add(tag === 'select' ? 'selectLabelFocused' : 'inputLabelFocused'));
    control.addEventListener('blur', () => title.classList.remove(tag === 'select' ? 'selectLabelFocused' : 'inputLabelFocused'));
    if (tag === 'select') { control.classList.add('emby-select-withcolor'); const arrow = node('div'), icon = node('span'); arrow.className = 'selectArrowContainer'; arrow.setAttribute('aria-hidden', 'true'); icon.className = 'selectArrow material-icons keyboard_arrow_down'; arrow.append(icon); wrap.append(arrow); }
    return { wrap, control };
}
function checkbox(label, checked) {
    const wrap = node('div'), caption = node('label'), control = node('input');
    wrap.className = 'checkboxContainer'; caption.className = 'emby-checkbox-label';
    control.type = 'checkbox'; control.id = 'hub-group-' + crypto.randomUUID(); control.className = 'emby-checkbox'; control.checked = checked;
    control.setAttribute('is', 'emby-checkbox'); control.setAttribute('data-embycheckbox', 'true'); caption.htmlFor = control.id;
    const text = node('span', label), outline = node('span'), on = node('span'), off = node('span');
    text.className = 'checkboxLabel'; outline.className = 'checkboxOutline'; outline.setAttribute('aria-hidden', 'true');
    on.className = 'material-icons checkboxIcon checkboxIcon-checked check'; off.className = 'material-icons checkboxIcon checkboxIcon-unchecked';
    outline.append(on, off); caption.append(control, text, outline); wrap.append(caption); return { wrap, control };
}
function editor(value = {}, { readLibraries, makeRatingEditor, signal, policySections = [] } = {}) {
    const root = node('fieldset'), controls = [];
    root.className = 'hubTemplatePermissions'; const legend = node('legend', 'Access permissions'); root.append(legend);
    legend.dataset.help = 'Inherit leaves this setting unset here. A user override takes priority over the access template.';
    const groups = new Map();
    const definitions = policySections.flatMap(([, names]) => names).filter(([name]) => name in fields);
    const ordered = definitions.length ? definitions : Object.keys(fields).map(name => [name, labelText(name)]);
    for (const [name, label] of ordered) {
        const type = fields[name], row = input(label, '', 'select');
        row.control.removeAttribute('is');
        row.control.classList.remove('emby-select-withcolor');
        row.wrap.querySelector('.selectArrowContainer')?.remove();
        for (const [text, val] of [['Inherit', 'inherit'], ...(type === 'boolean' ? [['Allow', 'true'], ['Deny', 'false']] : [['Set', 'set']]), ...(type === 'nullable' ? [['No rating limit', 'null']] : [])]) { const o = node('option', text); o.value = val; row.control.append(o); }
        let libraries, catalogError; const choices = [];
        const rating = type === 'nullable' ? makeRatingEditor?.(value, signal) : null;
        const extra = rating ? { wrap: rating.root, control: rating.input } : type === 'array' ? { wrap: node('details') } : type === 'nullable' ? { wrap: node('p', 'Open this editor from Account Hub to load native parental ratings.') } : type !== 'boolean' ? input('Value', value[name] ?? '') : null;
        if (type === 'array') {
            const feedback = node('p', 'Loading libraries…'); feedback.setAttribute('role', 'status'); extra.wrap.append(node('summary', 'Libraries'), feedback);
            Promise.resolve().then(() => { if (!readLibraries) throw Error('Library options are unavailable. Reopen this editor from Account Hub.'); return readLibraries(signal); }).then(items => {
                if (signal?.aborted || !extra.wrap.isConnected) return;
                libraries = items; feedback.textContent = '';
                for (const item of items) { const choice = checkbox(item.Name, (value[name] || []).includes(item.Id)); choice.id = item.Id; choices.push(choice); extra.wrap.append(choice.wrap); }
                const missing = (value[name] || []).filter(id => !items.some(item => item.Id === id));
                if (missing.length) feedback.textContent = missing.length + ' saved library reference(s) are unavailable and will be preserved.';
                refresh();
            }).catch(error => { if (signal?.aborted || !extra.wrap.isConnected || error.name === 'AbortError') return; catalogError = error; feedback.className = 'hubError'; feedback.textContent = error.message; });
        }
        if (extra && type === 'number') { extra.control.type = 'number'; extra.control.min = '0'; extra.control.max = '1000'; }
        row.control.value = !(name in value) ? 'inherit' : type === 'boolean' ? String(value[name]) : value[name] === null ? 'null' : 'set';
        if (type === 'nullable' && name in value && !Object.hasOwn(value, 'MaxParentalSubRating')) row.control.value = 'set';
        const refresh = () => { if (extra) { extra.wrap.hidden = row.control.value !== 'set'; if (extra.control) extra.control.disabled = extra.wrap.hidden; for (const choice of choices) choice.control.disabled = extra.wrap.hidden; } };
        row.control.onchange = refresh; refresh(); const cell = node('div'); cell.className = 'hubField'; cell.append(row.wrap); if (extra) cell.append(extra.wrap);
        const section = policySections.find(([, names]) => names.some(([key]) => key === name))?.[0];
        if (section) { if (!groups.has(section)) { const area = node('fieldset'); area.append(node('legend', section)); groups.set(section, area); root.append(area); } groups.get(section).append(cell); } else root.append(cell);
        controls.push(() => {
            const mode = row.control.value; if (mode === 'inherit') return [];
            if (type === 'boolean') return [[name, mode === 'true']]; if (mode === 'null') return [[name, null], ['MaxParentalSubRating', null]];
            if (type === 'nullable') { if (!rating) throw Error('Native parental ratings are unavailable. Reopen this editor from Account Hub.'); return Object.entries(rating.value()); }
            if (type === 'array') { if (catalogError || !libraries) throw Error('Library options are unavailable. Close and reopen the editor before changing libraries.'); const known = new Set(libraries.map(item => item.Id)); return [[name, [...new Set(value[name] || [])].filter(id => !known.has(id)).concat(choices.filter(choice => choice.control.checked).map(choice => choice.id))]]; }
            if (extra.control.value.trim() === '' || !extra.control.checkValidity()) throw Error('Enter a valid value for ' + labelText(name));
            return [[name, Number(extra.control.value)]];
        });
    }
    return { root, read: () => Object.fromEntries(controls.flatMap(read => read())) };
}
function diff(views) {
    const root = node('div');
    for (const view of views) {
        const section = node('section'); section.append(node('h4', view.userId + (view.administrator ? ' — administrator excluded' : '')));
        const list = node('dl');
        for (const name of view.changedFields) list.append(node('dt', labelText(name)), node('dd', JSON.stringify(view.current[name]) + ' → ' + (Object.hasOwn(view.desired, name) ? JSON.stringify(view.desired[name]) : 'Unknown (not saved)')));
        if (view.status && view.status !== 'ready') section.append(node('p', view.status));
        else if (!view.changedFields.length) section.append(node('p', 'No managed drift.')); section.append(list); root.append(section);
    }
    return root;
}
export function settingsDialog(title, signal, render) {
    if (signal?.aborted) return;
    const returnFocus = document.activeElement, life = new AbortController();
    const dialog = node('dialog'), body = node('div'), feedback = node('p');
    dialog.className = 'dialog accountHubDialog'; dialog.setAttribute('aria-label', title);
    body.className = 'hubDialogContent'; feedback.setAttribute('role', 'status');
    let dirty = false, busy = false, backdrop = false;
    function close(force = false) {
        if (!force && (busy || dirty && !window.confirm('Discard unsaved changes?'))) return;
        if (life.signal.aborted) return;
        life.abort(); signal?.removeEventListener('abort', dispose);
        dialog.close(); dialog.remove();
        if (!signal?.aborted && returnFocus?.isConnected) returnFocus.focus({ preventScroll: true });
    }
    const dispose = () => close(true);
    const action = (label, run, lock = false) => {
        const control = button(label, async () => {
            if (busy || life.signal.aborted || !control.isConnected) return;
            if (lock) { busy = true; control.disabled = true; }
            feedback.textContent = '';
            try { await run(); }
            catch (error) {
                if (!life.signal.aborted && error.name !== 'AbortError') {
                    feedback.className = 'hubError'; feedback.textContent = error.message;
                }
            } finally { if (lock) { busy = false; control.disabled = false; } }
        });
        return control;
    };
    const closeButton = button('Close', () => close());
    dialog.addEventListener('cancel', event => { event.preventDefault(); close(); });
    dialog.addEventListener('pointerdown', event => {
        const { left, right, top, bottom } = dialog.getBoundingClientRect();
        backdrop = event.target === dialog && (event.clientX < left || event.clientX > right || event.clientY < top || event.clientY > bottom);
    });
    dialog.addEventListener('click', event => { if (backdrop && event.target === dialog) close(); backdrop = false; });
    signal?.addEventListener('abort', dispose, { once: true });
    const header = node('header'); header.className = 'hubDialogHeader';
    header.append(node('h2', title), closeButton);
    dialog.append(header, feedback, body);
    document.body.append(dialog); dialog.showModal(); closeButton.focus();
    return render({ body, signal: life.signal, feedback, action, close, markDirty: () => { dirty = true; } });
}

function editSeerr(value, catalog, signal, save) {
    settingsDialog('Seerr permissions and quotas', signal, ({ body, action, markDirty, close }) => {
        const bits = catalog.map(item => item.value);
        const saved = value?.permissions ?? 0;
        const valid = Number.isSafeInteger(saved) && saved >= 0 && saved <= 2147483647 && bits.length > 0 && new Set(bits).size === bits.length &&
            bits.every(bit => Number.isInteger(bit) && bit > 2 && bit <= 1073741824 && (bit & (bit - 1)) === 0);
        if (!valid || (saved & ~bits.reduce((a, b) => a + b, 0)) !== 0) {
            body.append(node('p', 'Seerr permission options are unavailable. Saved settings are preserved.'));
            return;
        }
        const enabled = checkbox('Manage Seerr access for members', value !== null);
        const panel = node('fieldset');
        const permissions = table('Seerr permissions', ['Permission', 'Description']);
        const choices = catalog.map(item => {
            const control = checkbox(item.name, ((value?.permissions ?? (bits.includes(32) ? 32 : 0)) & item.value) !== 0);
            permissions.add(control.wrap, item.description || '');
            return [item.value, control.control];
        });
        const quotas = table('Seerr quotas', ['Media', 'Limit', 'Days']);
        const quota = (name, current) => {
            const limit = input(name + ' quota limit', current?.limit ?? ''), days = input(name + ' quota days', current?.days ?? '');
            for (const [control, min, max] of [[limit.control, 0, 100000], [days.control, 1, 365]]) {
                control.type = 'number'; control.min = min; control.max = max;
            }
            quotas.add(name, limit.wrap, days.wrap);
            return () => {
                if (!limit.control.reportValidity() || !days.control.reportValidity()) throw Error('Check the quota values.');
                const l = limit.control.value, d = days.control.value;
                if ((l === '') !== (d === '')) throw Error('Provide both a quota limit and days, or leave both blank to inherit.');
                return { limit: l === '' ? null : Number(l), days: d === '' ? null : Number(d) };
            };
        };
        const movie = quota('Movies', value?.movieQuota), tv = quota('TV', value?.tvQuota);
        const update = () => { panel.hidden = panel.disabled = !enabled.control.checked; };
        enabled.control.onchange = update; update();
        panel.append(node('legend', 'Seerr access'), permissions.wrap, node('h3', 'Request quotas'),
            node('p', 'Leave both values blank to inherit. A limit of 0 is unlimited. Manage users bypasses quotas.'), quotas.wrap);
        if (value) enabled.wrap.append(node('p', 'Turning this off stops template sync. Existing Seerr accounts and permissions stay in place.'));
        body.append(enabled.wrap, panel, action('Use these Seerr settings', () => {
            save(enabled.control.checked ? { permissions: choices.reduce((mask, [bit, control]) => mask + (control.checked ? bit : 0), 0), movieQuota: movie(), tvQuota: tv() } : null);
            close(true);
        }));
        body.addEventListener('input', markDirty);
    });
}

function selectSource(api, signal, select) {
    settingsDialog('Import permissions from a user', signal, async ({ body, action, feedback, signal, close }) => {
        const search = input('Search users'), results = node('div');
        search.control.type = 'search';
        body.closest('dialog').classList.add('hubSourceDialog');
        let currentPage = 0;
        async function page(skip) {
            const version = ++currentPage;
            const query = encodeURIComponent(search.control.value.trim());
            results.replaceChildren(node('p', 'Loading users…'));
            let data;
            try { data = await api.read(`users?skip=${skip}&limit=50&search=${query}`, signal); }
            catch (error) {
                if (signal.aborted || version !== currentPage) return;
                results.replaceChildren();
                throw error;
            }
            if (signal.aborted || version !== currentPage) return;
            const list = node('ul'); list.className = 'hubSourceList';
            for (const user of data.items) {
                if (user.id === api.ownerId) continue;
                const choose = action('Import', async () => {
                    const source = await api.read('group-policy/template-source/' + encodeURIComponent(user.id), signal);
                    if (!signal.aborted) { select(source); close(true); }
                }, true);
                choose.setAttribute('aria-label', 'Import from ' + user.username);
                const row = node('li');
                row.append(node('span', user.username), choose);
                list.append(row);
            }
            results.replaceChildren(list.childElementCount ? list : node('p', 'No eligible users on this page.'));
            if (skip > 0) results.append(action('Previous users', () => page(skip - 50), true));
            if (skip + 50 < data.total) results.append(action('Next users', () => page(skip + 50), true));
        }
        const form = node('form'), find = action('Search', () => page(0), true);
        form.onsubmit = event => { event.preventDefault(); find.click(); };
        form.className = 'hubSourceSearch';
        form.append(search.wrap, find);
        body.append(node('p', 'Copies Jellyfin permissions and verified Seerr permissions and quotas. Excludes administrator access.'), form, results);
        search.control.focus();
        try { await page(0); }
        catch (error) { if (!signal.aborted) feedback.textContent = error.message; }
    });
}

export function editAccessTemplate(group, api, onSave) {
    return settingsDialog(group ? 'Edit ' + group.name : 'Create access template', api.signal, async ({ body, signal, feedback, action, close, markDirty }) => {
        const name = input('Template name', group?.name || api.initialName || ''), description = input('Description', group?.description || '');
        name.control.required = true; name.control.maxLength = 100; description.control.maxLength = 1000;
        const settings = group?.settings || {};
        const allow = checkbox('Allow invitation creation by default', settings.allowInvitationCreation === true);
        allow.wrap.dataset.help = 'Applies to members of this template. Individual invitation overrides take priority.';
        let seerr = settings.seerr || null;
        let edit;
        const fields = node('div'), seerrSummary = node('span', seerr ? 'Managed' : 'Off');
        function setJellyfin(value) {
            edit = editor(value, { ...api, signal });
            fields.replaceChildren(edit.root);
        }
        const setSeerr = value => { seerr = value; seerrSummary.textContent = seerr ? 'Managed' : 'Off'; markDirty(); };
        setJellyfin(JSON.parse(group?.policyJson || '{}'));
        const controls = node('div'); controls.className = 'hubGroupActions';
        const useSource = source => {
            setJellyfin(source.managedFields);
            if (source.seerr) setSeerr(source.seerr);
            feedback.textContent = source.seerr ? 'Jellyfin permissions and Seerr settings imported.' : 'Jellyfin permissions imported. This user has no verified Seerr settings.';
            markDirty();
        };
        controls.append(action('Import from user', () => selectSource(api, signal, useSource)), action('Seerr permissions and quotas', async () => {
            const catalog = api.seerrPermissionCatalog || (await api.read('invitation-policy', signal)).seerrPermissionCatalog || [];
            if (!signal.aborted) editSeerr(seerr, catalog, signal, setSeerr);
        }, true), seerrSummary);
        body.append(name.wrap, description.wrap, allow.wrap, controls, fields);
        if (group) body.append(node('p', 'Saving updates current members. Individual Jellyfin overrides stay in effect.'));
        const id = group?.id || crypto.randomUUID();
        const save = action('Save access template', async () => {
            if (!name.control.reportValidity() || !name.control.value.trim()) throw Error('Enter a template name.');
            const payload = { id, groupRevision: group?.revision || 0, name: name.control.value, description: description.control.value,
                managedFields: edit.read(), settings: { version: 1, allowInvitationCreation: allow.control.checked, seerr } };
            let saved;
            try { saved = await api.save(payload, signal); }
            catch (error) {
                if (signal.aborted || error.commandNotDispatched || error.commandRejected || error.name === 'AbortError') throw error;
                save.remove();
                throw Error('Save could not be confirmed. Close and reopen the template to review it. ' + error.message);
            }
            if (signal.aborted) return;
            if (saved.status === 'unknown' || saved.remediationPending) {
                save.remove();
                throw Error('Save could not be confirmed. Close and reopen the template to review it.');
            }
            close(true);
            await onSave(saved);
        }, true);
        body.append(save);
        body.addEventListener('input', markDirty);
        if (api.initialSource) {
            save.disabled = true; controls.inert = true;
            feedback.textContent = 'Reading permissions…';
            try {
                const source = await api.read('group-policy/template-source/' + encodeURIComponent(api.initialSource), signal);
                if (!signal.aborted) { useSource(source); save.disabled = false; }
            } catch (error) {
                if (!signal.aborted) { feedback.className = 'hubError'; feedback.textContent = error.message; }
            } finally { controls.inert = false; }
        }
    });
}

export function mountGroupPolicy(root, { request: transport, signal, readLibraries, policySections, makeRatingEditor, ownerId }) {
    let disposed = false, skip = 0, groupSkip = 0, preview = null, epoch = 0, pendingCommand = null;
    const begin = () => { preview = null; return ++epoch; };
    const current = view => !disposed && !signal?.aborted && view === epoch;
    const selected = new Set(), message = node('p'), uncertainty = node('p'), listMain = node('div'); let main = listMain, modal, modalLife, modalFeedback;
    const request = (path, method, payload, proof) => transport(path, method, payload, proof, modalLife?.signal || signal);
    message.setAttribute('role', 'status'); message.setAttribute('aria-live', 'polite'); uncertainty.setAttribute('role', 'status');
    const guidance = node('p', 'Template edits update current members.');
    guidance.dataset.help = 'Reset clears the template and overrides and restores the access saved at first assignment.';
    root.replaceChildren(node('h2', 'Access templates'), guidance, message, uncertainty, main);
    function closeModal(refresh = false) {
        if (!modal) return;
        if (pendingCommand?.dispatched) uncertainty.textContent = 'A command may have reached Jellyfin. Inspect current intent and history before another action. Command reference: ' + pendingCommand.commandId;
        begin(); modalLife.abort(); modal.close(); modal.remove(); modal = modalLife = modalFeedback = null; main = listMain;
        if (refresh && !disposed && !signal?.aborted) run(groupList)();
    }
    function openModal(label, render) {
        closeModal(); begin(); modalLife = new AbortController(); modal = node('dialog'); modal.className = 'dialog accountHubDialog'; modal.setAttribute('aria-label', label);
        main = node('div'); main.className = 'hubDialogContent'; modalFeedback = node('p'); modalFeedback.setAttribute('role', 'status'); modalFeedback.setAttribute('aria-live', 'polite'); const close = act('Close', () => closeModal(true)); modal.append(close, modalFeedback, main);
        modal.addEventListener('cancel', event => { event.preventDefault(); closeModal(true); });
        let backdrop = false;
        modal.addEventListener('pointerdown', event => { const r = modal.getBoundingClientRect(); backdrop = event.target === modal && (event.clientX < r.left || event.clientX > r.right || event.clientY < r.top || event.clientY > r.bottom); });
        modal.addEventListener('click', event => { if (backdrop && event.target === modal) closeModal(true); backdrop = false; });
        document.body.append(modal); modal.showModal(); close.focus(); return render();
    }
    const run = fn => async () => { if (disposed || signal?.aborted) return; const feedback = modalFeedback || message; try { feedback.textContent = ''; feedback.classList.remove('hubError'); await fn(); } catch (e) { const target = modalFeedback || feedback; if (!disposed && !signal?.aborted && target.isConnected && e.name !== 'AbortError') { target.classList.add('hubError'); target.textContent = e.message; } } };
    const act = (text, fn) => {
        const control = button(text, run(async () => {
            // Visible navigation may supersede an in-flight response. Detached controls
            // cannot issue commands against a view that has already been replaced.
            if (!disposed && !signal?.aborted && control.isConnected) await fn();
        }));
        return control;
    };
    async function command(operation, payload, lifetime) {
        if (pendingCommand) throw new DOMException('Command already pending', 'AbortError');
        const view = epoch;
        const claim = { commandId: crypto.randomUUID(), operation, payload, dispatched: false };
        pendingCommand = claim; preview = null;
        try {
            const state = await transport('workspace', 'GET', undefined, false, lifetime || modalLife?.signal || signal);
            if (!current(view) || lifetime?.aborted) throw new DOMException('View changed', 'AbortError');
            // This includes the parent's proof transport. Never open another proof
            // dialog or manufacture a new command while its outcome is outstanding.
            claim.dispatched = true;
            const result = await transport('group-policy/commands/' + operation, 'POST', { revision: state.revision, commandId: claim.commandId, payload }, true, lifetime || modalLife?.signal || signal);
            if (!current(view)) throw new DOMException('View changed', 'AbortError');
            if (result.status === 'unknown' || result.remediationPending === true) {
                outcomes(result, claim);
                if (lifetime) return result;
                throw new DOMException('Inspect uncertain command', 'AbortError');
            }
            return result;
        } catch (error) {
            // Only the trusted parent transport can establish cancellation before
            // fetch. Ordinary aborts/timeouts still preserve uncertain outcomes.
            if (error.commandNotDispatched === true || error.commandRejected === true) { claim.dispatched = false; throw error; }
            if (claim.dispatched && current(view) && !uncertainty.textContent.includes(claim.commandId))
                outcomes({ status: 'unknown', remediationPending: true }, claim);
            if (claim.dispatched && lifetime) return { status: 'unknown' };
            if (claim.dispatched) throw new DOMException('Command outcome needs review', 'AbortError');
            throw error;
        } finally { if (pendingCommand === claim) pendingCommand = null; }
    }
    const targets = views => views.map(v => ({ userId: v.userId, revision: v.revision, groupRevision: v.groupRevision }));
    async function groupList() {
        closeModal();
        const view = begin(), data = await request('group-policy/groups?skip=' + groupSkip + '&limit=50'); if (!current(view)) return;
        main.replaceChildren(act('Create access template', () => groupEdit()), act('Members and assignments', () => people()), act('Refresh', groupList));
        const groups = table('Access templates', ['Template', 'Description', 'Member updates', 'Actions']); main.append(groups.wrap);
        for (const group of data.items) {
            const controls = node('div'); controls.className = 'hubGroupActions';
            const rowAction = (label, accessible, action) => { const b = act(label, action); b.setAttribute('aria-label', accessible); b.title = accessible; return b; };
            if (!group.isSystem) controls.append(rowAction('Edit', 'Edit ' + group.name, () => groupEdit(group)));
            controls.append(rowAction('Members', 'Members of ' + group.name, () => openModal('Members of ' + group.name, () => members(group))));
            if (!group.isSystem) controls.append(rowAction('Delete unused', 'Delete unused ' + group.name, async () => { await command('group.delete', { id: group.id, groupRevision: group.revision }); await groupList(); }));
            const updates = (data.updates || []).filter(update => update.groupId === group.id);
            const pending = updates.filter(update => ['pending', 'seerr', 'seerr_dispatching'].includes(update.state)).reduce((sum, update) => sum + update.count, 0);
            const attention = updates.reduce((sum, update) => sum + update.count, 0) - pending;
            groups.add(group.name, group.description || '—', [pending ? `${pending} queued` : '', attention ? `${attention} need review` : ''].filter(Boolean).join(' · ') || '—', controls);
        }
        if (!data.items.length) main.append(node('p', 'No access templates.'));
        page(main, groupSkip, data.total, n => { groupSkip = n; return groupList(); });
    }
    function page(container, start, total, change) {
        if (start === 0 && total <= 50) return;
        const pages = Math.max(1, Math.ceil(total / 50)), currentPage = Math.floor(start / 50) + 1;
        const pager = node('form'), previous = act('←', () => change(Math.max(0, start - 50))), next = act('→', () => change(start + 50));
        pager.className = 'hubPagination'; pager.setAttribute('aria-label', 'Pagination');
        previous.setAttribute('aria-label', 'Previous page'); previous.title = 'Previous page'; next.setAttribute('aria-label', 'Next page'); next.title = 'Next page';
        previous.disabled = start === 0; next.disabled = start + 50 >= total;
        const jump = input('Page', currentPage); jump.control.type = 'number'; jump.control.min = '1'; jump.control.max = String(pages); jump.control.step = '1'; jump.control.required = true;
        const go = node('button', 'Go'); go.type = 'submit'; go.className = 'emby-button raised'; go.setAttribute('is', 'emby-button');
        pager.onsubmit = event => { event.preventDefault(); if (!pager.isConnected || !jump.control.reportValidity()) return; const number = Number(jump.control.value); if (!Number.isInteger(number) || number < 1 || number > pages) return; run(() => change((number - 1) * 50))(); };
        pager.append(previous, jump.wrap, node('span', 'of ' + pages), go, next, node('span', `${total ? start + 1 : 0}–${Math.min(start + 50, total)} of ${total}`)); container.append(pager);
    }
    function groupEdit(group) {
        return editAccessTemplate(group, { signal, ownerId, readLibraries, makeRatingEditor, policySections,
            read: (path, lifetime) => transport(path, 'GET', undefined, false, lifetime),
            save: (payload, lifetime) => command('group.save', payload, lifetime)
        }, async () => { await groupList(); message.textContent = group ? 'Access template saved. Member updates run in the background.' : 'Access template created.'; });
    }
    async function members(group, memberSkip = 0) {
        const back = () => members(group, memberSkip);
        const view = begin(), data = await request(`group-policy/members?groupId=${encodeURIComponent(group.id)}&skip=${memberSkip}&limit=50`); if (!current(view)) return;
        main.replaceChildren(node('h3', group.name + ' members'), act('Back to access templates', groupList));
        if (!data.items.length) { main.append(node('p', 'No members on this page.')); }
        else {
            const list = table(group.name + ' members', ['Member', 'Status', 'Template update', 'Actions']);
            for (const member of data.items) {
                const name = member.username || member.userId;
                const edit = act('View access', () => person(member.userId, 0, 0, back, name));
                edit.setAttribute('aria-label', 'View access for ' + name);
                const update = member.update;
                const state = !update ? '—' : ['pending', 'seerr', 'seerr_dispatching'].includes(update.state) ? 'Queued' :
                    update.error === 'seerr_discovery_required' ? 'Test the Seerr connection and review access for this member.' :
                    'Needs review' + (update.error ? ' (' + update.error + ')' : '');
                list.add(name, member.username ? member.administrator ? 'Administrator' : member.disabled ? 'Disabled' : 'Active' : 'Account unavailable', state, edit);
            }
            main.append(list.wrap);
        }
        page(main, memberSkip, data.total, n => members(group, n));
    }
    async function people(search = '') {
        const view = begin(), data = await request(`users?skip=${skip}&limit=50&search=${encodeURIComponent(search)}`); if (!current(view)) return;
        const find = input('Search users', search), searchButton = act('Search', () => { skip = 0; selected.clear(); return people(find.control.value); });
        main.replaceChildren(node('h3', 'Members and assignments'), act('Back to access templates', groupList), find.wrap, searchButton);
        const list = table('Members and assignments', ['Select', 'Member', 'Status', 'Actions']);
        for (const user of data.items) {
            const choice = checkbox('Select ' + user.username, selected.has(user.id)); choice.control.disabled = user.administrator;
            choice.wrap.classList.add('hubRowSelection');
            choice.control.onchange = () => { preview = null; if (choice.control.checked) { if (selected.size >= 100) { choice.control.checked = false; message.textContent = 'Select at most 100 users.'; return; } selected.add(user.id); } else selected.delete(user.id); };
            const edit = act('View access', () => person(user.id, 0, 0, () => people(search), user.username));
            edit.setAttribute('aria-label', 'View access for ' + user.username);
            list.add(choice.wrap, user.username, user.administrator ? 'Administrator' : user.disabled ? 'Disabled' : 'Active', edit);
        }
        if (data.items.length) main.append(list.wrap); else main.append(node('p', 'No matching members.'));
        main.append(act('Dry run selected policy', () => review([...selected])), act('Dry run reset selected', () => review([...selected], 'reset'))); page(main, skip, data.total, n => { skip = n; return people(search); });
    }
    async function person(id, groupPage = 0, snapshotSkip = 0, back = people, name) {
        const responseEpoch = begin();
        const [view, groups, snapshots] = await Promise.all([request(`group-policy/users/${id}/drift`), request(`group-policy/groups?skip=${groupPage}&limit=50`), request(`group-policy/users/${id}/snapshots?skip=${snapshotSkip}&limit=50`)]); if (!current(responseEpoch)) return;
        const select = input('Access template (one per user)', '', 'select'), none = node('option', 'No template'); none.value = ''; select.control.append(none);
        if (view.groupId && !groups.items.some(g => g.id === view.groupId)) { const old = node('option', 'Current template (browse pages to edit)'); old.value = view.groupId; select.control.append(old); }
        for (const group of groups.items) { const o = node('option', group.name); o.value = group.id; select.control.append(o); } select.control.value = view.groupId || '';
        const overrides = editor(view.overrides, { readLibraries, makeRatingEditor, policySections, signal: modalLife?.signal || signal });
        const reopen = () => person(id, groupPage, snapshotSkip, back, name);
        main.replaceChildren(node('h3', name ? 'Access for ' + name : 'Member access'), act('Back to members', back), diff([view]));
        if (view.administrator || id === ownerId) {
            main.append(node('p', 'Administrator and owner permissions are protected.'));
            if (view.groupId && id !== ownerId) main.append(act('Remove template assignment', async () => {
                await command('assign', { userId: id, assignmentRevision: view.revision, groupId: null, groupRevision: 0, overrides: view.overrides });
                await reopen();
            }));
            return;
        }
        if (view.status === 'rating_review_required') main.append(node('p', 'Historical parental sub-rating was not saved. Choose an explicit parental-rating override below, save intent, then preview a new apply. Old reset/rollback cannot restore that unknown value; use a newly reviewed access change instead.'));
        main.append(select.wrap, overrides.root, act('Save assignment and override intent', async () => { const group = groups.items.find(g => g.id === select.control.value); if (select.control.value && !group) throw Error('Browse to the current template page before saving.'); await command('assign', { userId: id, assignmentRevision: view.revision, groupId: group?.id || null, groupRevision: group?.revision || 0, overrides: overrides.read() }); await reopen(); }), act('Dry run reconciliation', () => review([id], 'apply', reopen)), act('Dry run reset', () => review([id], 'reset', reopen)));
        page(main, groupPage, groups.total, n => person(id, n, snapshotSkip, back, name));
        main.append(node('h3', 'Managed rollback snapshots'));
        for (const snapshot of snapshots.items) main.append(act(new Date(snapshot.createdAt).toLocaleString() + ' — ' + snapshot.outcome, async () => {
            const before = JSON.parse(snapshot.beforeJson), after = before;
            const rollbackEpoch = begin();
            const current = await request(`group-policy/users/${id}/drift`);
            if (disposed || rollbackEpoch !== epoch) return;
            main.replaceChildren(node('h3', 'Review managed-only rollback'), diff([{ ...current, desired: after, changedFields: Object.keys(before).filter(k => JSON.stringify(before[k]) !== JSON.stringify(current.current[k])) }]), act('Confirm rollback', async () => { const result = await command('rollback', { targets: targets([current]), snapshotId: snapshot.id }); outcomes(result); }), act('Cancel', reopen));
        }));
        page(main, snapshotSkip, snapshots.total, n => person(id, groupPage, n, back, name));
    }
    async function review(ids, mode = 'apply', back = people) {
        if (!ids.length) throw Error('Select users first.');
        const view = begin();
        const views = await request('group-policy/preview', 'POST', { targets: ids.map(userId => ({ userId, revision: 0 })), mode }); if (!current(view)) return;
        preview = { targets: targets(views), mode };
        if (views.some(item => item.status && item.status !== 'ready')) { preview = null; main.replaceChildren(diff(views), node('p', 'Resolve the reported access review before applying. Historical rating values must be explicitly reviewed, not inferred.'), act('Back to access templates', groupList)); return; }
        const reviewed = preview;
        main.replaceChildren(node('h3', 'Dry run — ' + mode), diff(views), act('Confirm ' + mode + ' for reviewed users', async () => {
            if (!current(view) || preview !== reviewed) throw Error('Repeat the dry run.'); preview = null;
            const result = await command(reviewed.mode, { targets: reviewed.targets }); outcomes(result);
        }), act('Cancel', back));
    }
    function outcomes(result, claim) {
        main.replaceChildren(node('h3', 'Per-user outcomes'));
        if (result.status === 'unknown' || result.remediationPending === true) {
            uncertainty.textContent = 'This operation may have reached Jellyfin. It is not automatically repeated. Inspect saved intent, snapshots and current access before reviewing a separate new action.' + (claim ? ' Command reference: ' + claim.commandId : '');
            main.append(node('p', 'Operation needs review; completion is not confirmed.'));
            const ids = new Set([...(claim?.payload?.targets || []).map(target => target.userId), ...(claim?.payload?.userId ? [claim.payload.userId] : [])]);
            for (const id of ids) main.append(act('Inspect current drift for ' + id, () => person(id)));
        }
        for (const outcome of result.outcomes || []) main.append(node('p', outcome.userId + ': ' + outcome.status), act('Inspect current drift', () => person(outcome.userId)));
        const help = node('p', 'Inspect any account that needs review.'); help.dataset.help = 'An uncertain operation may have reached Jellyfin. Inspect current access before another change; operations are not automatically repeated.';
        if ((result.outcomes || []).some(outcome => !['applied', 'administrator_skipped'].includes(outcome.status))) main.append(help);
        main.append(act('Back to access templates', groupList));
    }
    const cleanup = () => { disposed = true; closeModal(); preview = null; selected.clear(); uncertainty.textContent = ''; main.replaceChildren(); };
    signal?.addEventListener('abort', cleanup, { once: true }); run(groupList)(); return cleanup;
}
