import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
import { test } from 'node:test';
import assert from 'node:assert/strict';

const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const source = path => readFile(new URL('../' + path, import.meta.url), 'utf8');
const turn = () => new Promise(resolve => setImmediate(resolve));
const historyKey=(w,action,target=w.document.querySelector('.ar-circuit'))=>target.dispatchEvent(new w.KeyboardEvent('keydown',{key:'z',ctrlKey:true,shiftKey:action==='redo',bubbles:true,cancelable:true}));
const liveClock=w=>{let id=0;const timers=new Map();w.setTimeout=fn=>{timers.set(++id,fn);return id;};w.clearTimeout=key=>timers.delete(key);return async()=>{const current=[...timers.values()];timers.clear();current.forEach(fn=>fn());await turn();await turn();};};
const response = data => ({ ok: true, status: 200, json: async () => ({ apiVersion: '1', ok: true, data }) });
// Explicit ownership, not incidental words in a test's human-readable title.
const owned = owner => (name, ...args) => test(owner + ': ' + name, ...args);
const automaticTest=owned('deletion-queue'),queueTest=owned('deletion-queue'),notificationTest=owned('notifications'),hubTest=owned('account-hub'),discordTest=owned('discord-bridge');
async function consolidatedRules(t, respond) {
    const html=await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.html');
    const dom=new JSDOM(html,{runScripts:'outside-only',url:'https://example.test/web/'}),w=dom.window,d=w.document,calls=[];
    t.after(()=>w.close()); let session='synthetic-session-a';
    const condition={field:'year',operator:'less',value:2000},scope='11111111-1111-1111-1111-111111111111';
    let configuration={revision:7,enabled:true,intervalHours:24,view:{zoom:1.2,panX:42,panY:-17},rules:[{id:'saved',name:'Saved rule',enabled:true,match:'all',conditions:[condition],circuit:{version:2,zoom:.6,panX:380,panY:10,sources:{},nodes:[
        {id:'native',kind:'metadata',source:'jellyfin',expanded:false,x:40,y:40,inputs:[]},
        {id:'condition',kind:'condition',x:320,y:40,inputs:['native'],condition},
        {id:'delete',kind:'delete',x:600,y:40,inputs:['condition']}
    ]}}],filters:[{id:'library',name:'Library',libraryId:scope,outputs:['saved'],predicate:{id:'predicate',name:'All',enabled:false,match:'all',conditions:[{field:'title',operator:'contains',value:''}]}}]};
    w.confirm=()=>true; w.CSS||={};w.CSS.escape||=x=>x;
    w.DeletionRequestsUI={confirm:async()=>w.confirm(),notify:()=>{}};
    w.HTMLDialogElement.prototype.showModal=function(){this.open=true;};w.HTMLDialogElement.prototype.close=function(){this.open=false;};
    w.ApiClient={accessToken:()=>session,getUrl:p=>p,ajax:async options=>{
        const call={method:options.type,path:options.url,body:options.data?JSON.parse(options.data):undefined};calls.push(call);
        const custom=await respond?.(call); if(custom!==undefined)return custom;
        if(call.method==='PUT'){configuration=structuredClone({...call.body.configuration,revision:configuration.revision+1});return configuration;}
        if(call.path.endsWith('/import')) return JSON.parse(call.body.document);
        if(call.path.endsWith('/media/testable'))return {items:[],previewOnly:true};
        return {configuration:structuredClone(configuration),libraries:[{id:scope,name:'Synthetic movies'}],collections:[{id:'22222222-2222-2222-2222-222222222222',name:'Synthetic collection'}],ruleWorkflows:configuration.rules.map(rule=>({ruleId:rule.id,enabled:true})),queueAvailable:true,status:'Integrated rules'};
    }};
    for(const path of [
        'plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/rules.js',
        'plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js',
        'plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/routing.js',
        'plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/admin.js'
    ])w.eval(await source(path));
    await turn();await turn();
    const button=text=>[...d.querySelectorAll('button')].find(b=>b.textContent===text);
    return {w,d,calls,button,edit:async()=>{d.querySelector('.ar-wiring-card[data-kind="rule"]').click();await turn();await turn();},switchSession:()=>session='synthetic-session-b'};
}
automaticTest('default wiring follows saved library routes, opens the correct editor and preserves the document view',async t=>{
    const {d,w,calls,button,edit}=await consolidatedRules(t);
    w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/workspace.js'));
    const overview=d.querySelector('.ar-wiring-overview'),rule=overview.querySelector('button[data-kind=rule]');
    assert(!overview.closest('details'));assert.match(rule.textContent,/Synthetic movies/);
    assert.match(rule.textContent,/Removal request/);
    assert(calls.every(c=>c.method==='GET'));
    await edit();
    const scope=()=>d.querySelector('[data-route-choice="library"]');
    assert(scope().checked);
    scope().click();
    assert.deepEqual(JSON.parse(d.querySelector('#arRules').value).filters[0].outputs, []);
    assert.equal(JSON.parse(d.querySelector('#arRules').value).rules[0].enabled,false);
    scope().click();
    await edit();assert.match(d.querySelector('.ar-rule legend').textContent,/Saved rule.*Rule/);
    assert.equal(d.activeElement,d.querySelector('.ar-rule legend'));
    assert.equal(d.querySelector('[data-workspace-tab="rules"]').getAttribute('aria-selected'), 'true');
    const callsBeforeReselect = calls.length;
    await edit();
    assert.equal(calls.length, callsBeforeReselect);
    assert(calls.every(c=>c.method==='GET'||(c.method==='POST'&&c.path.endsWith('/media/testable'))));
    const title=d.querySelector('.ar-rule input[maxlength="100"]');title.value='Renamed rule';title.dispatchEvent(new w.Event('input'));
    w.DeletionRequestsUI.confirm = async () => true;
    button('Save automation').click();await turn();await turn();
    const write=calls.find(c=>c.method==='PUT');
    assert.deepEqual(write.body.configuration.view,{zoom:1.2,panX:42,panY:-17});
    assert.deepEqual(write.body.configuration.filters[0].outputs,['saved']);
});
automaticTest('integrated rule Run now is confirmation-bound, revision-bound and deduplicated',async t=>{
    let complete;const pending=new Promise(resolve=>complete=resolve);
    const f=await consolidatedRules(t,c=>c.path.endsWith('/saved/run')?pending:undefined);await f.edit();
    f.w.confirm=()=>false;f.button('Run now').click();await turn();assert(!f.calls.some(c=>c.path.endsWith('/run')));
    f.w.confirm=()=>true;f.button('Run now').click();f.button('Run now').click();await turn();
    const runs=f.calls.filter(c=>c.path.endsWith('/run'));assert.equal(runs.length,1);assert.equal(runs[0].path,'DeletionQueue/admin/rules/saved/run');
    assert.deepEqual(runs[0].body,{revision:7,confirmSubmission:true});
    complete({scanned:451,matched:320,submitted:300});await turn();assert.match(f.d.querySelector('[data-run-status]').textContent,/451 evaluated, 320 matched, 300 submitted/);
});
automaticTest('rule input picker connects only a compatible output in the draft', async t => {
    const { w, d, calls, edit } = await consolidatedRules(t);
    d.querySelector('[data-workspace-panel=rules]').hidden = false;
    await edit();
    const result = () => d.querySelector('[data-id=delete]');
    result().querySelector('.dq-eject').click();
    result().querySelector('.ar-input').click();
    let dialog = d.querySelector('.dq-wire-picker[open]');
    assert.deepEqual([...dialog.querySelector('select').options].slice(1).map(option => option.textContent), ['Compare']);
    [...dialog.querySelectorAll('button')].find(button => button.textContent === 'Cancel').click();
    assert.equal(d.activeElement, result().querySelector('.ar-input'));
    assert.equal(result().querySelector('.dq-eject'), null);
    result().querySelector('.ar-input').click();
    dialog = d.querySelector('.dq-wire-picker[open]');
    const source = dialog.querySelector('select');
    source.selectedIndex = 1;
    source.dispatchEvent(new w.Event('change'));
    dialog.querySelector('button.button-submit').click();
    const draft = JSON.parse(d.querySelector('#arRules').value);
    assert.deepEqual(draft.rules[0].circuit.nodes.find(node => node.id === 'delete').inputs, ['condition']);
    assert(!calls.some(call => call.method === 'PUT' || call.path.endsWith('/run')));
});
automaticTest('selected test media updates live rule output after coalesced edits and clears across sessions without effect commands',async t=>{
    const mediaId='33333333-3333-3333-3333-333333333333';const f=await consolidatedRules(t,c=>c.path.endsWith('/media/testable')?{items:[{id:mediaId,title:'Synthetic movie'}]}:c.path.endsWith('/test')?{previewOnly:true,matches:c.body.rule.conditions[0].value>1990,trace:{native:null,condition:c.body.rule.conditions[0].value>1990,delete:c.body.rule.conditions[0].value>1990},evidence:{year:{state:'available',value:1985}},evaluatedAt:'2026-11-12T00:00:00Z',yaml:'live: true'}:undefined);f.d.querySelector('[data-workspace-panel=rules]').hidden=false;const flush=liveClock(f.w);await f.edit();await flush();assert.equal(f.calls.filter(c=>c.path.endsWith('/test')).length,1);
    const input=f.d.querySelector('[aria-label="Condition value"]');
    input.value='1980';input.dispatchEvent(new f.w.Event('change'));await flush();
    assert.match(f.d.querySelector('#arRuleCards').textContent,/Does not match/);
    input.focus();for(const value of ['1980','1981','2001']){input.value=value;input.dispatchEvent(new f.w.Event('change'));}await flush();assert.equal(f.calls.filter(c=>c.path.endsWith('/test')).length,3);assert.equal(f.d.activeElement,input);assert.equal(f.d.querySelector('[data-id=condition]').dataset.signal,'true');
    f.d.querySelector('[data-id=condition] .dq-block-summary').click();assert.match(f.d.querySelector('.dq-signal-inspector').textContent,/1985/);const before=f.calls.length;f.switchSession();f.d.querySelector('[data-id=condition] .dq-block-summary').click();assert.equal(f.d.querySelector('#arRuleCards').textContent,'');await flush();assert.equal(f.calls.length,before);assert(!f.calls.some(c=>c.method==='PUT'||/\/run$|\/preview$/.test(c.path)));
});
automaticTest('rule deletion focuses canvas and navigation preserves redo without rewinding the viewport',async t=>{
    const f=await consolidatedRules(t);f.d.querySelector('[data-workspace-panel=rules]').hidden=false;await f.edit();
    const block=f.d.querySelector('[data-id=condition]');block.focus();block.dispatchEvent(new f.w.KeyboardEvent('keydown',{key:'Delete',bubbles:true,cancelable:true}));assert.equal(f.d.activeElement,f.d.querySelector('.ar-viewport'));assert(!f.d.querySelector('[data-id=condition]'));
    historyKey(f.w,'undo',f.d.activeElement);await turn();assert(f.d.querySelector('[data-id=condition]'));let viewport=f.d.querySelector('.ar-viewport');assert.equal(f.d.activeElement,viewport);
    for(const [type,x,y]of [['pointerdown',20,20],['pointermove',85,60],['pointerup',85,60]])viewport.dispatchEvent(new f.w.MouseEvent(type,{button:1,clientX:x,clientY:y,bubbles:true,cancelable:true}));
    viewport.dispatchEvent(new f.w.WheelEvent('wheel',{deltaY:50,clientX:100,clientY:100,bubbles:true,cancelable:true}));f.button('Reset view').click();
    const transform=f.d.querySelector('.ar-stage').style.transform;historyKey(f.w,'redo',viewport);await turn();assert(!f.d.querySelector('[data-id=condition]'));assert.equal(f.d.querySelector('.ar-stage').style.transform,transform);assert.equal(f.d.activeElement,f.d.querySelector('.ar-viewport'));
    assert(!f.calls.some(c=>c.method==='PUT'||/\/run$|\/preview$/.test(c.path)));
});
automaticTest('rule Save shortcut submits one reviewed draft with every input connection intact',async t=>{
    const f=await consolidatedRules(t);f.d.querySelector('[data-workspace-panel=rules]').hidden=false;await f.edit();
    const read=()=>JSON.parse(f.d.querySelector('#arRules').value).rules[0].circuit.nodes;
    const before=read(),viewport=f.d.querySelector('.ar-viewport'),input=f.d.querySelector('[aria-label="Condition value"]');
    input.value='1980';input.dispatchEvent(new f.w.Event('change'));
    const expected=before.map(n=>n.id==='condition'?{...n,condition:{...n.condition,value:1980}}:n);
    assert.deepEqual(read(),expected);
    historyKey(f.w,'undo',viewport);await turn();assert.deepEqual(read(),before);
    historyKey(f.w,'redo',viewport);await turn();assert.deepEqual(read(),expected);
    assert(!f.calls.some(c=>c.method==='PUT'||/\/run$/.test(c.path)));
    f.d.querySelector('.ar-viewport').dispatchEvent(new f.w.KeyboardEvent('keydown',{key:'s',ctrlKey:true,bubbles:true,cancelable:true}));await turn();
    const saves=f.calls.filter(c=>c.method==='PUT');assert.equal(saves.length,1);
    assert.deepEqual(saves[0].body.configuration.rules[0].circuit.nodes,expected);
});
automaticTest('rule history shortcuts preserve native text undo and clear stale sessions without command replay',async t=>{
    const f=await consolidatedRules(t);await f.edit();assert(!f.button('Undo'));assert(!f.button('Redo'));const input=f.d.querySelector('[aria-label="Condition value"]');input.value='1985';input.dispatchEvent(new f.w.Event('change'));const event=new f.w.KeyboardEvent('keydown',{key:'z',metaKey:true,bubbles:true,cancelable:true});input.dispatchEvent(event);assert(!event.defaultPrevented);
    f.d.querySelector('[data-workspace-panel=rules]').hidden=false;input.focus();const viewport=f.d.querySelector('.ar-viewport');viewport.dispatchEvent(new f.w.MouseEvent('pointerdown',{button:0,bubbles:true,cancelable:true}));assert.equal(f.d.activeElement,viewport);viewport.dispatchEvent(new f.w.MouseEvent('pointercancel',{bubbles:true}));
    f.d.activeElement.dispatchEvent(new f.w.KeyboardEvent('keydown',{key:'z',metaKey:true,bubbles:true,cancelable:true}));assert.equal(JSON.parse(f.d.querySelector('#arRules').value).rules[0].conditions[0].value,2000);f.d.querySelector('.ar-circuit').dispatchEvent(new f.w.KeyboardEvent('keydown',{key:'y',ctrlKey:true,bubbles:true,cancelable:true}));assert.equal(JSON.parse(f.d.querySelector('#arRules').value).rules[0].conditions[0].value,1985);
    f.switchSession();historyKey(f.w,'undo');assert.equal(f.d.querySelector('#arRules').value,'');assert(!f.calls.some(c=>c.method==='PUT'||/\/run$|\/preview$/.test(c.path)));
});
automaticTest('rule logic-gate names are fixed type labels, not rename controls or custom-name references',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;try{w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));const rule={match:'all',conditions:[{field:'year',operator:'less',value:2000}]};w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{});const gate=rule.circuit.nodes.find(n=>n.kind==='and');gate.name='Historical custom gate';const card=d.querySelector('[data-id="'+gate.id+'"]');assert.match(card.getAttribute('aria-label'),/\bAND\b/);assert(!card.querySelector('.dq-editable-title'));assert(!d.body.textContent.includes('Historical custom gate'));assert.equal(gate.name,'Historical custom gate');}finally{w.close();}
});
automaticTest('adding XOR on the canvas is undoable and cannot silently form an incomplete executable graph',async t=>{
    const f=await consolidatedRules(t);await f.edit();const read=()=>JSON.parse(f.d.querySelector('#arRules').value).rules[0].circuit,initial=JSON.stringify(read());
    f.d.querySelector('.ar-palette button[aria-label^="XOR"]').click();
    f.d.querySelector('.ar-viewport').dispatchEvent(new f.w.KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    const graph=read();assert(graph.nodes.some(n=>n.id==='condition'));assert(graph.nodes.some(n=>n.kind==='xor'));assert.throws(()=>f.w.RemovalCircuit.check(graph));
    historyKey(f.w,'undo');await turn();assert.equal(JSON.stringify(read()),initial);assert(!f.calls.some(c=>c.method==='PUT'||/\/run$|\/preview$/.test(c.path)));
});
automaticTest('inline rule block titles are safely saved as draft data and undo/redo cannot replay commands',async t=>{
    const f=await consolidatedRules(t);await f.edit();f.d.querySelector('[data-id=condition] .dq-editable-title').click();const input=f.d.querySelector('[aria-label="Block title"]');input.value='Reviewed comparison';input.dispatchEvent(new f.w.KeyboardEvent('keydown',{key:'Enter',bubbles:true}));
    const name=()=>JSON.parse(f.d.querySelector('#arRules').value).rules[0].circuit.nodes.find(n=>n.id==='condition').name;assert.equal(name(),'Reviewed comparison');historyKey(f.w,'undo');await turn();assert.equal(name(),undefined);historyKey(f.w,'redo');await turn();assert.equal(name(),'Reviewed comparison');assert(!f.calls.some(c=>c.method==='PUT'||/\/run$|\/preview$/.test(c.path)));
});
automaticTest('rule draft undo and redo restore edits without commands, revisions or cross-session replay',async t=>{
    const f=await consolidatedRules(t);await f.edit();const read=()=>JSON.parse(f.d.querySelector('#arRules').value).rules[0];
    const input=f.d.querySelector('[aria-label="Condition value"]');input.value='1985';input.dispatchEvent(new f.w.Event('change'));assert.equal(read().conditions[0].value,1985);
    historyKey(f.w,'undo');await turn();assert.equal(read().conditions[0].value,2000);historyKey(f.w,'redo');await turn();assert.equal(read().conditions[0].value,1985);assert(!f.calls.some(c=>c.method!=='GET'&&!c.path.endsWith('/media/testable')));
    const retained=f.button('Remove rule');historyKey(f.w,'undo');await turn();retained.click();await turn();assert.equal(read().id,'saved','detached control cannot edit a restored draft');
    f.switchSession();f.button('Run now').click();await turn();assert.equal(f.d.querySelector('#arRules').value,'');assert(!f.calls.some(c=>c.method!=='GET'&&!c.path.endsWith('/media/testable')));
});
automaticTest('embedded rule lifecycle clears retained commands without forging native Jellyfin routing events',async t=>{
    const f=await consolidatedRules(t);await f.edit();const retained=f.button('Run now'),outer=f.d.querySelector('#deletionQueueAdmin'),inner=f.d.querySelector('#automaticDeletionAdmin');
    const forged=[];for(const name of ['viewshow','viewhide'])f.d.addEventListener(name,event=>{if(event.target===inner)forged.push(name);},true);
    outer.dispatchEvent(new f.w.Event('viewhide'));retained.click();await turn();
    assert(!f.calls.some(c=>c.path.endsWith('/run')));assert.equal(f.d.querySelector('#arRuleCards').textContent,'');
    const reads=f.calls.filter(c=>c.method==='GET').length;outer.dispatchEvent(new f.w.Event('viewshow'));await turn();
    assert.equal(f.calls.filter(c=>c.method==='GET').length,reads+1);assert.deepEqual(forged,[]);
});
automaticTest('history events after Jellyfin shows the rules restore the draft without submitting it', async t => {
    const f = await consolidatedRules(t);
    await f.edit();
    const input = f.d.querySelector('[aria-label="Condition value"]');
    input.value = '1985';
    input.dispatchEvent(new f.w.Event('change'));
    const page = f.d.querySelector('#deletionQueueAdmin');
    page.dispatchEvent(new f.w.Event('viewhide', { bubbles: true }));
    page.dispatchEvent(new f.w.Event('pagehide', { bubbles: true }));
    f.w.dispatchEvent(new f.w.HashChangeEvent('hashchange'));
    assert.equal(f.d.querySelector('#arRuleCards').textContent, '');
    const reads = f.calls.filter(call => call.method === 'GET').length;
    page.dispatchEvent(new f.w.Event('viewshow', { bubbles: true }));
    page.dispatchEvent(new f.w.Event('pageshow', { bubbles: true }));
    f.w.dispatchEvent(new f.w.PopStateEvent('popstate'));
    f.w.dispatchEvent(new f.w.HashChangeEvent('hashchange'));
    await turn();
    assert.equal(f.d.querySelector('#arForm').getAttribute('aria-busy'), 'false');
    assert.equal(JSON.parse(f.d.querySelector('#arRules').value).rules[0].conditions[0].value, 1985);
    assert.match(f.d.querySelector('[data-rule-draft]').textContent, /Unsaved changes/);
    assert.equal(f.calls.filter(call => call.method === 'GET').length, reads + 1);
    assert(!f.calls.some(call => call.method !== 'GET' && !call.path.endsWith('/media/testable')));
});
automaticTest('integrated rules cannot run over unsaved enablement changes or across a session switch',async t=>{
    const f=await consolidatedRules(t);await f.edit();
    f.d.querySelector('#arEnabled').checked=false;f.button('Run now').click();await turn();assert(!f.calls.some(c=>c.path.endsWith('/run')));
    assert.match(f.d.querySelector('[data-run-status]').textContent,/Save draft changes/);
    f.d.querySelector('#arEnabled').checked=true;const retained=f.button('Run now');f.switchSession();retained.click();await turn();
    assert(!f.calls.some(c=>c.path.endsWith('/run')));assert.equal(f.d.querySelector('#arRuleCards').textContent,'');
});
automaticTest('integrated rule save coalesces clicks and native import disables all submitted rules',async t=>{
    let complete;const pending=new Promise(resolve=>complete=resolve);
    const f=await consolidatedRules(t,c=>c.method==='PUT'?pending:undefined);
    f.d.querySelector('[data-workspace-panel=rules]').hidden=false;
    const native=JSON.parse(f.d.querySelector('#arRules').value);f.d.querySelector('#arRules').value=JSON.stringify(native);f.button('Replace draft').click();await turn();
    const form=f.d.querySelector('#arForm');form.dispatchEvent(new f.w.Event('submit',{cancelable:true}));form.dispatchEvent(new f.w.Event('submit',{cancelable:true}));await turn();
    const saves=f.calls.filter(c=>c.method==='PUT');assert.equal(saves.length,1);assert.equal(saves[0].path,'DeletionQueue/admin/rules');
    assert.equal(saves[0].body.configuration.enabled,false);assert(saves[0].body.configuration.rules.every(r=>r.enabled===false));assert.equal(saves[0].body.configuration.revision,7);
    complete({});await turn();
});
automaticTest('adding a rule bundle remaps its inputs without replacing enabled rules or saving', async t => {
    const f = await consolidatedRules(t);
    f.d.querySelector('[data-workspace-panel=rules]').hidden = false;
    const input = f.d.querySelector('#arRules'), original = JSON.parse(input.value);
    const legacyRule = { ...original.rules[0], handlerId: 'legacy-workflow' };
    input.value = JSON.stringify({ ...original, rules: [legacyRule], filters: [original.filters[0]] });
    f.button('Add disabled drafts').click();
    await turn();
    const draft = JSON.parse(input.value);
    assert.equal(draft.rules.length, 2);
    assert.deepEqual(draft.rules[0], original.rules[0]);
    assert.equal(draft.rules[1].enabled, false);
    assert.notEqual(draft.rules[1].id, original.rules[0].id);
    assert.deepEqual(draft.filters.find(filter => filter.id !== original.filters[0].id && filter.outputs.length).outputs, [draft.rules[1].id]);
    f.button('Export all rules and libraries').click();
    await turn();
    const exported = JSON.parse(f.d.querySelector('[data-rule-exchange] .dq-code').textContent);
    assert.deepEqual(exported, draft);
    assert(!('handlerId' in exported.rules[1]));
    assert(!('workflow' in exported.rules[1]));
    assert.equal(f.d.querySelector('#arEnabled').checked, true);
    assert.equal(f.calls.filter(call => call.path.endsWith('/import')).length, 1);
    assert(!f.calls.some(call => call.method === 'PUT' || call.path.endsWith('/run')));
});
automaticTest('rule canvas shortcut saves through the existing confirmation and saved revision',async t=>{
    const f=await consolidatedRules(t);f.d.querySelector('[data-workspace-panel=rules]').hidden=false;await f.edit();
    const expiry = [...f.d.querySelectorAll('label')].find(label => label.textContent === 'Expire request after days without a match');
    const field = f.d.getElementById(expiry.htmlFor);
    field.value = '31';
    field.dispatchEvent(new f.w.Event('change'));
    const canvas=f.d.querySelector('.ar-viewport'),press=()=>canvas.dispatchEvent(new f.w.KeyboardEvent('keydown',{key:'s',ctrlKey:true,bubbles:true,cancelable:true}));
    f.w.confirm=()=>false;assert.equal(press(),false);await turn();assert(!f.calls.some(c=>c.method==='PUT'));
    f.w.confirm=()=>true;press();press();await turn();
    const saves=f.calls.filter(c=>c.method==='PUT');assert.equal(saves.length,1);assert.equal(saves[0].body.configuration.revision,7);assert.equal(saves[0].body.confirmAutomation,true);
    assert(!f.calls.some(c=>c.path.endsWith('/run')));
});
automaticTest('integrated rule authoring help preserves the executable circuit without saving or running',async t=>{
    const f=await consolidatedRules(t);await f.edit();const before=JSON.parse(f.d.querySelector('#arRules').value).rules;
    f.d.querySelector('[data-workspace-panel=rules]').hidden=false;
    const exchange = f.d.querySelector('[data-rule-exchange] details');
    exchange.open = true;
    [...exchange.querySelectorAll('button')].find(button=>button.textContent==='AI guide').click();
    const guide = f.d.querySelector('[data-authoring-guide]').textContent;
    assert.match(guide,/Metadata fields in this build/);
    assert.match(guide,/Removal request settings/);
    assert.doesNotMatch(guide,/handlerId/);
    assert.deepEqual(JSON.parse(f.d.querySelector('#arRules').value).rules,before);assert(!f.calls.some(c=>c.method==='PUT'||c.path.endsWith('/run')));
});
automaticTest('last-play user source saves a typed second wire and an explicit unknown comparison without effects',async t=>{
    const f=await consolidatedRules(t);
    f.w.RemovalMetadataCatalog=[
        {id:'year',source:'jellyfin',label:'Release year',type:'number',operators:['less']},
        {id:'jellyfin.lastPlayedAt',source:'jellyfin',label:'Last played',type:'date',default:'Unknown',operators:['older-days','is-unknown']},
        {id:'seerr.requesterId',source:'seerr',label:'Requester',type:'user',default:'Unknown',operators:['equals','is-unknown']},
        {id:'seerr.requesters',source:'seerr',label:'Requesters',type:'list',elementType:'user',operators:['contains']}
    ];await f.edit();
    const choose=(label,value)=>{const select=f.d.querySelector(`[data-id=condition] [aria-label="${label}"]`);select.value=value;select.dispatchEvent(new f.w.Event('change'));};
    choose('Metadata field','jellyfin.lastPlayedAt');choose('Last played user source','seerr.requesterId');choose('Condition comparison','is-unknown');
    const graph=JSON.parse(f.d.querySelector('#arRules').value).rules[0].circuit,node=graph.nodes.find(n=>n.id==='condition');
    assert.deepEqual(node.condition,{field:'jellyfin.lastPlayedAt',operator:'is-unknown',value:null,usersField:'seerr.requesterId'});
    assert.deepEqual(node.inputs.map(id=>graph.nodes.find(n=>n.id===id).source),['jellyfin','seerr']);
    assert.doesNotThrow(()=>f.w.RemovalCircuit.check(graph));
    assert(f.d.querySelector('[data-id=condition]').title.includes('Default: Unknown'));
    assert(!f.calls.some(c=>c.method==='PUT'||/\/run$/.test(c.path)));
});
automaticTest('library and collection test selection stays read-only and retains the configured input predicate',async t=>{
    const f=await consolidatedRules(t);await f.edit();const before=JSON.parse(f.d.querySelector('#arRules').value);
    const label=[...f.d.querySelectorAll('label')].find(l=>l.textContent==='Limit to collection (optional)'),scope=f.d.getElementById(label.htmlFor);assert.equal(scope.tagName,'SELECT');
    scope.value='collection:22222222-2222-2222-2222-222222222222';scope.dispatchEvent(new f.w.Event('change'));await turn();
    const call=f.calls.filter(c=>c.path.endsWith('/media/testable')).at(-1);assert.equal(call.body.collectionId,'22222222-2222-2222-2222-222222222222');assert.deepEqual(call.body.filter,before.filters[0]);
    assert.deepEqual(JSON.parse(f.d.querySelector('#arRules').value),before);assert(!f.calls.some(c=>c.method==='PUT'||c.path.endsWith('/run')));
});
automaticTest('a rule opens its own workflow and imported rules stay disabled',async t=>{
    const f=await consolidatedRules(t);
    let editor;
    f.d.querySelector('#deletionQueueAdmin').addEventListener('dq-edit-automatic-workflow', event=>{editor=event.detail;});
    await f.edit();
    assert.equal(editor.id, JSON.parse(f.d.querySelector('#arRules').value).rules[0].id);
    assert(editor.host.isConnected);
    assert(!f.calls.some(c=>c.method==='PUT'||c.path.endsWith('/run')));
    f.d.querySelector('[data-workspace-panel=rules]').hidden=false;
    const draft=JSON.parse(f.d.querySelector('#arRules').value);f.d.querySelector('#arRules').value=JSON.stringify(draft);f.button('Replace draft').click();await turn();
    const imported=JSON.parse(f.d.querySelector('#arRules').value).rules[0];assert.equal(imported.enabled,false);
    assert(!f.calls.some(c=>c.path.endsWith('/run')));
});
automaticTest('submission-review mode is saved with the rule and Run now refuses an unsaved change',async t=>{
    const f=await consolidatedRules(t);await f.edit();
    const label=[...f.d.querySelectorAll('label')].find(e=>e.textContent==='Review matches before creating requests');
    const review=label.querySelector('input');review.checked=true;review.dispatchEvent(new f.w.Event('change'));
    f.button('Run now').click();await turn();assert(!f.calls.some(c=>c.path.endsWith('/run')));
    f.d.querySelector('#arForm').dispatchEvent(new f.w.Event('submit',{cancelable:true}));await turn();await turn();
    assert.equal(f.calls.find(c=>c.method==='PUT').body.configuration.rules[0].reviewBeforeSubmission,true);
});
automaticTest('no-match expiry edits are validated and saved only as part of a revision-bound rule',async t=>{
    const f=await consolidatedRules(t);await f.edit();
    const label=[...f.d.querySelectorAll('label')].find(e=>e.textContent==='Expire request after days without a match');
    const expiry=f.d.getElementById(label.htmlFor);
    assert.equal(expiry.valueAsNumber,30);
    expiry.value='0';expiry.dispatchEvent(new f.w.Event('change'));
    assert.notEqual(JSON.parse(f.d.querySelector('#arRules').value).rules[0].noMatchDays,0);
    expiry.value='14';expiry.dispatchEvent(new f.w.Event('change'));
    assert.equal(JSON.parse(f.d.querySelector('#arRules').value).rules[0].noMatchDays,14);
    assert(!f.calls.some(c=>c.method==='PUT'));
    f.button('Run now').click();await turn();assert(!f.calls.some(c=>c.path.endsWith('/run')));
    f.d.querySelector('#arForm').dispatchEvent(new f.w.Event('submit',{cancelable:true}));await turn();await turn();
    const save=f.calls.find(c=>c.method==='PUT');
    assert.equal(save.body.configuration.rules[0].noMatchDays,14);
    assert.equal(typeof save.body.configuration.revision,'number');
});
automaticTest('pending submission review sends one confirmed revision/snapshot decision without browser identities or execution commands',async t=>{
    let finish;const pending=new Promise(resolve=>finish=resolve);
    const review={id:'22222222-2222-2222-2222-222222222222',revision:3,ruleId:'saved',handlerId:'chosen',title:'Synthetic pending film',snapshot:'A'.repeat(64)};
    const f=await consolidatedRules(t,c=>c.path==='DeletionQueue/admin/rule-reviews?skip=0&take=20'?[review]:c.path.endsWith('/'+review.id)?pending:undefined);
    f.button('Load pending matches').click();await turn();assert(!f.calls.some(c=>c.method==='POST'));
    f.w.confirm=()=>false;f.button('Create request').click();await turn();assert(!f.calls.some(c=>c.method==='POST'));
    f.w.confirm=()=>true;f.button('Create request').click();f.button('Create request').click();await turn();
    const decisions=f.calls.filter(c=>c.method==='POST');assert.equal(decisions.length,1);
    assert.equal(decisions[0].path,'DeletionQueue/admin/rule-reviews/'+review.id);
    assert.deepEqual(Object.keys(decisions[0].body).sort(),['commandId','revision','snapshot','submit']);
    assert.equal(decisions[0].body.revision,3);assert.equal(decisions[0].body.snapshot,review.snapshot);assert.equal(decisions[0].body.submit,true);
    finish({proposalId:'33333333-3333-3333-3333-333333333333'});await turn();assert.match(f.d.body.textContent,/Request created.*Removal still requires/);
    assert(!f.calls.some(c=>/execute|arr\//.test(c.path)));
});
automaticTest('retained submission-review controls cannot decide across a native session switch',async t=>{
    const review={id:'22222222-2222-2222-2222-222222222222',revision:3,ruleId:'saved',handlerId:'chosen',title:'Synthetic pending film',snapshot:'A'.repeat(64)};
    const f=await consolidatedRules(t,c=>c.path.startsWith('DeletionQueue/admin/rule-reviews?')?[review]:undefined);
    f.button('Load pending matches').click();await turn();const retained=f.button('Decline submission');f.switchSession();retained.click();await turn();
    assert(!f.calls.some(c=>c.method==='POST'));assert.equal(f.d.querySelector('#arRuleCards').textContent,'');
});
automaticTest('closing a selected-media test discards late evidence and never submits requests',async t=>{
    let complete;const pending=new Promise(resolve=>complete=resolve),mediaId='33333333-3333-3333-3333-333333333333';
    const f=await consolidatedRules(t,c=>c.path.endsWith('/test')?pending:c.path.endsWith('/media/testable')?{items:[{id:mediaId,title:'Fixture movie'}]}:undefined);
    f.d.querySelector('[data-workspace-panel=rules]').hidden=false;const flush=liveClock(f.w);await f.edit();await flush();
    assert.equal(f.calls.filter(c=>c.path.endsWith('/test')).length,1);
    f.d.querySelector('#deletionQueueAdmin').dispatchEvent(new f.w.Event('viewhide'));
    complete({trace:{condition:true},yaml:'stale-private-evidence',matches:true});await turn();
    f.d.querySelector('#deletionQueueAdmin').dispatchEvent(new f.w.Event('viewshow'));await turn();
    assert(!f.d.body.textContent.includes('stale-private-evidence'));assert(!f.calls.some(c=>c.method==='PUT'||/\/(?:run|preview)$/.test(c.path)));
});
automaticTest('finished-viewer lists offer a requester metadata membership operand without requiring JSON',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window;w.CSS||={};w.CSS.escape||=x=>x;
    try{
        w.RemovalMetadataCatalog=[{id:'jellyfin.allEpisodesSeenBy',source:'jellyfin',label:'Every episode watched by',type:'list',elementType:'user',operators:['contains','not-contains'],conversions:['count']},{id:'seerr.requesterId',source:'seerr',label:'Requester',type:'user',operators:['equals','not-equals']},{id:'title',source:'jellyfin',label:'Title',type:'text',operators:['equals']}];
        w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
        const rule={match:'all',conditions:[{field:'jellyfin.allEpisodesSeenBy',operator:'contains',value:''}]};w.RemovalCircuit.mount(w.document.querySelector('main'),rule,()=>{});
        const operand=w.document.querySelector('[aria-label="Comparison operand"]');operand.value='metadata';operand.dispatchEvent(new w.Event('change'));
        const second=w.document.querySelector('[aria-label="Second metadata field"]');assert.deepEqual([...second.options].map(o=>o.value),['','seerr.requesterId']);second.value='seerr.requesterId';second.dispatchEvent(new w.Event('change'));
        assert.equal(rule.conditions[0].referenceField,'seerr.requesterId');assert.equal(w.document.querySelector('[aria-label="Condition value"]'),null);w.RemovalCircuit.check(rule.circuit);
    }finally{w.close();}
});
automaticTest('date conversion editor wires a second source and keeps numeric comparisons numeric',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window;w.CSS||={};w.CSS.escape||=x=>x;
    try{
        w.RemovalMetadataCatalog=[{id:'added',source:'jellyfin',label:'Added',type:'date',operators:['before','older-days'],conversions:['age-days','difference-days']},{id:'radarr.added',source:'radarr',label:'Radarr added',type:'date',operators:['before','older-days']}];
        w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
        const rule={match:'all',conditions:[{field:'added',operator:'older-days',value:30}]};w.RemovalCircuit.mount(w.document.querySelector('main'),rule,()=>{});
        const select=(label,value)=>{const input=w.document.querySelector('[aria-label="'+label+'"]');assert(input);input.value=value;input.dispatchEvent(new w.Event('change'));};
        select('Metadata conversion','difference-days');select('Second metadata field','radarr.added');
        const condition=rule.circuit.nodes.find(n=>n.kind==='condition');assert.equal(condition.condition.conversion,'difference-days');assert.equal(condition.condition.referenceField,'radarr.added');assert.equal(rule.circuit.nodes.find(n=>n.id===condition.inputs[1]).source,'radarr');
        select('Condition comparison','equals');assert.equal(w.document.querySelector('[aria-label="Condition value"]').type,'number');
        w.RemovalCircuit.check(rule.circuit);select('Metadata conversion','none');assert.equal(condition.inputs.length,1);assert.equal(condition.condition.referenceField,undefined);
        assert(w.document.querySelector('[aria-label="Metadata field"]'));assert([...w.document.querySelectorAll('button')].some(b=>b.textContent==='Arrange blocks'));
    }finally{w.close();}
});
automaticTest('Circuit source links preserve target identity and only explicit commands change Boolean inputs', async () => {
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window;
    try {
        w.CSS ||= {};w.CSS.escape ||= x=>x;
        w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
        const rule={match:'all',conditions:[{field:'year',operator:'less',value:2000}]};let chosen;
        let routed;
        const editor=w.RemovalCircuit.mount(w.document.querySelector('main'),rule,()=>{},{sources:[{id:'scope',name:'Old movies'}],onSource:s=>{chosen=s.id;},onRoute:(s,attached)=>{routed={id:s.id,attached};}});
        const card=w.document.querySelector('.ar-source');assert.equal(card.querySelectorAll('.ar-socket').length,1);
        assert.equal(w.document.querySelectorAll('[data-kind=start]').length,0);assert.equal(rule.circuit.version,2);
        card.click();assert.equal(chosen,'scope');
        w.document.querySelector('.ar-wires path[data-scope=scope]').dispatchEvent(new w.MouseEvent('click',{bubbles:true}));assert.deepEqual(routed,{id:'scope',attached:false});
        const wire=w.document.querySelector('.ar-wires path[data-target=group]');wire.dispatchEvent(new w.MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:20,clientY:20}));
        const insert=[...w.document.querySelectorAll('.ar-canvas-menu button')].find(b=>b.textContent==='Insert NOT');assert(insert);insert.click();assert(rule.circuit.nodes.some(n=>n.kind==='not'));
        editor.dispose();assert.equal(w.document.querySelectorAll('.ar-circuit').length,0);
    }finally{w.close();}
});
automaticTest('metadata sockets constrain conditions and AND gates grow and shrink with connected inputs',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window;w.CSS||={};w.CSS.escape||=x=>x;
    try{
        w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
        const rule={match:'all',conditions:[{field:'title',operator:'contains',value:'movie'}]};w.RemovalCircuit.mount(w.document.querySelector('main'),rule,()=>{});
        assert.equal(w.document.querySelectorAll('[data-kind=start]').length,0);w.RemovalCircuit.check(rule.circuit);
        w.document.querySelector('.ar-viewport').dispatchEvent(new w.MouseEvent('contextmenu',{bubbles:true,cancelable:true}));[...w.document.querySelectorAll('[role=menuitem]')].find(b=>b.textContent==='AND').click();
        let gate=rule.circuit.nodes.filter(n=>n.kind==='and').at(-1);const condition=rule.circuit.nodes.find(n=>n.kind==='condition');
        const output=()=>w.document.querySelector(`[data-id="${condition.id}"] .ar-output`).click();
        for(let i=0;i<3;i++){output();w.document.querySelector(`[data-id="${gate.id}"] [data-port="${i}"]`).click();}
        assert.equal(gate.inputs.length,3);assert(gate.inputs.every(Boolean));
        w.document.querySelector(`path[data-target="${gate.id}"][data-input="1"]`).dispatchEvent(new w.MouseEvent('click',{bubbles:true}));
        [...w.document.querySelectorAll('.ar-canvas-menu button')].find(b=>b.textContent==='Disconnect').click();
        assert.equal(gate.inputs.length,2);assert(gate.inputs.every(Boolean));
        const metadata=w.document.querySelector('[data-kind=metadata]');metadata.querySelector('button').click();assert(w.document.querySelector('[data-field=title]'));
        w.document.querySelector('[data-field=title]').click();w.document.querySelector(`[data-id="${gate.id}"] [data-port="0"]`).click();
        assert.equal(gate.inputs[0],condition.id,'Metadata cannot feed a Boolean gate directly');
    }finally{w.close();}
});
automaticTest('a rule wire destination change is one undo transaction, including removal of the original edge',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;
    try{w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));const rule={match:'all',conditions:[{field:'year',operator:'less',value:2000}]};w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{});
        d.querySelector('.ar-viewport').dispatchEvent(new w.MouseEvent('contextmenu',{bubbles:true,cancelable:true}));[...d.querySelectorAll('[role=menuitem]')].find(b=>b.textContent==='NOT').click();const before=JSON.stringify(rule.circuit),target=d.querySelector('[data-kind=not] .ar-input');
        target.getBoundingClientRect=()=>({x:90,y:90,width:20,height:20});const canvas=d.querySelector('.ar-circuit');d.querySelector('.ar-wire-hit[data-target=delete][data-input="0"]').dispatchEvent(new w.MouseEvent('pointerdown',{button:0,bubbles:true,clientX:0,clientY:0}));canvas.dispatchEvent(new w.MouseEvent('pointermove',{bubbles:true,clientX:100,clientY:100}));canvas.dispatchEvent(new w.MouseEvent('pointerup',{bubbles:true,clientX:100,clientY:100}));
        assert.notEqual(JSON.stringify(rule.circuit),before);historyKey(w,'undo');assert.equal(JSON.stringify(rule.circuit),before);
    }finally{w.close();}
});
automaticTest('collapsed metadata and typed value nodes produce a lossless executable rule without effect commands',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;
    try{w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
        const rule={match:'all',conditions:[{field:'year',operator:'less',value:2000}]};w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{});
        let metadata=rule.circuit.nodes.find(n=>n.kind==='metadata'),condition=rule.circuit.nodes.find(n=>n.kind==='condition');
        assert.equal(metadata.expanded,false);const chooser=d.querySelector('[aria-label="Metadata output"]');chooser.value='year';chooser.dispatchEvent(new w.Event('change'));
        d.querySelector('.ar-metadata-summary .ar-output').click();d.querySelector('[data-kind=condition] [data-port="0"]').click();assert.equal(condition.inputs[0],metadata.id);
        [...d.querySelectorAll('button')].find(b=>b.textContent==='Use value node').click();const literal=rule.circuit.nodes.find(n=>n.kind==='value');
        assert.equal(rule.circuit.version,3);assert.equal(literal.valueType,'number');assert.equal(condition.inputs.at(-1),literal.id);w.RemovalCircuit.check(rule.circuit);
        const value=d.querySelector('[aria-label="Value"]');value.value='1980';value.dispatchEvent(new w.Event('change'));assert.equal(rule.conditions[0].value,1980);
        assert(!d.querySelector('[data-id="'+literal.id+'"] [aria-label="Value type"]'));
        assert.equal(condition.inputs.at(-1),literal.id);assert.equal(literal.valueType,'number');w.RemovalCircuit.check(rule.circuit);
    }finally{w.close();}
});
automaticTest('collection blocks can select a search result without creating a collection or saving the rule', async t => {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only' });
    const { window: w } = dom;
    t.after(() => w.close());
    w.CSS ||= {};
    w.CSS.escape ||= value => value;
    const calls = [];
    const collectionId = '1234567890abcdef1234567890abcdef';
    w.ApiClient = {
        accessToken: () => 'synthetic-session',
        getUrl: path => path,
        ajax: async request => {
            calls.push(request);
            return { Items: [{ Id: collectionId, Name: 'Sample movies' }] };
        }
    };
    w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
    const rule = { match: 'all', conditions: [], circuit: { version: 3, zoom: 1, panX: 0, panY: 0, nodes: [
        { id: 'native', kind: 'metadata', source: 'jellyfin', x: 0, y: 0, inputs: [] },
        { id: 'recent', kind: 'condition', x: 300, y: 0, inputs: ['native'], condition: { field: 'year', operator: 'greater', value: 2000 } },
        { id: 'collection', kind: 'add-collection', x: 600, y: 0, inputs: ['recent'] },
        { id: 'remove', kind: 'delete', x: 600, y: 300, inputs: [''] }
    ] } };
    const host = w.document.querySelector('main');
    w.RemovalCircuit.mount(host, rule, () => {}, { autoArrange: false });
    const block = host.querySelector('[data-id="collection"]');
    const find = [...block.querySelectorAll('details')].find(panel => panel.querySelector('summary').textContent === 'Find a collection');
    const summary = find.querySelector('summary');
    const press = new w.MouseEvent('pointerdown', { bubbles: true, cancelable: true, button: 0 });
    assert(summary.dispatchEvent(press), 'Block dragging must leave native disclosure controls interactive');
    summary.click();
    assert.equal(find.open, true);
    find.querySelector('input').value = 'Sample';
    find.querySelector('button').click();
    await turn();
    const match = [...find.querySelectorAll('button')].find(button => button.textContent === 'Sample movies');
    match.click();
    assert.equal(rule.circuit.nodes.find(node => node.id === 'collection').collectionId, collectionId);
    assert.doesNotThrow(() => w.RemovalCircuit.check(rule.circuit));
    assert.deepEqual(calls.map(call => [call.type, call.url]), [['GET', 'DeletionQueue/admin/workflows/collections?search=Sample&skip=0']]);
});
automaticTest('rule input-first drags adapt free values, reject conflicting shared types and keep cancelled connections',async t=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'});t.after(()=>dom.window.close());const w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;
    w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
    const rule={match:'all',conditions:[],circuit:{version:3,zoom:1,panX:10,panY:10,nodes:[{id:'m',kind:'metadata',source:'jellyfin',x:0,y:0,inputs:[]},{id:'n',kind:'condition',x:300,y:0,inputs:['m',''],valueInput:true,condition:{field:'year',operator:'less',value:2000}},{id:'t',kind:'condition',x:300,y:300,inputs:['m',''],valueInput:true,condition:{field:'title',operator:'equals',value:''}},{id:'v',kind:'value',x:0,y:300,inputs:[],valueType:'text',value:'draft'},{id:'delete',kind:'delete',x:600,y:0,inputs:['n']}]}};
    w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{},{autoArrange:false});
    const drag=(target,finish=true)=>{const output=d.querySelector('[data-id=v] .ar-output');output.getBoundingClientRect=()=>({x:190,y:90,width:20,height:20});d.querySelector('[data-id='+target+'] [data-port="1"]').dispatchEvent(new w.MouseEvent('pointerdown',{button:0,bubbles:true,cancelable:true,clientX:20,clientY:20}));const root=d.querySelector('.ar-circuit');root.dispatchEvent(new w.MouseEvent('pointermove',{bubbles:true,clientX:200,clientY:100}));root.dispatchEvent(new w.MouseEvent(finish?'pointerup':'pointercancel',{bubbles:true,clientX:200,clientY:100}));};
    drag('n');assert.equal(rule.circuit.nodes.find(n=>n.id==='n').inputs[1],'v');assert.equal(rule.circuit.nodes.find(n=>n.id==='v').valueType,'number');assert.equal(rule.circuit.nodes.find(n=>n.id==='v').value,0);assert(!d.querySelector('[data-id=v] [aria-label="Value type"]'));
    drag('t');assert.equal(rule.circuit.nodes.find(n=>n.id==='t').inputs[1],'');assert.equal(rule.circuit.nodes.find(n=>n.id==='n').inputs[1],'v');drag('n',false);assert.equal(rule.circuit.nodes.find(n=>n.id==='n').inputs[1],'v');
    historyKey(w,'undo');assert.equal(rule.circuit.nodes.find(n=>n.id==='n').inputs[1],'');assert.equal(rule.circuit.nodes.find(n=>n.id==='v').valueType,'text');assert.equal(rule.circuit.nodes.find(n=>n.id==='v').value,'draft');
});
automaticTest('attached rule values follow comparison date/duration contracts and undo restores their previous typed value',async t=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'});t.after(()=>dom.window.close());const w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;w.RemovalMetadataCatalog=[{id:'added',label:'Added',source:'jellyfin',type:'date',operators:['older-days','older-hours','before']}];w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
    const rule={match:'all',conditions:[],circuit:{version:3,zoom:1,panX:10,panY:10,nodes:[{id:'m',kind:'metadata',source:'jellyfin',x:0,y:0,inputs:[]},{id:'c',kind:'condition',x:300,y:0,inputs:['m','v'],valueInput:true,condition:{field:'added',operator:'older-days',value:7}},{id:'v',kind:'value',x:0,y:300,inputs:[],valueType:'number',valueUnit:'days',value:7},{id:'delete',kind:'delete',x:600,y:0,inputs:['c']}]}};w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{},{autoArrange:false});
    const change=op=>{const input=d.querySelector('[aria-label="Condition comparison"]');input.value=op;input.dispatchEvent(new w.Event('change'));};change('before');let literal=rule.circuit.nodes.find(n=>n.id==='v');assert.equal(literal.valueType,'date');assert.equal(literal.valueUnit,null);assert(Number.isFinite(Date.parse(literal.value)));assert.equal(rule.circuit.nodes.find(n=>n.id==='c').inputs[1],'v');change('older-hours');assert.equal(literal.valueType,'number');assert.equal(literal.valueUnit,'hours');assert.equal(literal.value,0);historyKey(w,'undo');assert.equal(rule.circuit.nodes.find(n=>n.id==='v').valueType,'date');historyKey(w,'undo');literal=rule.circuit.nodes.find(n=>n.id==='v');assert.equal(literal.value,7);assert.equal(literal.valueUnit,'days');
});
automaticTest('wire insertion checks the new input and disconnects downstream when the output type changes',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;
    try{w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));const rule={match:'all',conditions:[{field:'year',operator:'less',value:2000}]};w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{});const compare=rule.circuit.nodes.find(n=>n.kind==='condition'),metadata=compare.inputs[0];
        d.querySelector('path[data-target="'+compare.id+'"][data-input="0"]').dispatchEvent(new w.MouseEvent('contextmenu',{bubbles:true,cancelable:true}));
        [...d.querySelectorAll('[role=menuitem]')].find(b=>b.textContent.startsWith('Insert Condition')).click();
        const inserted=rule.circuit.nodes.filter(n=>n.kind==='condition').find(n=>n.id!==compare.id);assert.equal(inserted.inputs[0],metadata);assert.equal(compare.inputs[0],'');assert.throws(()=>w.RemovalCircuit.check(rule.circuit));
    }finally{w.close();}
});
automaticTest('Delete keyboard action removes only the selected draft node and never consumes typing in a value field',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;w.DeletionRequestsUI={confirm:async()=>true};
    try{w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));const rule={match:'all',conditions:[{field:'year',operator:'less',value:2000}]};w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{});const compare=rule.circuit.nodes.find(n=>n.kind==='condition');
        const select=d.querySelector('[aria-label="Block to edit"]');select.value=compare.id;select.dispatchEvent(new w.Event('change'));const input=d.querySelector('[aria-label="Condition value"]');input.dispatchEvent(new w.KeyboardEvent('keydown',{key:'Backspace',bubbles:true}));await turn();assert(rule.circuit.nodes.some(n=>n.id===compare.id));
        d.querySelector('.ar-circuit').dispatchEvent(new w.KeyboardEvent('keydown',{key:'Delete',bubbles:true,cancelable:true}));await turn();assert(!rule.circuit.nodes.some(n=>n.id===compare.id));assert(rule.circuit.nodes.every(n=>!n.inputs.includes(compare.id)));
    }finally{w.close();}
});
automaticTest('value-drop creation chooses a usable date or duration comparison rather than an incompatible default operator',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;
    try{w.RemovalMetadataCatalog=[{id:'year',source:'jellyfin',label:'Year',type:'number',operators:['less']},{id:'added',source:'jellyfin',label:'Added',type:'date',operators:['older-days','before','older-hours'],conversions:['age-hours']}];w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
        const rule={match:'all',conditions:[{field:'year',operator:'less',value:2000}]};w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{});d.querySelector('.ar-viewport').dispatchEvent(new w.MouseEvent('contextmenu',{bubbles:true,cancelable:true}));[...d.querySelectorAll('[role=menuitem]')].find(b=>b.textContent==='VALUE').click();
        const type=d.querySelector('[aria-label="Value type"]');type.value='date';type.dispatchEvent(new w.Event('change'));
        const port=d.querySelector('[data-kind=value] .ar-output'),canvas=d.querySelector('.ar-circuit');port.dispatchEvent(new w.MouseEvent('pointerdown',{button:0,bubbles:true,clientX:0,clientY:0}));canvas.dispatchEvent(new w.MouseEvent('pointermove',{bubbles:true,clientX:10000,clientY:10000}));canvas.dispatchEvent(new w.MouseEvent('pointerup',{bubbles:true,clientX:10000,clientY:10000}));
        [...d.querySelectorAll('[role=menuitem]')].find(b=>b.textContent==='Compare Added').click();const comparison=rule.circuit.nodes.find(n=>n.kind==='condition'&&n.condition.field==='added');assert.equal(comparison.condition.operator,'before');assert.equal(comparison.valueInput,true);w.RemovalCircuit.check(rule.circuit);
    }finally{w.close();}
});
automaticTest('metadata conditions support confirmed-absence operators and a second typed source operand',async()=>{
    const dom=new JSDOM('<main></main>',{runScripts:'outside-only'}),w=dom.window,d=w.document;w.CSS||={};w.CSS.escape||=x=>x;
    try{
        w.RemovalMetadataCatalog=[{id:'added',source:'jellyfin',label:'Added',type:'date',operators:['before','exists','not-exists']},{id:'radarr.added',source:'radarr',label:'Arr added',type:'date',operators:['before','exists','not-exists']}];
        w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
        const rule={match:'all',conditions:[{field:'added',operator:'before',value:'2020-01-01T00:00:00Z'}]};w.RemovalCircuit.mount(d.querySelector('main'),rule,()=>{});
        let select=d.querySelector('[aria-label="Condition comparison"]');select.value='not-exists';select.dispatchEvent(new w.Event('change'));
        assert.equal(rule.conditions[0].value,null);assert.equal(d.querySelector('[aria-label="Condition value"]'),null);w.RemovalCircuit.check(rule.circuit);
        select=d.querySelector('[aria-label="Condition comparison"]');select.value='before';select.dispatchEvent(new w.Event('change'));
        select=d.querySelector('[aria-label="Comparison operand"]');select.value='metadata';select.dispatchEvent(new w.Event('change'));
        assert.equal(d.querySelectorAll('[data-kind=condition] .ar-input').length,2);assert.throws(()=>w.RemovalCircuit.check(rule.circuit));
        d.querySelector('.ar-viewport').dispatchEvent(new w.MouseEvent('contextmenu',{bubbles:true,cancelable:true}));[...d.querySelectorAll('[role=menuitem]')].find(b=>b.textContent==='Radarr metadata').click();d.querySelector('[data-source-type=radarr] button').click();
        d.querySelector('[data-field="radarr.added"]').click();d.querySelector('[data-kind=condition] [data-port="1"]').click();
        assert.equal(rule.conditions[0].referenceField,'radarr.added');w.RemovalCircuit.check(rule.circuit);
    }finally{w.close();}
});
automaticTest('Migrated Sonarr and Radarr connections are editable without exposing keys',async()=>{
    const html=await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.html');
    const dom=new JSDOM(html,{runScripts:'outside-only',url:'https://example.test/web/'}),w=dom.window,d=w.document,calls=[];
    const saved=Object.fromEntries(['radarr','sonarr'].map(source=>[source,{revision:1,baseUrl:'https://imported-'+source+'.test',keyConfigured:true}]));
    w.ApiClient={accessToken:()=> 'synthetic-session',getUrl:p=>p,ajax:async options=>{
        calls.push(options);const match=options.url.match(/\/arr\/(sonarr|radarr)$/);assert(match);const source=match[1];
        if(options.type==='PUT'){const body=JSON.parse(options.data);assert.equal(body.connection.revision,saved[source].revision);saved[source]={revision:body.connection.revision+1,baseUrl:body.connection.baseUrl,keyConfigured:true};}
        return {...saved[source]};
    }};
    try{
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/workspace.js'));
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/arr-connections.js'));
        assert.equal(calls.length, 0);
        d.querySelector('[data-workspace-tab=connections]').click(); await turn();
        for(const source of ['sonarr','radarr']){
            const section=d.querySelector('#dq-arr-'+source+'-url').closest('section'),url=section.querySelector('input[type=url]'),key=section.querySelector('input[type=password]');
            assert.equal(url.readOnly,false);assert.equal(key.readOnly,false);assert.equal(url.disabled,false);assert.equal(key.disabled,false);
            assert.equal(url.value,'https://imported-'+source+'.test');assert.equal(key.value,'');
            url.value='https://manual-'+source+'.test';key.value='manual-secret';
            section.querySelector('form').dispatchEvent(new w.Event('submit',{cancelable:true}));await turn();await turn();
            assert.equal(saved[source].baseUrl,url.value);assert.equal(key.value,'');
            assert.equal(url.readOnly,false);assert.equal(key.readOnly,false);
            url.value='https://edited-'+source+'.test';key.value='replacement-secret';section.querySelector('form').dispatchEvent(new w.Event('submit',{cancelable:true}));await turn();await turn();
            assert.equal(saved[source].baseUrl,'https://edited-'+source+'.test');assert.equal(saved[source].revision,3);assert.equal(key.value,'');
        }
        assert.equal(calls.filter(c=>c.type==='PUT').length,4);
    }finally{w.close();}
});
automaticTest('automatic rule editor uses typed Jellyfin/Seerr controls and does not save while editing', async () => {
    const html = await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.html');
    const dom = new JSDOM(html, { runScripts: 'outside-only', url: 'http://example.test/web/' }); const w = dom.window, d = w.document, writes = [];
    Object.defineProperty(w.crypto, 'randomUUID', { value: undefined });
    let config = { revision: 0, enabled: false, actorId: '00000000-0000-0000-0000-000000000000', libraryId: '00000000-0000-0000-0000-000000000000', intervalHours: 24, rules: [] };
    const actor = '11111111-1111-1111-1111-111111111111', library = '22222222-2222-2222-2222-222222222222';
    const pascal = value => Array.isArray(value) ? value.map(pascal) : value && typeof value === 'object' ? Object.fromEntries(Object.entries(value).map(([key, item]) => [key[0].toUpperCase() + key.slice(1), pascal(item)])) : value;
    w.ApiClient = { getUrl: p => p, ajax: async options => { if(options.url.includes('/media/testable'))return {items:[]};if(options.url.includes('/media?'))return []; if (options.type === 'POST') return { matches: [{ title: '<img src=x onerror=alert(1)>', ruleId: config.rules[0].id, alreadySubmitted: false }] }; if (options.type === 'PUT') { const body = JSON.parse(options.data); writes.push(body); config = { ...body.configuration, revision: 1 }; } return { configuration: pascal(config), actors: [{ Id: actor, name: 'Library administrator' }], libraries: [{ id: library, Name: 'Movies' }], queueAvailable: true, status: 'Preview' }; } };
    try {
        w.CSS ||= {}; w.CSS.escape ||= x=>x;
        w.HTMLDialogElement.prototype.showModal=function(){this.open=true;};w.HTMLDialogElement.prototype.close=function(){this.open=false;};
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/rules.js'));
        w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/routing.js'));
        w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));
        w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/admin.js')); await turn(); await turn();
        assert.equal(d.querySelector('#arActor'), null); assert.equal(d.querySelector('#arLibrary'), null);
        assert(!d.body.textContent.includes('Execution settings'));
        d.querySelector('#arAddRule').click();d.querySelector('#arNewTitle').value='Old media';d.querySelector('#arNewCreate').click(); assert.equal(writes.length, 0);
        assert.match(d.querySelector('.dq-library-choices').textContent, /Movies/);
        assert.equal(d.querySelector('[data-route-choice]').checked, false);
        d.querySelector('[data-route-choice]').click();
        d.querySelector('.ar-viewport').dispatchEvent(new w.MouseEvent('contextmenu',{bubbles:true,cancelable:true}));[...d.querySelectorAll('[role=menuitem]')].find(b=>b.textContent==='Seerr metadata').click();
        const seerr=d.querySelector('.ar-block[data-source-type=seerr]');[...seerr.querySelectorAll('button')].find(b=>b.textContent==='Show outputs').click();
        d.querySelector('[data-field="seerr.ownRequest"]').click();d.querySelector('.ar-block[data-kind=condition] .ar-input').click();
        const draft = JSON.parse(d.querySelector('#arRules').value); assert.equal(draft.rules[0].conditions[0].field, 'seerr.ownRequest'); assert.equal(draft.rules[0].conditions[0].value, true);
        d.querySelector('[data-field="seerr.requesterId"]').click();d.querySelector('.ar-block[data-kind=condition] .ar-input').click();
        const requester=d.querySelector('.ar-block[data-kind=condition] input');requester.value=actor;requester.dispatchEvent(new w.Event('change'));
        assert.equal(JSON.parse(d.querySelector('#arRules').value).rules[0].conditions[0].value,actor);
        assert.equal(writes.length, 0); assert.equal(d.querySelector('#arEnabled').checked, false);
        d.querySelector('#arForm').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn(); await turn();
        assert.equal(writes.length, 1); assert.equal(writes[0].configuration.enabled, false); assert.equal(writes[0].configuration.rules[0].enabled, false);
        assert(!('actorId' in writes[0].configuration)); assert(!('libraryId' in writes[0].configuration));
        assert.equal(writes[0].configuration.filters[0].libraryId,library);
        assert.deepEqual(writes[0].configuration.filters[0].outputs,[writes[0].configuration.rules[0].id]);
        assert.equal(d.querySelector('#arPreview'),null);assert.equal(writes.length,1);
        d.querySelector('#automaticDeletionAdmin').dispatchEvent(new w.Event('viewhide')); assert.equal(d.querySelector('#arRules').value, ''); assert.equal(d.querySelector('#arRuleCards').children.length, 0);
    } finally { dom.window.close(); }
});
automaticTest('Maintainerr import hold rejects valid and unsupported payloads without changing the canvas or sending writes',async()=>{
    const html=await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.html');const dom=new JSDOM(html,{runScripts:'outside-only',url:'https://example.test/web/'}),w=dom.window,d=w.document,calls=[];
    const library='22222222-2222-2222-2222-222222222222';
    w.ApiClient={getUrl:p=>p,ajax:async options=>{calls.push(options);return{configuration:{revision:0,enabled:false,intervalHours:24,rules:[],filters:[]},libraries:[{id:library,name:'Movies'}],queueAvailable:true,metadata:[{id:'added',source:'jellyfin',type:'date',operators:['older-days']},{id:'kind',source:'jellyfin',type:'text',operators:['equals']},{id:'radarr.monitored',source:'radarr',type:'boolean',operators:['equals']} ]};}};
    try{
        w.CSS||={};w.CSS.escape||=x=>x;w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/rules.js'));w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/routing.js'));w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js'));w.eval(await source('plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/admin.js'));await turn();await turn();
        const input={name:'Old films',libraryId:library,dataType:'movie',arrAction:0,rules:[{section:1,operator:null,firstVal:[6,0],action:5,customVal:{ruleTypeId:0,value:String(30*86400)}},{section:1,operator:0,firstVal:[1,5],action:2,customVal:{ruleTypeId:3,value:'1'}},{section:2,operator:1,firstVal:[1,5],action:2,customVal:{ruleTypeId:3,value:'0'}}]};
        d.querySelector('[data-workspace-panel=rules]').hidden=false;
        const before=d.querySelector('#arRuleCards').textContent, exchange=d.querySelector('[data-rule-exchange]');
        const add=[...exchange.querySelectorAll('button')].find(button=>button.textContent==='Add disabled drafts');
        for (const value of [input, {...input,rules:[{...input.rules[0],firstVal:[4,999]}]}, {...input,dataType:'episode'},
            {...input,arrAction:1}, {...input,rules:undefined,JsonRules:JSON.stringify(input.rules)}, [input]]) {
            d.querySelector('#arRules').value=JSON.stringify(value);add.click();await turn();
            assert.equal(d.querySelector('#arRuleCards').textContent,before);assert(!calls.some(c=>c.type!=='GET'));
            assert.match(exchange.querySelector('[role=status]').textContent,/Invalid native rule JSON/);
        }
    }finally{w.close();}
});
queueTest('Deletion Queue hides routing mode and confirms permissions-only reset using the saved revision', async () => {
    const html = await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.html');
    const dom = new JSDOM(html, { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const w = dom.window, d = w.document, calls = []; let confirmed = false;
    const status = { mode: 'test', storageAvailable: true,
        policy: { revision: 42, suspended: true, defaultAuthority: 1, activityDays: 30, delayHours: 48, accounts: {} },
        seerr: { baseUrl: 'https://seerr.example.test', keyConfigured: true }, accounts: [], enhanced: { connectionAvailable: false }, proposals: [], journal: [] };
    w.confirm = () => confirmed;
    w.ApiClient = { getUrl: path => path, ajax: async options => {
        calls.push(options);
        if (options.url.endsWith('/admin/status?includeDiagnostics=false&includeRequests=false')) return status;
        if (options.url.endsWith('/settings')) return { ok: true, data: { revision: 'saved-settings', hubFallbackAfterMinutes: 10 } };
        if (options.url.endsWith('/dependencies')) return { data: { items: [] } };
        if (options.url.endsWith('/seerr/test')) return { working: true, version: '3.0.0', message: 'Authenticated saved connection verified.' };
        return {};
    } };
    try {
        Object.defineProperty(w.crypto, 'randomUUID', { value: undefined });
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/workspace.js'));
        w.DeletionRequestsUI.confirm = async () => w.confirm();
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/timeline.js'));
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.js'));
        await turn(); await turn();
        assert.equal(d.querySelector('#deletionQueueAdmin').getAttribute('aria-busy'), 'false');
        assert.equal(d.querySelector('#dqNotificationMode'), null); assert(!d.body.textContent.includes('Notification mode'));
        assert.equal(d.querySelector('#dqEnhancedStatus').textContent, ''); assert.equal(d.querySelector('#dqEnhanced').hidden, true);
        // A synthetic invocation still fails closed even though users cannot click it.
        d.querySelector('#dqEnhanced').click(); await turn(); assert.match(d.querySelector('#dqEnhancedStatus').textContent, /exactly one/); assert.equal(calls.filter(c => c.type !== 'GET').length, 0);
        status.enhanced.connectionAvailable = true; d.querySelector('#dqRefresh').click(); await turn(); await turn();
        assert.equal(d.querySelector('#dqEnhanced').hidden, false); assert.equal(d.querySelector('#dqEnhanced').disabled, false);
        status.enhanced.connectionAvailable = false; d.querySelector('#dqRefresh').click(); await turn(); await turn();
        assert.equal(d.querySelector('#dqEnhanced').hidden, true);
        const removal = d.querySelector('#dqRemovalPause');
        removal.click(); await turn();
        assert.equal(removal.checked,false);
        const button = d.querySelector('#dqResetAllPermissions'); button.click(); await turn();
        assert.equal(calls.filter(c => c.type !== 'GET').length, 0);
        d.querySelector('#dqAuthority').value = '2'; confirmed = true; button.click(); await turn(); await turn();
        const resets = calls.filter(c => c.url.endsWith('/admin/users/reset-permissions'));
        assert.equal(resets.length, 1); assert.equal(resets[0].type, 'POST');
        const body = JSON.parse(resets[0].data); assert.equal(body.revision, 42); assert.match(body.commandId, /^[a-f0-9-]{36}$/);
        assert.deepEqual(Object.keys(body).sort(), ['commandId', 'revision']);
        assert(!d.querySelector('.dq-overview #dqPolicy'));
        assert(d.querySelector('[data-workspace-panel=rules] [data-manual-settings] #dqPolicy'));
        removal.click(); await turn(); await turn();
        const resumes = calls.filter(call => call.url.endsWith('/admin/removal-pause'));
        assert.equal(resumes.length,1);
        assert.equal(JSON.parse(resumes[0].data).paused,false);
        assert.equal(JSON.parse(resumes[0].data).revision,42);
        d.querySelector('#dqAuthority').value = '2';
        d.querySelector('#dqPolicy').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn(); await turn();
        const savedPolicy = JSON.parse(calls.find(c => c.type === 'PATCH' && c.url.endsWith('/admin/manual-permissions')).data);
        assert.deepEqual(Object.keys(savedPolicy).sort(), ['accounts', 'commandId', 'defaultAuthority', 'revision']);
        assert.equal(savedPolicy.revision,42); assert.equal(savedPolicy.defaultAuthority,2);
        d.querySelector('[data-workspace-tab=connections]').click();
        const delivery = d.querySelector('#dqDeliverySettings');
        delivery.open = true; delivery.dispatchEvent(new w.Event('toggle')); await turn();
        assert.equal(d.querySelector('#dqHubEnabled').disabled, false);
        assert(!calls.some(call => call.url.endsWith('/dependencies')));
        d.querySelector('#dqHubSettings').dispatchEvent(new w.Event('submit', { cancelable: true })); await turn(); await turn();
        const settings = calls.find(c => c.type === 'PUT'); assert(settings); assert(!('notificationMode' in JSON.parse(settings.data)));
        d.querySelector('#dqKey').value = 'draft-secret-must-not-be-tested'; d.querySelector('#dqTestConnection').click(); await turn();
        const testRequest = calls.find(c => c.url.endsWith('/seerr/test')); assert.equal(testRequest.dataType, 'json'); assert.deepEqual(JSON.parse(testRequest.data), {}); assert.match(d.querySelector('#dqConnectionResult').textContent, /saved connection/); assert.equal(d.querySelector('#dqKey').value, 'draft-secret-must-not-be-tested');
    } finally { dom.window.close(); }
});
// The source may come from either Git checkout convention. JavaScript's dot
// does not match CR, so /^import .*\n/ leaves imports behind on Windows CRLF.
const workspaceScript = code => code.replace(/^import[^\r\n]*\r?\n/, 'const mountSecurityPanel = () => () => {};\n')
    .replace('export function mountWorkspace', 'window.mountWorkspace = function');
notificationTest('Notification settings use native fields and erase unsaved secrets on cleanup', async () => {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const { window } = dom; window.eval(await source('modules/notifications/src/AccountHub.Notifications/Web/settings.js'));
    const diagnostics = window.document.createElement('section');
    const cleanup = await window.AccountHubNotificationSettings.mount(window.document.querySelector('main'), async path => path.includes('deliveries') ? { deliveries: [] } : { revision: 0, notificationDays: 90, routes: [] }, { diagnostics });
    [...window.document.querySelectorAll('button')].find(n => n.textContent === 'Add signed webhook').click(); await turn();
    assert.equal(window.document.querySelectorAll('textarea').length, 0);
    assert(window.document.querySelector('select.emby-select'));
    const [destination, secret] = window.document.querySelectorAll('input[type=password]');
    destination.value = 'https://example.test/unsaved-test-destination';
    secret.value = 'unsaved-test-secret';
    diagnostics.dispatchEvent(new window.Event('suite-diagnostics-show'));
    assert.equal(destination.value, '');assert.equal(secret.value, '');
    destination.value = 'https://example.test/another-draft';secret.value = 'another-draft';
    cleanup();
    assert.equal(destination.value, '');
    assert.equal(secret.value, '');
    assert.equal(window.document.querySelector('main').children.length, 0);
    dom.window.close();
});
notificationTest('Registered notification layout editor saves only layout with the current source revision', async () => {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const { window } = dom, writes = []; window.eval(await source('modules/notifications/src/AccountHub.Notifications/Web/settings.js'));
    const cleanup = await window.AccountHubNotificationSettings.mount(window.document.querySelector('main'), async (path, method, body) => {
        if (method === 'PUT') { writes.push(body); return { status: 'updated' }; }
        if (path.endsWith('/types')) return { catalogs: [{ source: 'example-plugin', revision: 4, version: '1', types: [{ type: 'example.changed', name: 'Example changes', trigger: 'An example changes', recipients: 'explicit-users', layout: { density: 'compact', summaryLength: 140, expandable: true }, actions: [] }] }] };
        return path.includes('deliveries') ? { deliveries: [] } : { revision: 0, notificationDays: 90, routes: [] };
    });
    const panel = window.document.querySelector('details'); panel.open = true; panel.dispatchEvent(new window.Event('toggle')); await turn();
    const entry = panel.querySelector('[data-notification-type]'); entry.open = true; entry.dispatchEvent(new window.Event('toggle'));
    const save = [...panel.querySelectorAll('button')].find(button => button.textContent === 'Save layout'); save.click(); await turn(); save.click(); await turn();
    assert.equal(writes[0].revision, 4); assert.equal(writes[1].revision, 5);
    assert.deepEqual(Object.keys(writes[0]).sort(), ['layout', 'revision', 'source', 'type']);
    assert.equal(writes[0].layout.summaryLength, 140); cleanup(); dom.window.close();
});
notificationTest('Notifications page does not remount during initial viewshow or discard an active editor', async () => {
    const html = await source('plugins/notifications/src/Jellyfin.Plugin.Notifications/Web/admin.html');
    const dom = new JSDOM(html, { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const w = dom.window, page = w.document.querySelector('#notificationsAdmin'); let release, mounts = 0, cleanups = 0;
    w.ApiClient={getUrl:path=>path,accessToken:()=> 'native-session'};w.NotificationCard={};w.NotificationStudio={};w.NotificationsAudit={mount:()=>()=>{}};
    const gate = new Promise(resolve => { release = resolve; });
    w.AccountHubNotificationSettings = { mount: async () => { mounts++; await gate; return () => { cleanups++; }; } };
    w.eval(w.document.querySelector('script').textContent);
    page.dispatchEvent(new w.Event('viewshow')); page.dispatchEvent(new w.Event('viewshow')); assert.equal(mounts, 1);
    release(); await turn(); page.dispatchEvent(new w.Event('viewshow')); assert.equal(mounts, 1);
    page.dispatchEvent(new w.Event('viewhide')); assert.equal(cleanups, 1);
    page.dispatchEvent(new w.Event('viewshow')); await turn(); assert.equal(mounts, 2);
    page.dispatchEvent(new w.Event('viewhide')); dom.window.close();
});
notificationTest('Notification catalog opening during initial fetch shares the request and preserves drafts', async () => {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only' }); const w = dom.window; w.eval(await source('modules/notifications/src/AccountHub.Notifications/Web/settings.js'));
    let release, reads = 0; const gate = new Promise(resolve => { release = resolve; });
    const mounted = w.AccountHubNotificationSettings.mount(w.document.querySelector('main'), async path => {
        if (path.endsWith('/types')) { reads++; await gate; return { catalogs: [{ source: 'example', version: '1', revision: 1, types: [{ type: 'example.changed', name: 'Example', trigger: 'Change', recipients: 'explicit-users', layout: { density: 'compact', summaryLength: 140, expandable: true }, actions: [] }] }] }; }
        return path.includes('deliveries') ? { deliveries: [] } : { revision: 0, routes: [], notificationDays: 90 };
    });
    await turn(); const panel = w.document.querySelector('details'); panel.open = true; panel.dispatchEvent(new w.Event('toggle')); await turn(); assert.equal(reads, 1);
    release(); const cleanup = await mounted; await turn();
    const entry = panel.querySelector('[data-notification-type]'); entry.open = true; entry.dispatchEvent(new w.Event('toggle'));
    const length = panel.querySelector('input[type=number]'); length.value = '220';
    panel.open = false; panel.open = true; panel.dispatchEvent(new w.Event('toggle')); await turn(); assert.equal(reads, 1); assert.equal(length.value, '220');
    cleanup(); dom.window.close();
});
notificationTest('Opening the catalog before initial settings finish does not trigger a second render after startup', async () => {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only' }); const w = dom.window;
    w.eval(await source('modules/notifications/src/AccountHub.Notifications/Web/settings.js'));
    let releaseSettings, reads = 0; const gate = new Promise(resolve => { releaseSettings = resolve; });
    const root = w.document.querySelector('main');
    const mounted = w.AccountHubNotificationSettings.mount(root, async path => {
        if (path === 'settings/notifications') { await gate; return { revision: 0, routes: [], notificationDays: 90 }; }
        if (path.endsWith('/types')) { reads++; return { catalogs: [{ source: 'example', version: '1', revision: 1, types: [{ type: 'example.changed', name: 'Example', trigger: 'Change', recipients: 'explicit-users', layout: { density: 'compact', summaryLength: 140, expandable: true }, actions: [] }] }] }; }
        return { deliveries: [] };
    });
    const panel = root.querySelector('details'); panel.open = true; panel.dispatchEvent(new w.Event('toggle')); await turn();
    const entry = panel.querySelector('[data-notification-type]'); entry.open = true; entry.dispatchEvent(new w.Event('toggle'));
    const layoutSelect=()=>w.document.getElementById([...panel.querySelectorAll('label')].find(label=>label.textContent==='Layout').htmlFor);
    const density = layoutSelect(); assert(density); assert.equal(reads, 1);
    assert.equal(root.getAttribute('aria-busy'), 'true'); assert(density.matches(':disabled'));
    density.value = 'standard'; // Also prove DOM identity/draft preservation independently of disabled controls.
    releaseSettings(); const cleanup = await mounted;
    assert.equal(reads, 1); assert.equal(layoutSelect(), density); assert.equal(density.value, 'standard');
    assert.equal(root.getAttribute('aria-busy'), 'false'); assert(!density.matches(':disabled'));
    const button = caption => [...root.querySelectorAll('button')].find(node => node.textContent === caption);
    button('Reload saved routing').click(); await turn(); await turn();
    assert.equal(reads, 1); assert.equal(layoutSelect(), density);
    button('Reload saved notification types').click(); await turn(); await turn();
    const reloaded = panel.querySelector('[data-notification-type]'); reloaded.open = true; reloaded.dispatchEvent(new w.Event('toggle'));
    assert.equal(reads, 2); assert.notEqual(layoutSelect(), density); // Only an explicit reload of this section discards its drafts.
    assert.equal(layoutSelect().value, 'compact');
    cleanup(); dom.window.close();
});
notificationTest('Aborting a pending notification settings mount cannot clear the next editor', async () => {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only' }); const w = dom.window; w.eval(await source('modules/notifications/src/AccountHub.Notifications/Web/settings.js'));
    const controller = new w.AbortController(), root = w.document.querySelector('main'); let release, reads = 0;
    const mounted = w.AccountHubNotificationSettings.mount(root, async () => { reads++; return await new Promise(resolve => { release = resolve; }); }, { signal: controller.signal });
    controller.abort(); assert.equal(root.children.length, 0); root.textContent = 'Replacement editor';
    release({ revision: 0, routes: [], notificationDays: 90 }); const cleanup = await mounted; cleanup();
    assert.equal(reads, 1); assert.equal(root.textContent, 'Replacement editor'); dom.window.close();
});
hubTest('Workspace navigation clears an open fresh-proof dialog without issuing a write', async () => {
    const dom = new JSDOM('<div class="accountHubPage"><p class="hubMessage"></p><nav class="hubTabs"></nav><section class="hubContent"></section></div>', { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const { window } = dom; const calls = [];
    window.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    window.HTMLDialogElement.prototype.close = function () { this.open = false; };
    window.fetch = async (url, options) => { calls.push({ url, method: options.method }); return response(url.includes('/security/verification?') ? { required: true } : url.includes('/users?') || url.endsWith('/audit/query') ? { items: [], total: 0 } : { revision: 0, auditRetentionDays: 90, notificationRetentionDays: 90, stepUpLevelMirror: 'Destructive', securityAlertMode: 'native', passwordLoginPolicy: 'auto' }); };
    let code = await source('plugins/account-hub/src/AccountHub/Web/workspace.js');
    code = workspaceScript(code);
    window.eval(code);
    const root = window.document.querySelector('.accountHubPage'); window.mountWorkspace(root, { getUrl: path => 'https://example.test/' + path, accessToken: () => 'disposable-token' }); await turn(); await turn();
    [...root.querySelectorAll('[role=tab]')].find(n => n.textContent === 'Audit').click(); await turn(); await turn();
    [...root.querySelectorAll('button')].find(n => n.textContent === 'Save audit retention').click(); await turn();
    const proof = window.document.querySelector('dialog input[type=password]'); assert(proof); proof.value = '123456';
    root.dispatchEvent(new window.Event('viewhide')); await turn();
    assert.equal(proof.value, ''); assert.equal(window.document.querySelectorAll('dialog').length, 0); assert.equal(calls.filter(c => c.method === 'POST' && !c.url.endsWith('/audit/query')).length, 0); dom.window.close();
});
hubTest('Workspace confirmation uses current server proof requirement and blocks unknown status without dispatch', async t => {
    for (const required of [false, true, undefined]) {
        const f = await workspaceFixture(t), original = f.window.fetch; let sent;
        f.window.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
        f.window.HTMLDialogElement.prototype.close = function () { this.open = false; };
        f.window.fetch = async (url, options) => {
            if (url.includes('/security/verification?')) return response(required === undefined ? {} : { required });
            if (url.endsWith('/audit/query')) return response({ items: [] });
            if (url.endsWith('/settings/retention')) { sent = JSON.parse(options.body); return response({}); }
            return original(url, options);
        };
        await f.tab('Audit'); [...f.content.querySelectorAll('button')].find(b => b.textContent === 'Save audit retention').click(); await turn(); await turn();
        const dialog = f.window.document.querySelector('dialog');
        if (required === undefined) { assert.equal(dialog, null); assert.equal(sent, undefined); assert.match(f.root.querySelector('.hubMessage').textContent, /Verification unavailable/); }
        else {
            assert(dialog); const proof = dialog.querySelector('input[type=password]'); assert.equal(!!proof, required);
            if (proof) proof.value = 'synthetic-code';
            dialog.querySelector('form').dispatchEvent(new f.window.Event('submit', { cancelable: true })); await turn(); await turn();
            assert.equal(sent.confirmation, 'CONFIRM ACCOUNT HUB CHANGE'); assert.equal(sent.stepUp?.code, required ? 'synthetic-code' : undefined);
            if (proof) assert.equal(proof.value, '');
        }
    }
});
hubTest('People bulk selection excludes administrators and does not write by itself', async () => {
    const dom = new JSDOM('<div class="accountHubPage"><p class="hubMessage"></p><nav class="hubTabs"></nav><section class="hubContent"></section></div>', { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const { window } = dom; const writes = [];
    try {
        window.fetch = async (url, options) => {
            if (options.method === 'POST') writes.push(url);
            return response(url.includes('/users?') ? { items: [
                { id: 'admin', username: 'Administrator', administrator: true },
                { id: 'one', username: 'One', administrator: false },
                { id: 'two', username: 'Two', administrator: false }
            ], total: 3 } : url.endsWith('/dependencies') ? { items: [] } : { revision: 0 });
        };
        window.eval(workspaceScript(await source('plugins/account-hub/src/AccountHub/Web/workspace.js')));
        const root = window.document.querySelector('.accountHubPage');
        window.mountWorkspace(root, { getUrl: path => 'https://example.test/' + path, accessToken: () => 'test' });
        await turn(); await turn();
        const all = root.querySelector('[aria-label="Select all users on this page"]'); assert(all);
        const admin = root.querySelector('[aria-label="Administrator"]'), one = root.querySelector('[aria-label="One"]'), two = root.querySelector('[aria-label="Two"]');
        assert(admin.disabled); all.click();
        assert(one.checked && two.checked && all.checked); assert(!admin.checked);
        one.click(); assert(all.indeterminate); assert(!all.checked);
        all.click(); assert(one.checked && two.checked && !all.indeterminate);
        all.click(); assert(!one.checked && !two.checked && !admin.checked);
        assert.equal(writes.length, 0);
    } finally { window.close(); }
});
hubTest('Public recovery erases bearer fragment and sends no Jellyfin credentials', async () => {
    const token = 'a'.repeat(43), calls = [];
    const dom = new JSDOM('<base href="https://example.test/suite/AccountHub/"><main class="accountHubPublic" data-page="reset"><p class="hubPublicStatus"></p><div class="hubPublicContent"></div></main>', { runScripts: 'outside-only', url: 'https://example.test/suite/AccountHub/reset#token=' + token });
    dom.window.localStorage.setItem('jellyfin_credentials', JSON.stringify({ Servers: [{ ManualAddress: 'https://example.test/suite', AccessToken: 'must-not-send' }] }));
    dom.window.fetch = async (url, options) => { calls.push({ url: String(url), options }); return response({ valid: false }); };
    dom.window.eval(await source('plugins/account-hub/src/AccountHub/Web/public.js')); await turn();
    assert.equal(dom.window.location.hash, ''); assert.equal(calls.length, 1);
    assert.equal(calls[0].options.credentials, 'omit'); assert.equal(calls[0].options.headers.Authorization, undefined);
    assert(!calls[0].url.includes(token)); assert.equal(JSON.parse(calls[0].options.body).token, token); dom.window.close();
});
hubTest('Missing optional providers stay unqueried while Account Hub security settings remain accessible', async () => {
    const dom = new JSDOM('<div class="accountHubPage"><p class="hubMessage"></p><nav class="hubTabs"></nav><section class="hubContent"></section></div>', { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const { window } = dom; const calls = [];
    const dependencies = ['security', 'discord', 'deletion-queue', 'private-syncplay'].map(id => ({ id, name: id, available: false, state: 'missing', reason: 'Optional provider is missing.', fix: 'Install and enable the compatible plugin, then restart Jellyfin.' }));
    window.fetch = async (url, options) => { calls.push(url); return response(url.endsWith('/dependencies') ? { items: dependencies } : url.includes('/users?') ? { items: [], total: 0 } : { revision: 0 }); };
    let code = await source('plugins/account-hub/src/AccountHub/Web/workspace.js'); code = workspaceScript(code); window.eval(code);
    const root = window.document.querySelector('.accountHubPage'); window.mountWorkspace(root, { getUrl: path => 'https://example.test/' + path, accessToken: () => 'test' }); await turn(); await turn();
    const security = [...root.querySelectorAll('[role=tab]')].find(n => n.textContent === 'Security'); security.click(); await turn(); await turn();
    for (const name of ['Discord', 'DeletionQueue', 'Private SyncPlay', 'Seerr', 'Notifications']) assert(![...root.querySelectorAll('[role=tab]')].some(n => n.textContent === name));
    assert(!root.querySelector('#hub-dependency-deletion-queue')); assert(!root.querySelector('#hub-dependency-private-syncplay'));
    assert.equal([...root.querySelectorAll('[role=tab]')].find(n => n.textContent === 'People').disabled, false);
    assert.match(root.querySelector('.hubContent').textContent, /Install and enable/);
    assert.match(root.querySelector('.hubContent').textContent, /Save Security integration settings/);
    assert(!calls.some(path => /\/(?:domains|security|seerr)\//.test(path))); dom.window.close();
});
discordTest('Discord transport works without Hub while unavailable commands explain what is missing', async () => {
    const html = await source('plugins/discord-bridge/src/Jellyfin.Plugin.DiscordBridge/Web/settings.html');
    const dom = new JSDOM(html, { runScripts: 'outside-only', url: 'https://example.test/web/' }); const { window } = dom;
    window.ApiClient = { getUrl: path => 'https://example.test/' + path, accessToken: () => 'test' };
    window.fetch = async () => response({ revision: 0, settings: { enabled: false, publicServerUrl: '', guildId: '', allowedChannelIds: [], enableSelfServiceCommands: true, enableWatchPartyCommands: true }, tokenConfigured: false, state: 'disabled', authorization: 'Standalone native elevation', features: [
        { id: 'transport', name: 'Bot transport', available: true, reason: 'Independent', fix: '' },
        { id: 'identity', name: 'Account commands', available: false, reason: 'Account Hub is missing.', fix: 'Install Account Hub and restart Jellyfin.' },
        { id: 'watchparty', name: 'Party commands', available: false, reason: 'Account Hub and Private SyncPlay are required.', fix: 'Install the missing plugins and restart Jellyfin.' }
    ] });
    window.eval(window.document.querySelector('script').textContent); await turn(); await turn();
    assert.equal(window.document.querySelector('.bridgeEnabled').disabled, false); assert.equal(window.document.querySelector('.bridgeToken').disabled, false);
    assert.equal(window.document.querySelector('.bridgeSelfService').disabled, true); assert.equal(window.document.querySelector('.bridgeWatchParty').disabled, true);
    for (const input of window.document.querySelectorAll('.bridgeSelfService,.bridgeWatchParty')) {
        const reason = window.document.getElementById(input.getAttribute('aria-describedby'));
        assert.equal(reason.hidden, false); assert.match(reason.textContent, /Install/);
    }
    assert(window.document.querySelector('[data-bridge-feature=identity]').hidden);assert(window.document.querySelector('[data-bridge-feature=watchparty]').hidden);assert(window.document.querySelector('.bridgeDependencyHealth table'));dom.window.close();
});
notificationTest('Library scope migration review cannot silently enable events or save an unreviewed selection', async () => {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const { window } = dom, root = window.document.querySelector('main'), writes = [];
    window.eval(await source('modules/notifications/src/AccountHub.Notifications/Web/settings.js'));
    const cleanup = await window.AccountHubNotificationSettings.mount(root, async (path, method, body) => {
        if (path.endsWith('/library')) {
            if (method === 'PUT') writes.push(body);
            return { settings: { revision: 1, enabled: false, episodes: true, movies: true, libraryIds: [] }, health: { retained: 1, pending: 1, uncertainDiscord: 1, scopeReviewRequired: true }, libraries: [{ id: 'selected-library', name: 'Selected library' }] };
        }
        if (path.endsWith('/types')) return { catalogs: [] }; if (path.includes('deliveries')) return { deliveries: [] }; return { revision: 0, routes: [] };
    });
    try {
        const panel = [...root.querySelectorAll('details')].find(n => n.firstElementChild?.textContent.startsWith('Library events'));
        panel.open = true;
        assert.match(panel.textContent, /Review and save the library selection before turning them on/);
        assert.equal(writes.length, 0);
        const enabled = panel.querySelector('input[type=checkbox]'); assert.equal(enabled.checked, false);
        enabled.checked = true; panel.querySelector('.notificationLibraries input').click();
        [...panel.querySelectorAll('button')].find(n => n.textContent === 'Save library events').click(); await turn();
        assert.equal(writes.length, 1); assert.equal(writes[0].revision, 1); assert.equal(writes[0].enabled, true);
        assert.deepEqual([...writes[0].libraryIds], ['selected-library']);
    } finally { cleanup(); dom.window.close(); }
});
notificationTest('Library inbox controls remain native and independent when Discord is missing', async () => {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only', url: 'https://example.test/web/' });
    const { window } = dom,root=window.document.querySelector('main'),writes=[];window.eval(await source('modules/notifications/src/AccountHub.Notifications/Web/settings.js'));
    const cleanup=await window.AccountHubNotificationSettings.mount(root,async(path,method,body)=>{
        if(path.endsWith('/library')){if(method==='PUT')writes.push(body);return{settings:{revision:2,enabled:false,episodes:true,movies:true,libraryIds:[]},health:{retained:0,pending:0,uncertainDiscord:0},libraries:[{id:'library-id',name:'<b>Not HTML</b>'}]};}
        if(path.endsWith('/types'))return{catalogs:[]};if(path.includes('deliveries'))return{deliveries:[]};return{revision:0,routes:[]};
    });
    try{const panel=[...root.querySelectorAll('details')].find(n=>n.firstElementChild?.textContent==='Library events');assert.equal(panel.hidden,false);panel.open=true;
        const folder=panel.querySelector('.notificationLibraries label');
        assert.equal(folder.textContent,'<b>Not HTML</b>');assert.equal(folder.querySelector('b'),null);
        const save=[...panel.querySelectorAll('button')].find(n=>n.textContent==='Save library events');assert.equal(save.disabled,false);
        folder.click();save.click();await turn();assert.equal(writes.length,0,'Clearing the last library must never silently enable all libraries');
        folder.click();save.click();await turn();assert.equal(writes[0].revision,2);assert.deepEqual([...writes[0].libraryIds],['library-id']);
    }finally{cleanup();dom.window.close();}
});
notificationTest('Library switches preserve unavailable selections and expand to future libraries only by explicit choice', async () => {
    const dom = new JSDOM('<main></main>', { runScripts:'outside-only', url:'https://example.test/web/' });
    const { window } = dom, root = window.document.querySelector('main'), writes = [];
    window.eval(await source('modules/notifications/src/AccountHub.Notifications/Web/settings.js'));
    let settings = {revision:3, enabled:true, episodes:true, movies:true, libraryIds:['offline']};
    const cleanup = await window.AccountHubNotificationSettings.mount(root, async (path, method, body) => {
        if (path.endsWith('/library')) {
            if (method === 'PUT') {
                assert.equal(body.revision, settings.revision);
                writes.push(body);
                settings = {...body, revision:settings.revision+1};
            }
            return {settings, health:{}, libraries:[{id:'films',name:'Films'},{id:'shows',name:'Shows'}]};
        }
        if (path.endsWith('/types')) return {catalogs:[]};
        if (path.includes('deliveries')) return {deliveries:[]};
        return {revision:0,routes:[]};
    });
    try {
        const panel = root.querySelector('.notificationLibraryFields').parentElement;
        const toggle = text => [...panel.querySelectorAll('th label')].find(label=>label.textContent.startsWith(text)).click();
        const save = async () => { [...panel.querySelectorAll('button')].find(b=>b.textContent==='Save library events').click(); await turn(); };
        toggle('Films');toggle('New episodes');await save();
        assert.deepEqual([...writes[0].libraryIds],['films','offline']);
        assert.equal(writes[0].episodes,false);assert.equal(writes[0].movies,true);
        toggle('Unavailable');toggle('Shows');await save();
        assert.deepEqual([...writes[1].libraryIds],['films','shows']);
        toggle('All libraries');await save();
        assert.deepEqual([...writes[2].libraryIds],[]);
        toggle('Films');await save();
        assert.deepEqual([...writes[3].libraryIds],['shows']);
    } finally {cleanup();dom.window.close();}
});
discordTest('Discord library controls load explicit scopes safely, without requiring public invitation URL', async () => {
    const html = await source('plugins/discord-bridge/src/Jellyfin.Plugin.DiscordBridge/Web/settings.html');
    const dom = new JSDOM(html, { runScripts: 'outside-only', url: 'https://example.test/web/' }); const { window } = dom;
    const id = '9dbb15b7-7eea-445a-8e67-5bc8a85f0387';
    window.ApiClient = { getUrl: path => 'https://example.test/' + path, accessToken: () => 'test' };
    window.fetch = async () => response({ revision: 0, settings: { enabled: false, publicServerUrl: '', guildId: '', allowedChannelIds: ['1234567890'], libraryIds: [id], libraryChannelIds: ['1234567890'] }, features: [], state: 'disabled', libraryStatus: 'available', libraryFolders: [{ id, name: '<img onerror=alert(1)>' }], libraryCaptureOwner: 'Discord Bridge', libraryHealth: { pending: 2, uncertainDiscord: 1 } });
    window.eval(window.document.querySelector('script').textContent); await turn(); await turn();
    const folders = window.document.querySelector('.bridgeLibraryFolders'); assert.equal(folders.querySelector('input:checked').value, id); assert.equal(folders.querySelector('img'), null);
    assert.equal(window.document.querySelector('.bridgeLibraryEnabled').disabled, false); assert.equal(window.document.querySelector('.bridgeUrl').required, false);
    assert.match(window.document.querySelector('.bridgeLibraryHealth').textContent, /uncertainDiscord/);
    window.eval(await source('shared/Web/admin-ui.js'));
    const token=window.document.querySelector('.bridgeToken'),proof=window.document.querySelector('.bridgeProof');
    token.value='synthetic-draft';proof.value='123456';
    window.dispatchEvent(new window.Event('focus'));assert.equal(token.value,'synthetic-draft');
    window.ApiClient.accessToken=()=> 'changed';
    window.dispatchEvent(new window.Event('storage'));
    assert.equal(token.value,'');assert.equal(proof.value,'');
    assert.equal(window.document.querySelector('.bridgeLibraryHealth').childElementCount,0);
    assert(token.closest('form').hidden);dom.window.close();
});

async function workspaceFixture(t, lineEnding, { loadModule = async () => ({ mountSeerrSettings: async () => () => {} }), accessToken = () => 'test' } = {}) {
    const dom = new JSDOM('<div class="accountHubPage"><p class="hubMessage"></p><nav class="hubTabs"></nav><section class="hubContent"></section></div>', { runScripts: 'outside-only', url: 'https://example.test/web/' });
    t.after(() => dom.window.close());
    const { window } = dom, calls = [];
    window.fetch = async (url, options) => {
        calls.push({ url, options });
        return response(url.endsWith('/dependencies') ? { items: [] } : url.includes('/users?') ? { items: [], total: 0 }
            : url.endsWith('/settings/notifications') ? { revision: 0, notificationDays: 90, routes: [] }
                : url.includes('/deliveries?') ? { deliveries: [] }
                    : { revision: 0, auditRetentionDays: 90, notificationRetentionDays: 90, stepUpLevelMirror: 'Off', securityAlertMode: 'native', passwordLoginPolicy: 'auto' });
    };
    const code = await source('plugins/account-hub/src/AccountHub/Web/workspace.js');
    window.eval(workspaceScript(lineEnding ? code.replace(/\r?\n/g, lineEnding) : code));
    const root = window.document.querySelector('.accountHubPage'), content = root.querySelector('.hubContent');
    window.mountWorkspace(root, { getUrl: path => 'https://example.test/' + path, accessToken }, { loadModule: url => loadModule(window, url) }); await turn(); await turn();
    const tab = async name => { [...root.querySelectorAll('[role=tab]')].find(n => n.textContent === name).click(); await turn(); await turn(); };
    return { window, root, content, calls, tab };
}

hubTest('People distinguishes a saved Seerr link from verified Discord identity and retains protected admin access',async t=>{
    const f=await workspaceFixture(t),original=f.window.fetch;
    f.window.fetch=async(url,options)=>{
        if(url.includes('/users?'))return response({items:[{id:'person',username:'Fixture admin',administrator:true,disabled:false,discordLinked:true}],total:1});
        if(url.includes('/seerr/links?'))return response({items:[{userId:'person',seerrId:7}]});
        if(url.includes('/group-policy/memberships?'))return response({items:[]});
        return original(url,options);
    };
    await f.tab('People');
    const row=f.content.querySelector('tbody tr');
    assert.match(row.textContent,/Administrator.*Active/);
    assert.deepEqual([...row.querySelectorAll('.hubLinkedAccounts [role=img]')].map(mark=>mark.getAttribute('aria-label')),
        ['Discord: Verified link','Seerr: Saved link']);
    assert([...row.querySelectorAll('button')].find(b=>b.textContent==='Edit access').disabled);
    assert.equal(row.querySelector('details').open,false);
});

hubTest('People debounces typing, deduplicates in-flight search and clearing selection does not refetch', async t => {
    const f = await workspaceFixture(t), original = f.window.fetch, queries = [];
    let release;
    f.window.fetch = async (url, options) => {
        if (url.includes('/users?')) {
            const term = new URL(url).searchParams.get('search'); queries.push(term);
            if (term) await new Promise(resolve => { release = resolve; });
            return response({ items: [{ id:'member', username:'Fixture member', administrator:false }], total:1 });
        }
        if (/\/(?:memberships|links)\?/.test(url)) return response({ items:[] });
        return original(url,options);
    };
    await f.tab('People');
    const find = label => [...f.content.querySelectorAll('button')].find(node => node.textContent === label);
    const choice = f.content.querySelector('td input[type=checkbox]');
    assert(find('Edit selected access').disabled); choice.click(); assert(!find('Edit selected access').disabled);
    find('Clear selection').click(); assert(find('Edit selected access').disabled); assert(!choice.checked);
    assert.deepEqual(queries,['']);
    const form = f.content.querySelector('form'), search = form.querySelector('input');
    for (const value of ['F', 'Fi', 'Fixture']) {
        search.value = value; search.dispatchEvent(new f.window.Event('input', { bubbles: true }));
    }
    assert.deepEqual(queries,['']);
    await new Promise(resolve => setTimeout(resolve, 350));
    const submit = () => form.dispatchEvent(new f.window.Event('submit',{cancelable:true}));
    submit(); submit();
    assert.deepEqual(queries,['','Fixture']);
    release(); await turn(); await turn();
    assert.equal(find('Search'), undefined);
    assert.equal(f.content.querySelector('[aria-busy=true]'), null);
});

hubTest('Audit distinguishes command intent and uncertain effects from success without changing the event code',async t=>{
    const f=await workspaceFixture(t),original=f.window.fetch;
    const codes=['user.disable.intent','user.disable.uncertain','user.disable.completed'];
    f.window.fetch=async(url,options)=>url.endsWith('/audit/query')?response({items:codes.map((eventType,i)=>({
        sequence:100-i,event:{eventType,outcome:i===1?'failure':'success',occurredAt:'2026-11-20T14:15:00Z'}
    }))}):original(url,options);
    await f.tab('Audit');const rows=[...f.content.querySelectorAll('tbody tr')];
    assert.deepEqual(rows.map(row=>row.cells[2].textContent),['Started','Unconfirmed','Succeeded']);
    assert(rows.every((row,i)=>row.textContent.includes(codes[i])&&row.querySelector('time').dateTime==='2026-11-20T14:15:00.000Z'));
});

hubTest('Audit downloads expose partial pages, advance only the exclusive cursor and require explicit continuation', async t => {
    const f = await workspaceFixture(t), original = f.window.fetch, writes = [], downloads = [], revoked = [];
    f.window.URL.createObjectURL = () => 'blob:owned-audit'; f.window.URL.revokeObjectURL = url => revoked.push(url);
    f.window.HTMLAnchorElement.prototype.click = function () { downloads.push(this.download); };
    f.window.fetch = async (url, options) => {
        if (url.endsWith('/audit/query')) return response({ items: [] });
        if (url.endsWith('/audit/export')) {
            const body = JSON.parse(options.body); writes.push(body);
            return response({ format: body.format, content: '[]', rowCount: 1, hasMore: writes.length === 1, nextBefore: writes.length === 1 ? 51 : null });
        }
        return original(url, options);
    };
    await f.tab('Audit');
    const find = name => [...f.content.querySelectorAll('button')].find(b => b.textContent === name);
    find('Export JSON').click(); await turn(); await turn();
    assert.match(f.content.textContent, /Partial export: more retained rows remain/); assert.equal(writes.length, 1);
    assert.deepEqual(writes[0], { format: 'json' });
    find('Export next JSON page').click(); await turn(); await turn();
    assert.deepEqual(writes[1], { format: 'json', before: 51 }); assert.equal(find('Export next JSON page').disabled, true);
    assert.match(f.content.textContent, /No older retained rows remain/);
    assert.deepEqual(downloads, ['account-hub-audit-page-1.json', 'account-hub-audit-page-2.json']); assert.equal(revoked.length, 2);
    find('Start new JSON export').click(); assert.equal(writes.length, 2); assert.equal(find('Export JSON').disabled, false);
});

for (const navigation of ['tab switch', 'session switch']) hubTest('Audit export deduplicates clicks and suppresses late downloads after ' + navigation, async t => {
    let token = 'test', release; const pending = new Promise(resolve => { release = resolve; });
    const f = await workspaceFixture(t, undefined, { accessToken: () => token }), original = f.window.fetch; let writes = 0, blobs = 0;
    f.window.URL.createObjectURL = () => { blobs++; return 'blob:owned'; }; f.window.URL.revokeObjectURL = () => {};
    f.window.HTMLAnchorElement.prototype.click = () => assert.fail('Late download');
    f.window.fetch = async (url, options) => {
        if (url.endsWith('/audit/query')) return response({ items: [] });
        if (url.endsWith('/audit/export')) { writes++; await pending; return response({ content: '[]', rowCount: 0, hasMore: false }); }
        return original(url, options);
    };
    await f.tab('Audit'); const save = [...f.content.querySelectorAll('button')].find(b => b.textContent === 'Export CSV');
    save.click(); save.click(); await turn(); assert.equal(writes, 1);
    if (navigation === 'tab switch') await f.tab('People'); else token = 'different-session';
    release(); await turn(); await turn(); assert.equal(blobs, 0); assert.equal(writes, 1);
    save.click(); await turn(); assert.equal(writes, 1);
});

hubTest('Audit rejects a nonadvancing partial cursor without downloading or automatically retrying', async t => {
    const f = await workspaceFixture(t), original = f.window.fetch; let writes = 0;
    f.window.URL.createObjectURL = () => assert.fail('Invalid continuation download');
    f.window.fetch = async (url, options) => {
        if (url.endsWith('/audit/query')) return response({ items: [] });
        if (url.endsWith('/audit/export')) { writes++; return response({ content: '[]', rowCount: 0, hasMore: true, nextBefore: 0 }); }
        return original(url, options);
    };
    await f.tab('Audit'); [...f.content.querySelectorAll('button')].find(b => b.textContent === 'Export CSV').click(); await turn(); await turn();
    assert.equal(writes, 1); assert.match(f.root.querySelector('.hubMessage').textContent, /Export continuation is unavailable/);
});

hubTest('Groups parent proof transport remains single-flight and session switching cannot dispatch a pending command', async t => {
    const code = await source('plugins/account-hub/src/AccountHub/Web/group-policy.mjs'); let token = 'test';
    const f = await workspaceFixture(t, undefined, { accessToken: () => token, loadModule: async w => {
        w.eval(code.replaceAll('export function ', 'function ') + '\nwindow.groupModule={mountGroupPolicy};'); return w.groupModule;
    } }), original = f.window.fetch;
    f.window.HTMLDialogElement.prototype.showModal = function () { this.open = true; }; f.window.HTMLDialogElement.prototype.close = function () { this.open = false; };
    f.window.fetch = async (url, options) => url.includes('/security/verification?') ? response({ required: true }) : url.includes('/group-policy/groups') ? response({ items: [], total: 0 }) : original(url, options);
    await f.tab('Access templates'); [...f.content.querySelectorAll('button')].find(b => b.textContent === 'Create access template').click(); await turn();
    const label = [...f.window.document.querySelectorAll('dialog label')].find(l => l.textContent === 'Template name'); f.window.document.getElementById(label.htmlFor).value = 'Synthetic group';
    const save = [...f.window.document.querySelectorAll('dialog button')].find(b => b.textContent === 'Save access template'); save.click(); save.click(); await turn(); await turn();
    assert.equal(f.window.document.querySelectorAll('dialog').length, 2);
    const dialog = f.window.document.querySelector('dialog form').closest('dialog'), secret = dialog.querySelector('input'); secret.value = 'synthetic-proof'; token = 'different-session';
    dialog.querySelector('form').dispatchEvent(new f.window.Event('submit', { cancelable: true })); await turn(); await turn();
    assert.equal(secret.value, ''); assert.equal(f.calls.filter(c => c.url.includes('/group-policy/commands/')).length, 0);
    save.click(); await turn(); assert.equal(f.window.document.querySelectorAll('dialog').length, 0);
});

hubTest('Cancelling group deletion before dispatch preserves the list without manufacturing uncertainty', async t => {
    const code = await source('plugins/account-hub/src/AccountHub/Web/group-policy.mjs');
    const f = await workspaceFixture(t, undefined, { loadModule: async w => {
        w.eval(code.replaceAll('export function ', 'function ') + '\nwindow.groupModule={mountGroupPolicy};'); return w.groupModule;
    } }), original = f.window.fetch;
    f.window.HTMLDialogElement.prototype.showModal = function () { this.open = true; }; f.window.HTMLDialogElement.prototype.close = function () { this.open = false; };
    f.window.fetch = async (url, options) => url.includes('/security/verification?') ? response({ required: false }) : url.includes('/group-policy/groups') ? response({ items: [{ id: 'synthetic-group', name: 'Synthetic', revision: 1 }], total: 1 }) : original(url, options);
    await f.tab('Access templates');
    for (const cancel of ['escape', 'button']) {
        [...f.content.querySelectorAll('button')].find(b => b.textContent === 'Delete unused').click(); await turn(); await turn();
        const dialog = f.window.document.querySelector('dialog'); assert(dialog);
        if (cancel === 'escape') dialog.dispatchEvent(new f.window.Event('cancel', { cancelable: true }));
        else [...dialog.querySelectorAll('button')].find(b => b.textContent === 'Cancel').click();
        await turn(); await turn();
        assert.equal(f.calls.filter(c => c.url.includes('/group-policy/commands/')).length, 0);
        assert(!f.content.textContent.includes('Operation needs review')); assert(!f.content.textContent.includes('may have reached Jellyfin'));
        assert(f.content.querySelector('[aria-label="Delete unused Synthetic"]'));
    }
});

hubTest('Groups storage recovery explains preservation without offering empty-store controls or automatic retries', async t => {
    const code = await source('plugins/account-hub/src/AccountHub/Web/group-policy.mjs');
    const f = await workspaceFixture(t, undefined, { loadModule: async w => {
        w.eval(code.replaceAll('export function ', 'function ') + '\nwindow.groupModule={mountGroupPolicy};'); return w.groupModule;
    } }), original = f.window.fetch;
    let reads = 0, writes = 0;
    f.window.fetch = async (url, options) => {
        if (url.includes('/group-policy/commands/')) { writes++; assert.fail('Recovery must not issue a command'); }
        if (url.includes('/group-policy/groups')) {
            reads++; return { ok: false, status: 503, json: async () => ({ ok: false, error: { code: 'group_storage_recovery_required', message: 'untrusted provider prose' } }) };
        }
        return original(url, options);
    };
    await f.tab('Access templates'); await turn(); await turn();
    assert.match(f.content.textContent, /Restore the consistent original stopped database, keys and installation identity/);
    assert.match(f.content.textContent, /Do not reset assignments, snapshots or command claims/);
    assert.equal(f.content.textContent.includes('untrusted provider prose'), false);
    assert.equal([...f.content.querySelectorAll('button')].some(b => b.textContent === 'Create access template'), false);
    await turn(); assert.equal(reads, 1); assert.equal(writes, 0);
    await f.tab('People'); assert.equal(reads, 1); assert.equal(writes, 0);
});

for (const navigation of ['tab switch', 'viewhide', 'viewdestroy']) {
    hubTest('Delayed Settings module cannot mount after ' + navigation, async t => {
        let release, mounted = 0;
        const pending = new Promise(resolve => { release = resolve; });
        const f = await workspaceFixture(t, undefined, { loadModule: () => pending }); await f.tab('Settings');
        if (navigation === 'tab switch') await f.tab('People'); else f.root.dispatchEvent(new f.window.Event(navigation));
        const expected = f.content.innerHTML;
        release({ mountSeerrSettings: async () => { mounted++; return () => {}; } }); await turn(); await turn();
        assert.equal(f.content.innerHTML, expected);
        assert.equal(mounted, 0); assert.equal(f.calls.filter(c => c.url.includes('/seerr/connection') || c.url.includes('/settings/notifications')).length, 0);
        if (navigation === 'tab switch') assert.equal(f.root.querySelector('[aria-selected=true]').textContent, 'People');
    });
}

hubTest('Late Settings mount cleanup and stale requests cannot affect a newer view', async t => {
    let release, panel, panelRequest, disposed = 0;
    const pending = new Promise(resolve => { release = resolve; });
    let mounts = 0;
    const f = await workspaceFixture(t, undefined, { loadModule: async () => ({ async mountSeerrSettings(root, { request }) {
        if (++mounts > 1) return () => {};
        panel = root; panelRequest = request; root.textContent = 'Pending Settings mount';
        await pending; root.textContent = 'Late Settings mount';
        return () => { disposed++; root.replaceChildren(); };
    } }) });
    await f.tab('Settings'); await f.tab('Settings');
    assert.equal(panel.isConnected, false);
    const count = f.calls.length;
    await assert.rejects(panelRequest('seerr/connection', 'GET'), { name: 'AbortError' });
    assert.equal(f.calls.length, count);
    const address = f.content.querySelector('input'); address.value = 'https://synthetic.test';
    release(); await turn(); await turn();
    assert.equal(disposed, 1);
    assert.equal(f.content.querySelector('h2').textContent, 'Public address');
    assert.equal(address.value, 'https://synthetic.test');
    await f.tab('People'); assert.equal(disposed, 1);
    assert.equal(address.isConnected, false);
});

hubTest('Navigation aborts a real pending Seerr settings save and immediately erases its unsaved secret', async t => {
    const code = await source('plugins/account-hub/src/AccountHub/Web/seerr-panel.mjs');
    const f = await workspaceFixture(t, undefined, { loadModule: async w => {
        w.eval(code.replaceAll('export async function ', 'async function ') + '\nwindow.seerrModule={mountSeerrSettings};'); return w.seerrModule;
    } });
    const fetch = f.window.fetch; let release, signal, block = false;
    const pending = new Promise(resolve => { release = resolve; });
    f.window.fetch = async (url, options) => {
        if (block && url.endsWith('/workspace')) { signal = options.signal; await pending; }
        const result = await fetch(url, options); // Deliberately finishes even after abort, like a late transport completion.
        return url.endsWith('/seerr/connection') ? response({ baseUrl: 'https://seerr.test', warnings: [] }) : result;
    };
    await f.tab('Settings');
    const label = [...f.content.querySelectorAll('label')].find(n => n.textContent === 'Replace Seerr API key'); assert(label);
    const secret = f.window.document.getElementById(label.htmlFor); secret.value = 'pending-seerr-secret'; block = true;
    [...f.content.querySelectorAll('button')].find(n => n.textContent === 'Save Seerr addresses').click(); await turn(); assert(signal);
    block = false; await f.tab('People'); assert.equal(signal.aborted, true); assert.equal(secret.value, ''); assert.equal(secret.isConnected, false);
    const expected = f.content.innerHTML;
    release(); await turn(); await turn();
    assert.equal(f.content.innerHTML, expected); assert.equal(secret.value, '');
    assert.equal(f.calls.filter(c => c.options.method !== 'GET').length, 0);
});

for (const lineEnding of ['\n', '\r\n']) for (const navigation of ['tab switch', 'viewhide', 'viewdestroy']) {
    hubTest('Unsaved Security webhook secret is erased through retained reference on ' + navigation + (lineEnding === '\n' ? ' (LF)' : ' (CRLF)'), async t => {
        const f = await workspaceFixture(t, lineEnding); await f.tab('Security');
        const secret = f.content.querySelector('input[type=password]'); assert(secret); secret.value = 'unsaved-webhook-secret';
        if (navigation === 'tab switch') await f.tab('People'); else f.root.dispatchEvent(new f.window.Event(navigation));
        assert.equal(secret.value, ''); assert.equal(secret.isConnected, false);
        assert.equal(f.calls.filter(c => c.options.method !== 'GET').length, 0);
    });
}

hubTest('Opening Account Hub Settings does not request account-creation controls or mutate server state', async t => {
    const f = await workspaceFixture(t);
    await f.tab('Settings');
    assert.equal(f.calls.filter(c => c.url.includes('/user-creation')).length, 0);
    assert.equal(f.calls.filter(c => c.options.method !== 'GET').length, 0);
});

queueTest('administrator backlog explains exact identity mismatches without rendering identifier text as HTML',async()=>{
    const html=await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.html');
    const dom=new JSDOM(html,{runScripts:'outside-only',url:'https://example.test/web/'}),w=dom.window;
    const status={mode:'test',storageAvailable:true,policy:{revision:1,defaultAuthority:1,activityDays:30,delayHours:48,accounts:{},requireAdministratorApproval:false},seerr:{baseUrl:'',keyConfigured:false},accounts:[],enhanced:{connectionAvailable:false},journal:[],administratorApprovalSnapshots:{},proposals:[{id:'fixture',target:{title:'Example'},status:'Blocked',reason:'TargetVerificationRequired',terminal:false,requiresAutomaticRuleValidation:false,lastCheckedAt:new Date().toISOString(),lastCheckEvidence:{targetVerified:false,targetDifferences:[{field:'Jellyfin item ID',expected:'<img src=x>',current:'current-id'}]}}]};
    w.ApiClient={accessToken:()=> 'synthetic-session',getUrl:path=>path,ajax:async options=>options.url.includes('/admin/status?')||options.url.includes('/admin/requests?')?status:{}};
    try{
        w.HTMLDialogElement.prototype.showModal=function(){this.open=true;};w.HTMLDialogElement.prototype.close=function(){this.open=false;};
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/workspace.js'));
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.js'));for(let i=0;i<8;i++)await turn();
        w.document.querySelector('[data-workspace-tab=requests]').click();
        await turn();
        w.document.querySelector('#dqBacklog button').click();
        const dialog=w.document.querySelector('dialog[open]');assert(dialog);
        assert.match(w.document.querySelector('.dq-blocker').textContent,/Media identity changed/);
        const list=w.document.querySelector('[aria-label="Media identity mismatches"]');assert(list);assert.match(list.textContent,/Jellyfin item ID: saved <img src=x> → current current-id/);assert.equal(list.querySelector('img'),null);
        assert.match(dialog.textContent,/Administrator approval.*Not required/);
        assert.match(dialog.textContent,/Automatic rule.*Not required/);
        assert.match(dialog.textContent,/Last safety attempt/);
    }finally{dom.window.close();}
});

queueTest('administrator backlog never offers approval or retry for an older unclaimed request',async()=>{
    const html=await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.html');
    const dom=new JSDOM(html,{runScripts:'outside-only',url:'https://example.test/web/'}),w=dom.window;
    const id='751fcab7-5e03-4429-ad36-b7e1aaad8366';
    const status={mode:'test',storageAvailable:true,policy:{revision:1,defaultAuthority:1,activityDays:30,delayHours:48,accounts:{},requireAdministratorApproval:true},
        seerr:{baseUrl:'',keyConfigured:false},accounts:[],enhanced:{connectionAvailable:false},journal:[],
        administratorApprovalSnapshots:{[id]:'old-snapshot'},proposals:[{id,target:{title:'Fixture'},status:'Ready',reason:'Ready',terminal:false}],
        proposalProgress:{[id]:{reason:'HistoricalTargetReviewRequired',statusLabel:'New request needed',statusHelp:'The owner can use Undo and start a new request.'}}};
    w.ApiClient={accessToken:()=> 'synthetic-session',getUrl:path=>path,ajax:async options=>options.url.includes('/admin/status?')||options.url.includes('/admin/requests?')?status:{}};
    try{
        w.HTMLDialogElement.prototype.showModal=function(){this.open=true;};w.HTMLDialogElement.prototype.close=function(){this.open=false;};
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/workspace.js'));
        w.eval(await source('plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.js'));for(let i=0;i<8;i++)await turn();
        w.document.querySelector('[data-workspace-tab=requests]').click();
        await turn();
        const backlog=w.document.querySelector('#dqBacklog');assert.match(backlog.textContent,/New request needed/);
        backlog.querySelector('button').click();
        const dialog=w.document.querySelector('dialog[open]');assert(dialog);
        assert.match(w.document.querySelector('.dq-blocker').textContent,/owner can use Undo/);
        assert(![...dialog.querySelectorAll('button')].some(b=>/Approve|Deny|Recheck/.test(b.textContent)));
    }finally{dom.window.close();}
});
