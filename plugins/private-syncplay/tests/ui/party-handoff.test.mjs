import {test} from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {JSDOM} from 'jsdom';

const root=new URL('../../src/Jellyfin.Plugin.PrivateSyncPlay/Web/',import.meta.url);
const [ui,web]=await Promise.all(['ui.js','web.js'].map(n=>readFile(new URL(n,root),'utf8')));
const tick=()=>new Promise(resolve=>setImmediate(resolve));
async function setup({owner=false,clipboardDenied=false,invite=false,navigate=false,fail=false,unmanaged=false,administrator=false}={}) {
    const dom=new JSDOM('<header class="skinHeader"><div class="headerRight"><button class="btnSyncPlay"></button></div></header>',
        {url:'https://media.example/jellyfin/web/index.html#/home',runScripts:'outside-only'});
    const w=dom.window,d=w.document,calls=[],copies=[];
    const state={ready:true,navigate,fail,sequence:0,invites:[],unmanaged};
    Object.defineProperty(d,'currentScript',{value:{src:'https://media.example/jellyfin/PrivateSyncPlay/assets/web.js'}});
    w.HTMLElement.prototype.getClientRects=()=>[{width:10,height:10}];
    w.HTMLDialogElement.prototype.showModal=function(){this.open=true;};
    w.HTMLDialogElement.prototype.close=function(){this.open=false;this.dispatchEvent(new w.Event('close'));};
    Object.defineProperty(w.navigator,'clipboard',{value:{writeText:async text=>{if(clipboardDenied)throw new Error('denied');copies.push(text);}}});
    w.ApiClient={accessToken:()=> 'account-token',getUrl:p=>'https://media.example/jellyfin/'+p,ajax:async options=>{
        calls.push(options);const path=new URL(options.url).pathname;
        if(options.type==='GET') {
            if(path.endsWith('/Me') || path.endsWith('/View')) {
                if (state.holdRead) await state.holdRead;
                const me = {realtimeReady:state.ready, unmanagedGroup:state.unmanaged, defaultMode:'Public', defaultPartyName:"Member's party", canCreatePublic:true,canCreatePrivate:true,maxViewers:8,maxInviteUses:4,canInviteGuests:true,
                    party:state.created || (owner?{id:'party',name:'Friends',isOwner:true,mode:'Private',viewers:1,capacity:8,allowGuests:true,invites:structuredClone(state.invites)}:null)};
                const parties = [{id:'public-group',name:'Movie night',mode:'Public',state:'Idle',viewers:6,capacity:8,
                    avatars:Array.from({length:6},(_,i)=>({name:`Viewer ${i+1}`})),canJoin:true}];
                if (administrator) parties.push({id:'private-group',name:'Private screening',mode:'Private',state:'Idle',canJoin:true});
                return path.endsWith('/Me') ? me : {me,parties,canBrowsePrivateParties:administrator,
                    members:{policy:{allowJoins:true,allowGuests:true},participants:[],blocked:[],capacity:8}};
            }
        }
        if(path.endsWith('/Invites')&&options.type==='POST'){
            const data=JSON.parse(options.data), id='invite-'+(++state.sequence);
            state.invites.push({id,allowGuests:data.AllowGuests,uses:0,maxUses:data.MaxUses,expiresAt:data.ExpiresAt});
            return {id,token:String(state.sequence).repeat(64)};
        }
        if(path.includes('/Invites/')&&options.type==='DELETE')state.invites=state.invites.filter(i=>i.id!==path.split('/').at(-1));
        if(path.endsWith('/SyncPlay/Leave')&&options.type==='POST'){state.unmanaged=false;return;}
        if(path.endsWith('/PrivateSyncPlay/Groups')&&options.type==='POST'){
            const body=JSON.parse(options.data);
            state.created={id:'new-party',name:body.Name,isOwner:true,mode:body.Mode===0?'Public':'Private',viewers:1,capacity:body.MaxViewers,invites:[]};
            if(state.fail)throw new Error('response lost');
            return {groupId:state.created.id};
        }
        if(options.type==='POST') {
            assert.equal(d.querySelectorAll('dialog').length,0,'Release dialogs before the native mutation');
            const event=new w.Event('command',{cancelable:true});w.dispatchEvent(event);
            assert.equal(event.defaultPrevented,false,'Release native command guard');
            if(state.navigate)w.dispatchEvent(new w.Event('hashchange'));
            if(state.fail)throw new Error('response lost');
        }
    }};
    const key='PrivateSyncPlay.Invite:/jellyfin/PrivateSyncPlay/';
    if(invite)w.sessionStorage.setItem(key,JSON.stringify({token:'A'.repeat(64),expires:Date.now()+60000}));
    w.eval(ui);w.eval(web);await tick();
    const button=label=>[...d.querySelectorAll('button')].find(b=>b.textContent.trim()===label);
    if(!invite){d.querySelector('.privateSyncPlayLauncher').click();await tick();await tick();}
    return {w,d,calls,copies,state,key,button,refresh:()=>w.dispatchEvent(new w.Event('focus')),close:()=>w.close()};
}

test('new invitations auto-copy BaseUrl-aware links, hide the options, and remove revoked secrets and controls',async()=>{
    const p=await setup({owner:true});try {
        p.w.Date.now=()=>Date.UTC(2026,0,1);
        p.d.querySelector('input[placeholder="No expiry"]').value='120';
        p.d.querySelector('[role="switch"]').click();
        p.button('Create invite link').click();await tick();
        const old=p.d.querySelector('.privateSyncPlayInviteResult input');
        assert.equal(JSON.parse(p.calls.find(c=>c.type==='POST').data).AllowGuests,true);
        assert.equal(p.copies[0],'https://media.example/jellyfin/PrivateSyncPlay/Watch#'+'1'.repeat(64));
        assert(p.button('Create invite link').closest('[hidden]'));
        assert([...p.d.querySelectorAll('summary')].find(s=>s.textContent==='Link options').closest('[hidden]'));
        p.button('Done').click();await tick();
        assert.equal(p.d.querySelector('time').textContent,'Expires in 2 hours');
        p.button('Create invite link').click();await tick();
        assert.equal(old.value,'');assert.equal(old.isConnected,false);
        assert.equal(p.d.querySelectorAll('.privateSyncPlayInviteResult input').length,1);
        assert.equal(p.copies.length,2);
        p.d.querySelector('.privateSyncPlayInviteResult .button-delete').click();await tick();
        assert.equal(p.d.querySelector('.privateSyncPlayInviteResult').childElementCount,0);
        assert.equal(p.button('Copy'),undefined);
        assert.equal(p.d.querySelectorAll('dialog').length,1);
        assert(p.calls.some(c=>c.type==='DELETE'&&c.url.endsWith('/Invites/invite-2')));
        p.button('Revoke').click();await tick();
        assert(p.calls.some(c=>c.type==='DELETE'&&c.url.endsWith('/Invites/invite-1')));
        assert.equal(p.d.querySelectorAll('dialog').length,1);
    }finally{p.close();}
});
test('clipboard denial keeps the one created invitation selected for manual copying',async()=>{
    const p=await setup({owner:true,clipboardDenied:true});try {
        p.button('Create invite link').click();await tick();
        const input=p.d.querySelector('.privateSyncPlayInviteResult input');
        assert.equal(p.d.activeElement,input);assert.equal(input.selectionEnd,input.value.length);
        assert(p.d.querySelector('[data-psp-status]').textContent.includes('manually'));
        p.button('Copy').click();await tick();
        assert.equal(p.calls.filter(c=>c.type==='POST'&&c.url.endsWith('/Invites')).length,1);
        p.button('Close').click();await tick();assert.equal(input.value,'');
    }finally{p.close();}
});
test('an unmanaged native group has a native leave action without plugin ownership or invitations',async()=>{
    const p=await setup({unmanaged:true});try {
        assert(p.d.querySelector('dialog').textContent.includes('doesn’t manage'));
        assert.equal(p.button('Create invite link'),undefined);
        p.button('Leave SyncPlay group').click();await tick();
        assert.equal(new URL(p.calls.find(c=>c.type==='POST').url).pathname,'/jellyfin/SyncPlay/Leave');
        assert.equal(p.button('Leave SyncPlay group'),undefined);
    }finally{p.close();}
});
test('one party list shows a Private badge and routes its join through administrator authorization',async()=>{
    const p=await setup({administrator:true});try {
        const tables = p.d.querySelectorAll('table');
        assert.equal(tables.length,1);
        const row = tables[0].querySelector('[data-key="private-group"]');
        assert.equal(row.querySelector('.privateSyncPlayBadge').textContent,'Private');
        assert.equal(tables[0].querySelector('[data-key="public-group"] .privateSyncPlayBadge'),null);
        const publicRow=tables[0].querySelector('[data-key="public-group"]');
        assert.equal(publicRow.querySelector('.privateSyncPlayViewerCount').textContent,'6/8');
        assert.equal(publicRow.querySelectorAll('.privateSyncPlayAvatar').length,4);
        row.querySelector('button').click();await tick();await tick();
        assert.equal(new URL(p.calls.find(c=>c.type==='POST').url).pathname,'/jellyfin/PrivateSyncPlay/Groups/private-group/AdministratorJoin');
    }finally{p.close();}
});
for(const fail of [false,true]) {
    test(`creation ${fail?'with a lost response':'with a confirmed response'} refreshes the same open dialog without resending`,async()=>{
        const p=await setup({fail});try {
            const dialog=p.d.querySelector('dialog[open]');
            const input=dialog.querySelector('input[maxlength="200"]');
            assert.equal(input.value,"Member's party");
            const visibility=[...dialog.querySelectorAll('select')].find(field=>field.labels[0]?.textContent==='Visibility');
            assert.equal(visibility.value,'Public');
            visibility.value='Private';
            p.state.ready=false;p.button('Create').click();await tick();
            assert.equal(p.calls.filter(call=>call.type==='POST').length,0);
            assert.match(dialog.querySelector('[role="alert"]').textContent,/still connecting/);
            p.state.ready=true;p.button('Create').click();await tick();await tick();
            const posts=p.calls.filter(call=>call.type==='POST');
            assert.equal(posts.length,1);
            assert.equal(JSON.parse(posts[0].data).Name,"Member's party");
            assert.equal(JSON.parse(posts[0].data).Mode,1);
            assert.equal(p.d.querySelector('dialog[open]'),dialog);
            assert.equal(dialog.querySelector('h2').textContent,"Member's party");
            assert(dialog.querySelector('table[aria-label="Public parties"]').closest('[hidden]'));
            assert(p.button('Create invite link'));
            assert.equal(p.button('Create'),undefined);
        }finally{p.close();}
    });
}
for(const label of ['Join','Join by code']) {
    test(`${label} waits for realtime readiness and hands off without reopening over native navigation`,async()=>{
        const p=await setup();try {
            const input=[...p.d.querySelectorAll('input')].find(i=>i.maxLength===8);input.value='ABCD2345';
            assert.equal(p.d.querySelector('input[maxlength="200"]').value,"Member's party");
            p.state.ready=false;p.button(label).click();await tick();
            assert.equal(p.calls.filter(c=>c.type==='POST').length,0);
            assert(p.d.querySelector('[data-psp-status]').textContent.includes('Your device is still connecting'));
            p.state.ready=true;p.state.navigate=true;p.button(label).click();await tick();await tick();
            const posts=p.calls.filter(c=>c.type==='POST');assert.equal(posts.length,1);
            if(label==='Join by code')assert.equal(JSON.parse(posts[0].data).Code,'ABCD2345');
            assert.equal(p.d.querySelectorAll('dialog').length,0);
        }finally{p.close();}
    });
}
test('only one join may be pending and closing the panel before readiness cancels it', async () => {
    const p = await setup();
    try {
        let release;
        p.state.holdRead = new Promise(resolve => { release = resolve; });
        const reads = p.calls.length;
        p.d.querySelector('input[maxlength="200"]').value='Movie night';
        p.button('Join').click();
        p.button('Create').click();
        assert.equal(p.calls.length, reads + 1);
        p.button('Close').click();
        release();
        await tick();
        assert(!p.calls.some(call => call.type === 'POST'));
    } finally { p.close(); }
});
test('mounting playback keeps party commands in the header and leaves player settings alone', async () => {
    const p = await setup({owner:true});
    try {
        p.button('Close').click();
        const player = p.d.createElement('div');
        player.id = 'videoOsdPage';
        player.innerHTML = '<div class="videoOsdBottom-maincontrols"><div class="buttons"><button class="btnVideoOsdSettings"></button></div></div>';
        let nativeClicks = 0;
        player.querySelector('button').onclick = () => nativeClicks++;
        const reads = p.calls.length;
        p.d.body.append(player);
        await tick();
        assert.equal(p.calls.length, reads, 'Mounting the player must not start party requests');
        assert.equal(player.querySelector('.privateSyncPlayLauncher'), null);
        const launcher = p.d.querySelector('header button[aria-label="Watch parties"]');
        assert(launcher);
        assert.equal(player.querySelectorAll('.btnVideoOsdSettings').length, 1);
        launcher.click();
        await tick();
        assert.equal(nativeClicks, 0);
        assert(p.button('Leave party'));
        assert.equal(p.d.querySelector('dialog[open]')?.getAttribute('aria-labelledby') != null, true);
    } finally { p.close(); }
});
for(const navigate of [false,true]) {
    test(`invitation mutation is never replayed after ${navigate?'native navigation':'a lost response'}`,async()=>{
        const p=await setup({invite:true,navigate,fail:true});try {
            p.w.Date.now=()=>Date.now()+60000;p.refresh();await tick();
            assert.equal(p.calls.filter(c=>c.type==='POST'&&c.url.endsWith('/JoinInvite')).length,1);
            assert.equal(p.w.sessionStorage.getItem(p.key),null);
            assert.equal(p.d.querySelectorAll('dialog').length,navigate?0:1);
        }finally{p.close();}
    });
}
