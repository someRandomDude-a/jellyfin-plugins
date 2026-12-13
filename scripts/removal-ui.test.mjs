import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
const require = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url));
const { JSDOM } = require('jsdom');
const script = await readFile(new URL('../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/integrated.js', import.meta.url), 'utf8');
const timelineScript = await readFile(new URL('../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/timeline.js', import.meta.url), 'utf8');
const tick = () => new Promise(resolve => setTimeout(resolve, 45));
async function waitFor(check){const deadline=Date.now()+5000;while(!check()&&Date.now()<deadline)await tick();assert(check(),'Removal UI did not settle');}
async function fixture(failure = false, data = {}) {
    const dom = new JSDOM('<script id="dq-web-client" src="https://test.invalid/suite/DeletionQueue/assets/integrated.js"></script><div><button class="headerUserButton">User</button></div><div class="itemAction" data-id="11111111111111111111111111111111">Media</div>', { runScripts: 'outside-only', pretendToBeVisual: true, url: 'https://test.invalid/suite/web/index.html#/home' });
    const w = dom.window, d = w.document, calls = [];
    d.querySelector('.headerUserButton').getClientRects = () => [{}];
    w.ApiClient = { serverAddress: () => 'https://test.invalid/suite', accessToken: () => 'fixture', getCurrentUserId: () => '22222222222222222222222222222222' };
    w.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    w.HTMLDialogElement.prototype.close = function () { this.open = false; this.dispatchEvent(new w.Event('close')); };
    w.HTMLElement.prototype.scrollIntoView = function () { this.dataset.scrolled = 'true'; };
    w.fetch = async (url, options) => {
        const path = new URL(url).pathname; calls.push({ path, url: String(url), ...options });
        await data.beforeResponse?.(path);
        const preview = path.endsWith('/preview');
        if (path.endsWith('/removal-choices')) return { ok: true, status: 200, json: async () => data.choices };
        if (preview && data.preview) return data.preview(path);
        if(path.endsWith('/removal')&&data.removalStatus)return {ok:false,status:data.removalStatus,headers:{get:name=>name==='Retry-After'?'60':null},json:async()=>({code:'RateLimited'})};
        return { ok: !preview || !failure, status: preview && failure ? 409 : 200, headers: { get: () => null }, json: async () => preview ? failure ? { code: 'SeerrNotConfigured' } : { title: 'Fixture movie', kind: 'Movie', executionAvailable: true } : path.endsWith('/removal') ? data.removal || { canPropose: true, proposals: [] } : path.endsWith('/notices') ? [] : path.endsWith('/integration') ? data.integration || {} :path.endsWith('/approvals')?typeof data.approvals==='function'?data.approvals():data.approvals||[]: path.endsWith('/proposals') ? data.proposals || [] : data.detail || {} };
    };
    w.eval(timelineScript);w.eval(script);
    await waitFor(() => d.querySelector(data.integration?.deviceBell === false ? '.dq-local-shortcut' : '.dq-bell'));
    return { dom, w, d, calls };
}
test('right-click supports itemAction metadata and menu removal without a close event', async () => {
    const f = await fixture(); try {
        f.d.querySelector('.itemAction').dispatchEvent(new f.w.MouseEvent('contextmenu', { bubbles: true }));
        const menu = f.d.createElement('div'); menu.className = 'actionSheet'; menu.getClientRects = () => [{}]; menu.innerHTML = '<div class="actionSheetScroller"></div>'; f.d.body.append(menu); await tick();
        const action = menu.querySelector('.dq-context-action'); assert(action); assert.equal(action.querySelector('.actionSheetItemText').textContent, 'Request removal');
        assert.equal(action.querySelector('.material-icons').textContent, 'delete_outline');
        assert(menu.querySelector('section[aria-label="Deletion Requests"]')); assert.equal(menu.querySelector('.dq-timeline'), null);
        action.click(); menu.remove(); await tick();
        assert.equal(f.d.querySelector('dialog h2').textContent, 'Request removal');
        const preview = f.calls.find(c => c.path.endsWith('/preview')); assert.equal(preview.method, 'POST'); assert.equal(preview.body, '{}');
        assert(!f.calls.some(c => c.path.endsWith('/proposals')));
    } finally { f.dom.window.close(); }
});
test('administrator queue opens a focused approval view with revisioned Approve and Deny actions',async()=>{
    const id='11111111-1111-1111-1111-111111111111';const data={integration:{isAdministrator:true,deviceBell:false},approvals:[{id,title:'Needs approval',status:'Blocked',reason:'AdministratorApprovalRequired',revision:7,canApprove:true,canConsent:false,canUndo:false,administratorApprovalSnapshot:'current-admin-snapshot'}]};
    const f=await fixture(false,data);try{f.d.querySelector('.dq-local-shortcut').click();await tick();
        assert.equal(f.d.querySelector('[role=tab][aria-selected=true]').textContent,'Needs approval');assert(f.calls.some(c=>c.path.endsWith('/admin/approvals')));
        const approve=[...f.d.querySelectorAll('button')].find(b=>b.textContent==='Approve deletion');assert(approve);assert([...f.d.querySelectorAll('button')].some(b=>b.textContent==='Deny request'));assert(!f.d.querySelector('[data-answer]'));
        data.approvals=[];approve.click();await tick();const request=f.calls.find(c=>c.path.endsWith('/'+id+'/approval'));assert(request);const body=JSON.parse(request.body);assert.equal(body.revision,7);assert.equal(body.snapshot,'current-admin-snapshot');assert.equal(body.approved,true);assert.match(f.d.querySelector('.dq-queue-rows').textContent,/No requests need approval/);
    }finally{f.dom.window.close();}
});
test('queue shows a concise wait and last check with technical explanations retained in help',async()=>{
    const f=await fixture(false,{integration:{deviceBell:false},proposals:[{id:'pending',title:'Pending media',status:'Blocked',statusLabel:'Waiting for verified history',statusHelp:'Native history verification is incomplete.',lastCheckedAt:'2026-10-26T12:00:00Z',checkRefreshHelp:'Safety checks retry about every minute.',canConsent:false,canUndo:false}]});
    try{f.d.querySelector('.dq-local-shortcut').click();await tick();
         assert.equal(f.d.querySelector('.dq-status').textContent,'Waiting for verified history');
         assert.match(f.d.querySelector('.dq-queue-row').textContent,/Native history verification is incomplete/);
         assert.match(f.d.querySelector('.dq-queue-row').textContent,/Last checked:/);
        assert.match(f.d.querySelector('.dq-queue-row').textContent,/retry about every minute/);
    }finally{f.dom.window.close();}
});
test('empty administrator approvals default to Active while an explicit approvals tab stays selected',async()=>{
    const f=await fixture(false,{integration:{isAdministrator:true,deviceBell:false}});
    try{
        f.d.querySelector('.dq-local-shortcut').click();await tick();
        assert.equal(f.d.querySelector('[role=tab][aria-selected=true]').textContent,'Active');
        assert(f.calls.some(c=>c.url.includes('view=active')));
        f.d.querySelector('[data-view=approvals]').click();await tick();
        assert.equal(f.d.querySelector('[role=tab][aria-selected=true]').textContent,'Needs approval');
        assert.match(f.d.querySelector('.dq-queue-rows').textContent,/No requests need approval/);
    }finally{f.dom.window.close();}
});
test('queue immediately shows pending UI and keeps rows stable during explicit refresh',async()=>{
    let release;const data={integration:{deviceBell:false},beforeResponse:path=>path.endsWith('/proposals')?new Promise(resolve=>{release=resolve;}):undefined};
    const f=await fixture(false,data);
    try{
        f.d.querySelector('.dq-local-shortcut').click();await tick();
        const rows=f.d.querySelector('.dq-queue-rows');assert.equal(rows.getAttribute('aria-busy'),'true');assert.match(rows.textContent,/Loading removal requests/);
        release();await tick();assert.equal(rows.getAttribute('aria-busy'),'false');const previous=rows.firstChild;
        f.d.querySelector('button[aria-label="Refresh requests"]').click();await tick();
        assert.equal(rows.getAttribute('aria-busy'),'true');assert.equal(rows.firstChild,previous);
        release();await tick();assert.equal(rows.firstChild,previous);
    }finally{f.dom.window.close();}
});
test('media controls and context menu share one lookup and stay hidden until eligible',async()=>{
    let release;const f=await fixture(false,{removal:{canPropose:true,proposals:[{id:'queued',status:'Blocked',reason:'TargetVerificationRequired',canUndo:true,canConsent:false}]},beforeResponse:path=>path.endsWith('/removal')?new Promise(resolve=>{release=resolve;}):undefined});
    try{
        f.w.history.replaceState(null,'','#/details?id=11111111111111111111111111111111');
        const host=f.d.createElement('div');host.innerHTML='<div class="mainDetailButtons"></div>';f.d.body.append(host);await waitFor(()=>host.querySelector('.dq-media-action'));
        const control=host.querySelector('.dq-media-action');assert(control.disabled);assert.equal(control.getAttribute('aria-busy'),'true');assert(control.hidden);
        f.d.querySelector('.itemAction').dispatchEvent(new f.w.MouseEvent('contextmenu',{bubbles:true}));
        const menu=f.d.createElement('div');menu.className='actionSheet';menu.getClientRects=()=>[{}];menu.innerHTML='<div class="actionSheetScroller"></div>';f.d.body.append(menu);await tick();
        assert(menu.querySelector('.dq-context-section').hidden);assert.equal(menu.querySelector('.dq-context-action'),null);
        assert.equal(f.calls.filter(c=>c.path.endsWith('/removal')).length,1);
        release();await tick();assert.equal(control.getAttribute('aria-busy'),null);assert(!control.disabled);assert(!control.hidden);
        assert(!menu.querySelector('.dq-context-section').hidden);
        assert.equal(menu.querySelector('.actionSheetItemText').textContent,'Removal · Waiting for verification');assert.equal(menu.querySelector('.dq-timeline'),null);
    }finally{f.dom.window.close();}
});
test('rate-limited media lookups cache failure and cannot self-retry through DOM mutations',async()=>{
    const f=await fixture(false,{removalStatus:429});try{
        f.w.history.replaceState(null,'','#/details?id=11111111111111111111111111111111');
        const host=f.d.createElement('div');host.innerHTML='<div class="mainDetailButtons"></div>';f.d.body.append(host);
        await waitFor(()=>host.querySelector('.dq-media-action')?.textContent.includes('Too many requests'));
        const original=host.querySelector('.dq-media-action').firstChild;
        for(let i=0;i<8;i++){f.d.body.append(f.d.createElement('span'));await tick();}
        assert.equal(f.calls.filter(c=>c.path.endsWith('/removal')).length,1);
        assert.equal(host.querySelector('.dq-media-action').firstChild,original);
        f.w.dispatchEvent(new f.w.Event('suite-removal-changed'));await tick();
        assert.equal(f.calls.filter(c=>c.path.endsWith('/removal')).length,1,'Change events cannot bypass a server cooldown');
        assert(!f.calls.some(c=>c.method==='POST'));
    }finally{f.w.close();}
});
test('distinct media lookups are bounded while loading many request cards',async()=>{
    let active=0,maximum=0;
    const f=await fixture(false,{beforeResponse:async path=>{if(!path.endsWith('/removal'))return;active++;maximum=Math.max(maximum,active);await new Promise(resolve=>setTimeout(resolve,40));active--;}});
    try{
        const host=f.d.createElement('div');host.innerHTML=Array.from({length:12},(_,i)=>`<div class="je-request-card"><div class="je-request-info"><span data-media-id="${(i+10).toString(16).padStart(32,'0')}">Movie</span><div class="je-request-actions"></div></div></div>`).join('');f.d.body.append(host);
        await waitFor(()=>f.calls.filter(c=>c.path.endsWith('/removal')).length===12&&active===0);
        assert(maximum<=2,'Media lookups must reserve server capacity for consent and other operations');
        assert.equal(f.calls.filter(c=>c.path.endsWith('/removal')).length,12);
    }finally{f.w.close();}
});
test('queue has no periodic or pointer refresh and reopening does not duplicate change handlers',async()=>{
    const f=await fixture(false,{integration:{deviceBell:false,enhancedRequestsEnabled:true}});
    try{
        const timers=new Set(),set=f.w.setTimeout.bind(f.w),clear=f.w.clearTimeout.bind(f.w);
        f.w.setTimeout=(fn,ms,...args)=>{const id=set(fn,ms,...args);if(ms===15000)timers.add(id);return id;};
        f.w.clearTimeout=id=>{timers.delete(id);clear(id);};
        const owner=f.d.createElement('div');owner.id='je-downloads-container';
        const requestsSection='<section class="je-requests-section"><div class="je-requests-tabs"><button>All</button></div></section>';
        const requestsState = { isLoading: false };
        f.w.JellyfinEnhanced = { downloadsPage: { _state: requestsState } };
        const app = f.d.createElement('main'); app.setAttribute('aria-hidden', 'true');
        owner.innerHTML=requestsSection;app.append(owner);f.d.body.append(app);
        await waitFor(() => owner.querySelector('.dq-deletion-tab'));
        const section=owner.firstElementChild;
        const tab=section.querySelector('.dq-deletion-tab');tab.click();await tick();assert.equal(timers.size,0);
        const count=()=>f.calls.filter(c=>c.path.endsWith('/proposals')).length;
        const before=count();section.querySelector('.dq-queue-rows').dispatchEvent(new f.w.MouseEvent('pointerdown',{bubbles:true}));await tick();assert.equal(count(),before);
        tab.click();await tick();assert.equal(count(),before+1);
        f.w.dispatchEvent(new f.w.Event('suite-removal-changed'));await tick();assert.equal(count(),before+2);
        const queue=section.querySelector('.dq-enhanced-view');
        owner.innerHTML=requestsSection;await waitFor(()=>queue.isConnected);
        assert.equal(owner.querySelector('.dq-enhanced-view'),queue);
        assert.equal(count(),before+2,'Enhanced redraws preserve the selected queue without another read');
        assert.equal(queue.querySelector('button[aria-label="Refresh requests"]'), null);
        queue.querySelector('[data-view=history]').click();
        await waitFor(() => queue.querySelector('[data-view=history][aria-selected=true]'));
        requestsState.isLoading = true;
        owner.innerHTML = requestsSection;
        await waitFor(() => queue.isConnected);
        assert.equal(count(), before+3, 'The full refresh waits until Enhanced finishes loading');
        requestsState.isLoading = false;
        owner.innerHTML = requestsSection;
        await waitFor(() => count() === before+4);
        assert(f.calls.at(-1).url.includes('view=history'));
        requestsState.isLoading = true;
        owner.innerHTML = requestsSection;
        await Promise.resolve();
        requestsState.isLoading = false;
        owner.innerHTML = requestsSection;
        await waitFor(() => count() === before+5);
        owner.remove();f.w.dispatchEvent(new f.w.Event('suite-removal-changed'));await tick();assert.equal(count(),before+5);
    }finally{f.dom.window.close();}
});
test('request-only cards show a disabled pending action before ownership lookup finishes',async()=>{
    let release;const data={beforeResponse:path=>path.endsWith('/requests')?new Promise(resolve=>{release=resolve;}):undefined,detail:{requests:[{requestId:9}]}};
    const f=await fixture(false,data);try{
        const card=f.d.createElement('div');card.className='je-request-card';card.innerHTML='<div data-tmdb-id="1" data-media-type="movie"></div><div class="je-request-actions"></div>';f.d.body.append(card);
        await waitFor(()=>card.querySelector('.dq-request-action'));const action=card.querySelector('.dq-request-action');assert(action.disabled);assert.equal(action.getAttribute('aria-busy'),'true');assert.match(action.textContent,/Checking removal status/);
        release();await waitFor(()=>!action.disabled);assert.equal(action.getAttribute('aria-busy'),null);assert.match(action.textContent,/Request removal/);
        assert.equal(f.calls.filter(c=>c.path.endsWith('/requests')).length,1);
    }finally{f.dom.window.close();}
});
test('a delayed old tab response cannot replace the newly selected queue tab',async()=>{
    let release;const data={integration:{deviceBell:false},beforeResponse:path=>path.endsWith('/proposals')&&!release?new Promise(resolve=>{release=resolve;}):undefined};
    const f=await fixture(false,data);try{
        f.d.querySelector('.dq-local-shortcut').click();await tick();f.d.querySelector('[data-view=history]').click();release();await tick();
        assert.equal(f.d.querySelector('[role=tab][aria-selected=true]').textContent,'History');assert.equal(f.d.querySelector('.dq-queue-rows').getAttribute('aria-busy'),'false');
        assert.equal(f.calls.filter(c=>c.path.endsWith('/proposals')).length,2);assert(f.calls.at(-1).url.includes('view=history'));
    }finally{f.dom.window.close();}
});
test('menus omit ineligible items and known collections do not trigger a removal lookup', async () => {
    const f = await fixture(false, { removal: { canPropose: false, reason: 'NotYourRequest', proposals: [] } });
    try {
        const card = f.d.createElement('div'); card.className = 'je-request-card'; card.innerHTML = '<div class="je-request-actions"></div>'; f.d.body.append(card); await tick();
        assert.equal(card.querySelector('.dq-request-action'), null);
        f.d.querySelector('.itemAction').dispatchEvent(new f.w.MouseEvent('contextmenu', { bubbles: true }));
        const menu = f.d.createElement('div'); menu.className = 'actionSheet'; menu.getClientRects = () => [{}]; menu.innerHTML = '<div class="actionSheetScroller"></div>'; f.d.body.append(menu); await tick();
        assert.equal(menu.querySelector('.dq-context-section'), null);
        assert.equal(f.calls.filter(call => call.path.endsWith('/removal')).length, 1);
        menu.remove();

        const collection = f.d.querySelector('.itemAction');
        collection.dataset.id = '33333333333333333333333333333333';
        collection.dataset.type = 'BoxSet';
        collection.dispatchEvent(new f.w.MouseEvent('contextmenu', { bubbles: true }));
        f.d.body.append(menu); await tick();
        assert.equal(menu.querySelector('.dq-context-section'), null);
        assert.equal(f.calls.filter(call => call.path.endsWith('/removal')).length, 1);
    } finally { f.dom.window.close(); }
});
test('episode context opens scope choices and submits only the explicitly confirmed season', async () => {
    const series = '33333333333333333333333333333333', first = '44444444444444444444444444444444', second = '55555555555555555555555555555555';
    const preview = path => {
        const itemId = path.split('/').at(-2), seasonNumber = itemId === series ? null : itemId === first ? 1 : 2;
        return { ok: true, status: 200, json: async () => ({ title: seasonNumber === null ? 'Fixture' : `Fixture · Season ${seasonNumber}`, kind: 'Series', seasonNumber,
            selection: { itemId, is4K: false }, fingerprint: 'fingerprint-' + seasonNumber, snapshot: 'snapshot-' + seasonNumber }) };
    };
    let releaseFirst;
    const f = await fixture(false, { removal: { canPropose: false, chooseScope: true, targetItemId: series, proposals: [] },
        choices: { title: 'Fixture series', choices: [{ itemId: first, seasonNumber: 1, imageType: 'Primary' }, { itemId: second, seasonNumber: 2 }, { itemId: series }] },
        preview, beforeResponse: path => path.endsWith('/' + first + '/preview') ? new Promise(resolve => { releaseFirst = resolve; }) : undefined });
    try {
        f.d.querySelector('.itemAction').dispatchEvent(new f.w.MouseEvent('contextmenu',{bubbles:true}));
        const menu=f.d.createElement('div');menu.className='actionSheet';menu.getClientRects=()=>[{}];menu.innerHTML='<div class="actionSheetScroller"></div>';f.d.body.append(menu);await tick();
        const action=menu.querySelector('.dq-context-action');assert.equal(action.getAttribute('aria-label'), 'Choose removal scope');
        action.click();menu.remove();await tick();
        const control = text => [...f.d.querySelectorAll('dialog button')].find(b => b.textContent === text);
        const seasonControls = () => [...f.d.querySelectorAll('dialog input[type=radio]')];
        const whole = f.d.querySelector('dialog input[role=switch]');
        assert(whole);
        assert(control('Confirm').disabled);
        const artwork = f.d.querySelector('dialog img');
        assert.equal(artwork.getAttribute('src'), `https://test.invalid/suite/Items/${first}/Images/Primary?maxWidth=320&maxHeight=240`);
        seasonControls()[0].click();
        whole.click();
        assert(whole.checked);
        assert(seasonControls().every(input => !input.checked));
        whole.click();
        assert(control('Confirm').disabled);
        whole.click();
        seasonControls()[0].click();
        assert(!whole.checked);
        assert(!f.calls.some(c => c.path.endsWith('/preview')));
        whole.click();
        await waitFor(() => !control('Confirm').disabled);
        const message = f.d.querySelector('dialog [role=status]');
        assert.match(message.textContent, /Fixture \(whole series\)/);
        assert(f.calls.some(c => c.path.endsWith('/targets/items/' + series + '/preview')));
        seasonControls()[0].click();
        await waitFor(() => releaseFirst);
        seasonControls()[1].click();
        control('Confirm').click();
        await waitFor(() => !control('Confirm').disabled);
        releaseFirst(); await tick();
        assert.match(message.textContent, /Fixture · Season 2/);
        assert(!f.calls.some(c => c.method === 'DELETE' || c.path.endsWith('/proposals')));
        control('Confirm').click(); await tick();
        const [submission] = f.calls.filter(c => c.method === 'POST' && c.path.endsWith('/proposals'));
        const { commandId, ...body } = JSON.parse(submission.body);
        assert(commandId);
        assert.deepEqual(body, { selection: { itemId: second, is4K: false }, fingerprint: 'fingerprint-2', snapshot: 'snapshot-2' });
    }finally{f.dom.window.close();}
});
test('thumbnails stay untouched and queued context menus show concise status and revisioned consent/Undo actions', async () => {
    const f = await fixture(false, { removal: { canPropose: true, proposals: [{ id: 'request', status: 'Waiting', statusLabel: 'Scheduled', revision: 9,
        ownSnapshot: 'current-snapshot', ownAnswer: 1, canUndo: true,
        timeline: [{ key: 'delay', label: 'Safety delay', state: 'current', at: '2026-11-05T15:00:00Z' }] }] } });
    try {
        const card = f.d.createElement('div'); card.className = 'card'; card.dataset.id = '11111111111111111111111111111111'; card.dataset.type = 'Series'; card.innerHTML = '<div class="cardScalable"></div>'; f.d.body.append(card); await tick();
        assert.equal(card.querySelector('.dq-media-action'), null);
        card.dispatchEvent(new f.w.MouseEvent('contextmenu', { bubbles: true }));
        const menu = f.d.createElement('div'); menu.className = 'actionSheet'; menu.getClientRects = () => [{}]; menu.innerHTML = '<div class="actionSheetScroller"><button>Play</button></div>'; f.d.body.append(menu); await tick();
        const section = menu.querySelector('.dq-context-section'); assert(section); assert.equal(section.querySelector('.dq-timeline'), null);
        assert.equal(section.querySelector('.actionSheetItemText').textContent, 'Removal · Scheduled');
        const actions = [...section.querySelectorAll('button')];
        assert(!actions.some(b => b.textContent.includes('Request removal')));
        assert(actions.some(b => b.textContent.includes('Undo removal request')));
        const keep = section.querySelector('[data-answer=keep]'); assert.equal(keep.getAttribute('aria-pressed'), 'true');
        keep.click(); menu.remove(); await tick();
        const write = f.calls.find(c => c.path.endsWith('/consent')); assert(write);
        const body = JSON.parse(write.body); assert.equal(body.revision, 9); assert.equal(body.snapshot, 'current-snapshot'); assert.equal(body.answer, 1);
        assert(!f.calls.some(c => c.path.endsWith('/undo')));
    } finally { f.dom.window.close(); }
});
test('queue consent choices reflect the saved personal answer', async () => {
    const f = await fixture(false, { integration: { deviceBell: false }, proposals: [{ id: 'request', title: 'Movie', status: 'Blocked', reason: 'ActivityCoverageIncomplete', ownAnswer: 0, canUndo: true, revision: 2, ownSnapshot: 's', stage: 'Consent' }] });
    try {
        const shortcut = f.d.querySelector('.dq-local-shortcut'); assert(shortcut);
        shortcut.click(); await tick(); const modal = f.d.querySelector('dialog');
        assert.equal(modal.querySelector('[data-answer=allow]').getAttribute('aria-pressed'), 'true');
        assert.equal(modal.querySelector('[data-answer=keep]').getAttribute('aria-pressed'), 'false');
    } finally { f.dom.window.close(); }
});
test('branched request timeline shows inactive OR consent and a timed approval route directly to Cancelled',async()=>{
    const f=await fixture(false,{integration:{deviceBell:false},proposals:[{id:'forks',title:'Branched movie',status:'Expired',reason:'AdministratorApprovalExpired',closedCheckpoint:'approval',evaluatedAt:'2026-10-31T00:00:00Z',timeline:[
        {key:'requested',label:'Requested',state:'complete',at:'2026-10-01T00:00:00Z'},
        {key:'checks',label:'Inactive',state:'complete',paths:[{key:'activity',label:'All users inactive',state:'complete',durationDays:14},{key:'consent',label:'All active viewers consent',state:'skipped',durationDays:30}]},
        {key:'approval',label:'Administrator review',state:'cancelled',decision:'expired',paths:[{key:'approved',label:'Approved',state:'stopped'},{key:'approval-timeout',label:'Denied or timed out',state:'cancelled',durationDays:30,at:'2026-10-31T00:00:00Z'}]},
        {key:'delay',label:'Safety delay',state:'stopped',durationHours:48},{key:'removing',label:'Removal started',state:'stopped'},{key:'closed',label:'Expired',state:'complete',at:'2026-10-31T00:00:00Z'}
    ]}]});
    try{
        f.d.querySelector('.dq-local-shortcut').click();
        await waitFor(() => f.d.querySelector('.dq-flow-edge-label[data-to=activity]'));
        const graph=f.d.querySelector('.dq-flow-timeline');assert(graph);assert.match(graph.getAttribute('aria-description'),/inactive OR/);
        assert.match(graph.querySelector('.dq-flow-edge-label[data-to=activity]').textContent,/14 days lookback/);
        assert.match(graph.querySelector('.dq-flow-edge-label[data-to="approval-timeout"]').textContent,/30-day decision limit/);
        assert.match(graph.querySelector('.dq-flow-edge-label[data-from=delay][data-to=removing]').textContent,/2 days \(48 hours\)/);
        assert.equal(graph.querySelector('[data-checkpoint=cancelled]').dataset.state,'cancelled');assert.equal(graph.querySelector('[data-checkpoint=completed]').dataset.state,'stopped');
        assert(graph.querySelector('path[data-from="approval-timeout"][data-to=cancelled][data-state=cancelled]'));
        assert(!graph.querySelector('path[data-from="approval-timeout"][data-to=delay]'));
        assert.equal(graph.querySelector('[data-checkpoint=approved] time'),null,'Do not invent an approval timestamp');
    }finally{f.dom.window.close();}
});
test('a projected pending removal does not acquire an invented completion date', async () => {
    const f = await fixture(false, { integration: { deviceBell: false }, proposals: [{ id: 'request', title: 'Series', status: 'Ready', mediaKind: 'Series', evaluatedAt: '2026-10-03T00:00:00Z', activityWindowDays: 30, safetyDelayHours: 96, scheduledFor: '2026-10-05T00:00:00Z', timeline: [
        { key: 'requested', label: 'Requested', state: 'complete', at: '2026-10-01T00:00:00Z' },
        { key: 'checks', label: 'Checks & consent', state: 'complete', at: '2026-10-02T00:00:00Z' },
        { key: 'delay', label: 'Safety delay', state: 'current', at: '2026-10-05T00:00:00Z' },
        { key: 'removing', label: 'Removal started', state: 'pending' }
    ] }] });
    try {
        f.d.querySelector('.dq-local-shortcut').click(); await tick();
        assert.equal(f.d.querySelector('[data-checkpoint=removing] time'), null);
    } finally { f.dom.window.close(); }
});
test('History marks the real cancellation time relative to the abandoned deletion date', async () => {
    const f = await fixture(false, { integration: { deviceBell: false }, proposals: [{ id: 'cancelled', title: 'Cancelled movie', status: 'Cancelled', closedCheckpoint: 'delay', closureExplanation: 'This removal request was withdrawn using Undo.', timeline: [
        { key: 'requested', label: 'Requested', state: 'complete', at: '2026-10-01T00:00:00Z' },
        { key: 'delay', label: 'Safety delay', state: 'cancelled', at: '2026-10-05T00:00:00Z', dateLabel: 'Abandoned earliest date' },
        { key: 'closed', label: 'Cancelled', state: 'complete', at: '2026-10-02T00:00:00Z' }
    ] }] });
    try {
        f.d.querySelector('.dq-local-shortcut').click(); await tick();
        assert.equal(f.d.querySelector('.dq-closure'),null);assert.match(f.d.querySelector('.dq-help-text').textContent,/Undo/);
        assert.match(f.d.querySelector('[data-checkpoint=delay]').title,/Abandoned earliest date/);
        assert.equal(f.d.querySelector('[data-checkpoint=closed]').dataset.state,'cancelled');assert(!f.d.body.textContent.includes('In progress'));
    } finally { f.dom.window.close(); }
});
test('Enhanced refresh reloads removal dates while browsing and filter redraws reuse them', async () => {
    const id = '33333333-3333-3333-3333-333333333333';
    const data = { proposals: [{ id, title: 'Scheduled movie', status: 'Waiting', scheduledFor: '2026-11-05T00:00:00Z' }, { id: 'blocked', title: 'Not scheduled', status: 'Blocked' }] };
    const f = await fixture(false, data);
    try {
        const owner = f.d.createElement('div'); owner.id = 'je-calendar-container'; f.d.body.append(owner);
        let calendar;
        const state = { events: [{ id: 'native', title: 'Native event' }], activeFilters: new f.w.Set(), viewMode: 'week',
            rangeStart: new Date('2026-11-01'), rangeEnd: new Date('2026-11-08') };
        const renderPage = () => {
            calendar = f.d.createElement('div'); calendar.className = 'je-calendar-layout'; owner.replaceChildren(calendar);
            const legend = f.d.createElement('div'); legend.className = 'je-calendar-legend'; calendar.append(legend);
            for (const e of state.events.filter(e => !state.activeFilters.size || state.activeFilters.has(e.releaseType))) {
                const item = f.d.createElement('div'); item.dataset.eventId = e.id; item.textContent = e.title; calendar.append(item);
            }
        };
        f.w.JellyfinEnhanced = { internals: { calendarPage: { state } }, calendarPage: { renderPage, toggleFilter: key => { state.activeFilters.has(key) ? state.activeFilters.delete(key) : state.activeFilters.add(key); renderPage(); } } };
        renderPage(); await waitFor(()=>calendar.querySelectorAll('.dq-calendar-event').length===1);
        assert.equal(state.events.length, 2); assert(state.events.some(e => e.id === 'native'));
        assert.equal(calendar.querySelectorAll('.dq-calendar-event').length, 1); assert.equal(calendar.querySelector('.dq-calendar-removals'), null);
        const reads = () => f.calls.filter(call => call.url.includes('take=100')).length;
        assert.equal(reads(), 1);
        const now = f.w.Date.now(); f.w.Date.now = () => now + 60000;
        state.events = state.events.filter(e => e.id === 'native');
        state.rangeStart = new Date('2026-11-08');
        state.rangeEnd = new Date('2026-11-15');
        renderPage(); await waitFor(() => calendar.querySelector('.dq-calendar-event'));
        calendar.querySelector('.dq-calendar-filter').click(); await waitFor(()=>calendar.querySelector('.dq-calendar-event')&&!calendar.querySelector('[data-event-id=native]'));
        assert(state.activeFilters.has('DeletionDate')); assert.equal(calendar.querySelector('[data-event-id=native]'), null);
        assert.equal(reads(), 1, 'Other periods and filter changes reuse the same removal dates');
        assert(![...calendar.querySelectorAll('button')].some(button => button.textContent === 'Refresh removal dates'));
        data.proposals = [{ ...data.proposals[0], title: 'Updated scheduled movie' }];
        state.rangeStart = new Date(state.rangeStart);
        state.rangeEnd = new Date(state.rangeEnd);
        state.events = state.events.filter(e => e.id === 'native');
        renderPage();
        await waitFor(() => reads() === 2 && calendar.querySelector('.dq-calendar-event')?.textContent.includes('Updated scheduled movie'));
        f.w.dispatchEvent(new f.w.Event('suite-removal-changed'));
        await waitFor(() => reads() === 3 && calendar.querySelector('.dq-calendar-event'));
        calendar.querySelector('.dq-calendar-event').click(); await tick(); assert.equal(f.d.querySelector('dialog h2').textContent, 'Deletion Requests');
        f.w.ApiClient.accessToken = () => null;
        f.w.dispatchEvent(new f.w.Event('storage'));
        await waitFor(() => !calendar.querySelector('[data-event-id^="dq-removal:"]'));
        assert.deepEqual([...state.events.map(e => e.id)], ['native']);
    } finally { f.dom.window.close(); }
});
test('status help supports hover, focus, tap and Escape without exposing raw block reasons', async () => {
    const f = await fixture(false, { integration: { deviceBell: false }, proposals: [{ id: 'request', title: 'Movie', status: 'Blocked', reason: 'private upstream /user/path', revision: 1 }] });
    try {
        f.d.querySelector('.dq-local-shortcut').click(); await tick();
        const help = f.d.querySelector('.dq-help'), control = help.querySelector('button'), tip = help.querySelector('[role=tooltip]');
        assert(tip.hidden); help.dispatchEvent(new f.w.MouseEvent('mouseenter')); assert(!tip.hidden);
        assert.match(tip.textContent, /safety checks/); assert(!f.d.querySelector('dialog').textContent.includes('private upstream'));
        help.dispatchEvent(new f.w.MouseEvent('mouseleave')); assert(tip.hidden);
        control.focus(); assert(!tip.hidden);
        control.dispatchEvent(new f.w.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true })); assert(tip.hidden); assert(f.d.querySelector('dialog').open);
        control.click(); assert(!tip.hidden); assert.equal(control.getAttribute('aria-expanded'), 'true');
    } finally { f.dom.window.close(); }
});
test('queue modals close on a genuine backdrop click, not an inside-to-outside drag, and never submit', async () => {
    const f = await fixture(false, { integration: { deviceBell: false } });
    try {
        f.d.querySelector('.dq-local-shortcut').click(); await tick(); const dialog = f.d.querySelector('dialog');
        dialog.querySelector('h2').dispatchEvent(new f.w.MouseEvent('pointerdown', { bubbles: true }));
        dialog.dispatchEvent(new f.w.MouseEvent('click', { clientX: 20, clientY: 20, bubbles: true })); assert(dialog.isConnected);
        dialog.dispatchEvent(new f.w.MouseEvent('pointerdown', { clientX: 20, clientY: 20, bubbles: true }));
        dialog.dispatchEvent(new f.w.MouseEvent('click', { clientX: 20, clientY: 20, bubbles: true })); assert(!dialog.isConnected);
        assert(!f.calls.some(call => call.method !== 'GET'));
    } finally { f.dom.window.close(); }
});
test('review links open the queue without navigating and pin, highlight and scroll an older History request', async () => {
    const id = '33333333-3333-3333-3333-333333333333';
    const f = await fixture(false, { detail: { id, title: 'Selected old request', status: 'Expired', reason: 'RequestExpired', timeline: [
        { key: 'requested', label: 'Requested', state: 'complete', at: '2026-10-01T12:00:00Z' },
        { key: 'closed', label: 'Expired', state: 'current', at: '2026-10-31T12:00:00Z' }
    ] }, proposals: [{ id: '44444444-4444-4444-4444-444444444444', title: 'Other request', status: 'Cancelled' }] });
    try {
        const link = f.d.createElement('a'); link.href = '#/home?deletionQueueProposal=' + id; link.textContent = 'Review request'; f.d.body.append(link);
        const location = f.w.location.href; link.click(); await tick(); await tick();
        assert.equal(f.w.location.href, location); assert.equal(f.d.querySelector('dialog h2').textContent, 'Deletion Requests');
        const selected = f.d.querySelector('.dq-highlight'); assert(selected); assert.equal(selected.dataset.requestId, id); assert.equal(selected.dataset.scrolled, 'true'); assert.equal(f.d.activeElement, selected);
        assert.equal(f.d.querySelectorAll('[data-request-id="' + id + '"]').length, 1); assert(f.calls.some(call => call.url.includes('view=history')));
        assert.equal(selected.querySelectorAll('.dq-timeline time').length, 2); assert.equal(selected.querySelector('[aria-current=step]').dataset.checkpoint, 'closed');
    } finally { f.dom.window.close(); }
});
test('scheduled rows show a qualified removal date and milestone dates below their actions', async () => {
    const scheduledFor = '2026-11-05T15:00:00Z';
    const f = await fixture(false, { integration: { deviceBell: false }, proposals: [{ id: 'request', title: 'Movie', status: 'Waiting', statusLabel: 'Scheduled', scheduledFor, evaluatedAt: '2026-11-03T15:00:00Z', timeline: [
        { key: 'requested', label: 'Requested', state: 'complete', at: '2026-11-01T15:00:00Z' },
        { key: 'delay', label: 'Safety delay', state: 'current', at: scheduledFor },
        { key: 'confirmed', label: 'Removal confirmed', state: 'pending' }
    ] }] });
    try {
        f.d.querySelector('.dq-local-shortcut').click(); await tick(); const row = f.d.querySelector('.dq-queue-row');
        assert.match(row.querySelector('.dq-schedule').textContent, /Earliest removal in .* days/);
        assert.equal(row.lastElementChild.className, 'dq-timeline'); assert.equal(row.querySelector('[data-checkpoint=delay] time').dateTime, '2026-11-05T15:00:00.000Z');
        assert.equal(row.querySelector('[data-checkpoint=confirmed]'), null);
        const reads = f.calls.filter(call => call.path.endsWith('/proposals')).length;
        const now = f.w.Date.now(); f.w.Date.now = () => now + 6000;
        row.querySelector('.dq-timeline time').dispatchEvent(new f.w.MouseEvent('pointerdown', { bubbles: true })); await tick();
        assert(row.isConnected); assert.equal(f.calls.filter(call => call.path.endsWith('/proposals')).length, reads, 'Scrolling the timeline must not replace the active row');
    } finally { f.dom.window.close(); }
});
test('Enhanced Requests mounts a full deletion tab with history and does not add a Calendar queue list', async () => {
    const f = await fixture(false, { integration: { enhancedRequestsEnabled: true }, proposals: [{ id: 'old', title: 'Past request', status: 'Expired', reason: 'RequestExpired', canUndo: false, stage: 'History' }] });
    try {
        const page = f.d.createElement('div'); page.innerHTML = '<section class="je-requests-section"><h2>Requests</h2><div class="je-requests-tabs"><button>All</button></div><div class="je-requests-grid">Seerr requests</div></section><div class="je-calendar-layout"><aside class="je-calendar-sidebar-content"></aside></div>'; f.d.body.append(page); await tick();
        const tab = page.querySelector('.dq-deletion-tab'); assert(tab); tab.click(); await tick();
        assert(page.querySelector('.dq-deletion-selected')); const history = [...page.querySelectorAll('.dq-enhanced-view [role=tab]')].find(tab => tab.textContent === 'History'); history.click(); await tick();
        assert(f.calls.some(call => call.url.includes('view=history'))); assert(page.querySelector('.dq-enhanced-view').textContent.includes('Past request'));
        assert.equal(page.querySelector('.dq-calendar-removals'), null);
    } finally { f.dom.window.close(); }
});
test('Enhanced Requests uses the same focused administrator approval view as the queue menu',async()=>{
    const id='11111111-1111-1111-1111-111111111111';const f=await fixture(false,{integration:{isAdministrator:true,deviceBell:false,enhancedRequestsEnabled:true},approvals:[{id,title:'Requests approval',status:'Blocked',revision:3,canApprove:true,canConsent:false,canUndo:false,administratorApprovalSnapshot:'fresh'}]});
    try{const section=f.d.createElement('section');section.className='je-requests-section';section.innerHTML='<h2>Requests</h2><div class="je-requests-tabs"><button>All</button></div>';f.d.body.append(section);await tick();section.querySelector('.dq-deletion-tab').click();await tick();
        assert.equal(section.querySelector('.dq-enhanced-view [role=tab][aria-selected=true]').textContent,'Needs approval');const deny=[...section.querySelectorAll('button')].find(b=>b.textContent==='Deny request');assert(deny);deny.click();await tick();const sent=f.calls.find(c=>c.path.endsWith('/'+id+'/deny'));assert.equal(JSON.parse(sent.body).snapshot,'fresh');
    }finally{f.dom.window.close();}
});
test('Enhanced Requests can show the queue without Seerr, and disabled Requests keeps the native queue', async () => {
    for (const enabled of [true, false]) {
        const f = await fixture(false, { integration: { deviceBell: false, enhancedRequestsEnabled: enabled } });
        try {
            const owner = f.d.createElement('div');
            owner.id = 'je-downloads-container';
            f.d.body.append(owner);
            if (enabled) {
                await waitFor(() => owner.querySelector('.dq-deletion-tab'));
                owner.querySelector('.dq-deletion-tab').click();
                await waitFor(() => owner.querySelector('[role=tabpanel][aria-busy=false]'));
                assert.equal(f.calls.filter(c => c.path.endsWith('/proposals')).length, 1);
            } else {
                await tick();
                assert.equal(owner.querySelector('.dq-deletion-tab'), null);
                f.d.querySelector('.dq-local-shortcut').click();
                await waitFor(() => f.d.querySelector('dialog [role=tabpanel][aria-busy=false]'));
                assert.equal(f.d.querySelector('[aria-label="Open Deletion Requests in Requests"]'), null);
            }
        } finally { f.w.close(); }
    }
});
test('the full queue shortcut is exposed only by the enabled Enhanced integration', async () => {
    for (const mode of ['eager', 'lazy', 'unavailable']) {
        const f = await fixture(false, { integration: { deviceBell: false, enhancedRequestsEnabled: true } });
        try {
            let opened = 0, loads = 0;
            const downloadsPage = { showPage: () => {
                opened++;
                const page = f.d.createElement('section'); page.className = 'je-requests-section';
                page.innerHTML = '<h2>Requests</h2><div class="je-requests-tabs"><button>All</button></div>';
                f.d.body.append(page);
            } };
            const enhanced = { pluginConfig: { DownloadsPageEnabled: true } };
            if (mode === 'eager') enhanced.downloadsPage = downloadsPage;
            else enhanced.loader = { openPage: async (group, pageShow) => {
                assert.equal(group, 'requests-page'); loads++;
                await tick();
                if (mode === 'unavailable') throw Error('Optional page unavailable');
                enhanced.downloadsPage = downloadsPage;
                pageShow()();
            } };
            f.w.JellyfinEnhanced = enhanced;
            f.d.querySelector('.dq-local-shortcut').click(); await tick();
            const popout = f.d.querySelector('[aria-label="Open Deletion Requests in Requests"]');
            popout.click();
            if (mode === 'unavailable') {
                await waitFor(() => f.d.querySelector('dialog [role=tabpanel][aria-busy=false]'));
                assert.equal(opened, 0);
            } else {
                await waitFor(() => f.d.querySelector('.dq-deletion-selected'));
                assert.equal(opened, 1); assert(!f.d.querySelector('dialog'));
            }
            assert.equal(loads, mode === 'eager' ? 0 : 1);
        } finally { f.dom.window.close(); }
    }
});
test('queued detail actions encode stage and open the existing request instead of proposing again', async () => {
    const p = { id: '33333333-3333-3333-3333-333333333333', title: 'Queued series', status: 'Waiting', statusLabel: 'Scheduled', revision: 2, timeline: [{ key: 'delay', label: 'Safety delay', state: 'current', at: '2026-11-05T00:00:00Z' }] };
    const f = await fixture(false, { removal: { canPropose: true, proposals: [p] }, detail: p, proposals: [p] });
    try {
        f.w.history.replaceState(null, '', '#/details?id=11111111111111111111111111111111');
        const host = f.d.createElement('div'); host.innerHTML = '<div class="mainDetailButtons"></div>'; f.d.body.append(host); await waitFor(()=>host.querySelector('.dq-media-action')?.dataset.removalStatus==='Waiting');
        const action = host.querySelector('.dq-media-action'); assert.equal(action.dataset.removalStatus, 'Waiting'); assert.equal(action.querySelector('.material-icons').textContent, 'hourglass_top');
        assert.equal(action.getAttribute('aria-label'), 'Removal · Scheduled'); assert.equal(host.querySelector('.dq-item-progress'),null);
        action.click(); await tick(); await tick(); assert(f.d.querySelector('.dq-highlight'));
        assert(!f.calls.some(c => c.path.endsWith('/preview')));
    } finally { f.dom.window.close(); }
});
test('popout focuses the selected request in an already-mounted Requests deletion view', async () => {
    const id = '33333333-3333-3333-3333-333333333333', p = { id, title: 'Selected request', status: 'Waiting', timeline: [] };
    const f = await fixture(false, { integration: { deviceBell: false, enhancedRequestsEnabled: true }, detail: p, proposals: [p] });
    try {
        const section = f.d.createElement('section'); section.className = 'je-requests-section'; section.innerHTML = '<h2>Requests</h2><div class="je-requests-tabs"><button>All</button></div>'; f.d.body.append(section); await tick();
        f.w.JellyfinEnhanced = { downloadsPage: { showPage: () => {} } };
        const link = f.d.createElement('a'); link.href = '#/home?deletionQueueProposal=' + id; f.d.body.append(link); link.click(); await tick(); await tick();
        f.d.querySelector('[aria-label="Open Deletion Requests in Requests"]').click(); await tick(); await tick();
        assert(!f.d.querySelector('dialog')); assert.equal(section.querySelector('.dq-highlight').dataset.requestId, id); assert.equal(section.querySelector('.dq-highlight').dataset.scrolled, 'true');
    } finally { f.dom.window.close(); }
});
test('preview errors replace loading text, retain accessible dismissal and never auto-retry', async () => {
    const f = await fixture(true); try {
        f.d.querySelector('.itemAction').dispatchEvent(new f.w.MouseEvent('contextmenu', { bubbles: true }));
        const menu = f.d.createElement('div'); menu.className = 'actionSheet'; menu.getClientRects = () => [{}]; menu.innerHTML = '<div class="actionSheetScroller"></div>'; f.d.body.append(menu); await tick();
        menu.querySelector('.dq-context-action').click(); menu.remove(); await tick();
        const dialog = f.d.querySelector('dialog'); assert.match(dialog.textContent, /service is currently unavailable/); assert.doesNotMatch(dialog.textContent,/configure Seerr|server association|IntegrityUnavailable/); assert(!dialog.textContent.includes('Checking media'));
        assert.match(dialog.querySelector('.dq-close').textContent, /Close/); assert.match(dialog.textContent, /Try again/);
        dialog.dispatchEvent(new f.w.MouseEvent('pointerdown', { clientX: 10, clientY: 10, bubbles: true }));
        dialog.dispatchEvent(new f.w.MouseEvent('click', { clientX: 10, clientY: 10, bubbles: true }));
        assert(!dialog.isConnected);
        assert.equal(f.calls.filter(c => c.path.endsWith('/preview')).length, 1); assert(!f.calls.some(c => c.path.endsWith('/proposals')));
    } finally { f.dom.window.close(); }
});
test('a reused hidden native dialog gets the menu item and dismisses before opening the preview', async () => {
    const f = await fixture(); try {
        const menu = f.d.createElement('dialog'); menu.className = 'actionSheet'; menu.innerHTML = '<div class="actionSheetScroller"></div>';
        // Native/custom CSS can give even a closed dialog a layout box.
        menu.getClientRects = () => [{}]; f.d.body.append(menu); await tick();
        f.d.querySelector('.itemAction').dispatchEvent(new f.w.MouseEvent('contextmenu', { bubbles: true })); menu.showModal(); await tick();
        assert(menu.querySelector('.dq-context-action')); menu.querySelector('.dq-context-action').click(); await tick();
        assert(!menu.open); assert.equal(f.d.querySelector('dialog.dq-panel h2').textContent, 'Request removal');
    } finally { f.dom.window.close(); }
});
