import { mountSecurityPanel } from './security-panel.mjs';

const uuid = () => crypto.randomUUID ? crypto.randomUUID() : '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, c => (Number(c) ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> Number(c) / 4).toString(16));
const make = (tag, text) => {
    const node = document.createElement(tag); if (text !== undefined) node.textContent = String(text);
    if (tag === 'button') { node.setAttribute('is', 'emby-button'); node.className = 'emby-button raised'; node.type = 'button'; if (text !== undefined) { const foreground = document.createElement('span'); foreground.className = 'emby-button-foreground'; foreground.textContent = text; node.replaceChildren(foreground); } }
    if (tag === 'input' || tag === 'textarea') { node.setAttribute('is', 'emby-input'); node.className = 'emby-input'; }
    if (tag === 'select') { node.setAttribute('is', 'emby-select'); node.className = 'emby-select'; }
    return node;
};
const pretty = value => typeof value === 'object' ? JSON.stringify(value, null, 2) : String(value ?? 'Inherit');
const title = name => name.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/^./, c => c.toUpperCase());
// Reviewed native dashboard sections/English captions, not an option catalog or authority list.
const policySections = [
    ['Profile', [['EnableRemoteAccess', 'Allow remote connections to this server'], ['EnableCollectionManagement', 'Allow this user to manage collections'], ['EnableSubtitleManagement', 'Allow this user to edit subtitles']]],
    ['Feature access', [['EnableLiveTvAccess', 'Allow Live TV access'], ['EnableLiveTvManagement', 'Allow Live TV recording management']]],
    ['Media playback', [['EnableMediaPlayback', 'Allow media playback'], ['EnableAudioPlaybackTranscoding', 'Allow audio playback that requires transcoding'], ['EnableVideoPlaybackTranscoding', 'Allow video playback that requires transcoding'], ['EnablePlaybackRemuxing', 'Allow video playback that requires conversion without re-encoding']]],
    ['Remote Control', [['EnableRemoteControlOfOtherUsers', 'Allow remote control of other users'], ['EnableSharedDeviceControl', 'Allow remote control of shared devices']]],
    ['Other', [['EnableContentDownloading', 'Allow media downloads'], ['IsHidden', 'Hide this user from login screens'], ['MaxActiveSessions', 'Maximum number of simultaneous user sessions']]],
    ['Library Access', [['EnableAllFolders', 'Enable access to all libraries'], ['EnabledFolders', 'Libraries']]],
    ['Channel Access', [['EnableAllChannels', 'Enable access to all channels']]],
    ['Device Access', [['EnableAllDevices', 'Enable access from all devices']]],
    ['Parental control', [['MaxParentalRating', 'Maximum allowed parental rating']]],
    ['Additional managed policy', [['EnableSyncTranscoding', 'Allow sync transcoding'], ['EnableMediaConversion', 'Allow media conversion'], ['EnablePublicSharing', 'Allow public sharing'], ['EnableLyricManagement', 'Allow lyric management'], ['EnableUserPreferenceAccess', 'Allow user preference access']]]
];
const policyLabel = name => policySections.flatMap(([, fields]) => fields).find(([key]) => key === name)?.[1] || title(name);
const requestError = code => ({ rating_review_required: 'Historical parental sub-rating was not saved. Choose a native rating and review a new access change or replacement invitation; old reset/rollback cannot restore the unknown value.', policy_format_unsupported: 'Saved policy format needs a compatible plugin. Preserve the original data; do not reset it.', revision_changed: 'Settings changed. Refresh and review again.', command_conflict: 'This request changed. Refresh and review again.', invalid_request: 'Check the entered values.', administrator_protected: 'This administrator account is protected.', forbidden: 'You do not have permission.', unauthorized: 'Sign in again.', step_up_required: 'Enter a fresh verification code.', step_up_unavailable: 'Verification unavailable. Check Jellyfin Security.', confirmation_required: 'Enter the confirmation text.', unavailable: 'Account service unavailable. Check plugin health.', storage_recovery_required: 'Account storage needs recovery. Check plugin health.', group_storage_recovery_required: 'Group storage needs recovery. Restore the consistent original stopped database, keys and installation identity. Do not reset assignments, snapshots or command claims.' })[code] || 'Unable to complete the request. Check permissions and plugin health.';
function field(name, value, metadata = {}) {
    const root = make('div'); root.className = 'inputContainer hubField'; const id = 'hub-' + uuid(), label = make('label', metadata.label || title(name)); label.className = 'inputLabel'; label.htmlFor = id;
    let input;
    if (metadata.values) { input = make('select'); for (const item of metadata.values) { const option = make('option', metadata.labels?.[item] || (item === null ? 'Inherit' : item)); option.value = item === null ? '' : item; input.append(option); } input.value = value ?? ''; }
    else if (metadata.toggle) {
        root.className = 'checkboxContainer hubField';
        input = document.createElement('input'); input.type = 'checkbox'; input.checked = value;
        input.setAttribute('role', 'switch'); input.id = id;
        label.className = ''; label.replaceChildren(input, make('span', name));
        root.append(label);
        return { root, input, value: () => input.checked };
    }
    else { input = make('input'); input.type = typeof value === 'boolean' ? 'checkbox' : typeof value === 'number' || name === 'MaxParentalRating' ? 'number' : metadata.secret ? 'password' : 'text'; if (input.type === 'checkbox') { input.setAttribute('is', 'emby-checkbox'); input.className = 'emby-checkbox'; input.checked = value; root.className = 'checkboxContainer hubField'; } else input.value = Array.isArray(value) ? value.join(', ') : value ?? ''; }
    input.id = id; input.autocomplete = metadata.secret ? 'new-password' : 'off'; if (metadata.min !== undefined) input.min = metadata.min; if (metadata.max !== undefined) input.max = metadata.max;
    if (metadata.help) root.dataset.help = metadata.help;
    if (input.type === 'checkbox') {
        label.className = 'emby-checkbox-label'; label.textContent = ''; const caption = make('span', metadata.label || title(name)); caption.className = 'checkboxLabel'; const outline = make('span'); outline.className = 'checkboxOutline'; outline.setAttribute('aria-hidden', 'true'); const checked = make('span'), unchecked = make('span'); checked.className = 'material-icons checkboxIcon checkboxIcon-checked check'; unchecked.className = 'material-icons checkboxIcon checkboxIcon-unchecked'; outline.append(checked, unchecked); input.setAttribute('data-embycheckbox', 'true'); label.append(input, caption, outline); root.append(label);
    } else {
        root.append(label, input); input.labelElement = label;
        if (metadata.values) { root.className = 'selectContainer hubField'; label.className = 'selectLabel'; input.classList.add('emby-select-withcolor'); const arrow = make('div'); arrow.className = 'selectArrowContainer'; arrow.setAttribute('aria-hidden', 'true'); const icon = make('span'); icon.className = 'selectArrow material-icons keyboard_arrow_down'; arrow.append(icon); root.append(arrow); }
        input.addEventListener('focus', () => label.classList.add(metadata.values ? 'selectLabelFocused' : 'inputLabelFocused')); input.addEventListener('blur', () => label.classList.remove(metadata.values ? 'selectLabelFocused' : 'inputLabelFocused'));
    }
    return { root, input, value: () => input.type === 'checkbox' ? input.checked : input.type === 'number' ? input.value === '' ? null : Number(input.value) : Array.isArray(value) ? input.value.split(',').map(v => v.trim()).filter(Boolean) : input.value === '' && metadata.values?.includes(null) ? null : input.value };
}
function table(columns, rows) {
    const wrapper = make('div'); wrapper.className = 'hubTableWrap'; const node = make('table'); node.className = 'tbl hubTable'; const head = make('tr');
    for (const label of columns) { const cell = make('th', label); cell.scope = 'col'; head.append(cell); } const thead = make('thead'); thead.append(head); node.append(thead);
    const body = make('tbody'); for (const row of rows) { const tr = make('tr'); for (const value of row) { const td = make('td'); td.append(value instanceof Node ? value : value !== null && typeof value === 'object' ? make('pre', pretty(value)) : document.createTextNode(pretty(value))); tr.append(td); } body.append(tr); } node.append(body); wrapper.append(node); return wrapper;
}
const statusBadge=(label,tone='neutral')=>window.SuiteAdminUI?.badge(label,tone)||make('span',label);
const auditLabels={
    'user.enable':'Enable account','user.disable':'Disable account','user.sessions.revoke':'Revoke sessions',
    'user.discord.unlink':'Unlink Discord','discord.linked':'Discord linked','audit.exported':'Audit exported',
    'policy.apply':'Apply access policy','policy.rollback':'Restore access policy',
    'invite.provisioning.interrupted':'Account provisioning interrupted'
};
function auditEventLabel(code) {
    const operation=code.replace(/\.(intent|denied|failed|succeeded|completed|uncertain)$/, '');
    return auditLabels[code] || auditLabels[operation] || code.replace(/[._-]+/g,' ').replace(/^./,initial=>initial.toUpperCase());
}
function auditOutcome(event){
    if(event.eventType.endsWith('.intent'))return statusBadge('Started','neutral');
    if(event.eventType.endsWith('.uncertain'))return statusBadge('Unconfirmed','warning');
    const value=event.outcome;
    if(value==='success')return statusBadge('Succeeded','success');
    if(value==='failure'||value==='denied')return statusBadge(value==='denied'?'Denied':'Failed','danger');
    return statusBadge(value?String(value):'Not recorded');
}
const auditDate=new Intl.DateTimeFormat(undefined,{dateStyle:'medium',timeStyle:'short'});
function auditTime(value){
    const date=new Date(value);
    if(!value||Number.isNaN(date.getTime()))return make('span','Unknown time');
    const time=make('time',auditDate.format(date));time.dateTime=date.toISOString();time.title=value;return time;
}
const accessValue = value => value === null ? 'No limit' : typeof value === 'boolean' ? value ? 'Allow' : 'Deny' : Array.isArray(value) ? value.join(', ') || 'None' : String(value);
function accessDiff(before, after) {
    const rows = Object.keys(after).filter(key => JSON.stringify(before[key]) !== JSON.stringify(after[key])).map(key => [policyLabel(key), accessValue(before[key]), accessValue(after[key])]);
    return rows.length ? table(['Permission', 'Current', 'Reviewed'], rows) : make('p', 'No access changes.');
}
function resultSummary(result) {
    const outcomes = result.outcomes || [], pending = outcomes.filter(item => !['applied', 'administrator_skipped'].includes(item.status)).length;
    if (result.remediationPending || result.status === 'unknown' || pending) return 'Some changes need review. Check current access before continuing.';
    if (outcomes.length) return outcomes.filter(item => item.status === 'applied').length + ' account(s) updated.';
    return 'Saved.';
}
function changeDescription(path, payload) {
    if (path.startsWith('profile/email/')) return 'Send a confirmation to ' + payload.email;
    if (path === 'profile/settings') return 'Save account options';
    const operation = path.split('/').at(-1), labels = { 'user.enable': 'Enable account', 'user.disable': 'Disable account', 'user.sessions.revoke': 'Revoke account sessions', 'user.discord.unlink': 'Unlink Discord', 'policy.apply': 'Apply reviewed access', 'policy.rollback': 'Restore saved access', 'group.save': 'Save access template', 'group.copy-user': 'Create template', 'group.delete': 'Delete unused template', assign: 'Save group assignment', apply: 'Apply reviewed group access', reset: 'Reset reviewed group access', rollback: 'Restore saved group access', 'settings.public-url': 'Change public URL', 'settings.library': 'Change library notifications' };
    const label = labels[operation] || (path.startsWith('invites') ? 'Update invitation' : path === 'invite-defaults' ? 'Change invitation permissions' : 'Confirm account settings');
    const count = payload?.payload?.userIds?.length || payload?.payload?.targets?.length;
    return label + (count ? ' for ' + count + ' account(s)' : '');
}
function confirmation(description, signal, securitySensitive = true) {
    return new Promise(resolve => {
        if (signal?.aborted) { resolve(null); return; }
        const dialog = make('dialog'); dialog.className = 'dialog accountHubDialog hubConfirmationDialog'; const form = make('form'), proof = field('Verification code', '', { secret: true });
        dialog.setAttribute('aria-label', description); form.className = 'hubDialogContent';
        const submit = make('button', 'Confirm'), cancel = make('button', 'Cancel'); submit.type = 'submit';
        const focus = document.activeElement;
        let closed = false;
        const abort = () => close(null);
        const close = value => { if (closed) return; closed = true; signal?.removeEventListener('abort', abort); proof.input.value = ''; dialog.close(); dialog.remove(); if (!signal?.aborted && focus?.isConnected) focus.focus({preventScroll:true}); resolve(value); };
        signal?.addEventListener('abort', abort, { once: true });
        cancel.onclick = () => close(null); dialog.addEventListener('cancel', event => { event.preventDefault(); close(null); });
        let outside = false;
        function backdrop(event) {
            const bounds = dialog.getBoundingClientRect();
            return event.target === dialog && (event.clientX < bounds.left || event.clientX >= bounds.right || event.clientY < bounds.top || event.clientY >= bounds.bottom);
        }
        dialog.addEventListener('pointerdown', event => { outside = event.button === 0 && backdrop(event); });
        dialog.addEventListener('pointercancel', () => { outside = false; });
        dialog.addEventListener('click', event => { if (outside && backdrop(event)) close(null); outside = false; });
        form.onsubmit = event => { event.preventDefault(); close({ confirmation: 'CONFIRM ACCOUNT HUB CHANGE', ...(securitySensitive ? { stepUp: { code: proof.value() } } : {}) }); };
        form.append(make('h2', description), ...(securitySensitive ? [proof.root] : []), submit, cancel); dialog.append(form); document.body.append(dialog); dialog.showModal(); (securitySensitive?proof.input:submit).focus();
    });
}

export function mountWorkspace(root, client, { loadModule = url => import(url) } = {}) {
    const sessionToken = client.accessToken();
    let active = new AbortController(), state, dependencies = [], selectedTab = 'People', cleanup, generation = 0, skip = 0;
    const status = root.querySelector('.hubMessage'), content = root.querySelector('.hubContent'), tabs = root.querySelector('.hubTabs');
    const names = ['People', 'Access templates', 'Invitations', 'Security', 'Audit', 'Settings'];
    if (!root.dataset?.managerId) names.push('Diagnostics');
    function sectionDestination() {
        const [path, query] = location.hash.split('?');
        if (path !== '#/configurationpage') return null;
        const values = new URLSearchParams(query);
        const id = values.get('invite');
        if (values.get('name') !== 'AccountHub') return null;
        if (/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id ?? '')) return { invitationId: id.toLowerCase() };
        if (values.get('section') === 'templates') return { tab: 'Access templates' };
        if (values.get('section') === 'settings') return { tab: 'Settings' };
        return values.get('section') === 'invitation-settings' ? { showSettings: true } : null;
    }
    let inviteScript;
    async function request(path, method = 'GET', payload, proof = false, lifetime) {
        const requireSession = () => { if (client.accessToken() !== sessionToken) { hidden(); status.textContent = 'Account changed. Reopen Accounts.'; throw new DOMException('Account changed', 'AbortError'); } };
        requireSession();
        const scope = generation, signal = lifetime || active.signal; let grant;
        if (signal.aborted) throw new DOMException('View closed', 'AbortError');
        if (proof) {
            const operational = path.startsWith('audit/') || path.startsWith('seerr/') || path.startsWith('domains/') || path.startsWith('settings/notifications') || path === 'commands/settings.library' || path === 'commands/settings.seerr';
            const operation = path.split('/').at(-1);
            const configuration = ['assign', 'settings.public-url'].includes(operation) || operation === 'group.save' && !payload?.payload?.groupRevision ||
                (!path.startsWith('commands/') && !path.startsWith('group-policy/') && !['revoke', 'expire', 'archive'].includes(operation));
            const risk = operational ? 'Operational' : path === 'policy/snapshots' ? 'Audit' : configuration ? 'Configuration' : 'Destructive';
            const verification = await request('security/verification?risk=' + risk, 'GET', undefined, false, signal);
            if (scope !== generation || signal.aborted) throw new DOMException('View changed', 'AbortError');
            if (typeof verification.required !== 'boolean') throw Error('Verification unavailable. Check Jellyfin Security.');
             const invitationDecision = /^invites\/[^/]+\/(?:approve|deny)$/.test(path);
             const reviewedAccess = path === 'commands/policy.apply' || /^group-policy\/commands\/(?:apply|reset)$/.test(path);
             const explicitAction = invitationDecision || reviewedAccess || ['group.save', 'assign-template'].includes(operation);
            grant = explicitAction && !verification.required
                ? { confirmation: 'CONFIRM ACCOUNT HUB CHANGE' }
                : await confirmation(changeDescription(path, payload), signal, verification.required);
            if (!grant) throw Object.assign(new DOMException('Cancelled before dispatch', 'AbortError'), { commandNotDispatched: true });
            payload = { ...payload, ...grant };
        }
        try {
            requireSession(); if (scope !== generation || signal.aborted) throw new DOMException('View changed', 'AbortError');
            const response = await fetch(client.getUrl('AccountHub/api/v1/' + path), { method, signal, credentials: 'omit', cache: 'no-store', headers: { Authorization: 'MediaBrowser Token="' + sessionToken + '"', 'Content-Type': 'application/json' }, body: payload === undefined ? undefined : JSON.stringify(payload) });
            const body = await response.json(); requireSession(); if (scope !== generation) throw Error('View changed');
            if ((response.status === 401 || response.status === 403) && body.twoFactorRequired === true) { content.replaceChildren(); throw Error('Complete Jellyfin Security 2FA, then return.'); }
            if (!response.ok || body.ok !== true) {
                const error = Error(window.SuiteAdminUI?.failure?.(body,response,requestError(body.error?.code)) || requestError(body.error?.code));
                error.code = body.error?.code;
                error.status = response.status;
                error.commandRejected = response.status < 500 && ['revision_changed', 'template_update_active', 'template_update_capacity', 'invalid_request', 'administrator_protected', 'rejected'].includes(body.error?.code);
                throw error;
            }
            return body.data;
        } finally { if (grant?.stepUp) grant.stepUp.code = null; if (payload?.stepUp) payload.stepUp.code = null; }
    }
    async function readLibraries(signal) {
        const scope = generation;
        if (signal.aborted) throw new DOMException('View closed', 'AbortError');
        if (client.accessToken() !== sessionToken) { hidden(); throw new DOMException('Account changed', 'AbortError'); }
        const response = await fetch(client.getUrl('Library/MediaFolders?IsHidden=false'), { signal, credentials: 'omit', cache: 'no-store', headers: { Authorization: 'MediaBrowser Token="' + sessionToken + '"' } });
        const data = await response.json().catch(() => { throw Error('Jellyfin library options are unavailable. Close and reopen the editor to retry.'); });
        if (client.accessToken() !== sessionToken) { hidden(); throw new DOMException('Account changed', 'AbortError'); }
        if (signal.aborted || scope !== generation) throw new DOMException('View closed', 'AbortError');
        if (!response.ok || !Array.isArray(data.Items) || data.Items.length > 10000 || data.Items.some(item => !item || typeof item.Id !== 'string' || !item.Id || typeof item.Name !== 'string') || new Set(data.Items.map(item => item.Id)).size !== data.Items.length) throw Error('Jellyfin library options are unavailable. Close and reopen the editor to retry.');
        return data.Items;
    }
    function makeRatingEditor(policy, signal) {
        const control = field('MaxParentalRating', '', { label: policyLabel('MaxParentalRating'), values: [] }), feedback = make('p', 'Loading parental ratings…');
        feedback.setAttribute('role', 'status'); control.root.append(feedback); control.input.setCustomValidity('Wait for native parental ratings.');
        let ready = false, choices = [];
        const scope = generation;
        Promise.resolve().then(async () => {
            if (signal.aborted || client.accessToken() !== sessionToken) throw new DOMException('View closed', 'AbortError');
            const response = await fetch(client.getUrl('Localization/ParentalRatings'), { signal, credentials: 'omit', cache: 'no-store', headers: { Authorization: 'MediaBrowser Token="' + sessionToken + '"' } });
            const ratings = await response.json();
            if (client.accessToken() !== sessionToken) { hidden(); throw new DOMException('Account changed', 'AbortError'); }
            if (signal.aborted || scope !== generation || !control.root.isConnected) return;
            const validNumber = value => value == null || Number.isInteger(value) && value >= 0 && value <= 2147483647;
            if (!response.ok || !Array.isArray(ratings) || ratings.length > 10000 || ratings.some(item => !item || typeof item.Name !== 'string' || item.RatingScore != null && (!Number.isInteger(item.RatingScore.score) || !validNumber(item.RatingScore.score) || !validNumber(item.RatingScore.subScore)))) throw Error('Native parental ratings are unavailable. Close and reopen the editor to retry.');
            choices = [{ name: 'No rating limit', MaxParentalRating: null, MaxParentalSubRating: null }];
            for (const rating of ratings) {
                if (!rating.RatingScore) continue;
                const next = { name: rating.Name, MaxParentalRating: rating.RatingScore.score, MaxParentalSubRating: rating.RatingScore.subScore ?? null }, last = choices.at(-1);
                if (last.MaxParentalRating === next.MaxParentalRating && last.MaxParentalSubRating === next.MaxParentalSubRating) last.name += '/' + next.name;
                else choices.push(next);
            }
            const known = Object.hasOwn(policy, 'MaxParentalSubRating');
            let selected = known ? choices.findIndex(item => item.MaxParentalRating === policy.MaxParentalRating && item.MaxParentalSubRating === policy.MaxParentalSubRating) : -1;
            if (known && selected < 0) { selected = choices.length; choices.push({ name: 'Current rating (not in native catalog; preserved)', MaxParentalRating: policy.MaxParentalRating, MaxParentalSubRating: policy.MaxParentalSubRating }); }
            control.input.replaceChildren();
            if (!known) { const unknown = make('option', 'Choose a rating — historical sub-rating was not saved'); unknown.value = ''; unknown.disabled = true; control.input.append(unknown); }
            choices.forEach((item, index) => { const option = make('option', item.name); option.value = String(index); control.input.append(option); });
            control.input.value = selected < 0 ? '' : String(selected); ready = true;
            feedback.textContent = known ? '' : 'The old rating is incomplete. Choose a rating before saving.';
            const validate = () => control.input.setCustomValidity(control.input.value === '' ? 'Choose a native parental rating.' : '');
            control.input.addEventListener('change', validate); validate();
        }).catch(error => { if (!signal.aborted && error.name !== 'AbortError' && control.root.isConnected) { feedback.className = 'hubError'; feedback.textContent = 'Native parental ratings are unavailable. Close and reopen the editor to retry.'; control.input.setCustomValidity('Native parental ratings are unavailable.'); } });
        return { ...control, value: () => { if (!ready || control.input.value === '' || !control.input.checkValidity()) throw Error('Choose a native parental rating after its options load.'); const selected = choices[Number(control.input.value)]; if (!selected) throw Error('Choose a native parental rating.'); return { MaxParentalRating: selected.MaxParentalRating, MaxParentalSubRating: selected.MaxParentalSubRating }; } };
    }
    let inlineError;
    const action = fn => async event => {
        const current = generation, anchor = event?.currentTarget;
        status.textContent = ''; status.classList.remove('hubError'); inlineError?.remove();
        try { await fn(); }
        catch (error) {
            if (current !== generation || error.name === 'AbortError') return;
            const area = anchor?.isConnected && anchor.closest('.hubActions, dialog, fieldset, form');
            if (!area) { status.classList.add('hubError'); status.textContent = error.message; return; }
            inlineError?.remove();
            inlineError = make('p', error.message);
            inlineError.className = 'hubInlineError hubError'; inlineError.setAttribute('role', 'alert');
            area.append(inlineError);
        }
    };
    const button = (text, fn) => { const value = make('button', text); value.onclick = action(fn);value.dataset.tone=/^(Disable|Revoke|Unlink|Delete|Remove)/.test(text)?'danger':/^(Save|Apply|Enable|Create)/.test(text)?'success':'neutral'; return value; };
    async function command(operation, payload) { const result = await request('commands/' + operation, 'POST', { revision: state.revision, commandId: uuid(), payload }, true); state = await request('workspace'); status.textContent = resultSummary(result); return result; }
    async function show(name = selectedTab, focus, showInvitationSettings = false) {
        if (client.accessToken() !== sessionToken) { hidden(); status.textContent = 'Account changed. Reload Accounts.'; return; }
        const scroll = name === selectedTab && !focus ? window.SuiteAdminUI?.preserveScroll?.(content) : null;
        cleanup?.(); cleanup = undefined; active.abort(); active = new AbortController(); generation++; selectedTab = name; content.replaceChildren(); status.classList.remove('hubError'); status.textContent = 'Loading…';
        const view = generation;
        for (const item of tabs.children) { item.setAttribute('aria-selected', String(item.textContent === name)); item.tabIndex = item.textContent === name ? 0 : -1; }
        content.setAttribute('aria-labelledby', [...tabs.children].find(item => item.textContent === name).id);
        if(name==='Diagnostics'){
            status.textContent='';
            const panel=make('section');content.append(panel);
            cleanup=window.SuiteAdminUI?.mountDiagnostics(panel,'account-hub');
            if(!cleanup)panel.append(make('p','Diagnostics could not load. Reopen Accounts to try again.'));
            return;
        }
        try {
            const needsDependencies = ['Invitations', 'Security'].includes(name);
            const [workspace, health] = await Promise.all([request('workspace'),
                needsDependencies ? request('dependencies').catch(() => null) : null]);
            if (view !== generation) return;
            state = workspace; dependencies = health?.items || []; status.textContent = '';
            if (name === 'People') await people(); else if (name === 'Access templates') await groups();
            else if (name === 'Invitations') await invitations(focus, showInvitationSettings);
            else if (name === 'Security') securitySettings();
            else if (name === 'Audit') audit(); else if (name === 'Settings') await settings();
        } catch (error) { if (view === generation && error.name !== 'AbortError') status.textContent = error.message; }
        finally { if (view === generation) scroll?.(); }
    }
    async function people() {
        const signal = active.signal, selected = new Map(), search = field('Search users', ''), toolbar = make('form');
        const bulk = make('div'), count = make('span'), list = make('div');
        list.classList.add('hubPeopleList');
        toolbar.className = 'hubToolbar hubPeopleSearch'; bulk.className = 'hubActions hubPeopleBulk'; count.setAttribute('role','status');
        search.input.type = 'search'; search.input.maxLength = 128;
        const edit = button('Edit selected access', async () => {
            if (selected.size) await editPolicy([...selected.values()][0], [...selected.keys()]);
        }), clear = button('Clear selection', () => {
            selected.clear();
            list.querySelectorAll('td input[type=checkbox]:checked').forEach(input => { input.checked = false; });
            search.input.focus();
            update();
        });
        const templatesPromise = request('group-policy/catalog', 'GET', undefined, false, signal).catch(() => null);
        const bulkTemplate = field('Template for selected users', '', { values: [''], labels: { '': 'Choose template' } });
        const apply = button('Apply template', () => assignTemplate([...selected.values()], bulkTemplate.input.value));
        let templates = [], loading = false, assigning = false, read, readKey, timer, updatePageSelection = () => {};
        const cancelSearch = () => { clearTimeout(timer); read?.abort(); };
        signal.addEventListener('abort', cancelSearch, { once: true });
        const runSearch = action(async () => { clearTimeout(timer); skip = 0; await load(); });
        toolbar.onsubmit = event => { event.preventDefault(); void runSearch(event); };
        search.input.oninput = () => {
            cancelSearch();
            loading = true; list.setAttribute('aria-busy', 'true'); update();
            timer = setTimeout(runSearch, 300);
        };
        bulkTemplate.input.onchange = update;
        function update() {
            updatePageSelection();
            count.textContent = selected.size ? selected.size + ' selected' : '';
            bulk.hidden = !selected.size;
            edit.disabled = clear.disabled = !selected.size || loading || assigning;
            bulkTemplate.input.disabled = !selected.size || loading || assigning;
            apply.disabled = bulkTemplate.input.disabled || !bulkTemplate.input.value ||
                [...selected.values()].some(user => !Number.isSafeInteger(user.assignmentRevision));
        }
        toolbar.append(search.root); bulk.append(bulkTemplate.root, apply, edit, clear, count); content.append(toolbar, bulk, list);
        async function assignTemplate(users, templateId) {
            if (assigning || loading || !users.length || users.some(user => !Number.isSafeInteger(user.assignmentRevision))) return;
            const template = templates.find(item => item.id === templateId);
            if (templateId && !template) throw Error('Choose an available template.');
            assigning = true; update();
            let dispatched = false;
            try {
                const current = await request('workspace', 'GET', undefined, false, signal);
                dispatched = true;
                const result = await request('group-policy/commands/assign-template', 'POST', {
                    revision: current.revision, commandId: uuid(),
                    payload: { groupId: template?.id ?? null, groupRevision: template?.revision ?? 0,
                        targets: users.map(user => ({ userId: user.id, revision: user.assignmentRevision })) }
                }, true, signal);
                if (result.status === 'unknown' || result.remediationPending) throw Error('Assignment needs review.');
                status.textContent = template ? `${result.updated} template assignments saved. Access updates are queued.` :
                    'Template removed. Existing access stays until you change or reset it.';
            } catch (error) {
                if (dispatched && !error.commandRejected && !error.commandNotDispatched && !signal.aborted)
                    throw Error('The assignment could not be confirmed. Review current access before making another change. ' + error.message);
                throw error;
            } finally {
                assigning = false;
                if (!signal.aborted) await load(true);
            }
        }
        async function load(force = false) {
            if (signal.aborted) return;
            const queryKey = skip + ':' + search.value().trim();
            if (!force && loading && readKey === queryKey && read && !read.signal.aborted) return;
            read?.abort(); const page = new AbortController(); read = page;
            readKey = queryKey;
            const pageSignal = page.signal;
            loading = true; list.setAttribute('aria-busy','true'); update();
            try {
            const [data, catalog] = await Promise.all([request('users?skip=' + skip + '&limit=50&search=' + encodeURIComponent(search.value().trim()), 'GET', undefined, false, pageSignal), templatesPromise]);
            if (pageSignal.aborted) return;
            templates = (catalog?.items || []).filter(item => Number.isSafeInteger(item.revision));
            if (bulkTemplate.input.options.length === 1) for (const template of templates) {
                const option = make('option', template.name); option.value = template.id; bulkTemplate.input.append(option);
            }
             const query = new URLSearchParams(data.items.map(user => ['userIds', user.id]));
             const [memberships, seerrLinks] = data.items.length ? await Promise.all(
                 ['group-policy/memberships?', 'seerr/links?'].map(path => request(path + query, 'GET', undefined, false, pageSignal).catch(() => null))
              ) : [];
              if (pageSignal.aborted) return;
             const memberById = new Map(memberships?.items?.map(item => [item.userId, item]));
             const seerrById = new Map(seerrLinks?.items?.map(link => [link.userId, link]));
             const selectAll=field('Select all users on this page',false),all=selectAll.input;all.setAttribute('aria-label','Select all users on this page');const choices=[];
            updatePageSelection=()=>{const enabled=choices.filter(c=>!c.disabled);all.disabled=!enabled.length;all.checked=!!enabled.length&&enabled.every(c=>c.checked);all.indeterminate=enabled.some(c=>c.checked)&&!all.checked;};
             const peopleTable=table(['','User', 'Role', 'Status', 'Access template', 'Linked accounts', 'Actions'], data.items.map(user => {
                 const membership = memberById.get(user.id);
                 user.assignmentRevision = membership?.revision;
                 const protectedUser = user.administrator || user.id === state.invitationOwnerId;
                 if (protectedUser) selected.delete(user.id);
                 else if (selected.has(user.id)) selected.set(user.id, user);
                  const choice=field(user.username,selected.has(user.id));choice.input.setAttribute('aria-label',user.username);choice.root.querySelector('.checkboxLabel').textContent='';choices.push(choice.input);choice.input.onchange=()=>{if(choice.input.checked){if(selected.size>=100){choice.input.checked=false;status.textContent='Select at most 100 users.';return;}selected.set(user.id,user);}else selected.delete(user.id);update();};
                  choice.input.disabled = protectedUser;
                 const actions = make('div'); actions.className = 'hubActions';
                  const edit = button('Edit access', () => editPolicy(user));
                  edit.classList.add('hubPrimaryAction'); edit.disabled = user.administrator;
                  const primary = make('div'); primary.className = 'hubPeopleActions';
                  const secondary = make('div'); secondary.className = 'hubPeopleActions';
                  primary.append(edit);
                  const more = make('details'), summary = make('summary', 'Manage');
                  more.className = 'hubManageUser';
                  summary.setAttribute('aria-label', 'Manage ' + user.username);
                  more.append(summary, secondary);
                  if (user.id !== state.invitationOwnerId) secondary.append(button('Create template', () => copyAccessTemplate(user)));
                  secondary.append(button(user.disabled ? 'Enable' : 'Disable', async () => { await command(user.disabled ? 'user.enable' : 'user.disable', { userId: user.id }); await load(); }), button('Revoke sessions', async () => { await command('user.sessions.revoke', { userId: user.id }); }));
                  if(user.discordLinked)secondary.append(button('Unlink Discord',async()=>{await command('user.discord.unlink',{userId:user.id});await load();}));
                  actions.append(primary, more);
                  if (state.securityEmail && !protectedUser && !user.disabled) {
                      const editor = make('details'), email = field('New security email', '');
                      email.input.type = 'email'; email.input.required = true; email.input.maxLength = 254;
                      const send = button('Send confirmation', async () => {
                          if (!email.input.reportValidity() || send.disabled) return;
                          send.disabled = true;
                          try {
                              await request('profile/email/' + user.id, 'POST', {email:email.value.trim()}, true);
                              email.input.value = ''; editor.open = false;
                              status.textContent = 'Confirmation sent. The address changes after verification.';
                          } finally { send.disabled = false; }
                      });
                      editor.append(make('summary','Security email'), email.root, send); actions.append(editor);
                  }
                 const links = make('div');links.className='hubLinkedAccounts';
                  const linkState = (name, linked, linkedLabel) => {
                      const state = linked == null ? 'Unavailable' : linked ? linkedLabel : 'Not linked';
                     const chip = make('span', name + ' '), glyph = make('span', linked == null ? '–' : linked ? '✓' : '×');
                     chip.className = 'hubLinkState'; chip.title = `${name}: ${state}`;
                     chip.setAttribute('aria-label', chip.title); chip.setAttribute('role', 'img');
                     glyph.dataset.linked = linked == null ? 'unknown' : String(linked);
                     glyph.setAttribute('aria-hidden', 'true'); chip.append(glyph);
                     return chip;
                 };
                  links.append(linkState('Discord', user.discordLinked === true, 'Verified link'));
                 const seerr = seerrById.get(user.id);
                  links.append(linkState('Seerr', seerr ? Boolean(seerr.seerrId) : null, 'Saved link'));
                if (seerr?.jobs?.length) links.append(statusBadge(seerr.jobs.length + ' Seerr jobs pending review','warning'));
                const details=make('details');details.append(make('summary','Account IDs'),make('p','Jellyfin: '+user.id));
                if(user.discordLinked)details.append(make('p','Discord: '+[user.discordUsername,user.discordId].filter(Boolean).join(' ')));
                 if(seerr?.seerrId)details.append(make('p','Seerr: #'+seerr.seerrId));
                links.append(details);
                 let group = membership ? membership.groupName || 'None' : 'Unavailable';
                 if (!protectedUser && Number.isSafeInteger(membership?.revision) && catalog) {
                     const labels = Object.fromEntries(templates.map(template => [template.id, template.name]));
                     labels[''] = 'No template';
                     if (membership.groupId) labels[membership.groupId] ??= membership.groupName;
                     const current = membership.groupId || '';
                      const choice = field('Access template', current, { values: ['', ...Object.keys(labels).filter(Boolean)], labels });
                      choice.input.setAttribute('aria-label', 'Access template for ' + user.username);
                     choice.root.classList.add('hubRowSelect');
                     choice.input.onchange = action(async () => {
                         const chosen = choice.input.value; choice.input.value = current;
                         if (chosen !== current) await assignTemplate([user], chosen);
                     });
                     group = choice.root;
                 }
                return [choice.root,make('strong',user.username),statusBadge(user.administrator?'Administrator':'Member',user.administrator?'success':'neutral'),statusBadge(user.disabled?'Disabled':'Active',user.disabled?'danger':'success'),group,links,actions];
             }));peopleTable.classList.add('hubPeopleTable');peopleTable.tabIndex=0;peopleTable.setAttribute('role','region');peopleTable.setAttribute('aria-label','People table');
             // Keep table roles when the same rows are laid out as cards on phones.
             for (const [tag, role] of [['table', 'table'], ['thead', 'rowgroup'], ['tbody', 'rowgroup'], ['tr', 'row'], ['th', 'columnheader'], ['td', 'cell']]) {
                 for (const node of peopleTable.querySelectorAll(tag)) node.setAttribute('role', role);
             }
            const previous=button('Previous',async()=>{if(!loading){skip=Math.max(0,skip-50);await load();}}),next=button('Next',async()=>{if(!loading&&skip+50<data.total){skip+=50;await load();}});
            previous.disabled=skip===0;next.disabled=skip+50>=data.total;
             list.replaceChildren(data.items.length ? peopleTable : make('p','No users found.'));
             if (skip > 0 || !next.disabled) list.append(previous, next);
            peopleTable.querySelector('th').append(selectAll.root);all.onchange=()=>{const checked=all.checked;for(const choice of choices.filter(c=>!c.disabled)){choice.checked=checked;choice.onchange();}update();};
             } finally { if (read === page && !pageSignal.aborted) { loading = false; list.removeAttribute('aria-busy'); update(); } }
        }
        await load();
    }
    async function copyAccessTemplate(user){
        const signal = active.signal, module = await loadModule(client.getUrl('AccountHub/assets/group-policy.mjs'));
        if (signal.aborted) return;
        const name = user.username + ' access';
        module.editAccessTemplate(undefined, {
            signal, readLibraries, policySections, makeRatingEditor, initialSource: user.id, initialName: name,
            ownerId: state.invitationOwnerId,
            read: (path, lifetime) => request(path, 'GET', undefined, false, lifetime),
            save: async (payload, lifetime) => {
                const current = await request('workspace', 'GET', undefined, false, lifetime);
                return request('group-policy/commands/group.save', 'POST', { revision: current.revision, commandId: uuid(), payload }, true, lifetime);
            }
        }, () => show('Access templates'));
    }
    async function editPolicy(user,userIds=[user.id]) {
        const dialog = make('dialog'); dialog.className = 'dialog accountHubDialog'; dialog.setAttribute('aria-label', 'Access for ' + user.username); const grid = make('div'); grid.className = 'hubGrid'; const controls = {};
        const life = new AbortController(), parentSignal = active.signal;
        const close = () => { life.abort(); parentSignal.removeEventListener('abort', close); dialog.close(); dialog.remove(); };
        dialog.addEventListener('cancel',event=>{event.preventDefault();close();});
        let outside = false;
        dialog.addEventListener('pointerdown', event => { const r = dialog.getBoundingClientRect(); outside = event.target === dialog && (event.clientX < r.left || event.clientX > r.right || event.clientY < r.top || event.clientY > r.bottom); });
        dialog.addEventListener('click', event => { if (outside && event.target === dialog) close(); outside = false; });
        parentSignal.addEventListener('abort', close, { once: true });
        const modalRequest = (path, method, payload, proof) => request(path, method, payload, proof, life.signal);
        const message = make('div'); message.setAttribute('role', 'status'); message.setAttribute('aria-live', 'polite');
        const modalAction = fn => async () => { if (life.signal.aborted) return; message.classList.remove('hubError'); try { await fn(); } catch (error) { if (!life.signal.aborted && error.name !== 'AbortError') { message.classList.add('hubError'); message.replaceChildren(make('p', error.message)); } } };
        const modalButton = (label, fn) => { const node = make('button', label); node.onclick = modalAction(fn); return node; };
        grid.className = 'hubPolicySections';
        const sections = new Map();
        for (const [label] of policySections) { const section = make('fieldset'); section.append(make('legend', label)); sections.set(label, section); }
        let draft = 0;
        let folderCatalog, folderError;
        const folderChecks = [], folderList = make('details'), folderFeedback = make('p'); folderList.append(make('summary', 'Libraries'), folderFeedback); folderFeedback.setAttribute('role', 'status');
        const folderControl = value => ({ root: folderList, input: folderList, value: () => {
            if (folderError || !folderCatalog) throw Error('Library options are unavailable. Close and reopen the editor to retry.');
            const original = new Set(value || []), known = new Set(folderCatalog.map(item => item.Id));
            // Preserve unavailable saved references rather than silently removing access intent.
            return [...original].filter(id => !known.has(id)).concat(folderChecks.filter(c => c.input.checked).map(c => c.id));
        } });
        folderList.checkValidity = () => true;
        const include={};for (const [key, label] of policySections.flatMap(([, fields]) => fields)) {
            if (!(key in user.policy)) continue;
            const value = user.policy[key];
            const cell = make('div'); cell.className = 'hubField';
            controls[key] = key === 'EnabledFolders' ? folderControl(value) : key === 'MaxParentalRating' ? makeRatingEditor(user.policy, life.signal) : field(key, value ?? '', { label, ...(key === 'MaxActiveSessions' ? { min: 0, max: 1000 } : {}) });
            if(userIds.length>1){include[key]=field('Change '+label,false);controls[key].input.disabled=true;include[key].input.onchange=()=>{controls[key].input.disabled=!include[key].input.checked;invalidate();};cell.append(include[key].root);}cell.append(controls[key].root);sections.get(policySections.find(([, fields]) => fields.some(([name]) => name === key))[0]).append(cell);
        }
        for (const [label, section] of sections) if (section.children.length > 1) { if (label === 'Additional managed policy') { const extra = make('details'); extra.append(make('summary', label), make('p', 'These managed policy fields are not shown on the current native user dashboard.'), section); grid.append(extra); } else grid.append(section); }
        for (const label of ['Channel Access', 'Device Access']) if (sections.get(label).children.length > 1) sections.get(label).append(make('p', 'Specific ' + (label === 'Channel Access' ? 'channel' : 'device') + ' selections remain managed by Jellyfin’s native user editor and are preserved by Hub.'));
        const syncLibraries = () => { const all = controls.EnableAllFolders?.input.checked && (!include.EnableAllFolders || include.EnableAllFolders.input.checked); folderList.hidden = Boolean(all); for (const choice of folderChecks) choice.input.disabled = Boolean(all) || Boolean(include.EnabledFolders && !include.EnabledFolders.input.checked); };
        controls.EnableAllFolders?.input.addEventListener('change', syncLibraries); include.EnableAllFolders?.input.addEventListener('change', syncLibraries); include.EnabledFolders?.input.addEventListener('change', syncLibraries); syncLibraries();
        const invalidate = () => { draft++; apply.disabled = true; message.replaceChildren(make('p', 'Preview the updated draft before applying.')); };
        const save = modalButton('Preview', async () => {
            const reviewedDraft = ++draft; apply.disabled = true;
            for (const [key, control] of Object.entries(controls)) if ((!include[key] || include[key].input.checked) && !control.input.checkValidity()) { control.input.reportValidity(); throw Error('Check the permission values.'); }
            const managedFields = Object.fromEntries(Object.entries(controls).filter(([key])=>!include[key]||include[key].input.checked).flatMap(([key, value]) => key === 'MaxParentalRating' ? Object.entries(value.value()) : [[key, value.value()]]));
            if(!Object.keys(managedFields).length)throw Error('Choose at least one field to change.');
            const preview = await modalRequest('policy/preview', 'POST', { userIds, managedFields });
            if (reviewedDraft !== draft || !dialog.isConnected) return;
            message.replaceChildren();
            for (const item of preview.users || []) { const section = make('section'); section.append(make('h3', userIds.length === 1 ? user.username : selectedUsername(item.userId)), accessDiff(item.before, item.after)); message.append(section); }
            if (preview.skippedAdmins?.length) message.append(make('p', preview.skippedAdmins.length + ' administrator(s) excluded.'));
            apply.disabled = false; apply.onclick = modalAction(async () => {
                if (reviewedDraft !== draft || !dialog.isConnected || apply.disabled) return;
                apply.disabled = true;
                const current = await modalRequest('workspace');
                if (reviewedDraft !== draft || !dialog.isConnected) return;
                const result = await modalRequest('commands/policy.apply', 'POST',
                    { revision: current.revision, commandId: uuid(), payload: { userIds, managedFields } }, true);
                close(); await show(); status.textContent = resultSummary(result);
            });
        }), apply = make('button', 'Apply reviewed changes'); apply.disabled = true;
        const selectedUsername = id => id === user.id ? user.username : id;
        grid.addEventListener('input', invalidate); grid.addEventListener('change', invalidate);
        const history = make('div');
        const accessHelp = make('details'); accessHelp.className = 'suiteExplanation';
        accessHelp.append(make('summary', 'About access settings'), make('p', 'Administrator status, passwords, sign-in verification and removal consent are not changed here.'), make('p', 'A session limit of 0 means unlimited. Choose one maximum parental rating.'));
        dialog.append(make('h2', userIds.length>1?'Access for '+userIds.length+' users':'Access for ' + user.username), accessHelp, grid, message, save, apply,
            modalButton('Review rollback history', async () => {
                const data = await modalRequest('policy/snapshots', 'POST', { userId: user.id }, state.stepUpLevelMirror === 'Everything');
                if (life.signal.aborted) return;
                history.replaceChildren(make('h3', 'Rollback history for ' + user.username), table(['Time', 'Saved changes', 'Action'], data.items.map(snapshot => [snapshot.occurredAt, accessDiff(snapshot.metadata.before, snapshot.metadata.after), modalButton('Rollback managed fields', async () => { const current = await modalRequest('workspace'); const result = await modalRequest('commands/policy.rollback', 'POST', { revision: current.revision, commandId: uuid(), payload: { userIds: [user.id], snapshotId: snapshot.snapshotId } }, true); close(); await show(); status.textContent = resultSummary(result); })])));
            }), history);
        if (userIds.length === 1) {
            const section = make('details'), panel = make('section'); section.append(make('summary', 'Seerr account, permissions and quotas'), panel); dialog.append(section);
            let mounted = false;
            section.addEventListener('toggle', modalAction(async () => {
                if (!section.open || mounted) return; mounted = true; panel.textContent = 'Loading Seerr settings…';
                try {
                    const module = await loadModule(client.getUrl('AccountHub/assets/seerr-panel.mjs'));
                    if (life.signal.aborted) return;
                    await module.mountSeerrPanel(panel, { request: modalRequest, make, field, table, button: modalButton, signal: life.signal, initialUser: user, perUser: true });
                } catch (error) { if (!life.signal.aborted) { mounted = false; panel.textContent = 'Seerr settings unavailable. Close and reopen this section to retry. ' + error.message; } }
            }));
        } else dialog.append(make('p', 'Seerr identity and provisioning are per person. Open one person’s Edit access to manage their Seerr account.'));
        dialog.append(modalButton('Cancel', close)); document.body.append(dialog); dialog.showModal();
        if (controls.EnabledFolders) {
            folderFeedback.textContent = 'Loading libraries…';
            try {
                folderCatalog = await readLibraries(life.signal); folderFeedback.textContent = '';
                for (const item of folderCatalog) {
                    const choice = field('Library', (user.policy.EnabledFolders || []).includes(item.Id), { label: item.Name });
                    choice.id = item.Id; folderChecks.push(choice); folderList.append(choice.root);
                    if (include.EnabledFolders) choice.input.disabled = !include.EnabledFolders.input.checked;
                }
                syncLibraries();
                const missing = (user.policy.EnabledFolders || []).filter(id => !folderCatalog.some(item => item.Id === id));
                if (missing.length) folderFeedback.textContent = missing.length + ' saved library reference(s) are unavailable and will be preserved.';
            } catch (error) {
                if (life.signal.aborted || error.name === 'AbortError') return;
                folderError = error; folderFeedback.className = 'hubError'; folderFeedback.textContent = error.message;
            }
        }
        const handle=dialog.querySelector('h2');handle.dataset.dragHandle='true';let drag;
        handle.addEventListener('pointerdown',event=>{if(event.button!==0)return;const box=dialog.getBoundingClientRect();drag={x:event.clientX,y:event.clientY,left:box.left,top:box.top};handle.setPointerCapture?.(event.pointerId);});
        handle.addEventListener('pointermove',event=>{if(!drag)return;dialog.style.margin='0';dialog.style.right='auto';dialog.style.bottom='auto';dialog.style.left=Math.max(0,Math.min(innerWidth-dialog.offsetWidth,drag.left+event.clientX-drag.x))+'px';dialog.style.top=Math.max(0,Math.min(innerHeight-dialog.offsetHeight,drag.top+event.clientY-drag.y))+'px';});
        for(const event of ['pointerup','pointercancel','lostpointercapture'])handle.addEventListener(event,()=>{drag=null;});
    }
    async function groups() {
        const view = generation, module = await loadModule(client.getUrl('AccountHub/assets/group-policy.mjs'));
        if (view !== generation || active.signal.aborted) return;
        cleanup = module.mountGroupPolicy(content, { request, signal: active.signal, readLibraries, policySections, makeRatingEditor, ownerId: state.invitationOwnerId });
    }
    async function invitations(focus, showSettings) {
        const signal = active.signal, discordInstalled = dependencies.some(item => item.id === 'discord' && item.available);
        const read = (path, lifetime = signal) => request(path, 'GET', undefined, false, lifetime);
        const write = async (path, payload, risk, lifetime = signal) => {
            if (signal.aborted || lifetime.aborted) throw new DOMException('View closed', 'AbortError');
            const revision = payload.revision ?? (await read('workspace', lifetime)).revision;
            if (signal.aborted || lifetime.aborted) throw new DOMException('View closed', 'AbortError');
            return request(path, 'POST', { ...payload, commandId: uuid(), revision }, true, lifetime);
        };
        const [policy, templates] = await Promise.all([read('invitation-policy'), read('group-policy/catalog').catch(() => null)]);
        if (signal.aborted) return;
        if (!window.AccountHubInvites) {
            inviteScript ||= new Promise((resolve, reject) => {
                const script = make('script'); script.src = client.getUrl('AccountHub/invite-assets/invite-admin.js');
                script.onload = resolve;
                script.onerror = () => { script.remove(); reject(Error('Invitation controls could not load. Reopen this tab to try again.')); };
                document.head.append(script);
            }).catch(error => { inviteScript = undefined; throw error; });
            await inviteScript;
        }
        if (signal.aborted) return;
        const config = { signal, policy, sessionToken: () => client.accessToken() === sessionToken ? sessionToken : null,
            discordAvailable: discordInstalled && state.discord?.ok === true && state.discord?.data?.connected === true, read, write };
        const container = make('section'), settings = make('details'), policyRoot = make('section');
        settings.append(make('summary', 'Invitation settings'), policyRoot);
        content.append(container, settings);
        const panel = await window.AccountHubInvites.mount(container, { ...config, focus, templates: templates?.items });
        if (signal.aborted) { panel.dispose(); return; }
        let disposePolicy, disposeLegacy, loadingSettings = false;
        cleanup = () => { disposeLegacy?.(); disposePolicy?.(); panel.dispose(); };
        async function openSettings() {
            if (signal.aborted || loadingSettings || disposePolicy) return;
            loadingSettings = true;
            policyRoot.replaceChildren(make('p', 'Loading invitation settings…'));
            try {
                const [module, templateEditor, settingsPolicy] = await Promise.all([loadModule(client.getUrl('AccountHub/invite-assets/invite-policy.mjs')),
                    loadModule(client.getUrl('AccountHub/assets/group-policy.mjs')), read('invitation-policy')]);
                if (signal.aborted) return;
                const editTemplate = (group, lifetime, saved) => templateEditor.editAccessTemplate(group, {
                    signal: lifetime, readLibraries, policySections, makeRatingEditor, ownerId: policy.ownerId,
                    seerrPermissionCatalog: policy.seerrPermissionCatalog, read,
                    save: (payload, templateSignal) => write('group-policy/commands/group.save', { payload }, undefined, templateSignal)
                }, saved);
                policyRoot.replaceChildren();
                const profileRoot = make('section'); policyRoot.append(profileRoot);
                const dispose = await module.mountInvitationPolicy(profileRoot, { signal, policy: settingsPolicy, discordInstalled, read, write,
                    settingsDialog: templateEditor.settingsDialog, editTemplate, reload: () => show('Invitations', null, true) });
                if (signal.aborted) { dispose(); return; }
                disposePolicy = dispose;
                if (!settingsPolicy.configured) {
                    const legacy = make('section'); policyRoot.append(legacy);
                    const legacyPanel = await window.AccountHubInvites.mount(legacy, { ...config, view: 'defaults' });
                    if (signal.aborted) legacyPanel.dispose();
                    else disposeLegacy = legacyPanel.dispose;
                }
            } catch (error) {
                if (signal.aborted) return;
                disposePolicy?.(); disposePolicy = undefined;
                policyRoot.replaceChildren(make('p', 'Invitation settings could not load.'), button('Retry', openSettings));
            } finally { loadingSettings = false; }
        }
        settings.addEventListener('toggle', () => { if (settings.open) void openSettings(); }, { signal });
        if (showSettings) { settings.open = true; void openSettings(); }
    }
    function audit() {
        const filter=field('Event code (optional)',''),rows=make('div'),toolbar=make('div'),integrity=make('p');let auditSkip=0,querying=false;
        toolbar.className='hubToolbar';integrity.setAttribute('role','status');
        const search=button('Search audit',async()=>load(0)),previous=button('Previous',async()=>load(Math.max(0,auditSkip-50))),next=button('Next',async()=>load(auditSkip+50));
        previous.disabled=next.disabled=true;
        toolbar.append(filter.root,search,button('Verify chain',async()=>{
            const data=await request('audit/verify','POST',{},true);
            integrity.replaceChildren(statusBadge(data.valid?'Audit chain verified':'Audit chain needs review',data.valid?'success':'danger'));
            if(!data.valid&&data.firstMismatch!=null)integrity.append(document.createTextNode(' · First mismatch: #'+data.firstMismatch));
        }));
        previous.hidden = next.hidden = true;
        content.append(toolbar,integrity,rows,previous,next);
        async function load(offset=0){
            if(querying)return;
            querying=true;
            try{
                const data=await request('audit/query','POST',{skip:offset,limit:50,eventType:filter.value().trim()||null});
                auditSkip=offset;previous.disabled=offset===0;next.disabled=data.items.length<50;
                previous.hidden = next.hidden = previous.disabled && next.disabled;
                if(!data.items.length){rows.replaceChildren(make('p','No matching audit events.'));return;}
                const list=table(['When','Event','Outcome','Details'],data.items.map(row=>{
                    const event=row.event,details=make('details');details.append(make('summary','#'+row.sequence),make('p','Event code: '+event.eventType));
                    if(event.actorUserId)details.append(make('p','Actor: '+event.actorUserId));
                    if(event.subjectId)details.append(make('p','Subject: '+event.subjectId));
                    return [auditTime(event.occurredAt),make('strong',auditEventLabel(event.eventType)),auditOutcome(event),details];
                }));
                list.classList.add('hubAuditTable');list.tabIndex=0;list.setAttribute('role','region');list.setAttribute('aria-label','Audit events');rows.replaceChildren(list);
            }finally{querying=false;}
        }
        const exportView = generation, exportSignal = active.signal, exports = []; let exporting = false;
        const exportCurrent = () => exportView === generation && !exportSignal.aborted;
        const refreshExports = () => { for (const item of exports) { item.save.disabled = exporting || item.complete; item.reset.disabled = exporting; } };
        for (const format of ['csv', 'json']) {
            const item = { before: null, page: 0, complete: false }, note = make('p'); note.setAttribute('role', 'status');
            item.save = button('Export ' + format.toUpperCase(), async () => {
                if (exporting || item.complete || !exportCurrent()) return;
                exporting = true; refreshExports();
                try {
                    const data = await request('audit/export', 'POST', { format, ...(item.before === null ? {} : { before: item.before }) });
                    if (!exportCurrent()) return;
                    if (data.hasMore === true && (!Number.isSafeInteger(data.nextBefore) || data.nextBefore <= 0 || item.before !== null && data.nextBefore >= item.before)) throw Error('Export continuation is unavailable. Start a new export.');
                    const blob = new Blob([data.content], { type: format === 'csv' ? 'text/csv' : 'application/json' }), href = URL.createObjectURL(blob), link = make('a');
                    try { link.href = href; link.download = 'account-hub-audit-page-' + (item.page + 1) + '.' + format; link.click(); }
                    finally { URL.revokeObjectURL(href); }
                    item.page++; item.before = data.nextBefore ?? null; item.complete = data.hasMore !== true;
                    item.save.querySelector('.emby-button-foreground').textContent = 'Export next ' + format.toUpperCase() + ' page';
                    note.textContent = format.toUpperCase() + ' page ' + item.page + ' downloaded (' + data.rowCount + ' rows). ' + (item.complete ? 'No older retained rows remain in this export.' : 'Partial export: more retained rows remain. Download the next page.');
                } finally { exporting = false; if (exportCurrent()) refreshExports(); }
            });
            item.reset = button('Start new ' + format.toUpperCase() + ' export', () => {
                if (exporting || !exportCurrent()) return;
                item.before = null; item.page = 0; item.complete = false; note.textContent = 'New export starts with the latest retained rows. Retention may remove older rows between pages.';
                item.save.querySelector('.emby-button-foreground').textContent = 'Export ' + format.toUpperCase(); refreshExports();
            });
            exports.push(item); content.append(item.save, item.reset, note);
        }
        const history = make('details');
        const auditDays = field('Keep audit history (days)', state.auditRetentionDays, { min: 15, max: 90, help: 'Choose 15–90 days. The oldest entries expire sooner if the audit trail reaches its 16 MiB budget.' });
        history.append(make('summary', 'Retention settings'), auditDays.root, button('Save audit retention', async () => { await request('settings/retention', 'POST', { commandId: uuid(), revision: state.revision, auditRetentionDays: auditDays.value(), notificationRetentionDays: state.notificationRetentionDays }, true); await show(); status.textContent = 'Saved.'; }));
        content.append(history);
        load().catch(error => { if (exportCurrent() && error.name !== 'AbortError') status.textContent = error.message; });
    }
    function securitySettings() {
        const provider = dependencies.find(item => item.id === 'security');
        const panel = make('section'); content.append(panel);
        if (provider?.available) cleanup = mountSecurityPanel(panel, client, { safeActions: true });
        else {
            const message = make('p', provider?.fix || 'Check Jellyfin Security in Dashboard → Plugins.');
            panel.append(make('h2', 'Jellyfin Security'), statusBadge('Unavailable', 'warning'), message);
        }
        const security = make('section'); security.className = 'suiteCard'; security.append(make('h2', 'Account security')); content.append(security);
        const mirror = field('Extra verification level', state.stepUpLevelMirror, { values: ['Off', 'Destructive', 'AllConfigChanges', 'Everything'], labels: { Off: 'Confirmation only', Destructive: 'Destructive changes', AllConfigChanges: 'Configuration and destructive changes', Everything: 'All security-sensitive changes' } }), mode = field('Security alerts', state.securityAlertMode, { values: ['native', 'hub', 'both'], labels: { native: 'Jellyfin Security', hub: 'Account notifications', both: 'Both' } }), passwords = field('Local password login', state.passwordLoginPolicy, { values: ['auto', 'local_disabled', 'allow_local'], labels: { auto: 'Follow Jellyfin sign-in policy', local_disabled: 'Disable local passwords', allow_local: 'Allow if Jellyfin allows' }, help: 'Applies to invitations and recovery. Jellyfin sign-in rules still apply.' });
        mirror.root.dataset.help = 'Match Jellyfin Security manually. Lowering this level requires approval under the current level.';
        mode.input.dataset.choices = '';
        security.append(mirror.root, mode.root, passwords.root, button('Save Security integration settings', async () => {
            const levels = ['Off', 'Destructive', 'AllConfigChanges', 'Everything'];
            const risk = levels.indexOf(mirror.value()) < levels.indexOf(state.stepUpLevelMirror) ? 'Destructive' : 'Configuration';
            const verification = await request('security/verification?risk=' + risk);
            if (typeof verification.required !== 'boolean') throw Error('Verification unavailable. Check Jellyfin Security.');
            const grant = await confirmation('Change Security integration settings', active.signal, verification.required); if (!grant) return; grant.confirmation = 'CHANGE SECURITY SETTINGS';
            try { await request('security/settings', 'PUT', { commandId: uuid(), revision: state.revision, settings: { stepUpLevelMirror: mirror.value(), alertMode: mode.value(), passwordLoginPolicy: passwords.value() }, ...grant }); await show(); status.textContent = 'Saved.'; } finally { if (grant.stepUp) grant.stepUp.code = null; }
        }));
        const webhook = make('details'); webhook.append(make('summary', 'Security webhook'), make('p', state.securityWebhookConfigured ? 'Signing secret configured.' : 'No signing secret configured.')); security.append(webhook);
        const secret = field('Replace webhook secret', '', { secret: true, help: 'Use at least 32 characters. Back up the database and its keys together.' }); webhook.append(secret.root, button('Store signing secret', async () => {
            try { await request('settings/secrets/security.webhookSecret', 'POST', { commandId: uuid(), revision: state.revision, secret: secret.value() }, true); await show(); } finally { secret.input.value = ''; }
        }));
        active.signal.addEventListener('abort', () => { secret.input.value = ''; }, { once: true });
    }
    async function settings() {
        const general = make('section'); general.className = 'suiteCard'; content.append(general);
        const publicUrl = field('Public Jellyfin URL', state.publicBaseUrl || '', { help: 'HTTPS address for invitations, Discord linking and recovery. Include any path after the hostname.' });
        general.classList.add('hubUrlSettings');
        general.append(make('h2','Public address'), publicUrl.root, button('Save public URL', async () => { await command('settings.public-url', { publicBaseUrl: publicUrl.value() }); }));
        const view = generation, signal = active.signal, seerrRoot = make('section'); seerrRoot.className = 'suiteCard'; general.after(seerrRoot);
        const profile = make('section'); profile.className = 'suiteCard'; general.after(profile);
        const config = await request('profile/settings');
        if (view !== generation || signal.aborted) return;
        const rename = field('Allow members to change their sign-in name', config.rename, {toggle:true});
        const enabled = field('Enable security email', config.enabled, {toggle:true});
        const signedOut = field('Allow email confirmation while signed out', config.signedOut, {toggle:true});
        const recovery = field('Allow members to reset passwords by email while signed out', config.emailRecovery === true, {toggle:true});
        const server = field('SMTP server', config.host), sender = field('From address', config.sender);
        const port = field('Connection', config.port, {values:['465','587'], labels:{465:'TLS · 465',587:'STARTTLS · 587'}});
        port.input.dataset.choices = '';
        const login = field('SMTP username', config.login), password = field('SMTP password', '', {secret:true});
        sender.input.type = 'email';
        if (config.enabled) password.input.placeholder = 'Leave blank to keep';
        signal.addEventListener('abort', () => { password.input.value = ''; }, {once:true});
        const grid = make('div'); grid.className = 'hubGrid';
        grid.append(server.root, port.root);
        const credentials = make('div');
        credentials.style.display = 'grid';
        credentials.append(login.root, password.root, sender.root);
        const smtp = make('div'), note = make('p'); note.setAttribute('role','status');
        smtp.append(make('p', 'Save a public HTTPS URL first. Both connections require TLS and SMTP authentication (PLAIN or LOGIN).'),
            grid, credentials, signedOut.root, recovery.root,
            make('small', 'Anyone with a new reset link sent to the verified mailbox can use it once within five minutes. Administrators and Discord links still require a verified session. Sign-in still requires any configured second factor.'));
        const save = button('Save account options', async () => {
            if (save.disabled) return;
            if (enabled.value()) {
                for (const item of [server, sender, login, password]) {
                    item.input.required = item !== password || !config.enabled || config.host !== server.value() || config.port !== Number(port.value()) || config.login !== login.value();
                    if (!item.input.reportValidity()) return;
                }
            }
            save.disabled = true;
            note.textContent = enabled.value() ? 'Checking SMTP…' : '';
            const payload = {revision:config.revision, rename:rename.value(), enabled:enabled.value(), signedOut:signedOut.value(), emailRecovery:recovery.value(),
                host:server.value().trim(), port:Number(port.value()), sender:sender.value().trim(), login:login.value().trim(), password:password.value()};
            password.input.value = '';
            try {
                await request('profile/settings', 'POST', payload, true);
                await show('Settings');
                status.textContent = 'Account options saved.';
            } catch (error) {
                note.textContent = error.name === 'AbortError' ? '' : error.code === 'public_url_required' ? 'Save a public HTTPS URL first.' :
                    [400,503].includes(error.status) ? 'Check the server, sender and credentials. TLS and AUTH PLAIN are required.' : error.message;
            } finally { payload.password = ''; save.disabled = false; }
        });
        function updateEmail() {
            smtp.hidden = !enabled.value();
            if (smtp.hidden) password.input.value = '';
            note.textContent = !enabled.value() && config.enabled ? 'Saving will remove the SMTP password.' :
                enabled.value() && !config.ready ? 'Save to check the connection and enable email.' : '';
        }
        enabled.input.addEventListener('change', updateEmail); updateEmail();
        const options = make('div'); options.className = 'hubCompactFields';
        options.append(rename.root, enabled.root);
        profile.append(make('h2','My account'), options, smtp, note, save);
        const module = await loadModule(client.getUrl('AccountHub/assets/seerr-panel.mjs'));
        if (view !== generation || signal.aborted) return;
        const scopedRequest = async (...args) => {
            if (view !== generation || signal.aborted) throw new DOMException('View closed', 'AbortError');
            const result = await request(...args);
            if (view !== generation || signal.aborted) throw new DOMException('View closed', 'AbortError');
            return result;
        };
        const dispose = await module.mountSeerrSettings(seerrRoot, { request: scopedRequest, make, field, table, button, signal });
        if (view !== generation || signal.aborted) dispose(); else cleanup = dispose;
    }
    tabs.setAttribute('role', 'tablist'); tabs.setAttribute('aria-label', 'Account sections');
    content.id = 'hub-panel-' + uuid(); content.setAttribute('role', 'tabpanel'); content.tabIndex = 0;
    for (const name of names) { const tab = button(name, async () => { skip = 0; await show(name); }); tab.className = 'emby-button button-flat'; tab.id = 'hub-tab-' + uuid(); tab.setAttribute('role', 'tab'); tab.setAttribute('aria-controls', content.id); tabs.append(tab); }
    tabs.addEventListener('keydown', event => { if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return; event.preventDefault(); const visible = [...tabs.children].filter(tab => !tab.hidden && !tab.disabled), index = visible.findIndex(tab => tab.textContent === selectedTab), next = event.key === 'Home' ? visible[0] : event.key === 'End' ? visible.at(-1) : visible[(index + (event.key === 'ArrowRight' ? 1 : visible.length - 1)) % visible.length]; if (next) { show(next.textContent); next.focus(); } });
    let visible = true, mounted = false, routedHash;
    const hidden = () => { visible = false; mounted = false; active.abort(); generation++; cleanup?.(); cleanup = undefined; content.replaceChildren(); status.textContent = ''; };
    const route = (refresh = false, reopen = false) => {
        const destination = sectionDestination(), hash = location.hash;
        if (destination && (routedHash !== hash || reopen)) {
            routedHash = hash; mounted = true; void show(destination.tab || 'Invitations', destination.invitationId, destination.showSettings);
        } else if (!destination) {
            routedHash = null;
            if (refresh && !mounted) { mounted = true; void show(); }
        }
    };
    const onHash = () => { if (visible && root.isConnected) route(); };
    const onReopen = () => { if (visible && root.isConnected) route(false, true); };
    window.addEventListener('hashchange', onHash);
    window.addEventListener('suite-notification-reopen', onReopen);
    root.addEventListener('viewshow', () => { visible = true; route(true); });
    root.addEventListener('viewhide', () => { routedHash = null; hidden(); });
    root.addEventListener('suite-session-changed', () => {
        hidden(); state = undefined; dependencies = []; tabs.hidden = true;
        status.textContent = 'Account changed. Reload Accounts.';
    });
    root.addEventListener('viewdestroy', () => {
        window.removeEventListener('hashchange', onHash); window.removeEventListener('suite-notification-reopen', onReopen); hidden();
    });
    route(true);
    return hidden;
}
