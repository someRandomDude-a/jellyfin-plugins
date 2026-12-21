(function () {
    'use strict';
    const page = document.getElementById('deletionQueueAdmin');
    if (!page || page.dataset.bound) return;
    page.dataset.bound = 'true';
    const el = id => page.querySelector('#' + id);
    let current;
    let hubCurrent;
    let seerrSaved, permissionsSaved;
    let busy = false;
    let active = true, epoch = 0;
    let nativeSession = ApiClient.accessToken?.() ?? null;
    const pendingCommands = new Map();
    let accountDraft = {};
    let journalRead;
    let seerrTest;
    let requestsVersion = 0, requestOffset = 0, deliveryLoad;
    const requestsPageSize = 25;
    const requestsVisible = () => !el('dqBacklog').closest('[data-workspace-panel]').hidden;
    const commandId = () => window.DeletionRequestsUI.commandId();
    let statusNeedsRefresh = false;
    const value = (o, name) => o?.[name] ?? o?.[name[0].toUpperCase() + name.slice(1)];
    const authorityNumber = v => ({ Denied: 0, OwnRequests: 1, AnyAccessibleItem: 2 })[v] ?? v;
    const normalizedId = id => id.replaceAll('-', '').toLowerCase();
    // Jellyfin renders Guid values without hyphens, but System.Text.Json's Guid dictionary keys require D format.
    const policyId = id => normalizedId(id).replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5');
    function setDeliveryEditable(editable) {
        for (const control of el('dqHubSettings').querySelectorAll('input, button[type=submit]')) {
            control.disabled = !editable;
        }
    }
    setDeliveryEditable(false);
    el('dqConnection').inert = true;
    el('dqPolicy').inert = true;
    const clearEvidence = () => {
        current = null; hubCurrent = null; seerrSaved = null; permissionsSaved = null;
        for (const review of page.querySelectorAll('[data-settings-review]')) review.remove();
        el('dqConnection').inert = true;
        el('dqPolicy').inert = true;
        el('dqHubSettings').inert = false;
        for (const id of ['dqUsers', 'dqCoverage', 'dqBacklog', 'dqJournal']) el(id).replaceChildren();
        el('dqJournalStatus').textContent = '';
        accountDraft = {}; el('dqResetUser').disabled = true; el('dqEnhanced').disabled = true;
        el('dqAccountSearch').value = '';
        el('dqKey').value = ''; el('dqUrl').value = '';
        el('dqSharedSeerrUrl').value = ''; el('dqSharedSeerr').hidden = true;
        el('dqSeerrSource').textContent = ''; el('dqTestConnection').disabled = true;
        el('dqEnhancedStatus').textContent = ''; el('dqConnectionResult').textContent = '';
        el('dqRequestsPaging').hidden = true;
        el('dqRequestsStatus').textContent = '';
        el('dqRemovalPause').disabled = true;
        el('dqRemovalPause').checked = false;
        el('dqRemovalPauseStatus').textContent = '';
        el('dqRemoveSeerr').hidden = true;
        el('dqDeliverySettings').open = false;
        setDeliveryEditable(false);
        page.querySelector('[data-active-requests]').hidden = true;
        page.querySelector('[data-workspace-summary]').replaceChildren();
    };
    const failure = (error, fallback) => window.DeletionRequestsUI?.failure(error, fallback) || fallback;
    const error = (e, reset = false) => {
        if (!active || e?.name === 'AbortError') return;
        if (reset) clearEvidence();
        el('dqError').textContent = failure(e, 'Could not confirm the update. Refresh to check the current settings.');
    };
    const make = (tag, text) => {
        const element = document.createElement(tag);
        if (text !== undefined) element.textContent = text;
        return element;
    };
    const statusBadge = (text, tone) => window.SuiteAdminUI?.badge?.(text, tone) || make('span', text);
    const stateBadge = (ok, good, other) => statusBadge(ok ? good : other, ok ? 'success' : 'warning');
    const dateText = timestamp => timestamp ? new Date(timestamp).toLocaleString() : 'Not recorded';
    function table(host, columns, rows) {
        const grid = make('table'), head = make('thead'), header = make('tr'), body = make('tbody');
        for (const label of columns) { const th = make('th', label); th.scope = 'col'; header.append(th); }
        head.append(header); grid.append(head, body);
        for (const row of rows) {
            const tr = make('tr');
            for (const cell of row) {
                const td = make('td');
                td.dataset.column = columns[tr.children.length];
                td.append(cell instanceof Node ? cell : document.createTextNode(String(cell ?? '—')));
                tr.append(td);
            }
            body.append(tr);
        }
        host.classList.add('suiteTableWrap');
        host.replaceChildren(grid);
    }
    const request = async (path, method = 'GET', body) => {
        const view = epoch;
        if (!active) throw new DOMException('View closed', 'AbortError');
        if ((ApiClient.accessToken?.() ?? null) !== nativeSession) { hide(); throw new DOMException('Session changed', 'AbortError'); }
        const key = method + ':' + path;
        let pending = pendingCommands.get(key);
        if (!pending) { pending = ApiClient.ajax({
        url: ApiClient.getUrl('DeletionQueue/' + path), type: method,
        dataType: method === 'GET' || path === 'admin/seerr/test' ? 'json' : undefined,
        contentType: 'application/json', data: body ? JSON.stringify(body) : undefined
        }); pendingCommands.set(key, pending); }
        let result;
        try { result = await pending; }
        catch (failure) {
            if (!active || view !== epoch || (ApiClient.accessToken?.() ?? null) !== nativeSession)
                throw new DOMException('Session changed', 'AbortError');
            if (typeof failure?.clone === 'function') {
                const payload = await failure.clone().json().catch(() => null);
                if (!active || view !== epoch || (ApiClient.accessToken?.() ?? null) !== nativeSession)
                    throw new DOMException('Session changed', 'AbortError');
                throw Object.assign(new Error('Deletion Requests command failed'), { status: failure.status, responseJSON: payload });
            }
            throw failure;
        }
        finally { if (pendingCommands.get(key) === pending) pendingCommands.delete(key); }
        if (!active || view !== epoch) throw new DOMException('View closed', 'AbortError');
        if ((ApiClient.accessToken?.() ?? null) !== nativeSession) { hide(); throw new DOMException('Session changed', 'AbortError'); }
        return result;
    };
    async function refreshJournal() {
        const disclosure = el('dqJournalDisclosure');
        if (!active || disclosure.closest('[hidden]') || !disclosure.open || journalRead) return;
        const pending = request('admin/request-journal');
        journalRead = pending;
        const status = el('dqJournalStatus');
        status.textContent = 'Loading journal…';
        try {
            const entries = await pending;
            if (journalRead !== pending || disclosure.closest('[hidden]') || !disclosure.open) return;
            table(el('dqJournal'), ['Sequence', 'Time', 'Event', 'Actor'], entries.map(entry => [
                value(entry, 'sequence'), dateText(value(entry, 'at')), value(entry, 'kind'), value(entry, 'actor')
            ]));
            status.textContent = '';
        } catch (err) {
            if (journalRead === pending && err?.name !== 'AbortError') status.textContent = 'Could not load the journal. Try refreshing it.';
        } finally {
            if (journalRead === pending) journalRead = undefined;
        }
    }
    async function refresh(savedForm) {
        if (busy || !active) return;
        const view = epoch;
        busy = true;
        page.setAttribute('aria-busy', 'true');
        try {
            current = await request('admin/status?includeDiagnostics=false&includeRequests=false');
            statusNeedsRefresh = false;
            el('dqError').textContent = '';
            if (!value(current, 'storageAvailable')) { clearEvidence(); el('dqError').textContent = 'Request storage could not be verified. Check Diagnostics before making changes.'; return; }
            const policy = value(current, 'policy');
            page.dispatchEvent(new CustomEvent('dq-status',{detail:{
                activeCount: value(current, 'activeCount'),
                notificationsReady: value(current,'notificationsReady'),
                removalAvailable: value(current,'executionAvailable') === true,
                paused: value(policy,'suspended'),
                providerConfigured: value(current,'arrRemovalConfigured')
            }}));
            const pause = el('dqRemovalPause');
            pause.checked = value(policy, 'suspended') === false;
            pause.disabled = typeof value(policy, 'suspended') !== 'boolean';
            const seerr = value(current, 'seerr');
            const sharedUrl = value(seerr, 'sharedBaseUrl');
            el('dqSharedSeerrUrl').value = sharedUrl || '';
            el('dqSharedSeerr').hidden = !sharedUrl;
            el('dqSeerrSource').textContent = sharedUrl
                ? 'Requester details use Account Hub’s connection.'
                : value(seerr, 'keyConfigured') ? 'Using the connection saved here.'
                    : value(seerr, 'baseUrl') ? 'Enter the API key to restore the connection saved here.'
                    : 'Configure Seerr in Account Hub to share requester details, or save a separate connection here.';
            if (!seerrSaved || !el('dqConnection').inert && (savedForm === 'dqConnection' ||
                el('dqUrl').value === seerrSaved.baseUrl && !el('dqKey').value)) {
                seerrSaved = connectionSettings(seerr);
                el('dqUrl').value = seerrSaved.baseUrl;
                el('dqKey').value = '';
                el('dqKey').placeholder = seerrSaved.keyConfigured ? 'Leave blank to keep saved key' : '';
                el('dqConnection').inert = false;
            }
            el('dqTestConnection').disabled = !!seerrTest || !(sharedUrl || value(seerr, 'keyConfigured'));
            el('dqRemoveSeerr').hidden = !value(seerr, 'baseUrl') && !value(seerr, 'keyConfigured');
            if (!permissionsSaved || !el('dqPolicy').inert && (savedForm === 'dqPolicy' ||
                JSON.stringify(permissionDraft()) === JSON.stringify(permissionsSaved.fields))) {
                permissionsSaved = permissionSettings(current);
                applyPermissions(permissionsSaved.fields);
                el('dqPolicy').inert = false;
            }
            const selected = el('dqUsers').value;
            el('dqUsers').replaceChildren();
            for (const account of value(current, 'accounts')) {
                const option = document.createElement('option'); option.value = policyId(value(account, 'id'));
                option.textContent = value(account, 'username'); el('dqUsers').append(option);
            }
            if ([...el('dqUsers').options].some(o => o.value === selected)) el('dqUsers').value = selected;
            filterAccounts();
            const available = value(value(current, 'enhanced'), 'connectionAvailable');
            el('dqEnhanced').disabled = false;
            el('dqEnhanced').hidden = !available;
            el('dqEnhancedStatus').textContent = '';
            const paused = value(policy, 'suspended');
            const removalAvailable = value(current, 'executionAvailable');
            const providerOptedIn = value(current, 'arrRemovalConfigured');
            const integration = value(current, 'integration');
            table(el('dqCoverage'), ['Check','Status'], [
                ['Automatic removal', stateBadge(removalAvailable && providerOptedIn && !paused, 'Available',
                    !removalAvailable ? 'Unavailable in this build' : paused ? 'Paused' : 'No provider opted in')],
                ['Notifications for new requests', stateBadge(value(current, 'notificationsReady'), 'Ready', 'Unavailable')],
                ['Playback collector', stateBadge(value(current, 'collectorHealthy'), 'Healthy', 'Needs attention')],
                ['Playback coverage', stateBadge(value(current, 'coverageHealthy'), 'Verified', value(current, 'coverageProblem') || 'Not verified')],
                ['Coverage since', dateText(value(current, 'coverageSince'))],
                ['Last collector heartbeat', dateText(value(current, 'lastHeartbeat'))],
                ['Server clock', stateBadge(value(current, 'clockHealthy'), 'Verified', 'Not verified')],
                ['Request notification and audit delivery', `${value(integration, 'pending') ?? 0} pending · ${value(integration, 'deadLetters') ?? 0} failed · ${value(integration, 'localFallbacks') ?? 0} local fallbacks`]
            ]);
        } catch (e) { error(e, true); } finally { if (view === epoch) { busy = false; page.setAttribute('aria-busy', 'false'); } }
    }
    async function loadRequests(offset = 0) {
        if (!active || !requestsVisible()) return;
        const version = ++requestsVersion, filter = el('dqRequestFilter').value;
        const status = el('dqRequestsStatus'), backlog = el('dqBacklog');
        const paging = el('dqRequestsPaging'), previous = el('dqPreviousRequests'), next = el('dqNextRequests');
        const focused = document.activeElement;
        previous.disabled = next.disabled = true;
        backlog.replaceChildren();
        status.classList.remove('dq-empty');
        status.textContent = 'Loading requests…';
        try {
            const source=el('dqRequestSource')?.value || 'all';
            const result = await request(`admin/requests?view=${filter}&skip=${offset}&take=${requestsPageSize}`+(source==='all'?'':'&source='+source));
            if (version !== requestsVersion || !requestsVisible()) return;
            const proposals = value(result, 'proposals');
            if (!proposals.length && offset > 0) return loadRequests();
            requestOffset = offset;
            const rows = [];
            const byId = entries => new Map(Object.entries(entries || {}).map(([id, entry]) => [normalizedId(id), entry]));
            const progress = byId(value(result, 'proposalProgress'));
            const snapshots = byId(value(result, 'administratorApprovalSnapshots'));
            const stamp = epoch;
            for (const proposal of proposals) {
                const open = make('button', 'Review request');
                open.type = 'button'; open.className = 'emby-button raised'; open.setAttribute('aria-haspopup', 'dialog');
                const mediaTitle = value(value(proposal,'target'),'title');
                open.setAttribute('aria-label','Review request for '+mediaTitle);
                const id = normalizedId(value(proposal, 'id'));
                const projection = progress.get(id);
                const review = value(projection, 'reason') === 'HistoricalTargetReviewRequired';
                const rawStatus=value(proposal,'status'),status=typeof rawStatus==='number'?['Blocked','Waiting','Ready','Claimed','Uncertain','FilesDeleted','Completed','Cancelled','Expired'][rawStatus]||'Unknown':rawStatus;
                const label = value(projection, 'statusLabel') || status;
                const tone = status==='Completed'?'success':review||['Blocked','Waiting','Uncertain','Claimed'].includes(status)?'warning':'neutral';
                const next=value(projection,'nextDelay') || value(proposal,'approvalDeadline') || value(projection,'scheduledFor');
                rows.push([mediaTitle, value(projection,'handlerName') || (value(proposal,'requiresAutomaticRuleValidation')?'Automatic':'Manual'),
                    statusBadge(label, tone), dateText(value(proposal, 'createdAt')), next&&!value(proposal,'terminal')?dateText(next):'—', open]);
                open.onclick = () => {
                    if (active && epoch === stamp && version === requestsVersion && requestsVisible() && open.isConnected &&
                        (ApiClient.accessToken?.() ?? null) === nativeSession)
                        openReview(proposal, projection, value(current, 'policy'), snapshots.get(id), { mediaTitle, status, label, tone, review });
                };
            }
            if (rows.length) table(backlog, ['Media', 'Workflow', 'Status', 'Requested', 'Next date', 'Action'], rows);
            previous.disabled = offset === 0;
            next.disabled = !value(result, 'more');
            paging.hidden = previous.disabled && next.disabled;
            status.classList.toggle('dq-empty', !rows.length);
            const scope = [filter, source].filter(part => part !== 'all').join(' ');
            status.textContent = rows.length ? `Showing requests ${offset + 1}–${offset + rows.length}.`
                : scope ? `No ${scope} requests.` : 'No requests yet.';
            if ((focused === previous || focused === next) && document.activeElement === document.body)
                (focused.disabled ? (focused === next ? previous : next) : focused).focus();
        } catch (err) {
            if (!active || !requestsVisible() || version !== requestsVersion || err?.name === 'AbortError') return;
            paging.hidden = true;
            status.textContent = 'Could not load requests. Select Refresh requests to try again.';
        }
    }
    async function refreshHub(view) {
        const [settings] = await Promise.allSettled([request('admin/account-hub/v1/settings')]);
        if (!active || view !== epoch) return;
        hubCurrent = settings.value?.ok ? settings.value.data : null;
        el('dqHubStatus').textContent = !hubCurrent ? 'Could not load delivery settings. Close and reopen this section to retry.' : '';
        if (hubCurrent) applyDelivery(hubCurrent);
        setDeliveryEditable(!!hubCurrent);
    }
    const connectionSettings = seerr => ({ revision: value(seerr, 'revision'), baseUrl: value(seerr, 'baseUrl') || '', keyConfigured: !!value(seerr, 'keyConfigured') });
    const permissionFields = (authority, overrides) => ({
        defaultAuthority: authorityNumber(authority),
        accounts: Object.entries(overrides).map(([id, authority]) => ({ id: policyId(id), authority: authorityNumber(authority) }))
            .sort((a, b) => a.id.localeCompare(b.id))
    });
    const permissionDraft = () => permissionFields(Number(el('dqAuthority').value), accountDraft);
    function permissionSettings(snapshot) {
        const policy = value(snapshot, 'policy');
        return { revision: value(policy, 'revision'), fields: permissionFields(value(policy, 'defaultAuthority'), value(policy, 'accounts')),
            names: new Map(value(snapshot, 'accounts').map(account => [policyId(value(account, 'id')), value(account, 'username')])) };
    }
    function applyPermissions(fields) {
        el('dqAuthority').value = fields.defaultAuthority;
        accountDraft = Object.fromEntries(fields.accounts.map(({ id, authority }) => [id, authority]));
        selectPermissionAccount();
    }
    const deliveryDraft = () => ({ hubIntegrationEnabled: el('dqHubEnabled').checked,
        publishAudit: el('dqPublishAudit').checked, deviceBell: el('dqDeviceBell').checked,
        hubFallbackAfterMinutes: Number(el('dqHubFallback').value) });
    function applyDelivery(settings) {
        el('dqHubEnabled').checked = settings.hubIntegrationEnabled;
        el('dqPublishAudit').checked = settings.publishAudit;
        el('dqDeviceBell').checked = settings.deviceBell;
        el('dqHubFallback').value = settings.hubFallbackAfterMinutes;
    }
    const refreshAfterFailure = err => value(err?.responseJSON, 'code') === 'RevisionChanged' ||
        value(err?.responseJSON?.error, 'code') === 'revision_changed' || !err?.status || err.status === 408 || err.status >= 500;
    async function reviewSettings(form, status, load, compare, apply, focus) {
        const view = epoch;
        const review = make('section'), heading = make('h4', 'Loading saved settings…');
        review.dataset.settingsReview = 'true'; heading.tabIndex = -1;
        review.append(heading); form.after(review); form.inert = true; heading.focus();
        const action = (label, run) => {
            const control = make('button', label);
            control.type = 'button'; control.className = 'emby-button raised'; control.onclick = run;
            review.append(control); return control;
        };
        status.textContent = '';
        let saved;
        try { saved = await load(); }
        catch (err) {
            if (!active || view !== epoch || err?.name === 'AbortError') return;
            heading.textContent = 'Could not load saved settings';
            action('Retry loading settings', () => {
                review.remove(); void reviewSettings(form, status, load, compare, apply, focus);
            }).focus();
            return;
        }
        if (!active || view !== epoch) return;
        heading.textContent = 'Review saved settings';
        const rows = make('div'); table(rows, ['Setting', 'Saved', 'Your draft'], compare(saved)); review.append(rows);
        const choose = keep => {
            if (!active || view !== epoch || !review.isConnected) return;
            apply(saved, keep);
            review.remove(); form.inert = false;
            status.textContent = keep ? 'Draft kept. Review it before saving again.' : 'Saved settings loaded.';
            focus.focus();
        };
        action('Use saved settings', () => choose(false));
        action('Keep my changes', () => choose(true));
        heading.focus();
    }
    el('dqDeliverySettings').addEventListener('toggle', () => {
        if (!active || !el('dqDeliverySettings').open || hubCurrent || deliveryLoad) return;
        el('dqHubStatus').textContent = 'Loading delivery settings…';
        const pending = refreshHub(epoch);
        deliveryLoad = pending;
        void pending.finally(() => { if (deliveryLoad === pending) deliveryLoad = undefined; });
    });
    function openReview(proposal, projection, policy, snapshot, { mediaTitle, status, label, tone, review }) {
        const details = make('div'), actions = make('div'), actionStatus = make('p');
        actions.className = 'dq-actions dq-review-decisions';
        actionStatus.className = 'dq-review-action-status';
        actionStatus.setAttribute('role', 'status');
        details.append(statusBadge(label, tone));
        const dates = make('dl');
        dates.className = 'dq-request-facts';
        details.append(dates);
        const checkedAt = value(proposal, 'lastCheckedAt');
        for (const [name, time] of [['Requested', value(proposal, 'createdAt')], ['Last safety attempt', checkedAt],
            ['Workflow delay ends', value(projection,'nextDelay')], ['Earliest removal', value(projection, 'scheduledFor')], ['Approval deadline', value(proposal, 'approvalDeadline')],
            ['Closed', value(proposal, 'closedAt')]]) {
            if (!time && !['Requested', 'Last safety attempt'].includes(name)) continue;
            const row = make('div');
            row.append(make('dt', name), make('dd', dateText(time)));
            dates.append(row);
        }
        const evidence = value(proposal, 'lastCheckEvidence');
        const verificationHelp = {
            SeerrNotConfigured: 'Seerr requester metadata is not configured.',
            SeerrServerAssociationUnverified: 'The saved Seerr connection could not be verified for this Jellyfin server.',
            TargetUnavailable: 'The media is missing, inaccessible, or could not be verified.',
            TargetEditionUnverified: 'The requested edition is not mapped to the same accessible Jellyfin item.',
            SeerrTargetNotManaged: 'The historical Seerr association could not be verified.',
            OwnershipScanIncomplete: 'Seerr request ownership could not be fully verified.',
            ActivityTargetUnverified: 'The Jellyfin item has no verified TMDB identity.',
            ArrEffectContractUnreviewed: 'This provider version is not approved for removal. Check the version in Connections.',
            ProposalNotPermitted: 'The current requester is not permitted to request this removal.'
        };
        const help = verificationHelp[value(proposal, 'lastVerificationFailureCode')] || value(projection, 'statusHelp') ||
            (value(proposal, 'reason') === 'TargetVerificationRequired' ? 'Media identity changed. Compare the saved and current identifiers below.' : '');
        if (help) {
            const blocker = make('p', help);
            blocker.className = 'dq-blocker';
            details.append(blocker);
        }
        if (projection) window.DeletionQueueTimeline?.render(projection, details);
        const differences = value(evidence, 'targetDifferences');
        if (Array.isArray(differences) && differences.length) {
            const list = make('ul');
            list.setAttribute('aria-label', 'Media identity mismatches');
            for (const difference of differences)
                list.append(make('li', `${value(difference, 'field')}: saved ${value(difference, 'expected')} → current ${value(difference, 'current')}`));
            details.append(list);
        }
        const checks = make('details');
        checks.append(make('summary', 'Latest safety evidence'));
        details.append(checks);
        if (checkedAt && evidence) {
            const rows = make('div');
            checks.append(rows);
            table(rows, ['Check', 'Result'], [
                ['ownerAuthorized', 'Access and ownership', true], ['targetVerified', 'Exact media target', true],
                ['completeActivityScan', 'Live playback scan', true], ['nativeHistoryVerified', 'Jellyfin playback history', true],
                ['localCheckpointVerified', 'Storage checkpoint', true],
                ['automaticRuleVerified', 'Automatic rule', value(proposal, 'requiresAutomaticRuleValidation')],
                ['administratorAuthorized', 'Administrator approval', value(projection, 'canApprove') ?? (!value(proposal, 'workflow') && value(policy, 'requireAdministratorApproval'))]
            ].filter(([, , required]) => required || !value(proposal, 'workflow'))
                .map(([key, name, required]) => [name, required ? stateBadge(value(evidence, key), 'Verified', 'Not verified') : statusBadge('Not required', 'neutral')]));
        } else checks.append(make('p', 'No completed safety evidence.'));

        const technical = make('details'), pre = make('pre');
        pre.className = 'dq-evidence';
        pre.dataset.suiteJsonSkip = 'true';
        pre.tabIndex = 0;
        pre.setAttribute('aria-label', 'Request data');
        technical.append(make('summary', 'Technical details'), pre);
        technical.addEventListener('toggle', () => {
            if (!technical.open || pre.hasChildNodes()) return;
            const data = JSON.stringify(proposal, null, 2);
            if (window.SuiteAdminUI?.renderCode) window.SuiteAdminUI.renderCode(pre, data, 'json');
            else pre.textContent = data;
        });
        details.append(technical);

        function addDecision(text, path, payload, tone) {
            const control = make('button', text);
            control.type = 'button';
            control.className = 'emby-button raised';
            if (tone) control.dataset.tone = tone;
            control.onclick = async () => {
                for (const button of actions.querySelectorAll('button')) button.disabled = true;
                actionStatus.textContent = 'Checking current request…';
                try {
                    await request(`admin/proposals/${value(proposal, 'id')}/${path}`, 'POST', {
                         commandId: commandId(), revision: value(proposal, 'revision'), ...payload
                    });
                    details.closest('dialog')?.close();
                    await Promise.all([refresh(), loadRequests(requestOffset)]);
                } catch (err) {
                    if (details.isConnected && err?.name !== 'AbortError') {
                        if (path === 'reconcile') actionStatus.textContent = 'The check could not confirm removal. No removal command was sent.';
                        else if ([400, 401, 403, 404, 409, 422, 429].includes(err?.status))
                            actionStatus.textContent = 'The decision was rejected. Refresh requests to review the current state.';
                        else actionStatus.textContent = 'The result could not be confirmed. Close this review and refresh requests before trying again.';
                    }
                }
            };
            actions.append(control);
        }
        if (snapshot && !review && !value(proposal, 'terminal') && !value(proposal, 'claim')) {
            const target=value(proposal,'target');
            if (value(projection,'canRemoveNow')) {
                details.append(make('p',`Remove now permanently deletes the verified files for ${mediaTitle} (${value(target,'kind')}) through the configured provider. All safety checks run again.`));
                addDecision('Remove now', 'remove-now', {snapshot,confirmRemoval:true}, 'danger');
            } else if (status === 'Ready') {
                details.append(make('p','Immediate removal unavailable. Check provider settings and automatic removal.'));
            } else if (status !== 'Uncertain') {
                details.append(make('p','Advance runs the required checks now. Eligible requests can proceed to scheduled removal.'));
                addDecision('Check and advance', 'advance', {snapshot,confirmAdvance:true});
            }
            if (value(projection, 'canApprove') ?? (!value(proposal, 'workflow') && value(policy, 'requireAdministratorApproval')))
                addDecision('Approve removal', 'approval', { snapshot, approved: true }, 'success');
            addDecision('Deny request', 'deny', { snapshot, approved: false }, 'danger');
        }
        if (status === 'Uncertain') {
            const provider = value(value(proposal, 'target'), 'arrTarget') ? 'provider' : 'Seerr';
            addDecision(`Recheck ${provider} outcome (never resend deletion)`, 'reconcile');
        }
        window.DeletionRequestsUI?.review(mediaTitle, details, actions, actionStatus);
    }
    el('dqRefresh').addEventListener('click', refresh);
    el('dqRefreshRequests').addEventListener('click', () => loadRequests());
    el('dqRequestFilter').addEventListener('change', () => { requestOffset = 0; void loadRequests(); });
    el('dqRequestSource')?.addEventListener('change', () => { requestOffset = 0; void loadRequests(); });
    el('dqPreviousRequests').addEventListener('click', () => loadRequests(Math.max(0, requestOffset - requestsPageSize)));
    el('dqNextRequests').addEventListener('click', () => loadRequests(requestOffset + requestsPageSize));
    el('dqRemovalPause').addEventListener('change', async () => {
        const button = el('dqRemovalPause'), policy = value(current, 'policy'), view = epoch;
        button.checked = value(policy, 'suspended') === false;
        if (!policy || busy || button.disabled) return;
        const paused = !value(policy, 'suspended'), message = el('dqRemovalPauseStatus');
        if (!paused && !await window.DeletionRequestsUI?.confirm('Resume automatic removal? The scheduled task can attempt eligible requests after fresh safety checks.',
            { confirmLabel: 'Resume removal', destructive: true })) return;
        if (!active || view !== epoch || button.disabled || policy !== value(current, 'policy')) return;
        button.disabled = true;
        message.textContent = paused ? 'Pausing…' : 'Resuming…';
        try {
            await request('admin/removal-pause', 'PATCH', { commandId: commandId(), revision: value(policy, 'revision'), paused });
            await refresh();
            if (active && view === epoch) message.textContent = paused ? 'Automatic removal paused. An attempt already sent may finish.' : 'Automatic removal resumed.';
        } catch (err) {
            if (active && view === epoch && err?.name !== 'AbortError')
                message.textContent = 'Could not confirm the change. Refresh status before trying again.';
        }
    });
    el('dqJournalDisclosure').addEventListener('toggle', refreshJournal);
    el('dqRefreshJournal').addEventListener('click', refreshJournal);
    el('dqHubSettings').addEventListener('submit', async e => {
        e.preventDefault(); const form = e.currentTarget, submit = form.querySelector('button[type=submit]');
        if (!hubCurrent || submit.disabled || form.inert) return;
        const view = epoch, before = hubCurrent, status = el('dqHubStatus');
        submit.disabled = true;
        try {
            await request('admin/account-hub/v1/settings', 'PUT', { revision: hubCurrent.revision, commandId: commandId(),
                 ...deliveryDraft() });
            await refreshHub(view);
            if (active && view === epoch && hubCurrent) status.textContent = 'Delivery settings saved.';
        } catch (err) {
            if (!active || view !== epoch || err?.name === 'AbortError') return;
            if (!refreshAfterFailure(err)) { status.textContent = failure(err); return; }
            const draft = deliveryDraft();
            const fields = [
                ['hubIntegrationEnabled', 'Send request notices'], ['publishAudit', 'Publish audit summaries'],
                ['deviceBell', 'Show local bell'], ['hubFallbackAfterMinutes', 'Fallback wait (minutes)']
            ];
            const show = value => typeof value === 'boolean' ? (value ? 'On' : 'Off') : value;
            await reviewSettings(form, status, async () => {
                const result = await request('admin/account-hub/v1/settings');
                if (!result?.ok) throw Error('Delivery settings unavailable');
                return result.data;
            }, latest => fields.map(([key, label]) => [label, show(latest[key]), show(draft[key])]),
            (latest, keep) => {
                hubCurrent = latest;
                applyDelivery(Object.fromEntries(fields.map(([key]) => [key, keep && draft[key] !== before[key] ? draft[key] : latest[key]])));
            }, el('dqHubEnabled'));
        } finally {
            if (active && view === epoch) {
                submit.disabled = !hubCurrent;
            }
        }
    });
    function selectPermissionAccount() {
        const id = el('dqUsers').value;
        el('dqResetUser').disabled = el('dqUserAuthority').disabled = !id;
        el('dqUserAuthority').value = accountDraft[id] ?? '';
    }
    function filterAccounts() {
        const select = el('dqUsers'), query = el('dqAccountSearch').value.trim().toLowerCase();
        for (const option of select.options) option.hidden = !option.textContent.toLowerCase().includes(query);
        if (!select.selectedOptions.length || select.selectedOptions[0].hidden)
            select.value = [...select.options].find(option => !option.hidden)?.value ?? '';
        selectPermissionAccount();
    }
    el('dqAccountSearch').addEventListener('input', filterAccounts);
    el('dqUsers').addEventListener('change', selectPermissionAccount);
    el('dqUserAuthority').addEventListener('change', () => {
        const id = el('dqUsers').value; if (!id) return;
        if (el('dqUserAuthority').value === '') delete accountDraft[id]; else accountDraft[id] = Number(el('dqUserAuthority').value);
    });
    el('dqEnhanced').addEventListener('click', async () => {
        if (!current || busy) return;
        if (!value(value(current, 'enhanced'), 'connectionAvailable')) { el('dqEnhancedStatus').textContent = 'A connection cannot be copied: enable a compatible Jellyfin Enhanced plugin and configure exactly one enabled Seerr URL with a valid API key. Multiple URLs require manual selection here.'; return; }
        if (!await window.DeletionRequestsUI?.confirm('Replace the saved Seerr connection with the Enhanced connection?')) return;
        el('dqEnhancedStatus').textContent = 'Verifying the Enhanced connection…';
        try { await request('admin/seerr/enhanced', 'POST', { commandId: commandId(), revision: value(value(current, 'seerr'), 'revision') }); await refresh(); if (active) el('dqEnhancedStatus').textContent = 'Connection verified and saved.'; }
        catch (err) { if (active && err?.name !== 'AbortError') el('dqEnhancedStatus').textContent = failure(err, 'Could not confirm the copy. Check the saved connection before retrying.'); }
    });
    el('dqTestConnection').addEventListener('click', async () => {
        const button = el('dqTestConnection'); if (!current || button.disabled) return;
        button.disabled = true; el('dqConnectionResult').textContent = 'Testing connection…';
        const pending = request('admin/seerr/test', 'POST', {});
        seerrTest = pending;
        try { const result = await pending;
            el('dqConnectionResult').textContent = value(result, 'message');
        } catch (err) { if (active && err?.name !== 'AbortError') el('dqConnectionResult').textContent = failure(err, 'The connection test did not finish. Check the saved connection before retrying.'); }
        finally {
            if (seerrTest === pending) {
                seerrTest = undefined;
                const seerr = value(current, 'seerr');
                button.disabled = !(value(seerr, 'sharedBaseUrl') || value(seerr, 'keyConfigured'));
            }
        }
    });
    el('dqResetUser').addEventListener('click', async () => {
        if (!current || busy || !el('dqUsers').value || !await window.DeletionRequestsUI?.confirm('Reset this user’s permission and personal preferences? Retained data and existing deadlines will not be reset. Other unsaved edits are not saved.')) return;
        const id = el('dqUsers').value;
        const account = value(current, 'accounts').find(a => normalizedId(value(a, 'id')) === normalizedId(id));
        if (!account) return;
        try { await request('admin/users/' + id + '/reset', 'POST', { commandId: commandId(),
            revision: value(value(current, 'policy'), 'revision'), preferencesRevision: value(account, 'preferencesRevision') }); await refresh(); }
        catch (err) { error(err); }
    });
    el('dqResetAllPermissions').addEventListener('click', async () => {
        const control = el('dqResetAllPermissions');
        if (!current || busy || control.disabled || !await window.DeletionRequestsUI?.confirm('Reset all users to the saved global removal permission? Personal preferences, consent and history are kept. Unsaved edits are not saved.')) return;
        control.disabled = true;
        try {
            await request('admin/users/reset-permissions', 'POST', { commandId: commandId(), revision: value(value(current, 'policy'), 'revision') });
            await refresh();
        } catch (err) { error(err); }
        finally { control.disabled = false; }
    });
    const hide = () => { active = false; epoch++; requestsVersion++; busy = false; journalRead = undefined; seerrTest = undefined; deliveryLoad = undefined; pendingCommands.clear(); clearEvidence(); page.setAttribute('aria-busy', 'false'); };
    const show = () => { if (!active) { nativeSession = ApiClient.accessToken?.() ?? null; active = true; } refresh(); if (requestsVisible()) loadRequests(requestOffset); };
    page.addEventListener('pageshow', show); page.addEventListener('viewshow', show);
    page.addEventListener('suite-session-changed', () => { hide(); el('dqError').textContent = 'Account changed. Reload Deletion Requests.'; });
    page.addEventListener('pagehide', hide); page.addEventListener('viewhide', hide); page.addEventListener('viewdestroy', hide);
    window.addEventListener('pagehide', hide);
    window.addEventListener('hashchange', hide);
    page.addEventListener('dq-arr-saved', () => { statusNeedsRefresh = true; });
    page.addEventListener('dq-section',event=>{
        if (event.detail?.section === 'requests') void loadRequests();
        else requestsVersion++;
        if (statusNeedsRefresh) void refresh();
        if (event.detail?.section !== 'connections') el('dqKey').value = '';
        if (event.detail?.section === 'diagnostics') void refreshJournal();
        else { el('dqJournalDisclosure').open = false; el('dqJournal').replaceChildren(); }
    });
    el('dqRemoveSeerr').addEventListener('click', async () => {
        const button = el('dqRemoveSeerr'), view = epoch, revision = seerrSaved?.revision;
        if (busy || button.disabled || button.hidden || revision === undefined) return;
        if (!await window.DeletionRequestsUI?.confirm('Remove the separate Seerr connection and its saved key? Requester details will use Account Hub if available. Checking historical Seerr attempts may require restoring the original connection.',
            { confirmLabel: 'Remove connection', destructive: true })) return;
        if (!active || view !== epoch || button.disabled) return;
        button.disabled = true;
        const status = el('dqConnectionResult');
        status.textContent = 'Removing connection…';
        try {
            el('dqKey').value = '';
            await request('admin/seerr', 'DELETE', { commandId: commandId(), revision });
            await refresh('dqConnection');
            if (active && view === epoch) status.textContent = 'Separate connection removed.';
        } catch (err) {
            if (active && view === epoch && err?.name !== 'AbortError')
                 status.textContent = failure(err, 'Could not confirm removal. Refresh status before trying again.');
        } finally { button.disabled = false; }
    });
    el('dqConnection').addEventListener('submit', async e => {
        e.preventDefault(); const form = e.currentTarget;
        if (!seerrSaved || busy || form.inert) return;
        const save = form.querySelector('button[type=submit]');
        if (save.disabled) return;
        save.disabled = true;
        const view = epoch, status = el('dqConnectionResult');
        status.textContent = 'Testing before saving…';
        try {
            const payload = { commandId: commandId(), revision: seerrSaved.revision, baseUrl: el('dqUrl').value || null, apiKey: el('dqKey').value || null };
            const pending = request('admin/seerr', 'PATCH', payload); el('dqKey').value = ''; payload.apiKey = null;
            await pending;
            await refresh('dqConnection');
            if (active && view === epoch) status.textContent = 'Connection saved.';
        } catch (err) {
            if (!active || view !== epoch || err?.name === 'AbortError') return;
            if (!refreshAfterFailure(err)) {
                status.textContent = failure(err);
                (value(err?.responseJSON, 'code') === 'SeerrNewEndpointNeedsKey' ? el('dqKey') : el('dqUrl')).focus();
                return;
            }
            const draft = el('dqUrl').value;
            const keepsUrl = draft !== seerrSaved.baseUrl;
            el('dqKey').value = '';
            await reviewSettings(form, status, async () => connectionSettings(value(await readAvailableSettings(), 'seerr')),
                latest => [['Seerr URL', latest.baseUrl || 'Not set', draft || 'Not set'],
                    ['API key', latest.keyConfigured ? 'Configured' : 'Not set', 'Re-enter to change']],
                (latest, keep) => {
                    seerrSaved = latest;
                    el('dqUrl').value = keep && keepsUrl ? draft : latest.baseUrl;
                    el('dqKey').placeholder = latest.keyConfigured ? 'Leave blank to keep saved key' : '';
                }, el('dqUrl'));
        } finally { if (active && view === epoch) save.disabled = false; }
    });
    async function readAvailableSettings() {
        const saved = await request('admin/status?includeDiagnostics=false&includeRequests=false');
        if (!value(saved, 'storageAvailable')) throw Error('Request storage unavailable');
        return saved;
    }
    const permissionStatus = make('p');
    permissionStatus.setAttribute('role', 'status');
    el('dqPolicy').append(permissionStatus);
    el('dqPolicy').addEventListener('submit', async e => {
        e.preventDefault();
        const form = e.currentTarget, save = form.querySelector('button[type=submit]');
        if (!permissionsSaved || busy || form.inert || save.disabled) return;
        save.disabled = true;
        const old = permissionsSaved, view = epoch;
        try {
            await request('admin/manual-permissions', 'PATCH', {
                 commandId: commandId(), revision: old.revision,
                 defaultAuthority: Number(el('dqAuthority').value), accounts: { ...accountDraft }
            });
            await refresh('dqPolicy');
            if (active && view === epoch) permissionStatus.textContent = 'Request permissions saved.';
        } catch (err) {
            if (!active || view !== epoch || err?.name === 'AbortError') return;
            if (!refreshAfterFailure(err)) { permissionStatus.textContent = failure(err); el('dqAuthority').focus(); return; }
            const draft = permissionDraft();
            const authority = number => ({
                0: 'Cannot request', 1: 'Own requests', 2: 'Any accessible item'
            })[number] ?? 'Inherit';
            await reviewSettings(form, permissionStatus, async () => permissionSettings(await readAvailableSettings()), latest => {
                const saved = new Map(latest.fields.accounts.map(row => [row.id, row.authority]));
                const edited = new Map(draft.accounts.map(row => [row.id, row.authority]));
                const changes = [...new Set([...saved.keys(), ...edited.keys()])].filter(id => saved.get(id) !== edited.get(id));
                return [['Default permission', authority(latest.fields.defaultAuthority), authority(draft.defaultAuthority)],
                    ...changes.map(id => [latest.names.get(id) ?? old.names.get(id) ?? id, authority(saved.get(id)), authority(edited.get(id))])];
            }, (latest, keep) => {
                permissionsSaved = latest;
                const merged = window.DeletionRequestsUI.mergeDraft(old.fields, draft, latest.fields, { accounts: 'User overrides' });
                applyPermissions(keep ? merged.result : latest.fields);
            }, el('dqAuthority'));
        } finally { if (active && view === epoch) save.disabled = false; }
    });
    refresh();
    if (requestsVisible()) loadRequests(requestOffset);
}());
