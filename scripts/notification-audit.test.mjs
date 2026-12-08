import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
const { JSDOM } = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url))('jsdom');
const code = await readFile(new URL('../plugins/notifications/src/Jellyfin.Plugin.Notifications/Web/audit.js', import.meta.url), 'utf8');
const turn = () => new Promise(setImmediate);
async function settle(predicate) { for (let i = 0; i < 100; i++) { if (predicate()) return; await turn(); } assert.fail('Audit UI did not settle'); }
function fixture(request) {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only' }), w = dom.window, root = w.document.querySelector('main');
    let session = 'first'; const downloads = [], revoked = [], controller = new w.AbortController();
    w.URL.createObjectURL = blob => { downloads.push(blob); return 'blob:fixture'; }; w.URL.revokeObjectURL = url => revoked.push(url);
    w.HTMLAnchorElement.prototype.click = function () {};
    w.eval(code); const dispose = w.NotificationsAudit.mount(root, request, { signal: controller.signal, session: () => session });
    const click = text => [...root.querySelectorAll('button')].find(b => b.textContent === text).click();
    return { w, root, downloads, revoked, click, dispose, switchSession() { session = 'second'; w.dispatchEvent(new w.Event('storage')); }, close() { dispose(); w.close(); } };
}
test('audit reads are explicit and deduplicated, cursor is preserved and hostile content is text', async () => {
    const calls = []; let release;
    const f = fixture(async (path, method, body) => { calls.push({ path, method, body }); await new Promise(resolve => release = resolve); return { page: { items: [{ occurredAt: '2026-11-20T14:15:00Z', source: '<img src=x onerror=alert(1)>', eventType: 'settings.changed', outcome: 'success', eventId: 'fixture' }], nextBefore: 8 }, hubForwardingConfigured: true }; });
    try {
        assert.equal(calls.length, 0); f.click('Newest audit records'); f.click('Newest audit records'); assert.equal(calls.length, 1);
        release(); await settle(() => f.root.textContent.includes('settings.changed'));
        assert.equal(f.root.querySelectorAll('img,script').length, 0); assert(f.root.textContent.includes('<img'));
        assert.equal(f.root.querySelector('time').dateTime, '2026-11-20T14:15:00.000Z');
        assert.match(f.root.querySelector('tbody').textContent, /Succeeded/);
        f.click('Older audit records'); assert.equal(calls[1].path, 'audit?before=8&limit=25'); release();
        await settle(() => !f.root.querySelector('button').disabled);
    } finally { f.close(); }
});
test('page export sends bounded POST intent and releases the download URL', async () => {
    const calls = []; const f = fixture(async (path, method, body) => { calls.push({ path, method, body }); return { content: 'fixture CSV' }; });
    try {
        f.click('Export current audit page (CSV)'); await settle(() => f.revoked.length);
        assert.deepEqual(JSON.parse(JSON.stringify(calls)), [{ path: 'audit/export', method: 'POST', body: { before: 0, limit: 25, format: 'csv' } }]);
        assert.equal(f.downloads.length, 1); assert.deepEqual(f.revoked, ['blob:fixture']);
    } finally { f.close(); }
});
for (const change of ['dispose', 'switchSession']) test('late export cannot disclose audit after ' + change, async () => {
    let release; let count = 0; const f = fixture(async () => { count++; return new Promise(resolve => release = resolve); });
    try {
        f.click('Export current audit page (JSON)'); f[change](); release({ content: 'private old audit' }); await turn();
        assert.equal(f.downloads.length, 0); assert.equal(f.root.textContent, ''); assert.equal(count, 1);
    } finally { f.close(); }
});
