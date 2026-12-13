(function () {
    'use strict';
    const page = document.getElementById('deletionQueueAdmin'), root = page?.querySelector('[data-workflow-settings]');
    if (!root || root.dataset.bound) return; root.dataset.bound = 'true';
    const handlersHost = root.parentElement, manualHost = page.querySelector('[data-manual-workspace]');
    let active = true, epoch = 0, token = ApiClient.accessToken(), busy = false, config, catalog, selected = '', selectedNode = '', dirty = false;
    let trace = [], previewYaml = '', previewTarget = '', sourcePort = null;
    const newId = window.RemovalCanvas.id;
    let boxed=new Set(),canvasNotice=()=>{};
    const ui = () => window.DeletionRequestsUI;
    const visible = () => !root.closest('[data-workspace-panel]')?.hidden;
    const make = (tag, text, cls) => { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; if (cls) e.className = cls; return e; };
    const normalize = v => Array.isArray(v) ? v.map(normalize) : v && typeof v === 'object' ? Object.fromEntries(Object.entries(v).map(([k, x]) => [k[0].toLowerCase() + k.slice(1), normalize(x)])) : v;
    const status = make('p', 'Loading handlers…'), controls = make('fieldset', undefined, 'dq-editor-controls'), body = make('div');
    status.className = 'dq-page-status'; status.setAttribute('role', 'status'); status.setAttribute('aria-live', 'polite'); controls.append(body); root.append(status, controls);
    const handler = () => config?.handlers.find(h => h.id === selected);
    const graph = () => handler()?.graph;
    let overview, overviewScroll = [0, 0], requestedHandler, selectedEntry;
    const manual = () => root.parentElement === manualHost;
    function paintOverview() {
        const host = body.querySelector('[data-handler-overview]');
        if (!host) return;
        if (overview?.viewport.isConnected) overviewScroll = [overview.viewport.scrollLeft, overview.viewport.scrollTop];
        overview?.dispose();
        const routing = window.RemovalRouting;
        overview = routing.mount(host, {
            ...routing.readRules?.() || { filters: [], rules: [], libraries: [] },
            handlers: config.handlers, entryPoints: config.entryPoints,
            selected: manual() ? { kind: 'entry', id: selectedEntry } : { kind: 'handler', id: selected },
            edit(kind, id) {
                if (busy || !current(epoch)) return;
                if (kind === 'handler') editHandler(id);
                else if (kind === 'entry') editEntry(id);
                else page.dispatchEvent(new CustomEvent('dq-edit-rule-card', { detail: { kind, id } }));
            }
        });
        [overview.viewport.scrollLeft, overview.viewport.scrollTop] = overviewScroll;
    }
    function selectHandler(id) {
        if (!config?.handlers.some(h => h.id === id)) return;
        selected = id; selectedNode = ''; boxed.clear(); live.clear(); sourcePort = null;
        render();
        body.querySelector('[data-handler-title]')?.focus();
    }
    page.addEventListener('dq-rule-routing-changed', () => { if (visible() && current(epoch)) paintOverview(); });
    function editHandler(id) {
        if (!current(epoch)) return;
        if (!config) requestedHandler = id;
        page.querySelector('[data-workspace-tab="handlers"]')?.click();
        if (config) selectHandler(id);
    }
    function editEntry(id) {
        if (!current(epoch)) return;
        selectedEntry = id;
        page.querySelector('[data-workspace-tab="manual"]')?.click();
        if (!config) return;
        render();
        body.querySelector('[data-entry-id] input')?.focus();
    }
    page.addEventListener('dq-edit-handler', event => editHandler(event.detail));
    page.addEventListener('dq-edit-entry', event => editEntry(event.detail));
    const publishHandlers = () => page.dispatchEvent(new CustomEvent('dq-handlers-saved', {
        detail: {
            handlers: config.handlers.map(({ id, name, enabled, manualPriority, automaticPriority }) => ({ id, name, enabled, manualPriority, automaticPriority })),
            entryPoints: config.entryPoints
        }
    }));
    const snapshot=()=>JSON.stringify({handlers:config?.handlers,entryPoints:config?.entryPoints});
    let savedSnapshot = '', newerConfiguration, retainedDraft;
    function applySavedConfiguration(saved) {
        if (config.revision === saved.revision) return true;
        const baseline = JSON.parse(savedSnapshot);
        const draft = { handlers: config.handlers, entryPoints: config.entryPoints };
        const { result, conflicts } = ui().mergeDraft(baseline, draft, saved, { handlers: 'Handlers', entryPoints: 'Manual entry points' });
        if (conflicts.length) {
            newerConfiguration = saved;
            status.textContent = `Saved changes also affect: ${conflicts.join(', ')}. Your draft is still open. Export it before reloading saved settings to reconcile the changes.`;
            return false;
        }
        config = { ...saved, ...result };
        savedSnapshot = JSON.stringify({ handlers: saved.handlers, entryPoints: saved.entryPoints });
        newerConfiguration = null;
        dirty = snapshot() !== savedSnapshot;
        if (!handler()) selected = config.handlers[0]?.id || '';
        render(); edits.reset();
        return true;
    }
    function activeConfiguration({ handlers, entryPoints }) {
        return JSON.stringify({
            handlers: handlers.filter(handler => handler.enabled).map(({ name, description, graph, ...handler }) =>
                ({ ...handler, graph: window.RemovalCanvas.previewGraph(graph) })),
            entryPoints: entryPoints.filter(entry => entry.enabled).map(({ name, description, ...entry }) => entry)
        });
    }
    const layoutInitialized=new Set();
    const canvasViews=new Map();
    let redrawSignals=()=>{},previewReport=null,reportView;
    const live=window.RemovalCanvas.livePreview(payload=>request('POST','/preview',payload,epoch),preview=>{trace=preview.report?.trace||[];previewYaml=preview.yaml||'';previewReport=preview.report;paintSignals();const note=body.querySelector('[data-preview-state]');if(note)note.textContent='Live preview · read-only'+(previewReport?.evaluatedAt?' · '+previewReport.evaluatedAt:'');},()=>{trace=[];previewYaml='';previewReport=null;body.querySelector('.dq-signal-inspector')?.remove();paintSignals();const note=body.querySelector('[data-preview-state]');if(note)note.textContent=previewTarget?'Updating live preview…':'Select request evidence for live testing.';},()=>{const note=body.querySelector('[data-preview-state]');if(note)note.textContent='Preview unavailable. Review the graph/evidence, or refresh explicitly. No automatic retry.';},()=>current(epoch)&&visible()&&!busy);
    function schedulePreview(force=false){if(manual()||!graph()||!current(epoch)||!visible()||busy||!previewTarget&&!force){live.clear();return;}const errors=issues(graph(),true);if(errors.length){live.clear();const note=body.querySelector('[data-preview-state]');if(note)note.textContent='Complete the graph to preview: '+errors[0].message;return;}const payload={graph:graph(),proposalId:previewTarget||null};live.schedule(payload,force,JSON.stringify({handler:selected,target:previewTarget,graph:window.RemovalCanvas.previewGraph(graph())}));}
    const signalState=value=>!value||value.unavailableReason||['Boolean','Number','Date','Text'].some(kind=>value.kind===kind&&value[kind.toLowerCase()]==null)||['userBooleans','userNumbers','userDates'].some(key=>Object.values(value[key]||{}).some(v=>v==null))?'unavailable':value.kind==='Boolean'?String(value.boolean):'available';
    function paintSignals() {
        const canvas = body.querySelector('.dq-workflow-viewport'), legend = body.querySelector('.dq-test-legend');
        if (canvas) canvas.dataset.testing = String(!!previewReport);
        if (legend) legend.hidden = !previewReport;
        const byId = new Map(trace.map(item => [item.nodeId, item]));
        for (const card of body.querySelectorAll('[data-node-id]')) {
            const values = Object.values(byId.get(card.dataset.nodeId)?.outputs || {}).map(signalState);
            const signal = values.includes('true') ? 'true' : values.includes('available') ? 'available'
                : values.includes('unavailable') ? 'unavailable' : values.length ? 'false' : 'idle';
            window.RemovalCanvas.markSignal(card, signal);
        }
        redrawSignals(); paintReport();
    }
    function inspectNode(n, block){if(!current(epoch)||!visible())return;const observed=trace.find(t=>t.nodeId===n.id);if(!observed&&!defaultFor(n))return;window.RemovalCanvas.inspectSignal(body.querySelector('.dq-canvas-host')||body,label(n),{previewOnly:true,evaluatedAt:previewReport?.evaluatedAt,evidenceAt:previewReport?.evidenceAt,default:defaultFor(n)||undefined,inputs:graph().wires.filter(w=>w.to===n.id).map(w=>({input:w.input,from:label(graph().nodes.find(n=>n.id===w.from)),output:w.output,value:trace.find(t=>t.nodeId===w.from)?.outputs[w.output]??{unavailableReason:'No preview output'}})),outputs:observed?.outputs,state:observed?.state},null,block);}
    const edits=window.RemovalCanvas.history(snapshot,value=>{if(!current(epoch)||busy)return;const focusCanvas=!!document.activeElement?.closest('.dq-workflow-viewport');Object.assign(config,JSON.parse(value));if(!handler())selected=config.handlers[0]?.id||'';selectedNode='';sourcePort=null;trace=[];previewYaml='';dirty=snapshot()!==savedSnapshot;status.textContent='Draft restored · nothing sent';render();if(focusCanvas)body.querySelector('.dq-workflow-viewport')?.focus({preventScroll:true});});
    function current(stamp) { if (!active || stamp !== epoch) return false; if (token !== ApiClient.accessToken()) { hide(); status.textContent = 'Account changed. Reopen settings.'; return false; } return true; }
    async function request(method, suffix, data, stamp) {
        if (!current(stamp)) throw new DOMException('Session changed', 'AbortError');
        const result = await ApiClient.ajax({ url: ApiClient.getUrl('DeletionQueue/admin/workflows' + suffix), type: method, contentType: 'application/json', dataType: 'json', data: data === undefined ? undefined : JSON.stringify(data) });
        if (!current(stamp)) throw new DOMException('Session changed', 'AbortError'); return normalize(result);
    }
    async function run(action) {
        if (busy || !current(epoch)) return; const stamp = epoch; live.clear();busy = true; controls.disabled = true;
        try { await action(stamp); }
        catch (error) { if (current(stamp) && error?.name !== 'AbortError') status.textContent = ui()?.failure?.(error) || 'Could not complete the action. Your draft is still here.'; }
        finally { busy = false; if (current(stamp)) {controls.disabled = false;schedulePreview();} else if (active && stamp !== epoch && ApiClient.accessToken() === token) load(); }
    }
    function changed() { dirty = snapshot()!==savedSnapshot; status.textContent = 'Draft changes · Save to apply';for(const card of body.querySelectorAll('[data-node-id]')){const n=graph()?.nodes.find(n=>n.id===card.dataset.nodeId),summary=card.querySelector('.dq-block-summary');if(n&&summary)summary.textContent=blockSummary(n);}edits.record();schedulePreview(); }
    function button(parent, label, action, primary = false) { const stamp=epoch,b = make('button', label, primary ? 'emby-button raised button-submit' : 'emby-button raised'); b.type = 'button'; b.addEventListener('click', () => {if(!busy&&current(stamp)&&b.isConnected)edits.transaction(action);}); parent.append(b); return b; }
    function field(parent, label, value, action, type = 'text', help) {
        const wrap = make('div', undefined, 'inputContainer'), id = 'dq-field-' + newId();
        wrap.innerHTML = type === 'textarea' ? '<label></label><textarea is="emby-textarea"></textarea>' : '<label></label><input is="emby-input">';
        const title = wrap.querySelector('label'), input = wrap.querySelector('input,textarea'); title.textContent = label;
        title.htmlFor = id; input.id = id; if (type !== 'textarea') input.type = type; input.value = value ?? ''; input.maxLength = type === 'textarea' ? 262144 : 2000;
        input.addEventListener('input', () => { action(type === 'number' ? input.valueAsNumber : input.value); changed(); }); wrap.append(title, input); if (help) wrap.dataset.help = help; parent.append(wrap); return input;
    }
    function check(parent, label, value, action) { const wrap = make('div', undefined, 'checkboxContainer'); wrap.innerHTML = '<label><input is="emby-checkbox" type="checkbox"><span></span></label>'; const input = wrap.querySelector('input'); wrap.querySelector('span').textContent = label; input.checked = !!value; input.addEventListener('change', () => { action(input.checked); changed(); }); parent.append(wrap); return input; }
    function select(parent, label, options, value, action) {
        const wrap = make('div', undefined, 'selectContainer'), id = 'dq-select-' + newId(); wrap.innerHTML = '<label></label><select is="emby-select"></select>'; const title = wrap.querySelector('label'), input = wrap.querySelector('select'); title.textContent = label; title.htmlFor = id; input.id = id;
        for (const choice of options) { const o = make('option', choice.label ?? choice); o.value = choice.value ?? choice; input.append(o); }
        input.value = value ?? ''; input.addEventListener('change', () => action(input.value)); wrap.append(title, input); parent.append(wrap); return input;
    }
    const names = { Start: 'Entry signal', Boolean: 'Fixed switch', Users: 'User list', Fact: 'Metadata', And: 'AND', Or: 'OR', Xor: 'XOR', Not: 'Invert (NOT)', Condition: 'Compare', Consent: 'Ask for consent', Notification: 'Send notification', Decoder: 'Notification counter', Delay: 'Delay', Remove: 'Action', Action: 'Action', Cancel: 'Cancel request', Wait: 'Hold request', Unsupported: 'Unsupported import' };
    const actionNames = { RemoveMedia: 'Remove media', AddToCollection: 'Add to collection', RemoveFromCollection: 'Remove from collection', UpdateArtwork: 'Update artwork', RestoreArtwork: 'Restore artwork', ApplyArtwork: 'Apply legacy artwork' };
    const collectionAction = mode => ['AddToCollection', 'RemoveFromCollection'].includes(mode);
    names.Literal = 'Value';
    const approvalFact = 'approval.satisfied';
    const label = n => !n ? '' : window.RemovalCanvas.logicName(n) ? window.RemovalCanvas.gateLabel(n.kind) :
        n.field === approvalFact ? 'Administrator approved' :
        n.kind === 'Boolean' && ['Administrator approval not required', 'Fixed signal'].includes(n.name) ? names.Boolean :
        (n.kind === 'Wait' && n.name === 'Wait' ? names.Wait : n.name) || names[n.kind] || n.id;
    const durationUnits = [['Days', 86400], ['Hours', 3600], ['Minutes', 60], ['Seconds', 1]];
    const durationParts = seconds => durationUnits.map(([name, scale], i) => {
        const whole = Math.floor((seconds || 0) / scale);
        return [name, i ? whole % (durationUnits[i - 1][1] / scale) : whole, scale];
    });
    const durationLabel = seconds => durationParts(seconds).filter(([, count]) => count)
        .map(([name, count]) => `${count} ${count === 1 ? name.slice(0, -1).toLowerCase() : name.toLowerCase()}`).join(' ') || 'No delay';
    function blockTitle(host, n) {
        if (window.RemovalCanvas.logicName(n)) host.append(window.RemovalCanvas.gateShape(n.kind), make('span', label(n)));
        else if (n.field === approvalFact) host.append(make('span', label(n)));
        else window.RemovalCanvas.editableTitle(host, label(n), value => { n.name = value; changed(); }, () => current(epoch) && host.isConnected && !busy);
    }
    const lastPlayed = 'media.lastPlayedByUser';
    const fanInKind = kind => ['And','Or','Xor'].includes(kind);
    const defaultFor = n => n.field === lastPlayed ? 'Default: Unknown' : n.kind === 'Fact' ? 'Default: '+(catalog.facts.find(f=>f.id===n.field)?.failureDefault||'Unknown') : '';
    const ports = (node, output) => {
        if (!output && node.actionKind === 'UpdateArtwork')
            return { in: 'Boolean', ...Object.fromEntries((node.artworkInputs || []).map(input => ['value-' + input.name, input.type])) };
        return ['Fact','Literal'].includes(node.kind) && output ? { value: node.factType || 'Boolean' } : node.kind === 'Condition' && !output ? node.field === lastPlayed ? { users: 'Users' } : { values: node.inputType || 'UserNumbers', ...(node.compareWithInput ? { reference: ['older-days','newer-days'].includes(node.operator)?'Number':node.inputType || 'UserNumbers' } : {}) } : catalog.templates.find(t => t.kind === node.kind)?.[output ? 'outputs' : 'inputs'] || {};
    };
    const multiInput = (n,port) => fanInKind(n.kind)&&port==='in'||ports(n,false)[port]==='Users';
    const typeColor = type => window.RemovalCanvas?.colors[({Users:'user',UserNumbers:'number',UserDates:'date',UserBooleans:'boolean'})[type]||type?.toLowerCase()] || 'currentColor';
    function newNode(kind,type='Boolean',x=30,y=40){return {id:newId(),kind,name:names[kind],x,y,...(kind==='Action'?{actionKind:'RemoveMedia'}:{}),...(kind==='Fact'?{field:'server.now',factType:'Date'}:{}),...(kind==='Literal'?{factType:['Boolean','Number','Date','Text'].includes(type)?type:'Boolean',date:new Date().toISOString()}:{}),...(kind==='Condition'?{inputType:type,operator:'equals'}:{})};}
    function menuAt(event,actions){event.preventDefault();body.querySelector('.dq-wire-menu')?.remove();const menu=make('div',undefined,'dq-wire-menu');menu.setAttribute('role','menu');for(const [label,action]of actions)button(menu,label,()=>{menu.remove();if(current(epoch))action();}).setAttribute('role','menuitem');button(menu,'Cancel',()=>menu.remove());body.append(menu);menu.style.position='fixed';menu.style.left=Math.max(8,Math.min(event.clientX,window.innerWidth-280))+'px';menu.style.top=Math.max(8,Math.min(event.clientY,window.innerHeight-240))+'px';menu.querySelector('button')?.focus();}
    root.addEventListener('keydown',event=>{if(event.target.closest('dialog'))return;const canvas=event.target.closest('.dq-canvas-host');if(window.RemovalCanvas.saveShortcut(event)){event.preventDefault();event.stopPropagation();if(!event.repeat&&!busy&&visible()&&current(epoch))body.querySelector('.dq-primary-save')?.click();return;}if(event.target.closest('input,select,textarea,[contenteditable=true]'))return;if(busy||!current(epoch))return;if((event.ctrlKey||event.metaKey)&&['z','y'].includes(event.key.toLowerCase())){event.preventDefault();if(event.shiftKey||event.key.toLowerCase()==='y')edits.redo();else edits.undo();return;}if(event.key==='Escape'){body.querySelector('.dq-wire-menu')?.remove();body.querySelector('.dq-signal-inspector')?.remove();if(sourcePort){sourcePort=null;render();}}if(canvas&&!event.target.closest('.dq-signal-inspector')&&['Delete','Backspace'].includes(event.key)&&graph()){event.preventDefault();removeBlock(graph(),graph().nodes.find(n=>n.id===selectedNode),true);}});
    root.addEventListener('click',event=>{if(!current(epoch)){event.preventDefault();event.stopImmediatePropagation();}},true);
    function users(parent, label, ids, update) {
        const key = id => id.replaceAll('-', '').toLowerCase();
        const text = () => 'Choose ' + label.toLowerCase() + ' · ' + ids.length + ' selected';
        const picker = button(parent, text(), async () => {
            const stamp = epoch, known = new Set();
            const choices = (catalog.users || []).map(user => {
                known.add(key(user.id));
                return { id: user.id, label: user.name + (user.enabled ? '' : ' (disabled)') };
            });
            for (const id of ids.filter(id => !known.has(key(id)))) choices.push({ id, label: 'Unavailable account · ' + id });
            picker.focus({ preventScroll: true });
            const next = await ui()?.chooseAccounts({ choices, ids });
            if (!next || !current(stamp) || !visible() || !picker.isConnected ||
                next.length === ids.length && next.every(id => ids.some(previous => key(previous) === key(id)))) return;
            edits.transaction(() => { ids = next; update(next); changed(); picker.textContent = text(); });
        });
        picker.setAttribute('aria-haspopup', 'dialog');
    }
    function issues(g, executable) {
        const result = new Map(), nodes = new Map(g.nodes.map(n => [n.id, n]));
        const add = (node, message) => result.set(`${node?.id}:${message}`, { nodeId: node?.id, message });
        for (const wire of g.wires) {
            const a = nodes.get(wire.from), b = nodes.get(wire.to);
            if (!a || !b || !ports(a, true)[wire.output] || ports(a, true)[wire.output] !== ports(b, false)[wire.input])
                add(b ?? a, 'Invalid connection: ' + wire.from + '.' + wire.output + ' → ' + wire.to + '.' + wire.input);
        }
        if (executable) for (const n of g.nodes) {
            const name = label(n);
            if (n.kind === 'Unsupported') add(n, name + ': replace the unsupported imported block.');
            const problem = actionIssue(n);
            if (problem) add(n, name + ': ' + problem);
            for (const p of Object.keys(ports(n, false))) if (!p.startsWith('value-') && !g.wires.some(w => w.to === n.id && w.input === p)) add(n, name + ': connect ' + portName(p) + '.');
            if (['And','Xor'].includes(n.kind) && g.wires.filter(w => w.to === n.id && w.input === 'in').length < 2) add(n, name + ': connect at least two inputs.');
            if (n.kind === 'Notification' && (n.noticeKind || 'Consent') === 'Consent' && !g.nodes.some(x => x.id === n.consentBlockId && x.kind === 'Consent')) add(n, name + ': select its shared consent block.');
        }
        return [...result.values()];
    }
    function actionIssue(node) {
        if (collectionAction(node.actionKind) && !node.collectionId &&
            !catalog.collectionPresets?.some(preset => preset.id === node.presetId)) return 'Choose a collection.';
        if (node.actionKind !== 'UpdateArtwork') return '';
        const preset = catalog.artworkPresets?.find(preset => preset.id === node.presetId);
        if (!preset) return node.presetId ? 'This artwork preset is unavailable. Choose a saved preset.' : 'Choose an artwork preset.';
        if (preset.inputs?.some(input => !node.artworkInputs?.some(port => port.name === input.name && port.type === input.type)))
            return 'Refresh the inputs to match the current artwork preset.';
        return '';
    }
    function literalForType(n,type){if(n.kind!=='Literal'||!['Boolean','Number','Text','Date'].includes(type))return null;return n.factType===type?n:{...n,factType:type,value:false,number:0,text:'',date:new Date().toISOString()};}
    function connectionSource(a,b,input){const type=ports(b,false)[input];if(!type)return null;if(a.kind!=='Literal')return a;const other=graph().wires.filter(w=>w.from===a.id&&!(w.to===b.id&&w.input===input));return other.every(w=>ports(graph().nodes.find(n=>n.id===w.to),false)[w.input]===type)?literalForType(a,type):null;}
    function connect(from, output, to, input, movedWire = null) {
        const g = graph(), a = g.nodes.find(n => n.id === from), b = g.nodes.find(n => n.id === to);
        const source=a&&b?connectionSource(a,b,input):null;if (!source || !ports(source,true)[output] || ports(source, true)[output] !== ports(b, false)[input]) { canvasNotice('These port types are incompatible.',b?body.querySelector('[data-node-id="'+CSS.escape(b.id)+'"]'):null); return false; }
        if (source===a&&g.wires.some(w => w.from === from && w.output === output && w.to === to && w.input === input)) return true;
        const fanIn=multiInput(b,input),wires = [...g.wires.filter(w=>w!==movedWire&&(fanIn||w.to!==to||w.input!==input)), { from, output, to, input }], visiting = new Set(), done = new Set();
        if (wires.length > 512) { status.textContent = 'Connection limit: 512 wires.'; return false; }
        function visit(id) { if (done.has(id)) return; if (visiting.has(id)) throw new Error('loop'); visiting.add(id); for (const w of wires.filter(w => w.to === id && !(w.input === 'request' && ['Consent', 'Notification'].includes(g.nodes.find(n => n.id === id).kind)))) visit(w.from); visiting.delete(id); done.add(id); }
        try { for (const n of g.nodes) visit(n.id); } catch { status.textContent = 'Connection rejected: immediate feedback loops cannot execute. Use persisted consent/notification state for feedback.'; return false; }
        if(source!==a)Object.assign(a,source);g.wires = wires; sourcePort = null; changed();if(source!==a)status.textContent='Draft value type updated for its input. Review the reset value before saving.';render();return true;
    }
    async function changeType(node, update) {
        if (!current(epoch)) return;
        Object.assign(node, update);const g=graph(),affected=new Set([node.id]);for(const literal of g.nodes.filter(n=>n.kind==='Literal'&&g.wires.some(w=>w.from===n.id&&w.to===node.id))){const types=g.wires.filter(w=>w.from===literal.id).map(w=>ports(g.nodes.find(n=>n.id===w.to),false)[w.input]);if(types.length&&types.every(type=>type===types[0])){const next=literalForType(literal,types[0]);if(next&&next!==literal){Object.assign(literal,next);affected.add(literal.id);}}}g.wires=g.wires.filter(w=>!affected.has(w.from)&&!affected.has(w.to)||ports(g.nodes.find(n=>n.id===w.from),true)[w.output]===ports(g.nodes.find(n=>n.id===w.to),false)[w.input]);changed(); render();
    }
    function render() {
        const restoreScroll = window.SuiteAdminUI?.preserveScroll?.(body);
        try { renderContent(); }
        finally { restoreScroll?.(); }
    }
    function renderContent() {
        redrawSignals=()=>{}; reportView=undefined;
        const restoreFocus=body.contains(document.activeElement);
        if (overview?.viewport.isConnected) overviewScroll = [overview.viewport.scrollLeft, overview.viewport.scrollTop];
        const scroll = [...body.querySelectorAll('.dq-workflow-viewport,.dq-inspector')].map(e => [e.className, e.scrollLeft, e.scrollTop]);
        body.replaceChildren();
        if (!config) { renderSavebar(); return; }
        renderSavebar();
        const toolbar = make('div', undefined, 'dq-actions'), overviewHost = make('section');
        overviewHost.dataset.handlerOverview = '';
        if (!manual()) body.append(toolbar);
        overviewHost.append(make('h3', 'Canvas overview')); body.append(overviewHost); paintOverview();
        if (manual()) { renderEntries(); return; }
        button(toolbar, 'New handler', () => {
            if (config.handlers.length === 50) { status.textContent = 'Handler limit: 50.'; return; }
            const id = newId();
            config.handlers.push({ id, name: 'New handler', enabled: false, ...newHandlerPriorities(), graph: structuredClone(catalog.starterGraph) });
            selected = id; selectedNode = 'start'; boxed.clear(); changed(); render();
        });
        const h = handler(); if (h) {
            const title = make('h3', h.name); title.dataset.handlerTitle = ''; title.tabIndex = -1; body.append(title);
            const properties = make('div', undefined, 'dq-editor-toolbar'); body.append(properties); const nameInput=field(properties, 'Handler name', h.name, v => { h.name = v; title.textContent = v; paintOverview(); });nameInput.maxLength=100;nameInput.required=true;
            field(properties, 'Description', h.description, value => h.description = value || null).maxLength = 1000;
            check(properties, 'Enable handler', h.enabled, v => { h.enabled = v; render(); });
            const priorities = make('div', undefined, 'dq-editor-toolbar');
            for (const [key, label, fallback] of [['manualPriority', 'Manual request priority', 100], ['automaticPriority', 'Automatic rule priority', 0]]) {
                const priority = field(priorities, label, h[key] ?? fallback, v => { h[key] = v; paintOverview(); }, 'number');
                priority.min = -1000000; priority.max = 1000000; priority.step = 1; priority.required = true;
                priority.dataset.priority = key;
            }
            const priorityHelp = make('details', undefined, 'suiteExplanation');
            priorityHelp.append(make('summary', 'Shared request priorities'));
            const guidance = make('ul');
            for (const text of ['The highest priority chooses which handler manages a shared request.', 'Use a different priority for every manual and automatic contribution.', 'Lower-priority handlers cannot remove media or cancel the shared request.']) guidance.append(make('li', text));
            priorityHelp.append(guidance, priorities); body.append(priorityHelp);
            const manage = make('details');
            const management = make('div', undefined, 'dq-actions');
            manage.append(make('summary', 'Manage handler'), management);
            button(management, 'Duplicate handler', () => { if (config.handlers.length === 50) { status.textContent = 'Handler limit: 50.'; return; } const copy = structuredClone(h); copy.id = newId(); copy.name = h.name.slice(0, 95) + ' copy'; copy.enabled = false; Object.assign(copy, newHandlerPriorities()); config.handlers.push(copy); selected = copy.id; sourcePort = null; boxed.clear(); changed(); render(); });
            button(management, 'Delete handler', async () => {
                const stamp = epoch;
                if (!await ui()?.confirm('Delete this handler and remove its manual entry points when you save? Review any rules that use it.',
                    { confirmLabel: 'Delete handler', destructive: true }) || !current(stamp) || handler() !== h) return;
                config.handlers = config.handlers.filter(x => x.id !== h.id); config.entryPoints = config.entryPoints.filter(e => e.handlerId !== h.id);
                selected = config.handlers[0]?.id || ''; sourcePort = null; changed(); render();
            }).dataset.tone = 'danger';
            body.append(manage);
            const problems = issues(h.graph, h.enabled), errors = make('div', undefined, 'dq-editor-errors'); errors.setAttribute('role', 'status'); if (problems.length) { errors.append(make('strong', 'Resolve before saving / running this graph')); const list = make('ul'); for (const issue of problems) list.append(make('li', issue.message)); errors.append(list); } body.append(errors);
            renderPreview(body);
            const layout = make('div', undefined, 'dq-editor-layout'), main = make('div'); layout.append(main); body.append(layout);
            renderCanvas(main, h.graph);
        }
        renderExchange(toolbar, h);
        if (h) renderBlockExchange(body, h);
        renderDefaults();
        for (const [cls, left, top] of scroll) { const element = body.getElementsByClassName(cls)[0]; if (element) { element.scrollLeft = left; element.scrollTop = top; } }
        if(restoreFocus&&selectedNode)body.querySelector('[data-node-id="'+selectedNode+'"]')?.focus({preventScroll:true});
        paintSignals();schedulePreview();
    }
    const contributionPriorities = () => config.handlers.flatMap(h => [h.manualPriority ?? 100, h.automaticPriority ?? 0]);
    function nextPriority(priorities, value = 0) {
        const used = new Set(priorities);
        while (used.has(value)) value++;
        return value;
    }
    function newHandlerPriorities() {
        const used = contributionPriorities(), manualPriority = nextPriority(used, 100);
        return { manualPriority, automaticPriority: nextPriority([...used, manualPriority]) };
    }
    function invalidPriority(values) {
        return values.findIndex((value, index) => !Number.isInteger(value) ||
            value < -1000000 || value > 1000000 || values.indexOf(value) !== index);
    }
    function assignDraftPriorities(items, keys, used) {
        const slots = items.flatMap(item => keys.map(key => ({ item, key, priority: item[key] })));
        slots.sort((left, right) => left.priority - right.priority);
        for (const {item, key} of slots) {
            item[key] = nextPriority(used, -1000000);
            used.push(item[key]);
        }
    }
    function saveWorkflows() {
        if (newerConfiguration && !applySavedConfiguration(newerConfiguration)) return;
        const entryIndex = invalidPriority(config.entryPoints.map(entry => entry.priority));
        if (entryIndex !== -1) {
            editEntry(config.entryPoints[entryIndex].id);
            body.querySelector('[data-priority="entry"]')?.focus();
            status.textContent = 'Manual Requests: give every entry point a unique whole-number priority.';
            return;
        }
        const handlerIndex = invalidPriority(contributionPriorities());
        if (handlerIndex !== -1) {
            editHandler(config.handlers[Math.floor(handlerIndex / 2)].id);
            const key = handlerIndex % 2 === 0 ? 'manualPriority' : 'automaticPriority';
            const field = body.querySelector(`[data-priority="${key}"]`);
            if (field) { field.closest('details').open = true; field.focus(); }
            status.textContent = 'Handlers: give every manual and automatic contribution a unique whole-number priority.';
            return;
        }
        for (const draft of config.handlers.filter(handler => handler.enabled)) {
            const problem = issues(draft.graph, true)[0];
            if (!problem) continue;
            if (manual() || selected !== draft.id) editHandler(draft.id);
            const card = [...body.querySelectorAll('[data-node-id]')].find(card => card.dataset.nodeId === problem.nodeId);
            (card ?? body.querySelector('.dq-workflow-viewport'))?.focus();
            status.textContent = `${draft.name}: ${problem.message}`;
            return;
        }
        const invalidInput = [...body.querySelectorAll('input,select,textarea')].find(field => !field.validity.valid);
        if (invalidInput) {
            const details = invalidInput.closest('details');
            if (details) details.open = true;
            invalidInput.reportValidity();
            status.textContent = 'Check the highlighted field.';
            return;
        }
        return run(async stamp => {
            const changesActiveBehavior = savedSnapshot && activeConfiguration(config) !== activeConfiguration(JSON.parse(savedSnapshot));
            if (changesActiveBehavior && !await ui()?.confirm('Apply changes to active handlers or routes? Existing requests will be checked under the updated settings.')) return;
            if (!current(stamp)) return;
            status.textContent = 'Saving…';
            let result;
            try {
                result = await request('PUT', '', { commandId: newId(), configuration: config, confirmChanges: true }, stamp);
            } catch (error) {
                if (await ui()?.responseCode(error) !== 'RevisionChanged') throw error;
                catalog = await request('GET', '', undefined, stamp);
                if (applySavedConfiguration(catalog.configuration)) status.textContent = 'Loaded newer settings and kept your draft. Review it before saving again.';
                return;
            }
            config = result.configuration; dirty = false; status.textContent = 'Saved.';
            render(); savedSnapshot=snapshot(); edits.reset(); publishHandlers();
        });
    }
    function renderSavebar() {
        const savebar = make('div', undefined, 'dq-savebar dq-sticky-save'); body.append(savebar);
        const save = button(savebar, 'Save handlers and entry points', saveWorkflows, true);
        save.classList.add('dq-primary-save');save.setAttribute('aria-keyshortcuts','Control+S Meta+S');
        save.disabled = !config;
        button(savebar, config ? 'Reload saved' : 'Retry loading handlers', async () => {
            if (!dirty || await ui()?.confirm('Discard unsaved handlers and entry points?', { confirmLabel: 'Discard changes', destructive: true })) load();
        });
    }
    const extraInputs=new Set();
    function eject(g,wire){if(graph()!==g||!current(epoch))return;g.wires=g.wires.filter(w=>w!==wire);changed();render();}
    const newArtworkInput = 'new-artwork-input';
    const artworkType = (node, port) => ['Boolean', 'Number', 'Text', 'Date'].find(type => type === ports(node, true)[port]);
    const presetInputs = n => (catalog.artworkPresets || []).find(preset => preset.id === n.presetId)?.inputs || [];
    const portName = (port, n) => port.startsWith('value-') ? `{${port.slice(6)}}` :
        ({ in: n && window.RemovalCanvas.logicName(n) ? 'Input' : 'When true', out: 'Result' })[port] ||
        port.replace(/([a-z])([A-Z])/g, '$1 $2');

    function addArtworkWire(g, n, from, output, origin, movedWire = null) {
        const stamp = epoch, type = artworkType(from, output), inputs = n.artworkInputs || [];
        if (!type || from.id === n.id || inputs.length >= 12) return;
        window.RemovalCanvas.artworkInputName(body, origin, inputs, type, input => {
            if (busy || !current(stamp) || graph() !== g || !origin?.isConnected) return;
            edits.transaction(() => {
                const previous = n.artworkInputs;
                n.artworkInputs = [...inputs, input];
                if (!connect(from.id, output, n.id, 'value-' + input.name, movedWire)) n.artworkInputs = previous;
                else body.querySelector(`[data-node-id="${CSS.escape(n.id)}"] [data-input="value-${CSS.escape(input.name)}"]`)?.focus({ preventScroll: true });
            });
        });
    }

    function sockets(parent,g,n,startWire){
        const inputs=Object.entries(ports(n,false)),outputs=Object.entries(ports(n,true)),rows=[];
        for(const [port,type]of inputs){const wires=g.wires.filter(w=>w.to===n.id&&w.input===port),fanIn=multiInput(n,port);for(const wire of wires)rows.push({port,type,wire});if(!wires.length||fanIn&&extraInputs.has(n.id))rows.push({port,type});}
        for(let i=0;i<Math.max(rows.length,outputs.length);i++){
            const row=make('div',undefined,'dq-port-row'), input=rows[i];
            if(input){
                const {port,type,wire}=input;
                const b=button(row,'● '+portName(port,n),()=>{
                    if(sourcePort){connect(sourcePort.node.id,sourcePort.port,n.id,port);return;}
                    const choices=g.nodes.flatMap(node=>{
                        const source=connectionSource(node,n,port);
                         return source&&node.id!==n.id?Object.entries(ports(source,true)).filter(([,t])=>t===type)
                            .map(([output])=>({label:label(node)+' · '+portName(output,node),node,output})):[];
                    });
                    window.RemovalCanvas.wirePicker(body,b,label(n)+' · '+portName(port,n),choices,choice=>{
                        if(!busy&&current(epoch)&&graph()===g)edits.transaction(()=>connect(choice.node.id,choice.output,n.id,port));
                    });
                });
                b.className='dq-port';b.dataset.input=port;b.dataset.wireIndex=String(wire?g.wires.indexOf(wire):-1);
                b.dataset.connected=String(!!wire);b.style.setProperty('--dq-port-type',typeColor(type));
                b.title=(wire?'Change':'Connect')+' input · '+type;
                b.setAttribute('aria-label',`${wire?'Change':'Connect'} ${label(n)} · ${portName(port,n)} · ${type}`);
                if(startWire)b.onpointerdown=event=>startWire.input(event,n,port,wire,b);
                if(wire){
                    const remove=button(row,'×',()=>eject(g,wire));remove.className='dq-eject';remove.title='Disconnect';
                    remove.setAttribute('aria-label','Disconnect '+label(g.nodes.find(node=>node.id===wire.from))+' from '+label(n));
                }
                if (port.startsWith('value-') && !wire && !presetInputs(n).some(input => 'value-' + input.name === port)) {
                    const remove = button(row, '×', () => changeType(n, { artworkInputs: n.artworkInputs.filter(input => 'value-' + input.name !== port) }));
                    remove.className = 'dq-eject';
                    remove.setAttribute('aria-label', 'Remove artwork input ' + portName(port, n));
                }
            }
            if(outputs[i]){
                const [port,type]=outputs[i],b=button(row,portName(port,n)+' ●',()=>startWire.select(n,port));
                b.className='dq-port dq-port-output';b.dataset.output=port;b.dataset.connected=String(g.wires.some(w=>w.from===n.id&&w.output===port));
                b.style.setProperty('--dq-port-type',typeColor(type));b.title='Output · '+type;
                b.setAttribute('aria-label','Output '+label(n)+' · '+portName(port,n)+' · '+type);
                b.onpointerdown=e=>startWire(e,n,port);
            }
            parent.append(row);
        }
        if (n.actionKind === 'UpdateArtwork' && (n.artworkInputs?.length ?? 0) < 12) {
            const add = button(parent, '+ Artwork input', () => {
                if (sourcePort) {
                    addArtworkWire(g, n, sourcePort.node, sourcePort.port, add);
                    return;
                }
                const choices = g.nodes.filter(node => node !== n).flatMap(node =>
                    Object.keys(ports(node, true)).filter(port => artworkType(node, port))
                        .map(port => ({ node, port, label: `${label(node)} · ${portName(port, node)} · ${artworkType(node, port)}` })));
                window.RemovalCanvas.wirePicker(body, add, 'Connect artwork input', choices,
                    choice => addArtworkWire(g, n, choice.node, choice.port, add));
            });
            add.className = 'dq-add-art-input';
            add.dataset.input = newArtworkInput;
            add.onpointerdown = event => startWire.input(event, n, newArtworkInput, null, add);
        }
        if(inputs.some(([port])=>multiInput(n,port))){const toggle=button(parent,extraInputs.has(n.id)?'Hide spare input':'Add input',()=>{if(extraInputs.has(n.id))extraInputs.delete(n.id);else extraInputs.add(n.id);selectedNode=n.id;render();});toggle.classList.add('dq-input-toggle');toggle.setAttribute('aria-expanded',String(extraInputs.has(n.id)));}
    }
    async function removeBlock(g, n, group=false) {
        const stamp = epoch;
        if (!current(stamp) || graph() !== g) return;
        const ids=group&&boxed.size?boxed:new Set(n?[n.id]:[]);
        if(!ids.size){canvasNotice('Select a block to delete.');return;}
        edits.transaction(()=>{g.nodes = g.nodes.filter(x => !ids.has(x.id)); g.wires = g.wires.filter(w => !ids.has(w.from)&&!ids.has(w.to));
            for (const node of g.nodes) if (ids.has(node.consentBlockId)) node.consentBlockId = null;
            if (ids.has(sourcePort?.node.id)) sourcePort = null;
            boxed=new Set();selectedNode = ''; changed(); render();});
        body.querySelector('.dq-workflow-viewport')?.focus({preventScroll:true});canvasNotice(ids.size===1?'Block deleted · Undo to restore':ids.size+' blocks deleted · Undo to restore');
    }
    const blockTemplates = () => catalog.templates.filter(t => names[t.kind] && !['Remove', 'Unsupported'].includes(t.kind));
    function addMenu(event,g,x=40,y=40){const actions=blockTemplates().map(t=>[names[t.kind],()=>{if(g.nodes.length>=128)return;const n=newNode(t.kind,'Boolean',x,y);g.nodes.push(n);selectedNode=n.id;changed();render();}]);for(const f of catalog.facts)actions.push(['Metadata · '+f.label,()=>{if(g.nodes.length>=128)return;const n={...newNode('Fact','Boolean',x,y),field:f.id,factType:f.type,name:f.label};g.nodes.push(n);selectedNode=n.id;changed();render();}]);menuAt(event,actions);}
    function signal(value) { return !value || value.unavailableReason || value.kind === 'Boolean' && value.boolean == null ? 'unavailable' : value.kind === 'Boolean' ? String(value.boolean) : value.kind === 'Users' ? value.users.length + ' users' : value.kind === 'Number' ? String(value.number) : value.kind; }
    function renderCanvas(parent, g) {
        parent.classList.add('dq-canvas-host');
        if(!canvasViews.has(selected))canvasViews.set(selected,{zoom:1,panX:0,panY:0});const view=canvasViews.get(selected);
        const tools = make('div', undefined, 'dq-editor-toolbar dq-canvas-tools'); parent.append(tools);
        button(tools, 'Arrange blocks', () => {
            window.RemovalCanvas.arrange(g.nodes, n => g.wires
                .filter(w => w.to === n.id && !(w.input === 'request' && ['Consent', 'Notification'].includes(n.kind)))
                .map(w => w.from), sizes);
            window.RemovalCanvas.fitBlocks(view, viewport, g.nodes, sizes);
            changed(); render();
            body.querySelector('.dq-workflow-viewport')?.focus({preventScroll:true});
        });
        const layout=make('div',undefined,'dq-canvas-layout'),viewport = make('div', undefined, 'dq-workflow-viewport'), stage = make('div', undefined, 'dq-workflow-stage'); viewport.tabIndex=0;viewport.setAttribute('role','region');viewport.setAttribute('aria-label','Handler canvas');viewport.append(stage); layout.append(viewport);parent.append(layout);
        const library=window.RemovalCanvas.blockLibrary(layout),feedback=make('span',undefined,'dq-sr-only');feedback.setAttribute('role','status');parent.append(feedback);canvasNotice=window.RemovalCanvas.canvasNotice(parent,viewport,feedback);
        const placeBlock = window.RemovalCanvas.blockPlacement(viewport, stage, () => view.zoom, canvasNotice);
        const addPaletteBlock = (container, text, create) => {
            const control = button(container, text, () => select());
            const select = placeBlock(control, text, (x, y) => {
                if (busy || !current(epoch) || !viewport.isConnected || graph() !== g) return;
                if (g.nodes.length >= 128) { canvasNotice('Canvas limit: 128 blocks.'); return; }
                edits.transaction(() => {
                    const n = create(Math.max(0, Math.min(10000, x)), Math.max(0, Math.min(10000, y)));
                    g.nodes.push(n); boxed.clear(); selectedNode = n.id; changed(); render();
                });
                body.querySelector(`[data-node-id="${CSS.escape(selectedNode)}"]`)?.focus({ preventScroll: true });
            });
            return control;
        };
        library.details.open=view.libraryOpen??true;library.details.ontoggle=()=>{view.libraryOpen=library.details.open;draw();};
        const icons={Start:'▶',Boolean:'↔',Users:'♙',Fact:'▤',Condition:'≟',Consent:'✓',Notification:'◉',Decoder:'#',Delay:'◷',Remove:'−',Cancel:'×',Wait:'Ⅱ',Literal:'123'};
        for(const t of blockTemplates()){
            const gate = window.RemovalCanvas.logicName(t);
            const b=addPaletteBlock(library.items,gate ? window.RemovalCanvas.gateLabel(t.kind) : names[t.kind],(x,y)=>newNode(t.kind,'Boolean',x,y));
            if (gate) b.prepend(window.RemovalCanvas.gateShape(t.kind));
            else b.dataset.icon=icons[t.kind]||'◇';
        }
        addPaletteBlock(library.items, 'Update artwork', (x,y) =>
            ({ ...newNode('Action', 'Boolean', x, y), actionKind: 'UpdateArtwork', name: 'Update artwork' })).dataset.icon = '◇';
        const more = make('details', undefined, 'dq-palette-more'), extra = make('div');
        more.append(make('summary', 'Metadata blocks'), extra); library.items.append(more);
        for (const fact of catalog.facts) {
            const source = metadataProvider(fact.id);
            const provider = window.RemovalCanvas.providerNames[source];
            const control = addPaletteBlock(extra, `${provider} · ${fact.label}`, (x,y) =>
                ({ ...newNode('Fact', 'Boolean', x, y), field: fact.id, factType: fact.type, name: fact.label }));
            control.dataset.icon = '▤'; window.RemovalCanvas.markProvider(control, source);
        }
        const transform=()=>{viewport.scrollTop=viewport.scrollLeft=0;stage.style.transform=`translate(${view.panX}px,${view.panY}px) scale(${view.zoom})`;};transform();
        const openAdd=event=>{const r=stage.getBoundingClientRect();addMenu(event,g,Math.max(0,(event.clientX-r.left)/view.zoom),Math.max(0,(event.clientY-r.top)/view.zoom));};viewport.oncontextmenu=event=>{if(!event.target.closest('[data-node-id],path'))openAdd(event);};viewport.onkeydown=event=>{if(event.key==='ContextMenu'||event.shiftKey&&event.key==='F10'){event.preventDefault();library.details.open=true;library.items.querySelector('button')?.focus();}};
        viewport.title='Undo: Ctrl/Cmd+Z · Redo: Ctrl/Cmd+Shift+Z or Ctrl+Y';
        const zoomBy=(factor,x=viewport.clientWidth/2,y=viewport.clientHeight/2)=>{const old=view.zoom;view.zoom=Math.max(.25,Math.min(2,old*factor));view.panX=Math.max(-10000,Math.min(10000,x-(x-view.panX)*view.zoom/old));view.panY=Math.max(-10000,Math.min(10000,y-(y-view.panY)*view.zoom/old));transform();};
        button(tools,'−',()=>zoomBy(.9)).setAttribute('aria-label','Zoom out');
        button(tools,'+',()=>zoomBy(1.1)).setAttribute('aria-label','Zoom in');
        button(tools,'Reset view',()=>{Object.assign(view,{zoom:1,panX:0,panY:0});transform();});
        window.RemovalCanvas.canvasHelp(tools);
        const closeMenu=()=>body.querySelector('.dq-wire-menu')?.remove();
        window.RemovalCanvas.panCanvas(viewport,()=>[view.panX,view.panY],(x,y)=>{view.panX=Math.max(-10000,Math.min(10000,x));view.panY=Math.max(-10000,Math.min(10000,y));transform();},closeMenu);
        viewport.addEventListener('pointerup',()=>edits.begin(),true);
        const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); svg.classList.add('dq-workflow-wires'); svg.setAttribute('aria-hidden', 'true'); stage.append(svg);
        const positions = new Map(g.nodes.map((n, i) => [n.id, { x: n.x ?? 30 + i % 3 * 340, y: n.y ?? 40 + Math.floor(i / 3) * 420 }]));
        const nodeElements = new Map();
        const paintBox=()=>{for(const [id,card]of nodeElements)card.dataset.boxSelected=String(boxed.has(id));};
        const selectMany=ids=>{boxed=ids;selectedNode='';for(const card of nodeElements.values())card.dataset.selected='false';paintBox();if(ids.size)canvasNotice(ids.size===1?'1 block selected':ids.size+' blocks selected');};
        window.RemovalCanvas.boxSelection(viewport,()=>nodeElements,()=>boxed.size?boxed:new Set(selectedNode?[selectedNode]:[]),ids=>{selectMany(ids);draw();},closeMenu);
        let wiring=null;
        const startWire=(event,n,port,original=null)=>{if(event.button!==0)return;event.stopPropagation();event.preventDefault();wiring={node:n,port,type:ports(n,true)[port],original,x:event.clientX,y:event.clientY,moved:false};viewport.setPointerCapture?.(event.pointerId);};
        function accepts(node, port, target, input) {
            if (node.id === target.id) return false;
            if (input === newArtworkInput) return Boolean(artworkType(node, port));
            const source = connectionSource(node, target, input);
            return Boolean(source && ports(source, true)[port] === ports(target, false)[input]);
        }
        function paintLink() {
            for (const [id, element] of nodeElements) {
                const target = g.nodes.find(n => n.id === id);
                for (const output of element.querySelectorAll('[data-output]')) {
                    output.setAttribute('aria-pressed', String(sourcePort?.node.id === id && sourcePort.port === output.dataset.output));
                }
                for (const input of element.querySelectorAll('[data-input]')) {
                    input.dataset.compatible = String(!!sourcePort && accepts(sourcePort.node, sourcePort.port, target, input.dataset.input));
                }
            }
        }
        startWire.select=(node,port)=>{
            sourcePort={node,port,type:ports(node,true)[port]};
            paintLink();
            canvasNotice('Choose an input for '+label(node)+' · '+portName(port)+'.');
        };
        startWire.input=(event,n,input,original,button)=>{if(event.button!==0)return;event.stopPropagation();event.preventDefault();wiring={target:n,input,original,button,type:ports(n,false)[input],x:event.clientX,y:event.clientY,moved:false};viewport.dataset.reverseWiring='true';viewport.setPointerCapture?.(event.pointerId);};
        function outputCandidate(event,pending){const hits=[];for(const [id,element]of nodeElements){const n=g.nodes.find(n=>n.id===id);for(const port of element.querySelectorAll('[data-output]')){if(!accepts(n,port.dataset.output,pending.target,pending.input))continue;const r=port.getBoundingClientRect(),distance=Math.hypot(event.clientX-r.x-r.width/2,event.clientY-r.y-r.height/2);if(distance<28)hits.push({n,output:port.dataset.output,distance});}}return hits.sort((a,b)=>a.distance-b.distance)[0];}
        function candidates(event) {
            if (!wiring || wiring.target) return [];
            const result = [];
            for (const [id, element] of nodeElements) {
                const n = g.nodes.find(n => n.id === id);
                const inputs = [...element.querySelectorAll('[data-input]')].filter(port => accepts(wiring.node, wiring.port, n, port.dataset.input));
                for (const port of inputs) {
                    const r = port.getBoundingClientRect(), distance = Math.hypot(event.clientX - r.x - r.width / 2, event.clientY - r.y - r.height / 2);
                    if (distance < 28) result.push({ n, input: port.dataset.input, distance });
                }
                const r = element.getBoundingClientRect();
                const unique = new Set(inputs.map(port => port.dataset.input).filter(input => input !== newArtworkInput));
                if (unique.size === 1 && event.clientX >= r.left && event.clientX <= r.right && event.clientY >= r.top && event.clientY <= r.bottom)
                    result.push({ n, input: [...unique][0], distance: 28 });
            }
            return result.sort((a, b) => a.distance - b.distance);
        }
        function wireMenu(event,source,original){const type=ports(source.node,true)[source.port],r=stage.getBoundingClientRect(),actions=[];if(original)actions.push(['Disconnect',()=>{g.wires=g.wires.filter(w=>w!==original);changed();render();}]);for(const template of blockTemplates()){const n=newNode(template.kind,type,Math.max(0,(event.clientX-r.x)/view.zoom),Math.max(0,(event.clientY-r.y)/view.zoom)),input=Object.keys(ports(n,false)).find(p=>ports(n,false)[p]===type);if(!input)continue;const destination=original&&g.nodes.find(n=>n.id===original.to),out=destination&&Object.keys(ports(n,true)).find(p=>ports(n,true)[p]===ports(destination,false)[original.input]);actions.push([(original?'Insert ':'Add ')+names[n.kind]+(original&&!out?' · disconnect downstream':''),()=>{if(g.nodes.length>=128)return;const oldWires=[...g.wires];g.nodes.push(n);g.wires=g.wires.filter(w=>w!==original);if(!connect(source.node.id,source.port,n.id,input)){g.nodes=g.nodes.filter(x=>x!==n);g.wires=oldWires;return;}if(out)connect(n.id,out,original.to,original.input);changed();render();}]);}menuAt(event,actions);}
        function wireAction(event,w,menuOnly=false){if(!current(epoch)||!visible())return;event.stopPropagation?.();const a=g.nodes.find(n=>n.id===w.from),b=g.nodes.find(n=>n.id===w.to);if(!a||!b)return;if((trace.length||defaultFor(a))&&!menuOnly)window.RemovalCanvas.inspectSignal(parent,label(a)+' → '+label(b),{previewOnly:true,evaluatedAt:previewReport?.evaluatedAt,from:label(a),output:w.output,to:label(b),input:w.input,default:defaultFor(a)||undefined,value:trace.find(t=>t.nodeId===a.id)?.outputs[w.output]??{unavailableReason:'No output'}},()=>edits.transaction(()=>eject(g,w)));else wireMenu(event,{node:a,port:w.output},w);}
        viewport.onwheel=event=>{if(!event.ctrlKey||event.target.closest('input,select,textarea,.dq-user-choices'))return;event.preventDefault();const r=viewport.getBoundingClientRect();zoomBy(Math.exp(-Math.max(-120,Math.min(120,event.deltaY*(event.deltaMode===1?12:1)))*.0015),event.clientX-r.left,event.clientY-r.top);};
        viewport.onpointermove=event=>{if(!wiring)return;wiring.moved ||= Math.hypot(event.clientX-wiring.x,event.clientY-wiring.y)>4;const hit=wiring.target?outputCandidate(event,wiring):candidates(event)[0];for(const [id,element]of nodeElements){element.dataset.wireHover=String(id===hit?.n.id);if(['And','Or'].includes(g.nodes.find(n=>n.id===id).kind))element.style.minHeight=id===hit?.n.id?(100+g.wires.filter(w=>w.to===id).length*30)+'px':'';}svg.querySelector('[data-drag-preview]')?.remove();const path=document.createElementNS(svg.namespaceURI,'path'),r=stage.getBoundingClientRect(),x=(wiring.x-r.x)/view.zoom,y=(wiring.y-r.y)/view.zoom,tx=(event.clientX-r.x)/view.zoom,ty=(event.clientY-r.y)/view.zoom,bend=wiring.target?-60:60;path.dataset.dragPreview='true';path.setAttribute('d',`M${x} ${y} C${x+bend} ${y},${tx-bend} ${ty},${tx} ${ty}`);path.style.stroke=typeColor(wiring.type);svg.append(path);};
        viewport.onpointerup=event=>{
            if(!wiring)return;
            const pending=wiring,hit=pending.target?outputCandidate(event,pending):candidates(event)[0];
            wiring=null;draw();
            if(pending.target){
                if(!pending.moved)pending.button.click();
                else if(hit){
                    if (pending.input === newArtworkInput) {
                        addArtworkWire(g, pending.target, hit.n, hit.output, pending.button);
                        return;
                    }
                    if(connect(hit.n.id,hit.output,pending.target.id,pending.input)&&pending.original&&g.wires.includes(pending.original)&&(pending.original.from!==hit.n.id||pending.original.output!==hit.output)){
                        g.wires=g.wires.filter(w=>w!==pending.original);changed();render();
                    }
                } else canvasNotice('Choose a compatible output. Existing connections were kept.');
                return;
            }
            if(!pending.moved){
                if(pending.original)wireAction(event,pending.original);
                else startWire.select(pending.node,pending.port);
                return;
            }
            if (hit?.input === newArtworkInput) {
                addArtworkWire(g, hit.n, pending.node, pending.port,
                    nodeElements.get(hit.n.id).querySelector('.dq-add-art-input'), pending.original);
            } else if(hit&&connect(pending.node.id,pending.port,hit.n.id,hit.input)){
                if(pending.original&&(pending.original.to!==hit.n.id||pending.original.input!==hit.input)){
                    g.wires=g.wires.filter(w=>w!==pending.original);changed();render();
                }
            } else if(pending.original)canvasNotice('Connection kept. Drop it on a compatible input to move it.');
            else if(!hit)wireMenu(event,pending,null);
        };
        const clearWireHover=()=>{viewport.removeAttribute('data-reverse-wiring');for(const element of nodeElements.values()){element.removeAttribute('data-wire-hover');element.style.minHeight='';}};
        viewport.onpointercancel=()=>{wiring=null;clearWireHover();draw();};viewport.addEventListener('pointerup',clearWireHover);parent.addEventListener('keydown',event=>{if(event.key==='Escape'&&!event.target.closest('dialog')){wiring=sourcePort=null;paintLink();clearWireHover();closeMenu();draw();}});
        viewport.addEventListener('pointerup',()=>edits.end());
        function draw() { const width = Math.max(1000, ...[...positions.values()].map(p => p.x + 310)), height = Math.max(600, ...g.nodes.map(n => (positions.get(n.id)?.y??n.y??40) + (nodeElements.get(n.id)?.offsetHeight || 100 + Math.max(Object.keys(ports(n, true)).length, Object.keys(ports(n, false)).length) * 30) + 40)); stage.style.width = width + 'px'; stage.style.height = height + 'px'; svg.setAttribute('width', String(width)); svg.setAttribute('height', String(height)); svg.replaceChildren();
            for (const w of g.wires) { const a = g.nodes.find(n => n.id === w.from), b = g.nodes.find(n => n.id === w.to),p=positions.get(w.from),q=positions.get(w.to); if (!a || !b||!p||!q) continue;const sy = p.y + 62 + Object.keys(ports(a, true)).indexOf(w.output) * 30, ty = q.y + 62 + Object.keys(ports(b, false)).indexOf(w.input) * 30;
                const origin = stage.getBoundingClientRect(), source = nodeElements.get(a.id)?.querySelector('[data-output="' + w.output + '"]')?.getBoundingClientRect(), target = (nodeElements.get(b.id)?.querySelector('[data-wire-index="'+g.wires.indexOf(w)+'"]')||nodeElements.get(b.id)?.querySelector('[data-input="' + w.input + '"]'))?.getBoundingClientRect();
                const x = source?.width ? (source.right - origin.left)/view.zoom : p.x + 250, y = source?.height ? (source.top + source.height / 2 - origin.top)/view.zoom : sy, tx = target?.width ? (target.left - origin.left)/view.zoom : q.x, destY = target?.height ? (target.top + target.height / 2 - origin.top)/view.zoom : ty;
                const path = document.createElementNS(svg.namespaceURI, 'path'); path.setAttribute('d', `M${x} ${y} C${x + 60} ${y},${tx - 60} ${destY},${tx} ${destY}`);path.dataset.from=a.id;path.dataset.output=w.output;path.dataset.signal=trace.length?signalState(trace.find(t=>t.nodeId===a.id)?.outputs[w.output]):'idle';const type=ports(a,true)[w.output],color=({Users:'user',UserNumbers:'number',UserDates:'date',UserBooleans:'boolean'})[type]||type?.toLowerCase();window.RemovalCanvas?.gradient(svg,path,x,y,tx,destY,color,['Remove','Cancel'].includes(b.kind)?'request':color);svg.append(path);const hit=path.cloneNode();hit.classList.add('dq-wire-hit');hit.removeAttribute('style');hit.onclick=e=>wireAction(e,w);hit.oncontextmenu=e=>wireAction(e,w,true);hit.onpointerdown=e=>startWire(e,a,w.output,w);svg.append(hit);
                const help=defaultFor(a);if(help){const tooltip=document.createElementNS(svg.namespaceURI,'title');tooltip.textContent=help;hit.append(tooltip);nodeElements.get(b.id)?.querySelector('[data-wire-index="'+g.wires.indexOf(w)+'"]')?.setAttribute('aria-description',help);}
            }
        }
        for (const n of g.nodes) { const card = make('section', undefined, 'dq-workflow-node'), header = make('header'); card.dataset.selected = String(selectedNode === n.id);card.tabIndex=0;card.onfocus=()=>selectedNode=n.id;card.oncontextmenu=e=>menuAt(e,[['Edit block',()=>{selectedNode=n.id;render();}],['Delete block',()=>removeBlock(g,n)]]);card.style.setProperty('--dq-data-color',typeColor(Object.values(ports(n,true))[0]));blockTitle(header,n);card.append(header); const p = positions.get(n.id); card.style.left = p.x + 'px'; card.style.top = p.y + 'px';
            const help=defaultFor(n);if(help){card.title=help;card.setAttribute('aria-description',help);}
            if (n.kind === 'Fact') window.RemovalCanvas.markProvider(card, metadataProvider(n.field));
            if (window.RemovalCanvas.logicName(n)) card.classList.add('dq-workflow-gate');
            sockets(card,g,n,startWire);
            if (n.kind === 'Boolean') {
                card.classList.add('dq-switch-node');
                card.append(window.RemovalCanvas.fixedSwitch(label(n), n.value, value => {
                    if (busy || !current(epoch) || !card.isConnected || graph() !== g) return false;
                    edits.transaction(() => { n.value = value; changed(); });
                }));
            } else if (!window.RemovalCanvas.logicName(n)) {
                const options=make('div',undefined,'dq-node-options');
                renderInspector(options,g,n);
                card.append(make('p',blockSummary(n),'dq-block-summary'),options);
                const problem = actionIssue(n);
                if (problem) {
                    const note = make('p', problem, 'dq-block-error');
                    note.id = 'dq-block-error-' + n.id;
                    card.dataset.blockError = 'true'; card.setAttribute('aria-describedby', note.id);
                    card.append(note);
                }
            }
            card.addEventListener('click', event => {
                if (!sourcePort || event.target.closest('input,select,textarea,a,[contenteditable=true]') ||
                    event.target.closest('button:not(.dq-editable-title)')) return;
                const valid = Object.keys(ports(n, false)).filter(port => accepts(sourcePort.node, sourcePort.port, n, port));
                if (valid.length !== 1) return;
                event.stopImmediatePropagation();
                edits.transaction(() => connect(sourcePort.node.id, sourcePort.port, n.id, valid[0]));
            }, true);
            selectCard(card,n,draw);
            window.RemovalCanvas.blockDrag(card,{
                select(){if(!boxed.has(n.id)){boxed.clear();paintBox();}card.focus({preventScroll:true});},
                toggle(){selectMany(window.RemovalCanvas.toggleId(boxed,selectedNode,n.id));viewport.focus({preventScroll:true});},
                items:()=>boxed.has(n.id)?g.nodes.filter(node=>boxed.has(node.id)):[n],zoom:()=>view.zoom,locate:node=>positions.get(node.id),
                position(node,x,y){positions.set(node.id,{x,y});const element=nodeElements.get(node.id);element.style.left=x+'px';element.style.top=y+'px';},
                redraw:draw,canCommit:()=>!busy&&card.isConnected&&visible()&&current(epoch)&&graph()===g,
                commit(moves){for(const {node,x,y} of moves)Object.assign(node,{x,y});changed();}
            }); nodeElements.set(n.id, card); stage.append(card);
        }
        const sizes=n=>({width:nodeElements.get(n.id)?.offsetWidth||300,height:nodeElements.get(n.id)?.offsetHeight||180});
        if(!layoutInitialized.has(selected)&&g.nodes.some((n,i)=>!Number.isFinite(n.x)||!Number.isFinite(n.y)||g.nodes.slice(i+1).some(b=>{const aSize=sizes(n),bSize=sizes(b);return n.x<b.x+bSize.width+24&&n.x+aSize.width+24>b.x&&n.y<b.y+bSize.height+24&&n.y+aSize.height+24>b.y;}))){window.RemovalCanvas.arrange(g.nodes,n=>g.wires.filter(w=>w.to===n.id&&!(w.input==='request'&&['Consent','Notification'].includes(n.kind))).map(w=>w.from),sizes);for(const n of g.nodes){positions.set(n.id,{x:n.x,y:n.y});nodeElements.get(n.id).style.left=n.x+'px';nodeElements.get(n.id).style.top=n.y+'px';}}layoutInitialized.add(selected);
        viewport.addEventListener('keydown',event=>{if(event.key==='Escape'){boxed.clear();paintBox();}});
        paintBox();paintLink();redrawSignals=draw;draw();
    }
    function blockSummary(n){
        if (n.field === approvalFact) return graph().wires.some(w => w.from === n.id) ? 'Approval required' : 'Approval not required · unwired';
        if (n.actionKind === 'UpdateArtwork') return (catalog.artworkPresets || []).find(preset => preset.id === n.presetId)?.name || 'Choose an artwork preset';
        return n.kind==='Fact'?(catalog.facts.find(f=>f.id===n.field)?.label||n.field||'Choose metadata'):n.kind==='Condition'?(n.operator||'equals')+' · '+(n.compareWithInput?'wired reference':n.text??n.number??n.date??String(!!n.value)):n.kind==='Literal'?String(n.text??n.number??n.date??!!n.value):n.kind==='Delay'?durationLabel(n.delaySeconds):n.kind==='Remove'?'Remove media':n.kind==='Action'?actionNames[n.actionKind]:names[n.kind];
    }
    function metadataProvider(field) {
        const prefix = field?.split('.')[0];
        return Object.hasOwn(window.RemovalCanvas.providerNames, prefix) ? prefix : 'jellyfin';
    }
    function selectCard(card, n, redraw = () => {}) {
        card.dataset.nodeId = n.id;
        function choose() {
            selectedNode = n.id;
            for (const other of body.querySelectorAll('[data-node-id]')) other.dataset.selected = String(other === card);
            redraw();
        }
        card.addEventListener('focusin', event => { if (!event.target.closest('.dq-port,.dq-eject')) choose(); });
        card.addEventListener('keydown', event => {
            if (event.target !== card || event.key !== 'Enter') return;
            event.preventDefault(); event.stopPropagation(); inspectNode(n, card);
            body.querySelector('.dq-signal-inspector pre')?.focus();
        });
        card.addEventListener('click', event => {
            if (event.target.closest('.dq-port,.dq-eject')) return;
            choose();
            if (!event.target.closest('button,input,select,textarea,a')) { card.focus(); inspectNode(n, card); }
        });
    }
    function renderInspector(parent, g, n) {
        if (['Action', 'Remove'].includes(n.kind)) {
            const mode = n.actionKind || 'RemoveMedia';
            select(parent, 'Action', Object.entries(actionNames).filter(([value]) => value !== 'ApplyArtwork' || mode === value).map(([value, label]) => ({ value, label })), mode, value => {
                if (value === mode) return;
                n.kind = 'Action'; n.actionKind = value;
                if (!collectionAction(value)) n.collectionId = null;
                changeType(n, { presetId: null, artworkInputs: null });
            });
            if (mode === 'RemoveMedia' && catalog.executionIntegrated === false) parent.append(make('small', 'Automatic removal is unavailable in this build.'));
            if (collectionAction(mode)) {
                const legacy = catalog.collectionPresets?.find(preset => preset.id === n.presetId);
                const current = n.collectionId || legacy?.collectionId || n.presetId || '';
                const choices = [{ value: '', label: 'Choose a collection' }, ...(catalog.collections || []).map(({id, name}) => ({ value: id, label: name }))];
                if (current && !choices.some(option => option.value === current))
                    choices.push({ value: current, label: legacy?.name || 'Saved collection unavailable' });
                const choose = id => { n.collectionId = id || null; n.presetId = null; changed(); };
                const picker = select(parent, 'Collection', choices, current, choose);
                const selectCollection = item => {
                    if (!picker.isConnected) return;
                    if (!catalog.collections.some(collection => collection.id === item.id)) catalog.collections.push(item);
                    if (![...picker.options].some(option => option.value === item.id)) picker.append(new Option(item.name, item.id));
                    picker.value = item.id; choose(item.id);
                };
                window.RemovalCanvas.collectionFinder(parent, selectCollection);
                window.RemovalCanvas.collectionCreator(parent, selectCollection);
                if (mode === 'RemoveFromCollection') parent.append(make('small', 'Removes only memberships added by Deletion Requests.'));
            }
            if (mode === 'UpdateArtwork') {
                const presets = catalog.artworkPresets || [];
                const current = presets.find(preset => preset.id === n.presetId);
                const choose = id => {
                    const artworkInputs = window.RemovalCanvas.mergeArtworkInputs(presets.find(preset => preset.id === id)?.inputs || [], n.artworkInputs || []);
                    if (artworkInputs.length > 12) {
                        canvasNotice('Remove unused artwork inputs before choosing this preset.');
                        render();
                        return;
                    }
                    changeType(n, { presetId: id || null, artworkInputs });
                };
                const options = [{ value: '', label: 'Choose an artwork preset' }, ...presets.map(({id, name}) => ({ value: id, label: name }))];
                if (n.presetId && !current) options.push({ value: n.presetId, label: 'Preset unavailable' });
                select(parent, 'Artwork preset', options, n.presetId || '', choose);
                if (current?.inputs.some(input => !n.artworkInputs?.some(port => port.name === input.name && port.type === input.type)))
                    button(parent, 'Refresh preset inputs', () => choose(current.id));
            }
            if (mode === 'ApplyArtwork') parent.append(make('small', 'Uses the design selected in Artwork.'));
            if (mode === 'RemoveMedia') parent.append(make('small', 'Existing removal safeguards still apply.'));
        }
        if (n.kind === 'Fact') select(parent, 'Metadata field', catalog.facts.map(f => ({ value: f.id, label: f.label + ' · ' + f.type })), n.field, id => { const f = catalog.facts.find(f => f.id === id); changeType(n, { field: id, factType: f.type, ...(n.field === approvalFact ? { name: f.label } : {}) }); });
        if(n.kind==='Literal'){const connected=graph().wires.some(w=>w.from===n.id);if(connected)parent.append(make('span',n.factType||'Boolean','dq-preview-badge dq-value-type'));else select(parent,'Value type',['Boolean','Number','Text','Date'],n.factType||'Boolean',v=>{if(!graph().wires.some(w=>w.from===n.id))changeType(n,literalForType(n,v)||{});});if(n.factType==='Number')field(parent,'Value',n.number||0,v=>n.number=v,'number');else if(n.factType==='Text')field(parent,'Value',n.text||'',v=>n.text=v);else if(n.factType==='Date')field(parent,'Value (ISO 8601)',n.date||'',v=>n.date=v||null);else check(parent,'Value',n.value,v=>n.value=v);}
        if (n.kind === 'Users' || n.kind === 'Condition' && n.inputType === 'Users') users(parent, 'Users', n.users || [], ids => n.users = ids);
        if (n.kind === 'Condition') {
            check(parent, 'Check selected users’ last play of this media', n.field === lastPlayed, v => changeType(n, { field: v ? lastPlayed : null, inputType: v ? 'UserDates' : 'Boolean', operator: v ? 'older-days' : 'equals', number: v ? 30 : 0, compareWithInput: false }));
            if (n.field !== lastPlayed) select(parent, 'Input type', catalog.comparisons.map(c => c.type), n.inputType || 'UserNumbers', v => changeType(n, { inputType: v, operator: 'equals' }));
            const comparisons=catalog.comparisons.find(c => c.type === (n.inputType || 'UserNumbers')).operators;
            select(parent, 'Comparison', comparisons.map(op=>({value:op,label:op==='is-unknown'?'Is Unknown':op})), n.operator || 'equals', v => changeType(n,v==='is-unknown'?{operator:v,compareWithInput:false}:{operator:v}));
            if (n.field !== lastPlayed && n.operator !== 'is-unknown') check(parent, 'Compare with wired reference', n.compareWithInput, v => changeType(n, { compareWithInput: v }));
            const referenceType=ports({...n,compareWithInput:true},false).reference;if(n.operator!=='is-unknown'&&['Boolean','Number','Date','Text'].includes(referenceType))button(parent,'Use value node',()=>{if(g.nodes.length>=128)return;const position=window.RemovalCanvas.nearInput(g.nodes,n,node=>{const card=body.querySelector('[data-node-id="'+node.id+'"]');return {width:card?.offsetWidth||300,height:card?.offsetHeight||180};}),literal=newNode('Literal',referenceType,position.x,position.y);literal.number=n.number||0;literal.text=n.text||'';literal.value=n.value||false;literal.date=n.date||new Date().toISOString();n.compareWithInput=true;g.nodes.push(literal);g.wires=g.wires.filter(w=>!(w.to===n.id&&w.input==='reference'));g.wires.push({from:literal.id,output:'value',to:n.id,input:'reference'});selectedNode=literal.id;changed();render();});
            if (!n.compareWithInput && n.operator !== 'is-unknown') { if (['Boolean', 'UserBooleans'].includes(n.inputType)) check(parent, 'Expected true', n.value, v => n.value = v); else if (n.inputType === 'Text') field(parent, 'Expected text', n.text, v => n.text = v); else if (['Date', 'UserDates'].includes(n.inputType) && !['older-days', 'newer-days'].includes(n.operator)) field(parent, 'Expected date (ISO 8601)', n.date, v => n.date = v || null); else if (n.inputType !== 'Users') field(parent, 'Number / age in days', n.number || 0, v => n.number = v, 'number'); }
        }
        if (n.kind === 'Decoder') { select(parent, 'Mode', ['Pulse', 'Step'], n.mode || 'Pulse', v => { n.mode = v; changed(); }); const count=field(parent, 'Exact notification count', n.number || 0, v => n.number = v, 'number', 'Pulse latches once; Step is true each time this exact count is observed.');count.min='0';count.max='2147483647';count.step='1'; }
        if (n.kind === 'Delay') {
            const duration = make('fieldset', undefined, 'dq-duration-fields'), inputs = [];
            duration.append(make('legend', 'Duration'));
            for (const [name, value, scale] of durationParts(n.delaySeconds)) {
                const input = field(duration, name, value, () => {
                    for (const [part] of inputs) part.setCustomValidity('');
                    if (inputs.some(([part]) => !part.validity.valid)) return;
                    const seconds = inputs.reduce((sum, [part, unit]) => sum + part.valueAsNumber * unit, 0);
                    if (seconds > 31536000) { input.setCustomValidity('The maximum delay is 365 days.'); return; }
                    n.delaySeconds = seconds;
                }, 'number');
                input.min = '0'; input.max = String(({ Days: 365, Hours: 23, Minutes: 59, Seconds: 59 })[name]);
                input.step = '1'; input.required = true; inputs.push([input, scale]);
            }
            parent.append(duration, make('small', 'Starts when the input is true. Resets when it becomes false.'));
        }
        if (n.kind === 'Wait') parent.append(make('small', 'Holds this branch without removing or cancelling anything. For a timed action, use Delay before the action.'));
        if (n.kind === 'Consent' || n.kind === 'Notification') field(parent, 'Notification text', n.text, v => n.text = v);
        if (n.kind === 'Notification') { select(parent, 'Notification kind', ['Consent', 'Information'], n.noticeKind || 'Consent', v => { n.noticeKind = v; changed(); render(); }); if ((n.noticeKind || 'Consent') === 'Consent') select(parent, 'Shared consent block', [{ label: 'Select consent block', value: '' }, ...g.nodes.filter(x => x.kind === 'Consent').map(x => ({ label: x.name || x.id, value: x.id }))], n.consentBlockId || '', v => { n.consentBlockId = v || null; changed(); }); }
        if (n.kind === 'Consent') parent.append(make('p', 'Requested means everyone was asked, not everyone allowed. All notices for this block and recipient share Allow / Keep answers.', 'dq-muted'));
        if (n.kind === 'Unsupported') parent.append(make('pre', n.unsupportedPayload, 'dq-code'));
    }
    function renderEntries() {
        const section = make('section', undefined, 'dq-settings-card'); section.dataset.manualEntries = '';
        section.append(make('h3', 'Manual entry points'));
        body.append(section);
        const starter = select(section, 'New entry matches', [
            { label: 'Selected accounts', value: 'Users' }, { label: 'Administrator', value: 'administrator' },
            { label: 'Non-administrator', value: 'non-administrator' }, { label: 'Fallback', value: 'Default' }
        ], 'Users', () => {});
        const add = button(section, 'Add entry point', () => {
            if (!handler()) return;
            if (config.entryPoints.length === 100) { status.textContent = 'Entry point limit: 100.'; return; }
            const option = starter.value, property = ['administrator', 'non-administrator'].includes(option);
            selectedEntry = newId();
            config.entryPoints.push({ id: selectedEntry, name: starter.selectedOptions[0].textContent, handlerId: selected,
                kind: property ? 'Property' : option, property: property ? option : null,
                priority: nextPriority(config.entryPoints.map(e => e.priority)), enabled: false, users: [], authority: 0 });
            changed(); render();
            body.querySelector('[data-entry-id] input')?.focus();
        });
        add.disabled = !handler();
        const entry = config.entryPoints.find(e => e.id === selectedEntry);
        const doc = entryPoints => ({ version: 1, format: 'deletion-requests-manual', entryPoints });
        window.RemovalCanvas.jsonExchange(section, {
            title: 'Import / export entry points', label: 'Manual entry points (JSON)', valid: exchangeValid(),
            exports: [
                ['Export all entry points', 'deletion-requests-manual.json', () => doc(config.entryPoints)],
                ...(entry ? [['Export this entry point', 'deletion-requests-entry.json', () => doc([entry])]] : [])
            ],
            imports: [['Add disabled entry points', async (document, current) => {
                const draft = config;
                const {entryPoints} = await request('POST', '/import-entries', { document }, epoch);
                if (!current() || config !== draft) return;
                if (config.entryPoints.length + entryPoints.length > 100) throw importError('Entry point limit: 100.');
                if (entryPoints.some(entry => !config.handlers.some(handler => handler.id === entry.handlerId)))
                    throw importError('An entry point uses a missing handler. Update its handlerId to a handler on this server.');
                assignDraftPriorities(entryPoints, ['priority'], config.entryPoints.map(e => e.priority));
                config.entryPoints.push(...entryPoints);
                selectedEntry = entryPoints[0].id; changed(); render();
                status.textContent = 'Imported disabled entry points. Review accounts and permissions before saving.';
            }]],
            guide: ['Manual entry point guide', manualGuide]
        });
        if (!entry) return;
        const row = make('fieldset', undefined, 'dq-settings-card'); row.dataset.entryId = entry.id;
        row.append(make('legend', 'Edit entry point')); section.append(row);
        field(row, 'Name', entry.name ?? window.RemovalRouting.entryName(entry), v => { entry.name = v; paintOverview(); }).maxLength = 100;
        field(row, 'Description', entry.description, v => { entry.description = v; paintOverview(); }).maxLength = 1000;
        check(row, 'Enabled', entry.enabled !== false, v => { entry.enabled = v; paintOverview(); });
        const grid = make('div', undefined, 'dq-entry-grid'); row.append(grid);
        const matchOptions = make('div', undefined, 'dq-entry-match-options');
        function renderMatchOptions() {
            matchOptions.replaceChildren();
            if (entry.kind === 'Property') select(matchOptions, 'Account property', [
                { label: 'Administrator', value: 'administrator' }, { label: 'Non-administrator', value: 'non-administrator' }
            ], entry.property || '', v => { entry.property = v; changed(); });
            if (entry.kind === 'Users') users(matchOptions, 'Accounts', entry.users || [], ids => entry.users = ids);
            matchOptions.hidden = entry.kind === 'Default';
        }
        select(grid, 'Match', [{label:'Default',value:'Default'}, {label:'Account property',value:'Property'}, {label:'Selected accounts',value:'Users'}], entry.kind, v => {
            entry.kind = v;
            if (v === 'Property') entry.property ??= 'administrator';
            changed(); renderMatchOptions(); paintOverview();
            grid.querySelector('select')?.focus({ preventScroll: true });
        });
        const priority = field(grid, 'Priority', entry.priority, v => { entry.priority = v; paintOverview(); }, 'number');
        priority.min = -1000000; priority.max = 1000000; priority.step = 1; priority.required = true;
        priority.dataset.priority = 'entry';
        grid.append(matchOptions); renderMatchOptions();
        select(grid, 'Handler', config.handlers.map(h => ({ label: h.name, value: h.id })), entry.handlerId, v => { entry.handlerId = v; changed(); paintOverview(); });
        select(grid, 'Request permission', [{ label: 'Denied', value: '0' }, { label: 'Own requests', value: '1' }, { label: 'Any accessible media', value: '2' }], String(({ Denied: 0, OwnRequests: 1, AnyAccessibleItem: 2 })[entry.authority] ?? entry.authority ?? 1), v => { entry.authority = Number(v); changed(); paintOverview(); });
        const actions = make('div', undefined, 'dq-actions'); row.append(actions);
        button(actions, 'Save entry point', saveWorkflows, true);
        button(actions, 'Remove entry point', () => {
            config.entryPoints = config.entryPoints.filter(e => e !== entry);
            selectedEntry = undefined; changed(); render();
            body.querySelector('[data-manual-entries] button')?.focus({ preventScroll: true });
        });
    }
    function renderDefaults() {
        const section=make('details',undefined,'dq-settings-card suiteReference');
        section.append(make('summary','Metadata defaults & unavailable reads'),make('p','A failed read is not proof of consent, inactivity or access.'));
        const wrap=make('div',undefined,'suiteTableWrap'),table=make('table'),head=make('thead'),header=make('tr'),rows=make('tbody');
        table.setAttribute('aria-label','Metadata defaults');wrap.tabIndex=0;wrap.setAttribute('role','region');wrap.setAttribute('aria-label','Metadata reference');
        for(const text of ['Field','When missing','When a read fails']){const th=make('th',text);th.scope='col';header.append(th);}
        const metadata=[...catalog.facts,{id:lastPlayed,label:'Last played by selected users',type:'UserDates',absentDefault:'Unknown',failureDefault:'Unavailable',source:'Jellyfin playback for the selected media'}];
        function formatted(value){
            const td=make('td'),match=/^(Unknown|Unavailable|\[\]|true|false|—)(.*)$/.exec(value||'');
            if(!match){td.textContent=value??'—';return td;}
            td.append(make('code',match[1],'suiteJsonLiteral'));if(match[2].trim())td.append(make('small',match[2].trim(),'dq-default-note'));return td;
        }
        for(const f of metadata){
            const row=make('tr'),label=make('th',f.label);label.scope='row';
            const key=make('code',f.id,'suiteJsonKey'),type=make('code',f.type,'suiteJsonNumber');
            const info=make('div',undefined,'dq-metadata-field');info.append(key,type);
            label.append(info,make('small',f.source,'dq-muted'));row.append(label,formatted(f.absentDefault),formatted(f.failureDefault));rows.append(row);
        }
        head.append(header);table.append(head,rows);wrap.append(table);section.append(wrap);body.append(section);
    }
    const importError = message => Object.assign(new Error(), { importMessage: message + ' Nothing imported.' });
    function exchangeValid() {
        const stamp = epoch;
        return () => visible() && !busy && current(stamp);
    }
    function renderExchange(parent, h) {
        window.RemovalCanvas.jsonExchange(parent, {
            title: 'Import / export handlers', label: 'Handler JSON', valid: exchangeValid(),
            exports: [
                ['Export all handlers', 'deletion-requests-handlers.json', () => ({
                    version: 1, format: 'deletion-requests-handlers',
                    handlers: config.handlers.map(handler => ({ ...handler, enabled: false }))
                })],
                ...(h ? [['Export this handler', 'deletion-requests-handler.json', () =>
                    request('POST', '/export', { handler: h, external: false }, epoch)]] : [])
            ],
            imports: [['Import as new disabled handler', async (document, current) => {
                const draft = config;
                const bundle = JSON.parse(document);
                const multiple = Object.keys(bundle ?? {}).some(key => key.toLowerCase() === 'handlers');
                const result = await request('POST', multiple ? '/import-handlers' : '/import', { document }, epoch);
                if (!current() || config !== draft) return;
                const handlers = result.handlers || [result.handler];
                if (config.handlers.length + handlers.length > 50) throw importError('Handler limit: 50.');
                assignDraftPriorities(handlers, ['manualPriority', 'automaticPriority'], contributionPriorities());
                config.handlers.push(...handlers);
                selected = handlers[0].id; selectedNode = ''; boxed.clear(); live.clear();
                changed(); render();
                status.textContent = 'Imported disabled handlers. Test before enabling.';
            }]],
            guide: ['Handler authoring guide', handlerGuide]
        });
    }
    function renderBlockExchange(parent, h) {
        const g = h.graph;
        window.RemovalCanvas.jsonExchange(parent, {
            title: 'Import / export handler blocks', label: 'Handler block graph (JSON)', valid: exchangeValid(),
            guide: ['Handler blocks guide', () => handlerGuide(true)],
            exports: [['Export selected blocks', 'deletion-requests-blocks.json', () => {
                const ids = new Set(boxed.size ? boxed : selectedNode ? [selectedNode] : []);
                if (!ids.size) throw importError('Select a block or box-select a group on the canvas.');
                for (const node of g.nodes) if (ids.has(node.id) && node.consentBlockId) ids.add(node.consentBlockId);
                return { version: g.version, nodes: g.nodes.filter(node => ids.has(node.id)),
                    wires: g.wires.filter(wire => ids.has(wire.from) && ids.has(wire.to)) };
            }]],
            imports: [['Add handler blocks', async (document, current) => {
                const draft = config;
                const blocks = await request('POST', '/import-blocks', { document }, epoch);
                if (!current() || config !== draft || handler() !== h) return;
                if (g.nodes.length + blocks.nodes.length > 128 || g.wires.length + blocks.wires.length > 512 ||
                    [...g.nodes, ...blocks.nodes].filter(node => node.actionKind === 'UpdateArtwork').length > 16)
                    throw importError('The resulting graph exceeds the block, wire or artwork-action limit.');
                if (h.enabled && config.handlers.length === 50) throw importError('Free a handler slot to import into a disabled copy.');
                const destination = h.enabled ? { ...structuredClone(h), id: newId(), name: h.name.slice(0, 95) + ' copy',
                    enabled: false, ...newHandlerPriorities() } : h;
                const ids = new Map(blocks.nodes.map(node => [node.id, newId()]));
                const minY = Math.min(...blocks.nodes.map(node => node.y));
                const maxY = Math.max(...blocks.nodes.map(node => node.y));
                const top = Math.min(10000 - maxY, Math.max(...g.nodes.map(node => node.y), 0) + 240 - minY);
                destination.graph.nodes.push(...blocks.nodes.map(node => ({
                    ...node, id: ids.get(node.id), y: node.y + top,
                    ...(node.consentBlockId ? { consentBlockId: ids.get(node.consentBlockId) } : {})
                })));
                destination.graph.wires.push(...blocks.wires.map(wire => ({ ...wire, from: ids.get(wire.from), to: ids.get(wire.to) })));
                if (destination !== h) config.handlers.push(destination);
                selected = destination.id; selectedNode = ids.values().next().value; boxed.clear(); live.clear();
                changed(); render();
                status.textContent = destination === h ? 'Blocks added to the disabled handler draft.' : 'Blocks added to a disabled copy of the handler.';
            }]]
        });
    }
    function manualGuide() {
        return `# Deletion Requests — manual entry points

Produce native JSON with the version and format below. Use synthetic placeholders in AI conversations. Set handlerId to a handler on this server and select real accounts locally. Import adds disabled entry points with new IDs and unused priorities; no route changes until you enable and save. Review permissions before enabling.

## How routing works
- Selected accounts (Users) win first, then Account property (Property), then Fallback (Default). Within each group the highest priority wins. A matching Denied route stops intake. A previously selected route that becomes invalid does not fall through for an existing request.
- Users uses a list of native Jellyfin account GUIDs. Property accepts administrator or non-administrator. Fallback applies when no more specific route matches. Disabled entries do not route requests.
- Request permission: 0 Denied, 1 Own requests (requires verified ownership), 2 Any accessible media. Native visibility still applies. Prefer the narrowest scope. A route grants neither consent nor administrator approval; handler contribution priorities are separate.

## Example: disabled selected-account exception
\`\`\`json
${JSON.stringify({version:1,format:'deletion-requests-manual',entryPoints:[{id:'account-exception',name:'Selected accounts',kind:'Users',handlerId:'default',priority:10,enabled:false,users:[],authority:0}]},null,2)}
\`\`\`
`;
    }
    function handlerGuide(blocks = false) { return `# Deletion Requests — ${blocks ? 'handler blocks' : 'handler'} authoring guide

Generate only native JSON. Do not ask for secrets, production paths, history or real user names. Ask the administrator to substitute locally verified identifiers. Import creates a disabled draft, not an immediate save, permission grant or execution. Give an explanation and suggested positive, negative and missing-evidence tests.

${blocks ? 'Import a graph fragment directly: {"version":1,"nodes":[...],"wires":[...]}. Include both ends of every wire and the referenced Consent block for consent notifications. Import gives blocks fresh IDs and does not connect them to existing blocks. An enabled handler gets a disabled copy.' : 'A single handler uses format "deletion-requests" with one handler field. A bundle uses format "deletion-requests-handlers" with a handlers array. Both use version 1. Imported handlers get new IDs and unused priorities. Rebind rules and manual entry points locally; they are separate documents. New handlers start disabled with Entry → Wait.'}

Each graph has version 1, nodes and wires. Node: {"id":"node","kind":"Start","x":40,"y":40}. Wire: {"from":"node","output":"out","to":"next","input":"in"}. IDs are unique, 1–100 ASCII letters/digits/_/-. Maximum 128 nodes and 512 unique wires. Match exact port types. No immediate cycles. Consent/notification request inputs cross a persisted evaluation boundary; don't use them to assert consent.

AND requires every Boolean input, OR any, XOR exactly one (at least two inputs), NOT inverts a Boolean result. Missing evidence does not become a grant through NOT. User fan-in unions lists. Cancel wins over Remove; Wait does not veto an independent terminal. Remove expresses intent; dispatch still requires live native access, exact scope and files, playback checks and a durable claim. Radarr handles movies and Sonarr handles whole series or seasons only after provider opt-in. Seerr is optional requester metadata and cannot remove media.

A Condition uses inputType, operator and a typed comparison value (value Boolean, number, text, date ISO 8601 or users GUID list); wired references require compareWithInput:true. A date age operator uses number in days. To check selected users' last play of this exact media use kind:"Condition", field:"media.lastPlayedByUser", inputType:"UserDates", operator:"older-days", number:30, and wire a Users output into "users". Movie only, series episodes, or episodes of the selected season; never account-wide. The list result requires every user (empty is not a match). For "is-unknown" omit the reference; a missing date is not a date literal and does not equal another unknown date. An unavailable playback read is not proof of no play.

Consent takes users and request, shares Allow/Keep per user and block, and its requested output does not mean allowed. A consent Notice uses noticeKind:"Consent" and consentBlockId; Information does not collect consent. Decoder takes UserNumbers; set number to the exact count, mode "Pulse" or "Step", and operator "equals". Inbox creation counts once, not delivery, view or repeated evaluation. Delay uses delaySeconds (0–31536000), starts on true, and resets when all inputs are false. Test / Preview is read-only.

For artwork use kind:"Action", actionKind:"UpdateArtwork", and presetId from Artwork. Wire a Boolean to "in"; true queues the artwork without approval for removal. Copy the preset's artworkInputs (array of {name,type}); wire compatible outputs to "value-" plus the name. Placeholder types are Text, Number, Date and Boolean. Unwired or unavailable values render as Unavailable. AddToCollection and RemoveFromCollection use the Jellyfin collectionId and a Boolean "in". Removal affects only plugin-owned memberships.

Manual Requests routes selected accounts first, then account properties, then the default. Higher unique priority wins within each group. For shared requests, assign every manualPriority and automaticPriority a unique value; the highest contribution wins.

## Example
\`\`\`json
${JSON.stringify(blocks ? catalog.starterGraph : {version:1,format:'deletion-requests',handler:{id:'draft',name:'Wait for review',enabled:false,graph:catalog.starterGraph}},null,2)}
\`\`\`

## Node templates (input → output)
${catalog.templates.filter(t=>t.kind!=='Unsupported').map(t=>`- ${t.kind}: ${JSON.stringify(t.inputs)} → ${JSON.stringify(t.outputs)}`).join('\n')}
Fact and Literal have a typed value output; Condition ports depend on the chosen input type above.

## Facts and defaults
${catalog.facts.map(f=>`- ${f.id}: ${f.type}; Default: ${f.failureDefault}; verified absence: ${f.absentDefault}; source: ${f.source}`).join('\n')}

## Comparisons
${catalog.comparisons.map(c=>`- ${c.type}: ${c.operators.join(', ')}`).join('\n')}
`; }
    function renderPreview(parent) { const section = make('section', undefined, 'dq-settings-card dq-preview-panel'); section.append(make('h3', 'Test handler'),make('span','Read-only','dq-preview-badge'));
        const help = window.SuiteAdminUI?.help?.('Preview a sample or an existing request. Active signals glow; unavailable evidence stays distinct from false. Testing never sends notices or changes requests.', 'How handler testing works');
        if (help) section.append(help);
        const toolbar = make('div', undefined, 'dq-editor-toolbar'); section.append(toolbar); select(toolbar, 'Request evidence', [{ label: 'No target — media evidence unavailable', value: '' }, ...(catalog.requests || []).map(r => ({ label: r.title, value: r.id }))], previewTarget, v => {previewTarget=v;schedulePreview();});
        button(toolbar, 'Test / Preview', () => schedulePreview(true), true);
        const note = make('p', previewReport ? 'Test trace ready.' : '', 'dq-page-status');
        note.dataset.previewState='';note.setAttribute('role','status');section.append(note);
        window.RemovalCanvas.testLegend(section, () => { live.clear(); note.textContent = 'Trace cleared.'; });
        reportView = window.RemovalCanvas.previewDetails(); section.append(reportView.panel); parent.append(section);
    }
    function paintReport() {
        if (!reportView) return;
        if (!previewReport) { reportView.set(null); return; }
        const { facts, trace, presentationActions, ...summary } = previewReport;
        reportView.set(previewReport, previewYaml, [
            ['summary', 'Result', summary],
            ['trace', 'Handler blocks', trace, items => items.map(item => {
                const node = graph()?.nodes.find(n => n.id === item.nodeId);
                const values = Object.values(item.outputs || {}).map(signalState);
                const state = values.includes('unavailable') ? 'Unavailable' : values.includes('true') ? 'True' :
                    values.length && values.every(value => value === 'false') ? 'False' : item.state;
                return [item.nodeId, node ? label(node) : item.nodeId, item, state];
            })],
            ['facts', 'Request evidence', facts],
            ['presentation', 'Artwork and collection actions', presentationActions]
        ]);
    }
    function load() {
        return run(async stamp => {
            catalog = await request('GET', '', undefined, stamp);
            const saved = catalog.configuration;
            retainedDraft ??= ui()?.editorDraft?.('handlers', token);
            edits.clear(); layoutInitialized.clear(); canvasViews.clear(); extraInputs.clear();
            config = retainedDraft?.config || saved;
            savedSnapshot = retainedDraft?.baseline || snapshot();
            selected = config.handlers.find(h => h.id === (requestedHandler || retainedDraft?.selected || selected))?.id || config.handlers[0]?.id || '';
            requestedHandler = undefined; selectedNode = ''; trace = []; previewYaml = ''; sourcePort = null;
            dirty = !!retainedDraft; newerConfiguration = null; keepDraft(null);
            status.textContent = dirty ? 'Unsaved draft restored.' : '';
            applySavedConfiguration(saved);
            render(); edits.reset();
            page.dispatchEvent(new CustomEvent('dq-handlers-saved', { detail: { handlers: saved.handlers, entryPoints: saved.entryPoints } }));
        });
    }
    function keepDraft(value) {
        retainedDraft = value;
        ui()?.editorDraft?.('handlers', token, value);
    }
    function hide() {
        if (!active) return;
        if (token !== ApiClient.accessToken()) keepDraft(null);
        else if (config) keepDraft(dirty ? { config, baseline: savedSnapshot, selected } : null);
        active = false; epoch++;live.clear();redrawSignals=()=>{};reportView=undefined;canvasNotice=()=>{};boxed.clear();extraInputs.clear();previewTarget='';edits.clear();layoutInitialized.clear();canvasViews.clear();savedSnapshot='';config = catalog = null; dirty = false; trace = []; previewYaml = ''; sourcePort = null;
        newerConfiguration = null;
        overview?.dispose(); overview = null;
        body.replaceChildren(); controls.disabled = true;
    }
    function show() { if (active) return; active = true; if (token !== ApiClient.accessToken()) retainedDraft = null; token = ApiClient.accessToken(); epoch++; controls.disabled = false; render(); if (visible()) load(); }
    page.addEventListener('viewhide', hide);
    const lifecycle = new AbortController();
    page.addEventListener('viewdestroy', () => { hide(); lifecycle.abort(); retainedDraft = null; });
    page.addEventListener('viewshow', show);
    window.addEventListener('pagehide', hide, { signal: lifecycle.signal });
    window.addEventListener('storage', () => { if (token !== ApiClient.accessToken()) { hide(); keepDraft(null); } }, { signal: lifecycle.signal });
    window.addEventListener('beforeunload', event => { if (dirty && active) { event.preventDefault(); event.returnValue = ''; } }, { signal: lifecycle.signal });
    page.addEventListener('dq-section', event => {
        const host = event.detail.section === 'manual' ? manualHost : event.detail.section === 'handlers' ? handlersHost : null;
        if (!host) { live.clear(); return; }
        if (root.parentElement !== host) { live.clear(); host.prepend(root); render(); }
        if (!config) load(); else { paintOverview(); schedulePreview(); }
    });
    page.addEventListener('dq-presentation-presets-saved', event => {
        if (catalog && current(epoch)) Object.assign(catalog, normalize(event.detail));
    });
    render();
    if (visible()) load();
})();
