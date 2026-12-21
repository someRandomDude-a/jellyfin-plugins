/* Same-tab native sign-in continuation. The URL marker is not a credential. */
(()=>{
    'use strict';
    if(window.__accountHubLinkReturn)return;window.__accountHubLinkReturn=true;
    const server=new URL('../../',document.currentScript.src);
    const checked = new WeakSet();
    async function offerEmailRecovery() {
        const native = document.querySelector('#loginPage .btnForgotPassword');
        if (!native || checked.has(native) || server.origin !== location.origin) return;
        checked.add(native);
        const controller = new AbortController();
        const timeout = setTimeout(() => controller.abort(), 8000);
        try {
            const response = await fetch(new URL('AccountHub/public/v1/profile/recovery', server), {
                credentials:'omit', cache:'no-store', signal:controller.signal
            });
            if (!response.ok || (await response.json()).data?.enabled !== true || !native.isConnected) return;
            const link = document.createElement('a');
            link.className = 'emby-button raised block';
            link.href = new URL('AccountHub/forgot-password',server).href;
            link.textContent = 'Reset password by email';
            native.before(link);
        } catch { /* Native recovery remains available. */ }
        finally { clearTimeout(timeout); }
    }
    document.addEventListener('viewshow', offerEmailRecovery, true);
    offerEmailRecovery();
    let busy=false,finished=false,timer,started,factorAttempts=0;
    // Native Security can return to plain /web after verification, dropping the
    // native-login route's url parameter. Retain only short-lived intent, never
    // a link challenge, user identity, cookie nonce or authentication credential.
    const intentKey='accountHub.linkReturnIntent:'+server.pathname;
    function clearIntent(){try{sessionStorage.removeItem(intentKey);}catch{}}
    function intent(){try{const expiry=Number(sessionStorage.getItem(intentKey));if(Number.isFinite(expiry)&&expiry>Date.now()&&expiry<=Date.now()+300000)return true;clearIntent();}catch{}return false;}
    function marked(){
        const query=new URLSearchParams(location.hash.split('?')[1]||''),direct=query.get('accountHubLinkReturn')==='1';
        const login=/^#\/?login(?:\?|$)/i.test(location.hash);
        if((direct||login&&query.get('url')==='home?accountHubLinkReturn=1')&&!intent())try{sessionStorage.setItem(intentKey,String(Date.now()+300000));}catch{}
        // A previously rejected native token on the login screen must not consume
        // the transport before the native router completes the new sign-in.
        return !login&&(direct||intent());
    }
    function fail(id){
        finished=true;clearIntent();clearTimeout(timer);
        const status=document.createElement('p');status.className='infoBanner';status.setAttribute('role','alert');
        status.textContent='This account connection could not be resumed. Reopen the original link to review it.'+(typeof id==='string'&&/^[a-f0-9-]{36}$/i.test(id)?' Error ID: '+id:'');
        document.body.append(status);
    }
    async function resume(){
        if(finished||busy||!marked())return;
        started??=Date.now();if(Date.now()-started>60000){fail();return;}
        const client=window.ApiClient,token=client?.accessToken?.();
        if(!token){schedule(1000);return;}
        try{
            const address=new URL(client.serverAddress(),location.href);
            if(address.href.replace(/\/+$/,'')!==server.href.replace(/\/+$/,'')||typeof token!=='string'||!/^[A-Za-z0-9._~+/=-]{1,4096}$/.test(token)){fail();return;}
        }catch{fail();return;}
        busy=true;const controller=new AbortController(),deadline=setTimeout(()=>controller.abort(),15000);
        try{
            const response=await fetch(new URL('AccountHub/api/v1/discord/link/continuation',server),{method:'POST',credentials:'same-origin',cache:'no-store',referrerPolicy:'no-referrer',signal:controller.signal,headers:{Authorization:'MediaBrowser Token="'+token+'"','Content-Type':'application/json'},body:'{}'});
            const result=await response.json().catch(()=>({}));
            if(finished||!marked()||token!==window.ApiClient?.accessToken?.()){finished=true;clearIntent();clearTimeout(timer);return;}
            // Only an explicit native pre-effect factor denial may be checked
            // again. Network/unknown outcomes never replay the one-use handoff.
            if([401,403].includes(response.status)&&result.twoFactorRequired===true){schedule(1000 * 2 ** Math.min(factorAttempts++, 3));return;}
            if(!response.ok||result.ok!==true||!/[A-Za-z0-9_-]{43}/.test(result.data?.token||'')||result.data.token.length!==43){fail(result.error?.errorId||result.errorId||response.headers.get('X-Suite-Error-Id'));return;}
            finished=true;clearIntent();clearTimeout(timer);location.replace(new URL('AccountHub/discord/link#token='+result.data.token,server).href);
        }catch{fail();}
        finally{clearTimeout(deadline);busy=false;}
    }
    function schedule(delay){
        if(!timer)timer=setTimeout(()=>{timer=undefined;check();},delay);
    }
    function check(){
        if(finished||busy||document.hidden)return;
        if(!marked()){
            started=undefined;
            clearTimeout(timer);timer=undefined;
            return;
        }
        if(!timer)void resume();
    }
    // Native can use pushState without a hashchange. Wake on navigation or a
    // Jellyfin view event; only a tab with pending sign-in intent needs a timer.
    window.navigation?.addEventListener('currententrychange',check);
    document.addEventListener('viewshow',check,true);
    document.addEventListener('visibilitychange',()=>{
        if(document.hidden){clearTimeout(timer);timer=undefined;}
        else check();
    });
    addEventListener('hashchange',check);addEventListener('popstate',check);addEventListener('focus',check);
    // Jellyfin also bubbles a CustomEvent named pagehide for SPA views; only
    // a real browser page transition should stop the return helper.
    addEventListener('pagehide',event=>{if(!(event instanceof PageTransitionEvent))return;finished=true;clearTimeout(timer);});
    check();
})();
