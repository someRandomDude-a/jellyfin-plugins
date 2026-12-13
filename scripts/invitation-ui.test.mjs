import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
import { webcrypto } from 'node:crypto';
import test from 'node:test';
import assert from 'node:assert/strict';
const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const source = await readFile(new URL('../plugins/account-hub/src/AccountHub/Web/invite-personal.mjs', import.meta.url), 'utf8');
const liveSource = await readFile(new URL('../plugins/account-hub/src/AccountHub/Web/invite-live.mjs', import.meta.url), 'utf8');
const navigation = await readFile(new URL('../plugins/account-hub/src/AccountHub/Web/invite-navigation.js', import.meta.url), 'utf8');
const adminScript = await readFile(new URL('../plugins/account-hub/src/AccountHub/Web/invite-admin.js', import.meta.url), 'utf8');
function mount(w, { hidden = false } = {}) {
    w.HTMLDialogElement.prototype.showModal = function () { this.setAttribute('open', ''); };
    w.HTMLDialogElement.prototype.close = function () { this.removeAttribute('open'); };
    w.TextDecoder = TextDecoder;
    Object.defineProperty(w.document, 'hidden', {value:hidden, writable:true});
    const fetch = w.fetch;
    let stream, reads = 0;
    w.fetch = (url, options) => {
        if (!String(url).endsWith('/live')) { reads += Number(options.method === 'GET'); return fetch(url, options); }
        const body = new ReadableStream({start(controller) {
            stream = controller;
            options.signal.addEventListener('abort', () => controller.close(), {once:true});
        }});
        return Promise.resolve({ok:true, body});
    };
    w.eval(liveSource.replaceAll('export function', 'function') + '\n' +
        source.slice(source.indexOf('\n') + 1).replace('export function', 'function'));
    return {
        invalidate: () => stream.enqueue(new TextEncoder().encode('data: changed\n\n')),
        reads: () => reads
    };
}
const turn = () => new Promise(resolve => setImmediate(resolve));
async function settle(predicate) { for (let i = 0; i < 200; i++) { if (predicate()) return; await turn(); } assert.fail('UI did not settle'); }
test('ordinary user invitation creation on HTTP sends bounded intent and keeps the link if the refresh fails', async () => {
    const dom = new JSDOM('<base href="http://example.test/suite/AccountHub/"><main id="personal-invitations"><p role="status"></p></main>', { runScripts: 'outside-only', url: 'http://example.test/suite/AccountHub/invitations' });
    const w = dom.window, calls = [], userId = webcrypto.randomUUID(), profileId = webcrypto.randomUUID();
    w.localStorage.setItem('jellyfin_credentials', JSON.stringify({ Servers: [{ ManualAddress: 'http://example.test/suite', AccessToken: 'native-only' }] }));
    Object.defineProperty(w.crypto, 'randomUUID', { value: undefined });
    let release, created = false;
    w.fetch = async (url, options) => {
        calls.push({ url: String(url), options });
        if (options.method === 'POST') {
            await new Promise(resolve => { release = resolve; });
            created = true;
        } else if (created) throw new TypeError('Connection interrupted');
        const data = String(url).endsWith('/options') ? { userId, effective: { allowed: true, administrator: false }, revision: 7, profile: { id: profileId, name: 'Assigned', minUses: 1, maxUses: 2, defaultUses: 1, minExpiryMinutes: 15, maxExpiryMinutes: 60, defaultExpiryMinutes: 30 } } : options.method === 'POST' ? { result: { status: 'active' }, oneTimeLink: '/suite/AccountHub/invite#token=' + 'x'.repeat(43) } : { items: [] };
        return { ok: true, json: async () => ({ ok: true, data }) };
    };
    try {
        mount(w);
        await settle(() => [...w.document.querySelectorAll('button')].some(b => b.textContent === 'Create invitation'));
        assert.equal(w.document.querySelector('dialog select'), null);
        assert(![...w.document.querySelectorAll('button')].some(b => b.textContent === 'Pending approvals'));
        const create = [...w.document.querySelectorAll('button')].find(b => b.textContent === 'Create invitation'); create.click(); create.click();
        await settle(() => release);
        const writes = calls.filter(c => c.options.method === 'POST'); assert.equal(writes.length, 1);
        const body = JSON.parse(writes[0].options.body); assert.equal(body.revision, 7); assert.equal(body.uses, 1); assert.equal(body.expiresInMinutes, 30); assert(!Object.hasOwn(body, 'profileId'));
        assert.match(body.commandId, /^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/);
        assert.equal(writes[0].options.credentials, 'omit'); assert(writes[0].options.headers.Authorization.includes('native-only'));
        release(); await settle(() => /Connection interrupted/.test(w.document.querySelector('dialog [role=status]').textContent));
        assert(w.document.querySelector('[data-issued]').value.endsWith('x'.repeat(43)));
        w.dispatchEvent(new w.Event('pagehide')); assert(!w.document.querySelector('[data-issued]'));
        assert(!JSON.stringify(Object.values(w.localStorage)).includes('x'.repeat(43)));
    } finally { dom.window.close(); }
});
test('My invitations reveals an approved link on first open, offers copy selection, and clears it on close', async () => {
    const dom = new JSDOM('<base href="http://example.test/AccountHub/"><main id="personal-invitations"></main>', {
        runScripts: 'outside-only', url: 'http://example.test/AccountHub/invitations'
    });
    const w = dom.window, id = webcrypto.randomUUID();
    w.ApiClient = { serverAddress: () => 'http://example.test', accessToken: () => 'requester' };
    const link = '/AccountHub/invite#token=' + 'x'.repeat(43);
    let reveals = 0;
    w.fetch = async (url, options) => {
        let data = { items: [{ id, status: 'active', expiresAt: reveals ? Date.now() + 60000 : null, reservedUses: 0, maxUses: 1, linkReady: reveals === 0 }] };
        if (String(url).endsWith('/options')) data = { effective: { allowed: false } };
        if (options.method === 'POST') {
            assert(String(url).endsWith(`/self/invites/${id}/link/view`));
            reveals++;
            data = { oneTimeLink: link };
        }
        return { ok: true, json: async () => ({ ok: true, data }) };
    };
    const find = label => [...w.document.querySelectorAll('dialog button')].find(button =>
        (button.getAttribute('aria-label') || button.textContent) === label);
    try {
        const live = mount(w, { hidden: true });
        await settle(() => w.document.querySelector('.hubInviteRow') && !w.document.querySelector('dialog[aria-busy]'));
        assert.equal(reveals, 0);
        w.document.hidden = false;
        w.document.dispatchEvent(new w.Event('visibilitychange'));
        await settle(() => find('Copy link'));
        assert.equal(reveals, 1);
        assert.equal(find('View link'), undefined);
        let visible = w.document.querySelector('[data-issued]');
        find('Copy link').click();
        assert.equal(visible.selectionEnd - visible.selectionStart, visible.value.length);
        assert(visible.value.endsWith(link));
        await settle(() => !w.document.querySelector('dialog[aria-busy]'));
        assert.match(w.document.querySelector('.hubInviteMeta').textContent, /Expires/);
        const reads = live.reads();
        live.invalidate();
        await settle(() => live.reads() >= reads + 2 && !w.document.querySelector('dialog[aria-busy]'));
        assert.equal(reveals, 1);
        assert.equal(find('Refresh'), undefined);
        visible = w.document.querySelector('[data-issued]');
        assert(visible.value.endsWith(link));
        find('Close').click();
        assert.equal(w.document.querySelector('dialog'), null);
        assert.equal(visible.value, '');
    } finally { dom.window.close(); }
});
test('native session switch clears issued credentials and prevents further writes', async () => {
    const dom = new JSDOM('<base href="https://example.test/suite/AccountHub/"><main id="personal-invitations"><p role="status"></p></main>', { runScripts: 'outside-only', url: 'https://example.test/suite/AccountHub/invitations' });
    const w = dom.window; let writes = 0;
    w.localStorage.setItem('jellyfin_credentials', JSON.stringify({ Servers: [{ ManualAddress: 'https://example.test/suite', AccessToken: 'first-session' }] }));
    w.fetch = async (url, options) => { if (options.method === 'POST') writes++; return { ok: true, json: async () => ({ ok: true, data: String(url).endsWith('/options') ? { userId: webcrypto.randomUUID(), effective: { allowed: false } } : { items: [] } }) }; };
    try {
        mount(w); await settle(() => [...w.document.querySelectorAll('h3')].some(h => h.textContent === 'Your invitations'));
        w.localStorage.clear(); w.dispatchEvent(new w.Event('storage')); await turn();
        assert.equal(writes, 0);
        assert.equal(w.document.querySelector('dialog'), null);
    } finally { dom.window.close(); }
});

test('notification signup link binds the inbox row and clears its only display on session change', async () => {
    const dom = new JSDOM('<button>View link once</button>', { runScripts: 'outside-only', url: 'https://example.test/suite/web/index.html#/home' });
    const w = dom.window, deliveryId = webcrypto.randomUUID(), notificationId = webcrypto.randomUUID();
    const secret = 'x'.repeat(43), calls = [];
    let session = 'requester-session';
    w.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    w.HTMLDialogElement.prototype.close = function () { this.open = false; };
    w.fetch = async (url, options) => {
        calls.push({ url: String(url), options });
        return { ok: true, json: async () => ({ ok: true, data: { oneTimeLink: `/suite/AccountHub/invite#token=${secret}` } }) };
    };
    try {
        w.eval(adminScript);
        const anchor = { opener: w.document.querySelector('button'), x: 12, y: 24 };
        assert.equal(await w.AccountHubInvites.notificationLink(new URL('https://example.test/suite/AccountHub/'), {
            deliveryId, notificationId, anchor, client: { accessToken: () => session }
        }), true);
        assert.equal(calls.length, 1);
        assert(calls[0].url.endsWith(`/self/invites/inbox/${deliveryId}/view`));
        assert.equal(calls[0].options.method, 'POST');
        assert.equal(calls[0].options.cache, 'no-store');
        assert.deepEqual(JSON.parse(calls[0].options.body), { notificationId });
        const visible = w.document.querySelector('dialog input[readonly]');
        assert(visible.value.endsWith(secret));
        session = 'another-session'; w.dispatchEvent(new w.Event('storage'));
        assert.equal(visible.value, '');
        assert.equal(w.document.querySelector('dialog'), null);
        assert.equal(w.localStorage.length, 0);
    } finally { dom.window.close(); }
});

test('administrator modal reads pending-only and approves once with native proof; never displays the returned credential', async () => {
    const dom = new JSDOM('<base href="https://example.test/suite/AccountHub/"><main id="personal-invitations"></main>', {
        runScripts: 'outside-only', url: 'https://example.test/suite/AccountHub/invitations'
    });
    const w = dom.window, calls = [], userId = webcrypto.randomUUID(), id = webcrypto.randomUUID();
    w.ApiClient = { serverAddress: () => 'https://example.test/suite', accessToken: () => 'native-admin' };
    let approved = false;
    w.fetch = async (url, options) => {
        const path = new URL(url).pathname;
        calls.push({path, options});
        let data = {items:[]};
        if (path.endsWith('/options')) data = {administrator:true, userId, revision:12};
        if (path.endsWith('/verification')) data = {required:true};
        if (path.endsWith('/invites/pending') && !approved) data = {items:[{id,status:'pending_approval',createdByName:'<img src=x>',maxUses:1}]};
        if (options.method === 'POST') {
            approved = true;
            data = {result:{status:'active'},oneTimeLink:'/suite/AccountHub/invite#token='+'x'.repeat(43)};
        }
        return {ok:true,json:async()=>({ok:true,data})};
    };
    const find = name => [...w.document.querySelectorAll('dialog button')].find(b => (b.getAttribute('aria-label') ?? b.textContent) === name && !b.disabled);
    try {
        mount(w);
        await settle(() => find('Pending approvals'));
        assert(!calls.some(c => c.path.endsWith('/invites/pending')));
        find('Pending approvals').click();
        await settle(() => find('Approve'));
        assert.equal(w.document.querySelector('dialog img'), null);
        find('Approve').click();
        await settle(() => find('Confirm approval'));
        const proof = w.document.querySelector('dialog input[type=password]');
        proof.value = 'synthetic-proof';
        const commit = find('Confirm approval'); commit.click(); commit.click();
        await settle(() => approved && /Invitation approved/.test(w.document.querySelector('dialog [role=status]').textContent));
        const writes = calls.filter(c => c.options.method === 'POST');
        assert.equal(writes.length, 1);
        assert(writes[0].path.endsWith('/invites/' + id + '/approve'));
        const payload = JSON.parse(writes[0].options.body);
        assert.equal(payload.revision,12); assert.equal(payload.stepUp.code,'synthetic-proof');
        assert.equal(proof.value,''); assert.equal(w.document.querySelector('[data-issued]'),null);
    } finally { dom.window.close(); }
});

for (const reason of ['', 'Try again next week.']) test(`denial confirms once ${reason ? 'with' : 'without'} an optional reason`, async () => {
    await decisionFixture(async ({w, find, writes}) => {
        find('Deny').click();
        await settle(() => find('Deny invitation'));
        assert.equal(writes.length, 0);
        const draft = w.document.querySelector('textarea');
        assert.equal(draft.maxLength, 500);
        draft.value = reason;
        const submit = find('Deny invitation');
        submit.click(); submit.click();
        await settle(() => /Invitation denied/.test(w.document.querySelector('dialog [role=status]').textContent));
        assert.equal(writes.length, 1);
        assert(writes[0].path.endsWith('/deny'));
        assert.equal(writes[0].body.reason, reason || undefined);
        assert.equal(draft.value, '');
        assert.equal(w.document.querySelector('[data-issued]'), null);
    });
});

test('approval without configured proof reconciles a committed write after a lost response', async () => {
    await decisionFixture(async ({w, find, writes, live}) => {
        const approve = find('Approve'); approve.click(); approve.click();
        await settle(() => /Invitation approved/.test(w.document.querySelector('dialog [role=status]').textContent));
        const reads = live.reads();
        live.invalidate();
        await settle(() => live.reads() >= reads + 2 && !w.document.querySelector('dialog[aria-busy]'));
        assert.match(w.document.querySelector('dialog [role=status]').textContent, /Invitation approved/);
        assert.equal(w.document.querySelector('input[type=password]'), null);
        assert.equal(find('Approve'), undefined);
        assert.equal(find('Refresh'), undefined);
        assert.equal(writes.length, 1);
        assert(writes[0].path.endsWith('/approve'));
        assert.equal(writes[0].body.stepUp, undefined);
    }, true);
});

test('only an outside gesture dismisses the dialog, clears the denial draft and restores focus', async () => {
    await decisionFixture(async ({w, find, writes}) => {
        find('Deny').click();
        await settle(() => find('Deny invitation'));
        const opener = find('Deny');
        const dialog = w.document.querySelector('.hubInviteSmallDialog'), draft = dialog.querySelector('textarea');
        draft.value = 'Unused reason';
        dialog.getBoundingClientRect = () => ({left:10, top:10, right:100, bottom:100});
        const dispatch = (type, x, y) => dialog.dispatchEvent(new w.MouseEvent(type, {bubbles:true,clientX:x,clientY:y,button:0}));
        dispatch('pointerdown',20,20); dispatch('click',0,0);
        assert(dialog.isConnected);
        dispatch('pointerdown',0,0); dispatch('click',0,0);
        assert(!dialog.isConnected);
        assert.equal(draft.value,''); assert.equal(writes.length,0);
        assert.equal(w.document.activeElement,opener);
    });
});

async function decisionFixture(check, failFirst = false) {
    const dom = new JSDOM('<base href="https://example.test/suite/AccountHub/"><main id="personal-invitations"></main>',
        { runScripts:'outside-only', url:'https://example.test/suite/AccountHub/invitations' });
    const w = dom.window, writes = [], id = webcrypto.randomUUID();
    w.ApiClient = { serverAddress: () => 'https://example.test/suite', accessToken: () => 'native-admin' };
    let decided = false;
    w.fetch = async (url, options) => {
        const path = new URL(url).pathname;
        let data = {items:[]};
        if (path.endsWith('/options')) data = {administrator:true,revision:12};
        if (path.endsWith('/verification')) data = {required:false};
        if (path.endsWith('/pending') && !decided) data = {items:[{id,status:'pending_approval',maxUses:1}]};
        if (path.endsWith('/invites/' + id)) data = {invitation:{id,status:decided ? 'active' : 'pending_approval'}};
        if (options.method === 'POST') {
            writes.push({path,body:JSON.parse(options.body)});
            decided = true;
            if (failFirst && writes.length === 1) throw new w.TypeError('Disconnected');
            data = { oneTimeLink:null };
        }
        return {ok:true,json:async()=>({ok:true,data})};
    };
    const find = name => [...w.document.querySelectorAll('dialog button')].find(b => (b.getAttribute('aria-label') ?? b.textContent) === name && !b.disabled);
    try {
        const live = mount(w);
        await settle(() => find('Pending approvals') && !w.document.querySelector('dialog[aria-busy]'));
        find('Pending approvals').click();
        await settle(() => find('Approve'));
        await check({w,find,writes,live});
    } finally { w.close(); }
}

test('native profile menu inserts one accessible item without replacing native commands or using the legacy drawer', async () => {
    const dom = new JSDOM('<button aria-controls="app-user-menu">Profile</button><div class="mainDrawer-scrollContainer"></div>',
        {runScripts:'outside-only',url:'https://example.test/suite/web/'});
    const w = dom.window, launcher = w.document.querySelector('button');
    Object.defineProperty(w.document,'currentScript',{value:{src:'https://example.test/suite/AccountHub/assets/invite-navigation.js'}});
    try {
        w.eval(navigation);
        launcher.click();
        const portal = w.document.createElement('div'); portal.id = 'app-user-menu';
        portal.innerHTML = '<ul role="menu"><a href="#/mypreferencesmenu" role="menuitem">Settings</a><li role="menuitem">Sign Out</li></ul>';
        const settings = portal.querySelector('a');
        w.document.body.append(portal);
        await settle(() => portal.querySelector('[data-account-hub-invitations]'));
        launcher.click();
        assert.equal(portal.querySelectorAll('[data-account-hub-invitations]').length,1);
        assert.equal(portal.querySelector('a'),settings);
        assert.equal(settings.nextElementSibling.getAttribute('aria-haspopup'),'dialog');
        assert.equal(portal.querySelector('li').textContent,'Sign Out');
        assert.equal(w.document.querySelector('.mainDrawer-scrollContainer').children.length,0);
    } finally { dom.window.close(); }
});
