import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
import { test } from 'node:test';
import assert from 'node:assert/strict';
const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const source = await readFile(new URL('../shared/Web/admin-ui.js', import.meta.url), 'utf8');
const turn = () => new Promise(resolve => setImmediate(resolve));
function fixture(html) {
    const dom = new JSDOM('<main class="suiteAdmin">' + html + '</main>', { runScripts: 'outside-only' });
    dom.window.eval(source); return dom;
}
test('Help supports hover, keyboard, touch and Escape without toggling settings', () => {
    const dom = fixture('<div data-help="Useful detail"><label><input type="checkbox">Allow guests</label></div>');
    const { document, MouseEvent, KeyboardEvent } = dom.window;
    const help = document.querySelector('.suiteHelp'), button = help.querySelector('button'), tip = help.querySelector('[role=tooltip]');
    assert(tip.hidden); assert.equal(button.type, 'button'); assert.equal(button.closest('label'), null);
    help.dispatchEvent(new MouseEvent('mouseenter')); assert(!tip.hidden);
    help.dispatchEvent(new MouseEvent('mouseleave')); assert(tip.hidden);
    button.focus(); assert(!tip.hidden); button.click(); assert(!tip.hidden);
    button.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })); assert(tip.hidden);
    assert(!document.querySelector('input').checked); dom.window.close();
});
test('Late fields and diagnostic updates enhance once and retain text safely', async () => {
    const dom = fixture('<pre id="details">{"text":"&lt;img src=x onerror=bad()&gt;"}</pre>');
    const { document } = dom.window, root = document.querySelector('main'), pre = document.querySelector('pre');
    assert(pre.querySelector('code.language-json')); assert.equal(pre.querySelector('img'), null);
    const control = document.createElement('div'); control.dataset.help = 'New help'; control.textContent = 'Setting'; root.append(control); await turn();
    assert.equal(control.querySelectorAll('.suiteHelp').length, 1);
    dom.window.SuiteAdminUI.mount(); await turn(); assert.equal(control.querySelectorAll('.suiteHelp').length, 1);
    pre.textContent = '{"count":2}'; await turn(); assert.equal(pre.querySelector('code').textContent, '{\n  "count": 2\n}');
    root.dispatchEvent(new dom.window.Event('viewhide')); assert(root.querySelector('[role=tooltip]').hidden);
    dom.window.close();
});
test('JSON formatting preserves invalid drafts and reports valid formatting', () => {
    const dom = fixture('<textarea data-json>{"a":1}</textarea>');
    const { document } = dom.window, editor = document.querySelector('textarea'), button = document.querySelector('.suiteCodeTools button');
    let changes = 0; editor.addEventListener('input', () => changes++); button.click();
    assert.equal(editor.value, '{\n  "a": 1\n}'); assert.equal(changes, 1);
    editor.value='{"a":1e+10,"a":9007199254740993}';button.click();
    assert.equal(editor.value,'{\n  "a": 1e+10,\n  "a": 9007199254740993\n}');
    editor.value = '{invalid'; button.click(); assert.equal(editor.value, '{invalid'); assert.match(document.querySelector('[role=status]').textContent, /Invalid JSON/);
    dom.window.close();
});
test('YAML reports preserve exact text, hidden state and safe rendering across updates', async t => {
    const dom=fixture('<pre data-code-language="yaml" hidden></pre>'),w=dom.window,pre=w.document.querySelector('pre');t.after(()=>w.close());
    const yaml='"enabled": false\n  value: "<img src=x>"\n  count: 2';
    pre.textContent=yaml;await turn();
    assert(pre.hidden);assert.equal(pre.textContent,yaml);assert.equal(pre.querySelector('img'),null);
    assert.deepEqual([...pre.querySelectorAll('.suiteJsonKey')].map(n=>n.textContent),['"enabled"','value','count']);
    assert.equal(pre.querySelector('.suiteJsonLiteral').textContent,'false');
    pre.dataset.codeLanguage='json';pre.textContent='{"enabled":true}';await turn();
    assert.equal(pre.querySelector('code').className,'language-json');assert.equal(pre.textContent,'{"enabled":true}');
});
test('Authoring guides use semantic sections and display untrusted examples as text', t => {
    const dom=fixture(''),w=dom.window;t.after(()=>w.close());
    const example='{"note":"<img src=x>","count":2}',guide=w.SuiteAdminUI.guideContent('# Guide\n\n## Fields\n- A `key`\n- Another field\n\n```json\n'+example+'\n```');
    assert.equal(guide.querySelector('h3').textContent,'Guide');assert.equal(guide.querySelector('h4').textContent,'Fields');
    assert.equal(guide.querySelectorAll('ul > li').length,2);assert.equal(guide.querySelector('li code').textContent,'key');
    assert.equal(guide.querySelector('pre').textContent,example);assert.equal(guide.querySelector('img'),null);
    assert.equal(guide.querySelector('pre .suiteJsonNumber').textContent,'2');
});
test('Explicit optional explanations preserve safe text without hiding warnings or invoking commands', async () => {
    const dom = fixture('<p data-help-details="How invitations work">Optional &lt;img src=x&gt; detail</p><p role="alert">Guest sessions will be revoked.</p><button id="save" type="button">Save</button>');
    const w = dom.window, root = w.document.querySelector('main'); let writes = 0;
    root.querySelector('#save').onclick = () => writes++;
    try {
        const panel = root.querySelector('details');
        assert.equal(panel.open, false);
        assert.equal(panel.querySelector('summary').textContent, 'How invitations work');
        panel.open = true; await turn();
        assert.match(panel.textContent, /<img src=x>/); assert.equal(panel.querySelector('img'), null);
        assert.equal(root.querySelector('[role=alert]').closest('details'), null);
        w.SuiteAdminUI.mount(); await turn();
        assert.equal(root.querySelectorAll('details').length, 1); assert.equal(writes, 0);
        root.querySelector('#save').click(); assert.equal(writes, 1);
    } finally { w.close(); }
});
test('Integration badges separate installation from readiness and route to current task owners', async () => {
    const dom=new JSDOM('<main class="suiteAdmin" data-suite-plugin="deletion-queue"><h1>Rules</h1><section data-suite-settings></section><section data-suite-local-diagnostics hidden></section></main>',{runScripts:'outside-only',url:'https://fixture.invalid/web/'}),w=dom.window,calls=[];
    w.ApiClient={getUrl:p=>p,accessToken:()=> 'fixture-token'};
    w.fetch=async(path,options)=>{calls.push({path,options});return {ok:true,json:async()=>path==='Plugins'?[{Id:'bc9c3d3e-6da3-4ee5-91cd-c429d58ad901',Version:'0.2.0.0',Status:'Active'}]:path==='ScheduledTasks'?[{Key:'DeletionQueue.OverlayGeneration',Id:'artwork-job',Triggers:[{Type:'DailyTrigger',TimeOfDayTicks:144000000000}]}]:{items:[]}};};
    try {w.eval(source);await turn();await turn();
        const settings=w.document.querySelector('[data-suite-plugin]'),diagnostics=w.document.querySelector('[data-suite-local-diagnostics]');
        const tabs=[...settings.querySelectorAll('[role=tab]')];assert.deepEqual(tabs.map(tab=>tab.textContent),['Settings','Diagnostics']);
        assert(diagnostics.hidden);assert(!settings.querySelector('a[href*="name=SuiteDiagnostics"]'));tabs.at(-1).click();assert(!diagnostics.hidden);
        assert.equal(calls.length,0);diagnostics.querySelector('details').open=true;await new Promise(resolve=>setTimeout(resolve,10));
        assert.equal(diagnostics.querySelectorAll('.suiteIntegrationBadge').length,1);
        const own=diagnostics.querySelector('[data-plugin=deletion-queue]');assert.match(own.textContent,/Not installed/);
        assert.deepEqual(calls.map(c=>c.path),['Plugins','ScheduledTasks']);
        own.click();assert.equal(w.document.querySelector('.suiteBadgeDetail').hidden,false);
        const job=[...w.document.querySelectorAll('.suiteJobBadge')].find(n=>n.textContent.includes('Artwork'));assert.match(job.textContent,/Daily/);assert.equal(job.getAttribute('href'),'#/dashboard/tasks/artwork-job');
        assert.equal(w.document.querySelectorAll('.suiteJobBadge').length,2);
        assert(calls.every(c=>!c.options.body));tabs[0].click();assert(diagnostics.hidden);assert(w.document.querySelector('.suiteBadgeDetail').hidden);assert.equal(diagnostics.querySelectorAll('.suiteIntegrationBadge').length,0);
    }finally{w.close();}
});
test('JSON diagnostics provide highlighted code, paged transaction blocks and safe navigation cleanup', async () => {
    const dom=fixture('<details open><summary>Journal</summary><pre></pre></details>'),w=dom.window,pre=w.document.querySelector('pre');
    try {pre.textContent=JSON.stringify(Array.from({length:125},(_,i)=>({Kind:'Transition '+i,At:'2026-10-26T02:00:00Z',Text:'<img src=x onerror=bad()>'})));await turn();await new Promise(r=>setTimeout(r,10));
        assert.equal(w.document.querySelectorAll('img').length,0);
        const more=[...w.document.querySelectorAll('.suiteJsonTree button')].find(b=>b.textContent==='Show next 100');assert(more);more.click();assert.match(w.document.querySelector('.suiteJsonTree').textContent,/Transition 124/);
        [...w.document.querySelectorAll('.suiteCodeTools button')].find(b=>b.textContent==='JSON code').click();assert.equal(pre.hidden,false);
        w.document.querySelector('main').dispatchEvent(new w.Event('viewhide'));assert.equal(w.document.querySelectorAll('.suiteJsonTree').length,0);
    }finally{w.close();}
});
