import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const source = await readFile(new URL('../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/workflows.js', import.meta.url), 'utf8');
const canvasSource = await readFile(new URL('../plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/circuit.js', import.meta.url), 'utf8');
const workspaceSource = await readFile(new URL('../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/workspace.js', import.meta.url), 'utf8');
const routingSource = await readFile(new URL('../plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/routing.js', import.meta.url), 'utf8');
const turn = async () => { for (let i = 0; i < 6; i++) await new Promise(resolve => setImmediate(resolve)); };
const deferred = () => { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; };
const fixture = () => ({ configuration: { version: 1, revision: 4, handlers: [{ id: 'default', name: 'Default', enabled: true,
    graph: { version: 1, nodes: [{ id: 'start', kind: 'Start', name: 'Entry', x:40,y:40 }, { id: 'wait', kind: 'Wait', name: 'Wait', x:500,y:40 }], wires: [{ from: 'start', output: 'out', to: 'wait', input: 'in' }] } }],
    entryPoints: [{ id: 'default', handlerId: 'default', name: 'Default', kind: 'Default', enabled: true, authority: 1, priority: 0 }] },
    facts: [], comparisons: [{ type: 'UserNumbers', operators: ['equals'] }], requests: [],
    templates: [{ kind: 'Start', inputs: {}, outputs: { out: 'Boolean' } }, { kind: 'Wait', inputs: { in: 'Boolean' }, outputs: { out: 'Boolean' } }],
    status: 'Not integrated with execution.' });
const button = (w, name) => [...w.document.querySelectorAll('button')].find(b => b.textContent === ({
    'Save handlers and entry points': 'Save rule workflows', 'Retry loading handlers': 'Retry loading workflows',
    'Add entry point': 'Add manual rule', 'Remove entry point': 'Remove rule'
})[name] || b.textContent === name);
const historyKey=(w,action,target=w.document.querySelector('[data-workflow-settings]'))=>target.dispatchEvent(new w.KeyboardEvent('keydown',{key:'z',ctrlKey:true,shiftKey:action==='redo',bubbles:true,cancelable:true}));
const clock=w=>{let id=0;const timers=new Map();w.setTimeout=fn=>{timers.set(++id,fn);return id;};w.clearTimeout=key=>timers.delete(key);return async()=>{const current=[...timers.values()];timers.clear();current.forEach(fn=>fn());await turn();};};
test('live preview coalesces edits, serializes reads, rejects stale results and never retries failure automatically',async t=>{
    const dom=new JSDOM('',{runScripts:'outside-only'});t.after(()=>dom.window.close());const w=dom.window;w.eval(canvasSource);const flush=clock(w),requests=[],applied=[],errors=[];let allowed=true;
    const live=w.RemovalCanvas.livePreview(data=>{const work=deferred();requests.push({data,work});return work.promise;},data=>applied.push(data),()=>{},error=>errors.push(error),()=>allowed);
    live.schedule({v:1});live.schedule({v:2});await flush();assert.equal(requests.length,1);assert.equal(requests[0].data.v,2);live.schedule({v:3});await flush();assert.equal(requests.length,1);requests[0].work.resolve('stale');await turn();assert.deepEqual(applied,[]);assert.equal(requests.length,2);
    requests[1].work.resolve('current');await turn();assert.deepEqual(applied,['current']);live.schedule({v:4});await flush();requests[2].work.resolve(Promise.reject(Error('read failed')));await turn();assert.equal(errors.length,1);await flush();live.schedule({v:4});await flush();assert.equal(requests.length,3);live.schedule({v:4},true);assert.equal(requests.length,4);live.clear();requests[3].work.resolve('cleared');await turn();assert.deepEqual(applied,['current']);allowed=false;live.schedule({v:5});await flush();assert.equal(requests.length,4);live.dispose();
});
test('selected handler evidence live-previews edited graphs without focus loss and eject remains a draft-only undoable change',async t=>{
    const data=fixture();data.requests=[{id:'11111111-1111-1111-1111-111111111111',title:'Synthetic evidence'}];data.configuration.handlers[0].graph.nodes[0].kind='Boolean';data.templates.push({kind:'Boolean',inputs:{},outputs:{out:'Boolean'}});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:c.path.endsWith('/preview')?{report:{evaluatedAt:'2026-11-12T00:00:00Z',trace:c.body.graph.nodes.map(n=>({nodeId:n.id,state:'evaluated',outputs:{out:{kind:'Boolean',boolean:c.body.graph.nodes[0].value===true}}}))},yaml:'live: true'}:undefined),flush=clock(w);
    const evidence=[...w.document.querySelectorAll('select')].find(s=>s.previousElementSibling?.textContent==='Request evidence');evidence.value=data.requests[0].id;evidence.dispatchEvent(new w.Event('change'));await flush();assert.equal(calls.filter(c=>c.path.endsWith('/preview')).length,1);
    const input=w.document.querySelector('[data-node-id=start] [role=switch]');input.focus();assert.equal(input.getAttribute('aria-checked'),'false');
    for(const checked of ['true','false','true']){input.click();assert.equal(input.getAttribute('aria-checked'),checked);}
    await flush();assert.equal(calls.filter(c=>c.path.endsWith('/preview')).length,2);assert.equal(w.document.activeElement,input);assert.equal(w.document.querySelector('[data-node-id=start]').dataset.signal,'true');
    w.document.querySelector('[data-node-id=wait] .dq-block-summary').click();assert.match(w.document.querySelector('.dq-signal-inspector').textContent,/inputs|outputs/);const eject=w.document.querySelector('[data-node-id=wait] .dq-eject');eject.click();assert.equal(w.document.querySelectorAll('.dq-wire-hit').length,0);historyKey(w,'undo');assert.equal(w.document.querySelectorAll('.dq-wire-hit').length,1);assert(!calls.some(c=>c.method==='PUT'||/execute|submit/.test(c.path)));
});
test('adding a handler node invalidates preview safely and Escape cancels source selection without draft effects',async t=>{
    const data=fixture();data.templates.push({kind:'Boolean',inputs:{},outputs:{out:'Boolean'}});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:c.path.endsWith('/preview')?{report:{trace:[{nodeId:'start',outputs:{out:{kind:'Boolean',boolean:true}}}]},yaml:'preview'}:undefined);
    button(w,'Test / Preview').click();await turn();const card=w.document.querySelector('[data-node-id=start]');card.dispatchEvent(new w.MouseEvent('pointerdown',{button:0,bubbles:true,cancelable:true,clientX:50,clientY:50}));card.dispatchEvent(new w.MouseEvent('pointerup',{bubbles:true,clientX:50,clientY:50}));card.click();assert(w.document.querySelector('.dq-signal-inspector'));button(w,'Fixed switch').click();
    assert.equal(w.document.querySelectorAll('[data-node-id]').length,2);
    w.document.querySelector('.dq-workflow-viewport').dispatchEvent(new w.KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    assert.equal(w.document.querySelectorAll('[data-node-id]').length,3);assert.equal(w.document.querySelectorAll('.dq-wire-hit').length,1);
    const output=w.document.querySelector('[data-node-id=start] [data-output]');output.click();assert(w.document.querySelector('[data-output][aria-pressed=true]'));
    w.document.querySelector('.dq-workflow-viewport').dispatchEvent(new w.KeyboardEvent('keydown',{key:'Escape',bubbles:true}));assert(!w.document.querySelector('[data-output][aria-pressed=true]'));
    assert(!calls.some(c=>c.method==='PUT'||/execute|submit/.test(c.path)));historyKey(w,'undo');assert.equal(w.document.querySelectorAll('[data-node-id]').length,2);
});
test('handler keyboard deletion, Undo and Redo return focus to the canvas without saving', async t => {
    const { w, calls } = await setup(t);
    const node = () => w.document.querySelector('[data-node-id=wait]');
    const viewport = () => w.document.querySelector('.dq-workflow-viewport');

    node().focus();
    node().dispatchEvent(new w.KeyboardEvent('keydown', { key: 'Delete', bubbles: true, cancelable: true }));
    assert.equal(w.document.activeElement, viewport());
    assert.equal(node(), null);

    historyKey(w, 'undo', viewport());
    assert.equal(w.document.activeElement, viewport());
    assert(node());

    historyKey(w, 'redo', viewport());
    assert.equal(w.document.activeElement, viewport());
    assert.equal(node(), null);
    assert.equal(calls.length, 1);
});
test('disabled workflow: Undo cancels a disconnect and Redo persists only the removed wire on explicit save', async t => {
    const data = fixture();
    data.configuration.entryPoints[0].enabled = false;
    data.configuration.handlers[0].enabled = false;
    const { w, calls } = await setup(t, call => call.method === 'GET' ? data : { configuration: call.body.configuration });
    const disconnect = () => w.document.querySelector('[data-node-id=wait] .dq-eject').click();
    const original = structuredClone(data.configuration.handlers[0].graph);
    const saves = () => calls.filter(call => call.method === 'PUT');
    disconnect();
    historyKey(w, 'undo');
    assert.equal(saves().length, 0);
    button(w, 'Save handlers and entry points').click();
    await turn();
    assert.equal(saves().length, 1);
    assert.deepEqual(saves()[0].body.configuration.handlers[0].graph, original);

    disconnect();
    historyKey(w, 'undo');
    historyKey(w, 'redo');
    assert.equal(saves().length, 1);
    button(w, 'Save handlers and entry points').click();
    await turn();
    assert.equal(saves().length, 2);
    const updated = saves()[1].body.configuration.handlers[0].graph;
    assert.deepEqual(updated, { ...original, wires: [] });
});
test('handler input-first drag adapts a free value atomically and cancelled drags retain wires',async t=>{
    const data=fixture();data.templates.push({kind:'Literal',inputs:{},outputs:{value:'Boolean'}});data.configuration.handlers[0].graph.nodes.push({id:'v',kind:'Literal',factType:'Text',text:'draft',x:40,y:300});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:undefined);const drag=finish=>{const output=w.document.querySelector('[data-node-id=v] [data-output]');output.getBoundingClientRect=()=>({x:190,y:90,width:20,height:20});w.document.querySelector('[data-node-id=wait] [data-input]').dispatchEvent(new w.MouseEvent('pointerdown',{button:0,bubbles:true,cancelable:true,clientX:20,clientY:20}));const viewport=w.document.querySelector('.dq-workflow-viewport');viewport.dispatchEvent(new w.MouseEvent('pointermove',{bubbles:true,clientX:200,clientY:100}));viewport.dispatchEvent(new w.MouseEvent(finish?'pointerup':'pointercancel',{bubbles:true,clientX:200,clientY:100}));};
    drag(true);assert(w.document.querySelector('.dq-wire-hit[data-from=v]'));assert.equal(w.document.querySelector('[data-node-id=v] .dq-value-type').textContent,'Boolean');
    assert.deepEqual([...w.document.querySelectorAll('[data-node-id=v] select option')].map(option => option.value), ['false', 'true'], 'A wired literal can change value but cannot change type');
    drag(false);assert(w.document.querySelector('.dq-wire-hit[data-from=v]'));
    historyKey(w,'undo');assert(!w.document.querySelector('.dq-wire-hit[data-from=v]'));assert(w.document.querySelector('.dq-wire-hit[data-from=start]'));assert.equal(w.document.querySelector('[data-node-id=v] select').value,'Text');assert.equal(calls.length,1);
});
test('handler shared value cannot change type to satisfy a conflicting input-first connection',async t=>{
    const data=fixture(),g=data.configuration.handlers[0].graph;data.templates.push({kind:'Literal',inputs:{},outputs:{value:'Boolean'}},{kind:'Condition',inputs:{values:'Text'},outputs:{out:'Boolean'}});g.nodes.push({id:'v',kind:'Literal',factType:'Text',text:'keep',x:40,y:300},{id:'compare',kind:'Condition',inputType:'Text',x:400,y:300});g.wires.push({from:'v',output:'value',to:'compare',input:'values'});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:undefined);w.document.querySelector('[data-node-id=v] [data-output]').getBoundingClientRect=()=>({x:190,y:90,width:20,height:20});w.document.querySelector('[data-node-id=wait] [data-input]').dispatchEvent(new w.MouseEvent('pointerdown',{button:0,bubbles:true,cancelable:true,clientX:20,clientY:20}));const viewport=w.document.querySelector('.dq-workflow-viewport');for(const type of ['pointermove','pointerup'])viewport.dispatchEvent(new w.MouseEvent(type,{bubbles:true,clientX:200,clientY:100}));
    assert(w.document.querySelector('.dq-wire-hit[data-from=start]'));assert.equal(w.document.querySelectorAll('.dq-wire-hit[data-from=v]').length,1);assert.equal(w.document.querySelector('[data-node-id=v] .dq-value-type').textContent,'Text');assert.equal(calls.length,1);
});
test('handler history is shortcut-only, supports native modifier variants and never consumes text undo',async t=>{
    const {w,calls}=await setup(t),root=w.document.querySelector('[data-workflow-settings]');assert(!button(w,'Undo'));assert(!button(w,'Redo'));
    const input=[...w.document.querySelectorAll('input')].find(e=>e.previousElementSibling?.textContent==='Name');input.value='Keyboard draft';input.dispatchEvent(new w.Event('input'));const textUndo=new w.KeyboardEvent('keydown',{key:'z',ctrlKey:true,bubbles:true,cancelable:true});input.dispatchEvent(textUndo);assert(!textUndo.defaultPrevented);assert.equal(input.value,'Keyboard draft');
    input.focus();const viewport=w.document.querySelector('.dq-workflow-viewport');viewport.dispatchEvent(new w.MouseEvent('pointerdown',{button:0,bubbles:true,cancelable:true}));assert.equal(w.document.activeElement,viewport);viewport.dispatchEvent(new w.MouseEvent('pointercancel',{bubbles:true}));
    w.document.activeElement.dispatchEvent(new w.KeyboardEvent('keydown',{key:'z',metaKey:true,bubbles:true,cancelable:true}));assert.equal([...w.document.querySelectorAll('input')].find(e=>e.previousElementSibling?.textContent==='Name').value,'Default');root.dispatchEvent(new w.KeyboardEvent('keydown',{key:'y',ctrlKey:true,bubbles:true,cancelable:true}));assert.equal([...w.document.querySelectorAll('input')].find(e=>e.previousElementSibling?.textContent==='Name').value,'Keyboard draft');assert.equal(calls.length,1);
});
test('canvas handler gates preserve historical graph data when saving',async t=>{
    const data=fixture();data.templates.push({kind:'And',inputs:{in:'Boolean'},outputs:{out:'Boolean'}});data.configuration.handlers[0].enabled=false;data.configuration.handlers[0].graph.nodes.push({id:'gate',kind:'And',name:'Historical custom gate',x:900,y:40});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:c.method==='PUT'?{configuration:c.body.configuration}:undefined);
    button(w,'Save handlers and entry points').click();await turn();assert.equal(calls.find(c=>c.method==='PUT').body.configuration.handlers[0].graph.nodes.find(n=>n.id==='gate').name,'Historical custom gate');
});
test('draft history bounds retained snapshots, groups transactions and clears redo on new edits',t=>{
    const dom=new JSDOM('',{runScripts:'outside-only'});t.after(()=>dom.window.close());dom.window.eval(canvasSource);
    let value='0';const h=dom.window.RemovalCanvas.history(()=>value,v=>value=v);h.reset();
    for(let i=1;i<=50;i++){value=String(i);h.record();}let count=0;while(h.canUndo){h.undo();count++;}assert.equal(count,40);assert.equal(value,'10');
    h.reset();h.transaction(()=>{value='one';h.record();value='two';h.record();});h.undo();assert.equal(value,'10');h.redo();assert.equal(value,'two');
    h.undo();value='replacement';h.record();assert(!h.canRedo);h.clear();assert(!h.canUndo);assert(!h.canRedo);
    value='x'.repeat(3*1024*1024);h.reset();value='small';h.record();assert(!h.canUndo,'oversized snapshot is not retained');
});
test('preview identity retains shared and repeated graph references without flattening or dropping nodes',t=>{
    const dom=new JSDOM('',{runScripts:'outside-only'});t.after(()=>dom.window.close());dom.window.eval(canvasSource);
    const nodes=[{id:'fact',kind:'Fact',inputs:[]},{id:'c',kind:'Condition',inputs:['fact']},{id:'all',kind:'And',inputs:['c','c']},{id:'any',kind:'Or',inputs:['all','c','missing']},{id:'unused',kind:'Unsupported',inputs:[]},{id:'out',kind:'Remove',inputs:['any']}],before=JSON.stringify(nodes);
    const planned=JSON.parse(JSON.stringify(dom.window.RemovalCanvas.previewGraph({nodes})));assert.equal(JSON.stringify(nodes),before);
    assert.deepEqual(planned.nodes,nodes);
});
test('handler canvas draft history retains branches and unsupported nodes',async t=>{
    const data=fixture();data.templates.push({kind:'And',inputs:{in:'Boolean'},outputs:{out:'Boolean'}},{kind:'Or',inputs:{in:'Boolean'},outputs:{out:'Boolean'}});data.configuration.handlers[0].enabled=false;data.configuration.handlers[0].graph.nodes.push({id:'gate',kind:'And',name:'All',x:40,y:400},{id:'unsupported',kind:'Unsupported',unsupportedPayload:'retained'});data.configuration.handlers[0].graph.wires.push({from:'start',output:'out',to:'gate',input:'in'},{from:'gate',output:'out',to:'wait',input:'in'});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:c.method==='PUT'?{configuration:c.body.configuration}:undefined);
    const title=[...w.document.querySelectorAll('input')].find(e=>e.previousElementSibling?.textContent==='Name');
    title.value='Changed'; title.dispatchEvent(new w.Event('input'));await turn();historyKey(w,'undo');await turn();
    assert.equal(calls.length,1);button(w,'Save handlers and entry points').click();await turn();const graph=calls.find(c=>c.method==='PUT').body.configuration.handlers[0].graph;assert.equal(graph.nodes.find(n=>n.id==='gate').kind,'And');assert.equal(graph.nodes.find(n=>n.id==='unsupported').unsupportedPayload,'retained');assert.deepEqual(graph.wires,data.configuration.handlers[0].graph.wires);
});
test('handler history cannot replay preview/save commands or restore a previous native session',async t=>{
    const {w,calls,switchAccount}=await setup(t,c=>c.path.endsWith('/preview')?{report:{trace:[]},yaml:'old-preview'}:undefined);
    const name=[...w.document.querySelectorAll('input')].find(e=>e.previousElementSibling?.textContent==='Name');name.value='Draft';name.dispatchEvent(new w.Event('input'));
    button(w,'Test / Preview').click();await turn();const before=calls.length;historyKey(w,'undo');await turn();assert.equal(calls.length,before);assert(!w.document.body.textContent.includes('old-preview'));
    switchAccount();historyKey(w,'redo');await turn();assert.equal(calls.length,before);assert(!w.document.querySelector('[data-node-id]'));
});
async function setup(t, respond) {
    const dom = new JSDOM('<main id="deletionQueueAdmin"><section data-rule-overview></section><section data-workspace-panel="manual"><div data-manual-workspace><div data-workflow-settings></div></div></section></main>', { url: 'https://native.test/web/', runScripts: 'outside-only' });
    // Scripted events do not start a native pointer; the fixture dispatches moves to their intended targets.
    dom.window.Element.prototype.setPointerCapture = () => {};
    dom.window.Element.prototype.releasePointerCapture = () => {};
    t.after(() => dom.window.close()); const w = dom.window, calls = []; let token = 'session-a'; w.confirm = () => true;
    w.structuredClone = structuredClone;
    w.DeletionRequestsUI = { confirm: async () => w.confirm(), notify: () => {} };
    let saved;
    w.ApiClient = { accessToken: () => token, getUrl: path => path, ajax: async options => {
        const call = { method: options.type, path: options.url, body: options.data ? JSON.parse(options.data) : undefined }; calls.push(call);
        if (call.method === 'GET') {
            const data = await respond?.(call) ?? fixture();
            const { configuration } = data;
            const { handlers, entryPoints } = configuration;
            saved = { version: 1, revision: configuration.revision, automatic: [], manual: entryPoints.map(({ handlerId, ...entry }) => {
                const handler = handlers.find(value => value.id === handlerId);
                return { ...entry, enabled: entry.enabled && handler.enabled, requestPriority: handler.manualPriority ?? 100, graph: handler.graph };
            }) };
            return { ...data, ruleWorkflows: saved, standardGraph: handlers[0].graph };
        }
        if (call.method === 'PUT') {
            assert.equal(call.path, 'DeletionQueue/admin/workflows/rules');
            const { manual, automatic, removeManual, removeAutomatic } = call.body;
            const merge = (before, after, removed, key) => [...before.filter(value =>
                !removed.includes(value[key]) && !after.some(item => item[key] === value[key])), ...after];
            const next = {
                version: saved.version, revision: saved.revision + 1,
                manual: merge(saved.manual, manual, removeManual, 'id'), automatic: merge(saved.automatic, automatic, removeAutomatic, 'ruleId')
            };
            // Some graph-editor cases inspect the complete resulting graph, even for an empty patch.
            Object.defineProperty(call.body, 'configuration', { value: {
                revision: call.body.revision, entryPoints: next.manual,
                handlers: next.manual.map(rule => ({ ...rule, manualPriority: rule.requestPriority }))
            } });
            await respond?.(call);
            saved = next;
            return { configuration: next };
        }
        return await respond?.(call);
    } };
    w.eval(canvasSource);w.eval(routingSource);w.eval(source); await turn();
    const advanced = w.document.querySelector('[data-workflow-blocks]');
    if (advanced) advanced.open = true;
    return { w, calls, switchAccount: () => token = 'session-b' };
}
test('inline workflow setup changes only the chosen automatic rule and never creates workflows on selection', async t => {
    const { w, calls } = await setup(t);
    const page = w.document.querySelector('main');
    const select = id => {
        const host = w.document.createElement('div');
        page.querySelector('section[data-workspace-panel]').append(host);
        page.dispatchEvent(new w.CustomEvent('dq-edit-automatic-workflow', { detail: { id, host } }));
        return host;
    };
    select('first');
    select('second');
    assert(!calls.some(call => call.method === 'PUT'));
    button(w, 'Use standard workflow').click();
    button(w, 'Save rule workflows').click();
    await turn();
    const writes = calls.filter(call => call.method === 'PUT');
    assert.equal(writes.length, 1);
    assert.deepEqual(writes[0].body.automatic.map(rule => rule.ruleId), ['second']);
    assert.deepEqual(writes[0].body.manual, []);
    const first = select('first');
    assert(!first.querySelector('[data-workflow-blocks]'));
    assert(button(w, 'Use standard workflow'));
    assert(select('second').querySelector('[data-workflow-blocks]'));
    assert.equal(calls.filter(call => call.method === 'GET').length, 1);
});
test('opening a manual rule focuses its permissions after loading only if the section is still active', async t => {
    for (const leave of [false, true]) {
        const pending = deferred(), data = fixture();
        const { w, calls } = await setup(t, () => pending.promise);
        installModal(w);
        const page = w.document.querySelector('#deletionQueueAdmin');
        const navigate = section => page.dispatchEvent(new w.CustomEvent('dq-section', { detail: { section } }));
        page.dispatchEvent(new w.CustomEvent('dq-rule-routing', {
            detail: { rules: [], filters: [], libraries: [], saved: data.configuration }
        }));
        navigate('manual');
        page.querySelector('.ar-wiring-card[data-kind=entry]').click();
        if (leave) {
            page.querySelector('[data-workspace-panel=manual]').hidden = true;
            navigate('requests');
        }
        pending.resolve(data);
        await turn();
        const title = page.querySelector('[data-entry-id] legend');
        assert.equal(title.textContent, 'Rule permissions');
        assert.equal(w.document.activeElement === title, !leave);
        assert.deepEqual(calls.map(call => call.method), ['GET']);
    }
});
test('workflow save is deduplicated and revision/confirmation bound', async t => {
    const wait = deferred(); const { w, calls } = await setup(t, c => c.method === 'PUT' ? wait.promise : undefined);
    const save = button(w, 'Save handlers and entry points'); save.click(); save.click(); await turn();
    const saved = calls.filter(c => c.method === 'PUT'); assert.equal(saved.length, 1); assert.equal(saved[0].body.configuration.revision, 4);
    assert.equal(saved[0].body.confirmChanges, true); assert.match(saved[0].body.commandId, /^[a-f0-9-]{36}$/);
    wait.resolve({ configuration: { ...fixture().configuration, revision: 5 } }); await turn();
    assert.equal(w.document.querySelector('[role=status]').textContent, 'Saved.');
});
test('handler input picker keeps wiring local until confirmed save and closes on section navigation', async t => {
    const {w,calls} = await setup(t, c => c.method === 'PUT' ? { configuration: c.body.configuration } : undefined);
    installModal(w);
    const target = () => w.document.querySelector('[data-node-id=wait]');
    target().querySelector('.dq-eject').click();
    target().querySelector('[data-input]').click();
    w.document.querySelector('main').dispatchEvent(new w.CustomEvent('dq-section', { detail: { section: 'requests' } }));
    assert(!w.document.querySelector('.dq-wire-picker'));
    assert(!target().querySelector('.dq-eject'));

    target().querySelector('[data-input]').click();
    const picker = w.document.querySelector('.dq-wire-picker[open]');
    const select = picker.querySelector('select');
    assert.deepEqual([...select.options].slice(1).map(option => option.textContent), ['Entry · Result']);
    select.selectedIndex = 1;
    select.dispatchEvent(new w.Event('change'));
    button(w, 'Connect').click();
    assert.equal(calls.length, 1);

    button(w, 'Save handlers and entry points').click();
    await turn();
    assert.deepEqual(calls.find(call => call.method === 'PUT').body.configuration.handlers[0].graph.wires,
        fixture().configuration.handlers[0].graph.wires);
});
test('handler artwork can name a typed wire before the preset declares it', async t => {
    const data = fixture(), graph = data.configuration.handlers[0].graph;
    data.artworkPresets = [{ id: 'art', name: 'Fixture artwork', inputs: [] }];
    data.templates.push({ kind: 'Action', inputs: { in: 'Boolean' }, outputs: { out: 'Boolean' } });
    graph.nodes.push(
        { id: 'source', kind: 'Literal', factType: 'Number', number: 42, x: 40, y: 300 },
        { id: 'art', kind: 'Action', actionKind: 'UpdateArtwork', presetId: 'art', artworkInputs: [], x: 500, y: 300 });
    graph.wires.push({ from: 'start', output: 'out', to: 'art', input: 'in' });
    const { w, calls } = await setup(t, c => c.method === 'GET' ? data : { configuration: c.body.configuration });
    installModal(w);
    const source = () => w.document.querySelector('[data-node-id=source] [data-output]');
    const add = () => w.document.querySelector('[data-node-id=art] .dq-add-art-input');
    source().click();
    add().click();
    const dialog = w.document.querySelector('.dq-art-input-name');
    assert.match(dialog.textContent, /Number/);
    dialog.querySelector('input').value = 'score';
    dialog.querySelector('button[type=submit],button').click();
    assert(w.document.querySelector('[data-node-id=art] [data-input="value-score"]'));
    assert(!calls.some(call => call.method === 'PUT'));
    historyKey(w, 'undo');
    assert(!w.document.querySelector('[data-node-id=art] [data-input="value-score"]'));
    historyKey(w, 'redo');
    button(w, 'Save handlers and entry points').click();
    await turn();
    button(w, 'Continue').click();
    await turn();
    const saved = calls.find(call => call.method === 'PUT').body.configuration.handlers[0].graph;
    assert.deepEqual(saved.nodes.find(node => node.id === 'art').artworkInputs, [{ name: 'score', type: 'Number' }]);
    assert.deepEqual(saved.wires.at(-1), { from: 'source', output: 'value', to: 'art', input: 'value-score' });
});
test('canvas save shortcut uses the same confirmation and ignores repeated presses',async t=>{
    const {w,calls}=await setup(t,c=>c.method==='PUT'?{configuration:c.body.configuration}:undefined);
    const canvas=w.document.querySelector('.dq-workflow-viewport');
    const priority = [...w.document.querySelectorAll('input')].find(input => input.previousElementSibling?.textContent === 'Shared request priority');
    priority.value = '101';
    priority.dispatchEvent(new w.Event('input'));
    const press=(repeat=false)=>canvas.dispatchEvent(new w.KeyboardEvent('keydown',{key:'s',ctrlKey:true,bubbles:true,cancelable:true,repeat}));
    w.confirm=()=>false;assert.equal(press(),false);await turn();assert(!calls.some(c=>c.method==='PUT'));
    w.confirm=()=>true;press(true);assert(!calls.some(c=>c.method==='PUT'));
    press();press();await turn();
    const saves=calls.filter(c=>c.method==='PUT');assert.equal(saves.length,1);assert.equal(saves[0].body.confirmChanges,true);
    assert.equal(saves[0].body.configuration.revision,fixture().configuration.revision);
});
test('rule contribution priorities remain draft-only until a confirmed revision-bound save', async t => {
    const { w, calls } = await setup(t, c => c.method === 'PUT' ? { configuration: c.body.configuration } : undefined);
    const input = name => [...w.document.querySelectorAll('input')].find(e => e.previousElementSibling?.textContent === name);
    const priority = input('Shared request priority');
    assert.equal(priority.value, '100');
    priority.value = '1000001';
    priority.dispatchEvent(new w.Event('input'));
    button(w, 'Save handlers and entry points').click(); await turn();
    assert(!calls.some(c => c.method === 'PUT'));
    priority.value = '50'; priority.dispatchEvent(new w.Event('input'));
    assert(!calls.some(c => c.method === 'PUT'));
    button(w, 'Save handlers and entry points').click(); await turn();
    const saved = calls.find(c => c.method === 'PUT').body;
    assert.equal(saved.revision, 4); assert.equal(saved.confirmChanges, true);
    assert.equal(saved.manual[0].requestPriority, 50);
    assert.deepEqual(saved.automatic, []);
    assert(!calls.some(c => /execute|submit/.test(c.path)));
});
test('inline block titles are draft-only, cancel safely and participate in undo/redo without replaying commands',async t=>{
    const {w,calls}=await setup(t,c=>c.method==='PUT'?{configuration:c.body.configuration}:undefined);
    const rename=()=>w.document.querySelector('[data-node-id=start] .dq-editable-title').click();rename();let input=w.document.querySelector('[aria-label="Block title"]');input.value='Cancelled';input.dispatchEvent(new w.KeyboardEvent('keydown',{key:'Escape',bubbles:true}));assert.equal(w.document.querySelector('[data-node-id=start] .dq-editable-title').textContent,'Entry');
    rename();input=w.document.querySelector('[aria-label="Block title"]');input.value='<b>Reviewed entry</b>';input.dispatchEvent(new w.KeyboardEvent('keydown',{key:'Enter',bubbles:true}));assert(!w.document.querySelector('[data-node-id=start] header b'));assert.equal(calls.length,1);
    historyKey(w,'undo');assert.equal(w.document.querySelector('[data-node-id=start] .dq-editable-title').textContent,'Entry');historyKey(w,'redo');assert.equal(w.document.querySelector('[data-node-id=start] .dq-editable-title').textContent,'<b>Reviewed entry</b>');
    button(w,'Save handlers and entry points').click();await turn();assert.equal(calls.find(c=>c.method==='PUT').body.configuration.handlers[0].graph.nodes[0].name,'<b>Reviewed entry</b>');
});
test('rewiring a handler destination undoes the entire connection change in one step',async t=>{
    const data=fixture();data.configuration.handlers[0].enabled=false;data.configuration.handlers[0].graph.nodes.push({id:'other',kind:'Wait',name:'Other',x:900,y:40});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:c.method==='PUT'?{configuration:c.body.configuration}:undefined);
    const viewport=w.document.querySelector('.dq-workflow-viewport'),destination=w.document.querySelector('[data-node-id=other] [data-input]');
    destination.getBoundingClientRect=()=>({x:90,y:90,width:20,height:20,left:90,top:90,right:110,bottom:110});
    const hit=w.document.querySelector('.dq-workflow-wires .dq-wire-hit');assert(hit);
    hit.dispatchEvent(new w.MouseEvent('pointerdown',{button:0,bubbles:true,clientX:0,clientY:0}));viewport.dispatchEvent(new w.MouseEvent('pointermove',{bubbles:true,clientX:100,clientY:100}));viewport.dispatchEvent(new w.MouseEvent('pointerup',{bubbles:true,clientX:100,clientY:100}));
    historyKey(w,'undo');await turn();button(w,'Save handlers and entry points').click();await turn();
    assert.deepEqual(calls.find(c=>c.method==='PUT').body.configuration.handlers[0].graph.wires,[{from:'start',output:'out',to:'wait',input:'in'}]);
});
test('inline handler metadata editing removes incompatible wires and saves only the edited draft', async t => {
    const data=fixture();data.facts=[{id:'flag',label:'Available',type:'Boolean'},{id:'size',label:'Size',type:'Number'}];data.templates.push({kind:'Fact',inputs:{},outputs:{value:'Boolean'}});
    data.configuration.handlers[0].graph.nodes.push({id:'fact',kind:'Fact',name:'Metadata',field:'flag',factType:'Boolean'});
    data.configuration.handlers[0].graph.wires.push({from:'fact',output:'value',to:'wait',input:'in'});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:c.method==='PUT'?{configuration:c.body.configuration}:undefined);
    const card=w.document.querySelector('[data-node-id="fact"]');const metadata=[...card.querySelectorAll('select')].find(s=>[...s.options].some(o=>o.value==='size'));metadata.value='size';metadata.dispatchEvent(new w.Event('change'));await turn();
    assert.equal(calls.length,1);button(w,'Save handlers and entry points').click();await turn();const graph=calls.find(c=>c.method==='PUT').body.configuration.handlers[0].graph;
    assert.equal(graph.nodes.find(n=>n.id==='fact').field,'size');assert(!graph.wires.some(w=>w.from==='fact'));assert.equal(graph.wires.length,1);
});
test('preview sends only graph and selected evidence, never an execute or submit command', async t => {
    const { w, calls } = await setup(t, c => c.path.endsWith('/preview') ? { report: { trace: [] }, yaml: 'previewOnly: true' } : undefined);
    button(w, 'Test / Preview').click(); await turn(); const previews = calls.filter(c => c.method === 'POST');
    assert.equal(previews.length, 1); assert.equal(previews[0].path, 'DeletionQueue/admin/workflows/preview');
    assert.deepEqual(Object.keys(previews[0].body).sort(), ['graph', 'proposalId']); assert.equal(previews[0].body.proposalId, null);
    const report = w.document.querySelector('[data-preview-report]');
    report.open = true;
    [...report.querySelectorAll('details')].find(details => details.firstElementChild.textContent === 'Raw YAML').open = true;
    await turn();
    assert(!calls.some(c => /execute|submit|proposals/.test(c.path))); assert(report.textContent.includes('previewOnly: true'));
});
test('switching sessions cannot save a retained graph or apply delayed preview evidence', async t => {
    const wait = deferred(); const { w, calls, switchAccount } = await setup(t, c => c.path.endsWith('/preview') ? wait.promise : undefined);
    const save = button(w, 'Save handlers and entry points'); button(w, 'Test / Preview').click(); await turn(); switchAccount();
    wait.resolve({ report: { trace: [] }, yaml: 'stale-private-evidence' }); await turn(); save.click(); await turn();
    assert(!w.document.body.textContent.includes('stale-private-evidence')); assert(!calls.some(c => c.method === 'PUT'));
    assert.match(w.document.body.textContent, /Account changed/);
});
test('closing and reopening during a read fences old data and reloads once', async t => {
    const wait = deferred(); let first = true; const { w, calls } = await setup(t, () => first ? wait.promise : undefined);
    const page = w.document.querySelector('main'); page.dispatchEvent(new w.Event('viewhide')); page.dispatchEvent(new w.Event('viewshow')); page.dispatchEvent(new w.Event('pageshow'));
    first = false; wait.resolve({ ...fixture(), status: 'stale-response' }); await turn();
    assert.equal(calls.length, 2); assert(!w.document.body.textContent.includes('stale-response'));
    assert(button(w, 'Save handlers and entry points'));
});
test('opening the handler AI guide preserves the graph and sends no requests', async t => {
    const { w, calls } = await setup(t, c => c.method === 'PUT' ? { configuration: c.body.configuration } : undefined);
    button(w, 'AI guide').click();await turn();assert.equal(calls.length,1);
    const guide=w.document.querySelector('[data-authoring-guide]');assert(guide.open);assert.match(guide.textContent,/media.lastPlayedByUser/);
    button(w, 'Save handlers and entry points').click(); await turn(); assert.deepEqual(calls.find(c => c.method === 'PUT').body.configuration.handlers[0].graph, fixture().configuration.handlers[0].graph);
});
test('handler last-play input changes only the confirmed saved graph and removes incompatible reference wires', async t => {
    const data=fixture(); data.comparisons=[{type:'Boolean',operators:['equals']},{type:'UserDates',operators:['older-days','is-unknown']}];
    data.templates.push({kind:'Condition',inputs:{values:'Boolean'},outputs:{out:'Boolean'}});
    data.configuration.handlers[0].graph.nodes.push({id:'compare',kind:'Condition',name:'Comparison',inputType:'Boolean',operator:'equals',x:1000,y:30});
    data.configuration.handlers[0].graph.wires.push({from:'start',output:'out',to:'compare',input:'values'});
    const {w,calls}=await setup(t,c=>c.method==='GET'?data:c.method==='PUT'?{configuration:c.body.configuration}:undefined);
    const mode=[...w.document.querySelectorAll('[data-node-id=compare] label')].find(l=>l.textContent.includes('last play of this media'));
    mode.querySelector('input').click();assert(w.document.querySelector('[data-node-id=compare] [data-input=users]'));
    assert(!calls.some(c=>c.method==='PUT'));
    button(w,'Save handlers and entry points').click();await turn();
    assert.equal(w.document.activeElement.dataset.nodeId,'compare');
    assert.match(w.document.querySelector('[role=status]').textContent,/connect/i);
    assert(!calls.some(c=>c.method==='PUT'));
    [...w.document.querySelectorAll('label')].find(l=>l.textContent==='Enabled').querySelector('input').click();
    button(w,'Save handlers and entry points').click();await turn();
    const handler=calls.find(c=>c.method==='PUT').body.configuration.handlers[0];
    assert.equal(handler.enabled,false);
    const graph=handler.graph;
    assert.equal(graph.nodes.find(n=>n.id==='compare').field,'media.lastPlayedByUser');assert(!graph.wires.some(w=>w.to==='compare'));
});
test('failed save is never automatically retried', async t => {
    const { w, calls } = await setup(t, c => { if (c.method === 'PUT') throw new Error('fixture failure'); });
    button(w, 'Save handlers and entry points').click(); await turn(); await turn();
    assert.equal(calls.filter(c => c.method === 'PUT').length, 1); assert.match(w.document.querySelector('[role=status]').textContent, /Could not complete/);
});
test('saving live request-state integration does not claim that handlers can execute removal', async t => {
    const { w, calls } = await setup(t, c => c.method === 'PUT' ? { configuration: c.body.configuration, requestStateIntegrated: true, executionIntegrated: false } : undefined);
    button(w, 'Save handlers and entry points').click(); await turn();
    assert.equal(calls.filter(c => c.method === 'PUT').length, 1);
    assert.equal(w.document.querySelector('[role=status]').textContent, 'Saved.');
    assert(!calls.some(c => /execute|proposals/.test(c.path)));
});
test('section switching does not fire page navigation or discard an unsaved rule', async t => {
    const { w, calls } = await setup(t, c => c.method === 'PUT' ? { configuration: c.body.configuration } : undefined);
    const page = w.document.querySelector('main');
    w.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    w.HTMLDialogElement.prototype.close = function () { this.open = false; this.dispatchEvent(new w.Event('close')); };
    const nav = w.document.createElement('nav'); nav.dataset.workspaceNav = ''; nav.innerHTML = '<button data-workspace-tab="manual">Manual rules</button><button data-workspace-tab="requests">Requests</button>';
    const requestPanel = w.document.createElement('section'); requestPanel.dataset.workspacePanel = 'requests'; page.append(nav, requestPanel); w.eval(workspaceSource);
    const name = [...w.document.querySelectorAll('input')].find(e => e.previousElementSibling?.textContent === 'Name'); name.value = 'Unsaved synthetic rule'; name.dispatchEvent(new w.Event('input'));
    nav.querySelector('[data-workspace-tab=requests]').click(); nav.querySelector('[data-workspace-tab=manual]').click();
    assert.equal(name.value, 'Unsaved synthetic rule'); assert.equal(calls.length, 1);
    button(w, 'Save handlers and entry points').click(); await turn();
    assert(!w.document.querySelector('dialog[open]'));
    assert.equal(calls.find(c => c.method === 'PUT').body.manual[0].name, 'Unsaved synthetic rule');
});
test('import payload is sent to the disabled-draft endpoint, not persisted directly', async t => {
    const data = fixture(); data.configuration.handlers[0].enabled = false;
    const imported = { version: 1, nodes: [{ id: 'extra', kind: 'Wait', x: 40, y: 40 }], wires: [] };
    const { w, calls } = await setup(t, c => c.method === 'GET' ? data : c.path.endsWith('/import-blocks') ? imported : undefined);
    const text = w.document.querySelector('textarea'); text.value = JSON.stringify(imported);
    button(w, 'Add workflow blocks').click(); await turn();
    assert.equal(calls.filter(c => c.method === 'POST').length, 1); assert.equal(calls.at(-1).path, 'DeletionQueue/admin/workflows/import-blocks');
    assert(!calls.some(c => c.method === 'PUT')); assert.match(w.document.body.textContent, /disabled/);
});

function installModal(w) {
    w.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    w.HTMLDialogElement.prototype.close = function () { this.open = false; this.dispatchEvent(new w.Event('close')); };
    w.eval(workspaceSource);
    w.confirm = () => { throw new Error('Native browser confirmation must not run'); };
}
test('modal confirmation cancels safely on Escape, navigation and native session switching', async t => {
    const { w, calls, switchAccount } = await setup(t); installModal(w);
    const changeActivePriority = () => {
        const priority = [...w.document.querySelectorAll('input')].find(input => input.previousElementSibling?.textContent === 'Shared request priority');
        priority.value = '101';
        priority.dispatchEvent(new w.Event('input'));
    };
    changeActivePriority();
    const save = button(w, 'Save handlers and entry points');
    save.click(); await turn(); assert(w.document.querySelector('dialog[open]'));
    w.document.querySelector('dialog').dispatchEvent(new w.Event('cancel', { cancelable: true })); await turn();
    assert(!calls.some(c => c.method === 'PUT'));
    save.click(); await turn(); w.document.querySelector('main').dispatchEvent(new w.Event('viewhide')); await turn();
    assert(!w.document.querySelector('dialog')); assert(!calls.some(c => c.method === 'PUT'));
    w.document.querySelector('main').dispatchEvent(new w.Event('viewshow')); await turn();
    changeActivePriority();
    button(w, 'Save handlers and entry points').click(); await turn(); switchAccount(); button(w, 'Continue').click(); await turn();
    assert(!calls.some(c => c.method === 'PUT')); assert(!w.document.querySelector('dialog'));
});
test('deleting a workflow block is undoable without confirmation and removes its wires from the saved command', async t => {
    const { w, calls } = await setup(t, c => c.method === 'PUT' ? { configuration: c.body.configuration } : undefined); installModal(w);
    w.document.querySelector('[data-node-id]').dispatchEvent(new w.MouseEvent('contextmenu',{bubbles:true,cancelable:true}));button(w, 'Delete block').click(); await turn();
    assert(!w.document.querySelector('dialog'));assert.equal(w.document.querySelectorAll('[data-node-id]').length,1);
    historyKey(w,'undo');await turn();assert.equal(w.document.querySelectorAll('[data-node-id]').length,2);
    historyKey(w,'redo');await turn();assert.equal(w.document.querySelectorAll('[data-node-id]').length,1);
    assert(!calls.some(c => c.method !== 'GET'));
    [...w.document.querySelectorAll('label')].find(l=>l.textContent==='Enabled').querySelector('input').click();
    button(w, 'Save handlers and entry points').click(); await turn(); button(w, 'Continue').click(); await turn();
    const graph = calls.find(c => c.method === 'PUT').body.configuration.handlers[0].graph;
    assert.deepEqual(graph.nodes.map(n => n.id), ['wait']); assert.deepEqual(graph.wires, []);
});
test('a busy handler read supports one explicit reload without automatic retry or rendering upstream prose', async t => {
    let attempts = 0;
    const { w, calls } = await setup(t, c => { if (c.method === 'GET' && attempts++ === 0) throw { status: 429, responseJSON: { code: 'QueueBusy', message: '<unsafe upstream prose>' } }; });
    installModal(w);
    const message = w.DeletionRequestsUI.failure({ status: 429, responseJSON: { code: 'QueueBusy', message: '<unsafe upstream prose>' } });
    assert.match(message, /Wait a moment/); assert.doesNotMatch(message, /unsafe upstream prose/);
    assert.equal(calls.length, 1); assert(!w.document.body.textContent.includes('unsafe upstream prose'));
    const retry = button(w, 'Retry loading handlers'), save = button(w, 'Save handlers and entry points');
    assert(save.disabled); assert.equal(retry.parentElement, save.parentElement);
    retry.click(); await turn();
    assert.equal(calls.length, 2); assert(button(w, 'Save handlers and entry points'));
});
test('adding, editing and removing a manual entry keeps its draft open without reloading or saving', async t => {
    const {w,calls}=await setup(t);
    const page = w.document.querySelector('#deletionQueueAdmin');
    page.dispatchEvent(new w.CustomEvent('dq-section', { detail: { section: 'manual' } }));
    const entries=()=>w.document.querySelector('[data-manual-entries]');
    button(w,'Add entry point').click();
    assert.equal(w.document.activeElement.value,'Selected accounts');
    const match=entries().querySelector('[data-entry-id] select'); assert.equal(match.value,'Users');
    match.value='Property'; match.dispatchEvent(new w.Event('change'));
    assert.equal(w.document.activeElement.value,'Property');
    assert(entries().querySelector('[data-entry-id] [id]'));
    button(w,'Remove rule').click();
    assert.equal(entries().querySelector('[data-entry-id]').dataset.entryId,'default');
    assert.equal(w.document.querySelectorAll('.ar-wiring-card[data-kind=entry]').length,1);
    assert.equal(calls.length,1);
});
test('manual entry account picker searches without dropping selections and applies only a current, confirmed draft', async t => {
    const data=fixture(), existing='11111111-1111-1111-1111-111111111111', another='22222222-2222-2222-2222-222222222222';
    Object.assign(data.configuration.entryPoints[0],{kind:'Users',users:[existing]});
    data.users=[{id:existing,name:'Fixture Alpha',enabled:true},{id:another,name:'Fixture Beta',enabled:true}];
    const {w,calls,switchAccount}=await setup(t,c=>c.method==='PUT'?{configuration:c.body.configuration}:data);
    installModal(w);
    w.document.querySelector('#deletionQueueAdmin').dispatchEvent(new w.CustomEvent('dq-section', { detail: { section: 'manual' } }));
    w.document.querySelector('.ar-wiring-card[data-kind=entry]').click();
    const open=()=>button(w,'Choose accounts · 1 selected').click();
    const pick=()=>{
        const search=w.document.querySelector('dialog input[type=search]');
        assert.equal(w.document.activeElement,search);
        search.value='beta';search.dispatchEvent(new w.Event('input'));
        const choices=[...w.document.querySelectorAll('dialog .dq-user-choices label:not([hidden])')];
        assert.equal(choices.length,1);assert.match(choices[0].textContent,/Fixture Beta/);
        choices[0].querySelector('input').click();
    };
    open();pick();button(w,'Cancel').click();await turn();assert(button(w,'Choose accounts · 1 selected'));
    open();pick();button(w,'Use selection').click();await turn();
    const chooser=button(w,'Choose accounts · 2 selected');assert.equal(w.document.activeElement,chooser);
    assert.equal(calls.length,1);
    button(w,'Save handlers and entry points').click();await turn();button(w,'Continue').click();await turn();
    assert.deepEqual(calls.find(c=>c.method==='PUT').body.configuration.entryPoints[0].users,[existing,another]);
    button(w,'Choose accounts · 2 selected').click();switchAccount();button(w,'Use selection').click();await turn();
    assert.equal(calls.length,2);assert(!w.document.querySelector('dialog'));
});
test('handler Delete/Backspace affects only a focused draft block, never text input or persisted requests', async t => {
    const { w, calls } = await setup(t); installModal(w);
    const card = w.document.querySelector('[data-node-id]'); card.focus();
    const input = w.document.querySelector('input'); input.dispatchEvent(new w.KeyboardEvent('keydown', { key: 'Backspace', bubbles: true })); await turn();
    assert(!w.document.querySelector('dialog')); assert.equal(w.document.querySelectorAll('[data-node-id]').length, 2);
    card.dispatchEvent(new w.KeyboardEvent('keydown', { key: 'Delete', bubbles: true, cancelable: true })); await turn();
    assert.equal(w.document.querySelectorAll('[data-node-id]').length, 1); assert(!calls.some(c => c.method !== 'GET'));
});
