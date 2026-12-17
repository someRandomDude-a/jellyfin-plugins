(function () {
    'use strict';
    const script = document.currentScript;
    if (!script?.src) return;
    const base = new URL('../', script.src);
    const toggle = '[aria-controls="app-user-menu"]';
    let opening = false, observer, timer;
    function stopWatching() { observer?.disconnect(); observer = null; clearTimeout(timer); }
    function afterMenuCloses(menu, action) {
        let done = false;
        const finish = () => {
            if (done) return;
            done = true; watch.disconnect(); clearTimeout(deadline);
            action();
        };
        const watch = new MutationObserver(() => {
            if (!menu.isConnected || menu.getAttribute('aria-hidden') === 'true') requestAnimationFrame(finish);
        });
        watch.observe(menu, { attributes: true, attributeFilter: ['aria-hidden', 'style'] });
        const deadline = setTimeout(finish, 350);
    }
    function attach() {
        const menu = document.getElementById('app-user-menu');
        const list = menu?.querySelector('[role="menu"]');
        const settings = [...(list?.children || [])].find(node =>
            node.matches('a[role="menuitem"]') && /(?:^|\/)mypreferencesmenu(?:[?#]|$)/i.test(node.getAttribute('href') || ''));
        if (!settings) return false;
        if (list.querySelector('[data-account-hub-invitations]')) return true;
        const item = document.createElement('button');
        item.type = 'button'; item.setAttribute('role', 'menuitem'); item.tabIndex = -1;
        item.setAttribute('aria-haspopup', 'dialog'); item.className = settings.className;
        item.dataset.accountHubInvitations = 'true';
        const iconBox = document.createElement('span'), icon = document.createElement('span');
        iconBox.className = settings.querySelector('.MuiListItemIcon-root')?.className || '';
        icon.className = 'material-icons'; icon.setAttribute('aria-hidden', 'true'); icon.textContent = 'person_add';
        iconBox.append(icon);
        const label = document.createElement('span'); label.textContent = 'My invitations';
        item.append(iconBox, label);
        const profile = item.cloneNode(true);
        delete profile.dataset.accountHubInvitations;
        profile.dataset.accountHubProfile = 'true';
        profile.querySelector('.material-icons').textContent = 'manage_accounts';
        profile.lastElementChild.textContent = 'My account';
        settings.after(profile, item);
        profile.addEventListener('click', event => {
            event.preventDefault();
            if (opening) return;
            opening = true;
            const anchor = document.querySelector(toggle);
            afterMenuCloses(menu, async () => {
                try {
                    const { openInvitations } = await import(new URL('invite-assets/invite-personal.mjs', base).href);
                    openInvitations(base, anchor, true);
                } catch { anchor?.focus(); }
                finally { opening = false; }
            });
            profile.dispatchEvent(new KeyboardEvent('keydown', { key:'Escape', code:'Escape', bubbles:true }));
        });
        item.addEventListener('click', event => {
            event.preventDefault();
            if (opening) return;
            opening = true;
            const anchor = document.querySelector(toggle);
            afterMenuCloses(menu, async () => {
                try {
                    const { openInvitations } = await import(new URL('invite-assets/invite-personal.mjs', base).href);
                    openInvitations(base, anchor);
                } catch {
                    // The same dialog remains available through its direct link.
                    location.assign(new URL('invitations', base));
                } finally { opening = false; }
            });
            // Use the native menu's existing close behavior; never click or
            // replace a native command, or manipulate React state.
            item.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', bubbles: true }));
        });
        return true;
    }
    function onProfileOpen(event) {
        if (!event.target.closest?.(toggle)) return;
        stopWatching();
        if (attach()) return;
        observer = new MutationObserver(() => { if (attach()) stopWatching(); });
        observer.observe(document.body, { childList: true, subtree: true });
        timer = setTimeout(stopWatching, 500);
    }
    attach();
    document.addEventListener('click', onProfileOpen, true);
    window.addEventListener('pagehide', stopWatching);
    let decisionScript, deciding = false;
    window.addEventListener('suite-notification-command', event => {
        const { source, type, eventId, notificationId, action, snapshot, anchor, client, respond } = event.detail || {};
        const guid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
        if (source !== 'account-hub' || !guid.test(eventId)) return;
        const reveal = type === 'account.invite.link' && action === 'reveal' &&
            typeof snapshot === 'string' && snapshot.toLowerCase() === eventId.toLowerCase() && guid.test(notificationId);
        const decision = type === 'account.invite.requested' && ['approve','deny'].includes(action) && /^[0-9a-f]{64}$/i.test(snapshot);
        if (!reveal && !decision) return;
        respond((async () => {
            if (deciding || document.querySelector('.hubInvitePopup[open]')) return false;
            deciding = true;
            const session = client.accessToken(), hash = location.hash;
            try {
                if (!window.AccountHubInvites) {
                    decisionScript ||= new Promise((resolve, reject) => {
                        const script = document.createElement('script'); script.src = new URL('invite-assets/invite-admin.js', base).href;
                        script.onload = resolve;
                        script.onerror = () => { script.remove(); reject(Error('Invitation controls unavailable.')); };
                        document.head.append(script);
                    }).catch(error => { decisionScript = undefined; throw error; });
                    await decisionScript;
                }
                if (client.accessToken() !== session || hash !== location.hash ||
                    ![anchor.opener, anchor.fallback].some(control => control?.isConnected)) return false;
                return reveal
                    ? await window.AccountHubInvites.notificationLink(base, { deliveryId: eventId, notificationId, anchor, client })
                    : await window.AccountHubInvites.notificationDecision(base, { action, inviteId: eventId, snapshot, anchor, client });
            } finally { deciding = false; }
        })());
    });
})();
