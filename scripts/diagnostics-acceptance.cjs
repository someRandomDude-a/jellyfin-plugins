// Installed disposable fixture only. Never load .env or send external messages.
const assert=require('node:assert/strict');
const {writeFile}=require('node:fs/promises');
const {chromium}=require('playwright');
const {openBrowserRelay}=require('./browser-relay.cjs');
(async()=>{
    assert.equal(process.env.DISPOSABLE_THEME_TEST,'true');
    const upstream=new URL(process.env.THEME_TEST_BASE_URL);
    assert(['127.0.0.1','localhost'].includes(upstream.hostname));
    const relay=await openBrowserRelay(upstream),browser=await chromium.launch({headless:true});
    let phase='login';const pageErrors=new Map();
    const countError=stage=>pageErrors.set(stage,(pageErrors.get(stage)??0)+1);
    try{
        const context=await browser.newContext(),page=await context.newPage();
        page.on('pageerror',()=>countError(phase));
        const start=process.env.DIAGNOSTICS_START_PAGE||'Notifications',base=relay.baseUrl;
        await page.goto(base+'/web/index.html#/configurationpage?name='+start);
        await page.locator('#txtManualName').fill('suite-admin');
        await page.locator('#txtManualPassword').fill('Disposable-Only-Suite-9714!');
        await page.locator('#txtManualPassword').press('Enter');
        const pageRoots={AccountHub:'account-hub',Notifications:'notifications',DiscordBridge:'discord',privateSyncPlay:'private-syncplay',DeletionQueueAdmin:'deletion-queue'};
        let pluginPage=start;
        const root=()=>page.locator('[data-suite-plugin="'+pageRoots[pluginPage]+'"]');
        let unified=false;
        const panel=()=>(unified?page.locator('#jmDiagnostics'):root()).locator('.suiteDiagnostics:visible');
        let discordDraftCleared=false;
        const openFromSettings=async()=>{
            await root().waitFor();
            unified=!!await root().getAttribute('data-manager-id');
            const tab=unified?root().getByRole('link',{name:'Diagnostics',exact:true}):root().getByRole('tab',{name:'Diagnostics',exact:true});
            await tab.waitFor();
            assert(await tab.evaluate(node=>node===node.parentElement.lastElementChild));
            assert.equal(await panel().count(),0);
            const hash=new URL(page.url()).hash;
            if(pluginPage==='DiscordBridge'){
                await root().locator('.bridgeToken').fill('synthetic-unsaved-token');
                await root().locator('.bridgeProof').evaluate(input=>{input.value='synthetic-unsaved-proof';});
            }
            await tab.click();
            if(unified)await page.locator('#jmSource').selectOption(pluginPage==='DiscordBridge'?'discord-bridge':pageRoots[pluginPage]);
            await panel().waitFor();
            assert.equal(new URL(page.url()).hash,unified?'#/configurationpage?name=ManagerDiagnostics':hash);
            if(pluginPage==='DiscordBridge'){
                assert(await root().locator('.bridgeToken,.bridgeProof').evaluateAll(fields=>fields.every(field=>!field.value)));
                discordDraftCleared=true;
            }
        };
        phase='navigate-from-plugin-settings';
        await openFromSettings();
        await panel().waitFor();
        const api=(path,method='GET',body)=>page.evaluate(async({path,method,body})=>{
            const response=await fetch(ApiClient.getUrl('SuiteDiagnostics/api/v1/'+path),{method,credentials:'omit',cache:'no-store',headers:{Authorization:'MediaBrowser Token="'+ApiClient.accessToken()+'"',...(body?{'Content-Type':'application/json'}:{})},body:body?JSON.stringify(body):undefined});
            const value=await response.json();if(!response.ok||value.ok!==true)throw Error('Disposable diagnostics request rejected');return value.data;
        },{path,method,body});
        const before=await api('errors');
        const owner=before.plugins.find(plugin=>plugin.page===start);assert(owner);
        const prefixes={'account-hub':'AccountHub/api/v1/workspace','notifications':'Notifications/api/v1/settings/notifications','discord-bridge':'DiscordBridge/admin/v1/settings','private-syncplay':'PrivateSyncPlay/admin/account-hub/v1/settings','deletion-queue':'DeletionQueue/admin/status'};
        phase='create-opaque-failure';
        const opaqueError=async path=>page.evaluate(async endpoint=>{const response=await fetch(ApiClient.getUrl(endpoint),{credentials:'omit',cache:'no-store'});if(![401,403].includes(response.status))throw Error('Anonymous disposable request was not denied');return response.headers.get('X-Suite-Error-Id');},path);
        const id=await opaqueError(prefixes[owner.source]);
        assert.match(id||'',/^[a-f0-9-]{36}$/i);
        phase='plugin-scoped-lookup';
        await panel().locator(':scope > summary').click();
        await panel().getByLabel('Error ID',{exact:true}).fill(id);
        await panel().getByRole('button',{name:'Search errors',exact:true}).click();
        await panel().locator('[role=status]').filter({hasText:/^1 record shown\.$/}).waitFor();
        assert.equal(new URL(page.url()).hash,'#/configurationpage?name='+(unified?'ManagerDiagnostics':start));
        const row=panel().locator('tbody tr').filter({has:page.locator('input[data-diagnostic-id="'+id+'"]')});
        const record=row.locator('details');
        await record.waitFor();
        assert(await record.evaluate(node=>node.open));
        assert.equal(await panel().locator('input[data-diagnostic-id]').count(),1);
        assert((await record.textContent()).includes(owner.source));
        assert(await page.evaluate(()=>![...document.querySelectorAll('.suiteDiagnostics')].some(node=>node.textContent.includes(ApiClient.accessToken()))));
        phase='levels-and-selected-clear';
        const current=await api('errors');
        await panel().getByText('Recording settings',{exact:true}).click();
        await panel().getByLabel('Minimum recorded diagnostic level',{exact:true}).selectOption('critical');
        const saved=page.waitForResponse(response=>response.url().endsWith('/SuiteDiagnostics/api/v1/settings')&&response.request().method()==='POST');
        await panel().getByRole('button',{name:'Save recording level',exact:true}).click();
        assert.equal((await saved).status(),200);
        await panel().locator('[role=status]').filter({hasText:/^1 record shown\.$/}).waitFor();
        assert.equal((await api('errors')).settings.minimumLevel,'critical');
        await row.getByRole('checkbox',{name:'Select error '+id,exact:true}).check();
        await panel().getByRole('button',{name:'Clear selected errors',exact:true}).click();
        await panel().locator('[role=status]').filter({hasText:/^Type CLEAR DIAGNOSTICS/}).waitFor();
        assert.equal((await api('errors?id='+id)).items.length,1);
        if(!await record.evaluate(node=>node.open))await record.locator(':scope > summary').click();
        assert.equal(await panel().locator('input[data-diagnostic-id="'+id+'"]').isChecked(),true);
        await panel().getByLabel('Type CLEAR DIAGNOSTICS to clear selected errors',{exact:true}).fill('CLEAR DIAGNOSTICS');
        await panel().getByRole('button',{name:'Clear selected errors',exact:true}).click();
        await panel().locator('[role=status]').filter({hasText:/^No matching retained records\./}).waitFor();
        assert.equal((await api('errors?id='+id)).items.length,0);
        const settings=(await api('errors')).settings;
        await api('settings','POST',{revision:settings.revision,minimumLevel:current.settings.minimumLevel});
        phase='other-installed-plugin-tabs';
        const foreign=before.plugins.find(plugin=>plugin.source!==owner.source);
        if(foreign){
            const foreignId=await opaqueError(prefixes[foreign.source]);assert.match(foreignId||'',/^[a-f0-9-]{36}$/i);
            await panel().getByLabel('Error ID',{exact:true}).fill(foreignId);
            await panel().getByRole('button',{name:'Search errors',exact:true}).click();
            await panel().locator('[role=status]').filter({hasText:/^No matching retained records\./}).waitFor();
        }
        for(const plugin of before.plugins.filter(p=>p.source!==owner.source)){
            pluginPage=plugin.page;
            await page.goto(base+'/web/index.html#/configurationpage?name='+plugin.page);
            await openFromSettings();
            await panel().locator(':scope > summary').click();
            await panel().getByRole('button',{name:'Search errors',exact:true}).waitFor();
        }
        phase='no-standalone-sidebar-page';
        assert(await page.evaluate(async()=>{const r=await fetch(ApiClient.getUrl('web/ConfigurationPages'),{credentials:'omit',headers:{Authorization:'MediaBrowser Token="'+ApiClient.accessToken()+'"'}});return r.ok&&!(await r.json()).some(page=>(page.Name??page.name)==='SuiteDiagnostics');}));
        phase='ordinary-user-denial';
        const ordinary=await browser.newContext(),member=await ordinary.newPage();
        member.on('pageerror',()=>countError('ordinary-user'));
        await member.goto(base+'/web/index.html#/home');
        await member.locator('#txtManualName').fill('diagnostics-ui-member');await member.locator('#txtManualPassword').fill('Disposable-Diagnostics-Only-6328!');await member.locator('#txtManualPassword').press('Enter');
        await member.waitForFunction(()=>!!window.ApiClient?.accessToken?.());
        const denied=await member.evaluate(async()=>{const response=await fetch(ApiClient.getUrl('SuiteDiagnostics/api/v1/errors'),{credentials:'omit',headers:{Authorization:'MediaBrowser Token="'+ApiClient.accessToken()+'"'}});const body=await response.text();return{status:response.status,disclosed:/exceptionType|stackTrace|frames|"items"/.test(body)};});
        assert([401,403].includes(denied.status));assert.equal(denied.disclosed,false);
        await ordinary.close();
        assert.equal(pageErrors.size,0,'Native page errors occurred');
        const result={pluginTabs:before.plugins.length,standalonePageAbsent:true,scopedLookup:true,selectedClear:true,revisionedLevels:true,ordinaryUserDenied:true,discordDraftCleared,pageErrors:0};
        if(process.env.ADMIN_SCREENSHOTS)await writeFile(process.env.ADMIN_SCREENSHOTS+'/diagnostics-results.json',JSON.stringify(result,null,2));
        console.log('PASS diagnostics workflow: '+JSON.stringify(result));
    }catch{
        if(process.env.ADMIN_SCREENSHOTS)await writeFile(process.env.ADMIN_SCREENSHOTS+'/diagnostics-failure.json',JSON.stringify({phase,pageErrors:Object.fromEntries(pageErrors)},null,2));
        console.error('Diagnostics acceptance failed at '+phase+'.');process.exitCode=1;
    }
    finally{await browser.close();await relay.close();}
})().catch(()=>{process.exitCode=1;});
