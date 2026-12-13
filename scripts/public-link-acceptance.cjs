// Synthetic challenge issuance into the owned fixture only. No Discord commands or .env.
const assert=require('node:assert/strict');
const {readFile,writeFile}=require('node:fs/promises');
const {createHmac}=require('node:crypto');
const {chromium}=require('playwright');
const {openBrowserRelay}=require('./browser-relay.cjs');
(async()=>{
    assert.equal(process.env.DISPOSABLE_THEME_TEST,'true');const upstream=new URL(process.env.THEME_TEST_BASE_URL);assert(['localhost','127.0.0.1'].includes(upstream.hostname));
    const fixture=JSON.parse(await readFile('/synthetic-link-fixture.json','utf8'));
    function totp(secret){const alphabet='ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';let bits='';for(const letter of secret.toUpperCase().replace(/[=\s]/g,''))bits+=alphabet.indexOf(letter).toString(2).padStart(5,'0');const key=Buffer.from((bits.match(/.{8}/g)||[]).map(value=>parseInt(value,2)));const counter=Buffer.alloc(8);counter.writeBigUInt64BE(BigInt(Math.floor(Date.now()/30000)));const digest=createHmac('sha1',key).update(counter).digest(),offset=digest.at(-1)&15;return((digest.readUInt32BE(offset)&0x7fffffff)%1000000).toString().padStart(6,'0');}
    const relay=await openBrowserRelay(upstream),browser=await chromium.launch({headless:true});let phase='signed-out-review',pageErrors=0;const responses=[];
    try{
        const base=relay.baseUrl,context=await browser.newContext(),page=await context.newPage();
        page.on('pageerror',()=>{pageErrors++;});
        page.on('response',response=>{if(new URL(response.url()).pathname.endsWith('/discord/link/continuation'))responses.push(response.status());});
        const link=token=>base+'/AccountHub/discord/link#token='+token;
        await page.goto(link(fixture.challenges[0].token));await page.locator('.hubPublicSignIn').waitFor();assert.equal(new URL(page.url()).hash,'');assert.equal(await page.locator('.hubPublicAccounts,.hubPublicConfirm').count(),0);
        assert.equal(await page.evaluate(()=>Object.keys(localStorage).length+Object.keys(sessionStorage).length),0);
        phase='same-tab-native-login';await page.getByRole('button',{name:'Continue to Jellyfin sign-in',exact:true}).click();await page.locator('#txtManualName').waitFor();assert.equal(context.pages().length,1);assert(!page.url().includes(fixture.challenges[0].token));
        const cookie=(await context.cookies()).find(value=>value.name==='AccountHub.LinkContinuation');assert(cookie);assert.equal(cookie.httpOnly,true);assert.equal(cookie.sameSite,'Strict');assert.equal(cookie.path,'/suite/AccountHub/');assert.equal(cookie.expires,-1);assert.notEqual(cookie.value,fixture.challenges[0].token);
        await page.locator('#txtManualName').fill('link-ui-member');await page.locator('#txtManualPassword').fill('Disposable-Link-Only-4298!');await page.locator('#txtManualPassword').press('Enter');
        if(fixture.factor){
            phase='native-enrolled-factor-challenge';await page.waitForURL(url=>url.pathname.endsWith('/TwoFactorAuth/Challenge'));
            assert.equal(context.pages().length,1);assert(!responses.includes(200),'The handoff must not be consumed before factor verification');
            const pendingCookie=(await context.cookies()).find(value=>value.name==='AccountHub.LinkContinuation');assert.equal(pendingCookie?.value,cookie.value);
            if(Math.floor(Date.now()/30000)<=fixture.factor.enrolledStep)await new Promise(resolve=>setTimeout(resolve,30000-Date.now()%30000+1000));
            const code=totp(fixture.factor.secret);await page.locator('#codeInput').fill(code);await page.locator('#trustDevice').uncheck();const verified=page.waitForResponse(response=>new URL(response.url()).pathname.endsWith('/TwoFactorAuth/Verify')&&response.request().method()==='POST');await page.locator('#btnVerify').click();assert.equal((await verified).status(),200,'Native factor verification must succeed, not be bypassed');phase='post-factor-review-return';
        }
        await page.waitForURL(url=>url.pathname.endsWith('/AccountHub/discord/link'));await page.locator('.hubPublicAccounts').waitFor();assert.equal(context.pages().length,1);assert.equal(new URL(page.url()).hash,'');
        phase='exact-account-review';assert.match(await page.locator('.hubPublicAccounts').textContent(),/link-ui-member/);assert((await page.locator('.hubPublicAccounts').textContent()).includes(fixture.challenges[0].discordId));assert.equal((await context.cookies()).filter(value=>value.name==='AccountHub.LinkContinuation').length,0);
        const native=await page.evaluate(()=>{for(const storage of [localStorage,sessionStorage]){const credentials=JSON.parse(storage.getItem('jellyfin_credentials')||'{}');for(const server of credentials.Servers||[])if(server.AccessToken)return server.AccessToken;}return null;});assert(native);
        const api=async(path,{token=native,body={},cookie,origin=new URL(base).origin}={})=>{
            const response=await context.request.post(base+'/AccountHub/'+path,{headers:{Origin:origin,...(token?{Authorization:'MediaBrowser Token="'+token+'"'}:{}),...(cookie?{Cookie:'AccountHub.LinkContinuation='+cookie}:{})},data:body});return{status:response.status(),body:await response.json()};
        };
        const self=async()=>{const response=await context.request.get(base+'/AccountHub/api/v1/self',{headers:{Authorization:'MediaBrowser Token="'+native+'"'}});assert.equal(response.status(),200);return(await response.json()).data;};
        assert.equal((await self()).discordLinked,false,'Sign-in must never perform linking');
        const wrong=await api('api/v1/discord/link/confirm',{body:{token:fixture.challenges[0].token,userId:'11111111-1111-4111-8111-111111111111',confirmation:'LINK MY DISCORD ACCOUNT'}});assert.equal(wrong.status,409);assert.equal((await self()).discordLinked,false);
        phase='explicit-confirmation';await page.getByRole('button',{name:'Link my Discord account',exact:true}).click();await page.locator('.hubPublicStatus').filter({hasText:/Discord linked/}).waitFor();assert.equal((await self()).discordId,fixture.challenges[0].discordId);
        phase='replay-expiry-and-origin-boundaries';assert.equal((await api('api/v1/discord/link/continuation',{cookie:cookie.value})).status,404);
        for(const row of [fixture.challenges[0],fixture.challenges[2]])assert.equal((await api('public/v1/discord/link/continue',{token:null,body:{token:row.token,confirmation:'REVIEW AFTER SIGN-IN'}})).status,400);
        assert.equal((await api('public/v1/discord/link/continue',{token:null,origin:'https://attacker.invalid',body:{token:fixture.challenges[1].token,confirmation:'REVIEW AFTER SIGN-IN'}})).status,403);
        assert.equal((await api('public/v1/discord/link/continue',{body:{token:fixture.challenges[1].token,confirmation:'REVIEW AFTER SIGN-IN'}})).status,400);
        phase='existing-native-session';await page.goto('about:blank');await page.goto(link(fixture.challenges[1].token));await page.locator('.hubPublicAccounts').waitFor();assert.equal(await page.locator('.hubPublicSignIn').count(),0);assert.equal((await self()).discordId,fixture.challenges[0].discordId,'Automatic review must not replace the existing Discord link');
        for(const storage of ['localStorage','sessionStorage'])assert.equal(await page.evaluate(({storage,tokens})=>Object.values(window[storage]).some(value=>tokens.some(token=>value.includes(token))),{storage,tokens:fixture.challenges.map(row=>row.token)}),false);
        assert.equal(pageErrors,0,'Native link acceptance must retain zero page errors');
        if(process.env.ADMIN_SCREENSHOTS)await writeFile(process.env.ADMIN_SCREENSHOTS+'/link-results.json',JSON.stringify({syntheticIssuance:true,humanDiscord:false,sameTabNativeLogin:true,nativeEnrolledFactor:!!fixture.factor,exactAccountConsent:true,noAutoLink:true,oneUseCookie:true,expiredConsumedDenied:true,originCredentialDenial:true,existingSessionReview:true,noChallengeBrowserStorage:true,pageErrors:0},null,2));
        console.log('PASS synthetic native /link: same-tab login, exact-account review/consent, no automatic linking, scoped one-use session cookie, replay/expiry/origin/credential denial, existing-session review and zero page errors. NOT human Discord issuance.');
    }catch{
        if(process.env.ADMIN_SCREENSHOTS)await writeFile(process.env.ADMIN_SCREENSHOTS+'/link-failure.json',JSON.stringify({phase,continuationStatuses:responses,pageErrors},null,2));
        console.error('Public link acceptance failed at '+phase+'.');process.exitCode=1;
    }
    finally{if(fixture.factor)fixture.factor.secret=null;await browser.close();await relay.close();}
})().catch(()=>{process.exitCode=1;});
