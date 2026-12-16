import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
import { test as nativeTest } from 'node:test';
import assert from 'node:assert/strict';
const test = (name, ...args) => nativeTest('account-hub: ' + name, ...args);
const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const source = path => readFile(new URL('../' + path, import.meta.url), 'utf8');
const hub = 'plugins/account-hub/src/AccountHub/Web/';
async function mountInviteScript(w) {
    const moduleUrl = new URL('../' + hub + 'invite-live.mjs', import.meta.url).href;
    w.eval((await source(hub + 'invite-admin.js')).replace(
        "new URL('invite-assets/invite-live.mjs', personalBase).href", JSON.stringify(moduleUrl)));
}
const sync = 'plugins/private-syncplay/src/Jellyfin.Plugin.PrivateSyncPlay/Web/';
const dq = 'plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/';
const turn = async () => { await new Promise(r => setImmediate(r)); await new Promise(r => setImmediate(r)); };
const deferred = () => { let resolve, reject; const promise = new Promise((a, b) => { resolve = a; reject = b; }); return { promise, resolve, reject }; };
function environment(t, html = '<main></main>') {
    const dom = new JSDOM(html, { runScripts: 'outside-only', url: 'https://example.test/web/' });
    t.after(() => dom.window.close());
    dom.window.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    dom.window.HTMLDialogElement.prototype.close = function () { this.open = false; this.dispatchEvent(new dom.window.Event('close')); };
    return dom.window;
}
const find = (w, label) => [...w.document.querySelectorAll('button')].find(b => (b.getAttribute('aria-label') || b.textContent) === label);
async function click(w, label) { const b = find(w, label); assert(b, label); b.click(); await turn(); }
async function seerr(t, request) {
    const w = environment(t), make = (tag, text) => { const n = w.document.createElement(tag); if (text) n.textContent = text; return n; };
    const button = (label, fn) => { const b = make('button', label); b.onclick = fn; return b; };
    w.eval((await source(hub + 'seerr-panel.mjs')).replaceAll('export async function ', 'async function ') + '\nwindow.mountSeerrPanel = mountSeerrPanel;');
    const signal = new w.AbortController();
    await w.mountSeerrPanel(w.document.querySelector('main'), { request, signal: signal.signal, make, button, table: (_, rows) => { const div = make('div'); for (const row of rows) for (const item of row) div.append(item instanceof w.Node ? item : make('span', String(item))); return div; }, field: (_, value) => { const input = make('input'); input.value = value; return { input, root: input, value: () => input.value }; } });
    return { w, signal };
}
const connection = { baseUrl: 'https://seerr.test', keyConfigured: true, warnings: [] };
const people = { items: [{ id: 'a', username: 'Alice' }, { id: 'b', username: 'Bob' }], total: 2 };
test('effective Enhanced readiness enables discovery without exposing override credentials', async t => {
    const { w } = await seerr(t, async path => path === 'seerr/connection' ? { effectiveConfigured: true, effectiveSource: 'enhanced', baseUrl: null, keyConfigured: false, warnings: [] } : path.startsWith('users?') ? people : { items: [] });
    assert.equal(find(w, 'Test connection').disabled, false);
    assert.equal(find(w, 'Manage Seerr for Alice').disabled, false);
});
test('effective transport denial overrides saved override markers', async t => {
    const { w } = await seerr(t, async path => path === 'seerr/connection' ? { ...connection, effectiveConfigured: false } : path.startsWith('users?') ? people : { items: [] });
    assert.equal(find(w, 'Test connection').disabled, true);
    assert.equal(find(w, 'Manage Seerr for Alice').disabled, true);
});
async function workspace(t, respond) {
    const w = environment(t, '<main class="accountHubPage"><p class="hubMessage"></p><nav class="hubTabs"></nav><section class="hubContent"></section></main>'), calls = [];
    w.fetch = async (url, options) => {
        if (url.endsWith('/Localization/ParentalRatings')) return { ok: true, status: 200, json: async () => [] };
        if (url.endsWith('/Library/MediaFolders?IsHidden=false')) return { ok: true, status: 200, json: async () => ({ Items: [] }) };
        const path = url.split('/api/v1/')[1], body = options.body && JSON.parse(options.body); calls.push({ path, body });
        return { ok: true, status: 200, json: async () => ({ ok: true, data: path.startsWith('security/verification?') ? { required: true } : await respond(path, body) }) };
    };
    w.eval((await source(hub + 'workspace.js')).replace(/^import[^\r\n]*\r?\n/, 'const mountSecurityPanel = () => () => {};\n').replace('export function mountWorkspace', 'window.mountWorkspace = function'));
    w.mountWorkspace(w.document.querySelector('main'), { getUrl: path => 'https://example.test/' + path, accessToken: () => 'disposable-token' });
    await turn(); await turn(); return { w, calls };
}
test('a late account preview cannot authorize an edited permission draft', async t => {
    const pending = deferred();
    const { w } = await workspace(t, path => path === 'dependencies' ? { items: [] } : path.startsWith('users?') ? { items: [{ id: 'a', username: 'Alice', policy: { MaxActiveSessions: 3 } }], total: 1 } : path === 'policy/preview' ? pending.promise : { revision: 0 });
    await click(w, 'Edit access'); find(w, 'Preview').click(); await turn();
    const input = w.document.querySelector('dialog input[type=number]'); input.value = '5'; input.dispatchEvent(new w.Event('input', { bubbles: true }));
    pending.resolve({ users: [{ userId: 'a', before: { MaxActiveSessions: 3 }, after: { MaxActiveSessions: 3 } }], skippedAdmins: [] }); await turn();
    assert(find(w, 'Apply reviewed changes').disabled, 'An edited draft must need another preview');
});
test('account rollback uses the stored snapshot ID rather than its distinct event ID', async t => {
    const { w, calls } = await workspace(t, path => path === 'dependencies' ? { items: [] } : path.startsWith('users?') ? { items: [{ id: 'a', username: 'Alice', policy: { MaxActiveSessions: 3 } }], total: 1 } : path === 'policy/snapshots' ? { items: [{ snapshotId: 'stored-snapshot', eventId: 'source-event', metadata: { before: { MaxActiveSessions: 1 }, after: { MaxActiveSessions: 3 } } }] } : { revision: 0 });
    await click(w, 'Edit access'); await click(w, 'Review rollback history'); await click(w, 'Rollback managed fields');
    const confirm = [...w.document.querySelectorAll('dialog')].at(-1);assert.equal(confirm.querySelector('input[type=text]'),null);confirm.querySelector('input[type=password]').value='fresh-proof'; confirm.querySelector('form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    assert.equal(calls.find(call => call.path === 'commands/policy.rollback').body.payload.snapshotId, 'stored-snapshot');
});
test('individual permissions retain empty libraries and nullable ratings and show readable diffs', async t => {
    const policy = { EnabledFolders: null, MaxParentalRating: null, MaxParentalSubRating: null, EnableMediaPlayback: true };
    const { w, calls } = await workspace(t, path => path === 'dependencies' ? { items: [] } : path.startsWith('users?') ? { items: [{ id: 'a', username: 'Alice', policy }], total: 1 } : path === 'policy/preview' ? { users: [{ userId: 'a', before: policy, after: { ...policy, EnabledFolders: [], EnableMediaPlayback: false } }] } : { revision: 0 });
    await click(w, 'Edit access'); const checkbox = w.document.querySelector('dialog input[type=checkbox]'); checkbox.checked = false; checkbox.dispatchEvent(new w.Event('change', { bubbles: true }));
    await click(w, 'Preview');
    assert.deepEqual(calls.find(call => call.path === 'policy/preview').body.managedFields, { EnabledFolders: [], MaxParentalRating: null, MaxParentalSubRating: null, EnableMediaPlayback: false });
    assert.match(w.document.querySelector('dialog').textContent, /Allow media playbackAllowDeny/);
    assert(!w.document.querySelector('dialog').textContent.includes('"before"'));
});
test('simplified settings preserve native enum values and the existing authorization boundary', async t => {
    const state = { revision: 4, publicBaseUrl: 'https://example.test/suite', auditRetentionDays: 30, notificationRetentionDays: 30, stepUpLevelMirror: 'AllConfigChanges', securityAlertMode: 'both', passwordLoginPolicy: 'auto' };
    const { w, calls } = await workspace(t, path => path === 'dependencies' ? { items: [] } : path.startsWith('users?') ? { items: [], total: 0 } : state);
    await click(w, 'Security');
    const labels = [...w.document.querySelectorAll('.hubContent label')], select = name => w.document.getElementById(labels.find(label => label.textContent === name).htmlFor);
    assert.equal(select('Extra verification level').value, 'AllConfigChanges'); assert.equal(select('Local password login').selectedOptions[0].textContent, 'Follow Jellyfin sign-in policy');
    select('Security alerts').value = 'hub'; await click(w, 'Save Security integration settings'); assert(!calls.some(call => call.path === 'security/settings'));
    const dialog = w.document.querySelector('dialog');assert.equal(dialog.querySelector('input[type=text]'),null); dialog.querySelector('input[type=password]').value = 'fresh-proof'; dialog.querySelector('form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    const saved = calls.find(call => call.path === 'security/settings'); assert.equal(saved.body.confirmation, 'CHANGE SECURITY SETTINGS'); assert.equal(saved.body.stepUp.code, 'fresh-proof');
    assert.deepEqual(saved.body.settings, { stepUpLevelMirror: 'AllConfigChanges', alertMode: 'hub', passwordLoginPolicy: 'auto' });
    assert.equal(find(w, 'Removal permissions'),undefined); assert.equal(find(w, 'Automatic request rules'),undefined);
});
test('Settings omits the retired plugin-permissions placeholder without granting domain or native access', async t => {
    const { w, calls } = await workspace(t, path => path === 'dependencies' ? { items: [{ id: 'deletion-queue', available: true }, { id: 'automatic', available: true }] } : path.startsWith('users?') ? { items: [], total: 0 } : { revision: 0 });
    await click(w, 'Settings'); assert(!w.document.body.textContent.includes('Plugin permissions'));
    assert.equal(find(w, 'Removal permissions'), undefined); assert.equal(find(w, 'Automatic request rules'), undefined);
    assert(!calls.some(call => call.path.startsWith('commands/') || call.path.startsWith('domains/')));
});
nativeTest('private-syncplay: party errors keep technical detail behind hover and keyboard-accessible help',async t=>{
    const w=environment(t,'<script src="https://example.test/PrivateSyncPlay/assets/ui.js"></script><p role="status"></p>');
    Object.defineProperty(w.document,'currentScript',{value:w.document.querySelector('script'),configurable:true});w.eval(await source(sync+'ui.js'));
    const status=w.document.querySelector('p');w.PrivateSyncPlayUI.message(status,'Check your party.',true,'The original request is not automatically repeated.');
    assert.equal(status.firstChild.textContent,'Check your party.');const help=status.querySelector('details');assert.equal(help.open,false);assert.equal(help.querySelector('summary').getAttribute('aria-label'),'More information');
    help.dispatchEvent(new w.Event('mouseenter'));assert(help.open);help.dispatchEvent(new w.KeyboardEvent('keydown',{key:'Escape',bubbles:true}));assert.equal(help.open,false);
    w.PrivateSyncPlayUI.message(status,'Ready.');assert.equal(status.querySelector('details'),null);
});
test('human Discord linking pins confirmation to the reviewed native account and re-reviews account changes',async t=>{
    const w=environment(t,'<base href="https://example.test/suite/AccountHub/"><main class="accountHubPublic" data-page="link"><p class="hubPublicStatus"></p><div class="hubPublicContent"></div></main>'),calls=[];
    w.history.replaceState(null,'','/suite/AccountHub/discord/link#token='+'a'.repeat(43));
    w.localStorage.setItem('jellyfin_credentials',JSON.stringify({Servers:[{ManualAddress:'https://example.test/suite',AccessToken:'native-session'}]}));
    let account='11111111-1111-1111-1111-111111111111',changed=true;
    w.fetch=async(url,options)=>{const body=JSON.parse(options.body);calls.push({url:String(url),options,body});const confirming=String(url).endsWith('/confirm');return{ok:!confirming||!changed,status:confirming&&changed?409:200,json:async()=>confirming&&changed?{ok:false,error:{code:'account_changed'}}:{ok:true,data:confirming?{status:'linked'}:{userId:account,jellyfinUsername:'Reviewed user',discordId:'123456789012345678',discordUsername:'friendly.user'}}};};
    w.eval(await source(hub+'public.js'));assert.equal(w.location.hash,'');
    await click(w,'Review link');assert.match(w.document.querySelector('.hubPublicAccounts').textContent,/@friendly.userDiscord ID123456789012345678/);await click(w,'Link my Discord account');
    assert.equal(calls[1].body.userId,account);assert.equal(calls[1].options.headers.Authorization,'MediaBrowser Token="native-session"');
    assert.match(w.document.querySelector('[role=status],.hubPublicStatus').textContent,/Review the link again/);
    assert(find(w,'Review link'));assert.equal(calls.length,2,'An account change cannot auto-confirm another account');
    account='22222222-2222-2222-2222-222222222222';changed=false;
    await click(w,'Review link');await click(w,'Link my Discord account');
    assert.equal(calls[3].body.userId,account);assert.equal(w.document.querySelector('.hubPublicStatus').textContent,'Discord linked. You can close this page.');
});
test('human password recovery clears secrets and never resubmits an uncertain native password effect',async t=>{
    const w=environment(t,'<base href="https://example.test/suite/AccountHub/"><main class="accountHubPublic" data-page="reset"><p class="hubPublicStatus"></p><div class="hubPublicContent"></div></main>');
    w.history.replaceState(null,'','/suite/AccountHub/reset#token='+'a'.repeat(43));let writes=0;
    w.localStorage.setItem('jellyfin_credentials',JSON.stringify({Servers:[{ManualAddress:'https://example.test/suite',AccessToken:'native-session'}]}));
    w.fetch=async(url,options)=>{if(String(url).endsWith('/complete')){writes++;assert.equal(options.headers.Authorization,'MediaBrowser Token="native-session"');assert.equal(JSON.parse(options.body).stepUp,undefined);throw new TypeError('Network unavailable');}return{ok:true,json:async()=>String(url).includes('public-config')?{passwordLoginDisabled:false}:{ok:true,data:String(url).endsWith('/session')?{ready:true}:{valid:true,verificationAvailable:true}}};};
    w.eval(await source(hub+'public.js'));await turn();await turn();const form=w.document.querySelector('form');
    const passwords=form.querySelectorAll('input');for(const input of passwords)input.value='Disposable-chosen-password-9714!';
    form.dispatchEvent(new w.Event('submit',{cancelable:true}));await turn();
    assert.equal(writes,1);assert([...passwords].every(input=>input.value===''&&input.disabled));assert(find(w,'Reset my password').disabled);
    assert.match(w.document.querySelector('.hubPublicStatus').textContent,/Unable to confirm the change/);
    form.dispatchEvent(new w.Event('submit',{cancelable:true}));await turn();assert.equal(writes,1);
});
test('a reset link alone cannot submit a password change and missing verification blocks the form',async t=>{
    const w=environment(t,'<base href="https://example.test/suite/AccountHub/"><main class="accountHubPublic" data-page="reset"><p class="hubPublicStatus"></p><div class="hubPublicContent"></div></main>');
    w.history.replaceState(null,'','/suite/AccountHub/reset#token='+'a'.repeat(43));let writes=0;
    w.fetch=async(url)=>{if(String(url).endsWith('/complete'))writes++;return{ok:true,json:async()=>String(url).includes('public-config')?{passwordLoginDisabled:false}:{ok:true,data:{valid:true,verificationAvailable:true}}};};
    const code=await source(hub+'public.js');w.eval(code);await turn();await turn();
    assert.equal(w.document.querySelector('form'),null);assert.equal(writes,0);assert.match(w.document.querySelector('.hubPublicStatus').textContent,/Sign in/);assert(!find(w,'Check signed-in session').disabled);
    w.fetch=async()=>({ok:true,json:async()=>({ok:true,data:{valid:true,verificationAvailable:false}})});
    w.history.replaceState(null,'','/suite/AccountHub/reset#token='+'a'.repeat(43));w.document.querySelector('.hubPublicContent').replaceChildren();w.eval(code);await turn();
    assert.equal(w.document.querySelector('form'),null);assert.match(w.document.querySelector('.hubPublicStatus').textContent,/verification is unavailable/);
});
test('reset UI trusts the server session verdict, not a browser flag, and has no fresh factor prompt',async t=>{
    const w=environment(t,'<base href="https://example.test/suite/AccountHub/"><main class="accountHubPublic" data-page="reset"><p class="hubPublicStatus"></p><div class="hubPublicContent"></div></main>');
    w.history.replaceState(null,'','/suite/AccountHub/reset#token='+'a'.repeat(43));
    w.localStorage.setItem('jellyfin_credentials',JSON.stringify({Servers:[{ManualAddress:'https://example.test/suite',AccessToken:'native-session'}]}));w.localStorage.setItem('twoFactorVerified','true');
    let verified=false;const calls=[];
    w.fetch=async(url,options)=>{calls.push({url:String(url),options});const session=String(url).endsWith('/session');return{ok:!session||verified,status:session&&!verified?403:200,json:async()=>String(url).includes('public-config')?{passwordLoginDisabled:false}:session&&!verified?{ok:false,error:{code:'reset_session_required'}}:{ok:true,data:session?{ready:true}:{valid:true,verificationAvailable:true}}};};
    w.eval(await source(hub+'public.js'));await turn();await turn();assert.equal(w.document.querySelector('form'),null);
    verified=true;await click(w,'Check signed-in session');assert.equal(w.document.querySelectorAll('form input').length,2);assert.equal(w.document.querySelector('#verification-code'),null);
    for(const input of w.document.querySelectorAll('form input'))input.value='Disposable-chosen-password-9714!';w.document.querySelector('form').dispatchEvent(new w.Event('submit',{cancelable:true}));await turn();
    const sent=calls.find(call=>call.url.endsWith('/complete'));assert(sent);assert.equal(sent.options.headers.Authorization,'MediaBrowser Token="native-session"');assert.deepEqual(Object.keys(JSON.parse(sent.options.body)).sort(),['password','token']);
});
test('invite defaults preselect the template and save only explicit delegated creator permissions',async t=>{
    const w=environment(t),calls=[],group='11111111-1111-1111-1111-111111111111',user='22222222-2222-2222-2222-222222222222';
    await mountInviteScript(w);
    await w.AccountHubInvites.mount(w.document.querySelector('main'),{view:'defaults',policy:{configured:false},discordAvailable:true,read:async path=>path==='invite-defaults'?{defaultGroupId:group,discordCreationEnabled:false,allowedCreators:[user],discordExpiryMinutes:60,dailyLimit:5}:path.startsWith('users?')?{items:[{id:user,username:'Linked user'}],total:1}:path.startsWith('group-policy/')?{items:[{id:group,name:'Standard access'}],total:1}:{items:[]},write:async(path,body)=>{calls.push({path,body});}});
    const selects=w.document.querySelectorAll('select');assert.equal(selects[0].value,group);
    await click(w,'Save invitation defaults');assert.equal(calls[0].path,'invite-defaults');assert.equal(calls[0].body.settings.defaultGroupId,group);assert.equal(calls[0].body.settings.discordCreationEnabled,false);assert.deepEqual([...calls[0].body.settings.allowedCreators],[user]);
});
for (const state of ['active', 'pending_approval']) test('removing an ' + state + ' invitation sends one destructive command and detached controls cannot resend', async t => {
    const w = environment(t), calls = [], pending = deferred();
    const item = { id: 'owned-invite', status: state, completedUses: 0, reservedUses: 1, maxUses: 2, note: 'Synthetic invitation', createdBy: 'native-creator', createdAt: Date.now(), expiresAt: Date.now() + 3600000 };
    await mountInviteScript(w);
    await w.AccountHubInvites.mount(w.document.querySelector('main'), {
        view: 'dashboard', policy: { configured: false },
        read: async path => path === 'invite-defaults' ? {} : path.startsWith('invites?scope=' + (state === 'active' ? 'current' : 'pending'))
            ? { items: [item], total: 1, skip: 0 } : { items: [], total: 0 },
        write: async (path, body, risk) => { calls.push({ path, body, risk }); await pending.promise; return {}; }
    });
    const action = w.document.querySelector('button[aria-label="Archive invitation"]'); assert(action); action.click(); action.click(); await turn();
    assert.equal(calls.length, 1); assert.equal(calls[0].path, 'invites/owned-invite/archive');
    assert.equal(calls[0].risk, 'Destructive'); assert.deepEqual(Object.keys(calls[0].body), []);
    pending.resolve(); await turn(); action.click(); await turn(); assert.equal(calls.length, 1);
});
test('disabled invitations expose removal without a pause/play dispatch path', async t => {
    const w = environment(t), calls = [], pending = deferred(); let state = 'revoked';
    await mountInviteScript(w);
    await w.AccountHubInvites.mount(w.document.querySelector('main'), {
        view: 'dashboard', policy: { configured: false },
        read: async path => path === 'invite-defaults' ? {} : path.startsWith('invites?scope=closed') && state === 'revoked'
            ? { items: [{ id: 'disabled-invite', status: state, maxUses: 1, reservedUses: 0, completedUses: 0, createdAt: Date.now(), expiresAt: Date.now() + 3600000 }], total: 1, skip: 0 } : { items: [], total: 0 },
        write: async (path, body, risk) => { calls.push({ path, body, risk }); await pending.promise; state = 'archived'; return { result: { status: 'archived' } }; }
    });
    [...w.document.querySelectorAll('summary')].find(summary => summary.textContent === 'Closed invitations').click(); await turn();
    assert(![...w.document.querySelectorAll('button')].some(b => ['Enable invitation', 'Disable invitation'].includes(b.getAttribute('aria-label'))));
    const action = w.document.querySelector('button[aria-label="Archive invitation"]'); assert(action);
    action.click(); action.click(); await turn(); assert.equal(calls.length, 1);
    assert.equal(calls[0].path, 'invites/disabled-invite/archive'); assert.equal(calls[0].risk, 'Destructive');
    pending.resolve(); await turn(); action.click(); await turn(); assert.equal(calls.length, 1);
    assert(!calls.some(call => /\/(enable|revoke)$/.test(call.path)));
});
test('bulk account access previews only selected fields and invalidates the preview when edited', async t => {
    const w = environment(t, '<main class="accountHubPage"><p class="hubMessage"></p><nav class="hubTabs"></nav><section class="hubContent"></section></main>'), calls = [];
    const policy = { EnableMediaPlayback: true, EnableRemoteAccess: true, MaxActiveSessions: 3 };
    w.fetch = async (url, options) => {
        calls.push({ url, options });
        const data = url.includes('/security/verification?') ? { required: true } : url.endsWith('/dependencies') ? { items: [] } : url.includes('/users?') ? {
            items: [{ id: 'a', username: 'Alice', discordLinked: true, policy }, { id: 'b', username: 'Bob', policy }, { id: 'admin', username: 'Administrator', administrator: true, policy }], total: 3
        } : url.endsWith('/policy/preview') ? { users: ['a', 'b'].map(userId => ({ userId, before: policy, after: { ...policy, MaxActiveSessions: 5 } })), skippedAdmins: [] } : { revision: 0 };
        return { ok: true, status: 200, json: async () => ({ ok: true, data }) };
    };
    w.eval((await source(hub + 'workspace.js')).replace(/^import[^\r\n]*\r?\n/, 'const mountSecurityPanel = () => () => {};\n').replace('export function mountWorkspace', 'window.mountWorkspace = function'));
    w.mountWorkspace(w.document.querySelector('main'), { getUrl: path => 'https://example.test/' + path, accessToken: () => 'disposable-token' });
    await turn(); await turn();
    assert.equal([...w.document.querySelectorAll('button')].filter(button=>button.textContent==='Unlink Discord').length,1);
    await click(w,'Unlink Discord');
    assert(w.document.querySelector('dialog input[type=password]'),'Unlink must use the existing native confirmation/proof transport');
    assert(!calls.some(call=>call.url.endsWith('/commands/user.discord.unlink')));
    await click(w,'Cancel');
    const choices = w.document.querySelectorAll('.hubTable tbody input[type=checkbox]');
    assert.equal(choices.length, 3); assert(choices[2].disabled);
    const all=w.document.querySelector('.hubTable thead input[type=checkbox]');assert(all);all.checked=true;all.dispatchEvent(new w.Event('change'));assert(choices[0].checked&&choices[1].checked);assert(!choices[2].checked);assert.equal(choices[0].getAttribute('aria-label'),'Alice');
    for (const choice of [...choices].slice(0, 2)) { choice.checked = true; choice.dispatchEvent(new w.Event('change')); }
    await click(w, 'Edit selected access');
    const dialog = w.document.querySelector('dialog');
    const include = [...dialog.querySelectorAll('label')].find(label => label.textContent === 'Change Maximum number of simultaneous user sessions').querySelector('input');
    include.checked = true; include.dispatchEvent(new w.Event('change'));
    const sessions = dialog.querySelector('input[type=number]'); sessions.value = '5'; sessions.dispatchEvent(new w.Event('input', { bubbles: true }));
    await click(w, 'Preview');
    const body = JSON.parse(calls.find(call => call.url.endsWith('/policy/preview')).options.body);
    assert.deepEqual(body, { userIds: ['a', 'b'], managedFields: { MaxActiveSessions: 5 } });
    assert.equal(find(w, 'Apply reviewed changes').disabled, false);
    sessions.value = '6'; sessions.dispatchEvent(new w.Event('input', { bubbles: true }));
    assert(find(w, 'Apply reviewed changes').disabled);
    w.document.querySelector('main').dispatchEvent(new w.Event('viewhide'));
    assert.equal(w.document.querySelectorAll('dialog').length, 0);
    assert(!calls.some(call => call.url.endsWith('/commands/policy.apply')));
});
test('template paging preserves off-page defaults and explicit native-default choices', async t => {
    const w = environment(t), saved = '11111111-1111-1111-1111-111111111111', other = '22222222-2222-2222-2222-222222222222';
    await mountInviteScript(w);
    const panel = await w.AccountHubInvites.mount(w.document.querySelector('main'), { view: 'defaults', policy: { configured: false }, read: async path => path === 'invite-defaults' ? { defaultGroupId: saved } : path.startsWith('users?') ? { items: [], total: 0 } : path.startsWith('group-policy/') ? { items: [{ id: other, name: 'Other template' }], total: 101 } : { items: [] } });
    const template = w.document.querySelector('select');
    assert.equal(template.value, saved);
    await click(w, 'Next templates');
    assert.equal(template.value, saved);
    template.value = '';
    await click(w, 'Previous templates');
    assert.equal(template.value, '');
    panel.dispose();
});
test('Unconfigured Seerr greys dependent actions but retains local jobs and explains remediation', async t => {
    const calls = [];
    const { w } = await seerr(t, async path => { calls.push(path); return path === 'seerr/connection' ? { warnings: [], keyConfigured: false } : path.startsWith('users?') ? people : { items: [{ id: 'job', state: 'failed' }], total: 1, attention: 1 }; });
    for (const label of ['Test connection', 'Manage Seerr for Alice', 'Retry after review']) { assert(find(w, label).disabled); assert.match(find(w, label).title, /API key/); }
    assert(!find(w, 'Cancel follow-up').disabled);
    assert(!calls.some(p => p.startsWith('seerr/users')));
});
test('Seerr detail response epochs reject an older selection and directory links capture the reviewed native ID', async t => {
    const first = deferred(), calls = [];
    const { w } = await seerr(t, async (path, method, payload) => {
        calls.push({ path, payload });
        if (path === 'seerr/connection') return connection;
        if (path.startsWith('users?')) return people;
        if (path === 'users/a/seerr') return first.promise;
        if (path === 'users/b/seerr') return { linked: false };
        if (path.startsWith('seerr/users?')) return { items: [{ id: 12, jellyfinUserId: 'b', username: 'Upstream Bob' }] };
        if (path === 'workspace') return { revision: 4 };
        return { items: [], total: 0, attention: 0 };
    });
    find(w, 'Manage Seerr for Alice').click(); await click(w, 'Manage Seerr for Bob');
    first.resolve({ linked: false }); await turn();
    assert.match(w.document.querySelector('main').textContent, /Seerr for Bob/);
    assert(![...w.document.querySelectorAll('h3')].some(n => n.textContent === 'Seerr for Alice'));
    const link = find(w, 'Verify and link #12');
    find(w, 'Manage Seerr for Alice').click(); await turn();
    // Even a retained reference must never retarget Bob's reviewed upstream evidence to Alice.
    link.click(); await turn();
    const command = calls.find(c => c.path === 'seerr/commands/link');
    if (command) assert.equal(command.payload.payload.userId, 'b');
});
test('Aborting a pending Seerr mount prevents late content from returning', async t => {
    const w = environment(t), pending = deferred();
    w.eval((await source(hub + 'seerr-panel.mjs')).replaceAll('export async function ', 'async function ') + '\nwindow.mountSeerrPanel = mountSeerrPanel;');
    const signal = new w.AbortController(), root = w.document.querySelector('main');
    const mounted = w.mountSeerrPanel(root, { signal: signal.signal, request: () => pending.promise, make: tag => w.document.createElement(tag) });
    signal.abort(); pending.resolve(connection); await mounted;
    assert.equal(root.children.length, 0);
});
test('Group subviews reject late lists and permission controls have accessible labels', async t => {
    const w = environment(t), pending = deferred(); let lists = 0;
    w.eval((await source(hub + 'group-policy.mjs')).replaceAll('export function ', 'function ') + '\nwindow.mountGroupPolicy=mountGroupPolicy;');
    w.mountGroupPolicy(w.document.querySelector('main'), { request: async path => path.startsWith('group-policy/groups?') ? (++lists === 1 ? { items: [], total: 0 } : pending.promise) : { items: [], total: 0 } }); await turn();
    await click(w, 'Members and assignments'); find(w, 'Back to access templates').click(); await turn();
    await click(w, 'Search'); pending.resolve({ items: [{ name: 'Stale group', id: 'old' }], total: 1 }); await turn();
    assert(!w.document.body.textContent.includes('Stale group'));
    await click(w, 'Back to access templates'); await click(w, 'Create access template');
    for (const select of w.document.querySelectorAll('select')) {
        assert(select.labels[0]?.textContent.trim());
        select.focus();
        assert.equal(w.document.activeElement, select);
    }
});
test('Invite dashboard pages current results and exposes reservation reconciliation', async t => {
    const w = environment(t), calls = [];
    await mountInviteScript(w);
    const panel = await w.AccountHubInvites.mount(w.document.querySelector('main'), { view: 'dashboard', policy: { configured: true, settings: { profiles: [] } }, read: async path => {
        calls.push(path);
        if (path === 'invites?scope=current&skip=0&limit=25') return { items: Array.from({ length: 25 }, (_, id) => ({ id: String(id), status: 'active', expiresAt: Date.now() + 3600000 })), skip: 0, total: 26 };
        if (path === 'invites?scope=current&skip=25&limit=25') return { items: [{ id: 'last', status: 'active', expiresAt: Date.now() + 3600000 }], skip: 25, total: 26 };
        return { reservations: [{ id: 'reservation', userId: 'native', username: 'User', state: 'ready_to_enable' }] };
    }, write: async (path, payload, risk) => { calls.push({ path, payload, risk }); return {}; } });
    assert(!find(w, 'Next invitations').disabled); await click(w, 'Next invitations');
    assert(find(w, 'Next invitations').disabled); assert(!find(w, 'Previous invitations').disabled);
    await click(w, 'Details'); await click(w, 'Reconcile reservation (record verified completion; never create or enable)');
    assert(calls.some(c => c.path === 'invite-reservations/reservation/reconcile' && c.risk === 'Configuration'));
    assert.equal(w.document.querySelector('a[href$="/invitations"]')?.textContent, 'My invitations');
    assert(!find(w, 'Request invitation'));
    assert(!calls.some(path => path === 'invite-defaults' || typeof path === 'string' && path.startsWith('users?')));
    panel.dispose(); assert.equal(w.document.querySelector('main').children.length, 0);
});
test('Invite disposal erases retained one-time link and ignores late issuance', async t => {
    const w = environment(t), pending = deferred(), signal = new w.AbortController();
    await mountInviteScript(w);
    let count = 0;
    await w.AccountHubInvites.mount(w.document.querySelector('main'), { view: 'dashboard', policy: { configured: false }, signal: signal.signal,
        read: async path => path.startsWith('invites?scope=current') ? { items: [{ id: 'one', status: 'active' }], skip: 0, total: 1 } : { items: [], total: 0 },
        write: async () => ++count === 1 ? { oneTimeLink: '/invite#first' } : pending.promise });
    await click(w, 'Rotate link');
    const secret = w.document.querySelector('input[readonly]'); assert.match(secret.value, /#first/);
    find(w, 'Rotate link').click(); await turn(); assert.equal(secret.value, '');
    signal.abort(); pending.resolve({ oneTimeLink: '/invite#late' }); await turn();
    assert.equal(w.document.querySelector('main').children.length, 0);
});
nativeTest('private-syncplay: SyncPlay nested dialogs have unique names and navigation disposes every modal and retained secret', async t => {
    const w = environment(t, '<script src="https://example.test/PrivateSyncPlay/assets/ui.js"></script>');
    Object.defineProperty(w.document, 'currentScript', { value: w.document.querySelector('script'), configurable: true });
    w.eval(await source(sync + 'ui.js'));
    const ui = w.PrivateSyncPlayUI, first = ui.dialog('Parent'), second = ui.dialog('Confirm');
    first.dialog.showModal(); second.dialog.showModal(); const input = ui.field('Link', 'text', 'private-link', first.content);
    const ids = [...w.document.querySelectorAll('[id]')].map(n => n.id); assert.equal(new Set(ids).size, ids.length);
    for (const d of [first.dialog, second.dialog]) assert(w.document.getElementById(d.getAttribute('aria-labelledby')));
    const epoch = ui.navigationEpoch; w.dispatchEvent(new w.Event('hashchange'));
    assert.equal(w.document.querySelectorAll('dialog').length, 0); assert.equal(input.value, ''); assert(ui.navigationEpoch > epoch);
});
nativeTest('deletion-queue: Deletion Queue admin rejects late navigation responses and clears a retained API key', async t => {
    const w = environment(t, await source(dq + 'admin.html')), pending = deferred();
    w.ApiClient = { getUrl: path => path, ajax: () => pending.promise };
    w.eval(await source(dq + 'admin.js'));
    const key = w.document.getElementById('dqKey'), page = w.document.getElementById('deletionQueueAdmin'); key.value = 'unsaved-key';
    page.dispatchEvent(new w.Event('viewhide')); assert.equal(key.value, '');
    pending.resolve({ storageAvailable: true, seerr: { baseUrl: 'https://stale.example.test' } }); await turn();
    assert.equal(w.document.getElementById('dqUrl').value, ''); assert.equal(page.getAttribute('aria-busy'), 'false');
});
nativeTest('deletion-queue: a stale Seerr save reloads the saved URL, keeps the draft and does not resend the key', async t => {
    const w = environment(t, await source(dq + 'admin.html')), calls = [];
    let revision = 1;
    w.DeletionRequestsUI = { commandId: () => 'fixture-command' };
    w.ApiClient = { getUrl: path => path, ajax: async call => {
        calls.push(call.type);
        if (call.type === 'PATCH') {
            revision = 2;
            throw { status: 409, responseJSON: { code: 'RevisionChanged' } };
        }
        return { storageAvailable: true, policy: { defaultAuthority: 1, accounts: {} }, accounts: [],
            seerr: { revision, baseUrl: `https://saved-${revision}.example.test`, keyConfigured: true } };
    } };
    w.eval(await source(dq + 'admin.js')); await turn();
    const form = w.document.getElementById('dqConnection'), url = w.document.getElementById('dqUrl');
    const key = w.document.getElementById('dqKey');
    url.value = 'https://draft.example.test'; key.value = 'disposable-draft';
    const submit = () => form.dispatchEvent(new w.Event('submit', { cancelable: true }));
    submit(); await turn();
    const review = w.document.querySelector('[data-settings-review]');
    assert.match(review.textContent, /saved-2\.example\.test/);
    assert.equal(url.value, 'https://draft.example.test');
    assert.equal(key.value, '');
    submit(); await turn();
    assert.deepEqual(calls, ['GET', 'PATCH', 'GET']);
    [...review.querySelectorAll('button')].find(button => button.textContent === 'Keep my changes').click();
    assert.equal(url.value, 'https://draft.example.test');
    assert.equal(key.value, '');
    assert.deepEqual(calls, ['GET', 'PATCH', 'GET']);
});
nativeTest('deletion-queue: settings cannot be edited before their saved revisions load', async t => {
    const w = environment(t, await source(dq + 'admin.html')), delivery = deferred(), status = deferred();
    w.ApiClient = { getUrl: path => path, ajax: call => call.url.endsWith('/settings') ? delivery.promise : status.promise };
    w.eval(await source(dq + 'admin.js'));
    const d = w.document;
    const details = d.getElementById('dqDeliverySettings'), wait = d.getElementById('dqHubFallback');
    const submit = d.querySelector('#dqHubSettings button[type=submit]');
    const connection = d.getElementById('dqConnection'), permissions = d.getElementById('dqPolicy');
    assert(connection.inert);
    assert(permissions.inert);
    details.open = true;
    details.dispatchEvent(new w.Event('toggle'));
    assert(wait.disabled);
    assert(submit.disabled);
    status.resolve({ storageAvailable: true, policy: { revision: 7, defaultAuthority: 1, accounts: {} },
        accounts: [], seerr: { revision: 5, baseUrl: 'https://saved-seerr.invalid' } });
    delivery.resolve({ ok: true, data: {
        revision: 'saved-revision', hubIntegrationEnabled: true, publishAudit: false, deviceBell: true, hubFallbackAfterMinutes: 45
    } });
    await turn();
    assert.equal(wait.value, '45');
    assert(!wait.disabled);
    assert(!submit.disabled);
    assert.equal(d.getElementById('dqUrl').value, 'https://saved-seerr.invalid');
    assert.equal(d.getElementById('dqAuthority').value, '1');
    assert(!connection.inert);
    assert(!permissions.inert);
});
