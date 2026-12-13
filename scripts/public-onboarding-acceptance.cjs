// Native HTTP/browser signup in an owned disposable fixture only; no Discord or .env.
const assert=require('node:assert/strict');
const {randomUUID}=require('node:crypto');
const {writeFile}=require('node:fs/promises');
const {setTimeout:delay}=require('node:timers/promises');
const {chromium}=require('playwright');
const {openBrowserRelay}=require('./browser-relay.cjs');
(async()=>{
    assert.equal(process.env.DISPOSABLE_THEME_TEST,'true');const upstream=new URL(process.env.THEME_TEST_BASE_URL);assert(['127.0.0.1','localhost'].includes(upstream.hostname));
    const relay=await openBrowserRelay(upstream),browser=await chromium.launch({headless:true});let phase='admin-login';
    try{
        const context=await browser.newContext(),admin=await context.newPage(),errors=[];const track=page=>page.on('pageerror',error=>errors.push({phase,name:error.name}));track(admin);
        const base=relay.baseUrl;await admin.goto(base+'/web/index.html#/configurationpage?name=AccountHub');await admin.locator('#txtManualName').fill('suite-admin');await admin.locator('#txtManualPassword').fill('Disposable-Only-Suite-9714!');await admin.locator('#txtManualPassword').press('Enter');await admin.getByRole('tab',{name:'People',exact:true}).waitFor();
        const request=async(path,method='GET',body)=>admin.evaluate(async({path,method,body})=>{
            const response=await fetch(ApiClient.getUrl(path),{
                method,credentials:'omit',cache:'no-store',signal:AbortSignal.timeout(10000),
                headers:{Authorization:'MediaBrowser Token="'+ApiClient.accessToken()+'"',...(body?{'Content-Type':'application/json'}:{})},
                body:body?JSON.stringify(body):undefined
            });
            const result=await response.json();
            if(!response.ok||!result.ok)throw Error('Disposable onboarding request was rejected');
            return result.data;
        },{path,method,body});
        const api=(path,method,body)=>request('AccountHub/'+path,method,body);
        const command=async extra=>({commandId:randomUUID(),revision:(await api('api/v1/workspace')).revision,confirmation:'CONFIRM ACCOUNT HUB CHANGE',...extra});
        phase='approve-invite';
        const created=await api('api/v1/invites','POST',await command({maxUses:1,expiresInMinutes:30,note:'Disposable native browser signup'}));
        const approved=await api('api/v1/invites/'+created.id+'/approve','POST',await command({}));
        assert(approved.oneTimeLink===null,'Approval must not disclose the signup link');
        assert.equal(approved.result.linkInNotifications,true);

        phase='view-requester-inbox-link';
        let notice;
        for(let attempt=0;attempt<45;attempt++){
            const inbox=await request('Notifications/api/v1/notifications');
            notice=inbox.notifications.find(row=>row.event?.type==='account.invite.link' &&
                row.event.correlationId===created.id && row.event.commands?.some(command=>command.id==='reveal'));
            if(notice)break;
            await delay(1000);
        }
        assert(notice,'The requester did not receive the invitation notification');
        assert(!JSON.stringify(notice).includes('#token='),'The stored notification must not contain the signup token');
        await admin.goto(base+'/web/index.html#/home');
        const bell=admin.getByRole('button',{name:/^Notifications(?:,|$)/});
        await bell.click();
        const inbox=admin.getByRole('dialog',{name:'Notifications',exact:true});
        const card=inbox.locator(`section[data-notification-id="${notice.id}"]`);
        const view=card.getByRole('button',{name:'View link',exact:true});
        await view.waitFor();
        assert.equal(await card.locator('details .notificationCommand').count(),0);
        const opened=admin.waitForResponse(response=>response.url().endsWith(`/self/invites/inbox/${notice.event.eventId}/view`) &&
            response.request().method()==='POST');
        await view.click();
        const disclosure=await opened;
        assert.equal(disclosure.status(),200);
        assert.deepEqual(disclosure.request().postDataJSON(),{notificationId:notice.id});
        const popup=admin.getByRole('dialog',{name:'Signup link',exact:true});
        const linkField=popup.getByRole('textbox',{name:'Signup link',exact:true});
        await linkField.waitFor();
        const signupUrl=new URL(await linkField.inputValue());
        await admin.evaluate(()=>Object.defineProperty(navigator,'clipboard',{value:undefined,configurable:true}));
        await popup.getByRole('button',{name:'Copy link',exact:true}).click();
        assert(await linkField.evaluate(field=>field.selectionEnd-field.selectionStart===field.value.length));
        await popup.getByRole('button',{name:'Close',exact:true}).click();
        assert.equal(await popup.count(),0);
        await view.waitFor({state:'detached'});
        await admin.keyboard.press('Escape');
        phase='one-time-link-across-surfaces';
        await admin.getByRole('button',{name:'User Menu',exact:true}).click();
        await admin.getByText('My invitations',{exact:true}).click();
        const mine=admin.getByRole('dialog',{name:/My invitations/i});
        await mine.getByRole('heading',{name:'Your invitations',exact:true}).waitFor();
        assert.equal(await mine.getByRole('textbox',{name:'Signup link',exact:true}).count(),0);
        await mine.getByRole('button',{name:'Close',exact:true}).click();
        const hash=signupUrl.hash;
        assert(signupUrl.origin+signupUrl.pathname===base+'/AccountHub/invite' && !signupUrl.search &&
            /^#token=[A-Za-z0-9_-]{43}$/.test(hash),'Expected a local signup link with a fragment token');
        const link=signupUrl.href;
        phase='existing-native-session';const signed=await context.newPage();track(signed);await signed.goto(link);await signed.locator('#invite-status').filter({hasText:/already signed in/}).waitFor();assert(await signed.locator('#invite-form').isHidden());assert.equal((await api('api/v1/invites/'+created.id)).reservedUses,0);await signed.close();
        phase='signed-out-redemption';const fresh=await browser.newContext(),page=await fresh.newPage();track(page);await page.goto(link);await page.locator('#invite-form').waitFor();assert.equal(new URL(page.url()).hash,'');
        phase='safe-pre-reservation-validation';const password='Disposable-Public-Only-8319!';await page.locator('#invite-username').fill('bad/name');await page.locator('#invite-password').fill(password);await page.locator('#invite-confirm').fill(password);
        const denied=page.waitForResponse(response=>response.url().endsWith('/AccountHub/public/v1/invites/redeem')&&response.request().method()==='POST');await page.getByRole('button',{name:'Create my account',exact:true}).click();assert.equal((await denied).status(),400);await page.locator('#invite-status').filter({hasText:/Invalid or unavailable username/}).waitFor();assert.equal((await api('api/v1/invites/'+created.id)).reservedUses,0);
        phase='signup-and-native-login-redirect';const username='public-onboard-'+randomUUID().slice(0,8);await page.locator('#invite-username').fill(username);await page.locator('#invite-password').fill(password);await page.locator('#invite-confirm').fill(password);await page.locator('#invite-form button[type=submit]').click();await page.waitForURL(url=>url.pathname.endsWith('/web/index.html')&&url.hash==='#/login');await page.locator('#txtManualName').waitFor();assert.doesNotMatch(await page.locator('body').textContent(),/Set up 2FA|Jellyfin Security setup/);
        await page.locator('#txtManualName').fill(username);await page.locator('#txtManualPassword').fill(password);await page.locator('#txtManualPassword').press('Enter');await page.waitForFunction(()=>!!window.ApiClient?.accessToken?.());
        const policy=await page.evaluate(async()=>{const response=await fetch(ApiClient.getUrl('Users/Me'),{credentials:'omit',headers:{Authorization:'MediaBrowser Token="'+ApiClient.accessToken()+'"'}});if(!response.ok)throw Error('New disposable account cannot sign in');const user=await response.json();const policy=user.Policy||user.policy;return{administrator:policy.IsAdministrator??policy.isAdministrator,disabled:policy.IsDisabled??policy.isDisabled,hidden:policy.IsHidden??policy.isHidden};});assert.equal(policy.administrator,false);assert.equal(policy.disabled,false);assert.equal(policy.hidden,true);
        phase='used-invitation-denial';const other=await browser.newContext(),expired=await other.newPage();track(expired);await expired.goto(link);await expired.locator('#invite-status').filter({hasText:/unavailable|expired|fully used/}).waitFor();assert(await expired.locator('#invite-form').isHidden());const detail=await api('api/v1/invites/'+created.id);assert.equal(detail.completedUses,1);assert.equal(detail.reservedUses,1);assert(!JSON.stringify(detail).includes(hash.slice(7)));
        assert.equal(errors.length,0,'Native signup must not suppress page errors');
        if(process.env.ADMIN_SCREENSHOTS)await writeFile(process.env.ADMIN_SCREENSHOTS+'/signup-results.json',JSON.stringify({existingSessionDetected:true,invalidUsernameBeforeReservation:true,nativeLoginRedirect:true,nativeSignIn:true,usedInvitationDenied:true,pageErrors:0},null,2));
        console.log('PASS inline bell signup link, copy fallback, one-time disclosure across surfaces, native signup and used-link denial.');
    }catch{
        // Browser and assertion errors can include credential-bearing URL fragments and form values.
        if(process.env.ADMIN_SCREENSHOTS)await writeFile(process.env.ADMIN_SCREENSHOTS+'/signup-failure.json',JSON.stringify({phase},null,2));
        console.error('Public onboarding acceptance failed at '+phase+'.');process.exitCode=1;
    }
    finally{await browser.close();await relay.close();}
})().catch(()=>{console.error('Public onboarding fixture setup or cleanup failed.');process.exitCode=1;});
