import {test} from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {JSDOM} from 'jsdom';

const root=new URL('../../src/Jellyfin.Plugin.PrivateSyncPlay/Web/',import.meta.url);
const [ui,web]=await Promise.all(['ui.js','web.js'].map(n=>readFile(new URL(n,root),'utf8')));
const tick=()=>new Promise(resolve=>setImmediate(resolve));
const party='11111111-1111-1111-1111-111111111111',host='22222222-2222-2222-2222-222222222222',friend='33333333-3333-3333-3333-333333333333',guest='44444444-4444-4444-4444-444444444444';
async function setup(owner=true){
    const dom=new JSDOM('<html><body><header class="skinHeader"><div class="headerRight"><button class="paper-icon-button-light btnSyncPlay"></button></div></header></body></html>',
        {url:'https://media.example/jellyfin/web/index.html#/home',runScripts:'outside-only',pretendToBeVisual:true});
    const w=dom.window,d=w.document,calls=[];
    let now=0, timerId=0, savePolicy;
    const timers=new Map();
    w.setTimeout=(run,delay)=>{const id=++timerId;timers.set(id,{run,at:now+delay});return id;};
    w.clearTimeout=id=>timers.delete(id);
    async function advance(ms){
        now+=ms;
        for(const [id,{run,at}] of timers)if(at<=now){timers.delete(id);run();}
        await tick();
    }
    const data={id:party,capacity:8,policy:{allowJoins:true,allowGuests:true,participantsControlPlayback:true,participantsEditQueue:true},
        participants:[{id:host,name:'Host',kind:'account',sessions:1,isOwner:true},
            {id:friend,name:'Friend <img src=x>',kind:'account',sessions:2,isOwner:false,playbackAllowed:true,queueAllowed:true},
            {id:guest,name:'Guest ab1234',kind:'guest',sessions:1,isOwner:false,sharedInviteViewers:2}],blocked:[]};
    Object.defineProperty(d,'currentScript',{value:{src:'https://media.example/jellyfin/PrivateSyncPlay/assets/web.js'}});
    w.HTMLElement.prototype.getClientRects=()=>[{width:10,height:10}];w.setInterval=()=>1;
    w.HTMLDialogElement.prototype.showModal=function(){this.open=true;};w.HTMLDialogElement.prototype.close=function(){this.open=false;this.dispatchEvent(new w.Event('close'));};
    w.ApiClient={accessToken:()=> 'account-token',getUrl:p=>'https://media.example/jellyfin/'+p,ajax:async options=>{
        calls.push(options);const path=new URL(options.url).pathname;
        if(path.endsWith('/View'))return {
            me:{canInviteGuests:true,maxViewers:10,maxInviteUses:10,party:{id:party,mode:'Private',isOwner:owner,viewers:4,capacity:8,allowGuests:true,invites:[],canControlPlayback:false,canEditQueue:false}},
            parties:[], members:owner?structuredClone(data):{participants:data.participants.map(({name,kind,sessions,isOwner})=>({name,kind,sessions,isOwner}))}
        };
        if(path.endsWith('/Policy')){
            const body=JSON.parse(options.data);
            await savePolicy?.(body);
            for(const key of Object.keys(data.policy))data.policy[key]=body[key[0].toUpperCase()+key.slice(1)];
            data.capacity=body.MaxViewers;
        }
    }};
    w.eval(ui);w.eval(web);await tick();d.querySelector('.privateSyncPlayLauncher').click();await tick();await tick();
    const button=(label,parent=d)=>[...parent.querySelectorAll('button')].find(b=>b.textContent.trim()===label);
    const checkbox=(label,parent=d)=>[...parent.querySelectorAll('label')].find(l=>l.textContent===label)?.querySelector('input');
    const permissions=[...d.querySelectorAll('details')].find(section=>section.firstChild.textContent==='Party permissions');
    if(permissions)permissions.open=true;
    const limit=value=>{
        const input=permissions.querySelector('input[type=number]');
        input.value=value;input.dispatchEvent(new w.Event('input',{bubbles:true}));
    };
    const dialog=d.querySelector('dialog');
    return {dom,w,d,calls,data,button,checkbox,permissions,dialog,limit,advance,
        onPolicy:handler=>{savePolicy=handler;},mutations:()=>calls.filter(c=>c.type!=='GET'),
        policies:()=>calls.filter(c=>c.url.endsWith('/Policy')).map(c=>JSON.parse(c.data)),close:()=>w.close()};
}
test('owner sees a native participant table, scoped permissions and moderation, never raw identity/session secrets',async()=>{
    const p=await setup();try{
        assert(p.d.querySelector('table[aria-label="Party members"]'));assert.equal(p.d.querySelectorAll('tbody tr').length,3);
        assert(!p.d.querySelector('tbody img'));assert.equal(p.d.querySelector(`[data-participant="${friend}"] td`).textContent,'2');
        assert(!p.d.querySelector(`[data-participant="${host}"] button`));assert(p.d.querySelector('[data-psp-action="end-party"]'));
        assert.equal(p.d.querySelectorAll('input[id^="pspPartyFeature-"]').length,0);
        assert(!p.d.querySelector('input[id$="-pause"]'));assert.equal(p.mutations().length,0);
    }finally{p.close();}
});
test('non-owners have no management controls and never fetch the owner roster',async()=>{
    const p=await setup(false);try{
        assert(!p.calls.some(c=>c.url.endsWith('/Management')));assert(!p.d.querySelector('[data-psp-action="save-member-permissions"]'));
        assert(!p.d.querySelector('[data-psp-action="end-party"]'));assert(p.d.querySelector('dialog').textContent.includes('read only'));
    }finally{p.close();}
});
test('account permission changes are scoped to the opaque participant ID and cannot confer management rights',async()=>{
    const p=await setup();try{
        const row=p.d.querySelector(`[data-participant="${friend}"]`);row.querySelector('input').click();
        assert.equal(row.querySelectorAll('input')[1].closest('label').hidden,true);
        row.querySelector('[data-psp-action="save-member-permissions"]').click();await tick();await tick();
        const call=p.mutations()[0];assert(call.url.endsWith(`/Groups/${party}/Participants/${friend}/Permissions`));
        assert.deepEqual(JSON.parse(call.data),{Kind:'account',ControlPlayback:false,EditQueue:true});
        assert(!call.data.includes('UserId'));assert(!call.data.includes('Owner'));
    }finally{p.close();}
});
test('owner cannot configure guest player features at either party or individual level',async()=>{
    const p=await setup();try{
        const row=p.d.querySelector(`[data-participant="${guest}"]`);
        assert.equal(row.querySelectorAll('input,select').length,0);
        assert(!p.d.querySelector('[data-psp-action="save-guest-permissions"]'));
        assert(!p.button('Save permissions'));
    }finally{p.close();}
});
test('guest removal requires confirmation and warns that everyone on the shared link is affected',async()=>{
    const p=await setup();try{
        p.d.querySelector('[data-psp-action="kick-guest"]').click();await tick();
        const popup=[...p.d.querySelectorAll('dialog')].at(-1);assert(popup.textContent.includes('disconnects 2 guests'));assert(popup.textContent.includes('using the link'));
        assert.equal(p.mutations().length,0);p.button('Confirm',popup).click();await tick();await tick();
        assert.equal(p.mutations()[0].type,'DELETE');assert(p.mutations()[0].url.endsWith(`/Participants/${guest}`));
    }finally{p.close();}
});
test('party-wide edits debounce into a single scoped policy update and survive a live refresh',async()=>{
    const p=await setup();try{
        p.checkbox('Accept new viewers').click();
        await p.advance(250);
        p.limit('9');
        p.checkbox('Participants control playback').click();
        p.d.dispatchEvent(new p.w.Event('visibilitychange'));await tick();
        assert.equal(p.checkbox('Accept new viewers').checked,false);
        assert(p.checkbox('Participants edit the queue').closest('label').hidden);
        await p.advance(250);assert.deepEqual(p.policies(),[]);
        await p.advance(250);
        assert(p.mutations()[0].url.endsWith(`/Groups/${party}/Policy`));
        assert.deepEqual(p.policies(),[{AllowJoins:false,AllowGuests:true,ParticipantsControlPlayback:false,ParticipantsEditQueue:true,MaxViewers:9}]);
    }finally{p.close();}
});
for(const dismissal of ['Close','Escape','backdrop']){
    test(`${dismissal} saves the final draft immediately`,async()=>{
        const p=await setup();try{
            p.limit('9');p.limit('10');
            if(dismissal==='Close')p.button('Close').click();
            if(dismissal==='Escape'){
                const event=new p.w.Event('cancel',{cancelable:true});
                assert.equal(p.dialog.dispatchEvent(event),false);
            }
            if(dismissal==='backdrop'){
                p.dialog.dispatchEvent(new p.w.MouseEvent('pointerdown',{button:0,clientX:25}));
                p.dialog.dispatchEvent(new p.w.MouseEvent('click',{button:0,clientX:25}));
            }
            await tick();assert.equal(p.dialog.open,false);
            assert.deepEqual(p.policies().map(policy=>policy.MaxViewers),[10]);
            await p.advance(1000);assert.equal(p.policies().length,1);
        }finally{p.close();}
    });
}
test('closing waits for a pending save and writes newer edits in order',async()=>{
    const p=await setup();try{
        let resolve;
        p.onPolicy(()=>new Promise(done=>{resolve=done;}));
        p.limit('9');await p.advance(500);
        p.limit('8');await p.advance(500);
        p.button('Close').click();await tick();
        assert(p.dialog.open);
        assert.deepEqual(p.policies().map(policy=>policy.MaxViewers),[9]);
        p.onPolicy(undefined);resolve();await tick();
        assert.deepEqual(p.policies().map(policy=>policy.MaxViewers),[9,8]);
        assert.equal(p.dialog.open,false);
    }finally{p.close();}
});
test('an invalid limit stays open with an actionable error and is not sent',async()=>{
    const p=await setup();try{
        p.limit('');
        p.button('Close').click();await tick();
        assert(p.dialog.open);
        assert.match(p.permissions.querySelector('[role=alert]').textContent,/viewer limit/);
        assert.deepEqual(p.policies(),[]);
        p.limit('7');p.button('Close').click();await tick();
        assert.equal(p.policies()[0].MaxViewers,7);
        assert.equal(p.dialog.open,false);
    }finally{p.close();}
});
test('an uncertain save is shown and does not replay the submitted policy or queued edits',async()=>{
    const p=await setup();try{
        let reject;
        p.onPolicy(()=>new Promise((_,fail)=>{reject=fail;}));
        p.limit('9');await p.advance(500);
        p.limit('10');p.button('Close').click();
        reject(new Error('Connection lost'));await tick();
        assert(p.dialog.open);
        assert.match(p.permissions.querySelector('[role=alert]').textContent,/Could not confirm/);
        await p.advance(1000);assert.deepEqual(p.policies().map(policy=>policy.MaxViewers),[9]);
        p.button('Close').click();await tick();
        assert.equal(p.dialog.open,false);
    }finally{p.close();}
});
test('disabling guest access requires inline confirmation, and cancelling restores the checked switch',async()=>{
    const p=await setup();try{
        const guests=p.checkbox('Allow guest access');
        guests.click();
        const cancel=p.button('Cancel',p.permissions);
        assert.equal(p.d.querySelectorAll('dialog[open]').length,1);
        assert(guests.closest('[inert]'));
        assert.equal(p.d.activeElement,cancel);
        assert.match(p.d.getElementById(cancel.getAttribute('aria-describedby')).textContent,/disconnect.*revoked permanently/);
        await p.advance(1000);assert.deepEqual(p.policies(),[]);
        cancel.click();await tick();
        assert(guests.checked);
        assert.equal(p.d.activeElement,guests);
        assert(cancel.closest('[hidden]'));
        guests.click();
        p.dialog.dispatchEvent(new p.w.Event('cancel',{cancelable:true}));await tick();
        assert(p.dialog.open);
        assert(guests.checked);
        assert.equal(p.d.activeElement,guests);
        guests.click();p.button('Disable guests',p.permissions).click();await tick();
        assert.deepEqual(p.policies(),[]);
        p.button('Close').click();await tick();
        assert.equal(p.policies()[0].AllowGuests,false);
        assert.equal(p.policies()[0].MaxViewers,8);
    }finally{p.close();}
});
test('closing with an unconfirmed guest disable saves other edits without disabling guests',async()=>{
    const p=await setup();try{
        p.limit('9');p.checkbox('Allow guest access').click();
        p.button('Close').click();await tick();
        assert.equal(p.policies()[0].MaxViewers,9);
        assert.equal(p.policies()[0].AllowGuests,true);
    }finally{p.close();}
});
test('navigation discards a queued save from the old view',async()=>{
    const p=await setup();try{
        p.limit('9');p.w.dispatchEvent(new p.w.Event('hashchange'));
        await p.advance(1000);
        assert.equal(p.dialog.open,false);
        assert.deepEqual(p.policies(),[]);
    }finally{p.close();}
});
test('ending the party still requires confirmation',async()=>{
    const p=await setup();try{
        const end=p.d.querySelector('[data-psp-action="end-party"]');
        end.click();await tick();
        const dismissed=[...p.d.querySelectorAll('dialog')].at(-1);
        dismissed.dispatchEvent(new p.w.MouseEvent('pointerdown',{button:0,clientX:25}));
        dismissed.dispatchEvent(new p.w.MouseEvent('click',{button:0,clientX:25}));
        await tick();
        assert.equal(dismissed.open,false);
        assert(p.dialog.open);
        assert.equal(p.mutations().length,0);
        end.click();await tick();
        const popup=[...p.d.querySelectorAll('dialog')].at(-1);
        p.button('End party',popup).click();await tick();
        assert(p.mutations().some(c=>c.type==='DELETE' && c.url.endsWith('/Groups/'+party)));
    }finally{p.close();}
});
