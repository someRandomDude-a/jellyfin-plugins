const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync('src/AccountHub.Notifications/Web/bell.js', 'utf8');
const inboxPushLabel = 'Non-critical inbox & push notifications';
const deliveryModes = [
    { value: 'silent', label: 'Silent', description: 'Inbox without popups or push.' },
    { value: 'low', label: 'Low priority', description: 'Inbox only, ranks above Silent.' },
    { value: 'normal', label: 'Push', description: 'Push at standard urgency.' },
    { value: 'high', label: 'Important Push', description: 'Push at high urgency.' }
];
function aggregateFixture(){return{isAdministrator:false,catalogs:[{source:'notifications',types:[{type:'library.movie.added',name:'New movies',grouping:{available:true,enabled:true}},{type:'library.episode.added',name:'New episodes',grouping:{available:true,enabled:true}}],preferenceCategories:[
    ...[['*','Library updates',true],['all','All additions',true],['requested','Requested media',false],['watchlisted','Watchlisted media',false],['favourite','Favorited media',false]].map(([type,name,defaultEnabled])=>({type:'category.library.'+type,name,defaultEnabled,parentType:type==='*'?null:type==='all'?'category.library.*':'category.library.all',aggregateChildren:type==='all',disabledBy:[],channels:['in-app','discord'],grouping:{available:true,enabled:true}}))
]}]};}
function categoryFixture(){const fixture=aggregateFixture();fixture.catalogs[0].preferenceCategories=fixture.catalogs[0].preferenceCategories.filter(category=>category.type!=='category.library.all').map(category=>({...category,parentType:category.type==='category.library.*'?null:'category.library.*',aggregateChildren:false}));return fixture;}

function harness({ href = 'https://example.test/jellyfin/web/index.html#/home', status = 200, saveStatus = 200, saveGate, actionStatus = 200, pushPostStatus=200, localCleanupFails=false, firstVisit=false, consentMessage, permissionGate, retryAfter, dismissStatus = 200, blocked = false, hidden = false, hasMore = false, preferences = [], noticeLink, inbox, read = false, push,categories,defaultOn=false,permission='default',permissionResult='granted',storage=new Map(),discordAvailable=true,openNotification,openStatus=200, conditionalInbox = false } = {}) {
    const listeners = {}, calls = [], timers = [],pushDevices=new Set();
    let focused;
    class Element {
        constructor(tag) {
            this.tag = tag; this.children = []; this.dataset = {}; this.attrs = {}; this.hidden = false;
            const properties = new Map();
            this.style = { setProperty: (name, value) => properties.set(name, value), getPropertyValue: name => properties.get(name) ?? '' };
            this.classList = { add: (...classes) => { this.className = [...new Set([...(this.className || '').split(/\s+/).filter(Boolean), ...classes])].join(' '); } };
        }
        get childElementCount() { return this.children.length; }
        get firstElementChild() { return this.children[0] || null; }
        get tagName() { return this.tag.toUpperCase(); }
        set textContent(text) { this.text = text; this.children = []; }
        get textContent() { return (this.text || '') + this.children.map(c => c.textContent).join(''); }
        set innerHTML(_) { throw Error('HTML insertion is forbidden'); }
        append(...nodes) { for (const node of nodes) { node.parentElement = this; this.children.push(node); } }
        prepend(...nodes) { for (const node of nodes) node.parentElement = this; this.children.unshift(...nodes); }
        replaceChildren(...nodes) { for (const c of this.children) c.parentElement = null; this.children = []; this.text = ''; this.append(...nodes); }
        insertBefore(node, reference) { node.parentElement = this; this.children.splice(this.children.indexOf(reference), 0, node); }
        remove() { if (this.parentElement) this.parentElement.children = this.parentElement.children.filter(c => c !== this); this.parentElement = null; }
        get isConnected() { return this === body || this === header || !!this.parentElement?.isConnected; }
        setAttribute(k, v) { this.attrs[k] = v; }
        getAttribute(k) { return this.attrs[k] ?? null; }
        addEventListener(k, v) { (this.events ??= {})[k] = v; }
        focus() { focused = this; }
        showPopover() { this.popoverOpen = true; }
        hidePopover() { this.popoverOpen = false; }
        getClientRects() { return [{}]; }
        getBoundingClientRect() { return this.bounds ?? { top: 0, bottom: 50, right: 900, height: 50 }; }
        closest(selector) { if(selector==='[data-notification-id]')return this.dataset.notificationId?this:this.parentElement?.closest(selector)||null;return null; }
        querySelectorAll(selector) { return all(this).slice(1).filter(e => selector==='section[data-notification-id]'?e.tag==='section'&&e.dataset.notificationId:selector==='[data-channel=discord]'?e.dataset.channel==='discord':selector === 'button' ? e.tag === 'button' : selector==='.notificationOptions[open]'?e.className==='notificationOptions'&&e.open:selector.startsWith('.') && e.className?.split(' ').includes(selector.slice(1))); }
        querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
        contains(target) { return this === target || this.children.some(c => c.contains(target)); }
    }
    const body = new Element('body'), header = new Element('header'), anchor = new Element('button');
    body.append(header); header.append(anchor);
    function all(node = body) { return [node, ...node.children.flatMap(c => all(c))]; }
    const document = {
        body, documentElement: body, hidden,
        get activeElement(){return focused;},
        createElement: tag => new Element(tag),
        querySelector: selector => selector.includes('headerUserButton') ? anchor : all().find(e => e.dataset.accountHubBell),
        querySelectorAll: selector => selector.includes('headerUserButton') ? [anchor] : [],
        addEventListener: (name, handler) => { listeners[name] = handler; }
    };
    const page={href},session=new Map();const window = {
        location:page,history:{replaceState:(_a,_b,value)=>{page.href=value;}},sessionStorage:{getItem:key=>session.get(key),setItem:(key,value)=>session.set(key,value),removeItem:key=>session.delete(key)},
        localStorage:{getItem:key=>storage.get(key),setItem:(key,value)=>storage.set(key,value)},
        ApiClient: { accessToken: () => 'session-secret', getCurrentUserId: () => 'alice', getUrl: p => { if (!p) throw Error('Url name cannot be empty'); return 'https://example.test/jellyfin/' + p; } },
        addEventListener: (name, handler) => { listeners[name] = handler; },
        dispatchEvent: event => { listeners[event.type]?.(event); }
    };
    const pushEvents=[];
    const choiceKey='jellyfin.push.choice:https://example.test/jellyfin/AccountHub/api/v1/notifications:alice';if(!firstVisit&&!storage.has(choiceKey))storage.set(choiceKey,'off');
    if(push){let subscription=null;const cleanupFails=()=>typeof localCleanupFails==='function'?localCleanupFails():localCleanupFails;const registration={scope:'https://example.test/jellyfin/AccountHub/api/v1/notifications/push/',active:true,pushManager:{getSubscription:async()=>subscription,subscribe:async options=>{pushEvents.push({kind:'subscribe',options});subscription={endpoint:'https://fcm.googleapis.com/disposable',toJSON:()=>({endpoint:'https://fcm.googleapis.com/disposable',keys:{p256dh:'public-key',auth:'auth-key'}}),unsubscribe:async()=>{pushEvents.push({kind:'unsubscribe'});if(cleanupFails())return false;subscription=null;return true;}};return subscription;}},unregister:async()=>{pushEvents.push({kind:'unregister'});return !cleanupFails();}};
        window.isSecureContext=true;window.PushManager={};window.Notification={permission,requestPermission:async()=>{pushEvents.push({kind:'permission'});if(permissionGate)await permissionGate;window.Notification.permission=permissionResult;return permissionResult;}};window.navigator={serviceWorker:{addEventListener:(name,handler)=>listeners['worker:'+name]=handler,getRegistration:async()=>registration,register:async(url,options)=>{pushEvents.push({kind:'register',url,options});return registration;}}};
    }
    const context = vm.createContext({ window, document, location:page, innerWidth: 1024, innerHeight: 768,
        URL,URLSearchParams,Uint8Array,TextEncoder,atob,AbortController,
        // Keep real SHA-256 bytes, but resolve on the microtask queue: this
        // synthetic timer harness cannot drain Node's WebCrypto worker pool.
        // Otherwise five event-loop turns can finish before a cleanup digest,
        // reporting a false unregister failure while that retry is still running.
        MutationObserver: class { observe() {} }, requestAnimationFrame: fn => fn(),
        crypto: { randomUUID: require('node:crypto').randomUUID, subtle: { digest: async (algorithm, bytes) => {
            assert.equal(algorithm, 'SHA-256');
            const hash = require('node:crypto').createHash('sha256').update(bytes).digest();
            return hash.buffer.slice(hash.byteOffset, hash.byteOffset + hash.byteLength);
        } } }, Event: class { constructor(type) { this.type = type; } },
        setTimeout: (fn, ms) => { timers.push({ fn, ms }); return timers.length; }, clearTimeout: id => {if(timers[id-1])timers[id-1].cancelled=true;},
        fetch: async (url, options) => {
            calls.push({ url, options });
            if (conditionalInbox && url.includes('/notifications?') && options.headers['If-None-Match'] === '"tag"')
                return { status: 304, headers: { get: () => '"tag"' } };
            if (url.endsWith('/preferences/rule') && saveGate) await saveGate;
            const code = await (options.method==='DELETE'&&url.includes('/push/') ? (typeof actionStatus==='function'?actionStatus():actionStatus) : options.method==='POST'&&url.endsWith('/push')?pushPostStatus:url.endsWith('/open')?openStatus:url.endsWith('/preferences/rule') ? (typeof saveStatus==='function'?saveStatus(JSON.parse(options.body)):saveStatus) : url.endsWith('/actions') ? actionStatus : url.endsWith('/dismiss') ? dismissStatus : status);
            if(code===200&&options.method==='POST'&&url.endsWith('/push'))pushDevices.add(require('node:crypto').createHash('sha256').update(JSON.parse(options.body).endpoint).digest('hex'));
            if(code===200&&options.method==='DELETE'&&url.includes('/push/'))pushDevices.delete(url.split('/').pop());
            return { status: code, ok: code === 200, headers: { get: name => name==='Retry-After'?retryAfter:'"tag"' }, json: async () => code !== 200
                ? (blocked ? { twoFactorRequired: true } : {})
                : { ok: true, data: url.endsWith('/open')?(typeof openNotification==='function'?await openNotification():openNotification):url.endsWith('/categories')?{deliveryModes,...(categories||categoryFixture())}:url.endsWith('/push')?{enabled:push==='enabled',defaultOn,consentMessage,publicKey:Buffer.alloc(65,1).toString('base64url'),devices:[...pushDevices]}:url.endsWith('/preferences') ? { preferences,discordAvailable } : url.endsWith('unread-count') ? { count: 1 } : inbox ? inbox(Number(new URL(url).searchParams.get('skip') || 0)) : { hasMore, notifications: [
                    { id: 'one', event: { title: '<img src=x onerror=alert(1)>', body: 'plain text', link: noticeLink }, read }
                ] } }
            };
        }
    });
    vm.runInContext(source, context);
    return { calls, timers, all, window, listeners,pushEvents, rerun: () => vm.runInContext(source, context), get focused() { return focused; } };
}
const settle = async () => { for (let i = 0; i < 5; i++) await new Promise(setImmediate); };
const clickedId='11111111-1111-4111-8111-111111111111';
const pushRow=(id=clickedId)=>({id,read:false,dismissed:false,event:{source:'notifications',title:'Clicked notice',body:'Details',occurredAt:new Date().toISOString(),group:{source:'notifications',key:'a'.repeat(64),label:'Related notices'}}});
const readCalls = h => h.calls.filter(call => call.options.method === 'POST' && new URL(call.url).pathname.endsWith('/read'));
test('scrolling marks fully visible summaries while notices with hidden information wait for an interaction', async () => {
    const entry = (id, fields = {}) => ({
        id, read: false,
        event: { title: id, body: 'A short update', eventId: id + '-version', ...fields }
    });
    const related = { key: 'a'.repeat(64), label: 'Related notices' };
    const notices = [
        entry('movie'), entry('offscreen'), entry('more-text', { body: 'Long update '.repeat(20) }),
        entry('details', { details: 'The rest of the message', layout: { expireAfterViewHours: 1 } }),
        entry('approval', { commands: [{ id: 'approve', label: 'Approve', enabled: true, interactive: true }] }),
        entry('episode-one', { group: related }), entry('episode-two', { group: related })
    ];
    const h = harness({ inbox: () => ({ notifications: structuredClone(notices), hasMore: false }) });
    await settle();
    h.all().find(element => element.dataset.accountHubBell).onclick();
    await settle();
    const card = id => h.all().find(element => element.dataset.notificationId === id);
    const content = id => card(id).querySelector('.notificationMain');
    const scroller = h.all().find(element => element.className === 'notificationBody');
    scroller.clientTop = 0;
    scroller.clientHeight = 100;
    assert.equal(readCalls(h).length, 0, 'Merely opening the inbox marks nothing');
    assert.equal(content('movie').querySelector('.notificationExcerpt').textContent, 'A short update');
    assert.equal(card('movie').querySelector('.notificationDetails'), null);
    content('movie').bounds = { top: -12, bottom: 30, height: 42 };
    content('offscreen').bounds = { top: 80, bottom: 130, height: 50 };
    scroller.scrollTop = 25;
    scroller.events.scroll();
    await settle();
    assert.deepEqual(readCalls(h).map(call => new URL(call.url).searchParams.get('eventId')), ['movie-version']);
    assert.equal(card('movie').dataset.unread, 'false');

    const summary = card('details').querySelector('.notificationDetails').firstElementChild;
    summary.onclick();
    summary.onclick();
    await settle();
    assert.deepEqual(readCalls(h).map(call => new URL(call.url).searchParams.get('eventId')), ['movie-version', 'details-version']);
    assert.equal(card('details').dataset.unread, 'false');
    assert.equal(card('approval').dataset.unread, 'true');
    assert(!h.calls.some(call => call.url.endsWith('/actions') || call.url.endsWith('/viewed')));
});

test('per-notice Settings reveals the exact category despite an app mute and returns focus to the notice', async () => {
    const row = pushRow();
    Object.assign(row.event, { source: 'account-hub', type: 'library.episode.added' });
    row.settingsScope = { source: 'notifications', type: 'library.episode.added' };
    const h = harness({
        inbox: () => ({ notifications: [row], hasMore: false }),
        preferences: [{ source: 'notifications', type: '*', channel: 'in-app', enabled: false }]
    });
    await settle();
    h.all().find(node => node.dataset.accountHubBell).onclick();
    await settle();
    h.all().find(node => node.dataset.notificationMenuAction === 'settings').onclick();
    await settle();
    const reveal = h.all().find(node => node.attrs['aria-label'] === 'Library updates categories');
    assert.equal(reveal.getAttribute('aria-expanded'), 'true');
    const target = h.all().find(node => node.className?.includes('notificationPreferenceTarget'));
    assert(target.querySelectorAll('button').some(button => button.getAttribute('aria-label') === 'New episodes'));
    assert.equal(h.focused, target);
    h.all().find(node => node.attrs['aria-label'] === 'Back to notifications').onclick();
    assert.equal(h.focused.getAttribute('aria-label'), 'Notification options');
    assert.equal(h.calls.filter(call => call.options.method !== 'GET').length, 0);
});
test('older page refresh rechecks only a bounded window without repeating the oldest server page',async()=>{
    const h=harness({inbox:skip=>({hasMore:true,notifications:[{id:'row-'+skip,read:false,event:{title:'Page '+skip,body:'Example'}}]})});
    await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();await settle();
    for(let i=0;i<7;i++){h.all().find(e=>e.textContent==='Older notifications').onclick();await settle();}
    const start=h.calls.length;await h.timers.filter(t=>t.ms===30000).at(-1).fn();await settle();
    const offsets=h.calls.slice(start).filter(c=>c.url.includes('notifications?')).map(c=>Number(new URL(c.url).searchParams.get('skip')));
    assert.deepEqual(offsets,[300,400,500,600,700]);
});
test('cold Push launch resolves an older authorized item, opens its group and focuses it without issuing commands',async()=>{
    const row=pushRow(),sibling=pushRow('22222222-2222-4222-8222-222222222222');
    const h=harness({href:'https://example.test/jellyfin/web/index.html?suiteNotification='+clickedId+'#/home',openNotification:{notification:row,destination:null},inbox:()=>({hasMore:true,notifications:[sibling]})});await settle();
    const target=h.all().find(e=>e.dataset.notificationId===clickedId),group=h.all().find(e=>e.className==='notificationRelatedGroup');
    assert(target);assert.equal(target.dataset.pushHighlight,'true');assert.equal(h.focused,target);assert.equal(group.open,true);
    assert.equal(h.all().find(e=>e.id==='account-hub-inbox').hidden,false);assert(!h.window.location.href.includes('?suiteNotification='));
    assert.equal(h.calls.filter(c=>c.url.endsWith('/open')).length,1);
    assert.deepEqual(h.calls.filter(c=>c.options.method==='POST'), readCalls(h));
    assert.equal(readCalls(h).length,1);
});
test('producer-owned Push links navigate only after an authenticated target lookup',async()=>{
    const destination='web/index.html#/details?id=media';const h=harness({href:'https://example.test/jellyfin/web/index.html?suiteNotification='+clickedId+'#/home',openNotification:{notification:pushRow(),destination}});await settle();
    assert.equal(h.window.location.href,'https://example.test/jellyfin/'+destination);assert.equal(h.calls.filter(c=>c.url.endsWith('/open')).length,1);assert.equal(readCalls(h).length,1);
    for(const invalid of ['javascript:alert(1)','//evil.invalid/','/outside-app','https://user:password@evil.invalid/']){
        const rejected=harness({href:'https://example.test/jellyfin/web/index.html?suiteNotification='+clickedId+'#/home',openNotification:{notification:pushRow(),destination:invalid}});await settle();
        assert.equal(rejected.window.location.href,'https://example.test/jellyfin/web/index.html#/home');assert(rejected.all().some(e=>e.dataset.pushHighlight==='true'));
    }
});
test('missing Push targets open the current inbox with an actionable message, never a stale link',async()=>{
    const h=harness({href:'https://example.test/jellyfin/web/index.html?suiteNotification='+clickedId+'#/home',openStatus:404});await settle();
    assert(h.all().some(e=>e.textContent.includes('no longer available for this account')));assert(!h.all().some(e=>e.dataset.pushHighlight));assert(!h.calls.some(c=>c.options.method==='POST'));
});
test('existing-tab Push messages require the exact same-server worker and a bounded opaque ID',async()=>{
    const h=harness({push:'enabled',openNotification:{notification:pushRow(),destination:null}});await settle();
    const send=(scriptURL,id)=>h.listeners['worker:message']({source:{scriptURL},data:{type:'jellyfin.notification.open',notificationId:id}});
    send('https://evil.invalid/Notifications/api/v1/notifications/push/sw.js',clickedId);
    send('https://example.test/jellyfin/Notifications/api/v1/notifications/push/sw.js','https://evil.invalid');await settle();assert(!h.calls.some(c=>c.url.endsWith('/open')));
    send('https://example.test/jellyfin/Notifications/api/v1/notifications/push/sw.js',clickedId);await settle();assert.equal(h.calls.filter(c=>c.url.endsWith('/open')).length,1);assert(h.all().some(e=>e.dataset.pushHighlight==='true'));
});
test('a Push lookup completed after account switching cannot restore the previous account content or navigate',async()=>{
    let release;const target=pushRow();target.event.body='ALICE PRIVATE';
    const h=harness({push:'enabled',openNotification:()=>new Promise(resolve=>{release=()=>resolve({notification:target,destination:'web/index.html#/details?id=private'});})});await settle();
    h.listeners['worker:message']({source:{scriptURL:'https://example.test/jellyfin/Notifications/api/v1/notifications/push/sw.js'},data:{type:'jellyfin.notification.open',notificationId:clickedId}});await settle();assert(release);
    h.window.ApiClient.accessToken=()=> 'different-session';h.window.ApiClient.getCurrentUserId=()=> 'bob';h.listeners.focus();release();await settle();
    assert(!h.all().some(e=>e.textContent.includes('ALICE PRIVATE')));assert(!h.all().some(e=>e.dataset.pushHighlight));assert(!h.window.location.href.includes('id=private'));
});
test('producer-projected grouping remains source and importance scoped and preserves individual rows and expanded state',async()=>{
    const key='a'.repeat(64),entry=(id,source='notifications',importance='normal',group={key,label:'<b>Example show</b>'})=>({id,read:false,event:{source,title:id,body:'Episode available',importance,group,occurredAt:new Date().toISOString()}});
    const h=harness({inbox:()=>({hasMore:false,notifications:[entry('episode1'),entry('episode2'),entry('different-plugin','discord-bridge'),entry('important','notifications','high'),entry('missing-key','notifications','normal',null)]})});
    await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();await settle();
    const groups=h.all().filter(e=>e.className==='notificationRelatedGroup');assert.equal(groups.length,1);assert.equal(groups[0].open,false);assert.match(groups[0].textContent,/<b>Example show<\/b> · 2 notifications/);
    assert.equal(h.all(groups[0]).filter(e=>e.dataset.notificationId).length,2);assert.equal(h.all().filter(e=>e.dataset.notificationId).length,5);
    groups[0].open=true;groups[0].events.toggle();await h.timers.filter(t=>t.ms===30000).at(-1).fn();await settle();
    const next=h.all().find(e=>e.className==='notificationRelatedGroup');assert.equal(next.open,true);groups[0].open=false;groups[0].events.toggle();assert.equal(next.open,true);
    assert.equal(h.calls.filter(c=>c.options.method==='POST').length,0,'Grouping never marks, dismisses or replays notifications');
});
test('category Group switch writes only the selected category without rewriting delivery preferences',async()=>{
    const h=harness();
    await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();await settle();h.all().find(e=>e.className?.includes('notificationSettings')).onclick();await settle();
    const select=h.all().find(e=>e.attrs?.['aria-label']==='New movies Group');assert(select);assert.equal(select.getAttribute('role'),'switch');assert.equal(select.checked,true);
    for(const enabled of [false,true]){await select.onclick();assert.equal(select.getAttribute('aria-checked'),String(enabled));const call=h.calls.filter(c=>c.url.endsWith('/notifications/grouping/category')).at(-1);assert.deepEqual(JSON.parse(call.options.body),{source:'notifications',type:'library.movie.added',enabled});}
    assert.equal(h.calls.filter(c=>c.options.method==='PUT'&&c.url.endsWith('/preferences/rule')).length,0);
});
test('legacy library aliases are one control and producer-declared All additions disables filters without clearing choices',async()=>{
    const categories=aggregateFixture();for(const category of categories.catalogs[0].preferenceCategories)if(['category.library.requested','category.library.watchlisted','category.library.favourite'].includes(category.type)){category.disabledBy=['category.library.all'];category.parentType=null;}
    const h=harness({categories,preferences:[{source:'account-hub',type:'category.library.requested',channel:'in-app',enabled:false},{source:'notifications',type:'category.library.requested',channel:'in-app',enabled:true,importance:'high'}]});
    await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const controls=h.all().filter(e=>e.attrs['aria-label']==='Requested media');assert.equal(controls.length,1);const requested=controls[0];assert.equal(requested.disabled,true);assert.equal(requested.getAttribute('aria-checked'),'true');
    assert(!h.calls.some(c=>c.options.method==='PUT'));
    await h.all().find(e=>e.attrs['aria-label']==='All additions').onclick();assert.equal(requested.disabled,false);assert.equal(requested.getAttribute('aria-checked'),'true');
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='Requested media delivery mode').value,'high');
    const writes=h.calls.filter(c=>c.options.method==='PUT');assert.equal(writes.length,1);assert.equal(JSON.parse(writes[0].options.body).type,'category.library.all');
});
test('producer-defined child selections narrow All additions and all selected children restore it per channel',async()=>{
    const h=harness({categories:aggregateFixture()});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const control=name=>h.all().find(e=>e.attrs['aria-label']===name);
    for(const name of ['Requested media','Watchlisted media','Favorited media']){assert.equal(control(name).disabled,false);await control(name).onclick();}
    const writes=h.calls.filter(c=>c.url.endsWith('/preferences/rule')).map(c=>JSON.parse(c.options.body));
    assert.deepEqual(writes.map(r=>[r.type,r.enabled]),[['category.library.all',false],['category.library.requested',true],['category.library.all',false],['category.library.watchlisted',true],['category.library.all',false],['category.library.favourite',true],['category.library.all',true]]);
    assert(writes.every(r=>r.source==='notifications'&&r.channel==='in-app'));
    assert.equal(control('All additions').getAttribute('aria-checked'),'true');
    await control('Requested media').onclick();assert.equal(control('All additions').getAttribute('aria-checked'),'false');assert.equal(control('Watchlisted media').getAttribute('aria-checked'),'true');
});
test('failed aggregate narrowing blocks its dependent child write and retains confirmed preferences',async()=>{
    const h=harness({categories:aggregateFixture(),saveStatus:503});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    await h.all().find(e=>e.attrs['aria-label']==='Requested media').onclick();
    const writes=h.calls.filter(c=>c.url.endsWith('/preferences/rule'));assert.equal(writes.length,1);assert.equal(JSON.parse(writes[0].options.body).type,'category.library.all');
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='All additions').getAttribute('aria-checked'),'true');
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='Requested media').getAttribute('aria-checked'),'false');
});
test('compound category saves block duplicate and sibling writes while pending',async()=>{
    let release;const gate=new Promise(resolve=>release=resolve),h=harness({categories:aggregateFixture(),saveGate:gate});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const requested=h.all().find(e=>e.attrs['aria-label']==='Requested media'),all=h.all().find(e=>e.attrs['aria-label']==='All additions');
    const saving=requested.onclick();assert.equal(requested.disabled,true);assert.equal(all.disabled,true);await requested.onclick();await all.onclick();assert.equal(h.calls.filter(c=>c.url.endsWith('/preferences/rule')).length,1);
    release();await saving;assert.equal(h.calls.filter(c=>c.url.endsWith('/preferences/rule')).length,2);assert.equal(requested.disabled,false);
});
test('failed child save leaves aggregate narrowed and does not broaden delivery',async()=>{
    const h=harness({categories:aggregateFixture(),saveStatus:rule=>rule.type==='category.library.requested'?503:200});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    await h.all().find(e=>e.attrs['aria-label']==='Requested media').onclick();
    assert.equal(h.calls.filter(c=>c.url.endsWith('/preferences/rule')).length,2);
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='All additions').getAttribute('aria-checked'),'false');
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='Requested media').getAttribute('aria-checked'),'false');
});
test('plugin master preserves child choices and prevents expansion and child writes while disabled',async()=>{
    const h=harness({preferences:[{source:'notifications',type:'category.library.requested',channel:'in-app',enabled:true,importance:'high'}]});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const expand=h.all().find(e=>e.attrs['aria-label']==='Library updates categories'),master=h.all().find(e=>e.attrs['aria-label']==='Library updates notifications'),child=h.all().find(e=>e.attrs['aria-label']==='Requested media');
    expand.onclick();assert.equal(expand.getAttribute('aria-expanded'),'true');await master.onclick();assert.equal(expand.disabled,true);assert.equal(expand.getAttribute('aria-expanded'),'false');expand.onclick();assert.equal(expand.getAttribute('aria-expanded'),'false');await child.onclick();
    assert.equal(h.calls.filter(c=>c.url.endsWith('/preferences/rule')).length,1);
    await master.onclick();assert.equal(expand.disabled,false);assert.equal(child.getAttribute('aria-checked'),'true');assert.equal(h.all().find(e=>e.attrs['aria-label']==='Requested media delivery mode').value,'high');
});
test('library selections save only the changed field without disabling siblings or restoring historical All additions',async()=>{
    let release;const gate=new Promise(resolve=>release=resolve),h=harness({saveGate:gate,preferences:[{source:'notifications',type:'category.library.all',channel:'in-app',enabled:true}]});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert(!h.all().some(e=>e.attrs['aria-label']?.includes('category.library.all')||e.attrs['aria-label']?.startsWith('All additions')));
    const movie=h.all().find(e=>e.attrs['aria-label']==='New movies'),importance=h.all().find(e=>e.attrs['aria-label']==='New movies delivery mode'),group=h.all().find(e=>e.attrs['aria-label']==='New movies Group'),sibling=h.all().find(e=>e.attrs['aria-label']==='Watchlisted media');
    const saving=movie.onclick();assert.equal(movie.disabled,true);assert.equal(importance.disabled,false);assert.equal(group.disabled,false);assert.equal(sibling.disabled,false);
    release();await saving;assert.equal(h.calls.filter(c=>c.url.endsWith('/preferences/rule')).length,1);
    await sibling.onclick();const writes=h.calls.filter(c=>c.url.endsWith('/preferences/rule')).map(c=>JSON.parse(c.options.body));assert.equal(writes.length,2);assert.equal(writes[1].type,'category.library.watchlisted');assert(!writes.some(rule=>rule.type==='category.library.all'));
});
test('browser refusal persists in-app-only choice without changing account importance',async()=>{
    const storage=new Map(),h=harness({push:'enabled',firstVisit:true,permissionResult:'denied',storage});await settle();
    await h.all().find(e=>e.tag==='button'&&e.textContent==='Allow web push').onclick();await settle();
    assert.equal(h.pushEvents.filter(e=>e.kind==='permission').length,1);assert(!h.pushEvents.some(e=>e.kind==='subscribe'));assert(!h.calls.some(c=>c.url.endsWith('/preferences/rule')&&c.options.method==='PUT'));
    const next=harness({push:'enabled',storage});await settle();assert(!next.all().some(e=>e.className==='accountHubPushPrompt'));
    next.all().find(e=>e.dataset.accountHubBell).onclick();next.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();assert.equal(next.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?').checked,false);
});
test('a detached device switch cannot prompt or enroll after leaving settings',async()=>{
    const h=harness({push:'enabled'});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const old=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');h.all().find(e=>e.attrs['aria-label']==='Back to notifications').onclick();await old.onclick();
    assert(!h.pushEvents.some(e=>e.kind==='permission'||e.kind==='subscribe'));assert(!h.calls.some(c=>c.url.endsWith('/push')&&c.options.method==='POST'));
});
test('device opt-out unsubscribes locally when server cleanup fails without changing account preferences',async()=>{
    const h=harness({push:'enabled',actionStatus:503});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await settle();assert.equal(toggle.checked,true);
    await toggle.onclick();await settle();assert.equal(toggle.checked,false);assert.equal(toggle.getAttribute('aria-checked'),'false');
    assert(h.pushEvents.some(e=>e.kind==='unsubscribe'));assert(h.pushEvents.some(e=>e.kind==='unregister'));
    assert(h.all().some(e=>e.textContent==='Push is off. Finishing server cleanup automatically.'));
    assert.equal(h.calls.filter(c=>c.options.method==='DELETE'&&c.url.includes('/push/')).length,1);
    assert(!h.calls.some(c=>c.options.method==='PUT'&&c.url.includes('/preferences')));
});
test('failed cleanup retains only an account-scoped hash and recovers automatically after reload',async()=>{
    const storage=new Map(),h=harness({push:'enabled',actionStatus:503,storage});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await toggle.onclick();await settle();
    const pending=[...storage].find(([key])=>key.endsWith(':cleanup:v1'));assert.match(pending[1],/^[a-f0-9]{64}$/);assert(!JSON.stringify([...storage]).includes('fcm.googleapis.com'));assert.equal(toggle.disabled,true);
    const next=harness({push:'enabled',storage});await settle();next.all().find(e=>e.dataset.accountHubBell).onclick();next.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert(!next.all().some(e=>e.textContent==='Retry cleanup'));next.timers.find(t=>!t.cancelled&&t.ms===1000).fn();await settle();
    assert.equal(next.calls.filter(c=>c.options.method==='DELETE'&&c.url.endsWith('/'+pending[1])).length,1);assert.equal(storage.get(pending[0]),'');assert(!next.pushEvents.some(e=>e.kind==='subscribe'));
});
test('failed enrollment leaves device off even when browser permission is granted',async()=>{
    const h=harness({push:'enabled',pushPostStatus:503});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await settle();assert.equal(toggle.checked,false);assert.equal(toggle.getAttribute('aria-checked'),'false');assert(h.pushEvents.some(e=>e.kind==='unsubscribe'));assert(h.all().some(e=>e.textContent==='Could not enable Push. Finishing cleanup automatically.'));assert(!h.all().some(e=>e.textContent==='Retry cleanup'));
});
test('automatic cleanup is single-flight and cannot duplicate requests while pending',async()=>{
    let release,attempt=0;const h=harness({push:'enabled',actionStatus:()=>++attempt===1?503:new Promise(resolve=>{release=resolve;})});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await toggle.onclick();await settle();h.timers.find(t=>!t.cancelled&&t.ms===1000).fn();await settle();await toggle.onclick();assert.equal(attempt,2);assert.equal(toggle.disabled,true);release(200);await settle();assert.equal(toggle.disabled,false);assert.equal(attempt,2);
});
test('automatic cleanup cannot cross accounts even if a stale timer fires',async()=>{
    const storage=new Map(),h=harness({push:'enabled',actionStatus:503,storage});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await toggle.onclick();await settle();const retry=h.timers.find(t=>!t.cancelled&&t.ms===1000),before=h.calls.filter(c=>c.options.method==='DELETE').length;
    h.window.ApiClient.accessToken=()=> 'different-session';h.window.ApiClient.getCurrentUserId=()=> 'bob';h.listeners.focus();await settle();retry.fn();await settle();assert.equal(h.calls.filter(c=>c.options.method==='DELETE').length,before);assert([...storage].some(([key,value])=>key.includes('alice')&&key.endsWith(':cleanup:v1')&&/^[a-f0-9]{64}$/.test(value)));
});
test('incomplete native cleanup is not reported as confirmed device disable',async()=>{
    const h=harness({push:'enabled',localCleanupFails:true});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await toggle.onclick();await settle();assert(h.all().some(e=>e.textContent==='Finishing device cleanup automatically.'));assert(!h.all().some(e=>e.textContent==='Retry cleanup'));assert.equal(toggle.disabled,true);
});
test('native cleanup recovers without a user command and re-enables the settings switch',async()=>{
    let failing=true;const h=harness({push:'enabled',localCleanupFails:()=>failing});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await toggle.onclick();await settle();assert.equal(toggle.disabled,true);assert(!h.pushEvents.some(e=>e.kind==='unregister'));failing=false;h.timers.find(t=>!t.cancelled&&t.ms===1000).fn();await settle();assert(h.pushEvents.some(e=>e.kind==='unregister'));assert.equal(toggle.disabled,false);assert.equal(toggle.checked,false);
});
test('cleanup burst budget survives reload and cools down after three automatic attempts',async()=>{
    const storage=new Map(),h=harness({push:'enabled',actionStatus:503,storage});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await toggle.onclick();await settle();
    let timer=h.timers.find(t=>!t.cancelled&&t.ms===1000);for(let i=0;i<3;i++){timer.fn();await settle();timer=h.timers.at(-1);}
    const schedule=[...storage].find(([key])=>key.endsWith(':cleanup-schedule:v1'));assert.equal(JSON.parse(schedule[1]).attempts,0);assert(JSON.parse(schedule[1]).nextAt>=Date.now()+898000);assert.equal(h.calls.filter(c=>c.options.method==='DELETE').length,4);
    const next=harness({push:'enabled',actionStatus:503,storage});await settle();assert.equal(next.calls.filter(c=>c.options.method==='DELETE').length,0);assert(next.timers.some(t=>!t.cancelled&&t.ms>=898000));
});
test('automatic cleanup honors Retry-After without blocking local unsubscribe',async()=>{
    const storage=new Map(),h=harness({push:'enabled',actionStatus:429,retryAfter:'120',storage});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await toggle.onclick();await settle();
    assert(h.pushEvents.some(e=>e.kind==='unsubscribe'));const schedule=JSON.parse([...storage].find(([key])=>key.endsWith(':cleanup-schedule:v1'))[1]);assert(schedule.nextAt>=Date.now()+118000);assert(h.timers.some(t=>!t.cancelled&&t.ms>=118000));const deletion=h.calls.find(c=>c.options.method==='DELETE');assert(deletion.options.signal);assert(!h.all().some(e=>e.textContent==='Retry cleanup'));
});
test('live refresh preserves an open options menu and focus only while its authorized row still exists',async()=>{
    let visible=true;const h=harness({inbox:()=>({hasMore:false,notifications:visible?[{id:'one',read:false,event:{title:'Current authorized row',body:'Example'}}]:[]})});
    await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();await settle();
    const options=h.all().find(e=>e.className==='notificationOptions');options.open=true;
    options.children[0].focus();await h.timers.filter(t=>t.ms===30000).at(-1).fn();await settle();
    const refreshed=h.all().find(e=>e.className==='notificationOptions');assert.notEqual(refreshed,options);assert.equal(refreshed.open,true);assert.equal(h.focused,refreshed.children[0]);
    visible=false;await h.timers.filter(t=>t.ms===30000).at(-1).fn();await settle();
    assert(!h.all().some(e=>e.className==='notificationOptions'));assert(!h.calls.some(c=>c.options.method==='POST'));
});
test('a delayed toggle from a detached menu cannot close its refreshed authorized replacement',async()=>{
    let reversed=false;const h=harness({inbox:()=>({hasMore:false,notifications:(reversed?['two','one']:['one','two']).map(id=>({id,read:false,event:{title:id,body:'Current authorized row'}}))})});
    await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();await settle();
    const row=id=>h.all().find(e=>e.dataset.notificationId===id);
    const original=row('one').querySelector('.notificationOptions');original.open=true;
    reversed=true;await h.timers.filter(t=>t.ms===30000).at(-1).fn();await settle();
    const replacement=row('one').querySelector('.notificationOptions');assert.equal(original.isConnected,false);assert.equal(replacement.open,true);
    original.events.toggle();assert.equal(replacement.open,true,'Queued detached toggle must not dismiss the replacement menu');
    const other=row('two').querySelector('.notificationOptions');other.open=true;other.events.toggle();
    assert.equal(replacement.open,false,'A current connected menu still closes other open menus');assert.equal(other.open,true);
});
test('importance selection is retained and disabled while asynchronous autosave is pending', async () => {
    let release; const saveGate = new Promise(resolve => { release = resolve; });
    const h = harness({ saveGate }); await settle(); h.all().find(e => e.dataset.accountHubBell).onclick();
    h.all().find(e => e.attrs['aria-label'] === 'Notification settings').onclick(); await settle();
    const choice = h.all().find(e => e.attrs['aria-label'] === inboxPushLabel + ' delivery mode');
    choice.value = 'low'; const pending = choice.onchange();
    assert.equal(choice.value, 'low'); assert.equal(choice.disabled, true);
    release(); await pending; assert.equal(choice.value, 'low'); assert.equal(choice.disabled, false);
});
async function swipeFixture(options = {}) {
    const h = harness(options); await settle(); h.all().find(e => e.dataset.accountHubBell).onclick(); await settle();
    return swipeControls(h);
}
function swipeControls(h) {
    const row = h.all().find(e => e.dataset.notificationId === 'one');
    const surface = row.parentElement;
    assert(surface.events?.pointerdown);
    const send = (name, x, y, extra = {}) => {
        const event = { pointerType: 'touch', pointerId: 1, isPrimary: true, clientX: x, clientY: y, target: row,
            preventDefault() {}, ...extra };
        // A drag moves before release. Screens and mice send pointermove as the
        // pointer crosses the threshold; a press/release at one point is a click.
        if (name === 'pointerup') surface.events.pointermove(event);
        surface.events[name]?.(event);
    };
    return { h, row, surface, send, actions: h.all().find(e => e.className === 'notificationSwipeActions') };
}
async function commitSwipe(h, delay = 5000) {
    const pending = h.timers.findLast(timer => !timer.cancelled && timer.ms === delay);
    assert(pending);
    pending.cancelled = true;
    pending.fn();
    await settle();
}
test('touch swipes stage read and hide with a chance to undo before any write', async () => {
    for (const [dx, action] of [[90, 'read'], [-90, 'dismiss']]) {
        const { h, send, actions, row, surface } = await swipeFixture();
        send('pointerdown', 150, 100); send('pointermove', 150 + dx, 104);
        send('lostpointercapture', 150 + dx, 104, { target: row });
        send('pointerup', 150 + dx, 104, { target: surface });
        assert.equal(actions.hidden, false);
        assert.equal(h.calls.filter(c => /\/one\/(read|dismiss)$/.test(c.url)).length, 0);
        assert(actions.textContent.includes(action === 'read' ? 'Marking as read' : 'Moving to History'));
        let prevented = false, stopped = false;
        surface.events.click({ detail: 1, target: row, preventDefault() { prevented = true; }, stopPropagation() { stopped = true; } });
        assert(prevented && stopped, 'Swipe must not follow the notification link');
        send('pointerdown', 150, 100); send('pointerup', 150 + dx, 104);
        await commitSwipe(h, action === 'dismiss' ? 500 : 5000);
        assert.equal(h.calls.filter(c => c.url.endsWith('/one/' + action)).length, 1);
        assert(!h.calls.some(c => c.url.endsWith('/actions')), 'Swipe must never execute producer commands');
    }
});
test('opening the inbox revalidates unchanged cards without interrupting a swipe', async () => {
    const h = harness({ conditionalInbox: true });
    await settle();
    h.all().find(e => e.dataset.accountHubBell).onclick();
    const { row, send, actions } = swipeControls(h);
    send('pointerdown', 100, 100);
    send('pointermove', 140, 100);
    await settle();
    assert.equal(swipeControls(h).row, row);
    send('pointerup', 205, 100);
    assert.equal(actions.hidden, false);
    assert.equal(readCalls(h).length, 0);
});
test('swipes ignore vertical scrolling, short/diagonal drags, secondary buttons, interactive controls and cancellation', async () => {
    for (const mode of ['vertical', 'short', 'diagonal', 'right-button', 'interactive', 'cancel', 'capture-lost', 'secondary', 'other-pointer']) {
        const { send, actions, surface } = await swipeFixture();
        const extra = mode === 'right-button' ? { pointerType: 'mouse', button: 2 } : mode === 'interactive' ? { target: { closest: () => ({}) } } : mode === 'secondary' ? { isPrimary: false } : {};
        send('pointerdown', 100, 100, extra);
        if (mode === 'vertical') send('pointermove', 105, 140);
        if (mode === 'cancel') send('pointercancel', 100, 100);
        if (mode === 'capture-lost') {
            send('pointermove', 180, 102);
            send('lostpointercapture', 180, 102, { target: surface });
        }
        send('pointerup', mode === 'short' ? 120 : 200, mode === 'diagonal' ? 180 : 102, mode === 'other-pointer' ? { pointerId: 2 } : extra);
        assert.equal(actions.hidden, true, mode);
    }
});
test('swipe cancellation and already-read rows never issue read requests', async () => {
    const { h, send, actions, surface } = await swipeFixture({ read: true });
    send('pointerdown', 100, 100); send('pointerup', 200, 100);
    assert.equal(actions.hidden, true);
    send('pointerdown', 200, 100); send('pointerup', 100, 100);
    assert.equal(actions.hidden, false);
    const pending = h.timers.findLast(timer => !timer.cancelled && timer.ms === 500);
    assert(pending);
    const undo = actions.children.find(e => e.textContent === 'Undo');
    send('pointerdown', 100, 100, { target: undo });
    undo.onclick(); assert.equal(actions.hidden, true);
    const menu = h.all().find(e => e.attrs['aria-label'] === 'Notification options');
    send('pointerdown', 100, 100, { target: menu });
    surface.events.click({ detail: 1, target: menu, preventDefault() { assert.fail('An independent tap must reach the menu'); } });
    assert(pending.cancelled);
    assert(!h.calls.some(c => /\/one\/(read|dismiss)$/.test(c.url)));
});
const consentInbox = (changes = {}) => () => ({ notifications: [{ id: 'one', read: false, event: {
    source: 'deletion-queue', type: 'proposal.updated', title: 'Removal consent', body: 'Existing delay applies',
    commands: [{ id: 'allow', label: 'Allow', enabled: true, revision: 7, snapshot: 'native-consent-snapshot' }], ...changes
} }] });
test('touch, mouse and pen right-swipes mark consent notices read without making a decision', async () => {
    for (const pointerType of ['touch', 'mouse', 'pen']) {
        const { h, send } = await swipeFixture({ inbox: consentInbox() });
        send('pointerdown', 100, 100, { pointerType }); send('pointerup', 200, 102, { pointerType }); await settle();
        await commitSwipe(h);
        assert.equal(h.calls.filter(c => c.url.endsWith('/one/read')).length, 1);
        assert(!h.calls.some(c => /\/one\/(actions|dismiss)$/.test(c.url)));
        await h.all().find(control => control.dataset.action === 'allow').onclick();
        const payload = JSON.parse(h.calls.find(c => c.url.endsWith('/one/actions')).options.body);
        assert.equal(payload.id, 'allow'); assert.equal(payload.revision, 7);
        assert.equal(payload.snapshot, 'native-consent-snapshot'); assert(payload.commandId);
    }
});
test('failed explicit consent never dismisses; failed hide never resubmits saved consent', async () => {
    for (const actionStatus of [409, 403, 500]) {
        const { h } = await swipeFixture({ inbox: consentInbox(), actionStatus });
        await h.all().find(control => control.dataset.action === 'allow').onclick();
        assert.equal(h.calls.filter(c => c.url.endsWith('/actions')).length, 1);
        assert(!h.calls.some(c => c.url.endsWith('/dismiss')));
    }
    const { h, send } = await swipeFixture({ inbox: consentInbox(), dismissStatus: 500 });
    await h.all().find(control => control.dataset.action === 'allow').onclick();
    send('pointerdown', 200, 100); send('pointerup', 100, 100); await commitSwipe(h, 500);
    assert.equal(h.calls.filter(c => c.url.endsWith('/actions')).length, 1);
});
test('swiping never runs registered notification commands', async () => {
    for (const changes of [ { source: 'other' }, { type: 'removal.playback_reset' }, { commands: [] },
        { commands: [{ id: 'allow', enabled: false }] }, { commands: [{ id: 'allow', enabled: true, selected: true }] } ]) {
        const { h, send } = await swipeFixture({ inbox: consentInbox(changes) });
        send('pointerdown', 100, 100); send('pointerup', 200, 100); await commitSwipe(h);
        assert(!h.calls.some(c => /\/one\/(actions|dismiss)$/.test(c.url)));
    }
    const { h, send } = await swipeFixture({ inbox: consentInbox() });
    send('pointerdown', 200, 100); send('pointerup', 100, 100); await commitSwipe(h, 500);
    assert(!h.calls.some(c => c.url.endsWith('/actions')), 'Left-swipe never consents');
});
test('a pending swipe does not write after an account change', async () => {
    const { h, send } = await swipeFixture({ inbox: consentInbox() });
    send('pointerdown', 100, 100); send('pointerup', 200, 100);
    send('pointerdown', 100, 100); send('pointerup', 200, 100);
    h.window.ApiClient.accessToken = () => 'different-session'; await commitSwipe(h);
    assert(!h.calls.some(c => /\/one\/(actions|read|dismiss)$/.test(c.url)));
});
test('both swipe directions in History and Blocked delete only the captured row version', async () => {
    for (const view of ['History', 'Blocked']) {
        for (const direction of [-1, 1]) {
            const eventId = '11111111-1111-4111-8111-111111111111';
            const { h } = await swipeFixture({ inbox: consentInbox({ eventId }) });
            h.all().find(e => e.attrs.role === 'tab' && e.textContent === view).onclick(); await settle();
            const { send, actions } = swipeControls(h);
            send('pointerdown', 150, 100); send('pointerup', 150 + 100 * direction, 100);
            assert(actions.textContent.includes('Permanently deleting'));
            assert(!h.calls.some(c => c.options.method === 'DELETE'));
            await commitSwipe(h);
            const deleted = h.calls.filter(c => c.options.method === 'DELETE');
            assert.equal(deleted.length, 1);
            assert(deleted[0].url.endsWith('/one?view=' + view.toLowerCase() + '&eventId=' + eventId));
            assert(!h.calls.some(c => /\/one\/(actions|read|dismiss)$/.test(c.url)));
        }
    }
});
test('failed confirmed swipe actions retain the row without replaying the write', async () => {
    const { h, send } = await swipeFixture({ dismissStatus: 500 });
    send('pointerdown', 200, 100); send('pointerup', 100, 100);
    await commitSwipe(h, 500);
    assert(h.all().some(e => e.textContent === 'Could not confirm the change.'));
    assert(h.all().some(e => e.dataset.notificationId === 'one'));
    assert.equal(h.calls.filter(c => c.url.endsWith('/dismiss')).length, 1);
});
test('first visit shows plain-text consent and asks the browser only after Allow is pressed',async()=>{
    let release;const permissionGate=new Promise(resolve=>{release=resolve;}),consentMessage='<img src=x onerror=alert(1)> Custom consent',h=harness({push:'enabled',firstVisit:true,consentMessage,permissionGate});await settle();
    const prompt=h.all().find(e=>e.className?.includes('accountHubPushPrompt'));assert(prompt);assert(prompt.children.some(e=>e.textContent===consentMessage));
    assert.equal(h.all().find(e=>e.className?.includes('accountHubInbox')).hidden,true);
    assert.equal(h.pushEvents.filter(e=>e.kind==='permission').length,0);
    h.all().find(e=>e.tag==='button'&&e.textContent==='Allow web push').onclick();
    assert.equal(h.pushEvents.filter(e=>e.kind==='permission').length,1);assert(!h.pushEvents.some(e=>e.kind==='subscribe'));
    release();await settle();assert(h.pushEvents.some(e=>e.kind==='subscribe'));assert(!prompt.isConnected);
});
test('default enrollment reuses already granted permission without prompting',async()=>{
    const h=harness({push:'enabled',firstVisit:true,defaultOn:true,permission:'granted'});await settle();assert(!h.pushEvents.some(e=>e.kind==='permission'));assert(h.pushEvents.some(e=>e.kind==='subscribe'));
});
test('a gesture-required browser default response stays off and permits explicit settings enrollment',async()=>{
    const h=harness({push:'enabled',firstVisit:true,permissionResult:'default'});await settle();
    h.all().find(e=>e.tag==='button'&&e.textContent==='Allow web push').onclick();await settle();
    assert.equal(h.pushEvents.filter(e=>e.kind==='permission').length,1);assert(!h.pushEvents.some(e=>e.kind==='subscribe'));
    h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');assert.equal(toggle.checked,false);
    h.window.Notification.requestPermission=async()=>{h.window.Notification.permission='granted';return 'granted';};await toggle.onclick();await settle();assert(h.pushEvents.some(e=>e.kind==='subscribe'));assert.equal(toggle.checked,true);
});
test('device opt-out persists across reload even if browser permission remains granted',async()=>{
    const storage=new Map(),h=harness({push:'enabled',firstVisit:true,defaultOn:true,permission:'granted',storage});await settle();
    h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const toggle=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');await toggle.onclick();await settle();
    const next=harness({push:'enabled',defaultOn:true,permission:'granted',storage});await settle();next.all().find(e=>e.dataset.accountHubBell).onclick();await settle();assert(!next.pushEvents.some(e=>e.kind==='subscribe'||e.kind==='permission'));
});
test('declining the default permission prompt does not repeatedly prompt or subscribe',async()=>{
    const h=harness({push:'enabled',firstVisit:true,defaultOn:true,permissionResult:'denied'});await settle();
    h.all().find(e=>e.tag==='button'&&e.textContent==='Allow web push').onclick();await settle();
    h.all().find(e=>e.dataset.accountHubBell).onclick();await settle();
    assert.equal(h.pushEvents.filter(e=>e.kind==='permission').length,1);assert(!h.pushEvents.some(e=>e.kind==='subscribe'));
});
test('Blocked tab requests retained suppressed rows and does not offer executable commands',async()=>{
    const h=harness({inbox:()=>({notifications:[{id:'blocked',read:false,event:{title:'Retained',body:'Muted',commands:[{id:'allow',label:'Allow',enabled:true}]}}],hasMore:false})});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();await settle();h.all().find(e=>e.attrs.role==='tab'&&e.textContent==='Blocked').onclick();await settle();
    assert(h.calls.some(c=>c.url.includes('blocked=true')));assert(!h.all().some(e=>e.dataset.action==='allow'));
    assert(h.all().some(e=>e.textContent==='Delete permanently'&&e.attrs.role==='menuitem'));
});
test('ordinary users can change delivery for a single category directly',async()=>{
    const h=harness({push:'enabled',preferences:[{source:'deletion-queue',type:'proposal.updated',channel:'in-app',enabled:true,importance:'silent'}],categories:{isAdministrator:false,catalogs:[{source:'deletion-queue',types:[{type:'proposal.updated',name:'Removal requests'}]}]}});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert(!h.all().some(e=>e.textContent==='Categories'));
    const important=h.all().find(e=>e.attrs['aria-label']==='Media removal requests delivery mode');assert.equal(important.value,'silent');assert.equal(important.disabled,false);
    for (const mode of ['normal', 'high']) {
        assert(important.children.find(option => option.value === mode).disabled);
        important.value=mode;await important.onchange();
        assert.equal(important.value,'silent');
    }
    assert(!h.calls.some(c=>c.url.endsWith('/preferences/rule')));
    await h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?').onclick();await settle();
    assert.equal(important.children.find(option => option.value === 'high').disabled,false);
    important.value='high';await important.onchange();
    const write=h.calls.filter(c=>c.url.endsWith('/preferences/rule')).at(-1);const body=JSON.parse(write.options.body);assert.equal(body.source,'deletion-queue');assert.equal(body.type,'proposal.updated');assert.equal(body.importance,'high');assert.equal(important.value,'high');
});
test('a wildcard-only app can set its delivery mode without changing device or external channels', async () => {
    const h = harness({ categories: { catalogs: [{ source: 'private-syncplay', types: [{ type: '*', name: 'Watch party activity', defaults: { importance: 'low' } }] }] } });
    await settle();
    h.all().find(e => e.dataset.accountHubBell).onclick();
    h.all().find(e => e.attrs['aria-label'] === 'Notification settings').onclick();
    await settle();
    const select = h.all().find(e => e.attrs['aria-label'] === 'Watch parties notifications delivery mode');
    assert.equal(select.disabled, false);
    assert.equal(select.value, 'low');
    assert.deepEqual(select.children.map(option => [option.value, option.textContent]), deliveryModes.map(mode => [mode.value, mode.label]));
    select.value = 'silent';
    await select.onchange();
    const writes = h.calls.filter(call => call.options.method === 'PUT').map(call => JSON.parse(call.options.body));
    assert.deepEqual(writes, [{ source: 'private-syncplay', type: '*', channel: 'in-app', enabled: true, importance: 'silent' }]);
});
test('watchlisted and favorited categories are separate personal opt-ins and preserve the legacy favourite key', async()=>{
    const h=harness({preferences:[{source:'notifications',type:'category.library.all',channel:'in-app',enabled:false}]});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    for(const [label,type]of [['Watchlisted media','watchlisted'],['Favorited media','favourite']]){
        const toggle=h.all().find(e=>e.attrs['aria-label']===label);assert.equal(toggle.getAttribute('aria-checked'),'false');
        const important=h.all().find(e=>e.attrs['aria-label']===label+' delivery mode');assert.equal(important.disabled,true);
        await toggle.onclick();assert.equal(important.disabled,false);important.value='silent';await important.onchange();
        const body=JSON.parse(h.calls.filter(c=>c.url.endsWith('/preferences/rule')).at(-1).options.body);assert.equal(body.type,'category.library.'+type);assert.equal(body.enabled,true);assert.equal(body.importance,'silent');
    }
});
test('failed importance saves restore the confirmed choice without enabling a muted category',async()=>{
    const h=harness({saveStatus:500,preferences:[{source:'notifications',type:'category.library.all',channel:'in-app',enabled:false},{source:'notifications',type:'category.library.favourite',channel:'in-app',enabled:true,importance:'silent'}]});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const important=h.all().find(e=>e.attrs['aria-label']==='Favorited media delivery mode');important.value='low';await important.onchange();
    assert.equal(important.value,'silent');
    assert(h.all().some(e=>e.className==='notificationSettingsStatus'&&e.textContent==='Could not save. Try again.'));
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='Watchlisted media delivery mode').disabled,true);
});
test('parent opt-out disables child switches and importance choices until the parent is enabled',async()=>{
    const h=harness({preferences:[{source:'*',type:'*',channel:'in-app',enabled:false},{source:'notifications',type:'category.library.all',channel:'in-app',enabled:false},{source:'notifications',type:'category.library.favourite',channel:'in-app',enabled:true,importance:'high'}]});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const child=h.all().find(e=>e.attrs['aria-label']==='Favorited media'),important=h.all().find(e=>e.attrs['aria-label']==='Favorited media delivery mode');assert.equal(child.disabled,true);assert.equal(important.disabled,true);
    await h.all().find(e=>e.attrs['aria-label']===inboxPushLabel).onclick();assert.equal(child.disabled,false);assert.equal(important.disabled,false);assert.equal(important.value,'high');
    assert(!important.children.some(option=>option.value===''));
});
test('retroactive and silent notices never create a popup',async()=>{
    for(const fields of [{retroactive:true},{importance:'silent'}]){const h=harness({inbox:()=>({notifications:[{id:'quiet',read:false,event:{title:'Quiet',body:'Retained',occurredAt:new Date().toISOString(),layout:{toastSeconds:5},...fields}}],hasMore:false})});await settle();assert(!h.all().some(e=>e.className==='dialog paperList notificationToast'));}
});
test('Web Push prompts only on explicit opt-in, uses a narrow worker scope and can unsubscribe',async()=>{
    const h=harness({push:'enabled'});await settle();assert.equal(h.pushEvents.length,0);
    h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert.equal(h.pushEvents.length,0);const enable=h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?');assert.equal(enable.disabled,false);await enable.onclick();await settle();assert.equal(enable.checked,true);assert.equal(enable.getAttribute('aria-checked'),'true');
    assert.equal(h.pushEvents.filter(e=>e.kind==='permission').length,1);const registration=h.pushEvents.find(e=>e.kind==='register');assert(registration.options.scope.endsWith('/notifications/push/'));assert(!registration.url.includes('session-secret'));
    const write=h.calls.find(c=>c.url.endsWith('/push')&&c.options.method==='POST');assert.equal(JSON.parse(write.options.body).endpoint,'https://fcm.googleapis.com/disposable');assert.match(write.options.headers.Authorization,/session-secret/);
    await enable.onclick();assert.equal(enable.disabled,false);assert.equal(enable.getAttribute('aria-checked'),'false');assert(h.pushEvents.some(e=>e.kind==='unsubscribe'));assert(h.pushEvents.some(e=>e.kind==='unregister'));assert(h.calls.some(c=>c.options.method==='DELETE'&&c.url.includes('/push/')));
});
test('administrator-disabled Web Push does not prompt or subscribe',async()=>{
    const h=harness({push:'disabled'});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?').disabled,true);assert.equal(h.pushEvents.length,0);
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?').parentElement.parentElement.hidden,true);
    assert(!h.all().some(e=>e.className==='accountHubPushPrompt'));assert(!h.calls.some(c=>c.options.method==='POST'&&c.url.endsWith('/push')));
});
test('administrator-disabled Push also omits unavailable-browser guidance',async()=>{
    const h=harness({push:'disabled'});h.window.isSecureContext=false;await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert(!h.all().some(e=>e.textContent.includes('Push notifications are unavailable')));assert(!h.all().some(e=>e.attrs['aria-label']==='Enable web push notifications?'));assert.equal(h.pushEvents.length,0);
});
test('a producer without grouping exposes enable preferences but no grouping controls or writes',async()=>{
    const h=harness({categories:{catalogs:[{source:'testing',types:[{type:'test.notification',name:'Test notification',grouping:{available:false,enabled:false}}]}]}});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert(!h.all().some(e=>e.attrs['aria-label']?.endsWith(' Group')));assert(!h.all().some(e=>e.tag==='span'&&e.textContent==='Group'));
    const enable=h.all().find(e=>e.attrs['aria-label']==='Test notification');assert(enable);await enable.onclick();
    assert(!h.calls.some(c=>c.url.includes('/grouping/')));assert(h.calls.some(c=>c.options.method==='PUT'&&c.url.endsWith('/preferences/rule')));
});
test('top-layer options close with inbox scrolling, resize and inbox dismissal without issuing commands',async()=>{
    const h=harness();await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();await settle();
    const options=h.all().find(e=>e.className==='notificationOptions'),menu=options.children.find(e=>e.attrs.role==='menu');assert.equal(menu.getAttribute('popover'),'manual');
    const open=()=>{options.open=true;options.events.toggle();assert.equal(menu.popoverOpen,true);};
    open();const body=h.all().find(e=>e.className==='notificationBody');body.scrollTop=25;body.events.scroll();assert.equal(options.open,false);assert.equal(menu.popoverOpen,false);
    open();h.listeners.resize();assert.equal(menu.popoverOpen,false);
    open();h.listeners['suite-notification-dismiss']();assert.equal(options.open,false);assert.equal(menu.popoverOpen,false);
    assert(!h.calls.some(c=>['POST','PUT','DELETE'].includes(c.options.method)));
});
test('unavailable Discord preferences are hidden without changing saved preferences',async()=>{
    const h=harness({discordAvailable:false,preferences:[{source:'*',type:'*',channel:'discord',enabled:false}]});await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    const rows=h.all().filter(e=>e.dataset.channel==='discord');assert(rows.length>0);assert(rows.every(e=>e.hidden));assert(!h.calls.some(c=>c.options.method==='PUT'));
});
test('denied notification permission explains browser settings without another prompt',async()=>{
    const h=harness({push:'enabled'});h.window.Notification.permission='denied';await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert.equal(h.all().find(e=>e.attrs['aria-label']==='Enable web push notifications?').checked,false);assert(h.all().some(e=>e.title?.includes('site settings')));assert(!h.pushEvents.some(e=>e.kind==='subscribe'||e.kind==='permission'));
});
test('insecure connections omit unavailable device settings without prompting',async()=>{
    const h=harness({push:'enabled'});h.window.isSecureContext=false;await settle();h.all().find(e=>e.dataset.accountHubBell).onclick();h.all().find(e=>e.attrs['aria-label']==='Notification settings').onclick();await settle();
    assert(h.all().some(e=>e.textContent.includes('Push notifications are unavailable')));assert(!h.all().some(e=>e.attrs['aria-label']==='Enable web push notifications?'));assert.equal(h.pushEvents.length,0);
});
test('push worker falls back safely and opens the native BaseUrl without processing payload links',async()=>{
    const listeners={},notices=[],opened=[];const context=vm.createContext({URL,self:{location:{pathname:'/jellyfin/Notifications/api/v1/notifications/push/sw.js',origin:'https://example.test'},addEventListener:(name,fn)=>listeners[name]=fn,registration:{showNotification:async(...args)=>notices.push(args)},clients:{openWindow:async url=>opened.push(url)}}});
    vm.runInContext(fs.readFileSync('src/AccountHub.Notifications/Web/push-worker.js','utf8'),context);let task;
    listeners.push({data:{json:()=>({title:'Private media',url:'https://evil.invalid'})},waitUntil:p=>task=p});await task;assert(!JSON.stringify(notices).includes('Private media'));
    listeners.notificationclick({notification:{close(){}},waitUntil:p=>task=p});await task;assert.deepEqual(opened,['https://example.test/jellyfin/web/index.html?suiteNotification=open#/home']);
});
function richPushHarness({data={title:'Deletion Queue · Example movie',body:'Removal requested. Open Jellyfin to review consent.',image:'data:image/jpeg;base64,/9j/2Q=='},status=200,failImage=false,oversized=false}={}){
    const listeners={},notices=[],calls=[],auth=Buffer.alloc(16,7),endpoint='https://fcm.googleapis.com/synthetic';
    const context=vm.createContext({URL,TextEncoder,TextDecoder,Uint8Array,AbortSignal,crypto:require('node:crypto').webcrypto,btoa:value=>Buffer.from(value,'binary').toString('base64'),fetch:async(url,options)=>{calls.push({url:String(url),options});return new Response(oversized?'x'.repeat(360001):JSON.stringify({ok:true,data}),{status});},self:{location:{href:'https://example.test/jellyfin/Notifications/api/v1/notifications/push/sw.js',pathname:'/jellyfin/Notifications/api/v1/notifications/push/sw.js',origin:'https://example.test'},addEventListener:(name,handler)=>listeners[name]=handler,registration:{pushManager:{getSubscription:async()=>({endpoint,getKey:name=>name==='auth'?auth:null})},showNotification:async(title,options)=>{if(failImage&&options.image)throw Error('Images unsupported');notices.push([title,structuredClone(options)]);}}}});
    vm.runInContext(fs.readFileSync('src/AccountHub.Notifications/Web/push-worker.js','utf8'),context);
    return {notices,calls,auth,endpoint,send:async()=>{let task;listeners.push({data:{text:()=>JSON.stringify({v:1,notificationId:clickedId,title:'INJECTED',image:'https://evil.invalid/track'})},waitUntil:value=>task=value});await task;}};
}
test('Push worker proves device possession and embeds access-checked artwork without credentials in URLs',async()=>{
    const h=richPushHarness();await h.send();assert.equal(h.calls.length,1);const {url,options}=h.calls[0];
    assert.equal(url,'https://example.test/jellyfin/Notifications/api/v1/notifications/push/content');assert.equal(options.credentials,'omit');assert.equal(options.cache,'no-store');assert.equal(options.redirect,'error');assert(options.signal);
    const request=JSON.parse(options.body),crypto=require('node:crypto');assert.equal(request.deviceId,crypto.createHash('sha256').update(h.endpoint).digest('hex'));
    assert.equal(request.proof,crypto.createHmac('sha256',h.auth).update('jellyfin-push-content-v1\n'+clickedId+'\n'+request.timestamp).digest('base64url'));
    assert.equal(h.notices[0][0],'Deletion Queue · Example movie');assert.match(h.notices[0][1].body,/Removal requested/);assert.equal(h.notices[0][1].image,'data:image/jpeg;base64,/9j/2Q==');assert.equal(h.notices[0][1].icon,h.notices[0][1].image);
    assert.equal(Object.keys(h.notices[0][1].data).join(','),'notificationId');assert(!JSON.stringify(h.notices).includes('INJECTED'));assert(!JSON.stringify(h.notices).includes('evil.invalid'));
});
test('Push text survives unsupported artwork and remote images are never embedded',async()=>{
    const h=richPushHarness({failImage:true});await h.send();assert.equal(h.notices[0][0],'Deletion Queue · Example movie');assert.equal(h.notices[0][1].image,undefined);
    const remote=richPushHarness({data:{title:'Security · Account alert',body:'Review your account.',image:'https://evil.invalid/tracker'}});await remote.send();assert.equal(remote.notices[0][1].image,undefined);assert.equal(remote.calls.length,1);
});
test('Push content failures and oversized responses use bounded generic fallback without retries',async()=>{
    for(const options of [{status:404},{status:429},{oversized:true},{data:{title:'x'.repeat(161),body:'bad'}}]){const h=richPushHarness(options);await h.send();assert.equal(h.notices[0][0],'Jellyfin');assert.equal(h.calls.length,1);assert.equal(h.notices[0][1].image,undefined);}
});
test('Push worker keeps per-notification targets distinct and focuses only a matching Jellyfin tab',async()=>{
    const listeners={},notices=[],messages=[],opened=[];let focuses=0;
    const matching={url:'https://example.test/jellyfin/web/index.html#/home',focus:async()=>{focuses++;},postMessage:data=>messages.push(data)};
    const context=vm.createContext({URL,self:{location:{pathname:'/jellyfin/Notifications/api/v1/notifications/push/sw.js',origin:'https://example.test'},addEventListener:(name,fn)=>listeners[name]=fn,registration:{showNotification:async(...args)=>notices.push(args)},clients:{matchAll:async()=>[{url:'https://example.test/other/web/index.html',focus:()=>{throw Error('Wrong server');}},matching],openWindow:async url=>opened.push(url)}}});
    vm.runInContext(fs.readFileSync('src/AccountHub.Notifications/Web/push-worker.js','utf8'),context);let task;
    for(const id of [clickedId,'22222222-2222-4222-8222-222222222222']){listeners.push({data:{text:()=>JSON.stringify({v:1,notificationId:id,title:'PRIVATE',url:'https://evil.invalid'})},waitUntil:p=>task=p});await task;}
    assert.notEqual(notices[0][1].tag,notices[1][1].tag);assert(!JSON.stringify(notices).includes('PRIVATE'));assert(!JSON.stringify(notices).includes('evil.invalid'));
    listeners.notificationclick({notification:{data:notices[0][1].data,close(){}},waitUntil:p=>task=p});await task;
    assert.equal(focuses,1);assert.equal(opened.length,0);assert.equal(messages[0].notificationId,clickedId);assert.equal(messages[0].type,'jellyfin.notification.open');
});
test('only open notification options consume Escape so the next Escape can close the inbox', async () => {
    const h = harness(); await settle();
    const options = h.all().find(e => e.className === 'notificationOptions');
    let consumed = 0;
    const event = { key: 'Escape', preventDefault() { consumed++; }, stopPropagation() { consumed++; } };
    options.open = true; options.events.keydown(event);
    assert.equal(options.open, false); assert.equal(consumed, 2);
    options.events.keydown(event); assert.equal(consumed, 2);
});
test('Escape closes settings after a refresh loses control focus without consuming nested Escape', async () => {
    const h = harness(); await settle();
    const bell = h.all().find(e => e.dataset.notificationsBell);
    const panel = h.all().find(e => e.id === 'account-hub-inbox');
    bell.onclick();
    h.all().find(e => e.attrs['aria-label'] === 'Notification settings').onclick(); await settle();
    let prevented = false;
    h.listeners.keydown({ key: 'Escape', defaultPrevented: true, preventDefault() { prevented = true; } });
    assert.equal(panel.hidden, false); assert.equal(prevented, false);
    h.listeners.keydown({ key: 'Escape', target: panel, defaultPrevented: false, preventDefault() { prevented = true; } });
    assert.equal(panel.hidden, true); assert.equal(prevented, true); assert.equal(h.focused, bell);
    bell.onclick(); assert.equal(panel.hidden, false);
});
test('removal commands run inline with projected revision and snapshot without closing the menu', async () => {
    const h = harness({ inbox: () => ({ hasMore: false, notifications: [{ id: 'request', event: { title: 'Movie', body: 'Awaiting consent', commands: [
        { id: 'allow', label: 'Allow', revision: 4, snapshot: 'fresh', enabled: true, selected: true },
        { id: 'keep', label: 'Keep', revision: 4, snapshot: 'fresh', enabled: true },
        { id: 'undo', label: 'Undo', revision: 4, snapshot: 'fresh', enabled: true }
    ] } }] }) }); await settle();
    h.all().find(e => e.dataset.accountHubBell).onclick(); await settle();
    const panel = h.all().find(e => e.id === 'account-hub-inbox');
    const allow = h.all().find(e => e.dataset.action === 'allow'); assert.equal(allow.attrs['aria-pressed'], 'true');
    await allow.onclick(); await settle();
    const write = h.calls.find(call => call.url.endsWith('/request/actions'));
    const body = JSON.parse(write.options.body); assert.equal(body.id, 'allow'); assert.equal(body.revision, 4); assert.equal(body.snapshot, 'fresh'); assert.match(body.commandId, /^[\da-f-]{36}$/);
    assert.equal(panel.hidden, false);
});
test('only fresh Important Push notices create a bounded toast', async () => {
    const h = harness({ inbox: () => ({ hasMore: false, notifications: [{ id: 'reset', event: { title: 'Movie', body: 'Removal delayed by 2 days', importance: 'high', occurredAt: new Date().toISOString(), layout: { toastSeconds: 5 }, link: '#/home?deletionQueueProposal=1' } }] }) }); await settle();
    assert(h.all().some(e => e.className === 'dialog paperList notificationToast')); assert(h.timers.some(timer => timer.ms === 5000));
    for (const [importance, age] of [['high', 3600000], ['normal', 0]]) {
        const quiet = harness({ inbox: () => ({ hasMore: false, notifications: [{ id: 'quiet', event: { title: 'Quiet', body: 'Updates', importance, occurredAt: new Date(Date.now() - age).toISOString(), layout: { toastSeconds: 5 } } }] }) }); await settle();
        assert(!quiet.all().some(e => e.className === 'dialog paperList notificationToast'));
    }
});
test('routine UI feedback stays in the closed inbox and rejects another user', async () => {
    const h = harness(); await settle();
    const panel = h.all().find(e => e.id === 'account-hub-inbox');
    h.listeners['suite-notification-message']({ detail: { userId: 'bob', title: 'Other user', body: 'private' } });
    assert(!h.all().some(e => e.textContent === 'Other user'));
    h.listeners['suite-notification-message']({ detail: { userId: 'alice', title: 'Connection issue', body: 'Try again later.' } });
    assert.equal(panel.hidden, true); assert(h.all().some(e => e.tag === 'h3' && e.textContent === 'Connection issue'));
    assert(h.all().some(e => e.tag === 'details')); assert(h.all().some(e => e.dataset.accountHubBell && e.attrs['aria-label'] === 'Notifications, 2 unread'));
});
test('server read state removes redundant read actions and unread highlighting', async () => {
    const h = harness({ read: true }); await settle();
    assert(!h.all().some(e => e.tag === 'button' && e.textContent === 'Mark read'));
    assert(h.all().some(e => e.tag === 'section' && e.dataset.unread === 'false'));
});
test('notifications retain their source link and available inbox actions', async () => {
    const h = harness({ inbox: () => ({ hasMore: false, notifications: [{ id:'request',read:false,event:{title:'Request',body:'Summary',source:'deletion-queue',type:'proposal.updated',link:'#/details?id=media',occurredAt:new Date().toISOString()} }] }) }); await settle();
    assert(h.all().some(e => e.tag === 'a' && e.className === 'notificationMain' && e.href === '#/details?id=media'));
    assert(h.all().some(e => e.tag === 'summary' && e.attrs['aria-label'] === 'Notification options'));
    assert(h.all().some(e => e.tag === 'button' && e.textContent === 'Hide'));
});
test('source mute only changes the current source in-app preference', async () => {
    const global = { source: '*', type: '*', channel: 'discord', enabled: true };
    const h = harness({ preferences: [global], inbox: () => ({ hasMore: false, notifications: [{ id: 'request', event: { title: 'Request', body: 'Review', source: 'deletion-queue', type: 'proposal.updated', severity: 'info' } }] }) }); await settle();
    await h.all().find(e => e.tag === 'button' && e.textContent === 'Mute app').onclick();
    const saved = h.calls.find(c => c.options.method === 'PUT');
    assert(saved.url.endsWith('/preferences/rule'));
    assert.deepEqual(JSON.parse(saved.options.body), { source: 'deletion-queue', type: '*', channel: 'in-app', enabled: false });
});
test('settings show current choices and can restore a previously muted source', async () => {
    const h = harness({ preferences: [{ source: 'deletion-queue', type: '*', channel: 'in-app', enabled: false }] }); await settle();
    h.all().find(e => e.attrs['aria-label'] === 'Notification settings').onclick(); await settle();
    assert(h.all().some(e => e.tag === 'button' && e.attrs['aria-label'] === inboxPushLabel && e.attrs['role']==='switch' && e.attrs['aria-checked'] === 'true'));
    const enable = h.all().find(e => e.attrs['aria-label'] === 'deletion-queue * on in-app'); assert(enable); await enable.onclick(); await settle();
    const saved = h.calls.find(call => call.options.method === 'PUT');
    assert.deepEqual(JSON.parse(saved.options.body), { source: 'deletion-queue', type: '*', channel: 'in-app', enabled: true });
});
test('silent inbox refresh does not rebuild an active preference editor', async () => {
    const h = harness(); await settle(); h.all().find(e => e.attrs['aria-label'] === 'Notification settings').onclick(); await settle();
    const before = h.all().find(e => e.attrs['aria-label'] === inboxPushLabel);
    const reads = h.calls.filter(call => call.url.endsWith('/preferences')).length;
    h.listeners.focus(); await settle();
    assert(h.all().includes(before)); assert.equal(h.calls.filter(call => call.url.endsWith('/preferences')).length, reads);
});

test('singleton mounts one bell, uses header auth, and renders hostile titles as text', async () => {
    const h = harness(); await settle(); h.rerun(); await settle();
    assert.equal(h.all().filter(e => e.dataset.accountHubBell).length, 1);
    assert.equal(h.calls.length, 2);
    assert.equal(h.calls[0].options.credentials, 'omit');
    assert.match(h.calls[0].options.headers.Authorization, /session-secret/);
    assert(h.all().some(e => e.tag === 'h3' && e.textContent === '<img src=x onerror=alert(1)>'));
    const button = h.all().find(e => e.dataset.accountHubBell), panel = h.all().find(e => e.id === 'account-hub-inbox');
    button.onclick(); assert.equal(panel.hidden, false); assert.equal(h.focused, panel);
    panel.events.keydown({ key: 'Escape', preventDefault() {} }); assert.equal(panel.hidden, true); assert.equal(h.focused, button);
});
test('marked 403 pauses polling, clears inbox and links to 2FA without rewriting status', async () => {
    const h = harness({ status: 403, blocked: true }); await settle();
    h.all().find(e => e.dataset.accountHubBell).onclick(); await settle();
    assert.equal(h.calls.length, 1); assert.equal(h.timers.length, 0);
    assert(h.all().some(e => e.tag === 'a' && e.href.endsWith('/TwoFactorAuth/Login')));
    assert(!h.all().some(e => e.tag === 'h3'));
});
test('unmarked 401 does not become a 2FA challenge', async () => {
    const h = harness({ status: 401 }); await settle();
    assert(!h.all().some(e => e.textContent.includes('Complete 2FA'))); assert.equal(h.timers.length, 0);
});
test('server errors back off instead of tight polling', async () => {
    const h = harness({ status: 503 }); await settle(); assert.equal(h.timers[0].ms, 60000);
    h.all().find(e => e.dataset.accountHubBell).onclick(); await settle();
    assert(h.all().some(e => e.textContent === 'Could not refresh notifications.'));
    assert(!h.all().some(e => e.textContent === 'You’re all caught up'));
    const retry = h.all().find(e => e.tag === 'button' && e.textContent === 'Try again');
    const previous = h.calls.length;
    retry.onclick(); retry.onclick();
    assert.equal(h.calls.length, previous + 1);
    await settle();
});
for (const page of ['#/login', '#/challenge', '/TwoFactorAuth/Setup', '/AccountHub/invite#secret', '/AccountHub/reset#secret', '/AccountHub/linktoken#secret']) {
    test('does not run on secret/auth page ' + page, async () => {
        const h = harness({ href: 'https://example.test/' + page }); await settle();
        assert.equal(h.calls.length, 0); assert.equal(h.all().filter(e => e.dataset.accountHubBell).length, 0);
    });
}
test('hidden pages do not poll', async () => { const h = harness({ hidden: true }); await settle(); assert.equal(h.calls.length, 0); });
test('an existing bell keeps polling when playback temporarily hides the native header', async () => {
    const h = harness(); await settle(); const before = h.calls.length;
    const header = h.all().find(element => element.tag === 'header'); header.children.at(-1).getClientRects = () => [];
    h.listeners.focus(); await settle(); assert.equal(h.calls.length, before + 2);
});
test('episode-specific preference saves do not replace unrelated or global choices', async () => {
    const global = { source: '*', type: '*', channel: 'in-app', enabled: true };
    const h = harness({ preferences: [global] }); await settle();
    h.all().find(e => e.attrs['aria-label'] === 'Notification settings').onclick();
    await settle();
    const control = h.all().find(e => e.tag === 'button' && e.attrs['aria-label'] === 'New episodes');
    assert(control); await control.onclick(); await settle();
    const write = h.calls.find(c => c.options.method === 'PUT'); assert(write);
    assert(write.url.endsWith('/preferences/rule'));
    assert.deepEqual(JSON.parse(write.options.body), { source: 'notifications', type: 'library.episode.added', channel: 'in-app', enabled: false });
});
test('opening refreshes silently, outside clicks dismiss and settings stay in the same panel', async () => {
    const h = harness(); await settle();
    const bell = h.all().find(e => e.dataset.accountHubBell);
    const panel = h.all().find(e => e.id === 'account-hub-inbox');
    bell.onclick(); await settle();
    assert(h.calls.length >= 4);
    assert(!h.all().some(e => e.tag === 'button' && e.textContent === 'Refresh'));
    h.all().find(e => e.attrs['aria-label'] === 'Notification settings').onclick();
    assert(h.all().some(e => e.tag === 'h2' && e.textContent === 'Notification settings'));
    assert.equal(h.focused.getAttribute('aria-label'), 'Back to notifications');
    h.focused.onclick();
    assert.equal(h.focused.getAttribute('aria-label'), 'Notification settings');
    h.all().find(e => e.attrs['aria-label'] === 'Close notifications').onclick();
    assert.equal(panel.hidden, true); assert.equal(h.focused, bell);
    bell.onclick();
    h.listeners.pointerdown({ target: {} });
    assert.equal(panel.hidden, true);
});
test('permission-filtered short pages can still navigate to older notifications', async () => {
    const h = harness({ hasMore: true }); await settle();
    const older = h.all().find(e => e.tag === 'button' && e.textContent === 'Older notifications'); assert.equal(older.disabled, false);
    older.onclick(); await settle(); assert(h.calls.some(c => c.url.includes('skip=100')));
});
test('incremental pages append without duplicates and refresh removes revoked older rows', async () => {
    let revoked = false;
    const first = { id: 'first', event: { title: 'First', body: 'Summary', details: 'More information' } };
    const older = { id: 'older', event: { title: 'Admin-only older row', body: 'Private' } };
    const h = harness({ inbox: skip => ({ notifications: skip === 0 ? [first] : revoked ? [] : [first, older], hasMore: skip === 0 }) }); await settle();
    h.all().find(e => e.tag === 'button' && e.textContent === 'Older notifications').onclick(); await settle();
    assert.equal(h.all().filter(e => e.tag === 'h3' && e.textContent === 'First').length, 1);
    assert(h.all().some(e => e.tag === 'h3' && e.textContent === 'Admin-only older row'));
    revoked = true; h.listeners.focus(); await settle();
    assert(!h.all().some(e => e.tag === 'h3' && e.textContent === 'Admin-only older row'));
});
test('native item links resolve from the server BaseUrl, not a nested web/web path', async () => {
    const h = harness({ noticeLink: 'web/index.html#/details?id=disposable-item' }); await settle();
    assert.equal(h.all().find(e => e.tag === 'a' && e.className === 'notificationMain').href, 'https://example.test/jellyfin/web/index.html#/details?id=disposable-item');
});
test('primary and distinct secondary destinations share one read attempt across refreshes', async () => {
    const row={id:'one',event:{title:'Movie added',body:'A new film',link:'#/details?id=movie',actions:[
        {label:'View movie',link:'#/details?id=movie'},{label:'Browse library',link:'#/library'},
        {label:'Invalid link',link:'javascript:void(0)'}]}};
    const h=harness({inbox:()=>({notifications:[row]})});await settle();
    const link=()=>h.all().find(e=>e.tag==='a'&&e.className==='notificationMain');
    const secondary=()=>h.all().filter(e=>e.tag==='a'&&e.className?.includes('notificationAction'));
    assert.equal(link().href,'#/details?id=movie');assert.equal(secondary().length,1);assert.equal(secondary()[0].href,'#/library');
    assert.equal(h.calls.filter(c=>c.options.method==='POST').length,0);
    const click = element => element.onclick({ button: 0, currentTarget: element });
    click(link()); click(secondary()[0]); await settle();
    click(link()); await settle();
    assert.equal(h.calls.filter(c=>c.options.method==='POST'&&c.url.endsWith('/one/read')).length,1);
});
test('a mouse or pen click on card artwork stays with its native link instead of being captured as a swipe',async()=>{
    const {surface,send,actions}=await swipeFixture({noticeLink:'#/details?id=movie'});
    let captured=0;surface.setPointerCapture=()=>captured++;
    const artwork={closest:selector=>selector.split(',').some(part=>part.trim()==='a')?{}:null};
    for(const pointerType of ['mouse','pen']){
        send('pointerdown',100,100,{pointerType,target:artwork});
        send('pointerup',100,100,{pointerType,target:artwork});
    }
    assert.equal(captured,0);assert.equal(actions.hidden,true);
    send('pointerdown',100,100,{pointerType:'mouse'});
    send('pointermove',170,100,{pointerType:'mouse'});
    assert.equal(captured,1,'Non-link card area still supports drag gestures');
});
test('muting a notification type announces the confirmed scope and refreshes the inbox without sending a duplicate write',async()=>{
    let release;const saveGate=new Promise(resolve=>release=resolve);
    const {h}=await swipeFixture({saveGate,inbox:()=>({notifications:[{id:'one',event:{title:'A notice',body:'Text',source:'notifications',type:'library.movie.added'}}]})});
    const action=h.all().find(el=>el.dataset.notificationMenuAction==='mute-type');
    const feedback=()=>h.all().find(el=>el.className==='notificationPreferenceFeedback').textContent;
    const pending=action.onclick();await action.onclick();assert.equal(feedback(),'Saving inbox preference…');
    const writes=h.calls.filter(call=>call.options.method==='PUT');
    assert.equal(writes.length,1);assert.deepEqual(JSON.parse(writes[0].options.body),{source:'notifications',type:'library.movie.added',channel:'in-app',enabled:false});
    const reads=h.calls.filter(call=>call.url.includes('/notifications?')).length;
    release();await pending;await settle();
    assert.equal(feedback(), 'Category muted');
    assert(h.calls.filter(call=>call.url.includes('/notifications?')).length>reads);
});
