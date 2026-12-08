import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
const require=createRequire(new URL('../plugins/private-syncplay/package.json',import.meta.url));
const { JSDOM }=require('jsdom');
const script=await readFile(new URL('../modules/notifications/src/AccountHub.Notifications/Web/settings.js',import.meta.url),'utf8');
const tick=()=>new Promise(resolve=>setTimeout(resolve,15));
async function fixture(fail=false,deliveryHealth){
    const dom=new JSDOM('<main></main><aside></aside>',{runScripts:'outside-only'}),root=dom.window.document.querySelector('main'),diagnostics=dom.window.document.querySelector('aside'),calls=[];
    let enabled=false,revision=0,defaultOn=false,consentMessage='Would you like to allow us to send you push notifications? You can turn this off at any time';
    dom.window.eval(script);
    await dom.window.AccountHubNotificationSettings.mount(root,async(path,method,body)=>{
        calls.push({path,method,body});
        if(path.endsWith('/push')){
            if(method==='PUT'){if(fail)throw Error('offline');assert.equal(body.revision,revision);enabled=body.enabled;defaultOn=body.defaultOn;consentMessage=body.consentMessage;revision++;}
            return{enabled,revision,defaultOn,consentMessage,deliveryHealth};
        }
        if(path.includes('/deliveries'))return{deliveries:[]};
        if(path.endsWith('/types'))return{catalogs:[]};
        return{revision:0,routes:[],notificationDays:90};
    },{diagnostics});
    return{dom,root,diagnostics,calls};
}
test('browser notification controls autosave consent text without accepting contact or URL overrides',async()=>{
    const f=await fixture();try{
        const panel=[...f.root.querySelectorAll('section')].find(e=>e.querySelector('h3')?.textContent==='Push notifications');
        const toggle=panel.querySelector('input');assert.equal(toggle.type,'checkbox');assert.equal(toggle.disabled,false);
        const message=panel.querySelector('input:not([type=checkbox])');assert(message);assert.equal(message.type,'text');assert.equal(panel.querySelectorAll('button').length,0);
        toggle.checked=true;toggle.dispatchEvent(new f.dom.window.Event('change'));await tick();
        const write=f.calls.find(c=>c.method==='PUT');assert.deepEqual(Object.keys(write.body).sort(),['consentMessage','defaultOn','enabled','revision']);assert.equal(write.body.enabled,true);
        const defaults=panel.querySelectorAll('input')[1];defaults.checked=true;defaults.dispatchEvent(new f.dom.window.Event('change'));await tick();assert.equal(f.calls.filter(c=>c.method==='PUT').at(-1).body.defaultOn,true);assert.equal(defaults.checked,true);
        assert.match(panel.querySelector('p:not([hidden])').textContent,/Turning push off removes enrolled devices/);assert.equal(toggle.checked,true);
        message.value='<script>Custom consent?</script>';message.dispatchEvent(new f.dom.window.Event('change'));await tick();assert.equal(f.calls.filter(c=>c.method==='PUT').at(-1).body.consentMessage,message.value);assert.equal(panel.querySelector('script'),null);
    }finally{f.dom.window.close();}
});
test('a failed automatic save restores the real saved toggle state',async()=>{
    const f=await fixture(true);try{const toggle=[...f.root.querySelectorAll('section')].find(e=>e.querySelector('h3')?.textContent==='Push notifications').querySelector('input');toggle.checked=true;toggle.dispatchEvent(new f.dom.window.Event('change'));await tick();assert.equal(toggle.checked,false);assert.equal(toggle.disabled,false);assert.match(toggle.closest('section').textContent,/Could not save/);}finally{f.dom.window.close();}
});
test('claimed or uncertain Push status never exposes an automatic resend or reset control',async()=>{
    const f=await fixture(false,{pending:0,claimedOrNeedsReview:2,failed:1});
    try{
        const panel=[...f.root.querySelectorAll('section')].find(e=>e.querySelector('h3')?.textContent==='Push notifications');
        assert.doesNotMatch(panel.textContent,/in progress or needing review/);
        assert.match(f.diagnostics.textContent,/in progress or needing review: 2/);assert.match(f.diagnostics.textContent,/not automatically resent/);
        assert.equal(f.calls.filter(c=>c.method==='PUT'||c.method==='POST').length,0);
        const toggle=panel.querySelector('input');toggle.checked=true;toggle.dispatchEvent(new f.dom.window.Event('change'));await tick();
        toggle.checked=false;toggle.dispatchEvent(new f.dom.window.Event('change'));await tick();
        assert.match(f.diagnostics.textContent,/turning notifications off keeps their history/);assert.equal(panel.querySelectorAll('button').length,0);
        for(const call of f.calls.filter(c=>c.method==='PUT'))assert.deepEqual(Object.keys(call.body).sort(),['consentMessage','defaultOn','enabled','revision']);
    }finally{f.dom.window.close();}
});
