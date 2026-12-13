import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const source = await readFile(new URL('../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/arr-connections.js', import.meta.url), 'utf8');
const workspace = await readFile(new URL('../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/workspace.js', import.meta.url), 'utf8');
const canvas = await readFile(new URL('../plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js', import.meta.url), 'utf8');
const turn = async () => { for (let i = 0; i < 6; i++) await new Promise(resolve => setImmediate(resolve)); };
const deferred = () => { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; };
async function setup(t, respond) {
    const dom = new JSDOM('<main id="deletionQueueAdmin"><div data-arr-connections></div><div data-connection-exchange></div></main>', { url: 'http://native.test/web/', runScripts: 'outside-only' });
    t.after(() => dom.window.close());
    const w = dom.window, calls = []; let token = 'session-a';
    w.ApiClient = {
        accessToken: () => token, getUrl: path => path,
        ajax: async options => {
            const call = { method: options.type, path: options.url, body: options.data ? JSON.parse(options.data) : undefined }; calls.push(call);
            const override = await respond?.(call);
            return override ?? { revision: 2, baseUrl: 'https://arr.example.test', keyConfigured: true, effectsEnabled: false };
        }
    };
    Object.defineProperty(w.crypto, 'randomUUID', { value: undefined });
    w.eval(workspace); w.eval(canvas); w.eval(source); await turn();
    return { w, calls, switchAccount: () => { token = 'session-b'; } };
}
const section = (w, source = 'radarr') => w.document.querySelector('#dq-arr-' + source + '-url').closest('section');
const button = (root, text) => [...root.querySelectorAll('button')].find(b => b.textContent === text);

test('explicit per-provider mapping rows round-trip in the revision-bound payload without guessing defaults', async t => {
    const { w, calls } = await setup(t, call => call.method === 'GET' && call.path.endsWith('/sonarr')
        ? { revision: 4, baseUrl: 'https://arr.example.test', keyConfigured: true, pathMappings: [{ version: 1, arrPath: '/series', jellyfinPath: '/native-tv' }] }
        : undefined);
    const radarr = section(w), sonarr = section(w, 'sonarr');
    assert.equal(radarr.querySelector('.dq-path-mappings').open, false);
    radarr.querySelector('.dq-path-mappings').open = true;
    assert.equal(radarr.querySelectorAll('[data-mapping]').length, 0);
    assert.equal(sonarr.querySelector('[data-mapping=arr]').value, '/series');
    button(radarr, 'Add path mapping').click();
    radarr.querySelector('[data-mapping=arr]').value = '/movies';
    radarr.querySelector('[data-mapping=jellyfin]').value = '/native-movies';
    radarr.querySelector('form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    assert.deepEqual(calls.find(c => c.method === 'PUT').body.connection.pathMappings,
        [{ version: 1, arrPath: '/movies', jellyfinPath: '/native-movies' }]);
    assert.equal(calls.find(c => c.method === 'PUT').body.connection.effectsEnabled, false);
    assert(!calls.some(c => c.method === 'PUT' && c.path.endsWith('/sonarr')));
});

test('connection JSON adds only local path drafts and rejects credentials without changing either provider', async t => {
    const { w, calls } = await setup(t);
    const page = w.document.querySelector('main');
    page.dispatchEvent(new w.CustomEvent('dq-section', { detail: { section: 'connections' } }));
    const exchange = page.querySelector('.dq-json-exchange');
    exchange.open = true;
    const input = exchange.querySelector('textarea');
    const document = { version: 1, format: 'deletion-requests-path-mappings', provider: 'radarr',
        pathMappings: [{ arrPath: '/provider/movies', jellyfinPath: '/jellyfin/movies' }] };
    input.value = JSON.stringify({ ...document, apiKey: 'fixture-do-not-import', effectsEnabled: true });
    button(exchange, 'Add mappings to draft').click(); await turn();
    assert.equal(section(w).querySelectorAll('.dq-path-row').length, 0);
    input.value = JSON.stringify(document);
    button(exchange, 'Add mappings to draft').click(); await turn();
    assert.equal(section(w).querySelector('[data-mapping=arr]').value, '/provider/movies');
    assert.equal(section(w, 'sonarr').querySelectorAll('.dq-path-row').length, 0);
    assert.equal(section(w).querySelector('input[type=checkbox]').checked, false);
    assert(calls.every(call => call.method === 'GET'));
    page.dispatchEvent(new w.CustomEvent('dq-section', { detail: { section: 'overview' } }));
    assert.equal(input.value, '');
});

test('Arr save authorizes only that provider without a second confirmation and clears the key immediately', async t => {
    const waiting = deferred();
    const { w, calls } = await setup(t, call => call.method === 'PUT' ? waiting.promise : undefined);
    const card = section(w), key = card.querySelector('input[type=password]'); key.value = 'synthetic-new-key';
    const save = button(card, 'Save connection');
    card.querySelector('input[type=checkbox]').click();
    assert.equal(section(w, 'sonarr').querySelector('input[type=checkbox]').checked, false);
    const form = card.querySelector('form');
    save.click();
    form.dispatchEvent(new w.Event('submit', { cancelable: true }));
    assert.equal(key.value, ''); await turn();
    const saves = calls.filter(c => c.method === 'PUT'); assert.equal(saves.length, 1);
    assert.equal(saves[0].path, 'DeletionQueue/admin/arr/radarr');
    assert.equal(saves[0].body.connection.revision, 2);
    assert.equal(saves[0].body.connection.apiKey, 'synthetic-new-key');
    assert.equal(saves[0].body.connection.effectsEnabled, true);
    assert.match(saves[0].body.commandId, /^[a-f0-9-]{36}$/);
    waiting.resolve({ revision: 3, baseUrl: 'https://arr.example.test', keyConfigured: true, effectsEnabled: true, executionIntegrated: false }); await turn();
    assert.equal(key.value, '');
    assert.match(card.textContent, /Connection saved/);
    assert.match(card.querySelector('.dq-removal-status:not([hidden])').textContent, /Removal unavailable/);
});

test('Arr connection test uses the saved connection and never sends credentials or destructive options', async t => {
    const { w, calls } = await setup(t, call => call.method === 'POST' ? { working: true, version: 'fixture-1' } : undefined);
    const card = section(w, 'sonarr'); card.querySelector('input[type=password]').value = 'unsaved-fixture-key';
    button(card, 'Test saved connection').click(); await turn();
    const tests = calls.filter(c => c.method === 'POST'); assert.equal(tests.length, 1);
    assert.deepEqual(tests[0].body, {}); assert.equal(tests[0].path, 'DeletionQueue/admin/arr/sonarr/test');
    assert.equal(card.querySelector('input[type=password]').value, '');
    assert.match(card.textContent, /Saved connection verified/);
});

test('a stale connection save refreshes the provider and keeps its draft pending explicit review', async t => {
    let stale = false;
    const { w, calls } = await setup(t, call => {
        if (!call.path.endsWith('/radarr')) return;
        if (call.method === 'PUT' && !stale) {
            stale = true;
            throw { status: 409, responseJSON: { code: 'RevisionChanged' } };
        }
        if (stale) return { revision: 3, baseUrl: 'https://newer.example.test', keyConfigured: true, effectsEnabled: true };
    });
    const card = section(w), form = card.querySelector('form'), url = card.querySelector('input[type=url]');
    const key = card.querySelector('input[type=password]');
    url.value = 'https://draft.example.test';
    key.value = 'discarded-fixture-key';
    form.dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    assert.equal(key.value, '');
    assert.equal(url.value, 'https://draft.example.test');
    assert.match(card.textContent, /https:\/\/newer\.example\.test/);
    assert.equal(button(card, 'Save connection').disabled, true);
    form.dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    assert.equal(calls.filter(c => c.method === 'PUT').length, 1);
    assert.equal(calls.filter(c => c.method === 'GET' && c.path.endsWith('/radarr')).length, 2);
    button(card, 'Keep my draft').click();
    assert.equal(url.value, 'https://draft.example.test');
    assert.equal(button(card, 'Save connection').disabled, false);
    assert.equal(calls.filter(c => c.method === 'PUT').length, 1);
});

test('switching sessions clears unsaved credentials and prevents retained controls from writing', async t => {
    const { w, calls, switchAccount } = await setup(t);
    const card = section(w); card.querySelector('input[type=password]').value = 'unsaved-fixture-key';
    switchAccount(); card.querySelector('form').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn();
    assert(!calls.some(c => c.method !== 'GET'));
    assert.equal(card.querySelector('input[type=password]').value, '');
    assert.match(card.textContent, /Account changed/);
});

test('closing settings clears credentials and ignores delayed saved-connection responses', async t => {
    const waiting = deferred();
    const { w } = await setup(t, call => call.method === 'POST' ? waiting.promise : undefined);
    const card = section(w); button(card, 'Test saved connection').click(); await turn();
    card.querySelector('input[type=password]').value = 'unsaved-fixture-key';
    w.document.querySelector('main').dispatchEvent(new w.Event('viewhide'));
    waiting.resolve({ working: true, version: 'stale-version' }); await turn();
    assert.equal(card.querySelector('input[type=password]').value, '');
    assert(!card.textContent.includes('stale-version'));
    assert.equal(button(card, 'Save connection').disabled, true);
});

test('failed provider test does not create automatic requests or retry storms', async t => {
    const { w, calls } = await setup(t, call => { if (call.method === 'POST') throw new Error('synthetic test failure'); });
    button(section(w), 'Test saved connection').click(); await turn(); await turn();
    assert.equal(calls.filter(c => c.method === 'POST').length, 1);
    assert.match(section(w).textContent, /No automatic retry/);
    assert.equal(button(section(w), 'Test saved connection').disabled, false);
});

test('duplicate page-show events coalesce connection reads while pending', async t => {
    const waiting = deferred();
    const { w, calls } = await setup(t, () => waiting.promise);
    w.document.querySelector('main').dispatchEvent(new w.Event('pageshow'));
    w.document.querySelector('main').dispatchEvent(new w.Event('viewshow'));
    await turn(); assert.equal(calls.length, 2);
    waiting.resolve({ revision: 0, baseUrl: '', keyConfigured: false }); await turn();
    assert.equal(calls.length, 2);
});

test('reopening during an old connection read reloads current state without applying the old response', async t => {
    const waiting = deferred(); let first = true;
    const { w, calls } = await setup(t, () => first ? waiting.promise : undefined);
    const page = w.document.querySelector('main');
    page.dispatchEvent(new w.Event('viewhide')); page.dispatchEvent(new w.Event('viewshow'));
    first = false; waiting.resolve({ revision: 99, baseUrl: 'https://stale.example.test', keyConfigured: true }); await turn();
    assert.equal(calls.length, 4);
    assert.equal(section(w).querySelector('input[type=url]').value, 'https://arr.example.test');
});
