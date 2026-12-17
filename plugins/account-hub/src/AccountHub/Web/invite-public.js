(function () {
    'use strict';
    let token = new URLSearchParams(location.hash.slice(1)).get('token') || '';
    history.replaceState(null, '', location.pathname);
    const status = document.getElementById('invite-status');
    const form = document.getElementById('invite-form');
    const username = document.getElementById('invite-username');
    const email = document.getElementById('invite-email');
    const password = document.getElementById('invite-password');
    const confirm = document.getElementById('invite-confirm');
    // Persist only a bounded correlation ID under a one-way token fingerprint in this tab.
    // Reopening the original invitation is still required; never persist its credential or password.
    const newId = () => crypto.randomUUID?.() ?? '10000000-1000-4000-8000-100000000000'.replace(/[018]/g,
        digit => (Number(digit) ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> Number(digit) / 4).toString(16));
    let claimId = newId(), claimKey;
    async function restoreClaim() {
        try {
            const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(token));
            claimKey = 'account-hub-invite-claim:' + [...new Uint8Array(digest)].map(value => value.toString(16).padStart(2, '0')).join('');
            const prefix = 'account-hub-invite-claim:', now = Date.now(), lifetime = 12 * 60 * 60 * 1000;
            for (const key of Object.keys(sessionStorage).filter(key => key.startsWith(prefix))) {
                try {
                    const entry = JSON.parse(sessionStorage.getItem(key));
                    if (!entry || !Number.isFinite(entry.expiresAt) || entry.expiresAt <= now || entry.expiresAt > now + lifetime || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(entry.id)) sessionStorage.removeItem(key);
                } catch { sessionStorage.removeItem(key); }
            }
            const old = JSON.parse(sessionStorage.getItem(claimKey) || 'null');
            if (old) claimId = old.id;
            const keys = Object.keys(sessionStorage).filter(key => key.startsWith(prefix) && key !== claimKey);
            while (keys.length >= 20) sessionStorage.removeItem(keys.shift());
            sessionStorage.setItem(claimKey, JSON.stringify({ id: claimId, expiresAt: old?.expiresAt || now + lifetime }));
        } catch { claimKey = undefined; /* Restricted/insecure storage keeps correlation in memory only. */ }
    }
    let disabled = false;
    let busy = false;
    let closed = false;
    let recovery = false;
    let discordRequired = false, discordVerified = false;
    const discordPanel = document.createElement('section'); form.before(discordPanel);
    async function verifyDiscord(start) {
        const result = await post(start ? 'discord' : 'discord-status', { claimId });
        discordRequired = result.required === true; discordVerified = result.verified === true;
        form.hidden = disabled || discordRequired && !discordVerified;
        if (!discordRequired) { discordPanel.replaceChildren(); return; }
        if (discordVerified) {
            discordPanel.replaceChildren(); const label = document.createElement('label'), confirmIdentity = document.createElement('input'); confirmIdentity.type = 'checkbox'; confirmIdentity.className = 'emby-checkbox';
            label.append(confirmIdentity, document.createTextNode('I confirm that Discord account ' + result.discordId + ' is mine and should be linked to my new Jellyfin account.'));
            discordPanel.append(label); form.hidden = true; confirmIdentity.onchange = () => { form.hidden = disabled || !confirmIdentity.checked; }; return;
        }
        if (start) {
            discordPanel.replaceChildren(); const text = document.createElement('p'); text.textContent = 'Verify your own Discord account before signup. In the server bot, run /verify-signup with this private code and confirm:true. Never verify someone else’s code.';
            const code = document.createElement('input'); code.readOnly = true; code.value = result.code || ''; code.setAttribute('aria-label', 'Private signup verification code'); code.className = 'emby-input';
            const check = document.createElement('button'); check.type = 'button'; check.textContent = 'Check Discord verification'; check.className = 'emby-button raised';
            check.onclick = async () => { if (busy) return; busy = true; check.disabled = true; try { await verifyDiscord(false); } catch (e) { status.textContent = e.message; } finally { busy = false; check.disabled = false; } };
            const restart = document.createElement('button'); restart.type = 'button'; restart.textContent = 'Start a new verification (invalidates old code)'; restart.className = 'emby-button';
            restart.onclick = async () => { if (busy) return; busy = true; restart.disabled = true; try { await verifyDiscord(true); } catch (e) { status.textContent = e.message; } finally { busy = false; restart.disabled = false; } };
            discordPanel.append(text, code, check, restart);
        } else status.textContent = 'Discord is not verified yet. Complete /verify-signup or start a new verification if the code expired.';
    }
    const server=new URL('../',document.baseURI),loginUrl=new URL('web/index.html#/login',server);
    async function signedIn(){
        const tokens=new Set();
        for(const name of ['sessionStorage','localStorage'])try{const storage=window[name],saved=JSON.parse(storage.getItem('jellyfin_credentials')||'{}');for(const item of saved.Servers||saved.servers||[]){const addresses=[item.ManualAddress,item.LocalAddress,item.RemoteAddress,item.manualAddress,item.localAddress,item.remoteAddress];if(addresses.some(address=>{try{return new URL(address).href.replace(/\/+$/,'')===server.href.replace(/\/+$/,'');}catch{return false;}})){const value=item.AccessToken||item.accessToken;if(value)tokens.add(value);}}}catch{}
        if(tokens.size!==1)return false;
        const response=await fetch(new URL('AccountHub/api/v1/self',server),{headers:{Authorization:'MediaBrowser Token="'+[...tokens][0]+'"'},credentials:'omit',cache:'no-store',referrerPolicy:'no-referrer'});
        if(!response.ok)return false;const result=await response.json();return result.ok===true&&!!result.data?.userId;
    }
    function alreadySignedIn(){form.hidden=true;status.textContent='You are already signed in. This invitation has not been used. To create another account, sign out or open the invitation in a private browser window.';const link=document.createElement('a');link.href=new URL('web/index.html#/home',server).href;link.textContent='Open Jellyfin';status.append(' ',link);}
    async function post(action, body) {
        if (closed || !token) throw new Error('view_closed');
        const requestedToken = token;
        const response = await fetch(new URL('public/v1/invites/' + action, document.baseURI), {
            method: 'POST', credentials: 'omit', cache: 'no-store', referrerPolicy: 'no-referrer',
            headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...body, token })
        });
        const result = await response.json();
        if (closed || token !== requestedToken) throw new Error('view_closed');
        if (!response.ok || !result.ok) { const error = new Error(result.error?.code || 'unavailable'); error.status = response.status;error.errorId=result.error?.errorId||result.errorId||response.headers?.get?.('X-Suite-Error-Id'); throw error; }
        return result.data;
    }
    function erase() { password.value = ''; confirm.value = ''; }
    window.addEventListener('pagehide', () => { closed = true; token = ''; erase(); for (const input of discordPanel.querySelectorAll('input')) input.value = ''; discordPanel.replaceChildren(); });
    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (busy || !token) return;
        if (discordRequired && !discordVerified) return;
        if (password.value !== confirm.value) { status.textContent = 'Passwords do not match.'; confirm.focus(); return; }
        busy = true; form.querySelector('button').disabled = true;
        const chosen = password.value;
        erase();
        try {
            if(await signedIn()){alreadySignedIn();return;}
            const result = await post(recovery ? 'resume' : 'redeem', { claimId, username: username.value, password: chosen, passwordLoginDisabled: disabled,
                ...(email && !email.disabled && email.value ? {email:email.value.trim()} : {}) });
            status.textContent = result.status==='completed'?'Account created. Continue to Jellyfin sign-in.':'Account setup needs attention.';
            if (result.status === 'completed') {
                if (claimKey) try { sessionStorage.removeItem(claimKey); } catch { /* no credentials are stored */ }
                form.hidden = true; token = '';
                const link = document.createElement('a');
                link.href = loginUrl.href;
                link.textContent = 'Sign in'; status.append(' ', link);
                if (result.sent !== undefined) {
                    status.textContent = result.sent ? 'Account created. Check your inbox to confirm your email.' : 'Account created. Check your email in My account after signing in.';
                    status.append(' ', link);
                } else location.replace(loginUrl.href);
            } else { recovery = true; form.querySelector('button').textContent = 'Explicitly resume my incomplete account'; }
        } catch (error) {
            // Admission refused before any operation ran. Keep the current intent;
            // unlike an unknown transport outcome, this does not start recovery.
            if (error.message === 'user_creation_busy' && error.status === 503) {
                status.textContent = 'Account creation is busy. Wait a moment, then re-enter your password and try again.';
                return;
            }
            recovery = recovery || error.message === 'remediation_pending' || !error.status || error.status >= 500;
            form.querySelector('button').textContent = recovery ? 'Explicitly resume my incomplete account' : 'Create account';
            const messages={rating_review_required:'This invitation needs a newly reviewed parental rating. Ask an administrator for a replacement invitation.',policy_format_unsupported:'This invitation needs a compatible plugin. Ask your administrator to review it; do not start another signup.',invalid_username:'Invalid or unavailable username. Choose another username.',username_unavailable:'Invalid or unavailable username. Choose another username.',invalid_request:'Check the username and password requirements, then try again.',invite_unavailable:'This invitation is unavailable, expired or has no uses remaining.',rate_limited:'Too many attempts. Please wait before trying again.',password_login_disabled:'Account creation is unavailable on this connection. Contact your administrator.',remediation_pending:'Account setup could not be completed. Contact your administrator; do not start another redemption.',command_conflict:'This signup attempt has changed. Reopen the original invitation or contact your administrator.'};
            status.textContent = Object.hasOwn(messages,error.message)?messages[error.message]:(recovery?'We could not confirm account creation. Contact your administrator before trying again.':'Unable to create the account. Check your details or contact your administrator.');
            if(typeof error.errorId==='string'&&/^[a-f0-9-]{36}$/i.test(error.errorId))status.append(' Error ID: '+error.errorId);
            // A transport failure may follow a committed account. Preserve this in-memory claim, never issue another automatically.
        } finally { busy = false; form.querySelector('button').disabled = false; }
    });
    (async () => {
        try {
            if (!/^[A-Za-z0-9_-]{43}$/.test(token)) throw new Error('Invalid invitation.');
            if(await signedIn()){alreadySignedIn();return;}
            await restoreClaim();
            try {
                const response = await fetch(new URL('../TwoFactorAuth/public-config', document.baseURI), { credentials: 'omit', cache: 'no-store', referrerPolicy: 'no-referrer' });
                if (response.ok) disabled = (await response.json()).passwordLoginDisabled === true;
            } catch (_) { /* The explicit Hub setting remains authoritative when Security is absent. */ }
            const result = await post('lookup', { claimId });
            if (!result.valid) throw new Error('Invitation is invalid, expired, revoked or fully reserved.');
            recovery = result.resumable === true;
            if (email && result.emailEnabled) email.disabled = email.parentElement.hidden = false;
            if (recovery) form.querySelector('button').textContent = 'Explicitly resume my incomplete account';
            status.textContent = disabled ? 'Local password login is disabled on this connection. Contact your administrator.' : 'Choose your own username and password. No automatic sign-in is performed.';
            await verifyDiscord(true);
            if (!form.hidden) username.focus();
        } catch (error) { if (closed) return; form.hidden = true; status.textContent = error.message === 'discord_verification_unavailable' ? 'Discord verification is temporarily unavailable. Wait, then reopen this invitation; signup has not been enabled.' : 'This invitation is unavailable. Reopen the original link or contact your administrator.'; }
    })();
})();
