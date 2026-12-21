(() => {
    'use strict'; const page = document.getElementById('automaticDeletionAdmin'); if (!page || page.dataset.bound) return; page.dataset.bound = 'true';
    const el = id => page.querySelector('#' + id); let revision = null, active = true, epoch = 0, rules = [], savedNames = new Map(), editors = [], filters=null, selected=null;
    let session=ApiClient.accessToken?.()??null,mutationBusy=false,loadPromise=null,savedDraft='',savedActive='',enabledConfiguration=false;
    const draftState=()=>JSON.stringify({enabled:el('arEnabled').checked,intervalHours:Number(el('arHours').value),rules,filters});
    function activeRules({ rules, filters, intervalHours } = JSON.parse(draftState())) {
        const semantic = ({ name, description, circuit, ...rule }) => ({ ...rule,
            circuit: circuit ? window.RemovalCanvas.previewGraph(circuit) : null });
        const enabledIds = new Set(rules.filter(rule => rule.enabled).map(rule => rule.id));
        return JSON.stringify({
            intervalHours,
            rules: rules.filter(rule => rule.enabled).map(semantic),
            filters: (filters || []).filter(input => input.outputs.some(id => enabledIds.has(id))).map(input => ({
                id: input.id, libraryId: input.libraryId, outputs: input.outputs.filter(id => enabledIds.has(id)),
                predicate: input.predicate.enabled ? semantic(input.predicate) : null
            }))
        });
    }
    const newId = window.RemovalCanvas.id;
    const defaultPredicate=()=>({id:newId(),name:'Library conditions',enabled:false,match:'all',conditions:[{field:'added',operator:'exists',value:null}]});
    let generatedJson = '';
    let view={zoom:1,panX:0,panY:0}; // Retain the saved document field; the overview no longer edits it.
    let nativeLibraries=[],nativeCollections=[];
    let entryPoints=[], ruleWorkflows=[];
    let artworkPresets=[], collectionPresets=[], artworkFields=[];
    const workspace = page.closest('#deletionQueueAdmin');
    const overviewHost = workspace.querySelector('[data-rule-overview]');
    const routingStatus = overviewHost.querySelector('[data-routing-status]');
    function paintOverview() {
        if (!active || revision === null || (ApiClient.accessToken?.() ?? null) !== session) return;
        routingStatus.textContent = '';
        workspace.dispatchEvent(new CustomEvent('dq-rule-routing', {
            detail: { filters: filters || [], rules, libraries: nativeLibraries, saved: { entryPoints }, selected }
        }));
    }
    function edit(kind, id) {
        if (!active || mutationBusy || (ApiClient.accessToken?.() ?? null) !== session) return;
        if (!(kind === 'filter' ? filters : rules)?.some(item => item.id === id)) return;
        const same = selected?.kind === kind && selected.id === id;
        selected = { kind, id };
        workspace.querySelector('[data-workspace-tab="rules"]')?.click();
        workspace.dispatchEvent(new CustomEvent('dq-select-editor', { detail: 'rules' }));
        if (!same) render(); else workflowUpdate?.(true);
        const heading = page.querySelector('.ar-rule legend');
        if (window.DeletionRequestsUI?.reveal) window.DeletionRequestsUI.reveal(heading);
        else heading?.focus({ preventScroll: true });
    }
    workspace.addEventListener('dq-edit-rule-card', event => edit(event.detail.kind, event.detail.id));
    workspace.addEventListener('dq-workflows-saved', event => {
        if (!active) return;
        ({ entryPoints, ruleWorkflows } = event.detail);
        paintOverview();
    });
    workspace.addEventListener('dq-presentation-presets-saved', event => {
        if (!active || (ApiClient.accessToken?.() ?? null) !== session) return;
        const presets = normalize(event.detail);
        artworkPresets = presets.artworkPresets || [];
        collectionPresets = presets.collectionPresets || [];
    });
    let legacyLibrary='';
    const firstLibrary=()=>nativeLibraries[0]?.id||'';
    const layoutInitialized=new Set();
    const testSessions=new Map();let previewContext=null;
    const live=window.RemovalCanvas.livePreview(payload=>call('POST','/test',payload),result=>{
        const c=previewContext;if(!c)return;
        c.editor.trace(result.trace||{},result); c.showReport(result); c.legend.hidden = false;
        const presentations = result.presentationActions?.length || 0;
        // Metadata and non-Boolean values have no Boolean signal. Only the
        // connected action outputs determine whether a result is unknown.
        const unknown = c.rule.circuit.nodes.some(block =>
            ['delete','artwork','add-collection','remove-collection'].includes(block.kind) &&
            block.inputs[0] && result.trace?.[block.id] == null);
        const match = result.matches ? 'Matches' : unknown ? 'Match could not be verified' : 'Does not match';
        c.note.textContent = presentations ? `${presentations} presentation ${presentations===1?'update':'updates'} previewed` : match;
    },()=>{
        const c=previewContext;if(!c)return;
        c.editor.trace({});c.showReport(null);c.legend.hidden = true;c.note.textContent='';
    },()=>{if(previewContext)previewContext.note.textContent='Could not test this media. Check the blocks or choose another item.';},()=>active&&!mutationBusy&&(ApiClient.accessToken?.()??null)===session&&!!previewContext?.media.isConnected&&!page.closest('[data-workspace-panel]')?.hidden);
    const historyRule=rule=>({...rule,circuit:window.RemovalCanvas.historyGraph(rule.circuit)});
    const draftSnapshot=()=>JSON.stringify({...JSON.parse(draftState()),rules:rules.map(historyRule),filters:filters?.map(f=>({...f,predicate:historyRule(f.predicate)}))??filters});
    const edits=window.RemovalCanvas.history(draftSnapshot,value=>{if(!active||mutationBusy||(ApiClient.accessToken?.()??null)!==session)return;const focusCanvas=!!document.activeElement?.closest('.ar-circuit'),state=JSON.parse(value);for(const rule of state.rules)window.RemovalCanvas.restoreGraphView(rule.circuit,rules.find(old=>old.id===rule.id)?.circuit);for(const filter of state.filters||[])window.RemovalCanvas.restoreGraphView(filter.predicate.circuit,filters?.find(old=>old.id===filter.id)?.predicate.circuit);rules=state.rules;filters=state.filters;el('arEnabled').checked=state.enabled;el('arHours').value=state.intervalHours;if(selected&&!((selected.kind==='filter'?filters:rules)||[]).some(x=>x.id===selected.id))selected=null;render();if(focusCanvas)page.querySelector('.ar-viewport')?.focus({preventScroll:true});el('arStatus').textContent='Draft restored · nothing submitted';});
    page.addEventListener('keydown',event=>{if(event.target.closest('[data-workflow-settings]')||event.defaultPrevented||event.target.closest('input,select,textarea,[contenteditable=true]')||!(event.ctrlKey||event.metaKey)||!['z','y'].includes(event.key.toLowerCase()))return;event.preventDefault();event.stopPropagation();if(!active||mutationBusy)return;if((ApiClient.accessToken?.()??null)!==session){hide();return;}edits[event.shiftKey||event.key.toLowerCase()==='y'?'redo':'undo']();},true);
    for(const name of ['click','pointerdown','pointerup','keydown'])page.addEventListener(name,event=>{if(active&&(ApiClient.accessToken?.()??null)!==session){hide();event.preventDefault();event.stopImmediatePropagation();}},true);
    page.addEventListener('keydown',event=>{if(!window.RemovalCanvas.saveShortcut(event)||!event.target.closest('.ar-circuit'))return;event.preventDefault();event.stopPropagation();if(!event.repeat&&active&&!mutationBusy&&revision!==null&&!page.closest('[hidden]')){if(event.target.matches('input,select,textarea,[contenteditable=true]'))event.target.blur();el('arForm').requestSubmit();}},true);
    el('arEnabled').addEventListener('change',()=>sync());el('arHours').addEventListener('input',()=>sync());
    function cardPosition(index, rule = false) {
        const cascade = Math.floor(index / 600);
        const x = (rule ? 540 : 40) + Math.floor(index / 60) % 10 * 960 + cascade % 20 * 18;
        const y = 40 + index % 60 * 160 + Math.floor(cascade / 20) % 20 * 18;
        return rule ? { canvasX:x, canvasY:y } : { x, y };
    }
    function migrateFilters(){
        const legacy = filters === null;
        filters ??= [];
        const byId = new Map(filters.map(filter => [filter.id, filter]));
        const names = new Map(nativeLibraries.map(library => [library.id, library.name]));
        function ensure(libraryId) {
            const id = 'library-' + libraryId.replaceAll('-','').toLowerCase();
            if (!byId.has(id)) {
                const filter = {id,name:names.get(libraryId)||'Library',description:'',libraryId,predicate:defaultPredicate(),outputs:[],...cardPosition(filters.length)};
                byId.set(id,filter);
                filters.push(filter);
            }
            return byId.get(id);
        }
        if (legacy) for (const rule of rules) {
            const id = rule.libraryId || legacyLibrary;
            if (id) ensure(id).outputs.push(rule.id);
            else rule.enabled = false;
        }
        const plain = new Set(filters.filter(item => !item.predicate.enabled).map(item => item.libraryId));
        for (const library of nativeLibraries) if (!plain.has(library.id)) ensure(library.id);
    }
    const node = (tag, text) => { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; return e; };
    const normalize = value => Array.isArray(value) ? value.map(normalize) : value && typeof value === 'object' ? Object.fromEntries(Object.entries(value).map(([key, item]) => [key[0].toLowerCase() + key.slice(1), key.toLowerCase()==='trace' ? item : key.toLowerCase()==='sources'&&item ? Object.fromEntries(Object.entries(item).map(([id,position])=>[id,normalize(position)])) : normalize(item)])) : value;
    const button = (label, action) => { const stamp=epoch,holder = node('div'); holder.innerHTML = '<button is="emby-button" type="button" class="raised"></button>'; const b = holder.firstElementChild; b.textContent = label; b.addEventListener('click', event=>{if(!active||stamp!==epoch||!b.isConnected)return;if((ApiClient.accessToken?.()??null)!==session){hide();return;}edits.transaction(()=>action(event));}); return b; };
    function field(host, label, type, value, options) {
        const choice = type === 'checkbox' || type === 'switch';
        const row = node('div'); row.className = options ? 'selectContainer' : choice ? 'checkboxContainer' : 'inputContainer';
        if (type === 'switch') row.innerHTML = '<label><input role="switch" type="checkbox"><span data-caption></span></label>';
        else if (choice) row.innerHTML = '<label><input is="emby-checkbox" type="checkbox"><span data-caption></span></label>';
        else row.innerHTML = options ? '<label></label><select is="emby-select"></select>' : '<label></label><input is="emby-input">';
        const input = row.querySelector('input,select'), caption = row.querySelector('label'); input.id = 'ar-' + newId(); caption.htmlFor = input.id;
        if (choice) { input.checked = !!value; row.querySelector('[data-caption]').textContent = label; }
        else { caption.textContent = label; if (options) for (const [id, title] of options) { const option = node('option', title); option.value = id; input.append(option); } else input.type = type; input.value = value ?? ''; }
        // The shim uses these classes as its initialized marker. Do not add
        // emby-input/select/checkbox before its constructor has run.
        host.append(row); return input;
    }
    const reviewHost = el('arRuleReviews');
    const reviewButton = node('button', 'Load pending matches');
    reviewButton.type = 'button'; reviewButton.className = 'emby-button button-flat';
    reviewButton.onclick = () => loadReviews(reviewHost, 0);
    reviewHost.append(reviewButton);
    function render() {
        const restoreScroll = window.SuiteAdminUI?.preserveScroll?.(el('arRuleCards'));
        try { renderEditor(); }
        finally { restoreScroll?.(); }
    }
    let workflowUpdate;
    function renderEditor() {
        workflowUpdate = null;
        live.clear();previewContext=null;
        editors.forEach(e=>e.dispose());editors=[];
        const cards = el('arRuleCards');
        cards.replaceChildren();
        migrateFilters();
        const filter=selected?.kind==='filter'?filters.find(f=>f.id===selected.id):null;
        const list=filter?[filter.predicate]:rules.filter(r=>r.id===selected?.id);
        for (const rule of list) {
            const index=rules.indexOf(rule), metadata=filter||rule;
            const card = node('fieldset'), legend = node('legend'); card.className = 'ar-rule'; legend.tabIndex = -1; card.append(legend);
            card.dataset.editorId = metadata.id;
            card.dataset.editorKind = selected.kind;
            const title = node('span', metadata.name);
            const type = node('span', filter ? 'Saved filter' : 'Rule'); type.className = 'dq-preview-badge';
            legend.append(title, type);
            const header = node('div'); header.className = 'ar-grid'; card.append(header);
            const name = field(header, 'Title', 'text', metadata.name); name.maxLength = 100; name.required = true; name.oninput = () => { metadata.name = name.value; title.textContent = name.value; sync(true); };
            const description=field(header,'Description (optional)','text',metadata.description||'');description.maxLength=1000;description.oninput=()=>{metadata.description=description.value;sync();};
            const connected=filter?[]:filters.filter(f=>f.outputs.includes(rule.id));
            const incoming=filter?[]:connected;
            const names = new Map(nativeLibraries.map(item => [item.id, item.name]));
            const libraryChoices=filter?nativeLibraries.map(l=>[l.id,l.name]):[...new Map(incoming.map(f=>[f.libraryId,[f.libraryId,names.get(f.libraryId) || 'Unavailable library']])).values()];
            if (filter?.libraryId && !libraryChoices.some(([id]) => id === filter.libraryId)) libraryChoices.unshift([filter.libraryId, 'Saved library unavailable']);
            const testingFields = node('div'); testingFields.className = 'dq-test-fields';
            const library = field(filter ? header : testingFields,filter?'Jellyfin library':'Test library','',filter?.libraryId||incoming[0]?.libraryId||firstLibrary(),libraryChoices);
            library.onchange=()=>{testLibraryId=library.value;scope.value='';if(filter){filter.libraryId=library.value;sync(true);}else testSource=incoming.find(f=>f.libraryId===testLibraryId)||null;void findMedia();};
             if(!filter) {
                  const targets = [['season','Whole seasons'],['series','Entire series'],['movie','Movies'],
                      ['movie-season','Movies and whole seasons'],['','Movies and entire series']];
                  const target = field(header, 'Target', '', rule.targetScope || '', targets);
                  target.onchange = () => edits.transaction(() => {
                      rule.targetScope = target.value || null;
                      rule.enabled = false;
                      testSessions.delete(metadata.id);
                      render();
                       el('arRuleCards').querySelector('[data-rule-target]')?.focus({ preventScroll: true });
                  });
                  target.dataset.ruleTarget = '';
                  const enabled = field(card, 'Enable rule', 'switch', rule.enabled);enabled.disabled=!connected.length; enabled.onchange = () => { rule.enabled = enabled.checked; sync(true); };
                  const settings = node('section'); settings.className = 'dq-rule-options';
                  settings.append(node('h3','Removal request settings')); card.append(settings);
                  const workflow = node('div');
                  workflow.dataset.requestWorkflow = rule.id;
                  const review=field(settings,'Review matches before creating requests','switch',rule.reviewBeforeSubmission);review.onchange=()=>{rule.reviewBeforeSubmission=review.checked;sync();};
                  const expiry=field(settings,'Expire request after days without a match','number',rule.noMatchDays??30);
                  expiry.min='1';expiry.max='365';expiry.step='1';expiry.required=true;expiry.onchange=()=>{if(expiry.reportValidity()){rule.noMatchDays=expiry.valueAsNumber;sync();}};
                  settings.append(workflow);
                  const help = window.SuiteAdminUI?.help?.('Reviewing a match creates a request. Removal still requires the configured checks.', 'About submission review');
                 if (help) settings.querySelector('h3').append(help);
            }
            cards.append(card);
            let testLibraryId=library.value,testSource=filter?null:incoming.find(f=>f.libraryId===testLibraryId)||null;
            function routeSource(source, attached) {
                for (const item of filters) {
                    if (item !== source && (source.predicate.enabled || item.predicate.enabled || item.libraryId !== source.libraryId)) continue;
                    if (!attached) item.outputs = item.outputs.filter(id=>id!==rule.id);
                    else if (item === source) item.outputs = [...new Set([...item.outputs,rule.id])];
                }
                if (!filters.some(item => item.outputs.includes(rule.id))) rule.enabled = false;
                render();
            }
            const connections = node('section');
            connections.className = 'dq-rule-options';
            connections.append(node('h3', filter ? 'Applies to' : 'Jellyfin libraries'));
            const choices = node('div'); choices.className = 'dq-library-choices'; connections.append(choices);
            const compatible = new Set(nativeLibraries.filter(library => {
                const type = library.type?.toLowerCase();
                return !type || type === 'mixed' || type === 'tvshows' && rule.targetScope !== 'movie' ||
                    type === 'movies' && (!rule.targetScope || rule.targetScope === 'movie' || rule.targetScope === 'movie-season');
            }).map(library => library.id));
            const plainLibraries = new Map();
            if (!filter) for (const item of filters) {
                if (!item.predicate.enabled && (!plainLibraries.has(item.libraryId) || item.outputs.includes(rule.id)))
                    plainLibraries.set(item.libraryId, item);
            }
            const routeChoices = filter ? rules : filters.filter(item => item.predicate.enabled ||
                plainLibraries.get(item.libraryId) === item && (compatible.has(item.libraryId) || item.outputs.includes(rule.id)));
            if (!routeChoices.length) connections.append(node('p','No matching Jellyfin libraries. Check the target or add a library in Jellyfin.'));
            for (const item of routeChoices) {
                const native = names.get(item.libraryId);
                const savedFilter = !filter && item.predicate.enabled;
                const label = filter ? item.name : (native || 'Unavailable library') + (savedFilter ? ' · ' + item.name : '');
                const toggle = field(choices,label,'checkbox',filter ? filter.outputs.includes(item.id) : item.outputs.includes(rule.id));
                toggle.disabled = !filter && !native && !toggle.checked;
                toggle.dataset.routeChoice = item.id;
                toggle.onchange = () => edits.transaction(() => {
                    if (filter) {
                        filter.outputs = toggle.checked ? [...new Set([...filter.outputs,item.id])] : filter.outputs.filter(id=>id!==item.id);
                        if (!filters.some(source => source.outputs.includes(item.id))) item.enabled = false;
                        render();
                    } else routeSource(item,toggle.checked);
                    el('arRuleCards').querySelector(`[data-route-choice="${CSS.escape(item.id)}"]`)?.focus({ preventScroll: true });
                });
                if (savedFilter) choices.append(button('Edit saved filter: ' + item.name, () => edit('filter', item.id)));
            }
            if (!filter && !connected.length && routeChoices.length) connections.append(node('p','Select a library to enable this rule.'));
            card.insertBefore(connections,card.querySelector('.dq-rule-options'));
             const editor=window.RemovalCircuit.mount(card,rule,()=>sync(true),{
                 artworkPresets,collectionPresets,collections:nativeCollections,artworkFields,draftHistory:edits,
                 autoArrange:!layoutInitialized.has(metadata.id),filterMode:!!filter,targets:rules,route:filter,
                 validateImport: document => call('POST','/import-circuit',{document}),onRouteChange:()=>sync(true)
             });
             editors.push(editor);layoutInitialized.add(metadata.id);
             const workflow = card.querySelector('[data-request-workflow]');
             if (workflow) {
                 const settings = workflow.parentElement;
                 card.append(settings);
                 workflow.ruleView = rule.circuit;
                 let mounted = false;
                 const update = (restore = false) => {
                     const result = rule.circuit?.nodes.find(block => block.kind === 'delete');
                     settings.hidden = !!result && !result.inputs[0];
                     if (settings.hidden || mounted && (!restore || workflow.firstElementChild)) return;
                     mounted = true;
                     workspace.dispatchEvent(new CustomEvent('dq-edit-automatic-workflow', { detail: { id: rule.id, host: workflow } }));
                 };
                 update();
                 workflowUpdate = update;
             }
             const report = window.RemovalCanvas.previewDetails();
             function showReport(result) {
                 if (!result) { report.set(null); return; }
                 const { trace, conditions, evidence, presentationActions, yaml, ...summary } = result;
                 const state = value => value === true ? 'True' : value === false ? 'False' : 'Unavailable';
                 report.set(result, yaml, [
                     ['summary', 'Result', summary],
                     ['trace', 'Blocks and library filters', trace, values => Object.entries(values).map(([id, value]) => {
                         const block = rule.circuit.nodes.find(n => n.id === id);
                         const source = id.startsWith('filter:') && filters.find(f => 'filter:' + f.id === id);
                         return [id, block ? window.RemovalCanvas.nodeLabel(block) : source?.name || id, { id, value }, state(value)];
                     })],
                     ['conditions', 'Comparisons', conditions, values => values.map((value, index) => [index, value.field + ' · ' + value.operator, value, state(value.result)])],
                     ['evidence', 'Metadata evidence', evidence],
                     ['presentation', 'Artwork and collection actions', presentationActions]
                 ]);
             }
             const tests = node('section'); tests.className = 'dq-preview-panel';
             const badge = node('span', 'Read-only'); badge.className = 'dq-preview-badge';
             tests.append(node('h3', filter ? 'Test library filter' : 'Test rule'), badge);
             const testHelp = window.SuiteAdminUI?.help?.('Choose sample media to see which blocks match. The test only reads evidence. Run now is separate and can apply saved actions.', 'How rule testing works');
             if (testHelp) tests.append(testHelp);
             tests.append(testingFields);
             card.insertBefore(tests, card.querySelector('.ar-circuit'));
            const scopeChoices=[['','Entire test library'],...nativeCollections.map(c=>['collection:'+c.id,c.name])];
            const testState=testSessions.get(metadata.id)||{scope:'',search:'',itemId:'',libraryId:library.value};testSessions.set(metadata.id,testState);if(!filter&&libraryChoices.some(([id])=>id===testState.libraryId)){testLibraryId=testState.libraryId;library.value=testLibraryId;testSource=incoming.find(f=>f.libraryId===testLibraryId)||null;}
            const scope=field(testingFields,'Limit to collection (optional)','','',scopeChoices);if(scopeChoices.some(([id])=>id===testState.scope))scope.value=testState.scope;
            const search=field(testingFields,'Find media','search',testState.search), media=field(testingFields,'Media to test','','',[]),note=node('p','');note.className='dq-page-status';note.setAttribute('role','status');
            scope.onchange=()=>void findMedia();
            let searchEpoch=0;
            async function findMedia() {
                const current=++searchEpoch;
                live.clear();testButton.disabled=media.disabled=true;testState.scope=scope.value;testState.search=search.value;media.replaceChildren();
                if (!nativeLibraries.some(item=>item.id===testLibraryId)) { note.textContent='Choose an available library to test.'; return; }
                note.textContent='Finding media…';
                const collectionId=scope.value.startsWith('collection:')?scope.value.slice(11):null;
                try {
                    const targetScope = rule.targetScope || undefined;
                    const response=testSource?await call('POST','/media/testable',{filter:testSource,search:search.value,collectionId,targetScope}):await call('GET','/media?libraryId='+encodeURIComponent(testLibraryId)+'&search='+encodeURIComponent(search.value)+(collectionId?'&collectionId='+encodeURIComponent(collectionId):'')+(targetScope?'&targetScope='+encodeURIComponent(targetScope):''));
                    if(current!==searchEpoch||!media.isConnected)return;
                    const found=testSource?response.items:response;
                    for(const item of found){const option=node('option',item.title+(item.year?' ('+item.year+')':''));option.value=item.id;media.append(option);}
                    if(found.some(item=>item.id===testState.itemId))media.value=testState.itemId;
                    testState.itemId=media.value;media.disabled=!found.length;testButton.disabled=!found.length||(!filter&&!testSource);
                    note.textContent=!found.length?'No media found. Change the search or library.':testButton.disabled?'Select a library to test this rule.':'';
                    if (!testButton.disabled) schedule();
                } catch (error) {
                    if(current===searchEpoch&&media.isConnected&&error?.name!=='AbortError')note.textContent='Could not load test media. Choose another library or change the search.';
                }
            }
             let traceCleared = false;
             function schedule(force=false){testState.libraryId=testLibraryId;if(force)traceCleared=false;if(traceCleared||!media.isConnected||!media.value||testButton.disabled)return;try{window.RemovalCircuit.check(rule.circuit);}catch{live.clear();note.textContent='Connect the required block inputs to test.';return;}const payload={rule,itemId:media.value,libraryId:testSource?.libraryId||testLibraryId,filters:filter?undefined:testSource?[testSource]:incoming},semantic=r=>({match:r.match,enabled:r.enabled,conditions:r.conditions,circuit:r.circuit?window.RemovalCanvas.previewGraph(r.circuit):null});live.schedule(payload,force,JSON.stringify({rule:semantic(rule),item:media.value,library:payload.libraryId,filters:payload.filters?.map(f=>({libraryId:f.libraryId,predicate:semantic(f.predicate)}))}));}
             const testButton = button('Test draft circuit', () => schedule(true)); testButton.disabled = true; testButton.classList.add('button-submit');
             tests.append(testButton, note);
             const testLegend = window.RemovalCanvas.testLegend(tests, () => { traceCleared = true; live.clear(); note.textContent = 'Trace cleared.'; testButton.focus(); });
             tests.append(report.panel);
             previewContext = { rule, editor, showReport, note, media, schedule, legend: testLegend };
             media.onchange = () => { testState.itemId = media.value; traceCleared = false; schedule(); };
              if (!filter) {
                   const runSection = node('section'), runStatus = node('span'); runSection.className = 'dq-run-panel'; card.append(runSection);
                   runStatus.setAttribute('role','status'); runStatus.dataset.runStatus = '';
                   function showRunStatus(text) { runStatus.textContent = text; }
                   const runNow = button('Run now', async () => {
                       if (mutationBusy || revision === null) return;
                       if (draftState() !== savedDraft) { showRunStatus('Save draft changes before running a rule.'); return; }
                      mutationBusy = true; runNow.disabled = true;
                      try {
                          if (!await window.DeletionRequestsUI?.confirm('Run this saved rule across its connected libraries? Wired blocks can change artwork or collections and submit requests.')) return;
                          const result = await call('POST', '/' + encodeURIComponent(rule.id) + '/run', { revision, confirmSubmission: true });
                           showRunStatus(`Run finished: ${result.scanned} evaluated, ${result.matched} matched, ${result.submitted} submitted.`
                              + (result.awaitingReview ? ` ${result.awaitingReview} awaiting submission review.` : '')
                              + (result.presentationQueued ? ` ${result.presentationQueued} presentation updates queued.` : '')
                               + (result.presentationBlocked ? ` ${result.presentationBlocked} presentation updates unavailable.` : ''));
                       } catch (error) { if (active && error?.name !== 'AbortError') showRunStatus(window.DeletionRequestsUI?.failure?.(error) || 'Could not confirm the run. Check requests before retrying.'); }
                      finally { mutationBusy = false; if (active && runNow.isConnected) runNow.disabled = false; }
                  });
                   runNow.disabled = !rule.enabled || !enabledConfiguration || !savedNames.has(rule.id);
                   const results=node('div');
                   const reviewMatches=button('Review matches',()=>loadMatches(0));
                   reviewMatches.disabled=!rule.enabled || !savedNames.has(rule.id);
                   let pending=false;
                   async function loadMatches(skip) {
                       if (pending || mutationBusy || revision===null) return;
                       if (draftState()!==savedDraft) { showRunStatus('Save changes before checking another page.'); return; }
                       const expected=revision;
                       pending=true;reviewMatches.disabled=true;results.replaceChildren();
                       showRunStatus('Checking saved rule…');
                       try {
                           const data=await call('GET','/'+encodeURIComponent(rule.id)+'/matches?revision='+expected+'&skip='+skip);
                           if (!results.isConnected || expected!==revision || draftState()!==savedDraft) {showRunStatus('Rule changed. Review again.');return;}
                           showRunStatus(`${data.matched} matches · ${data.scanned} checked`);
                           if (data.matches.length) results.append(node('p','Exclusions apply to this rule after saving. Other rules, artwork and collection actions are unchanged.'));
                           for (const match of data.matches) {
                               const row=node('div');row.className='dq-actions';
                               const title=node('strong',match.title);
                               const status=node('span',match.status || (match.alreadySubmitted?'Previously submitted':rule.reviewBeforeSubmission?'Review before submission':'Awaiting submission'));
                               const earliest=match.earliest?new Date(match.earliest):null;
                               row.append(title,status);
                               for(const [label,date] of [['Workflow delay ends',match.nextDelay],['Approval deadline',match.approvalDeadline]])
                                   if(date)row.append(node('time',label+': '+new Date(date).toLocaleString()));
                               if(earliest && !isNaN(earliest) && ['Waiting','Ready'].includes(match.status))
                                   row.append(node('time','Earliest removal: '+earliest.toLocaleString()));
                               const exclude=field(row,'Exclude','switch',match.excluded);
                               exclude.onchange=()=>{
                                   const ids=new Set(rule.excludedItems||[]);
                                   if(exclude.checked)ids.add(match.itemId);else ids.delete(match.itemId);
                                   if(ids.size>1000){exclude.checked=false;showRunStatus('This rule already has 1,000 exclusions.');return;}
                                   rule.excludedItems=ids.size?[...ids]:undefined;
                                   sync();showRunStatus('Save the rule to apply exclusions.');
                               };
                               results.append(row);
                           }
                           if(skip)results.append(button('Previous matches',()=>loadMatches(skip-100)));
                           if(data.limited)results.append(button('Next matches',()=>loadMatches(skip+100)));
                       }catch(error){if(error?.name!=='AbortError')showRunStatus('Could not verify matches. Check the rule and connected libraries.');}
                       finally{pending=false;reviewMatches.disabled=false;}
                   }
                   runSection.append(reviewMatches,runNow, runStatus,results);
                   if (runNow.disabled) runStatus.textContent = 'Enable and save the rule and scheduled rules to run it.';
              }
            search.addEventListener('input',()=>{clearTimeout(searchTimer);searchTimer=setTimeout(()=>{if(search.isConnected)void findMedia();},250);});
            let searchTimer;editors.push({dispose(){clearTimeout(searchTimer);searchEpoch++;}});void findMedia();
             const manage = node('details'); manage.append(node('summary','Manage '+(filter?'library filter':'rule')));
             window.RemovalCanvas.jsonExchange(manage, {
                  title: filter ? 'Export this library filter' : 'Export this rule',
                  description: 'Includes matching rules and library filters. Export request workflow blocks from their rule editors.',
                 exports: [[filter ? 'Export library filter and connected rules' : 'Export rule', 'deletion-requests-rule.json', () =>
                     ruleDocument(filter ? rules.filter(r => filter.outputs.includes(r.id)) : [rule],
                         filter ? [filter] : connected.map(input => ({ ...input, outputs: [rule.id] })))]],
                 guide: [filter ? 'Saved filter guide' : 'Automatic rule guide', () => window.RemovalCanvas.ruleGuide(filter ? 'Saved filter' : 'Automatic rule')]
             });
             const removeLabel = filter ? 'Remove library filter' : 'Remove rule';
             const remove = button(removeLabel, async () => {
                 const current = epoch;
                 const message = filter
                     ? 'Remove this library filter and its connections when you save?'
                     : 'Remove this rule and its connections when you save?';
                 if (!await window.DeletionRequestsUI?.confirm(message, { confirmLabel: removeLabel, destructive: true })
                     || !active || current !== epoch || !remove.isConnected) return;
                 if (filter) filters = filters.filter(input => input.id !== filter.id);
                 else {
                     rules.splice(index, 1);
                     for (const input of filters) input.outputs = input.outputs.filter(id => id !== rule.id);
                 }
                 selected = null;
                 render();
             });
             remove.dataset.tone = 'danger';
             manage.append(remove);
            card.append(manage);
        }
        sync(true);
    }
    function showDraft() { const status = page.querySelector('[data-rule-draft]'); if (status) status.textContent = savedDraft && draftState() !== savedDraft ? 'Unsaved changes' : ''; }
    function sync(updateOverview = false) {
        workflowUpdate?.();
        if (updateOverview) paintOverview();
        const editor = el('arRules'), next = JSON.stringify(ruleDocument(rules, filters), null, 2);
        if (editor.value === generatedJson) {
            editor.value = generatedJson = next; editor.dispatchEvent(new Event('suite-code-update'));
        }
        edits.record(); showDraft(); previewContext?.schedule();
    }
    async function call(method, suffix = '', body) { const generation = epoch;if(!active||(ApiClient.accessToken?.()??null)!==session){hide();throw new DOMException('Session changed','AbortError');}if(method==='PUT'&&body?.configuration)body.configuration.view=view;
        const endpoint=suffix.startsWith('/submission-reviews')?'DeletionQueue/admin/rule-reviews'+suffix.slice('/submission-reviews'.length):'DeletionQueue/admin/rules'+suffix;
        const response = await ApiClient.ajax({ url: ApiClient.getUrl(endpoint), type: method, dataType: 'json', contentType: 'application/json', data: body ? JSON.stringify(body) : undefined }).catch(error=>{if(active&&generation===epoch)window.SuiteAdminUI?.reportError?.(page,error);throw error;}); if (!active || generation !== epoch || (ApiClient.accessToken?.()??null)!==session) {if(active&&(ApiClient.accessToken?.()??null)!==session)hide();throw new DOMException('View closed', 'AbortError');}
        const result=normalize(response);
        if(method==='GET'&&!suffix){
            view=result.configuration.view||{zoom:1,panX:0,panY:0};nativeLibraries=result.libraries||[];nativeCollections=result.collections||[];
            entryPoints=result.entryPoints||[];ruleWorkflows=result.ruleWorkflows||[];
            artworkPresets=result.artworkPresets||[];collectionPresets=result.collectionPresets||[];artworkFields=result.artworkFields||[];
            if(result.metadata)window.RemovalMetadataCatalog=result.metadata;
            if(result.metadataUsers)window.RemovalMetadataUsers=result.metadataUsers;
        }
        return result; }
    async function loadReviews(host,skip){
        if(!active||!host.isConnected||host.dataset.loading)return;host.dataset.loading='true';
        try{const rows=await call('GET','/submission-reviews?skip='+skip+'&take=20');if(!host.isConnected)return;
            host.querySelector('[data-reviews]')?.remove();const list=node('div');list.dataset.reviews='true';host.append(list);
            if(!rows.length)list.append(node('p','No pending submission reviews on this page.'));
            for(const review of rows){const row=node('section');row.append(node('h4',review.title),node('p',savedNames.get(review.ruleId)||review.ruleId));list.append(row);
                for(const [submit,label]of [[true,'Create request'],[false,'Decline submission']])row.append(button(label,async()=>{
                    if(!active||!row.isConnected||mutationBusy)return;
                    mutationBusy=true;for(const b of row.querySelectorAll('button'))b.disabled=true;
                     try{if(!await window.DeletionRequestsUI?.confirm(submit?'Create this removal request after fresh rule and target verification? This is not permission to remove media.':'Decline this submission? Future rule runs cannot reopen this declined target.'))return;await call('POST','/submission-reviews/'+encodeURIComponent(review.id),{commandId:newId(),revision:review.revision,snapshot:review.snapshot,submit});row.replaceChildren(node('p',submit?'Request created. Removal still requires the rule’s checks.':'Submission declined. The decision is retained.'));}
                    catch(e){fail(e);}finally{mutationBusy=false;if(active&&row.isConnected)for(const b of row.querySelectorAll('button'))b.disabled=false;}
                }));
            }
            if(skip)list.append(button('Previous reviews',()=>loadReviews(host,Math.max(0,skip-20))));if(rows.length===20)list.append(button('Next reviews',()=>loadReviews(host,skip+20)));
        }catch(e){fail(e);}finally{delete host.dataset.loading;}
    }
    const fail = error => { if (active && error?.name !== 'AbortError') el('arStatus').textContent = window.DeletionRequestsUI?.failure?.(error) || 'Could not confirm the result. Check the saved rules before retrying.'; };
    let retainedDraft, newerRules;
    function keepDraft(value) {
        retainedDraft = value;
        window.DeletionRequestsUI?.editorDraft?.('rules', session, value);
    }
    function useDraft(draft) {
        rules = draft.rules; filters = draft.filters ?? null;
        el('arEnabled').checked = draft.enabled;
        el('arHours').value = draft.intervalHours;
        if (selected && !(selected.kind === 'filter' ? filters : rules)?.some(item => item.id === selected.id)) selected = null;
    }
    function mergeSavedRules(saved) {
        if (revision === saved.revision) return true;
        const serverDraft = { enabled: saved.enabled, intervalHours: saved.intervalHours, rules: saved.rules, filters: saved.filters ?? null };
        const { result, conflicts } = window.DeletionRequestsUI.mergeDraft(JSON.parse(savedDraft), JSON.parse(draftState()),
            serverDraft, { rules: 'Rules', filters: 'Library filters', enabled: 'Enable scheduling', intervalHours: 'Check interval' });
        if (conflicts.length) {
            newerRules = saved;
            el('arStatus').textContent = `Saved changes also affect: ${conflicts.join(', ')}. Your draft is still open. Export it before reloading saved rules to reconcile the changes.`;
            return false;
        }
        useDraft(result);
        revision = saved.revision; newerRules = null;
        enabledConfiguration = saved.enabled;
        savedDraft = JSON.stringify(serverDraft); savedActive = activeRules(serverDraft);
        savedNames = new Map(saved.rules.map(rule => [rule.id, rule.name]));
        render(); edits.reset();
        return true;
    }
    function load() {
        if (!active || loadPromise) return loadPromise;
        const generation = epoch, form = el('arForm'), retry = el('arRetry');
        form.inert = true; form.setAttribute('aria-busy', 'true');
        if (revision === null) routingStatus.textContent = 'Loading rules…';
        if (retry) retry.hidden = true;
        loadPromise = (async () => {
            try {
                const result = await call('GET'), saved = result.configuration;
                edits.clear(); layoutInitialized.clear();
                legacyLibrary = saved.libraryId?.replaceAll('-', '') === '0'.repeat(32) ? '' : saved.libraryId;
                savedNames = new Map(saved.rules.map(rule => [rule.id, rule.name]));
                el('arStatus').textContent = result.legacyRuntimeLoaded ? 'Disable the standalone automation plugin and restart Jellyfin.'
                    : result.queueAvailable ? '' : 'Removal requests cannot be created right now. Check Diagnostics.';
                 const retained = retainedDraft ?? window.DeletionRequestsUI?.editorDraft?.('rules', session);
                 if (retained) {
                     keepDraft(null);
                    ({ revision, savedDraft, savedActive, enabledConfiguration, selected } = retained);
                    useDraft(JSON.parse(retained.draft)); render();
                    el('arStatus').textContent = 'Unsaved draft restored.';
                    mergeSavedRules(saved);
                } else {
                    revision = saved.revision; newerRules = null; enabledConfiguration = saved.enabled;
                    useDraft(saved); render();
                    savedDraft = draftState(); savedActive = activeRules(); showDraft();
                }
                edits.reset(); form.inert = false;
            } catch (error) {
                if (active && generation === epoch && retry) {
                    retry.hidden = false;
                    if (revision === null) routingStatus.textContent = 'Could not load rules. Try again in Automation settings.';
                }
                throw error;
            } finally {
                loadPromise = null;
                if (active && generation === epoch) form.setAttribute('aria-busy', 'false');
                else if (active) void load().catch(fail);
            }
        })();
        return loadPromise;
    }
    el('arRetry')?.addEventListener('click',()=>void load().catch(fail));
    el('arReload')?.addEventListener('click', async () => {
        if (mutationBusy || revision === null) return;
        if (savedDraft !== draftState() && !await window.DeletionRequestsUI?.confirm('Discard this draft and load the saved rules?',
            { confirmLabel: 'Discard changes', destructive: true })) return;
        if (active) void load().catch(fail);
    });
    for(const section of page.querySelectorAll('[data-arr-source]')){
        const source=section.dataset.arrSource,prefix=source==='sonarr'?'arSonarr':'arRadarr',url=el(prefix+'Url'),key=el(prefix+'Key'),status=section.querySelector('[data-arr-status]');let savedRevision=null,busy=false;
        const paint=result=>{savedRevision=result.revision;url.value=result.url;key.value='';key.placeholder=result.keyConfigured?'Saved key (leave blank to keep)':'';status.textContent=result.keyConfigured?'Configured':'Not configured';};
        const run=async action=>{if(busy||!active)return;busy=true;for(const b of section.querySelectorAll('button'))b.disabled=true;try{await action();}catch{if(active)status.textContent='Unavailable. Check the connection or use one enabled Enhanced instance.';}finally{busy=false;if(active)for(const b of section.querySelectorAll('button'))b.disabled=false;}};
        el('arConnections').addEventListener('toggle',()=>{if(el('arConnections').open)void run(async()=>paint(await call('GET','/metadata/'+source)));});
        section.querySelector('[data-arr-save]').onclick=()=>run(async()=>{if(savedRevision===null)throw Error();paint(await call('PUT','/metadata/'+source,{revision:savedRevision,url:url.value.trim(),apiKey:key.value||undefined}));});
        section.querySelector('[data-arr-test]').onclick=()=>run(async()=>{await call('POST','/metadata/'+source+'/test',{});status.textContent='Saved connection verified';});
        section.querySelector('[data-arr-import]').onclick=()=>run(async()=>{if(savedRevision===null)throw Error();paint(await call('POST','/metadata/'+source+'/import-enhanced',{revision:savedRevision}));status.textContent='Imported and verified';});
        page.addEventListener('viewhide',()=>{key.value='';url.value='';savedRevision=null;status.textContent='';});
    }
    const dialog = el('arNewCard'), addCard = el('arAddRule');
    const starterRuleName = 'Review older media';
    addCard.onclick = () => {

        el('arNewTitle').value = starterRuleName;
        el('arNewDescription').value = '';
        dialog.showModal();
        el('arNewTitle').select();
    };
    const onBackdrop = event => {
        if (event.target !== dialog) return false;
        const { left, top, right, bottom } = dialog.getBoundingClientRect();
        return event.clientX < left || event.clientX >= right || event.clientY < top || event.clientY >= bottom;
    };
    let pressedOutside = false;
    dialog.addEventListener('pointerdown', event => { pressedOutside = event.button === 0 && onBackdrop(event); });
    dialog.addEventListener('pointercancel', () => { pressedOutside = false; });
    dialog.addEventListener('click', event => {
        if (pressedOutside && onBackdrop(event)) dialog.close();
        pressedOutside = false;
    });
    dialog.addEventListener('close', () => {
        pressedOutside = false;
        if (active && addCard.isConnected && !dialog.open) addCard.focus({ preventScroll: true });
    });
    el('arNewCancel').onclick=()=>dialog.close();
    el('arNewCreate').onclick=()=>{
        const title=el('arNewTitle');if(!title.reportValidity())return;
        const type='rule';const card={id:newId(),name:title.value.trim(),description:el('arNewDescription').value};if(!card.name)return;
        rules.push({...card,targetScope:'season',enabled:false,reviewBeforeSubmission:true,match:'all',conditions:[{field:'added',operator:'older-days',value:90}],...cardPosition(rules.length,true)});
        selected={kind:type,id:card.id};dialog.close();title.value='';el('arNewDescription').value='';render();
    };
    function ruleDocument(rules, filters) {
        const exportRule = ({ handlerId, ...rule }) => rule;
        return {
            version: rules.some(rule => rule.targetScope) ? 2 : 1,
            format: 'deletion-requests-rules',
            rules: rules.map(exportRule),
            filters: filters?.map(input => ({ ...input, predicate: exportRule(input.predicate) })) ?? filters,
            view
        };
    }
    async function importRules(document, current, replace = false) {
        const baseRevision = revision;
        const value = JSON.parse(document), candidates = Array.isArray(value) ? value : value?.rules;
        if (!Array.isArray(candidates) || candidates.some(rule => !Array.isArray(rule?.conditions)))
            throw Object.assign(new Error(), { importMessage: 'Invalid native rule JSON. Nothing imported.' });
        const imported = await call('POST', '/import', { document });
        if (!current() || baseRevision !== revision) return;
        const ruleIds = new Map(imported.rules.map(rule => [rule.id, replace ? rule.id : newId()]));
        const incoming = imported.rules.map(rule => ({ ...rule, id:ruleIds.get(rule.id), enabled:false }));
        const inputs = (imported.filters || []).map(input => ({ ...input, id:replace ? input.id : newId(), outputs:input.outputs.map(id=>ruleIds.get(id)) }));
        if (imported.filters == null) {
            // Legacy documents can carry a library on each rule. Never guess
            // a library on another server for a rule without that reference.
            for (const rule of incoming.filter(rule => rule.libraryId)) {
                let input = inputs.find(input => input.libraryId === rule.libraryId);
                if (!input) { input = { id: newId(), name: 'Imported library filter', libraryId: rule.libraryId, predicate: defaultPredicate(), outputs: [] }; inputs.push(input); }
                input.outputs.push(rule.id);
            }
        }
        if (replace) {
            if (!await window.DeletionRequestsUI?.confirm('Replace the current draft with this import and turn off scheduled rules? Saved rules change only after Save.') || !current() || baseRevision !== revision) return 'Import cancelled.';
            el('arEnabled').checked = false;
            view = imported.view || {zoom:1,panX:0,panY:0};
        }
        rules = replace ? incoming : [...rules, ...incoming];
        filters = replace ? inputs : [...filters, ...inputs];
        selected = incoming.length ? {kind:'rule',id:incoming[0].id} : null;
        generatedJson = el('arRules').value;
        render();
        return 'Added disabled drafts. Check the library filters and set up a request workflow for each rule that creates requests.';
    }
    const resetExchange = window.RemovalCanvas.jsonExchange(page.querySelector('[data-rule-exchange]'), {
        title:'Import / export rules', label:'Rules and library filters (JSON)', inputId:'arRules',
        description:'Move matching rules and library filters. Request workflows are exchanged separately in each rule’s editor.',
        valid:()=>active && revision !== null && !mutationBusy && (ApiClient.accessToken?.() ?? null) === session,
        guide:['Automatic rules guide',()=>window.RemovalCanvas.ruleGuide('Automatic rules')],
        exports:[['Export all rules and libraries','deletion-requests-rules.json',()=>ruleDocument(rules,filters)]],
        imports:[['Add disabled drafts',importRules],['Replace draft', (document,current)=>importRules(document,current,true)]]
    });
    function showRuleProblem(kind, item, text, blockId) {
        if (selected?.kind !== kind || selected.id !== item.id) {
            selected = { kind, id: item.id }; render();
        }
        const block = blockId && page.querySelector(`.ar-block[data-id="${CSS.escape(blockId)}"]`);
        const target = block || page.querySelector('.ar-rule legend');
        if (block) block.dataset.invalidCue = 'true';
        target?.focus(); target?.scrollIntoView?.({ block: 'nearest' });
        el('arStatus').textContent = `${item.name || 'Untitled card'}: ${text}`;
        return false;
    }
    function checkDraft() {
        const invalidField = [...el('arRuleCards').querySelectorAll('input,select,textarea')].find(control => !control.closest('[data-workflow-settings]') && !control.validity.valid);
        if (invalidField) {
            const details = invalidField.closest('details');
            if (details) details.open = true;
            invalidField.reportValidity();
            el('arStatus').textContent = 'Check the highlighted field.';
            return false;
        }
        const cards = [...filters.map(item => ({ kind: 'filter', item, rule: item.predicate })),
            ...rules.map(item => ({ kind: 'rule', item, rule: item }))];
        for (const { kind, item, rule } of cards) {
            if (!item.name?.trim()) return showRuleProblem(kind, item, 'Enter a title.');
            if (kind === 'filter' && el('arEnabled').checked && !item.libraryId)
                return showRuleProblem(kind, item, 'Choose a Jellyfin library.');
            if (rule.circuit) {
                try { window.RemovalCircuit.check(rule.circuit); }
                catch (error) { return showRuleProblem(kind, item, error.message || 'Check the block inputs.', error.blockId); }
            }
            if (kind !== 'rule' || !rule.enabled) continue;
            const result = rule.circuit?.nodes.find(block => block.kind === 'delete');
            if (!result || result.inputs[0]) {
                if (!ruleWorkflows.some(workflow => workflow.ruleId === rule.id && workflow.enabled))
                    return showRuleProblem(kind, item, 'Save this rule’s request workflow first.');
            }
            for (const block of rule.circuit?.nodes || []) {
                if (block.kind === 'artwork') {
                    const preset = artworkPresets.find(item => item.id === block.presetId);
                    if (!preset || preset.inputs?.some(input => !block.artworkInputs?.some(port => port.name === input.name && port.type === input.type)))
                        return showRuleProblem(kind, item, 'Choose a saved artwork preset and check its inputs.', block.id);
                }
                if (['add-collection', 'remove-collection'].includes(block.kind) && !block.collectionId &&
                    !collectionPresets.some(preset => preset.id === block.presetId))
                    return showRuleProblem(kind, item, 'Choose a saved collection.', block.id);
            }
        }
        return true;
    }
    el('arForm').addEventListener('submit', async event => {
        event.preventDefault();
        if (revision === null || mutationBusy) return;
        const generation = epoch;
        mutationBusy = true;
        try {
            if (newerRules && !mergeSavedRules(newerRules)) return;
            const enabled = el('arEnabled').checked;
            if (!checkDraft()) return;
            if (enabled && (!enabledConfiguration || savedActive !== activeRules()) &&
                !await window.DeletionRequestsUI?.confirm('Apply changes to scheduled rules? Matching items can change artwork or collections and create removal requests.')) return;
            if (!active || generation !== epoch) return;
            await call('PUT', '', { confirmAutomation: enabled, configuration: { revision, enabled, intervalHours: Number(el('arHours').value), rules, filters } });
            await load();
        } catch (error) {
            try {
                if (await window.DeletionRequestsUI?.responseCode(error) !== 'RevisionChanged') { fail(error); return; }
                const { configuration } = await call('GET');
                if (mergeSavedRules(configuration)) el('arStatus').textContent = 'Loaded newer rules and kept your draft. Review it before saving again.';
            } catch (refreshError) { fail(refreshError); }
        }
        finally { mutationBusy = false; }
    });
    function hide(){
        if (!active) return;
        if ((ApiClient.accessToken?.() ?? null) !== session) keepDraft(null);
        else if (revision !== null) keepDraft(savedDraft === draftState() ? null :
            { draft: draftState(), revision, savedDraft, savedActive, enabledConfiguration, selected });
        newerRules = null;
        active=false;epoch++;live.clear();previewContext=null;testSessions.clear();edits.clear();layoutInitialized.clear();revision=null;dialog.close();el('arNewTitle').value='';el('arNewDescription').value='';editors.forEach(e=>e.dispose());editors=[];rules=[];filters=null;selected=null;savedNames.clear();savedDraft='';
        workspace.dispatchEvent(new CustomEvent('dq-rule-routing', { detail: null })); routingStatus.textContent = '';
        reviewHost.open = false; reviewHost.querySelector('[data-reviews]')?.remove();
        workflowUpdate=undefined;generatedJson='';resetExchange();el('arRuleCards').replaceChildren();
    }
    page.addEventListener('viewhide',hide);
    page.addEventListener('dq-rules-hide',hide);
    workspace.addEventListener('dq-section', event => {
        if (event.detail.section === 'rules') {
            workflowUpdate?.(true);
            previewContext?.schedule();
        } else live.clear();
    });
    function show() {
        if (active) return;
        const current = ApiClient.accessToken?.() ?? null;
        if (session !== current) retainedDraft = null;
        active = true; session = current; void load()?.catch(fail);
    }
    page.addEventListener('dq-rules-show', show);
    page.addEventListener('viewshow', show);
    const lifecycle = new AbortController();
    workspace.addEventListener('viewdestroy', () => lifecycle.abort(), { once: true });
    window.addEventListener('storage', () => { if ((ApiClient.accessToken?.() ?? null) !== session) { hide(); keepDraft(null); } }, { signal: lifecycle.signal });
    load().catch(fail);
    page.addEventListener('viewhide',()=>{window.RemovalMetadataUsers=[];window.RemovalMetadataCatalog=undefined;el('arConnections').open=false;});
    page.addEventListener('dq-rules-hide',()=>{window.RemovalMetadataUsers=[];window.RemovalMetadataCatalog=undefined;el('arConnections').open=false;});
})();
