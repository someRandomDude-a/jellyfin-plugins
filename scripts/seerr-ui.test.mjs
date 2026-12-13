import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const source = name => readFile(new URL('../plugins/account-hub/src/AccountHub/Web/' + name, import.meta.url), 'utf8');
const turn = async () => { for (let i = 0; i < 6; i++) await new Promise(resolve => setImmediate(resolve)); };
const deferred = () => { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; };
const catalog = [{ name: 'Request', value: 32, description: 'Request media' }, { name: 'Manage users', value: 8, description: 'Bypasses quotas' }];
const connection = { effectiveConfigured: true, effectiveSource: 'override', baseUrl: 'https://seerr.test', keyConfigured: true, permissionCatalog: catalog, warnings: [] };
const users = { items: [{ id: 'alice', username: 'Alice', policy: {}, discordLinked: true, discordId: '123456789', discordUsername: 'alice-discord' }, { id: 'admin', username: 'Admin', administrator: true, policy: {} }], total: 2 };
const policy = { permissions: 32, movieQuota: { limit: null, days: null }, tvQuota: { limit: 0, days: 7 } };
const detail = { linked: true, link: { seerrId: 42, desired: policy }, actual: policy, drift: false };
async function env(t) {
    const dom = new JSDOM('<main><p class="hubMessage"></p><nav class="hubTabs"></nav><section class="hubContent"></section></main>', { runScripts: 'outside-only', url: 'https://native.test/suite/web/' });
    t.after(() => dom.window.close()); const w = dom.window;
    w.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    w.HTMLDialogElement.prototype.close = function () { this.open = false; };
    w.eval((await source('seerr-panel.mjs')).replaceAll('export async function ', 'async function ') + '\nwindow.seerrModule={mountSeerrPanel,mountSeerrSettings};');
    return w;
}
const find = (w, text) => [...w.document.querySelectorAll('button')].find(n => n.textContent === text);
const input = (w, text) => { const label = [...w.document.querySelectorAll('label')].find(n => n.textContent === text); assert(label, text); return w.document.getElementById(label.htmlFor); };
const click = async (w, text) => { assert(find(w, text), text); find(w, text).click(); await turn(); };
const openSeerr = async w => {
    await click(w, 'Edit access');
    const section = [...w.document.querySelectorAll('dialog details')].find(n => n.querySelector('summary')?.textContent === 'Seerr account, permissions and quotas');
    assert(section); section.open = true; section.dispatchEvent(new w.Event('toggle')); await turn();
};
async function workspace(t, respond = () => undefined) {
    const w = await env(t), calls = []; let token = 'session-a';
    w.fetch = async (url, options) => {
        if (url.endsWith('/Localization/ParentalRatings')) return { ok: true, status: 200, json: async () => ([{ Name: 'R', RatingScore: { score: 17, subScore: 1 } }, { Name: 'TV-MA', RatingScore: { score: 17, subScore: 2 } }, { Name: 'Local rating', RatingScore: { score: 1500, subScore: 3 } }]) };
        if (url.endsWith('/Library/MediaFolders?IsHidden=false')) return { ok: true, status: 200, json: async () => ({ Items: [{ Id: 'library-a', Name: 'Movies' }, { Id: 'library-b', Name: '<Series>' }] }) };
        const path = url.split('/api/v1/')[1], body = options.body ? JSON.parse(options.body) : undefined; calls.push({ path, body, authorization: options.headers.Authorization });
        const override = await respond(path, body);
        const data = override ?? (path === 'workspace' ? { revision: 1, auditRetentionDays: 30, notificationRetentionDays: 30, stepUpLevelMirror: 'Off', securityAlertMode: 'native', passwordLoginPolicy: 'auto' }
            : path.startsWith('security/verification?') ? { required: false }
            : path === 'dependencies' ? { items: [] } : path.startsWith('users?') ? users
            : path.startsWith('seerr/links?') ? { items: [{ userId: 'alice', seerrId: 42, jobs: [] }] }
            : path === 'seerr/connection' ? connection : path === 'users/alice/seerr' ? detail : { items: [], total: 0 });
        return { ok: true, status: 200, json: async () => ({ ok: true, data }) };
    };
    w.eval((await source('workspace.js')).replace(/^import[^\r\n]*\r?\n/, 'const mountSecurityPanel=()=>()=>{};\n').replace('export function mountWorkspace', 'window.mountWorkspace=function'));
    w.mountWorkspace(w.document.querySelector('main'), { getUrl: path => 'https://native.test/suite/' + path, accessToken: () => token }, { loadModule: async () => w.seerrModule });
    await turn(); return { w, calls, switchAccount: () => { token = 'session-b'; } };
}
test('People keeps verified identity management inside the selected person’s Edit access modal', async t => {
    const { w, calls } = await workspace(t);
    assert.match(w.document.body.textContent, /Seerr: #42/); assert.match(w.document.body.textContent, /alice-discord 123456789/);
    assert.equal(find(w, 'Manage Seerr'), undefined); assert.equal(find(w, 'Seerr'), undefined);
    const buttons = [...w.document.querySelectorAll('button')].filter(n => n.textContent === 'Edit access'); assert.equal(buttons.length, 2); assert.equal(buttons[1].disabled, true);
    await openSeerr(w); assert.match(w.document.querySelector('dialog').textContent, /Seerr account #42/);
    assert(calls.some(c => c.path === 'seerr/jobs?skip=0&limit=50&userId=alice'));
    assert.equal(w.document.querySelector('[role=tab][aria-selected=true]').textContent, 'People');
    assert.equal(input(w, 'Request').checked, true); assert.equal(input(w, 'Manage users').checked, false);
    assert(!calls.some(call => call.body), 'Opening management must be read-only');
});
test('permission and quota edits queue one bounded native-ID payload and never imply upstream completion', async t => {
    const wait = deferred();
    const { w, calls } = await workspace(t, path => path === 'seerr/commands/desired' ? wait.promise : undefined);
    await openSeerr(w); input(w, 'Manage users').checked = true;
    input(w, 'Movie quota limit (0 unlimited; blank inherits)').value = '3'; input(w, 'Movie quota days (blank inherits)').value = '7';
    await click(w, 'Queue desired state / reconcile'); const dialog = w.document.querySelector('dialog form')?.closest('dialog'); assert(dialog);
    dialog.querySelector('form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    await click(w, 'Queue desired state / reconcile');
    const saved = calls.filter(c => c.path === 'seerr/commands/desired'); assert.equal(saved.length, 1);
    assert.deepEqual(saved[0].body.payload, { userId: 'alice', desired: { permissions: 40, movieQuota: { limit: 3, days: 7 }, tvQuota: { limit: 0, days: 7 } } });
    assert.equal(saved[0].body.stepUp, undefined, 'Operational Seerr action does not collect a native factor');
    wait.resolve({ state: 'pending' }); await turn(); assert.match(w.document.body.textContent, /accepted, not completed/);
});
test('partial quotas and Manage-users quota bypass are blocked before any command is sent', async t => {
    const { w, calls } = await workspace(t, path => path === 'users/alice/seerr' ? { ...detail, actual: { ...policy, permissions: 40 } } : undefined);
    await openSeerr(w); input(w, 'Movie quota limit (0 unlimited; blank inherits)').value = '3';
    await click(w, 'Queue desired state / reconcile'); assert.match(w.document.body.textContent, /both a quota limit and days/);
    input(w, 'Movie quota days (blank inherits)').value = '7';
    await click(w, 'Queue desired state / reconcile'); assert.match(w.document.body.textContent, /Remove Manage users first/);
    assert(!calls.some(c => c.path.startsWith('seerr/commands/')));
});
test('a stale person editor or switched native session cannot submit Seerr changes', async t => {
    const { w, calls, switchAccount } = await workspace(t); await openSeerr(w);
    const stale = find(w, 'Queue desired state / reconcile'); switchAccount(); stale.click(); await turn();
    assert(!calls.some(c => c.path.startsWith('seerr/commands/'))); assert.equal(w.document.querySelectorAll('dialog').length, 0);
    assert.match(w.document.body.textContent, /Account changed/);
});
test('closing Edit access aborts its pending Seerr confirmation and retained controls cannot write', async t => {
    const { w, calls } = await workspace(t); await openSeerr(w);
    const retained = find(w, 'Queue desired state / reconcile'); await click(w, 'Queue desired state / reconcile');
    const proof = w.document.querySelector('dialog form'); assert(proof);
    const outer = w.document.querySelector('dialog'); outer.dispatchEvent(new w.Event('cancel', { cancelable: true })); await turn();
    assert.equal(w.document.querySelectorAll('dialog').length, 0);
    proof.dispatchEvent(new w.Event('submit', { cancelable: true })); retained.click(); await turn();
    assert(!calls.some(c => c.path.startsWith('seerr/commands/')));
    assert.equal(w.document.querySelector('[role=tab][aria-selected=true]').textContent, 'People');
});
test('Edit access exposes common and additional native fields in one reviewed typed payload', async t => {
    const native = { EnableMediaPlayback: true, EnableRemoteAccess: true, EnableLiveTvAccess: false, EnableSubtitleManagement: false, MaxActiveSessions: 0, EnabledFolders: [], MaxParentalRating: null, MaxParentalSubRating: null };
    const { w, calls } = await workspace(t, (path, body) => path.startsWith('users?') ? { ...users, items: [{ ...users.items[0], policy: native }] }
        : path === 'policy/preview' ? { users: [{ userId: 'alice', before: native, after: body.managedFields }] } : undefined);
    await click(w, 'Edit access');
    input(w, 'Allow Live TV access').click(); input(w, 'Allow this user to edit subtitles').click();
    await click(w, 'Preview'); assert.equal(calls.find(c => c.path === 'policy/preview').body.managedFields.EnableLiveTvAccess, true);
    await click(w, 'Apply reviewed changes');
    assert.equal(w.document.querySelector('.hubConfirmationDialog'), null);
    const saved = calls.find(c => c.path === 'commands/policy.apply'); assert(saved);
    assert.equal(saved.body.confirmation, 'CONFIRM ACCOUNT HUB CHANGE');
    assert.equal(saved.body.payload.managedFields.EnableSubtitleManagement, true);
    assert.deepEqual(saved.body.payload.managedFields.EnabledFolders, []);
    assert.equal(saved.body.payload.managedFields.MaxParentalRating, null);
});
test('native library catalog uses names, sends selected IDs and preserves unavailable saved references', async t => {
    const native = { EnabledFolders: ['library-a', 'unavailable-saved-library'] };
    const { w, calls } = await workspace(t, path => path.startsWith('users?') ? { ...users, items: [{ ...users.items[0], policy: native }] } : path === 'policy/preview' ? { users: [] } : undefined);
    await click(w, 'Edit access');
    assert.equal(input(w, 'Movies').checked, true); assert.equal(input(w, '<Series>').checked, false);
    assert.equal(w.document.querySelector('dialog script'), null, 'Catalog names must remain text');
    input(w, 'Movies').click(); input(w, '<Series>').click();
    await click(w, 'Preview');
    assert.deepEqual(calls.find(c => c.path === 'policy/preview').body.managedFields.EnabledFolders, ['unavailable-saved-library', 'library-b']);
});
test('a failed native library catalog blocks preview rather than clearing saved library intent', async t => {
    const { w, calls } = await workspace(t, path => path.startsWith('users?') ? { ...users, items: [{ ...users.items[0], policy: { EnabledFolders: ['saved'] } }] } : undefined);
    const original = w.fetch;
    w.fetch = (url, options) => url.includes('/Library/MediaFolders?') ? Promise.resolve({ ok: false, json: async () => ({}) }) : original(url, options);
    await click(w, 'Edit access'); await click(w, 'Preview');
    assert.match(w.document.querySelector('dialog .hubError').textContent, /library options|Library options/i);
    assert(!calls.some(c => c.path === 'policy/preview' || c.path === 'commands/policy.apply'));
});
test('native rating choices retain paired scores including distinct same-score ratings and values above 1000', async t => {
    const { w, calls } = await workspace(t, path => path.startsWith('users?') ? { ...users, items: [{ ...users.items[0], policy: { MaxParentalRating: 17, MaxParentalSubRating: 2 } }] } : path === 'policy/preview' ? { users: [] } : undefined);
    await click(w, 'Edit access');
    const rating = input(w, 'Maximum allowed parental rating');
    assert.equal(rating.selectedOptions[0].textContent, 'TV-MA');
    rating.value = [...rating.options].find(option => option.textContent === 'R').value;
    rating.dispatchEvent(new w.Event('change', { bubbles: true })); await click(w, 'Preview');
    assert.deepEqual(calls.filter(c => c.path === 'policy/preview').at(-1).body.managedFields, { MaxParentalRating: 17, MaxParentalSubRating: 1 });
    rating.value = [...rating.options].find(option => option.textContent === 'Local rating').value;
    rating.dispatchEvent(new w.Event('change', { bubbles: true })); await click(w, 'Preview');
    assert.deepEqual(calls.filter(c => c.path === 'policy/preview').at(-1).body.managedFields, { MaxParentalRating: 1500, MaxParentalSubRating: 3 });
});
test('a historical missing sub-rating requires an explicit new choice rather than score-only fallback', async t => {
    const { w, calls } = await workspace(t, path => path.startsWith('users?') ? { ...users, items: [{ ...users.items[0], policy: { MaxParentalRating: 17 } }] } : path === 'policy/preview' ? { users: [] } : undefined);
    await click(w, 'Edit access'); await click(w, 'Preview');
    assert(!calls.some(c => c.path === 'policy/preview'));
    const rating = input(w, 'Maximum allowed parental rating'); assert.equal(rating.value, '');
    rating.value = [...rating.options].find(option => option.textContent === 'TV-MA').value;
    rating.dispatchEvent(new w.Event('change', { bubbles: true })); await click(w, 'Preview');
    assert.deepEqual(calls.find(c => c.path === 'policy/preview').body.managedFields, { MaxParentalRating: 17, MaxParentalSubRating: 2 });
});
test('connection settings keep secret replacement separate from endpoint edits and clear drafts on navigation', async t => {
    const { w, calls } = await workspace(t); await click(w, 'Settings');
    const key = input(w, 'Replace Seerr API key'); key.value = 'synthetic-secret-never-disclose';
    const address = input(w, 'Internal Seerr connection URL'); assert.equal(address.value, connection.baseUrl);
    address.value = 'https://other-seerr.test'; await click(w, 'Store Seerr API key');
    assert(!calls.some(c => c.path === 'settings/secrets/seerr.apiKey')); assert.equal(key.value, '');
    const draft = input(w, 'Replace Seerr API key'); draft.value = 'unsaved-synthetic-secret'; await click(w, 'People'); assert.equal(draft.value, '');
    assert(!w.document.body.textContent.includes('synthetic-secret'));
});
test('storing a key binds the reviewed endpoint; a switched session at confirmation never sends it', async t => {
    const { w, calls, switchAccount } = await workspace(t); await click(w, 'Settings');
    input(w, 'Replace Seerr API key').value = 'owned-synthetic-key'; await click(w, 'Store Seerr API key');
    const dialog = w.document.querySelector('dialog'); assert(dialog); switchAccount();
    dialog.querySelector('form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    assert(!calls.some(c => c.path === 'settings/secrets/seerr.apiKey')); assert.equal(w.document.querySelectorAll('dialog').length, 0);
});
test('explicit secret save includes expected endpoint without storing or displaying its key', async t => {
    const { w, calls } = await workspace(t); await click(w, 'Settings');
    const key = input(w, 'Replace Seerr API key'); key.value = 'owned-synthetic-key'; await click(w, 'Store Seerr API key');
    const dialog = w.document.querySelector('dialog'); dialog.querySelector('form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    const saved = calls.filter(c => c.path === 'settings/secrets/seerr.apiKey'); assert.equal(saved.length, 1);
    assert.equal(saved[0].body.expectedEndpoint, connection.baseUrl); assert.equal(saved[0].body.secret, 'owned-synthetic-key'); assert.equal(key.value, '');
    assert.equal(w.localStorage.length, 0); assert.equal(w.sessionStorage.length, 0);
});
test('an incompatible permission catalog never silently strips saved permissions', async t => {
    const { w, calls } = await workspace(t, path => path === 'seerr/connection' ? { ...connection, permissionCatalog: [] } : undefined);
    await openSeerr(w); assert.match(w.document.body.textContent, /catalog is unavailable or incompatible/);
    assert.equal(find(w, 'Queue desired state / reconcile'), undefined); assert(!calls.some(c => c.body));
});
test('uncertain command receipts do not produce new commands on repeated clicks', async t => {
    const { w, calls } = await workspace(t, path => path === 'seerr/commands/desired' ? { status: 'unknown', remediationPending: true } : undefined);
    await openSeerr(w); await click(w, 'Queue desired state / reconcile');
    w.document.querySelector('dialog form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    await click(w, 'Queue desired state / reconcile'); assert.equal(calls.filter(c => c.path === 'seerr/commands/desired').length, 1);
    assert.match(w.document.body.textContent, /Outcome uncertain/);
});
test('unknown actual upstream permission bits are not copied into the managed desired payload', async t => {
    const { w, calls } = await workspace(t, path => path === 'users/alice/seerr' ? { ...detail, link: { seerrId: 42, desired: null }, actual: { ...policy, permissions: 536870944 } } : undefined);
    await openSeerr(w); assert.equal(input(w, 'Request').checked, true);
    await click(w, 'Queue desired state / reconcile');
    w.document.querySelector('dialog form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    assert.equal(calls.find(c => c.path === 'seerr/commands/desired').body.payload.desired.permissions, 32);
});
async function profileEditor(t, overrides = {}) {
    const w = await env(t); w.structuredClone = structuredClone;
    w.eval((await source('invite-policy.mjs')).replace('export async function mountInvitationPolicy', 'window.mountInvitationPolicy=async function'));
    w.eval((await source('group-policy.mjs')).replaceAll('export function ', 'function ') + '\nwindow.templateModule={settingsDialog,editAccessTemplate};');
    const writes = [], profile = { id: 'profile', name: 'Invitees', groupId: null, approval: null, requireDiscord: false,
        minUses: 1, maxUses: 2, defaultUses: 1, minExpiryMinutes: 15, maxExpiryMinutes: 10080, defaultExpiryMinutes: 60, dailyLimit: 5, seerr: null, ...overrides.profile };
    const read = async path => overrides.read?.(path) ?? (path === 'invitation-policy' ? { ownerId: 'owner', isOwner: overrides.isOwner ?? true,
        revision: 4, settings: { defaultApproval: true, mandatoryApproval: false, users: overrides.users ?? [], profiles: [profile] } } :
        { items: [], total: 0 });
    const write = async (path, body) => { writes.push({ path, body: JSON.parse(JSON.stringify(body)) }); return overrides.write?.(path, body); };
    await w.mountInvitationPolicy(w.document.querySelector('main'), { discordInstalled: false, reload: async () => {}, read, write,
        settingsDialog: w.templateModule.settingsDialog, editTemplate: (group, signal, saved) => w.templateModule.editAccessTemplate(group, {
            signal, read, ownerId: 'owner', seerrPermissionCatalog: overrides.catalog ?? catalog,
            save: async payload => { await write('group-policy/commands/group.save', payload); return payload; }
        }, saved) });
    return { w, writes };
}
test('an overlapping invitation policy save loads the saved revision and only writes again after review and Save', async t => {
    const profile = { id: 'profile', name: 'Invitees', groupId: null, approval: null, requireDiscord: false,
        minUses: 1, maxUses: 2, defaultUses: 1, minExpiryMinutes: 15, maxExpiryMinutes: 10080, defaultExpiryMinutes: 60, dailyLimit: 5, seerr: null };
    let revision = 4, settings = { defaultApproval: true, mandatoryApproval: false, defaultProfileId: null, users: [], profiles: [profile] };
    const { w, writes } = await profileEditor(t, {
        read: path => path === 'invitation-policy' ? { ownerId: 'owner', isOwner: true, revision, settings } : undefined,
        write: (_, body) => {
            if (body.revision !== revision) throw Object.assign(Error('Changed'), { code: 'revision_changed', status: 409 });
        }
    });
    await click(w, 'Invitees');
    input(w, 'Profile name').value = 'My draft';
    await click(w, 'Keep profile changes');
    revision = 5;
    settings = { ...settings, mandatoryApproval: true, profiles: [{ ...profile, name: 'Saved elsewhere' }] };
    await click(w, 'Save invitation settings');
    assert.equal(writes.length, 1);
    assert.equal(writes[0].body.revision, 4);
    const review = w.document.querySelector('main > section:not(.hubContent)');
    assert.match(review.textContent, /Saved elsewhere/);
    assert.match(review.textContent, /My draft/);
    const choice = review.querySelector('select');
    assert.equal(w.document.activeElement, choice);
    choice.value = 'draft';
    await click(w, 'Apply reviewed choices');
    assert.equal(writes.length, 1);
    await click(w, 'Save invitation settings');
    assert.equal(writes[1].body.revision, 5);
    assert.equal(writes[1].body.settings.profiles[0].name, 'My draft');
    assert.equal(writes[1].body.settings.mandatoryApproval, true);
});
test('template Seerr popup saves quotas and invitation permission without accepting a shared Seerr identity', async t => {
    const { w, writes } = await profileEditor(t);
    await click(w, 'Create access template'); input(w, 'Template name').value = 'Family';
    const allowed = [...w.document.querySelectorAll('dialog label')].find(label => label.textContent === 'Allow invitation creation by default');
    w.document.getElementById(allowed.htmlFor).click();
    await click(w, 'Seerr permissions and quotas');
    input(w, 'Manage Seerr access for members').click();
    assert.equal(input(w, 'Request').checked, true); input(w, 'Manage users').checked = true;
    input(w, 'Movies quota limit').value = '0'; input(w, 'Movies quota days').value = '7';
    await click(w, 'Use these Seerr settings'); assert.equal(writes.length, 0);
    await click(w, 'Save access template'); assert.equal(writes.length, 1);
    const { seerr, allowInvitationCreation } = writes[0].body.settings;
    assert.equal(allowInvitationCreation, true);
    assert.deepEqual(seerr, { permissions: 40, movieQuota: { limit: 0, days: 7 }, tvQuota: { limit: null, days: null } });
    assert.equal(seerr.seerrId, undefined); assert.equal(seerr.userId, undefined);
});
test('template Seerr quota pairs are validated before editing saved intent', async t => {
    const { w, writes } = await profileEditor(t);
    await click(w, 'Create access template'); await click(w, 'Seerr permissions and quotas'); input(w, 'Manage Seerr access for members').click();
    input(w, 'Movies quota limit').value = '5';
    await click(w, 'Use these Seerr settings'); assert.equal(writes.length, 0); assert.match(w.document.body.textContent, /both a quota limit and days/);
});
test('profile editor selects a template from the complete catalog and saves only the reference', async t => {
    const templates = Array.from({length: 103}, (_, i) => ({ id: 'group-' + i, name: 'Template ' + i }));
    const { w, writes } = await profileEditor(t, { read: path => path === 'group-policy/catalog' ? { items: templates } : undefined });
    await click(w, 'Invitees');
    await click(w, 'Choose, create or edit access template');
    const picker = [...w.document.querySelectorAll('dialog')].at(-1);
    picker.querySelector('select').value = 'group-102';
    await click(w, 'Use selected template'); await click(w, 'Keep profile changes');
    await click(w, 'Save invitation settings');
    assert.equal(writes[0].body.settings.profiles[0].groupId, 'group-102');
    assert.equal(writes[0].body.settings.profiles[0].seerr, null);
});
test('invitation override rows preserve native-ID intent across pages and respect owner-only administrator permission', async t => {
    const reads = [], first = Array.from({length: 50}, (_, i) => ({ id: 'native-' + i, username: 'Person ' + i, administrator: i === 1 }));
    const { w, writes } = await profileEditor(t, { isOwner: false, read: path => {
        if (!path.startsWith('users?')) return;
        reads.push(path); return { items: path.includes('skip=50') || path.includes('search=Later')
            ? [{ id: 'native-50', username: 'Later person' }] : first, total: path.includes('search=Later') ? 1 : 51 };
    }});
    assert.equal(reads.length, 0);
    [...w.document.querySelectorAll('summary')].find(node => node.textContent === 'Individual user overrides').click(); await new Promise(resolve => setTimeout(resolve, 15));
    const permission = name => w.document.querySelector('select[aria-label="Create invitations for ' + name + '"]');
    const assigned = name => w.document.querySelector('select[aria-label="Assigned invite profile for ' + name + '"]');
    assert.equal(permission('Person 1').disabled, true);
    assert(permission('Person 0').closest('tr').querySelector('th[scope=row]').textContent.includes('Person 0'));
    permission('Person 0').value = 'false'; permission('Person 0').dispatchEvent(new w.Event('change'));
    assigned('Person 0').value = 'profile'; assigned('Person 0').dispatchEvent(new w.Event('change'));
    for (const name of ['Person 0', 'Person 1']) w.document.querySelector(`[aria-label="Select ${name}"]`).click();
    await click(w, 'Next users'); assert.equal(find(w, 'Next users').disabled, true);
    w.document.querySelector('[aria-label="Select Later person"]').click();
    const bulk = [...w.document.querySelectorAll('label')].find(label => label.textContent === 'Selected users’ invitation permission').control;
    bulk.value = 'true'; bulk.dispatchEvent(new w.Event('change'));
    await click(w, 'Apply to selected');
    assert.equal(permission('Later person').value, 'true');
    const readCount = reads.length; await click(w, 'Next users'); assert.equal(reads.length, readCount, 'End-of-list must not issue another request');
    await click(w, 'Previous users'); assert.equal(find(w, 'Previous users').disabled, true);
    assert.equal(permission('Person 0').value, 'true'); assert.equal(assigned('Person 0').value, 'profile');
    assert.equal(permission('Person 1').value, '');
    const search = w.document.querySelector('input[type=search]');
    search.value = 'Later'; search.dispatchEvent(new w.Event('input', { bubbles: true }));
    await new Promise(resolve => setTimeout(resolve, 350));
    assert(reads.some(path => path.includes('search=Later')));
    assert.equal(permission('Later person').value, 'true');
    await click(w, 'Save invitation settings');
    assert.deepEqual(writes[0].body.settings.users, [{ userId: 'native-0', allowed: true, profileId: 'profile' }, { userId: 'native-50', allowed: true, profileId: null }]);
});
test('selecting a profile replaces the draft invitation permission and saves it with the profile', async t => {
    const { w, writes } = await profileEditor(t, { read: path => path.startsWith('users?') ? { items: [{id:'native',username:'Person'}],total:1 } : undefined });
    [...w.document.querySelectorAll('summary')].find(node => node.textContent === 'Individual user overrides').click(); await new Promise(resolve => setTimeout(resolve, 15));
    const permission = w.document.querySelector('select[aria-label="Create invitations for Person"]'); permission.value = 'false'; permission.dispatchEvent(new w.Event('change'));
    await click(w, 'Add invite profile');
    await click(w, 'Keep profile changes');
    const assigned = w.document.querySelector('select[aria-label="Assigned invite profile for Person"]'), option = [...assigned.options].find(o => o.textContent === 'New invite profile'); assert(option);
    assigned.value = option.value; assigned.dispatchEvent(new w.Event('change')); await click(w, 'Save invitation settings');
    assert.equal(permission.value, '');
    assert.deepEqual(writes[0].body.settings.users, [{ userId: 'native', allowed: null, profileId: option.value }]);
});
