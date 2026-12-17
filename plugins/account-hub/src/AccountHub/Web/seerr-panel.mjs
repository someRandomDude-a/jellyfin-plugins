// Theme-owned native controls. The host request function owns native auth, aborts, fresh-proof dialogs and proof erasure.
export async function mountSeerrPanel(root, { request, make, field, table, button, signal, initialUser = null, perUser = false, jobsOnly = false }) {
    let disposed = false, nativeSkip = 0, upstreamSkip = 0, jobsSkip = 0, selected, configured = false;
    const epochs = { connection: 0, people: 0, editor: 0, directory: 0, jobs: 0 };
    const current = (key, epoch) => !disposed && !signal?.aborted && epochs[key] === epoch;
    let catalog = [], busy = false, uncertain = false;
    const message = make('p'); message.setAttribute('role', 'status'); message.setAttribute('aria-live', 'polite');
    const connection = make('section'), people = make('section'), editor = make('section'), directory = make('section'), jobs = make('section');
    root.replaceChildren(make('h3', perUser ? 'Seerr for ' + initialUser.username : 'Seerr maintenance'), message, connection, ...(!perUser && !jobsOnly ? [people] : []), ...(!jobsOnly ? [editor, directory] : []), jobs);
    const uncertaintyMessage = 'Outcome uncertain. Inspect jobs and current state; no operation will be automatically resent.';
    const run = work => async () => { if (disposed || signal?.aborted) return; try { if (!uncertain) message.textContent = ''; message.classList.remove('hubError'); await work(); } catch (e) { if (!disposed && e.name !== 'AbortError') { message.classList.add('hubError'); message.textContent = (uncertain ? uncertaintyMessage + ' ' : '') + e.message; } } };
    const action = (label, fn) => button(label, run(fn));
    function paginate(host, label, offset, limit, more, loadPage) {
        const move = async target => {
            if (previous.disabled || !host.contains(previous)) return;
            previous.disabled = next.disabled = true;
            try { await loadPage(target); }
            finally { previous.disabled = next.disabled = false; }
        };
        const previous = action('Previous', () => move(offset - limit));
        const next = action('Next', () => move(offset + limit));
        previous.setAttribute('aria-label', 'Previous ' + label);
        next.setAttribute('aria-label', 'Next ' + label);
        previous.hidden = !offset; next.hidden = !more;
        if (offset || more) host.append(previous, next);
    }
    const dependent = (label, fn) => { const b = action(label, fn); b.disabled = !configured; b.title = configured ? '' : 'Configure the Seerr URL and API key in Settings, save, then discover / verify the connection.'; return b; };
    const command = async (operation, payload, valid = () => true) => {
        if (busy || uncertain || disposed || signal?.aborted || !valid()) return;
        busy = true;
        const controls = [...root.querySelectorAll('button, input, select')].map(node => [node, node.disabled]);
        for (const [node] of controls) node.disabled = true;
        let sent = false;
        try {
            const workspace = await request('workspace');
            if (disposed || signal?.aborted || !valid()) return;
            sent = true;
            const result = await request('seerr/commands/' + operation, 'POST', { commandId: crypto.randomUUID(), revision: workspace.revision, payload }, true);
            if (!disposed && !signal?.aborted) {
                uncertain = result.status === 'unknown' || result.remediationPending === true;
                message.textContent = uncertain ? uncertaintyMessage : 'Command accepted, not completed. Refresh jobs to review the upstream result.';
                await loadJobs();
            }
            return result;
        } catch (error) {
            if (sent) uncertain = true;
            throw error;
        } finally { busy = false; for (const [node, disabled] of controls) if (node.isConnected) node.disabled = disabled; }
    };
    async function loadConnection() {
        const epoch = ++epochs.connection;
        const data = await request('seerr/connection'); if (!current('connection', epoch)) return;
        configured = data.effectiveConfigured ?? (!!data.baseUrl && data.keyConfigured === true);
        catalog = Array.isArray(data.permissionCatalog) ? data.permissionCatalog : [];
        const connectionHelp = make('details'); connectionHelp.className = 'suiteExplanation';
        connectionHelp.append(make('summary', 'Connection details'), make('p', data.capabilities ? 'Seerr ' + data.capabilities.version + ' · ' + data.capabilities.source + ' · ' + data.capabilities.fingerprint : 'HTTP and private-network access require approval in Settings.'));
        connection.replaceChildren(make('h3', 'Connection'), make('p', data.capabilities ? 'Verified.' : 'Not verified. Save the Seerr URL and API key in Settings, then test the connection.'), connectionHelp,
            ...(data.warnings || []).map(w => make('p', w)), dependent('Test connection', async () => {
                if (busy) return; busy = true;
                try { await request('seerr/test', 'POST', {}); await loadConnection(); if (!perUser && !jobsOnly) await loadPeople(); if (selected) await edit(); }
                finally { busy = false; }
            }));
    }
    async function loadPeople() {
        const epoch = ++epochs.people;
        const data = await request('users?skip=' + nativeSkip + '&limit=50'); if (!current('people', epoch)) return;
        people.replaceChildren(make('h3', 'Jellyfin accounts'), table(['Account', 'State', 'Actions'], data.items.map(user => {
            const choose = dependent('Manage', async () => { if (busy || user.administrator || user.disabled) return; selected = Object.freeze({ ...user }); upstreamSkip = 0; await edit(); });
            choose.setAttribute('aria-label', 'Manage Seerr for ' + user.username);
            choose.disabled ||= user.administrator || user.disabled;
            return [user.username, user.administrator ? 'Protected administrator' : user.disabled ? 'Disabled' : 'Active', choose];
        })));
        paginate(people, 'accounts', nativeSkip, 50, nativeSkip + 50 < data.total, offset => { nativeSkip = offset; return loadPeople(); });
    }
    async function edit() {
        if (!selected || disposed) return;
        const epoch = ++epochs.editor, user = selected;
        const valid = () => current('editor', epoch) && selected === user;
        ++epochs.directory; editor.replaceChildren(); directory.replaceChildren();
        const data = await request('users/' + user.id + '/seerr'); if (!current('editor', epoch)) return;
        editor.replaceChildren();
        if (!perUser) editor.append(make('h3', 'Seerr for ' + user.username));
        if (!data.linked) {
            editor.append(make('p', 'No linked Seerr account. Create one or review an existing account below.'),
                dependent('Provision native account', async () => { await command('provision', { userId: user.id }, valid); }), make('p', 'Check the Jellyfin account ID before linking. A matching name is not enough.'));
            await loadDirectory(user); return;
        }
        editor.append(make('p', 'Seerr account #' + data.link.seerrId + (data.drift ? ' · Settings differ from saved values.' : '')));
        const desired = data.link.desired || data.actual;
        const permissions = make('fieldset'); permissions.append(make('legend', 'Seerr permissions'));
        const definitions = catalog.filter(p => Number.isSafeInteger(p.value) && p.value > 2 && p.value <= 1073741824 && (p.value & (p.value - 1)) === 0);
        const mask = definitions.reduce((value, p) => value + p.value, 0);
        if (!definitions.length || definitions.length !== catalog.length || new Set(definitions.map(p => p.value)).size !== definitions.length || !Number.isSafeInteger(desired.permissions) || desired.permissions < 0 || (desired.permissions & 2) !== 0 || data.link.desired && (desired.permissions > 2147483647 || (desired.permissions & ~mask) !== 0)) {
            editor.append(make('p', 'The reviewed permission catalog is unavailable or incompatible. No permission changes can be saved. Refresh connection details.'));
            return;
        }
        const choices = definitions.map(p => {
            const control = field(p.name, (desired.permissions & p.value) === p.value, { help: p.description });
            return { ...control, bit: p.value, description: p.description || '' };
        });
        permissions.append(table(['Permission', 'Description'], choices.map(c => [c.root, c.description])));
        const movieLimit = field('Movie quota limit (0 unlimited; blank inherits)', desired.movieQuota.limit ?? '', { min: 0, max: 100000 }); movieLimit.input.type = 'number';
        const movieDays = field('Movie quota days (blank inherits)', desired.movieQuota.days ?? '', { min: 1, max: 365 }); movieDays.input.type = 'number';
        const tvLimit = field('TV quota limit (0 unlimited; blank inherits)', desired.tvQuota.limit ?? '', { min: 0, max: 100000 }); tvLimit.input.type = 'number';
        const tvDays = field('TV quota days (blank inherits)', desired.tvQuota.days ?? '', { min: 1, max: 365 }); tvDays.input.type = 'number';
        const quota = (limit, days) => {
            const read = control => control.input.value.trim() === '' ? null : Number(control.input.value);
            const value = { limit: read(limit), days: read(days) };
            if ((value.limit === null) !== (value.days === null) || value.limit !== null && (!Number.isInteger(value.limit) || value.limit < 0 || value.limit > 100000 || !Number.isInteger(value.days) || value.days < 1 || value.days > 365)) throw Error('Enter both a quota limit and days, or leave both blank to inherit.');
            return value;
        };
        const layout = make('div'); layout.className = 'hubSideBySide'; const quotas = make('fieldset'); quotas.append(make('legend', 'Seerr quotas'), table(['Media', 'Limit', 'Window (days)'], [['Movies', movieLimit.root, movieDays.root], ['TV', tvLimit.root, tvDays.root]])); layout.append(permissions, quotas);
        quotas.dataset.help = 'Leave both fields blank to use Seerr defaults. A limit of 0 means unlimited.';
        editor.append(make('p', 'Manage users bypasses quotas. Remove that permission and wait for completion before changing quotas.'), layout,
            action('Queue desired state / reconcile', async () => {
                if (!valid() || busy || uncertain) return;
                const next = { permissions: choices.reduce((value, c) => value + (c.input.checked ? c.bit : 0), 0), movieQuota: quota(movieLimit, movieDays), tvQuota: quota(tvLimit, tvDays) };
                if ((data.actual.permissions & 8) !== 0 && (JSON.stringify(next.movieQuota) !== JSON.stringify(data.actual.movieQuota) || JSON.stringify(next.tvQuota) !== JSON.stringify(data.actual.tvQuota))) throw Error('Remove Manage users first, wait for its job to complete, then refresh actual state before changing quotas.');
                await command('desired', { userId: user.id, desired: next }, valid);
            }),
            action('Unlink without upstream deletion', async () => { if (await command('unlink', { userId: user.id }, valid)) await edit(); }),
            action('Review linked Seerr ID', () => { if (valid()) return loadDirectory(user); }), action('Refresh actual state', () => { if (valid()) return edit(); }),
            action('Read request history (no identities)', async () => {
                if (!valid()) return;
                const history = await request('users/' + user.id + '/seerr/requests?limit=20&skip=0');
                if (current('editor', epoch)) editor.append(table(['Request', 'Kind', 'State', 'Created'], history.items.map(r => [r.id, r.mediaType, r.status, r.createdAt])));
            }));
    }
    const canonical = value => String(value || '').replaceAll('-', '').toLowerCase();
    async function loadDirectory(user = selected) {
        const epoch = ++epochs.directory;
        if (!configured || !user) return;
        const data = await request('seerr/users?skip=' + upstreamSkip + '&limit=100'); if (!current('directory', epoch) || selected !== user) return;
        const candidate = field('Seerr ID to verify', '', { min: 2 }); candidate.input.type = 'number';
        directory.replaceChildren(make('h3', 'Link a Seerr account'), make('p', 'The Jellyfin account ID must match; names are not enough. Unlink an existing account before replacing it.'), candidate.root,
            dependent('Verify Seerr ID', async () => {
                const id = Number(candidate.input.value); if (!Number.isSafeInteger(id) || id < 2 || id > 2147483647) throw Error('Enter a valid non-owner Seerr ID.');
                const result = await command('link', { userId: user.id, seerrId: id }, () => current('directory', epoch) && selected === user);
                if (result && selected === user) await edit();
            }), table(['Account', 'Native ID evidence', 'State', 'Action'], data.items.map(account => {
            const link = dependent('Verify and link', async () => { const result = await command('link', { userId: user.id, seerrId: account.id }, () => current('directory', epoch) && selected === user); if (result && selected === user) await edit(); });
            link.setAttribute('aria-label', 'Verify and link #' + account.id);
            link.disabled ||= account.protectedAccount || canonical(account.jellyfinUserId) !== canonical(user.id);
            return [(account.username ? account.username + ' ' : '') + '#' + account.id, account.jellyfinUserId || 'Link in Seerr first', account.protectedAccount ? 'Protected' : 'Review', link];
        })));
        paginate(directory, 'Seerr accounts', upstreamSkip, 100, data.items.length === 100, offset => { upstreamSkip = offset; return loadDirectory(user); });
    }
    async function loadJobs() {
        const epoch = ++epochs.jobs;
        const data = await request('seerr/jobs?skip=' + jobsSkip + '&limit=50' + (perUser ? '&userId=' + encodeURIComponent(initialUser.id) : '')); if (!current('jobs', epoch)) return;
        const jobsHelp = make('p', 'Account deletion waits until the Jellyfin account is gone. Retry checks saved work without clearing an unconfirmed result.'); jobsHelp.dataset.helpDetails = 'How follow-up work is checked';
        jobs.replaceChildren(make('h3', 'Follow-up jobs' + (data.attention ? ' · ' + data.attention + ' need review' : '')), make('p', 'Cancelling follow-up does not undo changes already made in Seerr.'), jobsHelp, table(['Job', 'Action', 'Status', 'Attempts', 'Error', 'Actions'], data.items.map(job => {
            const controls = make('div');
            if (!job.active && job.state !== 'completed') controls.append(dependent('Retry after review', async () => { await command('retry', { jobId: job.id }); }));
            if (job.state !== 'running' && job.state !== 'completed') controls.append(action('Cancel follow-up', async () => { await command('cancel', { jobId: job.id }); }));
            return [job.id, job.kind, job.state, job.attempts, job.error || '', controls];
        })), action('Refresh jobs', loadJobs));
        paginate(jobs, 'jobs', jobsSkip, 50, jobsSkip + 50 < data.total, offset => { jobsSkip = offset; return loadJobs(); });
    }
    const cleanup = () => { disposed = true; selected = undefined; root.replaceChildren(); };
    signal?.addEventListener('abort', cleanup, { once: true });
    await loadConnection();
    if (!disposed && !signal?.aborted) await Promise.all([...(perUser || jobsOnly ? [] : [loadPeople()]), loadJobs()]);
    if (initialUser && configured && !initialUser.administrator && !initialUser.disabled && !disposed && !signal?.aborted) { selected = Object.freeze({ ...initialUser }); await edit(); }
    else if (perUser && !disposed && !signal?.aborted) editor.replaceChildren(make('p', initialUser.administrator || initialUser.disabled ? 'Native administrators and disabled accounts are protected. Existing jobs remain available below.' : 'Configure Seerr in Settings, then reopen this section. Existing jobs remain available below.'));
    return cleanup;
}

// Separate connection/secret saves: never carry an existing key to a changed endpoint.
export async function mountSeerrSettings(root, { request, make, field, table, button, signal }) {
    let disposed = false, busy = false, epoch = 0;
    const message = make('p'); message.setAttribute('role', 'status'); message.setAttribute('aria-live', 'polite');
    message.className = 'hubActionFeedback';
    const controls = make('div'); root.replaceChildren(make('h3', 'Seerr connection'), controls, message);
    message.textContent = 'Loading Seerr settings…';
    let secret;
    const valid = () => !disposed && !signal?.aborted;
    const cleanup = () => { disposed = true; epoch++; if (secret) secret.input.value = ''; root.replaceChildren(); };
    signal?.addEventListener('abort', cleanup, { once: true });
    // Keep jobs for deleted native accounts accessible without restoring a global tab.
    const maintenance = make('details'), jobsRoot = make('section'); maintenance.append(make('summary', 'Seerr maintenance jobs'), jobsRoot); root.append(maintenance);
    let jobsMounted = false;
    maintenance.addEventListener('toggle', async () => {
        if (!maintenance.open || jobsMounted || !valid()) return; jobsMounted = true;
        try { await mountSeerrPanel(jobsRoot, { request, make, field, table, button, signal, jobsOnly: true }); }
        catch (error) { if (valid()) { jobsMounted = false; jobsRoot.textContent = 'Jobs unavailable. Close and reopen to retry. ' + error.message; } }
    });
    async function load() {
        const version = ++epoch;
        const data = await request('seerr/connection'); if (!valid() || version !== epoch) return;
        if (secret) secret.input.value = '';
        const url = field('Internal Seerr connection URL', data.baseUrl || ''), publicUrl = field('Public Seerr URL (optional)', data.publicUrl || '');
        const http = field('Allow HTTP for Seerr', data.allowHttp === true, {toggle:true}), local = field('Allow private network for Seerr', data.allowPrivateNetwork === true, {toggle:true});
        url.input.type = publicUrl.input.type = 'url';
        secret = field('Replace Seerr API key', '', { secret: true }); const key = secret;
        const action = (label, work) => button(label, async () => {
            if (busy || !valid() || version !== epoch) return;
            busy = true; const nodes = [...controls.querySelectorAll('input, button')].map(n => [n, n.disabled]); for (const [node] of nodes) node.disabled = true;
            message.textContent = 'Saving…';
            try { await work(); if (valid()) { message.textContent = 'Saved.'; await load(); } }
            catch (error) { if (valid()) message.textContent = 'Not confirmed: ' + error.message + ' Review current settings before retrying.'; }
            finally { key.input.value = ''; busy = false; for (const [node, disabled] of nodes) if (node.isConnected) node.disabled = disabled; }
        });
        const write = async (path, payload) => {
            const workspace = await request('workspace'); if (!valid() || version !== epoch) throw new DOMException('View closed', 'AbortError');
            return request(path, 'POST', { commandId: crypto.randomUUID(), revision: workspace.revision, ...payload }, true);
        };
        const importLinks = button('Import Jellyfin account links from Seerr', async () => {
            if (busy || !valid() || version !== epoch) return;
            busy = true; importLinks.disabled = true;
            message.textContent = 'Checking Seerr accounts…';
            try {
                const result = await write('seerr/commands/import-links', { payload: {} });
                if (!valid()) return;
                message.textContent = result.status === 'unknown' ? 'Import was not confirmed. Review saved links in People.' :
                    `${result.added} linked, ${result.unchanged} already linked, ${result.skipped} skipped.`;
            } catch (error) {
                if (valid() && error.name !== 'AbortError') message.textContent = error.message;
                else if (valid()) message.textContent = '';
            } finally { busy = false; if (valid()) importLinks.disabled = false; }
        });
        importLinks.disabled = !data.effectiveConfigured;
        const addresses = make('div'); addresses.className = 'hubSideBySide';
        addresses.append(url.root, publicUrl.root, http.root, local.root);
        controls.replaceChildren(make('p', data.effectiveConfigured ? 'Using ' + data.effectiveSource + '.' : 'Save the internal address first, then store its API key.'), addresses,
            action('Save Seerr addresses', () => write('commands/settings.seerr', { payload: { baseUrl: url.value() || null, publicUrl: publicUrl.value(), allowHttp: http.input.checked, allowPrivateNetwork: local.input.checked } })),
            data.keyConfigured ? make('p', 'API key saved. Clear it before changing the internal address.') : make('p', 'No API key saved here.'), key.root,
            action('Store Seerr API key', async () => {
                let value = key.input.value; key.input.value = '';
                try {
                if (!value.trim()) throw Error('Enter a replacement API key.');
                const current = await request('seerr/connection');
                if (!valid() || version !== epoch) return;
                 if (!current.baseUrl || current.baseUrl !== data.baseUrl || url.value() !== (data.baseUrl || '') || http.input.checked !== (data.allowHttp === true) || local.input.checked !== (data.allowPrivateNetwork === true)) throw Error('Save and review the endpoint before entering its API key.');
                 await write('settings/secrets/seerr.apiKey', { secret: value, expectedEndpoint: current.baseUrl });
                } finally { value = ''; }
            }),
            action('Clear stored Seerr API key', () => write('settings/secrets/seerr.apiKey', { secret: null })), importLinks);
        if (data.publicUrl) {
            const link = make('a', 'Open Seerr'); link.href = data.publicUrl; link.rel = 'noreferrer'; controls.append(link);
        }
    }
    async function open() {
        try { await load(); if (valid()) message.textContent = ''; }
        catch {
            if (!valid()) return;
            message.textContent = 'Could not load Seerr settings.';
            controls.replaceChildren(button('Retry loading Seerr settings', () => {
                controls.replaceChildren();
                message.textContent = 'Loading Seerr settings…';
                return open();
            }));
        }
    }
    await open();
    return cleanup;
}
