import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
const { JSDOM } = createRequire(new URL('../plugins/private-syncplay/package.json', import.meta.url))('jsdom');
const notificationFixtureId = (epoch, index) => 'fixture-' + epoch + '-' + index;
test('bell survives toolbar replacement without refetching and clears on a session change outside the toolbar', async t => {
    const dom = new JSDOM('<header><button class="headerUserButton"></button></header><main></main>',
        { runScripts: 'outside-only', pretendToBeVisual: true, url: 'https://fixture.test/web/' });
    t.after(() => dom.window.close());
    const w = dom.window, d = w.document, reads = [];
    const frame = async () => {
        await new Promise(resolve => w.requestAnimationFrame(() => w.requestAnimationFrame(resolve)));
        await new Promise(setImmediate);
    };
    let user = 'first';
    w.WebSocket = undefined;
    w.ApiClient = { accessToken: () => user, getCurrentUserId: () => user, getUrl: path => new URL(path, w.location).href };
    w.fetch = async url => {
        const inbox = url.includes('notifications?');
        if (inbox) reads.push(user);
        const data = inbox ? { notifications: [], hasMore: false } : { count: user === 'first' ? 3 : 0 };
        return { ok: true, status: 200, headers: { get: () => null }, json: async () => ({ ok: true, data }) };
    };
    d.querySelector('button').getClientRects = () => [{}];
    w.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js', import.meta.url), 'utf8'));
    await frame();
    const original = d.querySelector('[data-notifications-bell]');
    assert.match(original.ariaLabel, /3 unread/);
    const next = d.createElement('header');
    next.innerHTML = '<button aria-controls="app-user-menu"></button>';
    next.firstChild.getClientRects = () => [{}];
    d.body.prepend(next);
    await frame();
    assert.equal(original.parentNode, next);
    assert.deepEqual(reads, ['first']);
    user = 'second';
    d.querySelector('main').textContent = 'New session';
    await frame();
    assert.equal(original.isConnected, false);
    assert.match(next.querySelector('[data-notifications-bell]').ariaLabel, /0 unread/);
    assert.deepEqual(reads, ['first', 'second']);
});
test('opening the real bell retains old selected rows until its new inbox response arrives',async()=>{
    const dom=new JSDOM('<div data-notifications-bootstrap data-notifications-api="Notifications/api/v1/"></div><header><button class="headerUserButton">User</button></header>',{runScripts:'outside-only',pretendToBeVisual:true,url:'https://fixture.test/web/'}),w=dom.window;
    const settle=async()=>{for(let i=0;i<8;i++)await new Promise(setImmediate);};
    let epoch=1,hold=false,release;
    try{
        w.document.querySelector('.headerUserButton').getClientRects=()=>[{}];w.MutationObserver=class{observe(){}};w.WebSocket=undefined;
        w.ApiClient={accessToken:()=> 'fixture',getCurrentUserId:()=> 'owner',getUrl:path=>new URL(path,'https://fixture.test/').href};
        w.fetch=async url=>{
            const snapshot=epoch;
            const data=url.includes('notifications?')?{hasMore:false,notifications:[{id:notificationFixtureId(snapshot,0),read:false,event:{title:'Compact notification 0',body:'Fixture',occurredAt:new Date().toISOString(),commands:['allow','keep'].map(id=>({id,label:id,revision:1,snapshot:'fixture',enabled:true,selected:id===(snapshot===1?'keep':'allow')}))}}]}:{count:1};
            if(url.includes('notifications?')&&hold)await new Promise(resolve=>{release=resolve;});
            return{ok:true,status:200,headers:{get:()=>null},json:async()=>({ok:true,data})};
        };
        w.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js',import.meta.url),'utf8'));await settle();
        const bell=w.document.querySelector('[data-notifications-bell]');bell.click();await settle();bell.click();
        epoch=2;hold=true;bell.click();await settle();
        assert.equal(w.document.querySelector('#account-hub-inbox .notificationCommand[data-action=keep]').getAttribute('aria-pressed'),'true','A generic title/first-command wait sees the previous case');
        assert.equal(w.document.querySelector('[data-notification-id="fixture-2-0"]'),null);
        assert(release);hold=false;release();await settle();
        assert.equal(w.document.querySelector('[data-notification-id="fixture-2-0"] [data-action=allow]').getAttribute('aria-pressed'),'true');
        assert.equal(w.document.querySelector('[data-notification-id="fixture-1-0"]'),null);
    }finally{dom.window.close();}
});
test('History ignores a superseded search and continues from the current query after an empty page', async t => {
    const dom = new JSDOM('<header><button class="headerUserButton">User</button></header>',
        { runScripts: 'outside-only', pretendToBeVisual: true, url: 'https://fixture.test/web/' });
    const w = dom.window;
    t.after(() => w.close());
    const settle = async () => { for (let i = 0; i < 10; i++) await new Promise(resolve => setTimeout(resolve, 0)); };
    w.document.querySelector('.headerUserButton').getClientRects = () => [{}];
    w.MutationObserver = class { observe() {} };
    w.WebSocket = undefined;
    w.ApiClient = { accessToken: () => 'fixture', getCurrentUserId: () => 'owner', getUrl: path => new URL(path, w.location).href };
    const searches = [], writes = [];
    let release;
    const row = id => ({ id, read: true, dismissed: true, event: { title: id, body: 'Fixture', occurredAt: '2026-01-15T16:00:00Z' } });
    w.fetch = async (url, options) => {
        if (options.method !== 'GET') writes.push(url);
        const params = new URL(url).searchParams;
        const term = params.get('search'), skip = Number(params.get('skip'));
        if (term !== null) searches.push([term, skip, params.get('history')]);
        if (term === 'earlier') await new Promise(resolve => { release = resolve; });
        const data = {
            count: 0, hasMore: term === 'current & library' && skip === 0,
            notifications: term === 'earlier' ? [row('stale')] : skip === 100 ? [row('older-match')] : []
        };
        return { ok: true, status: 200, headers: { get: () => null }, json: async () => ({ ok: true, data }) };
    };
    w.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js', import.meta.url), 'utf8'));
    await settle();
    w.document.querySelector('[data-notifications-bell]').click();
    w.document.querySelector('[data-notification-view=history]').click();
    await settle();
    const search = value => {
        const input = w.document.querySelector('#notifications-history-search');
        input.value = value;
        input.dispatchEvent(new w.Event('input'));
        input.form.dispatchEvent(new w.Event('submit', { cancelable: true }));
    };
    search('earlier');
    assert(release);
    search('current & library');
    release();
    await settle();
    assert.equal(w.document.querySelector('[data-notification-id=stale]'), null);
    w.document.querySelector('.notificationMore').click();
    await settle();
    assert(w.document.querySelector('[data-notification-id=older-match]'));
    assert.deepEqual(searches, [['earlier', 0, 'true'], ['current & library', 0, 'true'], ['current & library', 100, 'true']]);
    assert.deepEqual(writes, []);
});
test('the closed inbox does not re-fetch pages from the previous open view', async t => {
    const dom = new JSDOM('<header><button class="headerUserButton">User</button></header>',
        { runScripts: 'outside-only', pretendToBeVisual: true, url: 'https://fixture.test/web/' });
    const w = dom.window;
    t.after(() => w.close());
    const settle = async () => { for (let i = 0; i < 8; i++) await new Promise(setImmediate); };
    w.document.querySelector('.headerUserButton').getClientRects = () => [{}];
    w.MutationObserver = class { observe() {} };
    w.WebSocket = undefined;
    w.ApiClient = { accessToken: () => 'fixture', getCurrentUserId: () => 'owner', getUrl: path => new URL(path, w.location).href };
    const pageReads = [];
    w.fetch = async url => {
        const params = new URL(url).searchParams;
        if (params.has('skip')) pageReads.push(Number(params.get('skip')));
        const data = { count: 0, hasMore: params.get('skip') === '0', notifications: [] };
        return { ok: true, status: 200, headers: { get: () => null }, json: async () => ({ ok: true, data }) };
    };
    w.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js', import.meta.url), 'utf8'));
    await settle();
    const bell = w.document.querySelector('[data-notifications-bell]');
    bell.click();
    await settle();
    w.document.querySelector('.notificationMore').click();
    await settle();
    assert(pageReads.includes(100));
    bell.click();
    await settle();
    pageReads.length = 0;
    w.dispatchEvent(new w.Event('suite-removal-changed'));
    await settle();
    assert.deepEqual(pageReads, [0]);
});
test('important arrivals do not displace a toast and all notices remain in the inbox', async t => {
    const dom = new JSDOM('<header><button class="headerUserButton">User</button></header>',
        { runScripts: 'outside-only', pretendToBeVisual: true, url: 'https://fixture.test/web/' });
    const w = dom.window;
    t.after(() => w.close());
    const settle = async () => { for (let i = 0; i < 8; i++) await new Promise(setImmediate); };
    w.document.querySelector('.headerUserButton').getClientRects = () => [{}];
    w.MutationObserver = class { observe() {} };
    w.WebSocket = undefined;
    w.ApiClient = { accessToken: () => 'fixture', getCurrentUserId: () => 'owner', getUrl: path => new URL(path, w.location).href };
    const row = (id, importance, severity) => ({ id, read: false, event: { eventId: id, title: id, importance, severity, occurredAt: new Date().toISOString() } });
    const rows = [row('library-addition', 'low', 'info')];
    w.fetch = async (url, options) => {
        assert.equal(options.method, 'GET');
        return { ok: true, status: 200, headers: { get: () => null },
            json: async () => ({ ok: true, data: { notifications: rows, hasMore: false, count: rows.length } }) };
    };
    w.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js', import.meta.url), 'utf8'));
    const refresh = () => { w.dispatchEvent(new w.Event('suite-removal-changed')); return settle(); };
    await settle();
    assert.equal(w.document.querySelector('.notificationToast'), null);
    rows.unshift(row('first-warning', 'high', 'warning'));
    await refresh();
    const toast = w.document.querySelector('.notificationToast');
    assert.match(toast.textContent, /first-warning/);
    assert.match(toast.querySelector('[data-severity=warning]').textContent, /Warning/);
    rows.unshift(row('second-warning', 'high', 'critical'));
    await refresh();
    assert.equal(w.document.querySelector('.notificationToast'), toast);
    w.document.querySelector('[data-notifications-bell]').click();
    await settle();
    assert(w.document.querySelector('[data-notification-id=second-warning] [data-severity=critical]'));
    assert(w.document.querySelector('[data-notification-id=library-addition]'));
});
async function fixture() {
    const dom = new JSDOM('<main></main>', { runScripts: 'outside-only', url: 'https://fixture.test/web/' });
    for (const name of ['notification-card.js', 'notification-studio.js']) dom.window.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/' + name, import.meta.url), 'utf8'));
    return { dom, w: dom.window, root: dom.window.document.querySelector('main') };
}
test('notification preview renders plain placeholders and allowlisted styles without scripts or requests', async () => {
    const { dom, w, root } = await fixture();
    try {
        w.fetch = () => { throw Error('Preview must not send'); };
        const canvas = w.NotificationCard.defaults(); canvas.layers[1].text = '{title} <script>not executable</script>'; canvas.layers[1].fontFamily = 'url(https://external.test)';
        w.NotificationCard.render(root, { title: '<img src=x onerror=alert(1)>', body: 'Example', source: 'fixture', type: 'example' }, { canvas, simulated: true });
        assert(root.textContent.includes('<script>not executable</script>')); assert.equal(root.querySelectorAll('script,img').length, 0);
        assert.equal(root.querySelector('[data-layer=title]').style.fontFamily, 'inherit');
    } finally { w.close(); }
});
test('studio save snapshots are detached from the mutable draft and disposal invalidates the editor',async()=>{
    const {w,root}=await fixture();let current;
    try{
        const dispose=w.NotificationStudio.mount(root,{title:'Example',body:'Preview'},null,value=>{current=value;});
        const before=dispose.getCanvas().layers[0].x,untouched=dispose.getCanvas();untouched.layers[0].x=50;
        assert.equal(dispose.getCanvas().layers[0].x,before,'Save snapshots must not share mutable model objects');
        dispose();assert.equal(dispose.getCanvas(),null);
    }finally{w.close();}
});
test('media previews enforce source scope, native access, matching IDs and header-only credentials',async()=>{
    const card=await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/notification-card.js',import.meta.url),'utf8');
    const bell=await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js',import.meta.url),'utf8');
    const settle=async()=>{for(let index=0;index<8;index++)await new Promise(setImmediate);};
    for(const [source,denied,mismatch,expected] of [['notifications',false,false,1],['account-hub',false,false,1],['discord-bridge',false,false,0],['notifications',true,false,0],['notifications',false,true,0]]){
        const dom=new JSDOM('<div data-notifications-bootstrap data-notifications-api="Notifications/api/v1/"></div><header><button class="headerUserButton">User</button></header>',{runScripts:'outside-only',pretendToBeVisual:true,url:'https://fixture.test/jellyfin/web/index.html#/home'}),w=dom.window,images=[];
        try{
            w.document.querySelector('.headerUserButton').getClientRects=()=>[{}];w.MutationObserver=class{observe(){}};w.WebSocket=undefined;
            w.URL.createObjectURL=()=> 'blob:https://fixture.test/poster';w.URL.revokeObjectURL=()=>{};
            w.ApiClient={accessToken:()=> 'fixture-session',getCurrentUserId:()=> 'owner',getUrl:path=>new URL(path,'https://fixture.test/jellyfin/').href};
            w.eval(card);
            const item='11111111-1111-1111-1111-111111111111',row={id:'notice',read:false,event:{eventId:'22222222-2222-2222-2222-222222222222',source,type:'library.movie.added',title:'Movie',body:'Available',occurredAt:new Date().toISOString(),metadata:{itemId:item,imageItemId:mismatch?'33333333-3333-3333-3333-333333333333':item},layout:{canvas:w.NotificationCard.defaults()}}};
            w.fetch=async(url,options)=>{
                if(url.includes('/Images/Primary')){images.push({url,options});let sent=false;return{ok:!denied,headers:{get:name=>name==='Content-Type'?'image/png':null},body:{getReader:()=>({read:async()=>sent?{done:true}:(sent=true,{done:false,value:new Uint8Array([1,2,3])}),releaseLock(){},cancel:async()=>{}})}};}
                return{status:200,ok:true,headers:{get:()=> 'tag'},json:async()=>({ok:true,data:url.endsWith('unread-count')?{count:1}:{hasMore:false,notifications:[row]}})};
            };
            w.eval(bell);await settle();w.document.querySelector('[data-account-hub-bell]').click();await settle();
            const main=w.document.querySelector('.notificationMainCanvas');assert(main);assert.equal(main.querySelectorAll('.notificationCanvasImage img[src]').length,expected,source+'/'+denied+'/'+mismatch);
            for(const image of images){assert(image.options.headers.Authorization.includes('fixture-session'));assert(!new URL(image.url).search.includes('token'));}
            if(mismatch||source==='discord-bridge')assert.equal(images.length,0);
        }finally{w.close();}
    }
});
test('media preview stops oversized streams before creating an object URL',async()=>{
    const dom=new JSDOM('<div data-notifications-bootstrap data-notifications-api="Notifications/api/v1/"></div><header><button class="headerUserButton">User</button></header>',{runScripts:'outside-only',pretendToBeVisual:true,url:'https://fixture.test/web/'}),w=dom.window;
    let cancelled=0,created=0,reads=0;const item='11111111-1111-1111-1111-111111111111';
    try{
        w.document.querySelector('.headerUserButton').getClientRects=()=>[{}];w.MutationObserver=class{observe(){}};w.WebSocket=undefined;
        w.URL.createObjectURL=()=>{created++;return 'blob:fixture';};w.URL.revokeObjectURL=()=>{};
        w.ApiClient={accessToken:()=> 'session',getCurrentUserId:()=> 'user',getUrl:path=>new URL(path,'https://fixture.test/').href};
        const row={id:'n',read:false,event:{eventId:item,source:'notifications',type:'library.movie.added',title:'Movie',body:'Available',occurredAt:new Date().toISOString(),metadata:{itemId:item,imageItemId:item}}};
        w.fetch=async url=>url.includes('/Images/Primary')?{ok:true,headers:{get:name=>name==='Content-Type'?'image/png':null},body:{getReader:()=>({read:async()=>({done:false,value:new Uint8Array(++reads===1?400000:200000)}),cancel:async()=>{cancelled++;},releaseLock(){}})}}:{ok:true,headers:{get:()=>null},json:async()=>({ok:true,data:url.endsWith('unread-count')?{count:1}:{notifications:[row],hasMore:false}})};
        w.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js',import.meta.url),'utf8'));
        for(let i=0;i<8;i++)await new Promise(setImmediate);w.document.querySelector('[data-notifications-bell]').click();for(let i=0;i<12;i++)await new Promise(setImmediate);
        assert.equal(reads,2);assert.equal(cancelled,1);assert.equal(created,0);
    }finally{w.close();}
});
test('desktop and touch drags stage one hide; cancellation and uncertain replies do not replay it', async t => {
    const settle=async()=>{for(let i=0;i<12;i++)await new Promise(setImmediate);};
    const dom=new JSDOM('<div data-notifications-bootstrap data-notifications-api="Notifications/api/v1/"></div><header><button class="headerUserButton">User</button></header>',{runScripts:'outside-only',pretendToBeVisual:true,url:'https://fixture.test/web/'});
    const w=dom.window; t.after(()=>w.close());
    w.document.querySelector('.headerUserButton').getClientRects=()=>[{}];
    w.MutationObserver=class{observe(){}}; w.WebSocket=undefined;
    w.ApiClient={accessToken:()=> 'session',getCurrentUserId:()=> 'user',getUrl:path=>new URL(path,'https://fixture.test/').href};
    const row={id:'n',read:false,event:{eventId:'11111111-1111-1111-1111-111111111111',source:'notifications',type:'library.movie.added',title:'Movie',body:'Available',occurredAt:new Date().toISOString()}};
    let hidden=false, complete, commit, writes=[];
    const setTimeout = w.setTimeout.bind(w), clearTimeout = w.clearTimeout.bind(w);
    w.setTimeout = (run, delay) => { if (delay !== 500) return setTimeout(run, delay); commit = run; return -1; };
    w.clearTimeout = id => { if (id === -1) commit = undefined; else clearTimeout(id); };
    const reply=(ok,data)=>({ok,headers:{get:()=>null},json:async()=>({ok,data})});
    w.fetch=async (url,options)=>{
        if(options.method==='POST'){writes.push(url.split('/').at(-1)); hidden=await new Promise(resolve=>{complete=resolve;}); return reply(hidden,{});}
        return reply(true,url.endsWith('unread-count')?{count:hidden?0:1}:{notifications:hidden?[]:[row],hasMore:false});
    };
    w.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js',import.meta.url),'utf8')); await settle();
    w.document.querySelector('[data-notifications-bell]').click(); await settle();
    const card=()=>w.document.querySelector('[data-notification-id=n]');
    const send=(type,x,y=20,pointerType='mouse')=>{
        const event=new w.MouseEvent(type,{button:0,clientX:x,clientY:y,bubbles:true,cancelable:true});
        Object.defineProperties(event,{pointerType:{value:pointerType},pointerId:{value:1},isPrimary:{value:true}});
        card().querySelector('.notificationMain').dispatchEvent(event);
    };
    const drag=(end,finish='pointerup',type='mouse')=>{send('pointerdown',200,20,type);send('pointermove',end,20,type);send(finish,end,20,type);};
    const overlay=()=>card().parentElement.querySelector('.notificationSwipeActions');
    drag(165); drag(60,'pointercancel');
    assert(overlay().hidden); assert(!commit);
    drag(60,'pointerup','touch');
    assert(!overlay().hidden); assert.deepEqual(writes,[]);
    overlay().querySelector('button').click();
    assert(overlay().hidden); assert(!commit);
    drag(60); drag(60);
    assert.deepEqual(writes,[]); commit();
    const dismissal = 'dismiss?eventId=' + row.event.eventId;
    assert.deepEqual(writes,[dismissal]); assert(card());
    complete(false); await settle();
    assert(card()); assert.match(overlay().textContent,/Could not confirm the change/); assert.deepEqual(writes,[dismissal]);
    overlay().querySelector('button').click();
    drag(60); commit(); complete(true); await settle();
    assert.deepEqual(writes,[dismissal,dismissal]); assert(!card());
});
test('media previews bound concurrent authorized artwork reads',async()=>{
    const dom=new JSDOM('<div data-notifications-bootstrap data-notifications-api="Notifications/api/v1/"></div><header><button class="headerUserButton">User</button></header>',{runScripts:'outside-only',pretendToBeVisual:true,url:'https://fixture.test/web/'}),w=dom.window;
    let release,active=0,peak=0,started=0;const gate=new Promise(resolve=>{release=resolve;});
    try{
        w.document.querySelector('.headerUserButton').getClientRects=()=>[{}];w.MutationObserver=class{observe(){}};w.WebSocket=undefined;w.URL.createObjectURL=()=> 'blob:fixture';w.URL.revokeObjectURL=()=>{};
        w.ApiClient={accessToken:()=> 'session',getCurrentUserId:()=> 'user',getUrl:path=>new URL(path,'https://fixture.test/').href};
        const rows=Array.from({length:8},(_,i)=>{const item='11111111-1111-1111-1111-'+String(i).padStart(12,'0');return{id:'n'+i,read:false,event:{eventId:item,source:'notifications',type:'library.movie.added',title:'Movie',body:'Available',occurredAt:new Date().toISOString(),metadata:{itemId:item,imageItemId:item}}};});
        w.fetch=async url=>{if(url.includes('/Images/Primary')){started++;active++;peak=Math.max(peak,active);await gate;active--;let sent=false;return{ok:true,headers:{get:name=>name==='Content-Type'?'image/png':null},body:{getReader:()=>({read:async()=>sent?{done:true}:(sent=true,{done:false,value:new Uint8Array([1])}),cancel:async()=>{},releaseLock(){}})}};}return{ok:true,headers:{get:()=>null},json:async()=>({ok:true,data:url.endsWith('unread-count')?{count:1}:{notifications:rows,hasMore:false}})};};
        w.eval(await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/bell.js',import.meta.url),'utf8'));
        for(let i=0;i<8;i++)await new Promise(setImmediate);w.document.querySelector('[data-notifications-bell]').click();for(let i=0;i<8;i++)await new Promise(setImmediate);
        assert.equal(started,4);assert.equal(peak,4);release();for(let i=0;i<16;i++)await new Promise(setImmediate);assert.equal(started,8);assert.equal(peak,4);
    }finally{release();w.close();}
});
test('completing an older layout save cannot mark a newer draft saved; disposed controls cannot edit',async()=>{
    const {w,root}=await fixture();let current,changes=0;
    try{
        const dispose=w.NotificationStudio.mount(root,{title:'Example',body:'Preview'},null,value=>{current=value;changes++;});
        const text=[...root.querySelectorAll('[data-studio-field]')].find(input=>input.dataset.studioField==='Text template');
        text.value='First reviewed draft';text.dispatchEvent(new w.Event('change'));
        const saved=structuredClone(current);dispose.markSaved(saved);assert.equal(root.dataset.dirty,'false');
        text.value='New draft';text.dispatchEvent(new w.Event('change'));dispose.markSaved(saved);
        assert.equal(root.dataset.dirty,'true');
        const stale=[...root.querySelectorAll('button')].find(button=>button.textContent==='Add image');
        const before=changes;dispose();stale.click();assert.equal(changes,before);
    }finally{w.close();}
});
test('layer tools retain a bounded editable model and disable unavailable operations',async()=>{
    const {w,root}=await fixture();let current;
    try{
        w.NotificationStudio.mount(root,{title:'Example',body:'Preview'},null,value=>{current=value;});
        const button=name=>[...root.querySelectorAll('button')].find(control=>control.textContent===name);
        button('Duplicate layer').click();assert.equal(current.layers.length,4);assert.notEqual(current.layers[1].id,current.layers[3].id);
        for(let index=0;index<20;index++)button('Add text').click();assert.equal(current.layers.length,12);assert.equal(button('Add image').disabled,true);assert.equal(button('Duplicate layer').disabled,true);
        for(let index=0;index<20;index++)button('Remove layer').click();assert.equal(current.layers.length,1);assert.equal(button('Remove layer').disabled,true);
        assert.equal(button('Move layer forward').disabled,true);assert.equal(button('Move layer backward').disabled,true);
    }finally{w.close();}
});
test('blank or out-of-range inspector numbers do not save invalid geometry',async()=>{
    const {w,root}=await fixture();let changes=0;
    try{
        const dispose=w.NotificationStudio.mount(root,{title:'Example',body:'Preview'},null,()=>changes++);
        for(const [label,value] of [['Width (%)',''],['Card height','0'],['Font size','99'],['Left (%)','-1']]){
            const field=[...root.querySelectorAll('[data-studio-field]')].find(input=>input.dataset.studioField===label);
            field.value=value;field.dispatchEvent(new w.Event('change'));assert.equal(changes,0,label);
        }
        assert.equal(root.dataset.dirty,'false');
        assert.equal(dispose.validate(),false,'Invalid inspector text must prevent a layout save');
    }finally{w.close();}
});
test('notification studio binds native control labels before Jellyfin value setters run',async()=>{
    const {w,root}=await fixture();
    try{
        for(const prototype of [w.HTMLInputElement.prototype,w.HTMLSelectElement.prototype]){
            const value=Object.getOwnPropertyDescriptor(prototype,'value');
            Object.defineProperty(prototype,'value',{...value,set(next){if(this.getAttribute('is')?.startsWith('emby-')){assert(this.labelElement,'Native control needs its label before value assignment');this.labelElement.htmlFor=this.id;}value.set.call(this,next);}});
        }
        const dispose=w.NotificationStudio.mount(root,{title:'Native label fixture',body:'Example'},null,()=>{});
        for(const input of root.querySelectorAll('input,select'))assert.equal(input.labelElement.htmlFor,input.id);
        dispose();
    }finally{w.close();}
});
