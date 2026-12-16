import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
import { test } from 'node:test';
import assert from 'node:assert/strict';
const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const turn = () => new Promise(resolve => setImmediate(resolve));
test('Group page jump bounds read offsets and never issues a command', async () => {
    const calls = [];
    const h = await mount(async path => { calls.push(path); return { items: [], total: 125 }; });
    try {
        const doc = h.dom.window.document, pager = doc.querySelector('form'), jump = pager.querySelector('input');
        for (const value of ['0', '4', '1.5']) { jump.value = value; pager.dispatchEvent(new h.dom.window.Event('submit', { cancelable: true })); await turn(); }
        assert.equal(calls.length, 1);
        jump.value = '3'; pager.dispatchEvent(new h.dom.window.Event('submit', { cancelable: true })); await turn(); await turn();
        assert.equal(calls.at(-1), 'group-policy/groups?skip=100&limit=50');
        assert(calls.every(path => !path.includes('/commands/')));
        // A retained pager from the old page cannot navigate or issue requests.
        jump.value = '2'; pager.dispatchEvent(new h.dom.window.Event('submit', { cancelable: true })); await turn(); assert.equal(calls.length, 2);
    } finally { h.dom.window.close(); }
});
async function mount(request, options = {}) {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only', url: 'https://example.test/suite/web/' });
    dom.window.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    dom.window.HTMLDialogElement.prototype.close = function () { this.open = false; };
    const code = await readFile(new URL('../plugins/account-hub/src/AccountHub/Web/group-policy.mjs', import.meta.url), 'utf8');
    dom.window.eval(code.replaceAll('export function ', 'function ') + '\nwindow.mountGroupPolicy=mountGroupPolicy;');
    const signal = new dom.window.AbortController();
    dom.window.mountGroupPolicy(dom.window.document.querySelector('main'), { ...options, request, signal: signal.signal }); await turn(); await turn();
    const click = async text => { const b = [...dom.window.document.querySelectorAll('button')].find(n => n.textContent === text || n.getAttribute('aria-label') === text); assert(b, text); b.click(); await turn(); await turn(); };
    return { dom, signal, click };
}
test('Import uses the selected account only, excludes the owner and keeps the change in the draft', async () => {
    const reads = [], writes = [];
    const h = await mount(async (path, method) => {
        if (method && method !== 'GET') writes.push(path);
        if (path.startsWith('users?')) return { items: [
            { id: 'owner', username: 'Protected' }, { id: 'first', username: 'Member' },
            { id: 'second', username: 'Member <2>' }
        ], total: 3 };
        if (path.startsWith('group-policy/template-source/')) {
            reads.push(path);
            return { managedFields: { EnableRemoteAccess: false } };
        }
        return { items: [], total: 0 };
    }, { ownerId: 'owner' });
    try {
        const doc = h.dom.window.document;
        await h.click('Create access template');
        await h.click('Import from user');
        assert(!doc.querySelector('[aria-label="Import from Protected"]'));
        await h.click('Import from Member <2>');
        assert.deepEqual(reads, ['group-policy/template-source/second']);
        const access = [...doc.querySelectorAll('label')].find(n => n.textContent === 'Enable Remote Access');
        assert.equal(access.control.value, 'false');
        assert.deepEqual(writes, []);
    } finally { h.dom.window.close(); }
});
test('Template editor saves typed access, with no separate browser-side apply command', async () => {
    const calls = [];
    const h = await mount(async (path, method, payload, proof) => { calls.push({ path, method, payload, proof }); if (path === 'workspace') return { revision: 8 }; return { items: [], total: 0 }; });
    await h.click('Create access template');
    const doc = h.dom.window.document;
    assert.equal(doc.querySelectorAll('textarea').length, 0);
    for (const e of doc.querySelectorAll('input,select')) assert(doc.querySelector(`label[for="${e.id}"]`));
    const name = [...doc.querySelectorAll('label')].find(n => n.textContent === 'Template name'); doc.getElementById(name.htmlFor).value = '<script>literal</script>';
    const field = [...doc.querySelectorAll('label')].find(n => n.textContent === 'Enable Remote Access'); doc.getElementById(field.htmlFor).value = 'false';
    await h.click('Save access template');
    const write = calls.find(c => c.path.includes('/commands/'));
    assert.equal(write.path, 'group-policy/commands/group.save'); assert.equal(write.proof, true);
    assert.deepEqual(Object.keys(write.payload.payload.managedFields), ['EnableRemoteAccess']);
    assert.equal(write.payload.payload.managedFields.EnableRemoteAccess, false);
    assert.equal(calls.filter(c => c.path.endsWith('/apply')).length, 0); h.dom.window.close();
});
test('group library intent uses native names and preserves unavailable IDs without accepting free-form identifiers', async t => {
    const calls = [], h = await mount(async (path, method, payload) => {
        calls.push({ path, method, payload }); if (path === 'workspace') return { revision: 8 };
        return { items: [{ id: 'group-a', name: 'Family', revision: 1, policyJson: JSON.stringify({ EnabledFolders: ['missing', 'movies'] }) }], total: 1 };
    }, { readLibraries: async () => [{ Id: 'movies', Name: 'Movies' }, { Id: 'shows', Name: '<Series>' }] });
    t.after(() => h.dom.window.close()); await h.click('Edit Family');
    const doc = h.dom.window.document, labels = [...doc.querySelectorAll('dialog label')];
    const movies = doc.getElementById(labels.find(label => label.textContent === 'Movies').htmlFor), shows = doc.getElementById(labels.find(label => label.textContent === '<Series>').htmlFor);
    assert(movies.checked); movies.click(); shows.click(); await h.click('Save access template');
    assert.deepEqual(Array.from(calls.find(call => call.path.includes('/commands/')).payload.payload.managedFields.EnabledFolders), ['missing', 'shows']);
});
test('navigating away aborts the pending template lifetime and detached controls cannot resubmit', async t => {
    let finish, writes = 0, commandSignal;
    const pending = new Promise(resolve => { finish = resolve; });
    const h = await mount(async (path, method, payload, proof, signal) => {
        if (path === 'workspace') return { revision: 8 };
        if (path.includes('/commands/')) { writes++; commandSignal = signal; return pending; }
        return { items: [], total: 0 };
    });
    t.after(() => h.dom.window.close()); await h.click('Create access template');
    const doc = h.dom.window.document, modal = doc.querySelector('dialog');
    const name = [...modal.querySelectorAll('label')].find(n => n.textContent === 'Template name'); doc.getElementById(name.htmlFor).value = 'Synthetic';
    const save = [...modal.querySelectorAll('button')].find(n => n.textContent === 'Save access template');
    save.click(); await turn(); await turn(); assert.equal(writes, 1);
    modal.dispatchEvent(new h.dom.window.Event('cancel', { cancelable: true })); await turn();
    assert.equal(commandSignal.aborted, false, 'Escape cannot dismiss an in-flight template save');
    h.signal.abort();
    assert.equal(commandSignal.aborted, true); assert.equal(doc.querySelector('dialog'), null);
    save.click(); finish({ status: 'accepted' }); await turn(); await turn();
    assert.equal(writes, 1);
    assert(!doc.body.textContent.includes('Per-user outcomes'), 'A late result must not replace the current list');
});
test('Bulk reconciliation requires reviewed revision targets and excludes administrators in member selection', async () => {
    const calls = [], view = { userId: 'member', revision: 4, groupRevision: 7, current: { MaxActiveSessions: 1 }, desired: { MaxActiveSessions: 2 }, changedFields: ['MaxActiveSessions'] };
    const h = await mount(async (path, method, payload, proof) => {
        calls.push({ path, method, payload, proof });
        if (path.startsWith('users?')) return { total: 2, items: [{ id: 'member', username: 'Member' }, { id: 'admin', username: 'Admin', administrator: true }] };
        if (path === 'group-policy/preview') return [view]; if (path === 'workspace') return { revision: 10 };
        if (path.endsWith('/apply')) return { outcomes: [{ userId: 'member', status: 'applied' }] };
        return { total: 0, items: [] };
    });
    await h.click('Members and assignments');
    const inputs = h.dom.window.document.querySelectorAll('input[type=checkbox]'); assert.equal(inputs[1].disabled, true);
    inputs[0].checked = true; inputs[0].dispatchEvent(new h.dom.window.Event('change'));
    await h.click('Dry run selected policy'); assert(!calls.some(c => c.path.includes('/commands/')));
    assert.match(h.dom.window.document.body.textContent, /1 → 2/);
    await h.click('Confirm apply for reviewed users');
    const apply = calls.find(c => c.path.endsWith('/commands/apply')); assert(apply.proof);
    assert.equal(apply.payload.payload.targets[0].revision, 4); assert.equal(apply.payload.payload.targets[0].groupRevision, 7);
    h.signal.abort(); assert.equal(h.dom.window.document.querySelector('main>div').children.length, 0); h.dom.window.close();
});

test('Member selection checkboxes retain complete native checked, labeled and disabled structure', async t => {
    const calls = [];
    const h = await mount(async (path, method, payload) => {
        calls.push({ path, method, payload });
        return path.startsWith('users?') ? { total: 2, items: [{ id: 'member', username: 'Member' }, { id: 'admin', username: 'Admin', administrator: true }] } : { total: 0, items: [] };
    });
    t.after(() => h.dom.window.close()); await h.click('Members and assignments');
    const inputs = [...h.dom.window.document.querySelectorAll('input[type=checkbox]')]; assert.equal(inputs.length, 2);
    for (const input of inputs) {
        assert(input.matches('.checkboxContainer > .emby-checkbox-label > .emby-checkbox'));
        assert.equal(input.classList.contains('emby-input'), false);
        assert.equal(input.getAttribute('is'), 'emby-checkbox'); assert.equal(input.getAttribute('data-embycheckbox'), 'true');
        const label = input.labels[0]; assert.equal(label.htmlFor, input.id);
        assert.match(label.querySelector('.checkboxLabel').textContent, /^Select (Member|Admin)$/);
        assert(input.nextElementSibling.matches('.checkboxLabel'));
        const outline = input.nextElementSibling.nextElementSibling; assert(outline.matches('.checkboxOutline')); assert.equal(outline.getAttribute('aria-hidden'), 'true');
        assert(outline.querySelector('.material-icons.checkboxIcon.checkboxIcon-checked.check'));
        assert(outline.querySelector('.material-icons.checkboxIcon.checkboxIcon-unchecked'));
    }
    inputs[0].labels[0].click(); assert.equal(inputs[0].checked, true);
    assert.equal(inputs[1].disabled, true); inputs[1].labels[0].click(); assert.equal(inputs[1].checked, false);
    await h.click('Dry run selected policy');
    assert.deepEqual(Array.from(calls.find(c => c.path === 'group-policy/preview').payload.targets, x => x.userId), ['member']);
});

async function mutationFixture(t, reply) {
    const userId = '10000000-0000-4000-8000-000000000001', groupId = '10000000-0000-4000-8000-000000000002', snapshotId = '10000000-0000-4000-8000-000000000003';
    const calls = [], group = { id: groupId, name: 'Reviewed group', description: '', revision: 1, policyJson: '{}' };
    const view = { userId, revision: 1, groupRevision: 1, groupId, current: { MaxActiveSessions: 2 }, desired: { MaxActiveSessions: 3 }, changedFields: ['MaxActiveSessions'], overrides: {} };
    const h = await mount(async (path, method, body, proof) => {
        if (path.includes('/commands/')) { calls.push({ path, body, proof }); return await reply(calls.at(-1)); }
        if (path === 'workspace') return { revision: calls.length };
        if (path.startsWith('group-policy/groups')) return { items: [group], total: 1 };
        if (path.startsWith('users?')) return { items: [{ id: userId, username: 'Member' }], total: 1 };
        if (path.endsWith('/drift')) return view;
        if (path.includes('/snapshots?')) return { items: [{ id: snapshotId, createdAt: 0, outcome: 'applied', beforeJson: '{"MaxActiveSessions":1}' }], total: 1 };
        if (path === 'group-policy/preview') return [view];
        throw Error('Unexpected fixture read: ' + path);
    });
    t.after(() => h.dom.window.close());
    async function prepare(operation) {
        if (operation === 'group.save') { await h.click('Edit Reviewed group'); return 'Save access template'; }
        if (operation === 'group.delete') return 'Delete unused Reviewed group';
        await h.click('Members and assignments'); await h.click('View access for Member');
        if (operation === 'assign') return 'Save assignment and override intent';
        if (operation === 'rollback') {
            const saved = [...h.dom.window.document.querySelectorAll('button')].find(b => b.textContent.endsWith(' — applied')); saved.click(); await turn(); await turn();
            return 'Confirm rollback';
        }
        await h.click(operation === 'apply' ? 'Dry run reconciliation' : 'Dry run reset');
        return 'Confirm ' + operation + ' for reviewed users';
    }
    return { ...h, calls, prepare, userId };
}

for (const operation of ['group.save', 'group.delete', 'assign', 'apply', 'reset', 'rollback']) {
    test(operation + ' deduplicates pending command/proof requests and consumes a lost-response review', async t => {
        let reject;
        const pending = new Promise((_, fail) => { reject = fail; });
        const h = await mutationFixture(t, () => pending), action = await h.prepare(operation);
        const control = [...h.dom.window.document.querySelectorAll('button')].find(b => b.textContent === action || b.getAttribute('aria-label') === action);
        control.click(); control.click(); await turn(); await turn();
        assert.equal(h.calls.length, 1); assert.equal(h.calls[0].proof, true);
        const commandId = h.calls[0].body.commandId;
        reject(Error('Response lost after possible native commit')); await turn(); await turn();
        assert.match(h.dom.window.document.body.textContent, /completion is not confirmed/);
        assert(h.dom.window.document.body.textContent.includes(commandId));
        control.click(); await turn(); await turn(); assert.equal(h.calls.length, 1);
        assert.equal(control.isConnected, false);
    });

    test(operation + ' displays durable unknown results without silently navigating to success', async t => {
        const h = await mutationFixture(t, () => ({ status: 'unknown', remediationPending: true }));
        await h.click(await h.prepare(operation));
        assert.equal(h.calls.length, 1);
        assert.match(h.dom.window.document.body.textContent, /Operation needs review/);
        assert.match(h.dom.window.document.body.textContent, /not automatically repeated/);
        if (operation === 'group.save') await h.click('Close');
        await h.click('Back to access templates');
        assert.equal(h.calls.length, 1); assert(h.dom.window.document.body.textContent.includes(h.calls[0].body.commandId));
    });
}

test('uncertain rollback allows read-only inspection and a separately reviewed new action, never automatic resend', async t => {
    const h = await mutationFixture(t, () => ({ status: 'unknown', remediationPending: true }));
    await h.click(await h.prepare('rollback'));
    await h.click('Inspect current drift for ' + h.userId); assert.equal(h.calls.length, 1);
    const saved = [...h.dom.window.document.querySelectorAll('button')].find(b => b.textContent.endsWith(' — applied')); saved.click(); await turn(); await turn();
    assert.equal(h.calls.length, 1); await h.click('Confirm rollback'); assert.equal(h.calls.length, 2);
    assert.notEqual(h.calls[0].body.commandId, h.calls[1].body.commandId);
});

test('navigation and disposal while a command is pending cannot restore an old outcome or dispatch detached controls', async t => {
    let release;
    const pending = new Promise(resolve => { release = resolve; });
    const h = await mutationFixture(t, () => pending); const label = await h.prepare('rollback');
    const control = [...h.dom.window.document.querySelectorAll('button')].find(b => b.textContent === label);
    control.click(); await turn(); await h.click('Cancel'); const expected = h.dom.window.document.querySelector('main').innerHTML;
    release({ status: 'unknown', remediationPending: true }); await turn(); await turn();
    assert.equal(h.dom.window.document.querySelector('main').innerHTML, expected);
    control.click(); await turn(); assert.equal(h.calls.length, 1);
    h.signal.abort(); control.click(); await turn(); assert.equal(h.calls.length, 1);
});
