/* Native Jellyfin controls. The Hub supplies authentication and transient fresh-proof prompts. */
(() => {
    'use strict';
    if (window.AccountHubNotificationSettings) return;
    const make = (tag, text) => {
        const node = document.createElement(tag); if (text !== undefined) node.textContent = text;
        if (tag === 'button') { node.setAttribute('is', 'emby-button'); node.className = 'emby-button raised'; node.type = 'button'; }
        return node;
    };
    let sequence = 0;
    const pluginNames = { '*': 'All plugins', 'account-hub': 'Account Hub', 'notifications': 'Notifications', 'deletion-queue': 'Deletion Requests', 'private-syncplay': 'Private SyncPlay', 'discord-bridge': 'Discord Bridge', 'jellyfin-security': 'Jellyfin Security', 'automatic-deletion-requests': 'Automatic Deletion Requests' };
    const pluginName = source => Object.hasOwn(pluginNames, source) ? pluginNames[source] : source;
    function control(label, value, options, help) {
        const root = make('div'), caption = make('label', label), input = make(options ? 'select' : 'input');
        input.id = 'hub-notification-setting-' + (++sequence); caption.htmlFor = input.id; caption.className = 'inputLabel'; root.className = 'inputContainer';
        if (options) { input.setAttribute('is', 'emby-select'); input.className = 'emby-select'; for (const item of options) { const option = make('option', item.label ?? item); option.value = item.value ?? item; input.append(option); } input.value = value; }
        else if (typeof value === 'boolean') { input.type = 'checkbox'; input.setAttribute('role', 'switch'); input.checked = value; root.className = 'checkboxContainer'; }
        else { input.type = typeof value === 'number' ? 'number' : 'text'; input.setAttribute('is', 'emby-input'); input.className = 'emby-input'; input.value = value ?? ''; }
        input.autocomplete = 'off';
        if (help) root.dataset.help = help;
        if (input.type === 'checkbox') {
            caption.className = '';
            caption.replaceChildren(input, make('span', label));
            root.append(caption);
        } else {
            root.append(caption, input); input.labelElement = caption;
            if (options) { root.className = 'selectContainer'; caption.className = 'selectLabel'; input.classList.add('emby-select-withcolor'); const arrow = make('div'); arrow.className = 'selectArrowContainer'; arrow.setAttribute('aria-hidden', 'true'); const icon = make('span'); icon.className = 'selectArrow material-icons keyboard_arrow_down'; arrow.append(icon); root.append(arrow); }
            input.addEventListener('focus', () => caption.classList.add(options ? 'selectLabelFocused' : 'inputLabelFocused')); input.addEventListener('blur', () => caption.classList.remove(options ? 'selectLabelFocused' : 'inputLabelFocused'));
        }
        return { root, input, value: () => input.type === 'checkbox' ? input.checked : input.type === 'number' ? Number(input.value) : input.value };
    }
    window.AccountHubNotificationSettings = {
        async mount(root, request, { discordAvailable = true, signal, diagnostics } = {}) {
            root.setAttribute('aria-busy', 'true');
            const editor = make('fieldset'); editor.dataset.notificationEditor = ''; editor.disabled = true;
            editor.style.cssText = 'border:0;padding:0;margin:0;min-width:0';
            let revision, skip = 0, disposed = false; const studios = []; const routes = [], list = make('div'), deliveries = make('div'), status = make('p'); status.setAttribute('role', 'status');
            let sourceChoices = ['*', 'account-hub', 'deletion-queue', 'private-syncplay', 'jellyfin-security', 'discord-bridge', 'notifications'];
            const retention = control('Keep notifications (days)', 90, null, 'Keep inbox history for 7–365 days.'); retention.input.min = 7; retention.input.max = 365;
            const blockedLimit=control('Blocked notifications retained per user',500,null,'0–1000 muted notifications, retained within the history period. Enabling a category can reveal retained notices without replaying external deliveries.');blockedLimit.input.min=0;blockedLimit.input.max=1000;
            const button = (text, work, feedback = status) => { const node = make('button', text); node.onclick = async () => {
                if (disposed) return;
                node.disabled = true;
                feedback.textContent = '';
                delete feedback.dataset.tone;
                try { const message = await work(); if (!disposed && typeof message === 'string') feedback.textContent = message; }
                catch (error) {
                    if (!disposed) {
                        feedback.dataset.tone = 'danger';
                        feedback.textContent = error.message || 'Request failed. Check your settings and try again.';
                    }
                }
                finally { node.disabled = false; }
            }; return node; };
            function addRoute(route) {
                if (routes.length >= 50) throw Error('At most 50 routes are supported.');
                const section = make('details'), summary = make('summary'), grid = make('div');
                section.className = 'suiteCard'; grid.className = 'hubGrid'; section.open = !route.destination;
                const fields = {
                    source: control('Plugin', route.source, [...new Set([...sourceChoices, route.source])].map(value => ({ value, label: pluginName(value) }))),
                    type: control('Event filter', route.type, null, 'Use an event code, such as library.movie.added, or * for all events.'), channel: control('Delivery channel', route.channel, [{ value: 'discord', label: 'Discord' }, { value: 'webhook', label: 'Signed webhook' }], 'Discord channels must be approved in Discord Bridge. Webhooks receive signed HTTP requests.'),
                    destination: control('Destination', route.destination, null, 'Discord channel ID or webhook URL. Leave the saved placeholder unchanged to keep the current destination.'), adminOnly: control('Administrator events only', route.adminOnly, null, 'Shared delivery receives summaries only. Invite and reset credentials are never included.'),
                    directMessage: control('Send Discord DMs', route.directMessage, null, 'Send to opted-in users with verified Discord links.'), allowHttp: control('Allow HTTP webhook', route.allowHttp, null, 'Allow an unencrypted connection. Enable only for a trusted network.'),
                    allowPrivate: control('Allow private-network webhook', route.allowPrivate, null, 'Allow delivery to a trusted internal destination. Keep disabled for public webhooks.'), secret: control('Replace signing secret', '', null, 'At least 32 characters. Leave blank to keep the saved secret.')
                };
                fields.secret.input.type = 'password'; fields.secret.input.autocomplete = 'new-password'; fields.secret.input.maxLength = 1024;
                function refreshAvailability() {
                    const webhook = fields.channel.value() === 'webhook';
                    const unavailable = !webhook && !discordAvailable;
                    fields.channel.input.dataset.choices = '';
                    fields.channel.input.querySelector('option[value="discord"]').disabled = !discordAvailable;
                    for (const name of ['destination', 'directMessage']) fields[name].input.disabled = unavailable;
                    grid.hidden = unavailable;
                    fields.destination.input.type = webhook ? 'password' : 'text';
                    fields.directMessage.root.hidden = webhook;
                    for (const name of ['allowHttp','allowPrivate','secret']) fields[name].root.hidden = !webhook;
                    const title = webhook ? 'Signed webhook' : fields.directMessage.value() ? 'Discord DM' : 'Discord channel';
                    const filter = fields.type.value() === '*' ? 'All events' : fields.type.value();
                    summary.textContent = `${title} · ${pluginName(fields.source.value())} · ${filter}${unavailable ? ' · Unavailable' : ''}`;
                }
                fields.channel.input.addEventListener('change', () => {
                    fields.destination.input.value = fields.channel.value() === route.channel ? route.destination : '';
                    fields.secret.input.value = '';
                    if (fields.channel.value() === 'webhook') fields.directMessage.input.checked = false;
                });
                section.addEventListener('change', refreshAvailability); refreshAvailability();
                const entry = { route, fields, section }; routes.push(entry);
                for (const field of Object.values(fields)) grid.append(field.root);
                section.append(summary, grid, button('Remove route', async () => {
                    fields.secret.input.value = '';
                    if (fields.channel.value() === 'webhook') fields.destination.input.value = '';
                    routes.splice(routes.indexOf(entry), 1); section.remove(); return 'Route removed from this draft.';
                }));
                list.append(section);
                if (!route.destination) fields.destination.input.focus();
            }
            const eraseSecrets = () => {
                for (const { route, fields } of routes) {
                    fields.secret.input.value = '';
                    if (fields.channel.value() === 'webhook' || route.channel === 'webhook')
                        fields.destination.input.value = route.channel === 'webhook' ? route.destination : '';
                }
            };
            const clearDraftCredentials = () => {
                const changed = routes.some(({route,fields}) => fields.secret.input.value ||
                    (fields.channel.value() === 'webhook' && fields.destination.input.value !== (route.channel === 'webhook' ? route.destination : '')));
                eraseSecrets();
                if (changed) status.textContent = 'Unsaved webhook credentials cleared. Enter them again before saving.';
            };
            diagnostics?.addEventListener('suite-diagnostics-show', clearDraftCredentials);
            const newRoute = async channel => {
                if (channel === 'discord' && !discordAvailable) return;
                await loadTypes().catch(() => {});
                if (!disposed) addRoute({ id: crypto.randomUUID(), source: '*', type: '*', channel, destination: '', adminOnly: true,
                    directMessage: false, allowHttp: false, allowPrivate: false });
            };
            async function loadSettings() {
                if (disposed) return;
                const data = await request('settings/notifications', 'GET'); if (disposed) return;
                if(typeof data.discordAvailable==='boolean')discordAvailable=data.discordAvailable;
                addDiscord.hidden = !discordAvailable;
                eraseSecrets(); routes.length = 0; list.replaceChildren(); revision = data.revision; retention.input.value = data.notificationDays;
                blockedLimit.input.value=data.blockedNotificationLimit??500;
                for (const route of data.routes) addRoute(route);
                save.disabled = false;
            }
            const deliveryPanel = make('details'), deliveryStatus = make('p');
            deliveryStatus.setAttribute('role', 'status');
            let deliveryRead;
            const loadDeliveries = () => deliveryRead ??= readDeliveries().finally(() => { deliveryRead = null; });
            async function readDeliveries() {
                if (disposed || !deliveryPanel.open) return;
                const data = await request('settings/notifications/deliveries?skip=' + skip + '&limit=25', 'GET'); if (disposed || !deliveryPanel.open) return;
                deliveries.replaceChildren();
                if (!data.deliveries.length) deliveries.append(make('p', 'No deliveries yet.'));
                for (const delivery of data.deliveries) {
                    const row = make('p', delivery.id + ': ' + delivery.status + ', attempts ' + delivery.attempts + (delivery.error ? ', ' + delivery.error : ''));
                    if (delivery.status === 'dead_letter') row.append(button('Retry', async () => { await request('settings/notifications/deliveries/' + delivery.id + '/retry', 'POST', {}); await loadDeliveries(); return 'Retry queued.'; }, deliveryStatus));
                    deliveries.append(row);
                }
                previousDeliveries.disabled = skip === 0;
                nextDeliveries.disabled = data.deliveries.length < 25;
                previousDeliveries.hidden = nextDeliveries.hidden = previousDeliveries.disabled && nextDeliveries.disabled;
            }
            const previousDeliveries = button('Previous deliveries', async () => { if (!deliveryRead) { skip = Math.max(0, skip - 25); await loadDeliveries(); } }, deliveryStatus);
            const nextDeliveries = button('Next deliveries', async () => { if (!deliveryRead) { skip += 25; await loadDeliveries(); } }, deliveryStatus);
            deliveryPanel.className = 'suiteCard';
            previousDeliveries.hidden = nextDeliveries.hidden = true;
            deliveryPanel.append(make('summary', 'Delivery history'), deliveryStatus, deliveries, previousDeliveries, nextDeliveries);
            deliveryPanel.addEventListener('toggle', () => {
                if (!deliveryPanel.open) return;
                void loadDeliveries().catch(() => { if (!disposed) deliveryStatus.textContent = 'Could not load deliveries. Close and reopen Delivery history to try again.'; });
            });
            if (diagnostics) diagnostics.append(deliveryPanel);
            const save = button('Save routing', async () => {
                if(!blockedLimit.input.reportValidity()||!retention.input.reportValidity())throw Error('Check notification retention limits.');
                const input = { revision, notificationDays: retention.value(),blockedNotificationLimit:blockedLimit.value(), routes: routes.map(({ route, fields }) => ({ id: route.id, ...Object.fromEntries(Object.entries(fields).map(([key, value]) => [key, key === 'secret' ? value.value() || null : value.value()])) })) };
                try { await request('settings/notifications', 'PUT', input); }
                finally {
                    eraseSecrets();
                    for (const route of input.routes) {
                        route.secret = null;
                        if (route.channel === 'webhook') route.destination = '';
                    }
                }
                await loadSettings();
                return 'Routing saved.';
            });
            const catalogPanel = make('details'); catalogPanel.className = 'notificationTypeCatalog suiteCard'; catalogPanel.append(make('summary', 'Notification types'));
            const pushPanel=make('section');pushPanel.className='suiteCard';pushPanel.append(make('h3','Push notifications'));
            const pushEnabled=control('Allow device push',false,null,'Devices need HTTPS (or localhost) and browser permission.');
            const pushDefault=control('Enable push on permitted devices by default',false,null,'Already-granted browser permission can enroll devices by default. Users can opt out per device. Blocked or dismissed permission never enables delivery.');
            const pushMessage=control('Push permission message','Would you like to allow us to send you push notifications? You can turn this off at any time');pushMessage.input.maxLength=1000;pushMessage.input.required=true;
            let pushRevision=0,pushSaved=false,pushDefaultSaved=false,pushMessageSaved=pushMessage.value();
            const pushState=make('p');pushState.setAttribute('role','status');
            const disableImpact=make('p','Turning push off removes enrolled devices. Users will need to enable push again.');
            disableImpact.className='fieldDescription';disableImpact.hidden=true;
            const pushHealth=make('p');deliveryPanel.insertBefore(pushHealth,deliveryStatus);
            pushEnabled.input.disabled=pushDefault.input.disabled=true;
            const savePush=async()=>{if(disposed||pushEnabled.input.disabled||!pushMessage.input.reportValidity())return;pushEnabled.input.disabled=pushDefault.input.disabled=pushMessage.input.disabled=true;pushState.textContent='Saving…';try{await request('settings/notifications/push','PUT',{revision:pushRevision,enabled:pushEnabled.value(),defaultOn:pushDefault.value(),consentMessage:pushMessage.value()});await loadPush();}catch{if(!disposed){pushEnabled.input.checked=pushSaved;pushDefault.input.checked=pushDefaultSaved;pushMessage.input.value=pushMessageSaved;pushState.textContent='Could not save. Refresh this page and try again.';}}finally{if(!disposed)pushEnabled.input.disabled=pushDefault.input.disabled=pushMessage.input.disabled=false;}};
            pushEnabled.input.addEventListener('change',savePush);pushDefault.input.addEventListener('change',savePush);
            pushMessage.input.addEventListener('change',savePush);pushMessage.input.disabled=true;
            const pushOptions=make('details');pushOptions.append(make('summary','Device defaults and permission message'),pushDefault.root,pushMessage.root);
            pushPanel.append(pushEnabled.root,disableImpact,pushOptions,pushState);
            async function loadPush(){if(disposed)return;const value=await request('settings/notifications/push','GET');if(disposed)return;pushRevision=value.revision;pushSaved=value.enabled;pushDefaultSaved=!!value.defaultOn;pushMessageSaved=value.consentMessage??pushMessageSaved;pushMessage.input.value=pushMessageSaved;pushDefault.input.checked=pushDefaultSaved;pushEnabled.input.checked=value.enabled;pushEnabled.input.disabled=pushDefault.input.disabled=pushMessage.input.disabled=false;disableImpact.hidden=!value.enabled;pushState.textContent='';
                 const health=value.deliveryHealth;
                 const messages=[];
                 if(health&&Number.isSafeInteger(health.claimedOrNeedsReview)&&health.claimedOrNeedsReview>0)messages.push('Push deliveries in progress or needing review: '+health.claimedOrNeedsReview+'. Unconfirmed deliveries are not automatically resent; turning notifications off keeps their history.');
                 if(health&&Number.isSafeInteger(health.failed)&&health.failed>0)messages.push('Failed push deliveries: '+health.failed+'.');
                 pushHealth.textContent=messages.join(' ');pushHealth.hidden=!messages.length;
            }
            const catalogList = make('div'); catalogPanel.append(catalogList);
             const libraryPanel = make('details'); libraryPanel.className='suiteCard';
             const librarySummary = make('summary', 'Library events');
             libraryPanel.append(librarySummary);
            const libraryEnabled = control('Notify future library additions', false, null, 'Only new additions are included. Users receive notices only for media they can access.'), libraryEpisodes = control('New episodes', true), libraryMovies = control('New movies', true), libraryFolders = control('Libraries', '', [], 'Leave empty to include all accessible libraries. Only future additions are included.');
            libraryFolders.input.multiple = true; libraryFolders.input.size = 5;
            let libraryRevision = 0;
            const libraryHealth = make('p'); libraryHealth.setAttribute('role', 'status');
            async function loadLibrary() { if(disposed)return; const data = await request('settings/notifications/library', 'GET'); if (disposed) return; libraryRevision = data.settings.revision; libraryEnabled.input.checked = data.settings.enabled; libraryEpisodes.input.checked = data.settings.episodes; libraryMovies.input.checked = data.settings.movies;
                const selected = new Set(data.settings.libraryIds || []); libraryFolders.input.replaceChildren(); for (const folder of data.libraries || []) { const option = make('option', folder.name); option.value = folder.id; option.selected = selected.delete(folder.id); libraryFolders.input.append(option); } for (const id of selected) { const option = make('option', 'Unavailable saved library · ' + id); option.value = id; option.selected = true; libraryFolders.input.append(option); }
                 libraryHealth.textContent = data.health.scopeReviewRequired
                     ? 'Library events are off. Review and save the library selection before turning them on.' : '';
                 librarySummary.textContent = data.health.scopeReviewRequired ? 'Library events — review needed' : 'Library events';
            }
            libraryPanel.append(libraryEnabled.root, libraryEpisodes.root, libraryMovies.root, libraryFolders.root, button('Save library events', async () => { await request('settings/notifications/library', 'PUT', { revision: libraryRevision, enabled: libraryEnabled.value(), episodes: libraryEpisodes.value(), movies: libraryMovies.value(), libraryIds: [...libraryFolders.input.selectedOptions].map(option => option.value) }); await loadLibrary(); return libraryHealth.textContent || 'Library settings saved.'; }, libraryHealth), libraryHealth);
            let typesLoading, typesLoaded = false;
            function loadTypes(reload = false) {
                if (disposed || typesLoaded && !reload) return Promise.resolve();
                return typesLoading ||= readTypes().finally(() => { typesLoading = null; });
            }
            async function readTypes() {
                const data = await request('settings/notifications/types', 'GET'); if (disposed) return;
                sourceChoices = [...new Set([...sourceChoices, ...(data.catalogs || []).map(catalog => catalog.source)])];
                for (const route of routes) for (const source of sourceChoices) if (![...route.fields.source.input.options].some(option => option.value === source)) { const option = make('option', pluginName(source)); option.value = source; route.fields.source.input.append(option); }
                for(const close of studios)close();studios.length=0;catalogList.replaceChildren();
                const modes = data.deliveryModes || [];
                const help = make('details'), modeList = make('ul');
                for (const mode of modes) modeList.append(make('li', mode.label + ' — ' + mode.description));
                help.append(make('summary', 'What the delivery modes do'), modeList,
                    make('p', 'Push still requires permission on each device. Jellyfin popups need a duration in the layout. Discord and signed webhooks use separate routes.'),
                    make('p', 'Critical alerts stay in the inbox and can use Important Push.'));
                if (modes.length) catalogList.append(help);
                for (const catalog of [...(data.catalogs || [])].sort((a,b) => pluginName(a.source).localeCompare(pluginName(b.source)) || a.source.localeCompare(b.source))) {
                    const plugin = make('details'), pluginSummary = make('summary'); plugin.className = 'notificationPluginCatalog'; plugin.dataset.notificationSource = catalog.source;
                     pluginSummary.append(make('span', pluginName(catalog.source)));
                    plugin.append(pluginSummary); catalogList.append(plugin);
                    if(catalog.grouping){
                        const grouping=control('Group related notifications by default',catalog.grouping.defaultEnabled,null,'Grouping key supplied by this plugin: '+catalog.grouping.name+'. Each user can override this default.');
                         const panel=make('div'), feedback=make('p');feedback.setAttribute('role','status');
                         panel.className='notificationTypeDefaults';panel.append(grouping.root,button('Save grouping default',async()=>{await request('settings/notifications/grouping','PUT',{source:catalog.source,revision:catalog.revision,enabled:grouping.value()});catalog.revision++;return 'Grouping saved.';},feedback),feedback);plugin.append(panel);
                    }
                    if (!catalog.types.length) plugin.append(make('p', 'No notification types reported by this plugin.'));
                    for (const type of [...catalog.types].sort((a,b) => a.name.localeCompare(b.name) || a.type.localeCompare(b.type))) {
                    const entry = make('details'), typeSummary = make('summary'); entry.className = 'notificationRegisteredType'; entry.dataset.notificationType = type.type;
                     const deliverySummary = make('small');
                     typeSummary.append(make('span', type.name), deliverySummary); entry.append(typeSummary); plugin.append(entry);
                     const defaultValues = type.defaults || { inApp: true, discord: false, importance: type.recipients === 'administrators' ? 'high' : 'normal' };
                     const updateDeliverySummary = defaults => {
                         const label = modes.find(mode => mode.value === defaults?.importance)?.label;
                          deliverySummary.textContent = (defaults?.inApp === false ? 'Inbox & push off' : label || (defaultValues.importance === 'high' ? 'Important Push' : 'Push')) +
                             (discordAvailable && defaults?.discord ? ' · Discord DMs' : '');
                     };
                      updateDeliverySummary(defaultValues);
                      entry.addEventListener('toggle', openEditor);
                      function openEditor() {
                      if (disposed || !entry.open || !catalogList.contains(entry)) return;
                      entry.removeEventListener('toggle', openEditor);
                      const section = make('fieldset'); section.className = 'notificationTypeSection';
                      section.append(make('legend', 'Delivery defaults'));
                      section.dataset.help = type.trigger + ' Recipients: ' + ({ 'administrators': 'Administrators', 'explicit-users': 'Selected users', 'event': 'Depends on the event' }[type.recipients] || type.recipients) + '.';
                      const inAppDefault = control('Inbox & push', defaultValues.inApp), discordDefault = control('Discord direct messages', defaultValues.discord);
                      const importanceDefault = control('Default delivery mode', defaultValues.importance, modes);
                      const defaultsPanel = make('div'); defaultsPanel.className = 'notificationTypeDefaults';
                      const defaultsFeedback=make('p');defaultsFeedback.setAttribute('role','status');
                     discordDefault.root.hidden = !discordAvailable;
                     importanceDefault.root.hidden = !modes.length;
                     defaultsPanel.append(inAppDefault.root, discordDefault.root, importanceDefault.root, button('Save defaults', async () => {
                         const defaults = { inApp: inAppDefault.value(), discord: discordDefault.value(), importance: importanceDefault.value() || defaultValues.importance };
                         await request('settings/notifications/types/defaults', 'PUT', { source: catalog.source, type: type.type, revision: catalog.revision, defaults });
                          catalog.revision++; updateDeliverySummary(defaults); return 'Defaults saved.';
                      },defaultsFeedback)); section.append(defaultsPanel,defaultsFeedback);
                    const simulated = { source: catalog.source, type: type.type, title: type.example?.title || type.name, body: type.example?.body || type.trigger, severity: type.example?.severity || 'info', exampleImage: !!type.example?.image };
                    const preview = make('div'); preview.setAttribute('aria-label', 'Simulated ' + type.name); preview.className = 'notificationTypePreview';
                    let canvas = type.layout.canvas || null;
                    const drawPreview = () => { if (window.NotificationCard) window.NotificationCard.render(preview, simulated, { canvas: canvas || undefined, simulated: true }); else preview.textContent = simulated.title + ' — ' + simulated.body; };
                     section.append(make('h4', 'Preview'), preview);
                    const studio = make('details'), studioRoot = make('div'); studio.append(make('summary', 'Notification Studio'), studioRoot); section.append(studio);
                    let studioCleanup;
                    studio.addEventListener('toggle', () => { if (disposed || !studio.open || studioCleanup) return; if (!window.NotificationStudio) { studioRoot.textContent = 'Open Notifications in Dashboard → Plugins to use the full studio.'; return; } studioCleanup = window.NotificationStudio.mount(studioRoot, simulated, canvas, value => { canvas = value; drawPreview(); }); studios.push(() => { studioCleanup?.(); studioCleanup = null; }); });
                    const density = control('Layout', type.layout.density, [{value:'compact',label:'Compact'}, {value:'standard',label:'Standard'}]);
                    density.input.dataset.choices = '';
                    const length = control('Summary length', type.layout.summaryLength, null, '60–300 characters. Full details remain available when expansion is enabled.'); length.input.min = 60; length.input.max = 300;
                    const expand = control('Expandable details', type.layout.expandable);
                    const message = control('Message template', type.layout.messageTemplate || '', null, 'Optional plain text. Use {media} for the title and {days} for a removal delay. Blank keeps the plugin message.'); message.input.maxLength = 400;
                      const toast = control('Important Push popup duration (seconds)', type.layout.toastSeconds || 0, null, 'A value of 0 uses the default of 6 seconds. This does not change device push.'); toast.input.min = 0; toast.input.max = 10;
                    const expiry=control('Archive after viewing (hours)',type.layout.expireAfterViewHours||0,null,'0 keeps notifications until dismissed. Applies to new publications; archived entries remain in History.');expiry.input.min=0;expiry.input.max=8760;
                    const behavior=make('details');behavior.className='notificationTypeBehavior';behavior.append(make('summary','Message & delivery behavior'));
                     const layoutFeedback=make('p');layoutFeedback.setAttribute('role','status');
                     const presentation=make('div');presentation.className='notificationTypePresentation';presentation.append(density.root,length.root,expand.root,message.root,toast.root,expiry.root);behavior.append(presentation);section.append(behavior, button('Save layout', async () => {
                         const invalid=[length.input,toast.input,expiry.input].find(input=>!input.validity.valid);
                         if (invalid) { behavior.open=true;invalid.reportValidity();throw Error('Check layout durations and summary length.'); }
                        if(studioCleanup?.validate?.()===false)throw Error('Check the studio fields before saving the layout.');
                        const savedCanvas=studioCleanup?.getCanvas?.()||canvas;
                         await request('settings/notifications/types/layout', 'PUT', { source: catalog.source, type: type.type, revision: catalog.revision, layout: { density: density.value(), summaryLength: length.value(), expandable: expand.value(), messageTemplate: message.value() || null, toastSeconds: toast.value(),expireAfterViewHours:expiry.value()||null, canvas:savedCanvas } }); catalog.revision++;studioCleanup?.markSaved?.(savedCanvas||window.NotificationCard.defaults());return 'Layout saved.';
                     },layoutFeedback),layoutFeedback); entry.append(section);
                     drawPreview();
                     }
                    }
                }
                if (!data.catalogs?.length) catalogList.append(make('p', 'No plugin notification types registered yet.'));
                typesLoaded = true;
            }
            const catalogStatus=make('p');catalogStatus.setAttribute('role','status');
            catalogPanel.append(button('Reload saved notification types', async () => { await loadTypes(true); return 'Saved notification types loaded.'; }, catalogStatus), catalogStatus);
            catalogPanel.addEventListener('toggle', () => { if (catalogPanel.open) void loadTypes().catch(() => { if (!disposed) catalogStatus.textContent = 'Could not load notification types. Try reloading them.'; }); });
            const routesPanel = make('details'); routesPanel.className = 'suiteCard';
            const addDiscord = button('Add Discord route', () => newRoute('discord'));
            addDiscord.hidden = !discordAvailable;
            routesPanel.append(make('summary', 'Delivery routes and retention'), retention.root,blockedLimit.root, list,
                  addDiscord, button('Add signed webhook', () => newRoute('webhook')), save, button('Reload saved routing', async () => { await loadSettings(); return 'Saved routing loaded.'; }),
                 button('Send test notification', async () => { await request('settings/notifications/test', 'POST', {}); await loadDeliveries(); return 'Test notification created.'; }), status);
            editor.replaceChildren(catalogPanel, pushPanel, libraryPanel, routesPanel);
            if (!diagnostics) editor.append(deliveryPanel);
            root.replaceChildren(editor);
            const cleanup = () => { if (disposed) return; disposed = true; signal?.removeEventListener('abort', cleanup); diagnostics?.removeEventListener('suite-diagnostics-show',clearDraftCredentials); for (const close of studios) close(); studios.length = 0; eraseSecrets(); deliveryPanel.remove(); root.replaceChildren(); root.removeAttribute('aria-busy'); };
            signal?.addEventListener('abort', cleanup, { once: true });
            if (signal?.aborted) cleanup();
            try { await loadSettings(); }
            catch (error) { if (!disposed) { status.textContent = error.message; save.disabled = true; } }
            if (disposed) return cleanup;
            await Promise.all([
                loadPush().catch(() => { if (!disposed) pushState.textContent = 'Could not load push notification settings. Reopen Notifications to retry.'; }),
                 loadLibrary().catch(() => { if (!disposed) { librarySummary.textContent='Library events — unavailable';libraryHealth.textContent = 'Could not load library settings. Reopen Notifications to retry.'; libraryPanel.querySelectorAll('input,select,button').forEach(control => control.disabled = true); } })
            ]);
            if (!disposed) { editor.disabled = false; root.setAttribute('aria-busy', 'false'); }
            return cleanup;
        }
    };
})();
