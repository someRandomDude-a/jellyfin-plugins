/* Account Hub hosted-web adapter. Load once inside Jellyfin's authenticated web context. */
(() => {
    'use strict';
    if (window.__accountHubBellV1) return;
    window.__accountHubBellV1 = true;
    let button, panel, timer, etag, rows = [], hasMore = false, paused = false, delay = 30000, identity, sessionToken, generation = 0, inFlight = false, skip = 0, settingsView = false, unreadCount = 0;
    const forbidden = () => /login|challenge|twofactorauth|invite|reset|linktoken/i.test(location.href);
    const client = () => window.ApiClient;
    const apiPrefix = document.querySelector('[data-notifications-bootstrap]')?.dataset.notificationsApi || 'AccountHub/api/v1/';
    const expanded = new Set(), openGroups = new Set(); let moreObserver, moreSentinel, loadMoreRequested = false;
    let historyView=false,blockedView=false;
    let historySearch = '', searchDraft = '', inboxQuery = 0;
    let readAllPending=false,readAllNotice='',preferenceNotice='',preferenceWrite;
    let inboxState = 'loading', inboxAccess = null, inboxScroll = 0, settingsTarget;
    const pendingReads = new Map(), confirmedReads = new Set(), scrollReadAttempts = new Set();
    const pendingInboxActions = new Map();
    const inboxUndoDelay = 5000;
    const historyUndoDelay = 500;
    const sourceNames = { 'account-hub': 'Accounts & invitations', notifications: 'Library updates',
        'deletion-queue': 'Media removal requests', 'private-syncplay': 'Watch parties',
        'discord-bridge': 'Discord bot', 'jellyfin-security': 'Account security' };
    const sourceName = source => Object.hasOwn(sourceNames, source) ? sourceNames[source] : source;
    let liveSocket,liveTimer,liveConnecting=false,liveDirty=false,liveBackoff=1000;
    const mediaImages=new Map();let wantedImages=new Set(),imageActive=0;const imageWait=[];
    async function imagePermit(signal){
        if(signal.aborted)throw Error('Image cancelled');
        if(imageActive>=4){await new Promise((resolve,reject)=>{const waiting={resolve:()=>{signal.removeEventListener('abort',cancel);resolve();}};const cancel=()=>{const index=imageWait.indexOf(waiting);if(index>=0)imageWait.splice(index,1);reject(Error('Image cancelled'));};signal.addEventListener('abort',cancel,{once:true});imageWait.push(waiting);});return;}
        imageActive++;
    }
    function releaseImage(){const next=imageWait.shift();if(next)next.resolve();else imageActive--;}
    async function boundedImage(response){
        const type=response.headers.get('Content-Type')||'';
        if(!response.ok||!/^image\/(png|jpeg|webp|avif)(;|$)/i.test(type)||!response.body?.getReader)throw Error('Image unavailable');
        const declared=Number(response.headers.get('Content-Length'));if(Number.isFinite(declared)&&declared>524288)throw Error('Image too large');
        const reader=response.body.getReader(),chunks=[];let size=0;
        try{for(;;){const {done,value}=await reader.read();if(done)break;size+=value.byteLength;if(size>524288){await reader.cancel();throw Error('Image too large');}chunks.push(value);}}
        finally{reader.releaseLock();}
        return new Blob(chunks,{type});
    }
    let pushScope;
    let deviceConfig,deviceJob,refreshDevicePanel,devicePrompt,cleanupTimer,cleanupJob,deviceCleanup=Promise.resolve();const deviceMemory=new Map(),cleanupAttempts=new Map();
    const deviceKey=()=> 'jellyfin.push.choice:'+identity;
    function deviceChoice(value){const key=deviceKey();if(value!==undefined){deviceMemory.set(key,value);try{window.localStorage?.setItem(key,value);}catch{}return value;}try{return window.localStorage?window.localStorage.getItem(key)||deviceMemory.get(key):deviceMemory.get(key)||'off';}catch{return deviceMemory.get(key)||'off';}}
    const deviceSupported=()=>window.isSecureContext&&window.navigator?.serviceWorker&&window.PushManager&&window.Notification;
    function pendingDeviceCleanup(value){const key=deviceKey()+':cleanup:v1';if(value!==undefined){deviceMemory.set(key,value);try{window.localStorage?.setItem(key,value);}catch{}return value;}let saved;try{saved=window.localStorage?.getItem(key);}catch{}saved=saved||deviceMemory.get(key)||'';return saved==='local'||/^[a-f0-9]{64}$/.test(saved)?saved:'';}
    function cleanupTiming(value){const key=deviceKey()+':cleanup-schedule:v1';if(value){deviceMemory.set(key,JSON.stringify(value));try{window.localStorage?.setItem(key,JSON.stringify(value));}catch{}return value;}let raw;try{raw=window.localStorage?.getItem(key);}catch{}try{const saved=JSON.parse(raw||deviceMemory.get(key)||'null');if(saved&&Number.isInteger(saved.attempts)&&saved.attempts>=0&&saved.attempts<=3&&Number.isFinite(saved.nextAt)&&saved.nextAt>=0&&saved.nextAt<=Date.now()+86400000)return saved;}catch{}return{attempts:0,nextAt:0};}
    function scheduleDeviceCleanup(){
        if(!pendingDeviceCleanup()||cleanupTimer||cleanupJob||cleanupAttempts.has(identity)||!deviceSupported()||!client()?.accessToken?.()||forbidden()||paused)return;
        const account=identity,user=client().getCurrentUserId(),token=client().accessToken(),started=generation;
        const valid=()=>account===identity&&user===client().getCurrentUserId()&&token===client().accessToken()&&started===generation&&!forbidden()&&!paused;
        const timing=cleanupTiming();
        cleanupTimer=setTimeout(()=>{if(!valid())return;cleanupTimer=null;
            const attempts=timing.attempts+1,cooldown=attempts>=3?900000:2000*2**attempts;
            // Persist the next budget before I/O, so reloads cannot reset a burst.
            cleanupTiming({attempts:attempts>=3?0:attempts,nextAt:Date.now()+cooldown+Math.floor(Math.random()*1000)});
            cleanupJob=disableDevicePush(valid).catch(error=>{if(valid()&&Number.isFinite(error.retryAfter)){const next=cleanupTiming();cleanupTiming({...next,nextAt:Math.max(next.nextAt,Date.now()+error.retryAfter)});}}).finally(()=>{cleanupJob=null;if(valid()){if(!pendingDeviceCleanup())cleanupTiming({attempts:0,nextAt:0});refreshDevicePanel?.();}scheduleDeviceCleanup();});
        },Math.max(1000,timing.nextAt-Date.now()));
    }
    function disableDevicePush(valid=()=>true){
        if(!valid())return Promise.resolve();const account=identity,running=cleanupAttempts.get(account);if(running)return running;
        const operation=performDevicePushCleanup(valid).finally(()=>{if(cleanupAttempts.get(account)===operation)cleanupAttempts.delete(account);scheduleDeviceCleanup();});cleanupAttempts.set(account,operation);return operation;
    }
    async function performDevicePushCleanup(valid) {
        if(!valid())return;deviceChoice('off');devicePrompt?.remove();devicePrompt=null;
        const account=identity,token=client().accessToken(),current=()=>valid()&&account===identity&&token===client().accessToken();
        const scope=new URL('./',url('notifications/push/sw.js')).href;
        const registration=await window.navigator?.serviceWorker?.getRegistration(scope);
        if(!current())return;
        const subscription=registration?.scope===scope?await registration.pushManager.getSubscription():null;
        if(!current())return;
        let hash=pendingDeviceCleanup();
        if(subscription){hash=[...new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(subscription.endpoint)))].map(v=>v.toString(16).padStart(2,'0')).join('');if(!current())return;pendingDeviceCleanup(hash);}
        let serverFailed=false,localFailed=false,serverError;
        // Never let a failed server request skip local revocation. Do not touch a
        // registration now owned by a subsequently selected account.
        if(!current())return;
        try{if(subscription&&await subscription.unsubscribe()===false&&await registration.pushManager.getSubscription())localFailed=true;}catch{localFailed=true;}
        if(!current())return;
        try{if(!localFailed&&registration?.scope===scope&&await registration.unregister()===false){const remaining=await window.navigator.serviceWorker.getRegistration(scope);if(remaining?.scope===scope)localFailed=true;}}catch{localFailed=true;}
        if(!current())return;
        if(/^[a-f0-9]{64}$/.test(hash)){const controller=new AbortController(),deadline=setTimeout(()=>controller.abort(),15000);try{await request('notifications/push/'+hash,'DELETE',undefined,{},controller.signal);if(current())pendingDeviceCleanup('');}catch(error){serverFailed=true;serverError=error;}finally{clearTimeout(deadline);}}
        if(current()&&Number.isFinite(serverError?.retryAfter)){const next=cleanupTiming();cleanupTiming({...next,nextAt:Math.max(next.nextAt,Date.now()+serverError.retryAfter)});}
        if(localFailed){if(current()&&!pendingDeviceCleanup())pendingDeviceCleanup('local');const error=Error('Finishing device cleanup automatically.');error.retryAfter=serverError?.retryAfter;throw error;}
        if(current()&&!serverFailed)pendingDeviceCleanup('');
        if(serverFailed){const error=Error('Push is off. Finishing server cleanup automatically.');error.retryAfter=serverError?.retryAfter;throw error;}
        if(current())refreshDevicePanel?.();
    }
    function firstVisitPushChoice() {
        if(!deviceSupported()||!deviceConfig?.enabled||devicePrompt||deviceJob||deviceChoice()==='off'||forbidden()||pendingDeviceCleanup())return;
        const account=identity,token=client().accessToken(),valid=()=>account===identity&&token===client().accessToken()&&!forbidden();
        if(window.Notification.permission==='denied'){void disableDevicePush(valid).catch(()=>scheduleDeviceCleanup());return;}
        if(window.Notification.permission==='granted'){applyDeviceDefault();return;}
        const prompt = element('aside');
        prompt.className = 'dialog paperList notificationToast accountHubPushPrompt';
        prompt.setAttribute('aria-label', 'Web push');
        const heading = element('div'); heading.className = 'notificationToastHeading';
        heading.append(element('h2', 'Enable web push?'));
        const allow = element('button', 'Allow web push'), later = element('button', 'Not now');
        allow.className = 'emby-button raised'; later.className = 'emby-button button-flat';
        const actions = element('div'); actions.className = 'notificationQuickActions'; actions.append(allow, later);
        const dismiss = () => { prompt.remove(); if (devicePrompt === prompt) devicePrompt = null; };
        later.onclick = () => { if (valid()) deviceChoice('off'); dismiss(); };
        allow.onclick = () => {
            if (!valid() || deviceJob) return;
            deviceChoice('on');
            allow.disabled = later.disabled = true;
            deviceJob = enrollDevice(deviceConfig, valid, true)
                .catch(() => { if (valid()) { deviceChoice('off'); scheduleDeviceCleanup(); } })
                .finally(() => { deviceJob = null; dismiss(); if (valid()) refreshDevicePanel?.(); });
        };
        prompt.append(heading, element('p', deviceConfig.consentMessage || 'Get notifications from Jellyfin on this device.'),
            element('p', 'Titles and artwork may appear on your lock screen.'), actions);
        document.body.append(prompt);devicePrompt=prompt;
    }
    async function enrollDevice(config,valid,ask){
        if(pendingDeviceCleanup()){scheduleDeviceCleanup();throw Error('Finishing device cleanup automatically.');}
        // Keep this before the first await: permission prompts require a gesture.
        const permission=ask&&window.Notification.permission!=='denied'?window.Notification.requestPermission():Promise.resolve(window.Notification.permission);
        if(await permission!=='granted'){if(valid())deviceChoice('off');throw Error('Allow notifications in the browser’s site settings, then turn this switch on again.');}
        await deviceCleanup;if(!valid()||deviceChoice()==='off')return false;
        const worker=url('notifications/push/sw.js'),scope=new URL('./',worker).href;pushScope=scope;
        const registration=await window.navigator.serviceWorker.register(worker,{scope});
        const pending=registration.installing||registration.waiting;
        if(!registration.active&&pending)await new Promise((resolve,reject)=>{const timer=setTimeout(()=>reject(Error('Worker activation timed out.')),10000);const check=()=>{if(pending.state==='activated'){clearTimeout(timer);resolve();}else if(pending.state==='redundant'){clearTimeout(timer);reject(Error('Worker activation failed.'));}};pending.addEventListener('statechange',check);check();});
        if(!valid()||deviceChoice()==='off')return false;
        const bytes=Uint8Array.from(atob(config.publicKey.replace(/-/g,'+').replace(/_/g,'/')+'='.repeat((4-config.publicKey.length%4)%4)),c=>c.charCodeAt(0));
        const subscription=await registration.pushManager.getSubscription()||await registration.pushManager.subscribe({userVisibleOnly:true,applicationServerKey:bytes});
        if(!valid()||deviceChoice()==='off'){await subscription.unsubscribe();return false;}
        const value=subscription.toJSON();try{await request('notifications/push','POST',{endpoint:value.endpoint,p256dh:value.keys.p256dh,auth:value.keys.auth});}catch(error){const hash=[...new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(subscription.endpoint)))].map(v=>v.toString(16).padStart(2,'0')).join('');if(valid())pendingDeviceCleanup(hash);await subscription.unsubscribe();throw error;}
        if(!valid()||deviceChoice()==='off'){await subscription.unsubscribe();if(valid()){const hash=[...new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(subscription.endpoint)))].map(v=>v.toString(16).padStart(2,'0')).join('');await request('notifications/push/'+hash,'DELETE');}return false;}
        return true;
    }
    function applyDeviceDefault(gesture=false){
        if(!deviceSupported()||!deviceConfig?.enabled||deviceJob||deviceChoice()==='off'||!(deviceChoice()==='on'||deviceConfig.defaultOn))return;
        if(window.Notification.permission==='denied'||window.Notification.permission!=='granted'&&(!gesture||deviceChoice()!=='on'))return;
        const started=generation,token=client().accessToken(),valid=()=>started===generation&&token===client().accessToken()&&!forbidden();
        deviceJob=enrollDevice(deviceConfig,valid,window.Notification.permission!=='granted').catch(()=>{}).finally(()=>{deviceJob=null;refreshDevicePanel?.();});
    }
    let localRows = [], localSequence = 0, settingsElement, toast, toastTimer;
    const toasted = new Set();
    const url = path => client().getUrl(apiPrefix + path);
    const pushId=value=>typeof value==='string'&&/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i.test(value)&&value!=='00000000-0000-0000-0000-000000000000'?value.toLowerCase():null;
    let pushIntent,focusedId,focusedRow,focusPending=false,focusNotice='',pushSequence=0;
    const pushKey=()=> 'jellyfin.notification.open:'+new URL(client()?.getUrl?.('web/index.html')||'index.html',location.href).href.split(/[?#]/)[0];
    function queuePush(value){
        const id=value==='open'?'open':pushId(value);if(!id)return;
        pushIntent={id,expires:Date.now()+300000};pushSequence++;focusedId=focusedRow=null;focusNotice='';
        try{window.sessionStorage?.setItem(pushKey(),JSON.stringify(pushIntent));}catch{}
        if(inFlight)liveDirty=true;else void poll();
    }
    function takePush(){
        if(!pushIntent)try{const saved=JSON.parse(window.sessionStorage?.getItem(pushKey())||'null');if(saved&&(saved.id==='open'||pushId(saved.id))&&saved.expires>Date.now()&&saved.expires<=Date.now()+300000)pushIntent=saved;}catch{}
        if(!pushIntent)return null;
        const result=pushIntent;pushIntent=null;try{window.sessionStorage?.removeItem(pushKey());}catch{}
        return result.expires>Date.now()?result:null;
    }
    function openInbox(){
        if(!panel||!button)return;panel.hidden=false;settingsView=false;button.setAttribute('aria-expanded','true');toast?.remove();clearTimeout(toastTimer);
        positionInbox();
        panel.focus({ preventScroll: true });
    }
    function positionInbox() {
        if (!panel || panel.hidden) return;
        const top = button.getBoundingClientRect().bottom + 8;
        panel.style.setProperty('--notification-top', Math.max(8, Math.min(top, innerHeight - 240)) + 'px');
    }
    const element = (tag, text) => { const e = document.createElement(tag); if (tag === 'button') { e.className = 'emby-button raised'; e.setAttribute('is', 'emby-button'); e.type = 'button'; } if (text) e.textContent = text; return e; };
    function icon(name) {
        const symbol = element('span', name);
        symbol.className = 'material-icons';
        symbol.setAttribute('aria-hidden', 'true');
        return symbol;
    }
    function headerButton(symbol, label, action, name) {
        const control = element('button');
        control.className = 'paper-icon-button-light';
        control.setAttribute('aria-label', label);
        control.title = label;
        control.dataset.notificationControl = name;
        control.append(icon(symbol));
        control.onclick = action;
        return control;
    }
    function inboxHeader(title, ...controls) {
        const header = element('div'), heading = element('h2', title), titleRow = element('div');
        header.className = 'notificationHeader';
        heading.id = 'notification-inbox-title';
        titleRow.className = 'notificationTitleRow';
        titleRow.append(heading, ...controls, headerButton('close', 'Close notifications', () => close(), 'close'));
        header.append(titleRow);
        panel.setAttribute('aria-labelledby', heading.id);
        return header;
    }
    function inboxBody(header) {
        const body = element('div');
        body.className = 'notificationBody';
        const nextView = settingsView ? 'settings' : 'inbox';
        if (panel.dataset.notificationSurface && panel.dataset.notificationSurface !== nextView && !panel.hidden)
            body.classList.add('notificationViewEnter');
        panel.dataset.notificationSurface = nextView;
        panel.replaceChildren(header, body);
        return body;
    }
    function clear(clearLocal = false) {
        scrollReadAttempts.clear();
        clearTimeout(cleanupTimer);cleanupTimer=null;
        if(clearLocal){deviceConfig=null;if(pushScope){const scope=pushScope;pushScope=null;deviceCleanup=deviceCleanup.then(()=>window.navigator?.serviceWorker?.getRegistration(scope)).then(async registration=>{if(registration?.scope!==scope)return;const subscription=await registration.pushManager.getSubscription();await subscription?.unsubscribe();await registration.unregister();}).catch(()=>{});}}
        if (clearLocal) localRows = [];
        if (clearLocal) { pendingReads.clear(); confirmedReads.clear(); readAllPending=false; readAllNotice=''; preferenceNotice='';preferenceWrite=undefined; }
        clearTimeout(timer); timer = null; etag = undefined; rows = [];
        generation++; skip = 0; hasMore = false; unreadCount = 0; settingsView = false;
        for (const action of pendingInboxActions.values()) clearTimeout(action.timer);
        pendingInboxActions.clear();
        clearTimeout(liveTimer);liveTimer=null;const previousSocket=liveSocket;liveSocket=null;previousSocket?.close();liveConnecting=false;liveDirty=false;
        historyView=false;blockedView=false;historySearch=searchDraft='';inboxQuery++;
        inboxState = 'loading'; inboxAccess = null; inboxScroll = 0;
        expanded.clear(); openGroups.clear(); moreObserver?.disconnect(); loadMoreRequested = false;
        for(const image of mediaImages.values()){image.abort?.abort();if(image.url)window.URL?.revokeObjectURL(image.url);}mediaImages.clear();
        settingsElement = null;
        settingsTarget = null;
        focusedId=focusedRow=null;focusPending=false;focusNotice='';
        refreshDevicePanel=null;
        devicePrompt?.remove();devicePrompt=null;
        toast?.remove(); toast = null; clearTimeout(toastTimer); if (clearLocal) toasted.clear();
        button?.remove(); panel?.remove(); button = panel = null;
    }
    async function request(path, method = 'GET', body, headers = {}, signal) {
        const started = generation;
        const startedToken = client().accessToken();
        const response = await fetch(url(path), {
            method, credentials: 'omit', cache: 'no-store', signal,
            keepalive: method === 'POST' && path.split('?')[0].endsWith('/read'),
            headers: { Authorization: 'MediaBrowser Token="' + client().accessToken() + '"',
                'Content-Type': 'application/json', ...headers }, body: body === undefined ? undefined : JSON.stringify(body)
        });
        if (response.status === 304) return { unchanged: true };
        const json = await response.json().catch(() => ({}));
        if (started !== generation || startedToken !== client().accessToken()) throw new Error('stale_session');
        if ((response.status === 401 || response.status === 403) && json.twoFactorRequired === true) {
            paused = true; rows = []; etag = undefined; inboxAccess = 'proof'; renderAccessNotice();
            button.textContent = 'Complete 2FA'; button.setAttribute('aria-label', 'Complete 2FA to see notifications');
            throw new Error('two_factor_required');
        }
        if (!response.ok || json.ok !== true) {
            if (response.status === 401 || response.status === 403) { rows = []; etag = undefined; paused = true; inboxAccess = 'denied'; renderAccessNotice(); }
            const id=json.error?.errorId||json.errorId||response.headers?.get?.('X-Suite-Error-Id');
            const body = panel?.querySelector('.notificationBody');
            if(body&&!panel.hidden&&typeof id==='string'&&/^[a-f0-9-]{36}$/i.test(id)){const status=body.querySelector('.notificationErrorStatus')||element('p');status.className='notificationErrorStatus';status.setAttribute('role','status');status.textContent='Unable to complete the notification request. Error ID: '+id;body.append(status);}
            const error=new Error('request_failed');error.status=response.status;const retry=response.headers?.get?.('Retry-After');if(retry){const seconds=Number(retry),ms=Number.isFinite(seconds)?seconds*1000:Date.parse(retry)-Date.now();if(Number.isFinite(ms)&&ms>=0)error.retryAfter=Math.min(ms,86400000);}throw error;
        }
        return { ...json.data, etag: response.headers.get('ETag') };
    }
    function closeMenus(){for(const options of panel?.querySelectorAll?.('.notificationOptions[open]')||[]){options.open=false;options.querySelector('.notificationOptionsMenu')?.hidePopover?.();}}
    function resetInboxPage() {
        inboxQuery++;
        skip=0;hasMore=false;loadMoreRequested=false;rows=[];etag=undefined;
        expanded.clear();openGroups.clear();
        moreObserver?.disconnect();
        inboxState='loading';
    }
    function close(restoreFocus = true) {
        closeMenus();if (panel) panel.hidden = true; settingsView = false;settingsTarget=null;focusedId=focusedRow=null;focusPending=false;focusNotice='';
        button?.setAttribute('aria-expanded', 'false');
        if (historyView || blockedView || skip > 0 || loadMoreRequested) {
            historyView=blockedView=false;historySearch=searchDraft='';
            resetInboxPage();
            refreshInbox();
        }
        if (restoreFocus) button?.focus();
    }
    function refreshInbox() { etag=undefined;if(inFlight)liveDirty=true;else void poll(); }
    const readKey = row => JSON.stringify([row.id, row.event.eventId]);
    const rowAction = (row, action) => 'notifications/' + encodeURIComponent(row.id) + '/' + action +
        (row.event.eventId ? '?eventId=' + encodeURIComponent(row.event.eventId) : '');
    function markRead(row, { explicit = false } = {}) {
        if ((!explicit && (blockedView || pendingInboxActions.has(readKey(row)))) || row.dismissed || row.read || sessionToken !== client()?.accessToken?.()) return Promise.resolve();
        if (row.local) { row.read = true; if (!explicit) render(); paintCount(unreadCount); return Promise.resolve(); }
        const key = readKey(row);
        if (confirmedReads.has(key)) return Promise.resolve();
        if (pendingReads.has(key)) return pendingReads.get(key);
        const account = identity, token = sessionToken;
        const operation = request(rowAction(row, 'read'), 'POST').then(() => {
            if (account !== identity || token !== client()?.accessToken?.()) return;
            row.read = true;
            confirmedReads.add(key);
            if (confirmedReads.size > 1000) confirmedReads.delete(confirmedReads.values().next().value);
            for (const current of [...rows, ...(focusedRow ? [focusedRow] : [])]) if (readKey(current) === key) current.read = true;
            const card = [...(panel?.querySelectorAll('section[data-notification-id]') || [])].find(item => item.dataset.notificationId === row.id && item.dataset.eventId === row.event.eventId);
            if (card) {
                card.dataset.unread = 'false';
                const state = card.querySelector('.notificationReadState'), link = card.querySelector('.notificationMain');
                if (state) state.textContent = 'Read';
                if (link?.getAttribute('aria-label')) link.setAttribute('aria-label', link.getAttribute('aria-label').replace(/ \(unread\)$/, ''));
            }
        }).finally(() => {
            if (pendingReads.get(key) === operation) pendingReads.delete(key);
            if (!explicit && !pendingReads.size && account === identity && token === client()?.accessToken?.()) refreshInbox();
        });
        pendingReads.set(key, operation);
        return operation;
    }
    function markOpened(row) {
        void markRead(row).catch(() => {});
    }
    function readVisibleCards(body, cards, movement) {
        if (!body.isConnected || panel.hidden || settingsView || historyView || blockedView || document.hidden ||
            inboxState !== 'ready' || readAllPending || sessionToken !== client()?.accessToken?.()) return;
        const top = body.getBoundingClientRect().top + body.clientTop;
        const bottom = top + body.clientHeight;
        for (const { row, main, group } of cards) {
            if (pendingReads.size >= 4) break;
            if (!main.isConnected || row.read || group && !group.open) continue;
            const key = readKey(row);
            if (scrollReadAttempts.has(key) || pendingReads.has(key)) continue;
            const bounds = main.getBoundingClientRect();
            // Include cards that were fully visible immediately before this scroll.
            const fits = offset => bounds.top + offset >= top - 1 && bounds.bottom + offset <= bottom + 1;
            if (bounds.height <= 0 || !fits(0) && !fits(movement)) continue;
            scrollReadAttempts.add(key);
            if (scrollReadAttempts.size > 1000) scrollReadAttempts.delete(scrollReadAttempts.values().next().value);
            markOpened(row);
        }
    }
    function resolveLink(link) {
        // The server owns the external host allowlist. Also reject malformed
        // destinations here, including synthetic/local rows that bypass intake.
        if (typeof link !== 'string' || !link || link.length > 1024 || /[\u0000-\u0020\u007f\\%]|token|redirect/i.test(link)) return null;
        if (link.startsWith('#/')) return link;
        if (link.startsWith('web/index.html#/')) return client().getUrl(link);
        try { const url = new URL(link); if (url.protocol === 'https:' && !url.username && !url.password) return url.href; } catch {}
        return null;
    }
    function openLink(row, event) {
        markOpened(row);
        if (event.button === 0 && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey &&
            event.currentTarget.href === location.href) {
            window.dispatchEvent(new Event('suite-notification-reopen'));
        }
    }
    const isLibraryAddition = event => ['notifications', 'account-hub'].includes(event.source) &&
        ['library.movie.added', 'library.episode.added'].includes(event.type);
    function cardCopy(event) {
        const title = event.title;
        let body = event.body || '', details = event.details || '';
        if (body.trim() === title.trim()) body = '';
        if (details.trim() === title.trim() || details.trim() === body.trim()) details = '';
        return { title, body, details };
    }
    const isInvitationRequest = event => event.source === 'account-hub' && event.type === 'account.invite.requested';
    const isInvitationLink = event => event.source === 'account-hub' && event.type === 'account.invite.link';
    function invitationDetails(text) {
        const labels = new Map([['Created by', 'Requested by'], ['Requested by', 'Requested by'], ['Maximum uses', 'Signups'],
            ['Signups', 'Signups'], ['Expires', 'Expires'], ['Permission template', 'Access template'], ['Access template', 'Access template']]);
        const list = element('dl'); list.className = 'notificationInvitationDetails';
        for (const line of text.split('\n')) {
            const separator = line.indexOf(': ');
            const label = labels.get(line.slice(0, separator));
            if (separator < 0 || !label) continue;
            list.append(element('dt', label), element('dd', line.slice(separator + 2)));
        }
        return list.childElementCount ? list : element('p', text);
    }
    function runCommand(row, command, event) {
        if (!command.interactive) return request('notifications/' + row.id + '/actions', 'POST', {
            id: command.id, commandId: crypto.randomUUID(), revision: command.revision, snapshot: command.snapshot
        }).then(() => true);
        if (!event?.currentTarget) return Promise.resolve(false);
        const opener = event.currentTarget, rect = opener.getBoundingClientRect();
        const anchor = { opener, fallback: button, x: event.detail ? event.clientX : rect.left, y: event.detail ? event.clientY : rect.bottom };
        let handled;
        window.dispatchEvent(new CustomEvent('suite-notification-command', { detail: {
            source: row.event.source, type: row.event.type, eventId: row.event.eventId, notificationId: row.id,
            action: command.id, snapshot: command.snapshot,
            anchor, client: client(), respond: result => { handled ??= result; }
        } }));
        return handled || Promise.reject(Error('Open the notification to review this request.'));
    }
    function severityBadge(severity) {
        if (!['warning', 'error', 'critical'].includes(severity)) return null;
        const label = severity === 'warning' ? '⚠ Warning' : severity === 'critical' ? '! Critical' : '! Error';
        const badge = element('span', label);
        badge.className = 'notificationSeverity';
        badge.dataset.severity = severity;
        return badge;
    }
    function showToast() {
        if(historyView||blockedView)return;
        const recent = rows.filter(row => !row.read && !row.event.retroactive && row.event.importance === 'high' &&
            !toasted.has(readKey(row)) && Date.now() - new Date(row.event.occurredAt).getTime() < 120000);
        for (const row of recent) toasted.add(readKey(row));
        while (toasted.size > 1000) toasted.delete(toasted.values().next().value);
        const row = recent[0]; if (!row || !panel?.hidden || toast?.isConnected) return;
        clearTimeout(toastTimer);
        toast = element('aside'); toast.className = 'dialog paperList notificationToast'; toast.setAttribute('aria-label', 'Notification');
        const current = toast, heading = element('div');
        heading.className = 'notificationToastHeading';
        const copy = cardCopy(row.event);
        heading.append(element('strong', copy.title), headerButton('close', 'Close notification', () => {
            clearTimeout(toastTimer);
            current.remove();
            button?.focus({ preventScroll: true });
        }, 'toast-close'));
        const text = element('p', copy.body); text.hidden = !copy.body;
        toast.setAttribute('role', 'status');
        const actions = element('div'); actions.className = 'notificationQuickActions';
        const severity = severityBadge(row.event.severity);
        current.append(heading);
        if (severity) current.append(severity);
        current.append(text, actions);
        const destination = resolveLink(row.event.link);
        if(destination){const link=element('a','Open notification');link.className='emby-button button-flat notificationToastLink';link.href=destination;link.onclick=event=>openLink(row,event);actions.append(link);}
        else {const view=element('button','Open inbox');view.className='emby-button button-flat';view.onclick=()=>{markOpened(row);openInbox();render();};actions.append(view);}
        document.body.append(current);
        let hovered = false;
        const dismiss = (focus = document.activeElement) => {
            clearTimeout(toastTimer);
            if (!hovered && !current.contains(focus)) toastTimer = setTimeout(() => current.remove(), Math.min(10, row.event.layout?.toastSeconds || 6) * 1000);
        };
        current.addEventListener('pointerenter', () => { hovered = true; dismiss(); });
        current.addEventListener('pointerleave', () => { hovered = false; dismiss(); });
        current.addEventListener('focusin', () => clearTimeout(toastTimer));
        current.addEventListener('focusout', event => dismiss(event.relatedTarget));
        dismiss();
    }
    function timestamp(value) {
        const date = new Date(value);
        if (!Number.isFinite(date.getTime())) return { relative: 'Time unavailable', exact: 'Time unavailable', age: 0 };
        const seconds = (date.getTime() - Date.now()) / 1000, age = -seconds;
        let relative = 'Just now';
        if (Math.abs(seconds) >= 60) {
            const [unit, scale] = Math.abs(seconds) >= 86400 * 365 ? ['year', 86400 * 365] : Math.abs(seconds) >= 86400 * 30 ? ['month', 86400 * 30] : Math.abs(seconds) >= 86400 ? ['day', 86400] : Math.abs(seconds) >= 3600 ? ['hour', 3600] : ['minute', 60];
            relative = new Intl.RelativeTimeFormat(undefined, { numeric: 'auto' }).format(Math.round(seconds / scale), unit);
        }
        return { relative, exact: date.toLocaleString(), iso: date.toISOString(), age };
    }
    function renderAccessNotice() {
        const restore = panel.contains(document.activeElement) && !panel.hidden;
        const body = inboxBody(inboxHeader('Notifications'));
        if (inboxAccess === 'proof') {
            const link = element('a', 'Complete 2FA in Jellyfin Security');
            link.href = client().getUrl('TwoFactorAuth/Login');
            body.append(link);
        } else body.append(element('p', 'Notifications are unavailable for this session.'));
        if (restore) panel.focus({ preventScroll: true });
    }
    function render() {
        if (!panel) return;
        moreObserver?.disconnect(); moreObserver = null; moreSentinel = null;
        if (inboxAccess) { renderAccessNotice(); return; }
        if (settingsView) { if (!settingsElement?.isConnected) renderSettings(); return; }
        // Rebuild controls from the current authorized projection, but do not
        // dismiss a user's open menu just because a live invalidation arrived.
        const previousMenu=panel.querySelector?.('.notificationOptions[open]');
        const menuRow=previousMenu?.closest('[data-notification-id]')?.dataset.notificationId;
        const menuFocus=previousMenu?.contains(document.activeElement)?document.activeElement?.dataset?.notificationMenuAction:null;
        wantedImages=new Set();for(const image of mediaImages.values())image.targets.clear();
        const activeElement = document.activeElement;
        const focusedTab = activeElement?.dataset?.notificationView;
        const focusedControl = activeElement?.dataset?.notificationControl;
        const focusedSearch = activeElement?.dataset?.historySearchControl;
        const searchSelection = focusedSearch === 'input' ? [activeElement.selectionStart, activeElement.selectionEnd] : null;
        const focusedItem = activeElement?.closest?.('[data-notification-id]') ||
            activeElement?.closest?.('.notificationSwipeSlot')?.querySelector('section[data-notification-id]');
        const focusedHref = activeElement?.tagName === 'A' ? activeElement.href : null;
        const rowControl = activeElement?.dataset?.notificationRowControl;
        const previousBody = panel.querySelector('.notificationBody');
        const errorDetail = inboxState === 'error' ? previousBody?.querySelector('.notificationErrorStatus') : null;
        const scroll = settingsElement?.isConnected ? inboxScroll : previousBody?.scrollTop ?? 0;
        const settings = headerButton('settings', 'Notification settings', () => {
            inboxScroll = body.scrollTop;
            settingsTarget = null;
            settingsView = true;
            render();
        }, 'settings');
        settings.classList.add('notificationSettingsButton');
        const header = inboxHeader('Notifications', settings), body = inboxBody(header);
        const tabs=element('div');tabs.className='notificationViewTabs';tabs.setAttribute('role','tablist');tabs.setAttribute('aria-label','Notification views');
        const views=[['inbox','Inbox'],['history','History'],['blocked','Blocked']];
        const activeView=blockedView?'blocked':historyView?'history':'inbox', tabControls=[];
        body.id = 'notification-view'; body.setAttribute('role', 'tabpanel'); body.setAttribute('aria-labelledby', 'notification-tab-' + activeView); body.tabIndex = 0;
        for (const [view,label] of views) {
            const tab=element('button',label);tab.className='emby-button button-flat';tab.dataset.notificationView=view;
            tab.id = 'notification-tab-' + view; tab.setAttribute('aria-controls', body.id);
            tab.setAttribute('role','tab');tab.setAttribute('aria-selected',String(view===activeView));tab.tabIndex=view===activeView?0:-1;
            tab.onclick=()=>{
                if(view===activeView)return;
                focusedId=focusedRow=null;focusPending=false;focusNotice='';historyView=view==='history';blockedView=view==='blocked';
                historySearch=searchDraft='';
                resetInboxPage();
                body.scrollTop = 0;
                render();
                panel.querySelector('.notificationViewTabs')?.children[views.findIndex(([value]) => value === view)]?.focus({ preventScroll: true });
                void poll();
            };
            tabControls.push(tab);tabs.append(tab);
        }
        tabControls.forEach((tab,index)=>{tab.onkeydown=event=>{
            const next=event.key==='Home'?0:event.key==='End'?tabControls.length-1:event.key==='ArrowRight'?(index+1)%tabControls.length:event.key==='ArrowLeft'?(index+tabControls.length-1)%tabControls.length:null;
            if(next!==null){event.preventDefault();tabControls[next].onclick();}
        };});
        if(focusNotice){const status=element('p',focusNotice);status.setAttribute('role','status');body.append(status);}
        const all = element('button', 'Mark all read'); all.onclick = async () => {
            if(all.disabled||readAllPending)return;
            const account=identity,token=client().accessToken(),current=()=>account===identity&&token===client().accessToken();
            all.disabled=readAllPending=true;readAllNotice='';
            try {await request('notifications/read-all','POST');if(current())for(const row of localRows)row.read=true;}
            catch {if(current())readAllNotice='Could not confirm that notifications were marked read. Check the refreshed inbox.';}
            finally{if(current()){readAllPending=false;render();refreshInbox();}}
        };
        all.disabled = readAllPending || unreadCount === 0 && ![...localRows, ...rows, focusedRow].some(row => row && !row.read);
        all.className = 'emby-button button-flat notificationReadAll';
        all.dataset.notificationControl = 'read-all';
        all.hidden=historyView||blockedView||all.disabled&&!readAllPending;
        const toolbar = element('div'); toolbar.className = 'notificationToolbar'; toolbar.append(tabs, all); header.append(toolbar);
        const currentTab = tabControls.find(tab => tab.dataset.notificationView === activeView);
        if (historyView) {
            const form = element('form'), input = element('input'), label = element('label', 'Search History');
            const submit = element('button', 'Search'), clear = element('button', 'Clear search');
            form.className = 'notificationHistorySearch';
            input.type = 'search';input.id = 'notifications-history-search';input.maxLength = 100;input.value = searchDraft;
            label.htmlFor = input.id;
            input.dataset.historySearchControl = 'input';submit.dataset.historySearchControl = 'submit';clear.dataset.historySearchControl = 'clear';
            input.oninput = () => { searchDraft = input.value; clear.hidden = !searchDraft && !historySearch; };
            const search = value => {
                historySearch = searchDraft = value;
                focusedId=focusedRow=null;focusPending=false;focusNotice='';
                resetInboxPage();
                body.scrollTop = 0;
                render();
                panel.querySelector('#notifications-history-search')?.focus({ preventScroll: true });
                void poll();
            };
            submit.type = 'submit';
            form.onsubmit = event => {
                event.preventDefault();
                if (input.value.trim() === historySearch) return;
                search(input.value.trim());
            };
            clear.hidden = !searchDraft && !historySearch;
            clear.onclick = () => search('');
            form.append(label, input, submit, clear);
            body.append(form);
            if (focusedSearch) {
                const control = [input, submit, clear].find(item => item.dataset.historySearchControl === focusedSearch && !item.hidden) ?? input;
                control.focus({ preventScroll: true });
                if (searchSelection) input.setSelectionRange(...searchSelection);
            }
        }
        if (focusedTab) currentTab.focus({ preventScroll: true });
        else if (focusedControl) {
            const target = [...header.querySelectorAll('button')].find(control => control.dataset.notificationControl === focusedControl);
            (target && !target.disabled && !target.hidden ? target : currentTab).focus({ preventScroll: true });
        } else if (activeElement === previousBody && !panel.hidden) body.focus({ preventScroll: true });
        if(readAllNotice&&!all.hidden){const status=element('p',readAllNotice);status.setAttribute('role','status');body.append(status);}
        const preferenceFeedback=element('p',preferenceNotice);preferenceFeedback.className='notificationPreferenceFeedback';preferenceFeedback.setAttribute('role','status');body.append(preferenceFeedback);
        const groups = new Map(historyView ? [] : [['Important', []], ['Other', []], ['Older', []]]);
        const visibleRows=[...new Map([...rows,...(focusedRow?[focusedRow]:[])].map(row=>[row.id,row])).values()];
        const local = blockedView ? [] : localRows.filter(row => !!row.dismissed === historyView &&
            (!historySearch || [row.event.title, row.event.body].some(text => text?.toLowerCase().includes(historySearch.toLowerCase()))));
        const displayed = [...local, ...visibleRows];
        if (historyView) displayed.sort((a, b) => (Date.parse(b.event.occurredAt) || 0) - (Date.parse(a.event.occurredAt) || 0));
        for (const row of displayed) {
            const time = timestamp(row.event.occurredAt);
            const group = time.age >= 7 * 86400 ? 'Older' : row.event.importance?row.event.importance==='high'?'Important':'Other':row.event.adminOnly || ['warning', 'high', 'critical'].includes(row.event.severity) ? 'Important' : 'Other';
            const date = time.iso ? new Date(time.iso) : null;
            const heading = historyView ? date?.toLocaleDateString(undefined, { dateStyle: 'long' }) ?? 'Date unavailable' : group;
            if (!groups.has(heading)) groups.set(heading, []);
            groups.get(heading).push({ row, time });
        }
        if (inboxState === 'error' || !displayed.length) {
            const state = element('div');
            state.className = 'notificationInboxState';
            const message = inboxState === 'error' ? 'Could not refresh notifications.' : inboxState === 'loading' ? 'Loading notifications…'
                : blockedView ? 'Nothing blocked' : historyView ? historySearch
                    ? hasMore ? 'No matches yet' : 'No more matches'
                    : 'History is empty' : 'You’re all caught up';
            const status = element('p', message); status.setAttribute('role', 'status');
            state.append(icon(inboxState === 'error' ? 'info_outline' : blockedView ? 'notifications_off' : historyView ? 'history' : 'notifications_none'), status);
            if (inboxState === 'error') {
                const retry = element('button', 'Try again');
                retry.onclick = () => {
                    if (inFlight) return;
                    inboxState = 'loading'; refreshInbox(); render();
                    panel.querySelector('.notificationBody')?.focus({ preventScroll: true });
                };
                state.append(retry);
            }
            body.append(state);
            if (errorDetail) body.append(errorDetail);
        }
        let pendingFocus, restoreMenu, menuScroll, restoredRowFocus = false;
        const scrollReadCards = [];
        for (const [name, entries] of groups) {
        if (!entries.length) continue;
        const heading = element('h3', name); heading.className = 'notificationGroupHeading'; body.append(heading);
         if (!historyView) entries.sort((a, b) => (b.row.event.occurredAt || '').localeCompare(a.row.event.occurredAt || ''));
         const related=new Map(),containers=new Map();
         for (const { row } of entries) {
             const event = row.event, group = row.local ? null : event.group;
             if (!group || !/^[a-f0-9]{64}$/i.test(group.key) || typeof group.label !== 'string') continue;
             const key = JSON.stringify([group.source || event.source, group.key]);
             const kind = isLibraryAddition(event) ? event.type === 'library.movie.added' ? 'movies added' : 'episodes added' : 'notifications';
             const previous = related.get(key);
             related.set(key, { count: (previous?.count ?? 0) + 1, kind: !previous || previous.kind === kind ? kind : 'notifications' });
         }
        for (const { row, time } of entries) {
            let rowParent=body;
            const group=row.local?null:row.event.group,key=group?JSON.stringify([group.source||row.event.source,group.key]):null;
             const bundle = related.get(key);
             if (bundle?.count > 1) {
                if(!containers.has(key)){
                    const cluster=element('details'),identity=JSON.stringify([name,key]);cluster.className='notificationRelatedGroup';cluster.dataset.groupKey=group.key;
                     cluster.open=openGroups.has(identity);cluster.append(element('summary', `${group.label} · ${bundle.count} ${bundle.kind}`));
                     cluster.addEventListener('toggle',()=>{if(!cluster.isConnected)return;if(cluster.open)openGroups.add(identity);else openGroups.delete(identity);});body.append(cluster);containers.set(key,cluster);
                }
                rowParent=containers.get(key);
                if(row.id===focusedId&&focusPending){rowParent.open=true;openGroups.add(JSON.stringify([name,key]));}
            }
            const item = element('section'); item.dataset.unread = String(!row.read);
            item.dataset.notificationId=row.id;
            if (row.event.eventId) item.dataset.eventId = row.event.eventId;
             if(row.id===focusedId){
                 item.dataset.pushHighlight='true';item.setAttribute('aria-current','true');item.tabIndex=-1;
                 if (focusPending) pendingFocus = item;
             }
            item.dataset.importance=row.event.importance||'normal';
              item.dataset.density = row.event.layout?.density === 'standard' ? 'standard' : 'compact';
              const copy = cardCopy(row.event);
              const scope = row.settingsScope || (row.event.source && { source: row.event.source, type: row.event.type || '*' });
              const openSettings = () => {
                  if (settingsView || !item.isConnected || sessionToken !== client()?.accessToken?.() || panel.hidden) return;
                  inboxScroll = body.scrollTop;
                  settingsTarget = { ...scope, rowId: row.id };
                  closeMenus();
                  settingsView = true;
                  render();
              };
              const hasInteractive = !historyView && !blockedView && row.event.commands?.some(command => command.interactive);
              const resolvedActions=(row.event.actions||[]).flatMap(action=>{const href=resolveLink(action.link);return href?[{label:action.label,href,size:action.size}]:[];});
              const mainLink = resolveLink(row.event.link) || resolvedActions[0]?.href;
            const main = element(mainLink ? 'a' : 'div'); main.className = 'notificationMain';
              if (mainLink) {
                  main.href = mainLink;
                  main.setAttribute('aria-label', (resolvedActions.find(action => action.href === mainLink)?.label || 'Open') + ': ' + copy.title + (row.read ? '' : ' (unread)'));
                  main.onclick = event => openLink(row, event);
                  main.onauxclick = event => { if (event.button === 1) markOpened(row); };
              }
               const inviteRequest = isInvitationRequest(row.event), inviteLink = isInvitationLink(row.event);
               main.append(element('h3', copy.title));
               if (inviteRequest || inviteLink) {
                   main.classList.add('notificationInvitation');
                   const state = hasInteractive ? (inviteRequest ? 'warning' : 'success') : 'neutral';
                   item.dataset.invitationState = state;
                   const pill = element('span', hasInteractive ? (inviteRequest ? '◷ Awaiting approval' : '✓ Ready') : (inviteRequest ? 'Review request' : 'Link unavailable'));
                   pill.className = 'notificationInvitationBadge'; main.append(pill);
               }
              const summaryLength = Math.max(60, Math.min(300, row.event.layout?.summaryLength || 140));
              const usesCanvas = row.event.layout?.canvas && window.NotificationCard;
              const canExpandBody = row.event.layout?.expandable !== false || !mainLink;
               const truncated = canExpandBody && copy.body.length > summaryLength;
                const hasDetails = !!(hasInteractive && !inviteLink || copy.details || truncated || usesCanvas && copy.body);
                if (copy.body && !inviteRequest && !inviteLink) {
                   const excerpt = element('span', truncated ? copy.body.slice(0, summaryLength) + '…' : copy.body);
                   excerpt.className = 'notificationExcerpt'; main.append(excerpt);
               }
            const when = element('time', time.relative); when.title = time.exact; when.setAttribute('aria-label', time.exact); if (time.iso) when.setAttribute('datetime', time.iso); main.append(when); item.append(main);
                if (usesCanvas) { main.classList.add('notificationMainCanvas');window.NotificationCard.render(main, { ...row.event, title: copy.title, body: copy.body }, { image: () => { const holder=element('div');addMediaImage(row,holder);return holder.querySelector('img'); } }); main.append(when); }
                else addMediaImage(row,main);
                if (!inviteRequest && !inviteLink) {
                    const severity = severityBadge(row.event.severity);
                    if (severity) main.append(severity);
                }
               if (blockedView && scope && !mainLink) {
                   const review = element('button', 'Review notification settings');
                   review.className = 'emby-button button-flat notificationAction';
                   review.onclick = openSettings;
                   item.append(review);
               }
               if (!row.local && !row.read && !row.dismissed && !hasDetails && !hasInteractive && !usesCanvas)
                  scrollReadCards.push({ row, main, group: rowParent === body ? null : rowParent });
             const readState=element('span',row.read?'Read':'Unread');readState.className='notificationScreenReader notificationReadState';item.append(readState);
             const details = element('details'), summary = element('summary', 'Details'); details.className = 'notificationDetails';
             summary.dataset.notificationRowControl = 'details';
             summary.onclick = () => { if (!details.open) markOpened(row); };
            details.open = expanded.has(row.id); details.addEventListener('toggle', () => { if (details.open) expanded.add(row.id); else expanded.delete(row.id); });
             details.append(summary);
              if ((truncated || usesCanvas) && copy.body) details.append(element('p', copy.body));
              if (copy.details) {
                   const text = inviteRequest ? invitationDetails(copy.details) : element('p', copy.details);
                   if (!inviteRequest) text.className = 'notificationDetailText';
                  details.append(text);
              }
              item.dataset.expandable = String(hasDetails);
              if (hasDetails) item.append(details);
         for (const action of resolvedActions) {
                 if (action.href===mainLink) continue;
                 const link = element('a', action.label); link.className = 'emby-button button-flat notificationAction'; link.dataset.size = action.size === 'normal' ? 'normal' : 'compact';
                   link.href = action.href; link.onclick=()=>markOpened(row);
                   link.onauxclick = event => { if (event.button === 1) markOpened(row); };
                   item.append(link);
            }
             const commands = element('div'), detailCommands = element('div');
             commands.className = detailCommands.className = 'notificationQuickActions';
             detailCommands.classList.add('notificationDetailActions');
             const actionButtons = new Map();
              let commandPending = false;
             for (const command of historyView||blockedView?[]:row.event.commands || []) {
                 const control = element('button', command.label); control.className = 'emby-button button-flat notificationCommand'; control.dataset.action = command.id;
                 if (!command.interactive) control.setAttribute('aria-pressed', String(command.selected === true));
                 else control.setAttribute('aria-haspopup', 'dialog');
                 if (command.interactive && isInvitationRequest(row.event) && ['approve', 'deny'].includes(command.id)) {
                     const accept = command.id === 'approve';
                     control.dataset.tone = accept ? 'success' : 'error';
                      const symbol = element('span', accept ? '✓' : '×');
                      symbol.className = 'notificationDecisionSymbol'; symbol.setAttribute('aria-hidden', 'true');
                       control.prepend(symbol);
                 }
                 control.disabled = !command.enabled;
                  control.onclick = async event => {
                     if (commandPending || pendingInboxActions.has(readKey(row)) || !command.enabled) return;
                     commandPending = true;
                     const started = generation, token = client().accessToken();
                     for (const button of actionButtons.values()) button.disabled = true;
                      const statusArea = command.interactive && !inviteLink ? details : item;
                     const status = statusArea.querySelector(':scope > .notificationActionStatus') || element('p');
                     status.className = 'notificationActionStatus'; status.setAttribute('role', 'status'); status.textContent = ''; statusArea.append(status);
                    try {
                          if (!await runCommand(row, command, event)) return;
                          if (started !== generation || token !== client().accessToken()) return;
                          etag = undefined; if (!inviteLink) status.textContent = 'Saved'; await poll();
                         if (!command.interactive) window.dispatchEvent(new Event('suite-removal-changed'));
                    } catch { if (started === generation && token === client().accessToken()) {
                           status.textContent = 'Request changed or action unavailable. Updating…';
                         etag = undefined; void poll();
                    } }
                      finally {
                          commandPending = false;
                           if (started === generation && token === client().accessToken()) markOpened(row);
                         if (item.isConnected) for (const value of row.event.commands || []) {
                             const button = actionButtons.get(value.id);
                             if (button) button.disabled = !value.enabled;
                         }
                         if (command.interactive && started === generation && token === client().accessToken() &&
                             document.activeElement === document.body) {
                             if (control.isConnected && !panel.hidden && !control.disabled) control.focus({preventScroll: true});
                             else button?.focus({preventScroll: true});
                         }
                     }
                };
                 actionButtons.set(command.id, control);
                  (command.interactive && !inviteLink ? detailCommands : commands).append(control);
             }
             if (commands.childElementCount) item.append(commands);
             if (detailCommands.childElementCount) details.append(detailCommands);
            const options = element('details'), trigger = element('summary'), menu = element('div'); options.className = 'notificationOptions'; trigger.setAttribute('aria-label', 'Notification options');
            trigger.dataset.notificationMenuAction='trigger';options.open=row.id===menuRow;
             trigger.dataset.notificationRowControl = 'options';
             trigger.append(icon('more_vert')); menu.className = 'dialog paperList notificationOptionsMenu'; menu.setAttribute('role', 'menu'); options.append(trigger, menu);
            if(typeof menu.showPopover==='function')menu.setAttribute('popover','manual');
             const showMenu = () => {
                 if (!options.isConnected || !options.open || panel.hidden) return;
                 menuScroll = body.scrollTop;
                 menu.showPopover?.();
                 const anchor = trigger.getBoundingClientRect();
                 const { width = 0, height = 0 } = menu.getBoundingClientRect();
                 const top = anchor.bottom + height <= innerHeight - 8 ? anchor.bottom : anchor.top - height;
                 menu.style.left = Math.max(8, Math.min(anchor.right - width, innerWidth - width - 8)) + 'px';
                 menu.style.top = Math.max(8, Math.min(top, innerHeight - height - 8)) + 'px';
             };
            // Native details toggle events are queued. A replaced row may emit
            // its old event after render; only a connected menu may close peers.
            options.addEventListener('toggle', () => { if(!options.isConnected)return;if(options.open){for (const other of panel.querySelectorAll?.('.notificationOptions[open]') || []) if (other !== options){other.open=false;other.querySelector('.notificationOptionsMenu')?.hidePopover?.();}showMenu();}else menu.hidePopover?.(); });
            options.addEventListener('keydown', event => {
                if (event.key === 'Escape' && options.open) { event.preventDefault(); event.stopPropagation(); options.open = false; trigger.focus(); }
                if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                    event.preventDefault(); options.open = true;showMenu();
                    const controls = [...menu.querySelectorAll('button:not(:disabled)')], index = controls.indexOf(document.activeElement);
                    controls[(index + (event.key === 'ArrowDown' ? 1 : controls.length - 1) + controls.length) % controls.length]?.focus();
                }
            });
             const slot = mountInboxActions(item, row, activeView, options, trigger, menu, () => commandPending);
             if (!blockedView && scope && !row.local && row.event.severity !== 'critical') for (const [label, type] of [['Mute category', scope.type], ['Mute app', '*']]) {
                 if (label === 'Mute category' && type === '*') continue;
                 const control = element('button', label); control.setAttribute('role', 'menuitem');
                 control.className = 'emby-button button-flat';
                control.dataset.notificationMenuAction=type==='*'?'mute-source':'mute-type';
                control.onclick = async () => {
                    if(preferenceWrite||sessionToken!==client()?.accessToken?.())return;
                    const write={},token=sessionToken;preferenceWrite=write;
                    const current=()=>preferenceWrite===write&&token===client()?.accessToken?.();
                    control.disabled = true;preferenceNotice='Saving inbox preference…';preferenceFeedback.textContent=preferenceNotice;
                    try {
                         await request('notifications/preferences/rule', 'PUT', { source: scope.source, type, channel: 'in-app', enabled: false });
                        if(!current())return;
                         preferenceNotice = type === '*' ? 'App muted' : 'Category muted'; closeMenus(); trigger.focus(); refreshInbox();
                    } catch {if(current())preferenceNotice='Could not confirm the inbox preference. Check Notification settings before trying again.';}
                    finally {if(current()){preferenceWrite=undefined;const feedback=panel?.querySelector('.notificationPreferenceFeedback');if(feedback)feedback.textContent=preferenceNotice;}control.disabled=false;}
                }; menu.append(control);
            }
              if (scope && !row.local && (!blockedView || mainLink)) {
                 const control = element('button', 'Settings');
                 control.className = 'emby-button button-flat';
                 control.setAttribute('role', 'menuitem');
                 control.dataset.notificationMenuAction = 'settings';
                  control.onclick = openSettings;
                 menu.append(control);
             }
             if (menu.childElementCount) {
                 item.append(options);
                 item.classList.add('notificationHasOptions');
             }
             const removal = row.event.source === 'deletion-queue';
             const approval = removal && row.event.type === 'proposal.approval_required';
             const consent = removal && !approval && row.event.commands?.find(c => c.id === 'allow' || c.id === 'keep');
             const answer = consent && row.event.commands.find(c => c.selected && ['allow','keep'].includes(c.id));
             const addressed = approval ? row.event.severity === 'info' : !!answer;
             if (approval || consent) {
                 const decision = approval ? (addressed ? 'Review closed' : 'Administrator approval')
                     : answer ? (answer.id === 'allow' ? 'You allowed removal' : 'You chose to keep it') : 'Your consent';
                 if (addressed && row.id !== focusedId && !historyView && !blockedView) {
                     const folded = element('details');
                     folded.className = 'notificationRelatedGroup';
                     folded.append(element('summary', '✓ ' + decision + ' · ' + copy.title), slot);
                     rowParent.append(folded);
                 } else {
                     const badge = element('span', (addressed ? '✓ ' : '◷ ') + decision);
                     badge.className = 'notificationInvitationBadge';
                     main.append(badge);
                     rowParent.append(slot);
                 }
             } else rowParent.append(slot);
              if(focusedItem?.dataset.notificationId===row.id&&!panel.hidden){
                   const target = rowControl ? [...slot.querySelectorAll('[data-notification-row-control]')].find(node => node.dataset.notificationRowControl === rowControl)
                      : focusedHref ? [...item.querySelectorAll('a')].find(node => node.href === focusedHref) : null;
                  if (target) {
                      target.focus({ preventScroll: true });
                      restoredRowFocus = true;
                  }
              }
             if (options.open) restoreMenu = () => {
                 showMenu();
                 if (menuFocus) {
                     const focus = [...menu.children].find(control => control.dataset.notificationMenuAction === menuFocus);
                     (focus || trigger).focus({ preventScroll: true });
                     restoredRowFocus = true;
                 }
             };
        } }
        for(const [key,image]of mediaImages)if(!wantedImages.has(key)){image.abort?.abort();if(image.url)window.URL?.revokeObjectURL(image.url);mediaImages.delete(key);}
        const next = element('button', historySearch ? 'Search older notifications' : 'Older notifications'); next.disabled = !hasMore; next.hidden = !hasMore;
        moreSentinel = next;
        next.className = 'emby-button button-flat notificationMore';
        next.onclick = () => { if (inFlight || !hasMore) return; skip += 100; loadMoreRequested = true; etag = undefined; void poll(); }; body.append(next);
        body.scrollTop = scroll;
        if (pendingFocus && !panel.hidden) {
            focusPending = false;
            pendingFocus.scrollIntoView?.({ block: 'nearest' });
            pendingFocus.focus({ preventScroll: true });
        }
        restoreMenu?.();
        if (focusedItem && !restoredRowFocus && !pendingFocus && !panel.hidden && document.activeElement === document.body)
            body.focus({ preventScroll: true });
        let lastScroll = body.scrollTop, scrollFrame = false;
        body.addEventListener('scroll', () => {
            if (!body.isConnected || body.scrollTop === lastScroll) return;
            if (body.scrollTop !== menuScroll) closeMenus();
            if (scrollFrame) return;
            scrollFrame = true;
            requestAnimationFrame(() => {
                scrollFrame = false;
                const movement = body.scrollTop - lastScroll;
                lastScroll = body.scrollTop;
                if (movement) readVisibleCards(body, scrollReadCards, movement);
            });
        });
        if (hasMore && !historySearch && inboxState !== 'error' && !panel.hidden && typeof IntersectionObserver !== 'undefined') {
             moreObserver = new IntersectionObserver(entries => { if (entries.some(entry => entry.isIntersecting)) next.onclick(); }, { root: body, rootMargin: '80px' });
            moreObserver.observe(next);
         }
    }
    function mountInboxActions(item, row, view, options, trigger, menu, commandPending) {
        const key = readKey(row);
        const labels = {
            read: ['Mark read', 'Marking as read', 'done'],
            dismiss: ['Hide', 'Moving to History', 'visibility_off'],
            delete: ['Delete permanently', 'Permanently deleting', 'delete_outline']
        };
        const allowed = view === 'inbox' ? row.read ? ['dismiss'] : ['read', 'dismiss'] : ['delete'];
        const slot = element('div'), reveal = element('div'), overlay = element('div');
        slot.className = 'notificationSwipeSlot';
        reveal.className = 'notificationSwipeReveal'; reveal.setAttribute('aria-hidden', 'true');
        overlay.className = 'notificationSwipeActions'; overlay.hidden = true;
        const status = element('span'); status.setAttribute('role', 'status');
        const undo = element('button', 'Undo'); undo.className = 'emby-button raised'; undo.dataset.notificationRowControl = 'undo';
        overlay.append(status, undo);
        slot.append(reveal, item, overlay);
        item.classList.add('notificationSwipeable');

        const account = identity, token = sessionToken;
        const current = () => account === identity && token === client()?.accessToken?.() && !forbidden() && !paused;
        function showUndo(pending, focus = false) {
            overlay.hidden = !pending;
            item.inert = !!pending;
            if (!pending) return;
            overlay.dataset.action = pending.action;
            status.textContent = pending.error || labels[pending.action][1] + '…';
            undo.textContent = pending.error ? 'Close' : 'Undo';
            undo.disabled = pending.saving;
            if (focus && !panel.hidden) undo.focus({ preventScroll: true });
        }
        function restoreFocus() {
            if (!panel.hidden && (overlay.contains(document.activeElement) || document.activeElement === document.body))
                trigger.focus({ preventScroll: true });
        }
        undo.onclick = () => {
            const pending = pendingInboxActions.get(key);
            if (!pending || pending.saving) return;
            clearTimeout(pending.timer);
            pendingInboxActions.delete(key);
            const hadFocus = overlay.contains(document.activeElement);
            if (slot.dataset.swipe === 'returning') delete slot.dataset.swipe;
            showUndo(null);
            if (hadFocus) restoreFocus();
        };
        const moveAction = direction => view !== 'inbox' ? 'delete' : direction < 0 ? 'dismiss' : row.read ? null : 'read';
        const limit = () => Math.min(104, Math.max(68, (slot.clientWidth || 320) * .25));
        function resetSwipe() {
            if (!slot.dataset.swipe || slot.dataset.swipe === 'returning') return;
            slot.dataset.swipe = 'returning';
            slot.style.setProperty('--swipe-offset', '0px');
            slot.style.setProperty('--swipe-width', '0px');
            setTimeout(() => { if (slot.dataset.swipe === 'returning') delete slot.dataset.swipe; }, 160);
        }
        const animate = async (target, frames, duration, fill = 'none') => {
            if (!target.isConnected || !target.animate || window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) return;
            try { await target.animate(frames, { duration, fill, easing: 'ease-out' }).finished; } catch { /* Motion is optional. */ }
        };
        async function commit(pending) {
            if (!current() || pendingInboxActions.get(key) !== pending) return;
            pending.saving = true;
            showUndo(pending);
            const { action } = pending;
            try {
                if (action === 'read') await markRead(row, { explicit: true });
                else if (!row.local) {
                    if (action === 'delete') {
                        await request(`notifications/${encodeURIComponent(row.id)}?view=${view}&eventId=${encodeURIComponent(row.event.eventId)}`, 'DELETE');
                    } else await request(rowAction(row, 'dismiss'), 'POST');
                }
                if (!current() || pendingInboxActions.get(key) !== pending) return;
                if (action === 'read') {
                    await animate(overlay, [{ opacity: 1 }, { opacity: 0 }], 120);
                    if (!current()) return;
                    pendingInboxActions.delete(key);
                    showUndo(null);
                    restoreFocus();
                    item.dataset.unread = 'false';
                    void animate(item, [{ opacity: .45, transform: 'scale(.985)' }, { opacity: 1, transform: 'scale(1)' }], 180);
                } else {
                    slot.classList.add('notificationSwipeLeaving');
                    await animate(overlay, [
                        { transform: 'translateX(0)', opacity: 1 },
                        { transform: `translateX(${pending.direction * 100}%)`, opacity: 0 }
                    ], 160, 'forwards');
                    if (!current()) return;
                    await animate(slot, [{ height: `${slot.offsetHeight}px`, marginBlock: '.45rem' }, { height: '0', marginBlock: '0' }], 180, 'forwards');
                    if (!current()) return;
                    pendingInboxActions.delete(key);
                    if (row.local) {
                        row.read = true;
                        row.dismissed = true;
                        if (action === 'delete') localRows = localRows.filter(entry => entry.id !== row.id);
                    } else rows = rows.filter(entry => readKey(entry) !== key);
                    if (focusedRow && readKey(focusedRow) === key) { focusedRow = focusedId = null; focusPending = false; }
                    if (overlay.contains(document.activeElement) && !panel.hidden) slot.closest('.notificationBody')?.focus({ preventScroll: true });
                    render();
                }
                paintCount(unreadCount);
                if (!row.local) refreshInbox();
            } catch {
                if (!current() || pendingInboxActions.get(key) !== pending) return;
                pending.saving = false;
                pending.error = 'Could not confirm the change.';
                showUndo(pending, overlay.contains(document.activeElement));
                if (!row.local) refreshInbox();
            }
        }
        function begin(action, focus, direction = -1) {
            if (!current() || commandPending() || pendingInboxActions.has(key)) return;
            options.open = false;
            menu.hidePopover?.();
            const pending = { action, commit, direction };
            pending.timer = setTimeout(() => void pending.commit(pending), action === 'dismiss' ? historyUndoDelay : inboxUndoDelay);
            pendingInboxActions.set(key, pending);
            showUndo(pending, focus);
        }
        const pending = pendingInboxActions.get(key);
        if (pending) { pending.commit = commit; showUndo(pending); }
        for (const action of allowed) {
            const control = element('button', labels[action][0]);
            control.className = 'emby-button button-flat';
            control.dataset.notificationMenuAction = action;
            control.setAttribute('role', 'menuitem');
            control.onclick = () => begin(action, true);
            menu.append(control);
        }

        let gesture, suppressClickUntil = 0;
        slot.addEventListener('pointerdown', event => {
            if (gesture || event.isPrimary === false || !['touch', 'mouse', 'pen'].includes(event.pointerType) || event.button > 0) return;
            // Suppress the swipe's trailing click, not a separate tap after it.
            suppressClickUntil = 0;
            if (pendingInboxActions.has(key) || commandPending() || options.open ||
                event.target.closest('button, input, select, textarea, summary, .notificationDetails, a:not(.notificationMain)')) return;
            gesture = { id: event.pointerId, x: event.clientX, y: event.clientY };
        });
        slot.addEventListener('pointermove', event => {
            if (gesture?.id !== event.pointerId) return;
            const dx = event.clientX - gesture.x, dy = event.clientY - gesture.y, direction = Math.sign(dx);
            if (!gesture.action) {
                if (Math.abs(dy) > 12 && Math.abs(dy) >= Math.abs(dx)) { gesture = undefined; return; }
                if (Math.abs(dx) <= 12 || Math.abs(dx) <= Math.abs(dy) * 1.5) return;
                const action = moveAction(direction);
                if (!action) { gesture = undefined; return; }
                gesture.action = action; gesture.direction = direction;
                try { slot.setPointerCapture?.(event.pointerId); } catch { /* Clicking remains available. */ }
                reveal.replaceChildren(icon(labels[action][2]), element('span', labels[action][0]));
                slot.dataset.swipeSide = direction < 0 ? 'right' : 'left';
                slot.dataset.swipeAction = action;
                slot.style.setProperty('--swipe-size', (limit() + 14) + 'px');
            }
            event.preventDefault();
            const distance = Math.sign(dx) === gesture.direction ? Math.abs(dx) : 0;
            slot.dataset.swipe = distance >= limit() ? 'ready' : 'moving';
            const revealWidth = Math.min(limit() + 14, distance);
            slot.style.setProperty('--swipe-offset', gesture.direction * revealWidth + 'px');
            slot.style.setProperty('--swipe-width', revealWidth + 'px');
        });
        slot.addEventListener('pointerup', event => {
            const start = gesture;
            if (start?.id !== event.pointerId) return;
            gesture = undefined;
            if (!start.action) return;
            const dx = event.clientX - start.x, dy = event.clientY - start.y;
            suppressClickUntil = Date.now() + 500;
            resetSwipe();
            if (Math.sign(dx) === start.direction && Math.abs(dx) >= limit() && Math.abs(dx) >= Math.abs(dy) * 1.5)
                begin(start.action, item.contains(document.activeElement), start.direction);
        });
        const cancelGesture = event => {
            if (gesture?.id !== event.pointerId) return;
            gesture = undefined;
            resetSwipe();
        };
        slot.addEventListener('pointercancel', cancelGesture);
        // Touch implicitly captures on the pressed child. Moving capture to
        // the slot bubbles a loss from that child before the next move.
        slot.addEventListener('lostpointercapture', event => {
            if (event.target === slot) cancelGesture(event);
        });
        slot.addEventListener('pointerleave', event => { if (!gesture?.action) cancelGesture(event); });
        slot.addEventListener('dragstart', event => { if (gesture) event.preventDefault(); });
        slot.addEventListener('click', event => {
            if (event.detail && Date.now() < suppressClickUntil && !overlay.contains(event.target)) { event.preventDefault(); event.stopPropagation(); }
        }, true);
        return slot;
    }
    function addMediaImage(row,item){
        if(panel.hidden)return;
        const metadata=row.event.metadata,id=metadata?.imageItemId ?? metadata?.itemId;
        if(!isLibraryAddition(row.event)||typeof id!=='string'||(!pushId(id)&&!/^[a-f0-9]{32}$/i.test(id))||id.replaceAll('-','').toLowerCase()!==String(metadata.itemId).replaceAll('-','').toLowerCase()||typeof window.URL?.createObjectURL!=='function')return;
        const key = row.id + ':' + row.event.eventId + ':' + id;
        if (mediaImages.size >= 100 && !mediaImages.has(key)) return;
        wantedImages.add(key);
        const image=element('img');image.className='notificationMediaImage';image.alt='';image.setAttribute('aria-hidden','true');image.dataset.kind=row.event.type.includes('.episode.')?'episode':'movie';item.append(image);
        let cached=mediaImages.get(key);if(cached){cached.targets.add(image);if(cached.url)image.src=cached.url;return;}
        const started=generation,token=client().accessToken(),abort=new AbortController();cached={targets:new Set([image]),abort,url:null};mediaImages.set(key,cached);
        const deadline=setTimeout(()=>abort.abort(),5000);
        void (async()=>{await imagePermit(abort.signal);try{if(abort.signal.aborted)throw Error('Image cancelled');return await boundedImage(await fetch(client().getUrl('Items/'+encodeURIComponent(id)+'/Images/Primary',{maxWidth:160,maxHeight:160,quality:85}),{credentials:'omit',headers:{Authorization:'MediaBrowser Token="'+token+'"'},signal:abort.signal}));}finally{releaseImage();}})().then(blob=>{
            if(started!==generation||token!==client().accessToken()||mediaImages.get(key)!==cached)throw Error('Stale image');
            cached.url=window.URL.createObjectURL(blob);for(const target of cached.targets)if(target.isConnected)target.src=cached.url;
        }).catch(()=>{if(mediaImages.get(key)===cached)mediaImages.delete(key);for(const target of cached.targets)target.dataset.unavailable='true';}).finally(()=>clearTimeout(deadline));
    }
    function renderSettings() {
        const target = settingsTarget;
        const back = headerButton('arrow_back', 'Back to notifications', () => {
            settingsView = false;
            settingsTarget = null;
            render();
            if (!panel.hidden) {
                const item = [...panel.querySelectorAll('section[data-notification-id]')].find(item => item.dataset.notificationId === target?.rowId);
                const group = item?.closest('.notificationRelatedGroup');
                if (group) group.open = true;
                (item?.querySelector('.notificationOptions')?.firstElementChild || panel.querySelector('.notificationSettingsButton'))?.focus({ preventScroll: true });
            }
        }, 'back');
        const header = inboxHeader('Notification settings');
        header.classList.add('notificationPreferencesHeader');
        header.querySelector('.notificationTitleRow').prepend(back);
        const body = inboxBody(header);
        if (!panel.hidden) back.focus({ preventScroll: true });
        const view = element('div'), status = element('p'); status.className = 'notificationSettingsStatus'; status.setAttribute('role', 'status'); status.textContent = 'Loading preferences…';
        settingsElement = view;
        let browserPushReady = false;
        const pushMode = value => value === 'normal' || value === 'high';
        const canChoosePush = () => browserPushReady && window.Notification?.permission === 'granted';
        body.append(status, view); const started = generation, controls = [], busy = new Set(), busyFields=new Map(), compoundBusy=new Set(), pluginStates=[]; let rules = [], catalogs = [], deliveryModes = [], loading = true, focusRequest = 0,discordAvailable=false;
        const settingsToken=client().accessToken(),settingsUser=client().getCurrentUserId();
        const active = () => settingsView && generation === started && view.isConnected && settingsToken===client().accessToken() && settingsUser===client().getCurrentUserId();
        const same = (a, b) => a.source === b.source && a.type === b.type && a.channel === b.channel;
        const key = rule => JSON.stringify([rule.source, rule.type, rule.channel]);
        const typeDefinition = rule => {
            const types = catalogs.find(catalog => catalog.source === rule.source)?.types;
            // An app-wide control is a personal filter, even if the producer has
            // a separate fallback policy for events outside its named types.
            if (rule.type === '*' && types?.some(type => type.type !== '*')) return;
            return types?.filter(type => type.type === rule.type || type.type === '*' ||
                type.type.endsWith('.*') && rule.type.startsWith(type.type.slice(0, -1)))
                .sort((a, b) => (b.type === rule.type ? 1000 : b.type.length) - (a.type === rule.type ? 1000 : a.type.length))[0];
        };
        const typeDefaults = rule => typeDefinition(rule)?.defaults;
        const categoryDefinition=rule=>catalogs.find(c=>c.source===rule.source)?.preferenceCategories?.find(category=>category.type===rule.type);
        const categoryModel=rule=>categoryDefinition(rule)||catalogs.find(c=>c.source===rule.source)?.types?.find(type=>type.type===rule.type);
        const preferenceDefault=rule=>rule.type.startsWith('category.')?(categoryDefinition(rule)?.defaultEnabled??false):(rule.channel==='in-app'?typeDefaults(rule)?.inApp??true:typeDefaults(rule)?.discord??false);
        const paint = () => { for (const entry of controls) {
            const saved = rules.find(rule => same(rule, entry.rule));
            const enabled = saved?.enabled ?? preferenceDefault(entry.rule);
            const unavailable = typeDefaults(entry.rule)?.available === false;
            if (unavailable && !entry.unavailable) {
                entry.unavailable = element('small','⊘ Off for everyone');
                entry.row.append(entry.unavailable);
            }
            if (entry.unavailable) entry.unavailable.hidden = !unavailable;
            const parentOff=unavailable||rules.some(rule=>!same(rule,entry.rule)&&!rule.enabled&&rule.channel===entry.rule.channel&&(rule.source==='*'||rule.source===entry.rule.source)&&(rule.type==='*'||rule.type.endsWith('.*')&&entry.rule.type.startsWith(rule.type.slice(0,-1))))||
                (categoryDefinition(entry.rule)?.disabledBy||[]).some(type=>{const parent={...entry.rule,type};return rules.find(rule=>same(rule,parent))?.enabled??preferenceDefault(parent);});
            const pending = busy.has(key(entry.rule)),field=busyFields.get(key(entry.rule));
            entry.button.disabled = loading || pending&&field!=='importance' || parentOff; entry.button.setAttribute('aria-checked', String(enabled));
            entry.button.setAttribute('aria-busy',String(pending&&field!=='importance'));
            if(entry.groupCheck){const model=categoryModel(entry.rule);if(!entry.groupBusy)entry.groupCheck.checked=model?.grouping?.enabled??false;entry.groupCheck.setAttribute('aria-checked',String(entry.groupCheck.checked));entry.groupCheck.setAttribute('aria-busy',String(!!entry.groupBusy));entry.groupCheck.disabled=loading||entry.groupBusy||!model?.grouping?.available||parentOff||!enabled;}
            if (entry.importance) {
                if (!entry.modesLoaded && deliveryModes.length) {
                    for (const mode of deliveryModes) {
                        const option = element('option', mode.label); option.value = mode.value; entry.importance.append(option);
                    }
                    entry.modesLoaded = true;
                    entry.importance.parentElement.hidden = false;
                }
                const inherited = rules.filter(rule => !same(rule, entry.rule) && rule.channel === entry.rule.channel && rule.importance &&
                    (rule.source === '*' || rule.source === entry.rule.source) && (rule.type === entry.rule.type || rule.type === '*' || rule.type.endsWith('.*') && entry.rule.type.startsWith(rule.type.slice(0, -1))))
                    .sort((a, b) => (b.type === entry.rule.type ? 4 : b.type === '*' ? 1 : 2) - (a.type === entry.rule.type ? 4 : a.type === '*' ? 1 : 2) || Number(b.source === entry.rule.source) - Number(a.source === entry.rule.source) || b.type.length - a.type.length)[0];
                const definition = typeDefinition(entry.rule);
                const fallback = inherited?.importance ?? definition?.defaults?.importance ??
                    (entry.rule.source === 'notifications' && entry.rule.type.startsWith('category.library.') ? 'low' : 'normal');
                 const value = saved?.importance ?? fallback;
                 for (const option of entry.importance.children)
                     option.disabled = pushMode(option.value) && !canChoosePush();
                if (!(pending && field === 'importance') && entry.importance.value !== value) entry.importance.value = value;
                entry.importance.disabled = loading || !entry.modesLoaded || pending&&field==='importance' || parentOff || !enabled;
                entry.importance.setAttribute('aria-busy',String(pending&&field==='importance'));
                entry.importance.title = unavailable ? 'Disabled by administrator' : parentOff ? 'Off — enable the parent notifications first' : 'Delivery mode';
            }
        } for (const state of pluginStates) {
            const masterOn = state.master.button.getAttribute('aria-checked') === 'true';
            const enabled = masterOn && !rules.some(rule => rule.source === '*' && rule.type === '*' && rule.channel === 'in-app' && !rule.enabled);
            state.card.setAttribute('data-enabled', String(enabled));
            if (state.inline) {
                state.master.row.hidden = masterOn;
                continue;
            }
            state.expand.disabled = loading || !enabled && !state.reveal;
            state.expand.setAttribute('aria-disabled', String(state.expand.disabled));
            if (!enabled && !state.reveal) {
                state.content.hidden = true;
                state.expand.setAttribute('aria-expanded', 'false');
            }
        } };
        async function save(rule,field='enable') {
            rule={...rules.find(value=>same(value,rule)),...rule};
            if (!active() || loading || busy.has(key(rule)) || compoundBusy.has(JSON.stringify([rule.source,rule.channel]))) {if(active())paint();return;}
            const focused = document.activeElement, focusVersion = ++focusRequest;
            busy.add(key(rule));busyFields.set(key(rule),field); paint();
            try {
                await request('notifications/preferences/rule', 'PUT', rule); if (!active()) return;
                rules = rules.filter(value => !same(value, rule)); rules.push(rule); status.textContent = 'Saved'; etag = undefined; void poll();
            } catch { if (active()) status.textContent = 'Could not save. Try again.'; }
            finally { busy.delete(key(rule));busyFields.delete(key(rule)); if (active()) {
                paint();
                if (focusVersion === focusRequest && focused?.isConnected && !focused.disabled && document.activeElement === document.body) focused.focus({preventScroll:true});
            } }
        }
        async function saveCategory(rule){
            const definition=categoryDefinition(rule),parent=categoryDefinition({...rule,type:definition?.parentType});
            if(!parent?.aggregateChildren)return save(rule);
            const scope=JSON.stringify([rule.source,rule.channel]);
            if(!active()||loading||compoundBusy.has(scope))return;
            const siblings=catalogs.find(c=>c.source===rule.source).preferenceCategories.filter(category=>category.parentType===parent.type&&category.channels.includes(rule.channel));
            const all=siblings.every(category=>category.type===rule.type?rule.enabled:(rules.find(value=>same(value,{...rule,type:category.type}))?.enabled??category.defaultEnabled));
            // Narrow first; partial failure must never turn a failed child save into broader delivery.
            const updates=[{...rule,type:parent.type,enabled:false},rule,...(all?[{...rule,type:parent.type,enabled:true}]:[])];
            compoundBusy.add(scope);for(const update of updates){busy.add(key(update));busyFields.set(key(update),'enable');}paint();
            try{for(let update of updates){if(!active())return;update={...rules.find(value=>same(value,update)),...update};await request('notifications/preferences/rule','PUT',update);if(!active())return;rules=rules.filter(value=>!same(value,update));rules.push(update);}status.textContent='Saved';}
            catch{if(active())status.textContent='Could not save all category choices. Confirmed choices are shown; try again.';}
            finally{compoundBusy.delete(scope);for(const update of updates){busy.delete(key(update));busyFields.delete(key(update));}etag=undefined;if(active()){paint();void poll();}}
        }
        function preferenceRow(label, source, type, channel, actionName, parent, { importance = false, description = '' } = {}) {
            const row = element('div'); row.className = 'notificationPreference' + (importance ? ' notificationCategory' : '');
            row.dataset.channel=channel;if(channel==='discord')row.hidden=true;
            const rule={source,type,channel,enabled:true}, entry={row,rule,choices:[]};
            if (importance) {
                const details = element('div');
                details.className = 'notificationCategoryDetails'; details.append(element('span', label));
                if (description) details.append(element('p', description));
                const field = element('div'); field.className = 'notificationImportanceField'; field.hidden = true;
                const choices = element('select'); choices.className = 'emby-select notificationImportance'; choices.setAttribute('aria-label', actionName + ' delivery mode'); choices.disabled = true;
                entry.importance = choices;
                 choices.onchange = () => {
                     if (pushMode(choices.value) && !canChoosePush()) { paint(); return; }
                     if (deliveryModes.some(mode => mode.value === choices.value))
                         return save({ ...rule, enabled: rules.find(current => same(current, rule))?.enabled ?? preferenceDefault(rule), importance: choices.value }, 'importance');
                 };
                field.append(choices, icon('keyboard_arrow_down')); details.append(field); row.append(details);
            } else row.append(element('span', label));
            const control=element('button');control.className='notificationToggle';control.disabled=true;control.setAttribute('role','switch');control.setAttribute('aria-label',actionName);control.setAttribute('aria-checked','false');
            entry.button=control;controls.push(entry);control.onclick=()=>{if(!active()||control.disabled)return;return saveCategory({...rule,enabled:control.getAttribute('aria-checked')!=='true'});};row.append(control);
            if(importance&&type!=='*'&&categoryModel(rule)?.grouping?.available){
                const check=element('button');check.className='notificationToggle';check.setAttribute('role','switch');check.setAttribute('aria-label',actionName+' Group');row.insertBefore(check,control);entry.groupCheck=check;
                check.onchange=async()=>{if(!active()||check.disabled||entry.groupBusy)return;const model=categoryModel(rule),previous=model.grouping.enabled,selected=check.checked;entry.groupBusy=true;paint();
                    try{await request('notifications/grouping/category','PUT',{source,type,enabled:selected});if(active())model.grouping.enabled=selected;}
                    catch{if(active()){check.checked=previous;status.textContent='Could not save grouping. Your saved choice is unchanged.';}}
                    finally{entry.groupBusy=false;if(active())paint();}
                };
                check.onclick=()=>{if(!active()||check.disabled)return;check.checked=!check.checked;return check.onchange();};
            }
            parent.append(row);
            return entry;
        }
        view.className = 'notificationCategorySettings';
        const general = element('section'); general.className = 'notificationSettingsCard';
        function settingsHeading(label, glyph) {
            const heading = element('h3', label), icon = element('span');
            icon.className = 'material-icons ' + glyph;
            icon.setAttribute('aria-hidden', 'true');
            heading.prepend(icon);
            return heading;
        }
        general.append(settingsHeading('General','tune')); view.append(general);
        preferenceRow('Inbox & push', '*', '*', 'in-app', 'Non-critical inbox & push notifications', general, { importance: true });
        preferenceRow('Discord direct messages', '*', '*', 'discord', 'Non-critical Discord direct messages', general);
        const archiveRow = element('div'), archiveLabel = element('label', 'Move viewed notices to History'), archiveChoice = element('select');
        archiveRow.className = 'notificationPreference';
        archiveChoice.className = 'emby-select notificationImportance';
        archiveChoice.disabled = true;
        for (const [value, label] of [['', 'Use server defaults'], ...Array.from({ length: 7 }, (_, i) =>
            [String(i + 1), i === 0 ? 'After 1 day' : `After ${i + 1} days`])]) {
            const option = element('option', label); option.value = value; archiveChoice.append(option);
        }
        archiveLabel.append(archiveChoice);
        archiveRow.append(archiveLabel);
        const archiveHelp = element('p', 'Applies to notices set to expire after viewing. Shorter server limits still apply.');
        archiveHelp.className = 'notificationSettingHint';
        general.append(archiveRow, archiveHelp);
        let savedArchiveChoice = '';
        archiveChoice.onchange = async () => {
            if (!active() || archiveChoice.disabled) return;
            const requested = archiveChoice.value;
            archiveChoice.disabled = true;
            try {
                const result = await request('notifications/preferences/viewed-expiry', 'PUT', { days: requested ? Number(requested) : null });
                if (!active()) return;
                savedArchiveChoice = String(result.viewedExpiryDays ?? '');
                status.textContent = 'Archive interval saved.';
                etag = undefined; void poll();
            } catch {
                if (!active()) return;
                try {
                    const current = await request('notifications/preferences');
                    if (!active()) return;
                    savedArchiveChoice = String(current.viewedExpiryDays ?? '');
                    status.textContent = savedArchiveChoice === requested ? 'Archive interval saved.' : 'The saved archive interval is shown.';
                } catch {
                    if (active()) status.textContent = 'Could not check the archive interval. Reopen settings to try again.';
                    return;
                }
            }
            if (active()) { archiveChoice.value = savedArchiveChoice; archiveChoice.disabled = false; }
        };
        if(window.isSecureContext&&window.navigator?.serviceWorker&&window.PushManager&&window.Notification){
            const pushArea=element('section'),pushStatus=element('p','Loading browser notification settings…'),enablePush=element('button','Enable on this device'),disablePush=element('button','Disable on this device');
            const deviceLabel = 'Enable web push notifications';
            const deviceSwitch=element('button');deviceSwitch.className='notificationToggle';deviceSwitch.checked=false;deviceSwitch.setAttribute('role','switch');deviceSwitch.setAttribute('aria-label',deviceLabel+'?');deviceSwitch.setAttribute('aria-checked','false');
            const switchLabel=element('div');switchLabel.className='notificationPreference';switchLabel.append(element('span',deviceLabel),deviceSwitch);pushStatus.className='notificationDeviceStatus';pushStatus.setAttribute('role','status');
            pushArea.className = 'notificationSettingsCard';
            const privacy = element('p','Titles, descriptions and available artwork may appear on your lock screen.');
            privacy.className = 'notificationSettingHint';
            pushArea.hidden=true;deviceSwitch.disabled=true;enablePush.disabled=true;disablePush.disabled=true;pushArea.append(settingsHeading('This device','devices'),switchLabel,privacy,pushStatus);view.append(pushArea);
            const worker=url('notifications/push/sw.js'),scope=new URL('./',worker).href;pushScope=scope;
            let pushConfig;
            const refreshPush=async()=>{pushConfig=await request('notifications/push');if(!active())return;deviceConfig=pushConfig;const registration=await window.navigator.serviceWorker.getRegistration(scope),subscription=registration?.scope===scope?await registration.pushManager.getSubscription():null;
                const hash=subscription?[...new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(subscription.endpoint)))].map(v=>v.toString(16).padStart(2,'0')).join(''):null;
                if(!active())return;pushArea.hidden=!pushConfig.enabled;if(!pushConfig.enabled){devicePrompt?.remove();devicePrompt=null;}const enrolled=!!hash&&pushConfig.devices?.includes(hash);
                enablePush.disabled=!pushConfig.enabled||enrolled||window.Notification.permission==='denied';disablePush.disabled=!subscription;
                deviceSwitch.disabled=!pushConfig.enabled||!!pendingDeviceCleanup();deviceSwitch.checked=window.Notification.permission!=='denied'&&deviceChoice()!=='off'&&enrolled;
                deviceSwitch.setAttribute('aria-checked',String(deviceSwitch.checked));
                browserPushReady = deviceSwitch.checked && window.Notification.permission === 'granted';
                deviceSwitch.title=!pushConfig.enabled?'Disabled by the administrator':window.Notification.permission==='denied'?'Disabled by your browser. Allow notifications in site settings.':deviceSwitch.checked?'Enabled on this device':'Disabled on this device; in-app notifications remain available';
                pushStatus.textContent = pendingDeviceCleanup() ? 'Finishing device cleanup automatically.' :
                    window.Notification.permission === 'denied' ? 'Allow notifications in your browser’s site settings.' :
                    browserPushReady ? '' : 'Enable web push here to select a Push delivery mode.';
                paint();scheduleDeviceCleanup();};
            enablePush.onclick=async()=>{if(!active()||!pushConfig?.enabled)return;enablePush.disabled=true;const token=client().accessToken();try{
                devicePrompt?.remove();devicePrompt=null;
                deviceChoice('on');const valid=()=>active()&&token===client().accessToken();
                if(!await enrollDevice(pushConfig,valid,true))return;
                if(active()){browserPushReady=true;paint();pushStatus.textContent='';deviceSwitch.title='Enabled on this device';disablePush.disabled=false;enablePush.disabled=true;}
            }catch(error){if(active()){deviceChoice('off');scheduleDeviceCleanup();enablePush.disabled=!pushConfig?.enabled;pushStatus.textContent=window.Notification.permission==='denied'?'Blocked in browser settings.':error.name==='NotAllowedError'?'Permission not granted.':pendingDeviceCleanup()?'Could not enable Push. Finishing cleanup automatically.':'Could not enable Push. Try again.';}}};
            disablePush.onclick=async()=>{if(!active())return;const token=client().accessToken();disablePush.disabled=true;browserPushReady=false;paint();try{await disableDevicePush(()=>active()&&token===client().accessToken());if(active()){pushStatus.textContent='Enable web push here to select a Push delivery mode.';deviceSwitch.title='Disabled on this device; in-app notifications remain available';enablePush.disabled=!pushConfig?.enabled;}}catch(error){if(active()){pushStatus.textContent=error.message;disablePush.disabled=false;}}finally{scheduleDeviceCleanup();if(active())deviceSwitch.disabled=!pushConfig?.enabled||!!pendingDeviceCleanup();}};
            deviceSwitch.onchange=async()=>{if(!active())return;deviceSwitch.disabled=true;try{if(deviceSwitch.checked)await enablePush.onclick();else await disablePush.onclick();}finally{if(active()){deviceSwitch.checked=deviceChoice()!=='off'&&window.Notification.permission!=='denied';deviceSwitch.setAttribute('aria-checked',String(deviceSwitch.checked));deviceSwitch.disabled=!pushConfig?.enabled||!!pendingDeviceCleanup();}}};
            deviceSwitch.onclick=()=>{if(!active()||deviceSwitch.disabled)return;deviceSwitch.checked=!deviceSwitch.checked;return deviceSwitch.onchange();};
            void refreshPush().catch(()=>{if(active())pushStatus.textContent='Push notifications are unavailable.';});
            refreshDevicePanel=()=>{if(active())void refreshPush().catch(()=>{});};
        } else { void request('notifications/push').then(config=>{if(!active()||!config.enabled)return;const unavailable=element('section');unavailable.className='notificationSettingsCard';unavailable.append(element('h3','This device'),element('p','Push notifications are unavailable on this connection.'));view.insertBefore(unavailable, categoryPanel);}).catch(()=>{}); }
        const preferencesLoaded=request('notifications/preferences').then(current => {
            if (!active()) return;
            const canonical = rule => ({...rule,source:rule.source==='account-hub'&&(rule.type.startsWith('library.')||rule.type.startsWith('category.library.'))?'notifications':rule.source});
            const unique = new Map();
            for(const rule of [...current.preferences].sort((a,b)=>Number(a.source==='notifications')-Number(b.source==='notifications'))){const value=canonical(rule);unique.set(key(value),value);}
            savedArchiveChoice = String(current.viewedExpiryDays ?? '');
            archiveChoice.value = savedArchiveChoice; archiveChoice.disabled = false;
            rules = [...unique.values()];discordAvailable=current.discordAvailable!==false; loading = false; status.textContent = '';for(const row of view.querySelectorAll('[data-channel=discord]'))row.hidden=!discordAvailable; paint();
        }).catch(() => { if (active()) status.textContent = 'Could not load preferences. Reopen settings to try again.'; });
        const categoryPanel=element('section');categoryPanel.className='notificationCategorySection';categoryPanel.append(settingsHeading('Topics','category'));view.append(categoryPanel);
        void request('notifications/categories').then(async data=>{
            await preferencesLoaded;
            if(!active())return; catalogs=data.catalogs||[]; deliveryModes = data.deliveryModes || [];
            if (deliveryModes.length) {
                const help = element('details'), list = element('ul');
                for (const mode of deliveryModes) list.append(element('li', mode.label + ' — ' + mode.description));
                 help.append(element('summary', 'What the delivery modes do'), list,
                     element('p', 'To choose a Push mode, enable web push on this device. Important Push can also pop up while Jellyfin is open.'),
                    element('p', 'Turning off inbox & push can move new notices to Blocked. Critical alerts still reach the inbox and can use Important Push. Discord direct messages are separate.'));
                general.append(help);
            }
            const pluginPanels=new Map();
            for(const catalog of catalogs){const card=element('section');card.className='notificationSettingsCard notificationPluginCard';
                const appName = sourceName(catalog.source);
                const definitions = new Map((catalog.types || []).filter(type => type.type !== '*').map(type => [type.type, type]));
                for (const category of catalog.preferenceCategories || []) if (category.type !== '*')
                    definitions.set(category.type, { ...definitions.get(category.type), ...category });
                const types = [...definitions.values()], containers = new Map(), rendering = new Set();
                const description = types.length ? '' : catalog.types?.find(type => type.type === '*')?.description;
                const inline = types.length === 1 && !catalog.types?.some(type => type.type === '*');
                const master = preferenceRow(appName,catalog.source,'*','in-app',appName + ' notifications',card,{ importance: !inline, description });
                const expand=element('button','Categories');expand.className='emby-button button-flat notificationCategoryExpander';expand.setAttribute('aria-label',appName+' categories');expand.setAttribute('aria-expanded','false');
                const plugin=element('div');plugin.className='notificationAppCategories';plugin.hidden=true;expand.onclick=()=>{if(!active()||expand.disabled)return;plugin.hidden=!plugin.hidden;expand.setAttribute('aria-expanded',String(!plugin.hidden));};
                const hasGrouping=[...(catalog.types||[]),...(catalog.preferenceCategories||[])].some(type=>type.grouping?.available);
                const heading=element('div');heading.className='notificationColumnLabels'+(hasGrouping?'':' notificationColumnsWithoutGrouping');heading.append(expand);if(hasGrouping)heading.append(element('span','Group'));heading.append(element('span','Enable'));card.append(heading,plugin);
                pluginStates.push({master,card,expand,heading,content:plugin,inline,source:catalog.source});
                pluginPanels.set(catalog.source,plugin);
                const renderType=type=>{if(containers.has(type.type))return containers.get(type.type);if(rendering.has(type.type))return plugin;rendering.add(type.type);
                    const parent=types.find(value=>value.type===type.parentType),target=parent?renderType(parent):plugin,container=element('div');container.className=parent?'notificationNestedCategories':'notificationCategoryFamily';target.append(container);
                    for (const channel of type.channels || ['in-app']) {
                        const label = inline && Object.hasOwn(sourceNames, catalog.source) ? appName : type.name;
                        preferenceRow(label + (channel === 'discord' ? ' · Discord DM' : ''), catalog.source, type.type, channel,
                            label + (channel === 'discord' ? ' on Discord' : ''), container, { importance: channel === 'in-app', description: type.description || '' });
                    }
                    const children=element('div');container.append(children);containers.set(type.type,children);rendering.delete(type.type);return children;};
                for(const type of types)renderType(type);
                categoryPanel.append(card);
            }
            // Preserve controls for saved rules whose producer/type is temporarily absent.
            const saved = rules.filter(rule => !(rule.source==='notifications'&&rule.type==='category.library.all')&&!controls.some(entry => same(entry.rule, rule)));
            if (target && ![...controls.map(entry => entry.rule), ...saved].some(rule => same(rule, { ...target, channel: 'in-app' })))
                saved.push({ source: target.source, type: target.type, channel: 'in-app' });
            for (const rule of saved) {
                let target=pluginPanels.get(rule.source);
                if(!target){target=element('details');target.className='notificationAppCategories';target.append(element('summary',sourceName(rule.source)+' · saved settings'));pluginPanels.set(rule.source,target);categoryPanel.append(target);}
                preferenceRow((rule.type==='*'?'All app notifications':rule.type)+(rule.channel==='discord'?' · Discord DM':''),rule.source,rule.type,rule.channel,rule.source+' '+rule.type+' on '+rule.channel,target,{importance:rule.channel==='in-app'});
            }
            for (const state of pluginStates) {
                if (state.inline || !state.content.childElementCount) state.heading.remove();
                if (state.inline) state.content.hidden = false;
            }
            for(const row of view.querySelectorAll('[data-channel=discord]'))row.hidden=!discordAvailable;
            const scoped = target && controls.find(entry => entry.rule.source === target.source && entry.rule.type === target.type && entry.rule.channel === 'in-app');
            const state = target && pluginStates.find(state => state.source === target.source);
            const savedPanel = target && pluginPanels.get(target.source);
            if (savedPanel?.tagName === 'DETAILS') savedPanel.open = true;
            if (scoped && state && scoped !== state.master && !state.inline) {
                state.reveal = true;
                state.content.hidden = false;
                state.expand.setAttribute('aria-expanded', 'true');
            }
            paint();
            if (target) {
                const entry = scoped && !scoped.row.hidden ? scoped :
                    controls.find(entry => entry.rule.source === target.source && entry.rule.channel === 'in-app' && !entry.row.hidden);
                if (entry && !entry.row.hidden) {
                    entry.row.tabIndex = -1;
                    entry.row.classList.add('notificationPreferenceTarget');
                    entry.row.scrollIntoView?.({ block: 'nearest' });
                    (entry.importance && !entry.importance.disabled ? entry.importance : entry.button.disabled ? entry.row : entry.button).focus({ preventScroll: true });
                } else if (!entry) status.textContent = 'Settings for this notification are unavailable.';
            }
        }).catch(()=>{if(active())categoryPanel.append(element('p','App categories could not be loaded. Reopen settings to try again; your saved choices are unchanged.'));});
        // Do not hide or delete DeletionQueue's fallback bell. Expose its inbox through this surface
        // only when its adapter explicitly registers a reachable link and agrees to hand off mounting.
        const fallback = window.AccountHubLocalInbox;
        if (fallback && typeof fallback.href === 'string' && fallback.href.startsWith('#/')) {
            const link = element('a', 'DeletionQueue local notices'); link.href = fallback.href; body.append(link);
        }
    }
    const userButtonSelector = '.headerUserButton, [aria-controls="app-user-menu"]';
    function mount(checkHeader = true) {
        if (forbidden() || !client()?.accessToken?.() || !client()?.getCurrentUserId?.()) { clear(true); return false; }
        const nextIdentity = url('notifications') + ':' + client().getCurrentUserId(), nextToken=client().accessToken();
        if (identity !== nextIdentity || sessionToken !== nextToken) { clear(identity !== nextIdentity); paused = false; identity = nextIdentity;sessionToken=nextToken;pendingReads.clear();confirmedReads.clear();readAllPending=false;readAllNotice='';preferenceNotice='';preferenceWrite=undefined;
            if(window.isSecureContext&&window.navigator?.serviceWorker&&window.PushManager){
                const scope=new URL('./',url('notifications/push/sw.js')).href;pushScope=scope;const started=generation,token=client().accessToken();
                void request('notifications/push').then(async config=>{if(started!==generation||token!==client().accessToken())return;deviceConfig=config;if(pendingDeviceCleanup()){scheduleDeviceCleanup();return;}const registration=await window.navigator.serviceWorker.getRegistration(scope);if(registration?.scope===scope){const subscription=await registration.pushManager.getSubscription();if(subscription){const hash=[...new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(subscription.endpoint)))].map(v=>v.toString(16).padStart(2,'0')).join('');if(started!==generation||token!==client().accessToken())return;if(!config.enabled||!config.devices?.includes(hash)){await subscription.unsubscribe();await registration.unregister();}}}firstVisitPushChoice();}).catch(()=>{});
            }
        }
        if (!checkHeader && button?.isConnected && panel?.isConnected) return true;
        const anchor = [...document.querySelectorAll(userButtonSelector)].find(node => node.getClientRects().length && !node.closest('.videoOsdBottom'));
        if (panel && !panel.isConnected && document.body) document.body.append(panel);
        if (button?.isConnected) {
            if (anchor?.parentElement && button.parentElement !== anchor.parentElement) anchor.parentElement.insertBefore(button, anchor);
            return true;
        }
        if (!anchor?.parentElement || document.querySelector('[data-account-hub-bell]')) return false;
        button?.remove(); panel?.remove();
        button = element('button'); button.className = 'paper-icon-button-light headerButton'; button.dataset.accountHubBell = 'v1';
        button.dataset.notificationsBell = 'v1';
        button.setAttribute('aria-label', 'Notifications'); button.setAttribute('aria-expanded', 'false');
        button.setAttribute('aria-live', 'polite');
        button.setAttribute('aria-controls', 'account-hub-inbox');
        const badge = element('span'); badge.className = 'notificationBadge';
        badge.setAttribute('aria-hidden', 'true');
        button.append(icon('notifications'), badge);
        panel = element('div'); panel.id = 'account-hub-inbox'; panel.hidden = true;
        panel.className = 'dialog paperList accountHubInbox';
        panel.setAttribute('role', 'dialog'); panel.setAttribute('aria-label', 'Notifications'); panel.tabIndex = -1;
        // Non-modal: no focus trap that could interfere with Jellyfin navigation.
        panel.addEventListener('keydown', e => { if (e.key === 'Escape') { e.preventDefault(); close(); } });
        button.onclick = () => {
            applyDeviceDefault(true);
            if(!panel.hidden){close(false);return;}
            openInbox();
            if (skip > 0) resetInboxPage();
            render();
            void poll();
        };
        anchor.parentElement.insertBefore(button, anchor); document.body.append(panel); paintCount(unreadCount); render();
        return true;
    }
    function paintCount(count) {
        if (!button) return;
        count += localRows.filter(row => !row.read).length;
        const readAll = panel?.querySelector('.notificationReadAll');
        if (readAll) readAll.disabled = readAllPending || count === 0;
        const badge = button.querySelector('.notificationBadge');
        if (!badge || badge.dataset.count === String(count)) return;
        badge.dataset.count = String(count);
        badge.textContent = count > 99 ? '99+' : String(count);
        badge.hidden = !count;
        button.setAttribute('aria-label', 'Notifications, ' + count + ' unread');
    }
    async function poll() {
        clearTimeout(timer);
        timer = null;
        if (document.hidden || !mount() || paused || inFlight) return;
        const activeIdentity = identity;
        const activeGeneration = generation;
        const activeToken = sessionToken;
        const intent=takePush(),sequence=pushSequence;
        if (intent) {
            historyView=blockedView=false;historySearch=searchDraft='';
            resetInboxPage();openInbox();focusedRow=null;focusedId=intent.id==='open'?null:intent.id;focusPending=!!focusedId;
        }
        const query = inboxQuery;
        const current = () => identity === activeIdentity && generation === activeGeneration && inboxQuery === query &&
            activeToken === client()?.accessToken?.() && !forbidden();
        const append = loadMoreRequested; loadMoreRequested = false;
        inFlight = true;
        let inboxReceived = false;
        try {
            const refreshFocus=!!intent||!!focusedId;
            if(focusedId){
                try{
                     const target=await request('notifications/'+focusedId+'/open');if(sequence!==pushSequence||!current())return;
                    if(target.notification?.id?.toLowerCase()!==focusedId)throw Error('Invalid Push target');
                     if (confirmedReads.has(readKey(target.notification))) target.notification.read = true;
                     if (intent) markOpened(target.notification);
                     if(intent&&typeof target.destination==='string'&&target.destination){
                        const destination=resolveLink(target.destination),parsed=new URL(destination,location.href);
                        if(destination&&(target.destination.startsWith('#/')||target.destination.startsWith('web/index.html#/')||target.destination.startsWith('https://')&&parsed.protocol==='https:')&&!parsed.username&&!parsed.password){focusedId=focusedRow=null;location.href=destination;return;}
                    }
                    focusedRow=target.notification;if(intent){historyView=!!focusedRow.dismissed;expanded.add(focusedId);}else if(!!focusedRow.dismissed!==historyView){focusedId=focusedRow=null;}
                }catch(error){if(sequence!==pushSequence||!current()||paused)return;focusedRow=null;focusedId=null;focusPending=false;focusNotice=error.status===404?'This notification is no longer available for this account.':'Could not open that notification. Use Notifications to try again.';}
            }
            const path = offset => {
                const params = new URLSearchParams({ skip: offset, limit: 100 });
                if (blockedView) params.set('blocked', 'true');
                if (historyView) {
                    params.set('history', 'true');
                    if (historySearch) params.set('search', historySearch);
                }
                return 'notifications?' + params;
            };
            let response;
            if (!append && skip > 0) {
                // Revalidate every loaded page: do not retain admin/media rows
                // from an earlier page after the user's permissions change.
                const collected = [];
                for (let offset = Math.max(0,skip-400); offset <= skip; offset += 100) {
                     const page = await request(path(offset));
                     if (!current()) return;
                     collected.push(...page.notifications);
                    response = { ...page, notifications: collected, etag: undefined };
                    if (!page.hasMore) { skip = offset; break; }
                }
             } else response = await request(path(skip), 'GET', undefined, etag ? { 'If-None-Match': etag } : {});
             if (!current()) return;
            inboxReceived = true;
            const showState = inboxState !== 'ready' || !!inboxAccess;
            inboxState = 'ready'; inboxAccess = null;
            if (!response.unchanged) {
                const knownInvitations = new Set(rows.map(row => row.event.eventId));
                const newInvitation = !historyView && !blockedView && !append && response.notifications.some(row =>
                    isInvitationRequest(row.event) && row.event.commands?.some(command => command.interactive) && !knownInvitations.has(row.event.eventId));
                 const latest = response.notifications.map(row => confirmedReads.has(readKey(row)) ? { ...row, read: true } : row);
                 rows = append ? [...new Map([...rows, ...latest].map(row => [row.id, row])).values()].slice(-500) : latest;
                hasMore = response.hasMore ?? response.notifications.length === 100; etag = append ? undefined : response.etag; render(); showToast();
                if (newInvitation) window.dispatchEvent(new Event('account-hub-invite-notices-changed'));
             }else if(refreshFocus || showState)render();
            const count = await request('notifications/unread-count');
            if (!current()) return;
            unreadCount = count.count; paintCount(unreadCount);
            delay = 30000;
            void connectLive();
        } catch {
            if (current()) {
                if (append && !inboxReceived) skip = Math.max(0, skip - 100);
                delay = Math.min(delay * 2, 300000);
                if (!inboxReceived && !paused) { inboxState = 'error'; render(); }
            }
        }
        finally {
            inFlight = false;
            if (moreObserver && moreSentinel && hasMore && !panel?.hidden && !settingsView) { moreObserver.disconnect(); moreObserver.observe(moreSentinel); }
            // Navigation can occur while a request is in flight; don't strand the new view.
            if ((generation !== activeGeneration || query !== inboxQuery || liveDirty) && !paused) {
                liveDirty=false;timer=setTimeout(poll,0);
            }
        }
        if (!paused && current() && !timer) timer = setTimeout(poll, delay);
    }
    async function connectLive(){
        if(typeof window.WebSocket!=='function'||liveSocket||liveConnecting||liveTimer||paused||document.hidden||forbidden())return;
        const started=generation;liveConnecting=true;
        const retry=()=>{if(started!==generation||paused||forbidden())return;liveTimer=setTimeout(()=>{liveTimer=null;void connectLive();},liveBackoff);liveBackoff=Math.min(liveBackoff*2,300000);};
        try{
            const grant=await request('notifications/live-ticket','POST');if(started!==generation||paused)return;
            if(typeof grant.ticket!=='string'||!/^[A-F0-9]{64}$/.test(grant.ticket))throw Error('Invalid live grant');
            const address=new URL(url('notifications/live'),location.href);address.protocol=address.protocol==='https:'?'wss:':'ws:';
            const socket=new window.WebSocket(address.href,['notifications.v1','ticket.'+grant.ticket]);liveSocket=socket;
            socket.onopen=()=>{liveBackoff=1000;};
            // Revalidate the authorized projection without rebuilding identical rows.
            socket.onmessage=event=>{if(started!==generation||paused||event.data!=='changed')return;if(inFlight)liveDirty=true;else void poll();};
            socket.onclose=()=>{if(liveSocket===socket)liveSocket=null;retry();};
            socket.onerror=()=>socket.close();
        }catch{retry();}finally{if(started===generation)liveConnecting=false;}
    }
    const resume = () => { paused = false; poll(); refreshDevicePanel?.(); };
    // Settings refreshes can remove the focused control, returning focus to body.
    // Respect nested menus that consume Escape before closing the inbox.
    document.addEventListener('keydown', event => {
        if (event.key === 'Escape' && !event.defaultPrevented && !event.target.closest?.('dialog[open]') && panel && !panel.hidden) {
            event.preventDefault(); close();
        }
    });
    document.addEventListener('pointerdown', event => {
        for (const menu of panel?.querySelectorAll?.('.notificationOptions[open]') || []) if (!menu.contains(event.target)) menu.open = false;
        if (panel && !panel.hidden && !panel.contains(event.target) && !button?.contains(event.target) && !event.target.closest?.('dialog[open]')) close(false);
    }, true);
    window.addEventListener('focus', resume);
    window.addEventListener('resize', () => { closeMenus(); positionInbox(); });
    window.navigator?.serviceWorker?.addEventListener?.('message',event=>{
        const source=event.source?.scriptURL;
        if(typeof source!=='string'||!['Notifications','AccountHub'].some(owner=>source===client()?.getUrl?.(owner+'/api/v1/notifications/push/sw.js')))return;
        if(event.data?.type==='jellyfin.notification.open')queuePush(event.data.notificationId==null?'open':event.data.notificationId);
    });
    try{const launch=new URL(location.href),target=launch.searchParams.get('suiteNotification');if(target!==null){launch.searchParams.delete('suiteNotification');window.history?.replaceState?.(null,'',launch.href);queuePush(target);}}catch{}
    window.addEventListener('suite-notification-dismiss', () => close(false));
    window.addEventListener('suite-removal-changed', () => { etag = undefined; void poll(); });
    window.addEventListener('suite-notification-message', event => {
        // Transient UI feedback only. Never accepted as a server publication,
        // never persisted, and never shown across account/auth boundaries.
        if (!mount() || paused) return;
        const data = event.detail, user = String(client().getCurrentUserId()).replaceAll('-', '').toLowerCase();
        if (!data || String(data.userId).replaceAll('-', '').toLowerCase() !== user || typeof data.body !== 'string') return;
        localRows.unshift({ id: 'ui-' + (++localSequence), local: true, read: false, event: { title: String(data.title || 'Update').slice(0, 200), body: data.body.slice(0, 4000), occurredAt: new Date().toISOString() } });
        localRows = localRows.slice(0, 50); render(); paintCount(unreadCount);
    });
    window.addEventListener('hashchange', () => { clear(); resume(); });
    document.addEventListener('visibilitychange', () => { if (document.hidden) clearTimeout(timer); else resume(); });
    // Coalesce DOM remounts without network traffic on every mutation.
    let scheduled = false, headerChanged = false;
    new MutationObserver(records => {
        // Still check the session on every batch, but only force layout for toolbar changes.
        headerChanged ||= records.some(record => [...record.addedNodes, ...record.removedNodes]
            .some(node => node.matches?.(userButtonSelector) || node.querySelector?.(userButtonSelector)));
        if (scheduled) return; scheduled = true;
        requestAnimationFrame(() => {
            scheduled = false;
            const checkHeader = headerChanged;
            headerChanged = false;
            if (mount(checkHeader) && !timer && !inFlight && !paused) poll();
        });
    }).observe(document.documentElement, { subtree: true, childList: true });
    poll();
})();
