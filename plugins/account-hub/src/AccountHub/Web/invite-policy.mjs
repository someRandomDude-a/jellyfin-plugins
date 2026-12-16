// Administrator-only editor. Server authorization remains authoritative for every save.
export async function mountInvitationPolicy(root, api) {
    let busy = false, closed = false, peopleSkip = 0, peopleTotal = 0;
    const alive = () => !closed && !api.signal?.aborted;
    const el = (tag, text) => { const n = document.createElement(tag); if (text) n.textContent = text; return n; };
    const status = el('p'); status.setAttribute('role', 'status'); root.append(el('h2', 'Invitation settings'), status);
    const panel = el('div'), review = el('section'); root.append(review, panel);
    const initial = api.policy || await api.read('invitation-policy');
    if (!alive()) return () => {};
    let templates = initial.ownerId ? (await api.read('group-policy/catalog')).items : [];
    if (!alive()) return () => {};
    let baseline = initial.settings, revision = initial.revision;
    let settings = structuredClone(baseline);
    const userSettings = new Map(settings.users.map(u => [u.userId, u]));
    function field(parent, name, value, options) {
        const wrap = el('div'), label = el('label', name), n = el(options ? 'select' : 'input');
        n.id = 'invitation-policy-' + newId(); label.htmlFor = n.id;
        if (options) { for (const [text, v] of options) n.append(new Option(text, v)); n.value = value ?? ''; n.className = 'emby-select'; n.setAttribute('is', 'emby-select'); }
        else { n.type = typeof value === 'boolean' ? 'checkbox' : typeof value === 'number' ? 'number' : 'text'; if (n.type === 'checkbox') n.checked = value; else n.value = value ?? ''; n.className = n.type === 'checkbox' ? 'emby-checkbox' : 'emby-input'; }
        if (n.type === 'checkbox') {
            wrap.className = 'checkboxContainer hubField'; label.className = 'emby-checkbox-label'; label.textContent = '';
            n.setAttribute('is', 'emby-checkbox'); n.setAttribute('data-embycheckbox', 'true');
            const caption = el('span', name); caption.className = 'checkboxLabel';
            const outline = el('span'); outline.className = 'checkboxOutline'; outline.setAttribute('aria-hidden', 'true');
            const checked = el('span'), unchecked = el('span'); checked.className = 'material-icons checkboxIcon checkboxIcon-checked check'; unchecked.className = 'material-icons checkboxIcon checkboxIcon-unchecked'; outline.append(checked, unchecked);
            label.append(n, caption, outline); wrap.append(label);
        } else {
            wrap.className = (options ? 'selectContainer' : 'inputContainer') + ' hubField'; label.className = options ? 'selectLabel' : 'inputLabel';
            if (!options) { n.labelElement = label; n.setAttribute('is', 'emby-input'); }
            wrap.append(label, n);
            if (options) {
                n.classList.add('emby-select-withcolor'); const arrow = el('div'); arrow.className = 'selectArrowContainer'; arrow.setAttribute('aria-hidden', 'true');
                const icon = el('span'); icon.className = 'selectArrow material-icons keyboard_arrow_down'; arrow.append(icon); wrap.append(arrow);
            }
            n.addEventListener('focus', () => label.classList.add(options ? 'selectLabelFocused' : 'inputLabelFocused'));
            n.addEventListener('blur', () => label.classList.remove(options ? 'selectLabelFocused' : 'inputLabelFocused'));
        }
        parent.append(wrap); return n;
    }
    const button = (parent, text, action, enabled = () => true) => {
        const b = el('button'); b.type = 'button'; b.setAttribute('is', 'emby-button');
        b.className = 'emby-button raised' + (text.startsWith('Save ') || text === 'Confirm owner' ? ' button-submit' : '');
        const foreground = el('span', text); foreground.className = 'emby-button-foreground'; b.append(foreground);
        b.onclick = async () => { if (busy || !alive() || !enabled()) return; busy = true; b.disabled = true; const previous = parent.querySelector(':scope > .hubInlineError'); previous?.remove(); try { await action(); } catch (e) { if (alive() && e.name !== 'AbortError') { const feedback = el('p', e.message); feedback.className = 'hubInlineError hubError'; feedback.setAttribute('role', 'alert'); b.after(feedback); } } finally { busy = false; if (alive()) b.disabled = !enabled(); } };
        b.disabled = !enabled(); parent.append(b); return b;
    };
    if (!initial.ownerId) {
        panel.append(el('p', 'Only the server owner should claim this role. This choice is permanent.'));
        const confirm = field(panel, 'I am the server owner', false);
        button(panel, 'Confirm owner', async () => { if (!confirm.checked) throw Error('Confirm that you are the server owner.'); await api.write('invitation-policy/owner', { ownerConfirmed: true }); await api.reload(); });
        return () => { closed = true; root.replaceChildren(); };
    }
    const permissionHelp = el('p', 'Members inherit invitation permission from their access template. Individual overrides take priority. Existing invitations keep their original template.');
    permissionHelp.dataset.helpDetails = 'How invitation permissions work'; panel.append(permissionHelp);
    const defaultApproval = field(panel, 'Require approval by default', settings.defaultApproval);
    const mandatory = field(panel, 'Make approval mandatory for every profile', settings.mandatoryApproval);
    const choices = () => [['Inherit global profile', ''], ...settings.profiles.map(p => [p.name, p.id])];
    const defaultProfile = field(panel, 'Global default invite profile', settings.defaultProfileId, [['No profile assigned', ''], ...settings.profiles.map(p => [p.name, p.id])]);
    const profileArea = el('div'); profileArea.className = 'hubTableWrap';
    panel.append(el('h3', 'Invitation profiles'), profileArea);
    function refreshDefaultChoices() {
        const chosen = defaultProfile.value; defaultProfile.replaceChildren(...[['No profile assigned', ''], ...settings.profiles.map(p => [p.name, p.id])].map(([n, v]) => new Option(n, v))); defaultProfile.value = chosen;
        for (const select of people.querySelectorAll('[data-invite-profile]')) { const value = select.value; select.replaceChildren(...choices().map(([name, id]) => new Option(name, id))); select.value = value; }
        const bulkChoice = bulkProfile.value;
        bulkProfile.replaceChildren(...bulkProfileChoices().map(([name, id]) => new Option(name, id))); bulkProfile.value = bulkChoice;
    }
    function templateName(id) { return id ? templates.find(template => template.id === id)?.name || 'Unavailable' : 'Native Jellyfin defaults'; }
    async function refreshTemplates() {
        templates = (await api.read('group-policy/catalog')).items;
        if (alive()) drawProfiles();
    }
    function selectTemplate(current, onSelect, signal, allowNone = true) {
        api.settingsDialog(allowNone ? 'Choose access template' : 'Edit access template', signal, ({ body, signal, action, close }) => {
            const controls = el('div');
            const options = () => [...(allowNone ? [['Native Jellyfin defaults', '']] : [['Choose a template', '']]), ...templates.map(t => [t.name, t.id])];
            const select = field(body, 'Access template', current, options());
            const sync = id => {
                select.replaceChildren(...options().map(([name, id]) => new Option(name, id)));
                select.value = id; update();
            };
            const launch = group => api.editTemplate(group, signal, async saved => {
                const entry = { id: saved.id, name: saved.name, isSystem: saved.isSystem, allowInvitationCreation: saved.settings?.allowInvitationCreation };
                templates = [...templates.filter(t => t.id !== entry.id), entry].sort((a, b) => a.name.localeCompare(b.name));
                sync(saved.id); drawProfiles();
            });
            const edit = action('Edit selected access template', async () => {
                const group = await api.read('group-policy/groups/' + encodeURIComponent(select.value), signal);
                if (!signal.aborted) launch(group);
            }, true);
            const update = () => { edit.disabled = !select.value || templates.find(t => t.id === select.value)?.isSystem === true; };
            select.onchange = update; update();
            if (allowNone) {
                if (current && !templates.some(t => t.id === current)) select.append(new Option('Saved template unavailable', current, true, true));
                controls.append(action('Use selected template', () => {
                    if (select.value && !templates.some(t => t.id === select.value)) throw Error('Select an available template.');
                    onSelect(select.value || null); close(true);
                }));
            }
            controls.append(action('Create access template', () => launch()), edit);
            body.append(controls);
        });
    }
    function editProfile(p) {
        api.settingsDialog(p.name, api.signal, ({ body: details, signal, action, close, markDirty }) => {
        const name = field(details, 'Profile name', p.name); name.maxLength = 80;
        let templateId = p.groupId;
        const selected = el('p', 'Access template: ' + templateName(templateId));
        details.append(selected, action('Change template', () => selectTemplate(templateId, id => {
            templateId = id; selected.textContent = 'Access template: ' + templateName(id); markDirty();
        }, signal)));
        const approval = field(details, 'Approval', p.approval === null ? '' : String(p.approval), [['Inherit global default', ''], ['Require approval', 'true'], ['No approval unless mandatory', 'false']]);
        const discord = field(details, 'Require invitee Discord verification', p.requireDiscord);
        discord.disabled = !api.discordInstalled; discord.closest('.hubField').hidden = !api.discordInstalled;
        const inputs = {};
        const limits = el('div'); limits.className = 'hubCompactFields'; details.append(limits);
        for (const [key, text, min, max] of [['minUses', 'Minimum uses', 1, 100], ['maxUses', 'Maximum uses', 1, 100], ['defaultUses', 'Default uses', 1, 100], ['minExpiryMinutes', 'Minimum expiry (minutes)', 15, 43200], ['maxExpiryMinutes', 'Maximum expiry (minutes)', 15, 43200], ['defaultExpiryMinutes', 'Default expiry (minutes)', 15, 43200], ['dailyLimit', 'Invitations per rolling 24 hours', 1, 20]]) {
            const n = field(limits, text, p[key]); n.min = min; n.max = max; n.required = true; inputs[key] = n;
        }
        details.addEventListener('input', markDirty);
        details.append(action('Keep profile changes', () => {
            if (!name.value.trim() || !Object.values(inputs).every(n => n.reportValidity())) throw Error('Enter a profile name and valid limits.');
            const limits = Object.fromEntries(Object.entries(inputs).map(([key, input]) => [key, Number(input.value)]));
            if (limits.defaultUses < limits.minUses || limits.defaultUses > limits.maxUses ||
                limits.defaultExpiryMinutes < limits.minExpiryMinutes || limits.defaultExpiryMinutes > limits.maxExpiryMinutes)
                throw Error('Each default must be within its minimum and maximum.');
            const updated = { ...p, name: name.value.trim(), groupId: templateId, approval: approval.value === '' ? null : approval.value === 'true',
                requireDiscord: discord.checked, ...limits, seerr: null };
            const index = settings.profiles.findIndex(profile => profile.id === updated.id);
            if (index < 0) settings.profiles.push(updated);
            else settings.profiles[index] = updated;
            close(true); drawProfiles(); refreshDefaultChoices();
            profileArea.querySelector(`[data-profile-id="${updated.id}"]`)?.focus({ preventScroll: true });
            status.textContent = 'Profile changes ready. Save invitation settings to apply them.';
        }));
        });
    }
    function drawProfiles() {
        if (settings.profiles.length === 0) { profileArea.replaceChildren(el('p', 'No invitation profiles.')); return; }
        const table = el('table'), head = el('thead'), headings = el('tr'), body = el('tbody'); table.className = 'tbl hubTable';
        for (const label of ['Profile', 'Access template', 'Approval']) { const th = el('th', label); th.scope = 'col'; headings.append(th); }
        head.append(headings); table.append(head, body); profileArea.replaceChildren(table);
        for (const p of settings.profiles) {
            const row = el('tr'), name = el('td');
            button(name, p.name, () => editProfile(p)).dataset.profileId = p.id;
            row.append(name, el('td', templateName(p.groupId)), el('td', p.approval === null ? 'Inherit' : p.approval ? 'Required' : 'Unless mandatory'));
            body.append(row);
        }
    }
    drawProfiles();
    button(panel, 'Add invite profile', () => {
        if (settings.profiles.length >= 100) throw Error('Maximum 100 profiles.');
        editProfile({ id: newId(), name: 'New invite profile', groupId: null, minUses: 1, maxUses: 1, defaultUses: 1,
            minExpiryMinutes: 15, maxExpiryMinutes: 10080, defaultExpiryMinutes: 10080, dailyLimit: 5, approval: null, requireDiscord: false, seerr: null });
    });
    button(panel, 'Create access template', () => api.editTemplate(undefined, api.signal, refreshTemplates));
    button(panel, 'Edit access template', () => selectTemplate(null, null, api.signal, false));
    const overrides = el('details'), people = el('div'), searchForm = el('form'), bulk = el('div'), paging = el('div');
    overrides.className = 'hubOverrideDisclosure';
    people.className = 'hubTableWrap hubOverrideScroll'; people.tabIndex = 0;
    people.setAttribute('role', 'region'); people.setAttribute('aria-label', 'Individual user overrides');
    searchForm.className = bulk.className = paging.className = 'hubToolbar';
    overrides.append(el('summary', 'Individual user overrides'),
        el('p', 'Choosing a profile resets permission to its template default. You can override it afterward.'),
        searchForm, bulk, people, paging); panel.append(overrides);
    const search = field(searchForm, 'Search users', ''); search.type = 'search'; search.maxLength = 128;
    const selected = new Map(), selectionStatus = el('span'); selectionStatus.setAttribute('role', 'status');
    const keep = 'unchanged', permissionChoices = [['Inherit', ''], ['Allow', 'true'], ['Deny', 'false']];
    const bulkProfileChoices = () => [['Keep current', keep], ...choices()];
    const bulkPermission = field(bulk, 'Selected users’ invitation permission', keep, [['Keep current', keep], ...permissionChoices]);
    const bulkProfile = field(bulk, 'Selected users’ invite profile', keep, bulkProfileChoices());
    let visibleUsers = [], loading, loaded = false, searchTimer;
    const pick = user => userSettings.get(user.id) || { userId: user.id, allowed: null, profileId: null };
    const canSetPermission = user => initial.isOwner || !user.administrator;
    const permissionValue = value => value === '' ? null : value === 'true';
    function profilePermission(id) {
        const groupId = settings.profiles.find(item => item.id === id)?.groupId;
        if (!groupId) return null;
        const template = templates.find(item => item.id === groupId);
        if (typeof template?.allowInvitationCreation !== 'boolean') throw Error('The profile’s access template is unavailable. Review it before assigning the profile.');
        return template.allowInvitationCreation;
    }
    const apply = button(bulk, 'Apply to selected', () => {
        const profileChanged = bulkProfile.value !== keep;
        const assignedPermission = profileChanged ? profilePermission(bulkProfile.value) : null;
        let skipped = 0;
        for (const user of selected.values()) {
            const previous = pick(user), permitted = canSetPermission(user);
            if (!permitted && (profileChanged || bulkPermission.value !== keep)) skipped++;
            userSettings.set(user.id, { ...previous,
                allowed: !permitted ? previous.allowed : profileChanged ? assignedPermission :
                    bulkPermission.value !== keep ? permissionValue(bulkPermission.value) : previous.allowed,
                profileId: bulkProfile.value !== keep ? bulkProfile.value || null : previous.profileId });
        }
        drawUsers();
        selectionStatus.textContent = 'Draft updated. Save invitation settings to apply.' +
            (skipped ? ` Only the owner can change invitation permission for the ${skipped} selected administrator(s).` : '');
    }, () => selected.size > 0 && (bulkPermission.value !== keep || bulkProfile.value !== keep));
    const clear = button(bulk, 'Clear selection', () => { selected.clear(); drawUsers(); }, () => selected.size > 0);
    bulk.append(selectionStatus);
    const updateSelection = () => {
        selectionStatus.textContent = `${selected.size} selected`;
        bulkPermission.disabled = bulkProfile.value !== keep;
        apply.disabled = !selected.size || bulkPermission.value === keep && bulkProfile.value === keep;
        clear.disabled = !selected.size;
    };
    bulkPermission.onchange = bulkProfile.onchange = updateSelection;
    updateSelection();
    async function users(start) {
        loading?.abort();
        const read = new AbortController(); loading = read;
        people.setAttribute('aria-busy', 'true'); previous.disabled = next.disabled = true;
        try {
                const query = search.value.trim();
                const result = await api.read('users?skip=' + start + '&limit=50' + (query ? '&search=' + encodeURIComponent(query) : ''), read.signal);
                if (!alive() || read.signal.aborted) return;
                peopleSkip = start; peopleTotal = result.total; visibleUsers = result.items || []; loaded = true;
                for (const user of visibleUsers) if (selected.has(user.id)) selected.set(user.id, user);
                drawUsers();
        } finally {
            if (loading === read) {
                loading = null; people.removeAttribute('aria-busy');
                previous.disabled = peopleSkip === 0; next.disabled = peopleSkip + 50 >= peopleTotal;
                paging.hidden = previous.disabled && next.disabled;
            }
        }
    }
    function drawUsers() {
        const table = el('table'); table.className = 'tbl hubTable hubInviteOverrides';
        const head = el('thead'), headings = el('tr');
        const checkbox = label => { const input = el('input'); input.type = 'checkbox'; input.setAttribute('aria-label', label); return input; };
        const selectPage = checkbox('Select users on this page'), selectColumn = el('th');
        selectColumn.scope = 'col'; selectColumn.append(selectPage); headings.append(selectColumn);
        for (const name of ['User', 'Can invite', 'Profile']) { const th = el('th', name); th.scope = 'col'; headings.append(th); }
        head.append(headings); const body = el('tbody'); table.append(head, body); people.replaceChildren(table);
        const checks = new Map();
        function syncSelection() {
            const count = visibleUsers.filter(user => selected.has(user.id)).length;
            selectPage.checked = count > 0 && count === visibleUsers.length;
            selectPage.indeterminate = count > 0 && count < visibleUsers.length;
            selectPage.disabled = !visibleUsers.length;
            updateSelection();
        }
        for (const user of visibleUsers) {
            const row = el('tr'), identity = el('th', user.username + (user.administrator ? ' (administrator)' : '')); identity.scope = 'row';
            const check = checkbox('Select ' + user.username), selection = el('td');
            selection.append(check); check.checked = selected.has(user.id); checks.set(user.id, check);
            check.onchange = () => { if (check.checked) selected.set(user.id, user); else selected.delete(user.id); syncSelection(); };
            const permissionCell = el('td'), profileCell = el('td'); row.append(selection, identity, permissionCell, profileCell); body.append(row);
            const setting = pick(user);
            const allowed = field(permissionCell, 'Create invitations', setting.allowed === null ? '' : String(setting.allowed), permissionChoices); allowed.disabled = !canSetPermission(user);
            allowed.setAttribute('aria-label', 'Create invitations for ' + user.username);
            if (allowed.disabled) allowed.title = 'Only the server owner can change administrator invitation permission.';
            const profile = field(profileCell, 'Assigned invite profile', setting.profileId, choices()); profile.dataset.inviteProfile = user.id;
            profile.setAttribute('aria-label', 'Assigned invite profile for ' + user.username);
            const changed = () => { userSettings.set(user.id, { userId: user.id, allowed: allowed.disabled ? pick(user).allowed : permissionValue(allowed.value), profileId: profile.value || null }); };
            const paint = () => { allowed.dataset.permission = allowed.value; };
            paint();
            allowed.onchange = () => { changed(); paint(); };
            profile.onchange = () => {
                try {
                    if (!allowed.disabled) {
                        const permission = profilePermission(profile.value);
                        allowed.value = permission === null ? '' : String(permission);
                        status.textContent = 'Invitation permission set to ' + allowed.selectedOptions[0].textContent + '. Save invitation settings to apply.';
                    }
                    changed(); paint();
                } catch (error) { profile.value = pick(user).profileId || ''; report(error); }
            };
        }
        selectPage.onchange = () => {
            for (const user of visibleUsers) {
                const check = checks.get(user.id); check.checked = selectPage.checked;
                if (check.checked) selected.set(user.id, user); else selected.delete(user.id);
            }
            syncSelection();
        };
        if (!visibleUsers.length) { const row = el('tr'), empty = el('td', 'No users found.'); empty.colSpan = 4; row.append(empty); body.append(row); }
        syncSelection();
    }
    const previous = button(paging, 'Previous users', () => users(Math.max(0, peopleSkip - 50)), () => peopleSkip > 0);
    const next = button(paging, 'Next users', () => users(peopleSkip + 50), () => peopleSkip + 50 < peopleTotal);
    const report = error => { if (alive() && error.name !== 'AbortError') status.textContent = error.message; };
    overrides.addEventListener('toggle', () => { if (overrides.open && !loaded) void users(0).catch(report); });
    searchForm.onsubmit = event => {
        event.preventDefault();
        clearTimeout(searchTimer); void users(0).catch(report);
    };
    search.oninput = () => {
        clearTimeout(searchTimer); loading?.abort();
        searchTimer = setTimeout(() => { if (alive()) void users(0).catch(report); }, 300);
    };
    const draft = () => ({ ...settings, defaultAllowed: false, defaultApproval: defaultApproval.checked, mandatoryApproval: mandatory.checked,
        defaultProfileId: defaultProfile.value || null, profiles: settings.profiles.map(p => ({ ...p, seerr: null })),
        users: [...userSettings.values()].filter(u => u.allowed !== null || u.profileId !== null) });
    const fields = [
        ['defaultApproval', 'Default approval', defaultApproval],
        ['mandatoryApproval', 'Mandatory approval', mandatory],
        ['defaultProfileId', 'Default invite profile', defaultProfile]
    ];
    function applyDraft(value) {
        settings = value;
        defaultApproval.checked = value.defaultApproval;
        mandatory.checked = value.mandatoryApproval;
        userSettings.clear();
        for (const user of value.users) userSettings.set(user.userId, user);
        drawProfiles();
        refreshDefaultChoices();
        defaultProfile.value = value.defaultProfileId || '';
        if (loaded) drawUsers();
    }
    async function refreshPolicy() {
        panel.inert = true;
        const heading = el('h3', 'Loading saved invitation settings…'); heading.tabIndex = -1;
        review.replaceChildren(heading); heading.focus();
        let latest;
        try {
            latest = await api.read('invitation-policy');
        } catch (error) {
            if (!alive() || error.name === 'AbortError') return;
            heading.textContent = 'Could not load saved invitation settings';
            const retry = button(review, 'Retry loading settings', refreshPolicy);
            retry.focus();
            return;
        }
        if (!alive()) return;
        const local = draft(), saved = latest.settings, conflicts = [];
        const comparable = value => JSON.stringify(value, (key, item) => {
            if (key === 'authorizedBy') return undefined;
            if (!item || typeof item !== 'object' || Array.isArray(item)) return item;
            return Object.fromEntries(Object.keys(item).sort().map(name => [name, item[name]]));
        });
        const equal = (a, b) => comparable(a) === comparable(b);
        let focusTarget = save;
        function merge(before, mine, current, label, control, set) {
            if (equal(mine, before) || equal(mine, current)) return;
            if (focusTarget === save) focusTarget = control;
            if (equal(current, before)) { set(mine); return; }
            conflicts.push({ mine, current, label, set });
        }
        const combined = structuredClone(saved);
        const mergedRows = {};
        for (const [key, label, control] of fields)
            merge(baseline[key], local[key], saved[key], label, control, value => { combined[key] = value; });
        for (const [key, id, area] of [['profiles', 'id', profileArea], ['users', 'userId', people]]) {
            const before = new Map(baseline[key].map(row => [row[id], row]));
            const current = new Map(saved[key].map(row => [row[id], row]));
            const mine = new Map(local[key].map(row => [row[id], row]));
            for (const keyId of new Set([...before.keys(), ...mine.keys()])) {
                const label = key === 'profiles' ? 'Profile: ' + (mine.get(keyId)?.name ?? current.get(keyId)?.name) :
                    'User override: ' + (visibleUsers.find(user => user.id === keyId)?.username ?? keyId);
                merge(before.get(keyId), mine.get(keyId), current.get(keyId), label, area, value => {
                    if (value) current.set(keyId, value); else current.delete(keyId);
                });
            }
            mergedRows[key] = current;
        }
        const finish = () => {
            baseline = saved; revision = latest.revision;
            applyDraft({ ...combined, profiles: [...mergedRows.profiles.values()], users: [...mergedRows.users.values()] });
            review.replaceChildren(); panel.inert = false;
            status.textContent = 'Saved settings refreshed. Review your draft before saving again.';
            if (focusTarget === people) overrides.open = true;
            if (focusTarget === profileArea) {
                const profile = profileArea.querySelector('button');
                if (profile) focusTarget = profile;
            }
            if (focusTarget === profileArea) profileArea.tabIndex = -1;
            focusTarget.focus();
        };
        if (!conflicts.length) { finish(); return; }
        heading.textContent = 'Review overlapping invitation settings';
        const decisions = conflicts.map(({ mine, current, label, set }) => {
            const choice = field(review, label, '', [['Choose a version', ''], ['Use saved value', 'saved'], ['Keep my value', 'draft']]);
            choice.required = true;
            const details = el('details'); details.append(el('summary', 'Compare values'));
            for (const [caption, value] of [['Saved', current], ['Your draft', mine]]) {
                const code = el('pre'); code.tabIndex = 0; code.setAttribute('aria-label', caption);
                const text = JSON.stringify(value, (key, item) => key === 'authorizedBy' ? undefined : item, 2) ?? 'Not set';
                if (window.SuiteAdminUI?.renderCode) window.SuiteAdminUI.renderCode(code, text, 'json');
                else code.textContent = text;
                details.append(el('p', caption), code);
            }
            review.append(details);
            return { choice, set, current, mine };
        });
        button(review, 'Apply reviewed choices', () => {
            if (!decisions.every(({ choice }) => choice.reportValidity())) return;
            for (const { choice, set, current, mine } of decisions) set(choice.value === 'saved' ? current : mine);
            finish();
        });
        decisions[0].choice.focus();
    }
    const save = button(panel, 'Save invitation settings', async () => {
        const value = draft();
        try {
            await api.write('invitation-policy', { settings: value, revision });
        } catch (error) {
            if (!alive() || error.name === 'AbortError') return;
            if (error.code !== 'revision_changed' && (error.commandRejected || error.status >= 400 && error.status < 500 && error.status !== 408)) throw error;
            await refreshPolicy();
            return;
        }
        baseline = value; revision++;
        if (alive()) status.textContent = 'Invitation settings saved.';
    });
    button(panel, 'Check queued Seerr onboarding', async () => {
        const result = await api.read('invitation-policy/seerr'); if (!alive()) return;
        status.textContent = result.items.length ? '' : 'No queued Seerr onboarding.';
        queue.replaceChildren();
        for (const h of result.items) {
            const row = el('li'), state = el('span', h.state + (h.error ? ' (' + h.error + ')' : ''));
            row.append(el('strong', h.userId), state);
            queue.append(row);
            if (h.state !== 'blocked' || h.error !== 'seerr_actor_unauthorized') continue;
            state.textContent = 'Authorization required';
            const action = button(row, 'Reauthorize unchanged onboarding', async () => {
                await api.write('invitation-policy/seerr/' + h.id + '/reauthorize', {});
                state.textContent = 'Queued';
                status.textContent = 'Onboarding reauthorized. Uncertain results are still held for review.';
                action.remove();
            });
            action.setAttribute('aria-label', 'Reauthorize unchanged onboarding for ' + h.userId);
            action.dataset.seerrReauthorize = 'true';
        }
    });
    const queue = el('ul'); queue.className = 'hubOnboardingQueue'; panel.append(queue);
    const dispose = () => { closed = true; clearTimeout(searchTimer); loading?.abort(); root.replaceChildren(); };
    api.signal?.addEventListener('abort', dispose, { once: true });
    return dispose;
}
const newId = () => crypto.randomUUID?.() ?? '10000000-1000-4000-8000-100000000000'.replace(/[018]/g,
    digit => (Number(digit) ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> Number(digit) / 4).toString(16));
