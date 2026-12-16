import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
const {JSDOM}=createRequire(new URL('../plugins/private-syncplay/package.json',import.meta.url))('jsdom');
const code=await readFile(new URL('../shared/Web/admin-ui.js',import.meta.url),'utf8');
const id='11111111-1111-4111-8111-111111111111';
const settle=async()=>{for(let index=0;index<12;index++)await new Promise(setImmediate);};
async function fixture({rowSource='notifications',denied=false,failureCode}={}){
    const dom=new JSDOM('<main class="suiteAdmin"></main>',{runScripts:'outside-only',url:'https://fixture.test/suite/web/index.html#/configurationpage?name=Notifications'}),w=dom.window,calls=[];
    w.ApiClient={accessToken:()=> 'native-session',getUrl:path=>'https://fixture.test/suite/'+path};
    w.fetch=async(url,options={})=>{if(!String(url).includes('/SuiteDiagnostics/'))return{ok:true,json:async()=>({})};calls.push({url,options});return{ok:!denied&&!failureCode,json:async()=>({ok:!denied&&!failureCode,error:failureCode?{code:failureCode,message:'PRIVATE_PROVIDER_DETAIL'}:undefined,data:{settings:{revision:3,minimumLevel:'info'},plugins:[{source:'notifications',page:'Notifications'},{source:'deletion-queue',page:'DeletionQueueAdmin'}],items:[{id,source:rowSource,level:'error',code:'native_denied',operation:'<img src=x onerror=alert(1)>',createdAt:new Date().toISOString(),frames:'Namespace.Method'}]}})};};
    w.eval(code);const root=w.document.querySelector('main');const dispose=w.SuiteAdminUI.mountDiagnostics(root,rowSource);await settle();return{w,calls,root,close:()=>{dispose();w.close();}};
}
test('diagnostics are lazy, native styled and render searchable details as plain text without any secret fields',async()=>{
    const f=await fixture();try{
        assert.equal(f.calls.length,0);const panel=f.root.querySelector('.suiteDiagnostics');assert(panel);panel.open=true;await settle();
        assert.equal(f.calls.length,1);assert.equal(f.calls[0].options.credentials,'omit');assert(f.calls[0].options.headers.Authorization.includes('native-session'));
        assert.equal(new URL(f.calls[0].url).searchParams.get('source'),'notifications');assert(panel.querySelector('table thead'));assert(panel.querySelector('[data-tone=danger]'));
        const all=panel.querySelector('[aria-label="Select all shown errors"]');all.checked=true;all.dispatchEvent(new f.w.Event('change'));assert(panel.querySelector('[data-diagnostic-id]').checked);
        const entry=panel.querySelector('tbody details');
        assert(!entry.querySelector('pre'));entry.open=true;await settle();
        assert(panel.textContent.includes('<img src=x onerror=alert(1)>'));assert.equal(panel.querySelectorAll('img,script').length,0);
        assert.equal(entry.querySelector('pre').textContent,'Namespace.Method');assert.equal(f.calls.length,1);
        assert.equal(panel.querySelector('[aria-label="Error ID"]').maxLength,36);assert.match(panel.textContent,/1,600 records.*90 days/);
        assert.equal(f.calls.filter(call=>call.options.method==='POST').length,0);
    }finally{f.close();}
});
test('exact error lookup bypasses the level filter but preserves plugin scope and stays in the same tab',async()=>{
    const f=await fixture({rowSource:'deletion-queue'});try{
        const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();
        panel.querySelector('[aria-label="Error ID"]').value=id;assert(!panel.querySelector('[aria-label="Plugin"]'));panel.querySelector('[aria-label="Level"]').value='critical';
        panel.querySelector('form').requestSubmit();await settle();
        assert.deepEqual(Object.fromEntries(new URL(f.calls.at(-1).url).searchParams),{id,source:'deletion-queue',level:'',skip:'0'});
        assert.match(panel.querySelector('tbody details[open]').textContent,/deletion-queue/);
        assert.equal(f.w.location.hash,'#/configurationpage?name=Notifications');
    }finally{f.close();}
});
test('clearing requires explicit confirmation and sends only selected IDs; recording level uses the shared revision',async()=>{
    const f=await fixture();try{
        const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();const find=text=>[...panel.querySelectorAll('button')].find(node=>node.textContent===text);
        find('Clear selected errors').click();await settle();assert.equal(f.calls.filter(call=>call.options.method==='POST').length,0);
        panel.querySelector('[data-diagnostic-id]').checked=true;panel.querySelector('[aria-label="Type CLEAR DIAGNOSTICS to clear selected errors"]').value='CLEAR DIAGNOSTICS';find('Clear selected errors').click();await settle();
        const clear=f.calls.find(call=>call.url.endsWith('/clear'));assert.deepEqual(JSON.parse(clear.options.body),{confirmation:'CLEAR DIAGNOSTICS',ids:[id]});
        panel.querySelector('[aria-label="Minimum recorded diagnostic level"]').value='debug';find('Save recording level').click();await settle();const settings=f.calls.find(call=>call.url.endsWith('/settings'));assert.deepEqual(JSON.parse(settings.options.body),{revision:3,minimumLevel:'debug'});
    }finally{f.close();}
});
test('denied diagnostics do not disclose rows or retry any application actions',async()=>{
    const f=await fixture({denied:true});try{const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();assert.match(panel.textContent,/administrator authorization is required/);assert.equal(panel.querySelectorAll('[data-diagnostic-id]').length,0);assert.equal(f.calls.length,1);assert.equal(f.calls[0].options.method,'GET');}finally{f.close();}
});
for(const [failureCode,expected]of [['diagnostics_busy',/Use Search errors again/],['diagnostics_unavailable',/restore its original diagnostics database and marker; do not reset history/],['__proto__',/administrator authorization is required/]])
test('diagnostics '+failureCode+' gives safe actionable feedback and recovers only on an explicit read',async()=>{
    const f=await fixture({failureCode});try{
        const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();
        assert.match(panel.textContent,expected);assert(!panel.textContent.includes('PRIVATE_PROVIDER_DETAIL'));assert.equal(panel.querySelectorAll('[data-diagnostic-id]').length,0);assert.equal(f.calls.length,1);
        if(failureCode==='diagnostics_busy')assert(!panel.textContent.includes('restore its original'));
        f.w.fetch=async(url,options={})=>{f.calls.push({url,options});return{ok:true,json:async()=>({ok:true,data:{settings:{revision:4,minimumLevel:'info'},plugins:[],items:[]}})};};
        panel.querySelector('form').dispatchEvent(new f.w.Event('submit',{bubbles:true,cancelable:true}));await settle();
        assert.equal(f.calls.length,2);assert(f.calls.every(call=>call.options.method==='GET'));assert.match(panel.textContent,/No matching retained records/);
    }finally{f.close();}
});
test('search submitted during the initial load is retained as a read-only lookup rather than silently dropped',async()=>{
    const f=await fixture({rowSource:'deletion-queue'});try{
        const original=f.w.fetch;let release,started=0;
        f.w.fetch=(...args)=>++started===1?new Promise(resolve=>{release=()=>original(...args).then(resolve);}):original(...args);
        const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();assert.equal(started,1);
        panel.querySelector('[aria-label="Error ID"]').value=id;
        panel.querySelector('form').dispatchEvent(new f.w.Event('submit',{bubbles:true,cancelable:true}));
        assert.equal(started,1);release();await settle();
        assert.equal(f.calls.length,2);assert.equal(new URL(f.calls[0].url).searchParams.get('id'),'');assert.equal(new URL(f.calls[1].url).searchParams.get('id'),id);
        assert.equal(f.w.location.hash,'#/configurationpage?name=Notifications');assert(panel.querySelector('tbody details[open]'));assert.equal(f.calls.filter(call=>call.options.method==='POST').length,0);
    }finally{f.close();}
});
test('typing an ID while a list request is pending does not inspect the older list as an exact result',async()=>{
    const f=await fixture({rowSource:'deletion-queue'});try{
        const original=f.w.fetch;let release;
        f.w.fetch=(...args)=>new Promise(resolve=>{release=()=>original(...args).then(resolve);});
        const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();panel.querySelector('[aria-label="Error ID"]').value=id;release();await settle();
        assert.equal(f.calls.length,1);assert(!panel.querySelector('tbody details[open]'));
    }finally{f.close();}
});
test('a failed search discards prior selections and cannot clear stale IDs',async()=>{
    const f=await fixture();try{
        const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();
        panel.querySelector('[data-diagnostic-id]').click();
        const proof=panel.querySelector('[aria-label="Type CLEAR DIAGNOSTICS to clear selected errors"]');
        proof.value='CLEAR DIAGNOSTICS';
        f.w.fetch=async(url,options)=>{f.calls.push({url,options});throw Error('offline');};
        panel.querySelector('form').requestSubmit();await settle();
        assert.equal(proof.value,'');assert(!panel.querySelector('[data-diagnostic-id]'));
        [...panel.querySelectorAll('button')].find(node=>node.textContent==='Clear selected errors').click();
        assert.deepEqual(f.calls.map(call=>call.options.method),['GET','GET']);
    }finally{f.close();}
});
test('closing diagnostics clears selected records and returning revalidates the scoped results',async()=>{
    const f=await fixture();try{
        const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();
        panel.querySelector('[aria-label="Error ID"]').value=id;
        f.root.dispatchEvent(new f.w.Event('suite-diagnostics-hide'));assert(!panel.querySelector('[data-diagnostic-id]'));
        f.root.dispatchEvent(new f.w.Event('suite-diagnostics-show'));await settle();
        assert.equal(panel.querySelector('[aria-label="Error ID"]').value,id);
        assert.equal(new URL(f.calls.at(-1).url).searchParams.get('id'),id);
    }finally{f.close();}
});
test('switching accounts while hidden drops the previous error lookup before reopening',async()=>{
    const f=await fixture();try{
        const panel=f.root.querySelector('.suiteDiagnostics');panel.open=true;await settle();
        const input=panel.querySelector('[aria-label="Error ID"]');input.value=id;
        f.root.dispatchEvent(new f.w.Event('suite-diagnostics-hide'));
        f.w.ApiClient.accessToken=()=> 'new-session';
        f.root.dispatchEvent(new f.w.Event('suite-diagnostics-show'));await settle();
        assert.equal(input.value,'');assert.equal(new URL(f.calls.at(-1).url).searchParams.get('id'),'');
        assert.equal(f.calls.length,2);
    }finally{f.close();}
});
test('a late previous-session response never renders records or enables clearing',async()=>{
    const f=await fixture();try{
        const panel=f.root.querySelector('.suiteDiagnostics'),original=f.w.fetch;let release;
        f.w.fetch=(...args)=>new Promise(resolve=>{release=()=>original(...args).then(resolve);});
        panel.open=true;await settle();assert(release);
        f.w.ApiClient.accessToken=()=> 'new-native-session';f.w.dispatchEvent(new f.w.Event('focus'));
        release();await settle();
        assert.match(panel.textContent,/Your session changed/);assert.equal(panel.querySelectorAll('[data-diagnostic-id]').length,0);
        [...panel.querySelectorAll('button')].find(node=>node.textContent==='Clear selected errors').click();
        assert.equal(f.calls.filter(call=>call.options.method==='POST').length,0);
    }finally{f.close();}
});
