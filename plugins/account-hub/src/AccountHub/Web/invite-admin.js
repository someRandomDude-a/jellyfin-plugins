/* Native workspace integration: window.AccountHubInvites.mount(container, { view, read, write }). */
(function () {
    'use strict';
    function element(tag, text, className) {
        const node = document.createElement(tag);
        if (text) node.textContent = text;
        if (className) node.className = className;
        return node;
    }
    function mark(node, symbol, tone) {
        const glyph = element('span', '', 'hubInviteGlyph'); glyph.dataset.symbol = symbol; glyph.setAttribute('aria-hidden', 'true');
        node.prepend(glyph); node.dataset.tone = tone; return node;
    }
    function decisionIcon(button, action) {
        const approving = action === 'approve';
        const label = approving ? 'Approve' : 'Deny';
        button.textContent = '';
        button.setAttribute('aria-label', label);
        button.title = label;
        button.classList.add('hubInviteDecision', 'hubInviteIcon');
        return mark(button, approving ? '✓' : '×', approving ? 'success' : 'error');
    }
    function statusBadge(state) {
        const label = {active:'Active',pending_approval:'Awaiting approval',denied:'Denied',expired:'Expired',revoked:'Revoked',archived:'Archived',disabled:'Disabled'}[state] || 'Unavailable';
        const tone = {active:'success',pending_approval:'warning',denied:'error'}[state] || 'neutral';
        return mark(element('span', label, 'hubInviteBadge'), {success:'✓',warning:'◷',error:'×',neutral:'–'}[tone], tone);
    }
    function decisionDialog(title, anchor, signal) {
        const popup = element('dialog', '', 'hubInviteDialog hubInvitePopup');
        popup.setAttribute('aria-label', title);
        const body = element('div', '', 'hubInvitePopupBody');
        body.append(element('h3', title));
        popup.append(body);
        document.body.append(popup);
        function close() {
            if (!popup.isConnected) return;
            signal?.removeEventListener('abort', close);
            window.removeEventListener('resize', position);
            for (const input of popup.querySelectorAll('input,textarea')) input.value = '';
            popup.close(); popup.remove();
            if (!signal?.aborted) {
                if (anchor.opener.isConnected) anchor.opener.focus();
                else if (anchor.fallback?.isConnected) anchor.fallback.focus();
            }
        }
        signal?.addEventListener('abort', close, { once: true });
        const dismiss = () => { if (popup.getAttribute('aria-busy') !== 'true') close(); };
        popup.addEventListener('cancel', event => { event.preventDefault(); dismiss(); });
        popup.addEventListener('keydown', event => {
            if (event.key !== 'Escape') return;
            event.preventDefault(); event.stopPropagation(); dismiss();
        });
        popup.addEventListener('click', event => {
            if (event.target !== popup) return;
            const rect = popup.getBoundingClientRect();
            if (event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) dismiss();
        });
        popup.showModal();
        function position() {
            const rect = popup.getBoundingClientRect();
            popup.style.left = Math.max(8, Math.min(anchor.x + 8, innerWidth - rect.width - 8)) + 'px';
            popup.style.top = Math.max(8, Math.min(anchor.y + 8, innerHeight - rect.height - 8)) + 'px';
        }
        window.addEventListener('resize', position);
        return { popup, body, close, position };
    }
    function anchorFor(event, opener = event.currentTarget) {
        const rect = opener.getBoundingClientRect();
        return { opener, x: event.detail ? event.clientX : rect.left, y: event.detail ? event.clientY : rect.bottom };
    }
    function addReason(form) {
        const reason = element('textarea'); reason.maxLength = 500; reason.rows = 3;
        const label = element('label', 'Reason (optional, visible to requester)');
        label.append(reason); form.append(label);
        return reason;
    }
    function addOneTimeLink(parent, path) {
        const label = element('label', 'One-time link — copy now. It cannot be read back.', 'inputLabel');
        const input = element('input', '', 'emby-input');
        input.readOnly = true; input.value = new URL(path, location.origin).href;
        input.id = 'hub-invite-issued-' + crypto.randomUUID(); label.htmlFor = input.id;
        parent.append(label, input); input.focus(); input.select();
    }
    function loadPresentation(base) {
        const presentation = new URL('assets/invite-dialog.css', base).href;
        if (![...document.head.querySelectorAll('link[rel="stylesheet"]')].some(link => link.href === presentation)) {
            const css = element('link'); css.rel = 'stylesheet'; css.href = presentation; document.head.append(css);
        }
    }
    function notificationPopup(base, title, anchor, client) {
        const session = client?.accessToken?.();
        if (!session) throw Error('Sign in to Jellyfin to continue.');
        loadPresentation(base);
        const life = new AbortController(), { signal } = life;
        const { popup, body, close, position } = decisionDialog(title, anchor, signal);
        const finish = () => life.abort();
        const checkSession = () => {
            if (client.accessToken() !== session || (window.ApiClient && window.ApiClient !== client)) finish();
        };
        window.addEventListener('hashchange', finish, { signal });
        window.addEventListener('pagehide', finish, { signal });
        window.addEventListener('storage', checkSession, { signal });
        document.addEventListener('visibilitychange', checkSession, { signal });
        popup.addEventListener('close', finish, { once: true });
        const request = async (path, payload) => {
            checkSession();
            if (signal.aborted) throw new DOMException('Invitation closed', 'AbortError');
            const response = await fetch(new URL('api/v1/' + path, base), {
                method: payload ? 'POST' : 'GET', signal, credentials: 'omit', cache: 'no-store',
                headers: { Authorization: 'MediaBrowser Token="' + session + '"', 'Content-Type': 'application/json' },
                ...(payload ? { body: JSON.stringify(payload) } : {})
            });
            const envelope = await response.json();
            checkSession();
            if (signal.aborted) throw new DOMException('Invitation closed', 'AbortError');
            if (!response.ok || !envelope.ok) throw Object.assign(Error('The request could not be confirmed.'), { status: response.status });
            return envelope.data;
        };
        return { popup, body, close, position, signal, request };
    }
    async function notificationLink(base, { deliveryId, notificationId, anchor, client }) {
        const { popup, body, close, position, signal, request } = notificationPopup(base, 'Signup link', anchor, client);
        const status = element('p', 'Opening link…'); status.setAttribute('role', 'status');
        const dismiss = element('button', 'Close', 'emby-button raised'); dismiss.onclick = close; dismiss.disabled = true;
        body.append(status, dismiss); position();
        popup.setAttribute('aria-busy', 'true');
        try {
            const result = await request(`self/invites/inbox/${deliveryId}/view`, { notificationId });
            const url = new URL(result.oneTimeLink, base), expected = new URL('invite', base);
            if (url.origin !== expected.origin || url.pathname !== expected.pathname || url.search || !/^#token=[\w-]{43}$/.test(url.hash))
                throw Error('The link could not be displayed.');
            status.remove(); dismiss.remove();
            addOneTimeLink(body, url.href);
            body.append(dismiss);
            return true;
        } catch {
            if (signal.aborted) return false;
            status.textContent = 'The link could not be shown. Request a replacement in My invitations if you still need it.';
            throw Error(status.textContent);
        } finally {
            popup.removeAttribute('aria-busy'); dismiss.disabled = false;
            if (!signal.aborted) position();
        }
    }
    async function notificationDecision(base, { action, inviteId, snapshot, anchor, client }) {
        const title = action === 'approve' ? 'Accept invitation' : 'Reject invitation';
        const { popup, body, close, position, signal, request } = notificationPopup(base, title, anchor, client);
        const status = element('p', 'Checking invitation…'); status.setAttribute('role', 'status');
        const form = element('form', '', 'hubInviteDenyForm');
        const reason = action === 'deny' ? addReason(form) : null;
        const controls = element('div', '', 'hubInviteActions');
        const confirm = mark(element('button', title, 'emby-button hubInviteDecision'), action === 'approve' ? '✓' : '×', action === 'approve' ? 'success' : 'error');
        confirm.type = 'submit'; confirm.disabled = true;
        const cancel = element('button', 'Cancel', 'emby-button raised'); cancel.type = 'button'; cancel.onclick = close;
        controls.append(confirm, cancel); form.append(controls); body.append(form, status);
        position(); (reason || cancel).focus();
        try {
            const verification = await request('security/verification?risk=Configuration');
            if (typeof verification.required !== 'boolean') throw Error('Verification is unavailable. Open the invitation to review it.');
            let code;
            if (verification.required) {
                const label = element('label', 'Verification code');
                code = element('input'); code.type = 'password'; code.required = true; code.autocomplete = 'one-time-code'; label.append(code); controls.before(label);
            }
            if (reason || code) {
                status.textContent = ''; confirm.disabled = false; position();
                if (!reason) code.focus();
                const ready = await new Promise(resolve => {
                    signal.addEventListener('abort', () => resolve(false), { once: true });
                    form.onsubmit = event => { event.preventDefault(); if (!confirm.disabled && form.reportValidity()) { confirm.disabled = true; resolve(true); } };
                });
                if (!ready) return false;
            }
            cancel.disabled = true;
            popup.setAttribute('aria-busy', 'true'); status.textContent = 'Saving…';
            const { revision } = await request('workspace');
            const text = reason?.value.trim();
            const payload = { commandId: crypto.randomUUID(), revision, approvalSnapshot: snapshot, confirmation: 'CONFIRM ACCOUNT HUB CHANGE',
                ...(text ? { reason: text } : {}), ...(code ? { stepUp: { code: code.value } } : {}) };
            if (reason) reason.value = '';
            if (code) code.value = '';
            try { await request(`invites/${inviteId}/${action}`, payload); }
            finally { if (payload.stepUp) payload.stepUp.code = ''; }
            form.remove();
            window.dispatchEvent(new Event('account-hub-invites-changed'));
            if (action === 'approve') {
                status.textContent = 'Invitation approved. The requester can view the link in Notifications.';
                cancel.textContent = 'Close'; cancel.disabled = false; body.append(cancel); position(); cancel.focus();
            } else close();
            return true;
        } catch (error) {
            if (signal.aborted) return false;
            for (const input of form.querySelectorAll('input,textarea')) input.value = '';
            form.remove(); status.textContent = error.status === 401 || error.status === 403
                ? 'Sign in with a current administrator session and complete any required verification.'
                : 'The decision could not be confirmed. Open the invitation to check its status.';
            cancel.textContent = 'Close'; cancel.disabled = false; body.append(cancel);
            const open = element('a', 'Open invitation');
            open.href = new URL(`../web/index.html#/configurationpage?name=AccountHub&invite=${inviteId}`, base).href;
            body.insertBefore(open, cancel); position(); cancel.focus();
            throw error;
        } finally { popup.removeAttribute('aria-busy'); }
    }
    window.AccountHubInvites = {
        notificationDecision, notificationLink,
        async mount(root, api) {
            const defaultsOnly = api.view === 'defaults', create = !defaultsOnly, browse = !defaultsOnly;
            let disposed = false, groupSkip = 0;
            const alive = () => !disposed && !api.signal?.aborted;
            root.replaceChildren();
            if (create) root.append(element('h2', 'Create invitation'));
            const personalLink = element('a', 'My invitations');
            const personalBase = new URL('../', document.querySelector('script[src*="invite-admin.js"]')?.src || document.baseURI);
            loadPresentation(personalBase);
            personalLink.href = new URL('invitations', personalBase).href;
            personalLink.addEventListener('click', async event => {
                if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
                event.preventDefault();
                try {
                    const { openInvitations } = await import(new URL('invite-assets/invite-personal.mjs', personalBase).href);
                    if (alive()) openInvitations(personalBase, personalLink);
                } catch { if (alive()) location.assign(personalLink.href); }
            });
            if (create) root.append(personalLink);
            const status = element('p'); status.setAttribute('role', 'status'); status.setAttribute('aria-live', 'polite'); root.append(status);
            const form = element('form');
            form.className = 'hubCompactFields';
            function field(label, type, value, min, max) {
                const wrap = element('div', '', 'inputContainer'); const id = 'hub-invite-' + type + '-' + Math.random().toString(36).slice(2);
                const caption = element('label', label, 'inputLabel'); caption.htmlFor = id;
                const input = element('input', '', 'emby-input'); input.id = id; input.type = type; input.value = value;
                if (min !== undefined) input.min = min; if (max !== undefined) input.max = max;
                wrap.append(caption, input); form.append(wrap); return input;
            }
            const minutes = field('Expires after (minutes)', 'number', '10080', 15, 43200);
            const uses = field('Maximum uses', 'number', '1', 1, 100);
            const note = field('Private administrator note', 'text', ''); note.maxLength = 500;
            const group = element('select', '', 'emby-select'); const groupLabel = element('label', 'Access template', 'inputLabel');
            group.id = 'hub-invite-group-' + crypto.randomUUID(); groupLabel.htmlFor = group.id; groupLabel.className = 'selectLabel'; group.setAttribute('is', 'emby-select'); group.classList.add('emby-select-withcolor'); group.append(new Option('Native defaults', ''));
            const groupWrap = element('div', '', 'selectContainer'); groupWrap.append(groupLabel, group); form.append(groupWrap);
            const arrow = element('div', '', 'selectArrowContainer'); arrow.setAttribute('aria-hidden', 'true'); arrow.append(element('span', '', 'selectArrow material-icons keyboard_arrow_down')); groupWrap.append(arrow);
            group.addEventListener('focus', () => groupLabel.classList.add('selectLabelFocused')); group.addEventListener('blur', () => groupLabel.classList.remove('selectLabelFocused'));
            const control = (label, fn) => { const b = element('button', '', 'emby-button raised' + (label.startsWith('Save ') ? ' button-submit' : '')); b.append(element('span', label, 'emby-button-foreground')); b.type = 'button'; b.setAttribute('is', 'emby-button'); b.onclick = async () => { if (!alive()) return; b.disabled = true; try { await fn(); } catch (e) { if (alive()) status.textContent = e.message; } finally { if (alive()) b.disabled = false; } }; return b; };
            const groupPages = element('div'); form.append(groupPages);
            let defaults={defaultGroupId:null,discordCreationEnabled:false,allowedCreators:[],discordExpiryMinutes:60,dailyLimit:5,discordDefaultUses:1,discordMaxUses:100,discordMaxExpiryMinutes:43200};
            const defaultsPanel=element('details'),defaultGroup=element('select','', 'emby-select'),creators=element('select','', 'emby-select'),allowDiscord=element('input');
            defaultsPanel.append(element('summary','Invitation defaults'));
            function labelControl(text,input,help){const wrap=element('div','',input.tagName==='SELECT'?'selectContainer':'inputContainer'),label=element('label',text,input.tagName==='SELECT'?'selectLabel':'inputLabel');input.id='invite-default-'+crypto.randomUUID();label.htmlFor=input.id;input.labelElement=label;if(help)wrap.dataset.help=help;wrap.append(label,input);defaultsPanel.append(wrap);}
            labelControl('Default template',defaultGroup,'Preselected for new invitations and used by /invite. Templates never copy administrator access, passwords or 2FA.');creators.multiple=true;creators.size=5;labelControl('Discord invite creators',creators,'Only selected users with a confirmed Discord link to an enabled Jellyfin account can use /invite.');
            allowDiscord.type='checkbox';allowDiscord.className='emby-checkbox';allowDiscord.setAttribute('is','emby-checkbox');const allowLabel=element('label','', 'emby-checkbox-label'),outline=element('span','', 'checkboxOutline');outline.append(element('span','', 'material-icons checkboxIcon checkboxIcon-checked check'));allowLabel.append(allowDiscord,element('span','Allow selected linked users to create signup invitations in Discord','checkboxLabel'),outline);defaultsPanel.append(allowLabel);
            const expiry=element('input','', 'emby-input'),daily=element('input','', 'emby-input'),defaultUses=element('input','', 'emby-input'),maxUses=element('input','', 'emby-input'),maxExpiry=element('input','', 'emby-input');
            for(const input of [expiry,daily,defaultUses,maxUses,maxExpiry]){input.type='number';input.required=true;input.setAttribute('is','emby-input');}
            expiry.min=maxExpiry.min='15';expiry.max=maxExpiry.max='43200';daily.min=defaultUses.min=maxUses.min='1';daily.max='20';defaultUses.max=maxUses.max='100';
            labelControl('Default link lifetime (minutes)',expiry,'Used when no expiry is supplied. Discord Bridge also has defaults.');
            labelControl('Maximum link lifetime (minutes)',maxExpiry,'The longest /invite can allow, even if Discord Bridge has a higher limit.');
            labelControl('Default signup uses',defaultUses,'Used when no use count is supplied.');labelControl('Maximum signup uses',maxUses,'Each signup reserves one use.');
            labelControl('Daily invitation limit',daily,'Invitations per creator over 24 hours. Expired and revoked invitations still count.');
            const defaultsSave=control('Save invitation defaults',async()=>{if(![expiry,daily,defaultUses,maxUses,maxExpiry].every(input=>input.reportValidity()))return;if(Number(defaultUses.value)>Number(maxUses.value)||Number(expiry.value)>Number(maxExpiry.value))throw Error('Defaults must not exceed the corresponding maximum.');await api.write('invite-defaults',{settings:{defaultGroupId:defaultGroup.value||null,discordCreationEnabled:allowDiscord.checked,allowedCreators:[...creators.selectedOptions].map(o=>o.value),discordExpiryMinutes:Number(expiry.value),dailyLimit:Number(daily.value),discordDefaultUses:Number(defaultUses.value),discordMaxUses:Number(maxUses.value),discordMaxExpiryMinutes:Number(maxExpiry.value)}});status.textContent='Invitation defaults saved.';await loadDefaults();});defaultsSave.disabled=true;defaultsPanel.append(defaultsSave);
            let creatorSkip=0,creatorTotal=0;
            function renderCreators(people,selected){creators.replaceChildren();for(const user of people.items||[]){const option=new Option(user.username,user.id);option.selected=selected.includes(user.id);creators.append(option);}for(const id of selected)if(![...creators.options].some(o=>o.value===id)){const option=new Option('Selected user (another page)',id);option.selected=true;creators.append(option);}creatorTotal=people.total??creatorSkip+(people.items||[]).length;creatorPrevious.disabled=creatorSkip===0;creatorNext.disabled=creatorSkip+100>=creatorTotal;}
            async function creatorPage(start){const chosen=[...creators.selectedOptions].map(o=>o.value),people=await api.read('users?skip='+start+'&limit=100');if(!alive())return;creatorSkip=start;renderCreators(people,chosen);}
            const creatorPrevious=control('Previous users',()=>creatorPage(Math.max(0,creatorSkip-100))),creatorNext=control('Next users',()=>creatorPage(creatorSkip+100));defaultsPanel.append(creatorPrevious,creatorNext);
            if(api.discordAvailable!==true){creators.parentElement.hidden=true;allowLabel.hidden=true;creatorPrevious.hidden=true;creatorNext.hidden=true;}
            async function loadDefaults(){try{const [value,people]=await Promise.all([api.read('invite-defaults'),api.read('users?skip=0&limit=100')]);if(!alive())return;defaults={...defaults,...value};allowDiscord.checked=!!defaults.discordCreationEnabled;expiry.value=defaults.discordExpiryMinutes;daily.value=defaults.dailyLimit;defaultUses.value=defaults.discordDefaultUses;maxUses.value=defaults.discordMaxUses;maxExpiry.value=defaults.discordMaxExpiryMinutes;creatorSkip=0;renderCreators(people,defaults.allowedCreators||[]);if(defaults.defaultGroupId&&![...defaultGroup.options].some(o=>o.value===defaults.defaultGroupId))defaultGroup.append(new Option('Saved template (another page)',defaults.defaultGroupId));defaultGroup.value=defaults.defaultGroupId||'';defaultsSave.disabled=false;}catch{if(alive()){defaultsSave.disabled=true;status.textContent='Invitation defaults unavailable. Refresh and check account storage health.';}}}
            const profilePolicy = api.policy || await api.read('invitation-policy');
            if (!alive()) return { dispose() {} };
            const profileMode = profilePolicy.configured === true;
            if (profileMode) groupLabel.textContent = 'Invite profile';
            let groupEpoch = 0, groupInitialized = false;
            async function loadGroups() {
                if (profileMode) {
                    const selected = group.value;
                    group.replaceChildren(new Option('Assigned / global default invite profile', ''));
                    for (const profile of profilePolicy.settings.profiles) group.append(new Option(profile.name, profile.id));
                    group.value = selected; return;
                }
                const view = ++groupEpoch, start = groupSkip, selected = groupInitialized?group.value:defaults.defaultGroupId||'', label = groupInitialized?group.selectedOptions[0]?.textContent:'Saved template (another page)';
                const groups = await api.read('group-policy/groups?skip=' + start + '&limit=100'); if (!alive() || view !== groupEpoch) return;
                group.replaceChildren(new Option('Native defaults', ''));
                if (selected && !(groups.items || []).some(g => g.id === selected)) group.append(new Option(label, selected));
                for (const item of groups.items || []) group.append(new Option(item.name, item.id)); group.value = selected;
                groupInitialized=true;
                const chosen=defaultGroup.value,chosenLabel=defaultGroup.selectedOptions[0]?.textContent;defaultGroup.replaceChildren(new Option('Native defaults',''));for(const option of group.options)if(option.value)defaultGroup.append(new Option(option.textContent,option.value));if(chosen&&![...defaultGroup.options].some(o=>o.value===chosen))defaultGroup.append(new Option(chosenLabel||'Selected template (another page)',chosen));defaultGroup.value=chosen;
                const previous = control('Previous templates', async () => { groupSkip = Math.max(0, start - 100); await loadGroups(); }), next = control('Next templates', async () => { groupSkip = start + 100; await loadGroups(); });
                previous.disabled = start === 0; next.disabled = start + 100 >= groups.total;
                (defaultsOnly ? defaultPages : groupPages).replaceChildren(previous, next);
            }
            const defaultPages = element('div'); defaultsPanel.append(defaultPages);
            const submit = element('button', '', 'raised button-submit emby-button'); submit.append(element('span', 'Request invitation', 'emby-button-foreground')); submit.setAttribute('is', 'emby-button'); submit.type = 'submit'; form.append(submit);
            submit.disabled = true;
            const formStatus = element('p'); formStatus.setAttribute('role', 'status');
            if (create) root.append(form, formStatus);
            if (defaultsOnly && !profileMode) root.append(defaultsPanel);
            const issuance = element('div');
            if (create || browse) root.append(issuance);
            const pageSize = 25;
            const pages = Object.fromEntries(['pending','current','archived','closed'].map(scope => [
                scope, { scope, skip: 0, version: 0, root: element('div') }
            ]));
            let selected = 'current', dialog, dialogLife, detailOpener, denial, writing = false, refreshNeeded = false, focusId = api.focus, highlightedId;
            let initializing = true, refreshAt, expiryTimer;
            const closed = element('details');
            const tabs = element('div', '', 'hubInviteNav');
            tabs.setAttribute('role', 'tablist'); tabs.setAttribute('aria-label', 'Invitation lists');
            function select(scope) {
                selected = scope;
                for (const name of ['current', 'archived']) {
                    const page = pages[name], current = name === scope;
                    page.tab.setAttribute('aria-selected', String(current)); page.tab.tabIndex = current ? 0 : -1;
                    page.root.hidden = !current;
                }
                closed.hidden = scope !== 'current';
            }
            if (browse) {
                for (const name of ['current', 'archived']) {
                    const page = pages[name], label = name === 'current' ? 'Current' : 'Archived';
                    page.tab = element('button', label, 'emby-button raised'); page.tab.type = 'button';
                    page.tab.id = 'invite-tab-' + crypto.randomUUID(); page.root.id = page.tab.id + '-panel';
                    page.tab.setAttribute('role', 'tab'); page.tab.setAttribute('aria-controls', page.root.id);
                    page.root.setAttribute('role', 'tabpanel'); page.root.setAttribute('aria-labelledby', page.tab.id);
                    page.tab.onclick = () => { if (writing || selected === name) return; select(name); scheduleExpiry(); void load(page).catch(report); };
                    tabs.append(page.tab);
                }
                tabs.addEventListener('keydown', event => {
                    if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key) || writing) return;
                    event.preventDefault();
                    const name = event.key === 'Home' ? 'current' : event.key === 'End' ? 'archived' : selected === 'current' ? 'archived' : 'current';
                    pages[name].tab.click(); pages[name].tab.focus();
                });
                closed.append(element('summary', 'Closed invitations'), pages.closed.root);
                closed.addEventListener('toggle', () => { if (closed.open && !initializing) void load(pages.closed).catch(report); });
                select(selected);
                root.append(element('h2', 'Pending approvals'), pages.pending.root, element('h2', 'Invitations'),
                    tabs, pages.current.root, pages.archived.root, closed);
            }
            function closeDetail() {
                dialogLife?.abort(); dialogLife = null;
                if (!dialog) return;
                for (const n of dialog.querySelectorAll('input,textarea')) n.value = '';
                dialog.close(); dialog.remove(); dialog = null;
                if (alive() && detailOpener?.isConnected) detailOpener.focus();
            }
            const localError = (area, error) => { area.className = 'hubError'; area.setAttribute('role', 'alert'); area.textContent = error.message; };
            const creator = item => item.createdByName ? item.createdByName + ' (' + item.createdBy + ')' : item.createdBy || 'Unavailable';
            async function openDetail(item, opener) {
                closeDetail(); const life = new AbortController(); dialogLife = life; detailOpener = opener;
                dialog = element('dialog', '', 'dialog accountHubDialog'); dialog.setAttribute('aria-label', 'Invitation details');
                const body = element('div', '', 'hubDialogContent'), feedback = element('p'); feedback.setAttribute('role', 'status');
                body.append(element('h3', 'Invitation details'), feedback, control('Close', closeDetail)); dialog.append(body); document.body.append(dialog);
                dialog.addEventListener('cancel', event => { event.preventDefault(); closeDetail(); }); let outside = false;
                dialog.addEventListener('pointerdown', event => { const r = dialog.getBoundingClientRect(); outside = event.target === dialog && (event.clientX < r.left || event.clientX > r.right || event.clientY < r.top || event.clientY > r.bottom); });
                dialog.addEventListener('click', event => { if (outside && event.target === dialog) closeDetail(); outside = false; }); dialog.showModal(); body.querySelector('button').focus();
                try {
                    const data = await api.read('invites/' + item.id, life.signal); if (!alive() || life.signal.aborted) return;
                    const detail = data.invitation || item;
                     const info = element('dl');
                     for (const [key, value] of [['Status', statusBadge(detail.status)], ['Denial reason', detail.denialReason], ['Creator', creator(detail)], ['Created', new Date(detail.createdAt || item.createdAt).toLocaleString()], ['Permission template', templateName(detail)], ['Uses', detail.completedUses + ' completed / ' + detail.reservedUses + ' reserved / ' + detail.maxUses + ' maximum'], ['Invitation ID', item.id]]) {
                         if (!value) continue;
                         const row = element('dd'); row.append(value); info.append(element('dt', key), row);
                     }
                    const edits = element('form', '', 'hubCompactFields');
                    const editField = (name, type, value) => { const wrap = element('div', '', 'inputContainer'), label = element('label', name, 'inputLabel'), input = element('input', '', 'emby-input'); input.id = 'invite-edit-' + crypto.randomUUID(); input.type = type; input.value = value; label.htmlFor = input.id; input.labelElement = label; input.setAttribute('is', 'emby-input'); wrap.append(label, input); edits.append(wrap); return input; };
                    const memo = editField('Administrator note', 'text', detail.note || ''); memo.maxLength = 500;
                    const count = editField('Maximum uses', 'number', detail.maxUses); count.min = Math.max(1, detail.reservedUses); count.max = detail.status === 'active' ? detail.maxUses : 100; count.required = true;
                    // Keep the original instant when unchanged; local minute formatting must not round expiry.
                    const localDate = new Date(detail.expiresAt); const localText = new Date(localDate.getTime() - localDate.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
                    const expiry = editField('Expires', 'datetime-local', localText); expiry.required = true;
                    const save = element('button', 'Save invitation', 'emby-button raised'); save.type = 'submit'; edits.append(save);
                    const editable = ['active','pending_approval'].includes(detail.status) && detail.expiresAt > Date.now(); for (const n of edits.querySelectorAll('input,button')) n.disabled = !editable;
                     body.append(info, element('p', 'To change the template or expand an active invitation, create a replacement.'), edits);
                    edits.onsubmit = async event => { event.preventDefault(); if (life.signal.aborted || save.disabled || !edits.reportValidity()) return; save.disabled = true; feedback.textContent = 'Saving…'; feedback.className = '';
                        try { await api.write('invites/' + item.id + '/edit', { note: memo.value, maxUses: Number(count.value), expiresAt: expiry.value === localText ? detail.expiresAt : new Date(expiry.value).getTime() }, 'Configuration', life.signal); if (!alive() || life.signal.aborted) return; closeDetail(); await refresh(); }
                        catch (error) { if (!life.signal.aborted) localError(feedback, error); }
                        finally { if (!life.signal.aborted) save.disabled = false; }
                    };
                    body.append(element('h4', 'Provisioning history')); const history = element('ul'); body.append(history);
                    for (const row of data.reservations || []) { const entry = element('li', row.username + ': ' + row.state + ' (' + row.userId + ')'); if (!['completed','failed','revoked'].includes(row.state)) entry.append(control('Reconcile reservation (record verified completion; never create or enable)', async () => { try { await api.write('invite-reservations/' + row.id + '/reconcile', {}, 'Configuration', life.signal); if (!life.signal.aborted) feedback.textContent = 'Reservation inspected. Review history; uncertain recovery may require the invitee to resume.'; } catch (error) { if (!life.signal.aborted) localError(feedback, error); } })); history.append(entry); }
                } catch (error) { if (!life.signal.aborted) localError(feedback, error); }
            }
            const eraseLink = () => { for (const input of issuance.querySelectorAll('input')) input.value = ''; issuance.replaceChildren(); };
            const dispose = () => { disposed = true; clearTimeout(expiryTimer); closeDetail(); eraseLink(); denial?.close(); note.value = ''; root.replaceChildren(); };
            api.signal?.addEventListener('abort', dispose, { once: true });
            function report(error) { if (alive() && error.name !== 'AbortError') status.textContent = error.message; }
            const templateName = item => item.groupId ? api.templates?.find(g => g.id === item.groupId)?.name ||
                [...group.options].find(o => o.value === item.groupId)?.textContent || 'Saved access template' : 'Native defaults';
            function load(page, start = page.skip) {
                if (page.loading?.start === start) return page.loading.promise;
                const version = ++page.version;
                page.root.setAttribute('aria-busy', 'true');
                const promise = api.read(`invites?scope=${page.scope}&skip=${start}&limit=${pageSize}`).then(response => {
                    if (alive() && version === page.version) { renderPage(page, response); scheduleExpiry(); }
                }).finally(() => {
                    if (version === page.version) { page.loading = null; page.root.removeAttribute('aria-busy'); }
                });
                page.loading = { start, promise };
                return promise;
            }
            async function refresh() {
                refreshAt = Date.now();
                const visible = [pages.pending, pages[selected]];
                if (selected === 'current' && closed.open) visible.push(pages.closed);
                // A read started before a decision must never stand in for the post-commit read.
                for (const page of visible) page.loading = null;
                const results = await Promise.allSettled(visible.map(page => load(page)));
                refreshNeeded = results.some(result => result.status === 'rejected');
                for (const result of results) if (result.status === 'rejected') report(result.reason);
            }
            function renderPage(page, response) {
                const list = page.root, start = page.skip = response.skip ?? 0;
                const view = page.version;
                const activeElement = list.contains(document.activeElement) ? document.activeElement : null;
                const activeRow = activeElement?.closest('tr')?.dataset.inviteId;
                const activeAction = activeElement?.dataset.action;
                list.replaceChildren();
                const rows = response.items || [];
                page.expires = Math.min(...rows.map(row => row.expiresAt).filter(Number.isFinite), Infinity);
                if (!rows.length) { list.append(element('p', 'No ' + (page.scope === 'pending' ? 'pending approvals' : page.scope + ' invitations') + '.')); return; }
                const wrap = element('div', '', 'hubTableWrap'), table = element('table', '', 'tbl hubTable'), head = element('thead'), heading = element('tr'), tbody = element('tbody');
                wrap.tabIndex = 0; wrap.setAttribute('role', 'region'); wrap.setAttribute('aria-label', page.scope === 'pending' ? 'Pending approvals' : page.scope + ' invitations');
                for (const text of ['Invitation', 'Status', 'Actions', 'Uses / maximum', 'Creator', 'Created', 'Expires', 'Permission template']) { const th = element('th', text); th.scope = 'col'; heading.append(th); } head.append(heading); table.append(head, tbody); wrap.append(table); list.append(wrap);
                for (const item of rows) {
                    const tr = element('tr'), actionCell = element('td'), section = element('div', '', 'hubInviteActions hubInviteRowActions'); actionCell.append(section);
                    tr.dataset.inviteId = item.id; tr.tabIndex = -1;
                      for (const text of [item.note || item.id || 'Invitation', item.status, item.completedUses + ' / ' + item.maxUses + ' (' + item.reservedUses + ' reserved)', creator(item), new Date(item.createdAt).toLocaleString(), new Date(item.expiresAt).toLocaleString(), templateName(item)]) tr.append(element('td', String(text)));
                      const state = page.scope === 'closed' && item.expiresAt <= Date.now() && ['active','pending_approval'].includes(item.status) ? 'expired' : item.status;
                      tr.children[1].replaceChildren(state === 'active' && page.scope === 'closed' ? mark(element('span', 'Used up', 'hubInviteBadge'), '–', 'neutral') : statusBadge(state));
                     if (item.denialReason) tr.children[1].append(element('p', 'Denial reason: ' + item.denialReason, 'hubInviteNote'));
                     tr.insertBefore(actionCell, tr.children[2]); tbody.append(tr);
                      for (const action of page.scope === 'pending' ? ['approve', 'deny', 'archive'] : page.scope === 'current' ? ['resend', 'archive'] : page.scope === 'archived' ? [] : ['archive']) {
                          const label = action === 'resend' ? 'Rotate link' : action === 'archive' ? 'Archive' : action === 'deny' ? 'Deny' : 'Approve';
                          const button = element('button', label, 'emby-button raised');
                          button.dataset.action = action;
                          if (action === 'approve' || action === 'deny') decisionIcon(button, action);
                          if (action === 'archive') { button.title = 'Revoke the link and archive the invitation'; button.setAttribute('aria-label', 'Archive invitation'); }
                          if (action === 'resend') button.title = 'Generate a new link and invalidate the old one';
                         button.type = 'button';
                         async function submit(payload = {}) {
                              if (!alive() || !tr.isConnected || view !== page.version || writing) return;
                              if (refreshNeeded) { await refresh(); return; }
                              writing = true; button.disabled = true;
                             try {
                                eraseLink();
                                 const result = await api.write('invites/' + item.id + '/' + action, payload, action === 'revoke' || action === 'archive' ? 'Destructive' : 'Configuration');
                                 if (!alive()) return;
                                  if (action === 'resend' && result.oneTimeLink) addOneTimeLink(issuance, result.oneTimeLink);
                                  status.textContent = action === 'approve' ? 'Invitation approved. The requester can view the link in Notifications.' :
                                      result.result?.linkInNotifications ? 'The requester can view the replacement link in Notifications.' : 'Invitation updated.';
                                  await refresh();
                             } catch (error) {
                                 if (!error.commandNotDispatched) {
                                      if (alive()) { status.textContent = 'The change could not be confirmed. Check the updated invitation before trying again.'; await refresh(); }
                                 }
                             } finally { writing = false; if (alive()) button.disabled = false; }
                         }
                          button.addEventListener('click', event => {
                              if (action !== 'deny') { void submit(); return; }
                              if (!alive() || !tr.isConnected || view !== page.version || writing || denial?.popup.open) return;
                              denial = decisionDialog('Deny invitation', anchorFor(event), api.signal);
                              const form = element('form', '', 'hubInviteDenyForm');
                              const reason = addReason(form);
                              const confirm = mark(element('button', 'Deny invitation', 'emby-button hubInviteDecision'), '×', 'error');
                              confirm.type = 'submit';
                              const cancel = control('Cancel', denial.close);
                              const actions = element('div', '', 'hubInviteActions'); actions.append(confirm, cancel);
                              form.append(actions); denial.body.append(form); denial.position(); reason.focus();
                              form.onsubmit = event => {
                                  event.preventDefault(); if (writing || !form.isConnected || !alive() || view !== page.version) return;
                                  const text = reason.value.trim(); denial.close();
                                  void submit(text ? {reason:text} : {});
                             };
                         }); section.append(button);
                    }
                     const detail = control('Details', () => openDetail(item, detail));
                     detail.dataset.action = 'details'; section.append(detail);
                     if (item.id === highlightedId && item.id !== focusId) highlight(tr);
                     if (activeRow === item.id && activeAction) {
                         ([...section.children].find(button => button.dataset.action === activeAction) || tr).focus({ preventScroll: true });
                     }
                }
                const pagination = element('div', '', 'hubInviteActions');
                const label = page.scope === 'pending' ? 'requests' : 'invitations';
                const previous = control('Previous ' + label, () => load(page, Math.max(0, start - pageSize)));
                const next = control('Next ' + label, () => load(page, start + pageSize));
                previous.disabled = start === 0; next.disabled = start + pageSize >= response.total;
                pagination.append(previous, element('span', `${start + 1}–${start + rows.length} of ${response.total}`), next);
                list.append(pagination);
                if (focusId && response.focused === focusId) {
                    const row = [...tbody.rows].find(tr => tr.dataset.inviteId === focusId);
                    focusId = null;
                    if (row) {
                        highlightedId = row.dataset.inviteId;
                        highlight(row, true);
                        row.focus({ preventScroll: true }); row.scrollIntoView?.({ block: 'center', inline: 'nearest' });
                    }
                }
            }
            function highlight(row, flash = false) {
                row.classList.add('hubInviteTarget'); row.classList.toggle('hubInviteFlash', flash);
                row.setAttribute('aria-current', 'true');
                row.addEventListener('pointermove', () => {
                    highlightedId = null; row.classList.remove('hubInviteTarget', 'hubInviteFlash'); row.removeAttribute('aria-current');
                }, { once: true });
            }
            form.addEventListener('submit', async event => {
                event.preventDefault(); if (!alive() || submit.disabled || writing) return;
                if (refreshNeeded) { await refresh(); return; }
                submit.disabled = true; writing = true;
                try {
                    eraseLink();
                    const result = await api.write('invites', { expiresInMinutes: Number(minutes.value), maxUses: Number(uses.value), note: note.value,
                        ...(profileMode ? { profileId: group.value || null } : { groupId: group.value || null }) }, 'Configuration');
                    if (!alive()) return;
                    if (result.oneTimeLink) addOneTimeLink(issuance, result.oneTimeLink);
                    status.textContent = (result.result?.status || result.status) === 'active' ? 'Invitation issued.' : 'Request saved.';
                    select('current'); pages.current.skip = pages.pending.skip = 0;
                    await refresh();
                } catch (error) { report(error); if (alive() && !error.commandNotDispatched) await refresh(); }
                finally { writing = false; if (alive()) submit.disabled = false; }
            });
            async function initializeForm() {
                if (profileMode) {
                    const options = await api.read('self/invites/options');
                    if (!alive()) return;
                    await loadGroups();
                    if (options.profile) group.options[0].textContent = options.profile.name + ' (default)';
                    function applyLimits() {
                        const profile = group.value ? profilePolicy.settings.profiles.find(p => p.id === group.value) : options.profile;
                        const enabled = !!profile && options.effective?.allowed === true;
                        submit.disabled = !enabled;
                        if (!enabled) {
                            formStatus.textContent = options.effective?.allowed === true ? 'Choose an invitation profile.' : 'Your account cannot create invitations.';
                            return;
                        }
                        formStatus.textContent = '';
                        minutes.min = profile.minExpiryMinutes; minutes.max = profile.maxExpiryMinutes; minutes.value = profile.defaultExpiryMinutes;
                        uses.min = profile.minUses; uses.max = profile.maxUses; uses.value = profile.defaultUses;
                    }
                    group.addEventListener('change', applyLimits);
                    applyLimits();
                    return;
                }
                else {
                    if (defaultsOnly) await loadDefaults();
                    else defaults = { ...defaults, ...await api.read('invite-defaults') };
                    if (alive()) await loadGroups();
                }
                if (alive()) submit.disabled = false;
            }
            async function initializeLists() {
                if (focusId) {
                    const response = await api.read(`invites?scope=current&limit=${pageSize}&focus=${encodeURIComponent(focusId)}`);
                    if (!alive()) return;
                    if (!response.focused) { status.textContent = 'This invitation is no longer available.'; focusId = null; }
                    const target = pages[response.scope] || pages.current;
                    if (target.scope === 'archived') select('archived');
                    if (target.scope === 'closed') closed.open = true;
                    renderPage(target, response);
                    await Promise.all([pages.pending, pages[selected]].filter(page => page !== target).map(page => load(page)));
                } else await refresh();
            }
            const update = event => {
                if (!alive() || initializing || writing || dialog?.open || denial?.popup.open || document.hidden) return false;
                if ([pages.pending, pages[selected], pages.closed].some(page => page.loading)) return false;
                if (event && event.type !== 'account-hub-invites-changed' && Date.now() - refreshAt < 750) return false;
                void refresh();
                return true;
            };
            function scheduleExpiry() {
                clearTimeout(expiryTimer);
                const nearest = Math.min(pages.pending.expires ?? Infinity, selected === 'current' ? pages.current.expires ?? Infinity : Infinity);
                const delay = nearest - Date.now();
                if (!api.signal || !Number.isFinite(delay) || delay < 0 || document.hidden) return;
                expiryTimer = setTimeout(() => { if (!update() && alive() && !document.hidden) expiryTimer = setTimeout(update, 5000); },
                    Math.min(delay + 500, 2147483647));
            }
            if (browse && api.signal) {
                document.addEventListener('visibilitychange', update, { signal: api.signal });
                window.addEventListener('focus', update, { signal: api.signal });
                window.addEventListener('account-hub-invites-changed', update, { signal: api.signal });
                window.addEventListener('account-hub-invite-notices-changed', update, { signal: api.signal });
            }
            await Promise.all([initializeForm().catch(report), ...(browse ? [initializeLists().catch(report)] : [])]);
            initializing = false;
            if (browse) scheduleExpiry();
            // Parent must call dispose on navigation so the one-time link is erased.
            return { dispose };
        }
    };
})();
