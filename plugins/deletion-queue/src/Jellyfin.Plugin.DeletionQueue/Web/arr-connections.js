(function () {
    'use strict';
    const page = document.getElementById('deletionQueueAdmin');
    const root = page?.querySelector('[data-arr-connections]');
    if (!root || root.dataset.bound) return;
    root.dataset.bound = 'true';
    let active = true, generation = 0, token = ApiClient.accessToken(), loading = null, loaded = false;
    const visible = () => !root.closest('[data-workspace-panel]')?.hidden;
    const cards = [];
    const value = (object, key) => object?.[key] ?? object?.[key[0].toUpperCase() + key.slice(1)];
    const make = (tag, text) => { const element = document.createElement(tag); if (text) element.textContent = text; return element; };
    function clear() {
        for (const card of cards) {
            card.key.value = ''; card.url.value = ''; card.saved = null;
            card.review.hidden = true; card.review.replaceChildren();
            card.mappings.replaceChildren(); card.mappingRows = []; card.addMapping.disabled = true;
            card.save.disabled = true; card.test.disabled = true; card.allow.checked = false; card.allow.disabled = true;
            card.removal.hidden = true;
            card.updateMappings(); connectionBadge(card, 'Loading…');
        }
    }
    function current(view) {
        if (!active || generation !== view) return false;
        if (ApiClient.accessToken() !== token) {
            generation++; clear();
            for (const card of cards) card.status.textContent = 'Account changed. Reopen settings before continuing.';
            return false;
        }
        return true;
    }
    async function request(card, method, suffix, body, view) {
        if (!current(view)) throw new DOMException('Settings closed or session changed', 'AbortError');
        const response = await ApiClient.ajax({
            url: ApiClient.getUrl('DeletionQueue/admin/arr/' + card.source + suffix), type: method,
            contentType: 'application/json', dataType: 'json', data: body ? JSON.stringify(body) : undefined
        });
        if (!current(view)) throw new DOMException('Settings closed or session changed', 'AbortError');
        return response;
    }
    async function failure(card, error, view, operation = 'load') {
        if (!current(view) || error?.name === 'AbortError') return;
        card.key.value = '';
        let data = error?.responseJSON;
        if (!data && typeof error?.json === 'function') {
            try { data = await error.json(); } catch { /* Never display a raw response. */ }
        }
        if (!current(view)) return;
        const code = value(data, 'code');
        const uncertainSave = operation === 'save' && (!error?.status || error.status === 408 || error.status >= 500);
        if (code === 'RevisionChanged' || uncertainSave) {
            card.saved = null;
            card.save.disabled = card.test.disabled = true;
            card.status.textContent = 'Loading the latest saved connection…';
            try {
                const saved = await request(card, 'GET', '', undefined, view);
                reviewSaved(card, saved, uncertainSave && code !== 'RevisionChanged');
                return;
            } catch (refreshError) {
                if (!current(view) || refreshError.name === 'AbortError') return;
                card.status.textContent = 'Could not load the saved connection. Reopen settings before saving.';
                return;
            }
        }
        if (operation === 'load') card.saved = null;
        card.save.disabled = !card.saved; card.test.disabled = !card.saved || !value(card.saved, 'keyConfigured');
        card.status.textContent = code === 'ArrNewEndpointNeedsKey' ? 'Enter the API key for this URL.'
            : code === 'ArrEffectContractUnreviewed' ? 'This version is not approved for removal. Turn off removal to save this connection for metadata.'
            : code === 'InvalidArrPathMapping' ? 'Check the path mappings. Use absolute paths without parent-directory segments.'
            : code === 'AmbiguousArrPathMapping' ? 'Mapping paths overlap. Use a single mapping for each folder.'
            : operation === 'save' && code === 'ConnectionVerificationFailed' ? 'Could not connect. Check the URL and API key. Nothing was saved.'
            : 'Operation could not be confirmed. Check the connection or reload the page. No automatic retry was made.';
    }
    function applySavedConnection(card, saved) {
        card.saved = saved;
        card.save.disabled = false; card.test.disabled = !value(saved, 'keyConfigured');
        card.key.placeholder = value(saved, 'keyConfigured') ? 'Leave blank to keep saved key' : '';
        card.removal.hidden = value(saved, 'executionIntegrated') === true;
        connectionBadge(card, value(saved, 'keyConfigured')
            ? value(saved, 'effectsEnabled') ? 'Removal enabled' : 'Metadata only'
            : 'Not set up');
    }
    function display(card, saved, wasSaved = false) {
        applySavedConnection(card, saved);
        card.url.value = value(saved, 'baseUrl') || ''; card.key.value = '';
        card.allow.disabled = false; card.allow.checked = value(saved, 'effectsEnabled') === true;
        card.status.textContent = wasSaved && value(saved, 'keyConfigured') ? 'Connection saved.' : '';
        card.mappings.replaceChildren(); card.mappingRows = [];
        for (const mapping of value(saved, 'pathMappings') || []) mappingRow(card, mapping);
        card.addMapping.disabled = card.mappingRows.length >= 32;
        card.updateMappings();
    }
    function reviewSaved(card, saved, uncertain) {
        const { review } = card;
        const heading = make('h4', uncertain ? 'Review the saved connection' : 'Saved connection changed');
        heading.tabIndex = -1;
        const mappings = make('ul');
        for (const mapping of value(saved, 'pathMappings') || []) {
            mappings.append(make('li', `${value(mapping, 'arrPath')} → ${value(mapping, 'jellyfinPath')}`));
        }
        const actions = make('div');
        actions.className = 'dq-actions';
        const choose = (label, apply) => {
            const control = make('button', label);
            control.type = 'button'; control.className = 'emby-button raised';
            control.onclick = () => {
                if (!current(generation) || !visible() || review.hidden || card.busy) return;
                review.hidden = true; review.replaceChildren();
                apply();
                card.url.focus();
            };
            actions.append(control);
        };
        choose('Use saved settings', () => display(card, saved));
        choose('Keep my draft', () => {
            applySavedConnection(card, saved);
            card.status.textContent = 'Draft kept. Review the removal permission and paths before saving again.';
        });
        review.replaceChildren(heading, make('p', value(saved, 'baseUrl') || 'No saved URL'),
            make('p', value(saved, 'effectsEnabled') ? 'Removal enabled' : 'Removal off'),
            make('p', mappings.childElementCount ? 'Saved path mappings' : 'No saved path mappings'), mappings, actions);
        review.hidden = false;
        card.status.textContent = 'Review the saved connection before saving again.';
        heading.focus();
    }
    function connectionBadge(card, text, tone = 'neutral') {
        card.badge.replaceChildren(window.SuiteAdminUI?.badge?.(text, tone) || make('span', text));
    }
    function mappingRow(card, mapping = {}) {
        const row = make('div'), arr = make('input'), native = make('input'), remove = make('button', '×');
        row.className = 'dq-path-row';
        const arrLabel = make('label', (card.source === 'radarr' ? 'Radarr' : 'Sonarr') + ' path'), nativeLabel = make('label', 'Jellyfin path');
        for (const input of [arr, native]) { input.type = 'text'; input.required = true; input.maxLength = 4096; input.setAttribute('is', 'emby-input'); }
        arr.value = value(mapping, 'arrPath') || ''; native.value = value(mapping, 'jellyfinPath') || '';
        arr.dataset.mapping = 'arr'; native.dataset.mapping = 'jellyfin';
        arrLabel.append(arr); nativeLabel.append(native);
        remove.type = 'button'; remove.className = 'emby-button raised dq-path-remove'; remove.setAttribute('aria-label', 'Remove mapping'); remove.title = 'Remove mapping';
        const record = { arr, native }; card.mappingRows.push(record);
        remove.addEventListener('click', () => {
            if (!current(generation) || card.busy || !card.saved) return;
            card.mappingRows = card.mappingRows.filter(item => item !== record); row.remove(); card.addMapping.disabled = false;
            card.updateMappings();
        });
        row.append(arrLabel, nativeLabel, remove); card.mappings.append(row);
    }
    for (const source of ['radarr', 'sonarr']) {
        const section = make('section'), title = make('h3', source === 'radarr' ? 'Radarr' : 'Sonarr');
        section.className = 'dq-connection-card';
        const heading = make('header'), icon = make('span', source === 'radarr' ? 'movie' : 'tv');
        heading.className = 'dq-connection-heading';
        icon.className = 'material-icons dq-connection-icon'; icon.setAttribute('aria-hidden', 'true');
        const headingText = make('div'), badge = make('div');
        badge.className = 'dq-connection-badge';
        headingText.append(title, make('p', source === 'radarr' ? 'Movies' : 'Series and seasons'));
        heading.append(icon, headingText, badge);
        const removal = window.SuiteAdminUI?.badge?.('Removal unavailable in this build', 'warning') || make('span', 'Removal unavailable in this build');
        removal.classList.add('dq-removal-status'); removal.hidden = true;
        const form = make('form'), urlLabel = make('label', 'Internal connection URL'), keyLabel = make('label', 'API key');
        const url = make('input'), key = make('input'), save = make('button', 'Save connection'), test = make('button', 'Test saved connection');
        url.id = 'dq-arr-' + source + '-url'; url.type = 'url'; url.required = true; url.maxLength = 2048; url.autocomplete = 'off';
        key.id = 'dq-arr-' + source + '-key'; key.type = 'password'; key.autocomplete = 'new-password'; key.maxLength = 512;
        urlLabel.htmlFor = url.id; keyLabel.htmlFor = key.id;
        url.setAttribute('is', 'emby-input'); key.setAttribute('is', 'emby-input');
        const urlContainer = make('div'), keyContainer = make('div'); urlContainer.className = keyContainer.className = 'inputContainer';
        const keyHeading = make('div'); keyHeading.className = 'dq-key-label'; keyHeading.append(keyLabel);
        const keyHelp = window.SuiteAdminUI?.help('Enter the provider API key. For a different URL, enter the key again even if it has the same value.', 'API key help');
        if (keyHelp) keyHeading.append(keyHelp);
        urlContainer.append(urlLabel, url); keyContainer.append(keyHeading, key);
        save.type = 'submit'; test.type = 'button'; save.className = 'emby-button raised button-submit'; test.className = 'emby-button raised';
        save.disabled = test.disabled = true;
        const status = make('p', 'Loading connection…'); status.setAttribute('role', 'status'); status.setAttribute('aria-live', 'polite');
        const mappings = make('div'), addMapping = make('button', 'Add path mapping');
        addMapping.type = 'button'; addMapping.className = 'emby-button raised'; addMapping.disabled = true;
        const actions=make('div');actions.className='dq-actions';actions.append(save,test);
        const paths = make('details'); paths.className = 'dq-path-mappings';
        const pathTitle = make('summary', 'Path mappings'), count = make('span');
        count.className = 'dq-mapping-count';
        pathTitle.append(count);
        const pathHelp = window.SuiteAdminUI?.help?.('Match each provider media folder to the same folder as seen by Jellyfin. Use only absolute paths. Leave this empty when both services use identical paths.', 'Path mapping help');
        if (pathHelp) pathTitle.append(pathHelp);
        paths.append(pathTitle, mappings, addMapping);
        const optIn = make('label'), allow = make('input');
        optIn.className = 'dq-provider-opt-in'; allow.type = 'checkbox'; allow.disabled = true;
        optIn.append(allow, document.createTextNode(source === 'radarr' ? 'Allow Radarr to remove movie files' : 'Allow Sonarr to remove series and season files'));
        const permission = make('div'); permission.className = 'dq-connection-permission';
        permission.append(optIn);
        const effectHelp = window.SuiteAdminUI?.help?.('This permits the scheduled task to remove the exact verified files when a request passes its rule and safety checks. Leave it off to use this provider for metadata only.', 'Removal permission help');
        if (effectHelp) permission.append(effectHelp);
        const review = make('div'); review.hidden = true;
        form.append(urlContainer,keyContainer,paths,permission,actions,status,review);section.append(heading,removal,form);
        root.insertBefore(section,root.querySelector('[data-seerr-card]'));
        const card = { source, key, url, save, test, status, review, removal, allow, mappings, paths, badge, addMapping, mappingRows: [], saved: null, busy: false,
            updateMappings() { count.textContent = String(this.mappingRows.length); } };
        cards.push(card);
        addMapping.addEventListener('click', () => {
            if (!current(generation) || card.busy || !card.saved || card.mappingRows.length >= 32) return;
            mappingRow(card); addMapping.disabled = card.mappingRows.length >= 32; card.updateMappings();
        });
        form.addEventListener('submit', async event => {
            event.preventDefault(); const view = generation;
            if (!current(view) || card.busy || !card.saved || !url.checkValidity() ||
                card.mappingRows.some(row => !row.arr.checkValidity() || !row.native.checkValidity())) return;
            card.busy = true; save.disabled = test.disabled = true;
            const body = { commandId: window.DeletionRequestsUI.commandId(), connection: {
                revision: value(card.saved, 'revision'), baseUrl: url.value || null, apiKey: key.value || null,
                effectsEnabled: allow.checked,
                pathMappings: card.mappingRows.map(row => ({ version: 1, arrPath: row.arr.value, jellyfinPath: row.native.value }))
            } };
            key.value = ''; status.textContent = 'Testing before saving…';
            try {
                const pending = request(card, 'PUT', '', body, view); body.connection.apiKey = null;
                const saved = await pending;
                if (current(view)) {
                    display(card, saved, true);
                    page.dispatchEvent(new Event('dq-arr-saved'));
                }
            } catch (error) { await failure(card, error, view, 'save'); }
            finally { card.busy = false; if (active && view !== generation) load(); }
        });
        test.addEventListener('click', async () => {
            const view = generation;
            if (!current(view) || card.busy || !card.saved || test.disabled) return;
            card.busy = true; save.disabled = test.disabled = true; key.value = '';
            status.textContent = 'Testing saved connection…';
            try {
                const result = await request(card, 'POST', '/test', {}, view);
                if (current(view)) {
                    const working = value(result, 'working') === true;
                    status.textContent = working && value(result, 'effectContractReviewed') === false
                        ? 'Connected. This version is not approved for removal.'
                        : working ? 'Saved connection verified.' : 'Connection could not be verified.';
                    if (working && value(result, 'effectContractReviewed') !== false) {
                        const version = value(result, 'version');
                        if (typeof version === 'string' && /^[\d.]{1,40}$/.test(version)) status.textContent += ` Version ${version}.`;
                    }
                }
            } catch (error) { await failure(card, error, view, 'test'); }
            finally {
                card.busy = false;
                if (current(view) && card.saved) { save.disabled = false; test.disabled = !value(card.saved, 'keyConfigured'); }
                else if (active && view !== generation) load();
            }
        });
    }
    const guide = `# Deletion Requests — connection setup

## Which connection?
- Radarr verifies movies. Sonarr verifies whole series and individual seasons.
- Seerr is optional requester metadata. Use a verified shared Account Hub connection or save a separate connection locally.
- Enter the internal URL and API key in Jellyfin. Never paste keys, saved URLs or production paths into an AI prompt.
- Leave removal off until you have tested the saved connection, reviewed the provider version and checked your paths.

## Draft path mappings with an AI
Give the agent this format and synthetic stand-ins for the same folders as seen by each service. Use one document per provider. The import accepts only provider, version and mappings. It cannot save a connection, change removal permission or import credentials. Replace the placeholders locally, then save the provider card.

\`\`\`json
${JSON.stringify({ version: 1, format: 'deletion-requests-path-mappings', provider: 'radarr', pathMappings: [{ arrPath: '/provider/movies', jellyfinPath: '/jellyfin/movies' }] }, null, 2)}
\`\`\`

Use absolute paths. Where paths already match, leave mappings empty. A mapping describes an equivalent directory prefix, not a new media scope. Do not include overlapping prefixes.
`;
    let clearExchange;
    function mountExchange() {
        const host = page.querySelector('[data-connection-exchange]');
        if (!host || clearExchange || !window.RemovalCanvas) return;
        const template = (provider, folder) => ({ version: 1, format: 'deletion-requests-path-mappings', provider,
            pathMappings: [{ arrPath: `/provider/${folder}`, jellyfinPath: `/jellyfin/${folder}` }] });
        clearExchange = window.RemovalCanvas.jsonExchange(host, {
            title: 'Connection guides and path mapping JSON', label: 'Path mapping JSON',
            valid: () => visible() && current(generation),
            exports: [
                ['Export Radarr example', 'radarr-path-mappings.json', () => template('radarr', 'movies')],
                ['Export Sonarr example', 'sonarr-path-mappings.json', () => template('sonarr', 'series')]
            ],
            guide: ['Connection setup guide', () => guide],
            imports: [['Add mappings to draft', (text, isCurrent) => {
                const document = JSON.parse(text);
                const card = cards.find(item => item.source === document?.provider);
                if (!document || document.version !== 1 || document.format !== 'deletion-requests-path-mappings' ||
                    Object.keys(document).some(key => !['version', 'format', 'provider', 'pathMappings'].includes(key)) || !card ||
                    !Array.isArray(document.pathMappings) || !document.pathMappings.length ||
                    document.pathMappings.some(row => !row || Object.keys(row).length !== 2 ||
                        ![row.arrPath, row.jellyfinPath].every(path => typeof path === 'string' && path.length <= 4096 &&
                            /^(?:[\\/](?![\\/])|[a-z]:[\\/])/i.test(path) && !/[\x00-\x1f\x7f]/.test(path))))
                    throw Object.assign(new Error(), { importMessage: 'Use the example format with absolute path pairs. Credentials and connection changes are not imported.' });
                if (!card.saved || card.busy) throw Object.assign(new Error(), { importMessage: 'Wait for the provider card to load.' });
                if (card.mappingRows.length + document.pathMappings.length > 32)
                    throw Object.assign(new Error(), { importMessage: 'Limit: 32 mappings per provider. Nothing imported.' });
                if (!isCurrent()) return;
                for (const row of document.pathMappings) mappingRow(card, row);
                card.updateMappings(); card.addMapping.disabled = card.mappingRows.length >= 32;
                card.paths.open = true;
                card.status.textContent = 'Mappings added to the draft. Check the paths before saving.';
                return `${card.source === 'radarr' ? 'Radarr' : 'Sonarr'} draft updated.`;
            }]]
        });
    }
    function load() {
        if (!active || !visible() || loaded || loading) return loading;
        const view = generation;
        loading = Promise.allSettled(cards.map(async card => {
            if (card.busy) return;
            card.busy = true; card.save.disabled = card.test.disabled = true;
            try { const saved = await request(card, 'GET', '', undefined, view); if (current(view)) display(card, saved); }
            catch (error) { await failure(card, error, view); }
            finally { card.busy = false; }
        })).finally(() => {
            loading = null;
            if (view === generation) loaded = true;
            else if (active && ApiClient.accessToken() === token) load();
        });
        return loading;
    }
    function hide() { active = false; generation++; loaded = false; clearExchange?.(); clear(); }
    function show() {
        if (!active) { active = true; token = ApiClient.accessToken(); generation++; }
        if (visible()) { mountExchange(); load(); }
    }
    page.addEventListener('pageshow', show); page.addEventListener('viewshow', show);
    page.addEventListener('dq-section', event => {
        if (event.detail?.section === 'connections') { mountExchange(); load(); }
        else {
            clearExchange?.();
            for (const card of cards) card.key.value = '';
        }
    });
    for (const event of ['pagehide', 'viewhide', 'viewdestroy', 'suite-session-changed']) page.addEventListener(event, hide);
    window.addEventListener('pagehide', hide); window.addEventListener('hashchange', hide);
    load();
})();
