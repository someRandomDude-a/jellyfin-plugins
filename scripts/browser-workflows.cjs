// Only for an owned disposable server. Visual/skin acceptance is manual.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const { openBrowserRelay } = require('./browser-relay.cjs');

(async () => {
    assert.equal(process.env.DISPOSABLE_BROWSER_TEST, 'true');
    const upstream = new URL(process.env.BROWSER_TEST_BASE_URL);
    assert(['127.0.0.1', 'localhost'].includes(upstream.hostname));
    assert(!upstream.username && !upstream.password && !upstream.search && !upstream.hash);
    const relay = await openBrowserRelay(upstream);
    const browser = await chromium.launch({ headless: true });
    const { testResults } = await import('./test-results.mjs');
    const results = testResults({ includeFailureDetails: false }), checks = [];
    try {
        const context = await browser.newContext();
        const login = await context.newPage();
        await login.goto(relay.baseUrl + '/web/index.html#/home');
        await login.locator('#txtManualName').fill('suite-admin');
        await login.locator('#txtManualPassword').fill('Disposable-Only-Suite-9714!');
        await login.locator('#txtManualPassword').press('Enter');
        await login.waitForFunction(() => !!window.ApiClient?.accessToken?.());
        await login.close();

        // Intercept only synthetic domain data/effects. Native authentication and
        // the installed plugin injection are real. Backend authority is tested
        // independently by the installed permission matrix and domain tests.
        for (const name of ['queue-consent', 'queue-approval']) await results.run(name, async () => {
            const page = await context.newPage(), errors = [], writes = [];
            page.on('pageerror', () => errors.push('Native page error'));
            const id = '22222222-2222-2222-2222-222222222222';
            const item = '11111111111111111111111111111111';
            let pending = true, removalReads = 0;
            try {
                await page.route('**/DeletionQueue/**', async route => {
                    const request = route.request(), path = new URL(request.url()).pathname;
                    if (request.method() !== 'GET') {
                        try {
                        const body = request.postDataJSON(); writes.push({ path, body });
                        const expected = name === 'queue-consent' ? '/proposals/' + id + '/consent' : '/admin/proposals/' + id + '/approval';
                        assert(path.endsWith(expected), 'Unexpected mutation in the synthetic workflow');
                        assert.equal(body.revision, 7); assert.equal(body.snapshot, 'reviewed-snapshot');
                        assert.match(body.commandId, /^[a-f0-9-]{36}$/i);
                        if (name === 'queue-consent') assert.equal(body.answer, 0);
                        else assert.equal(body.approved, true);
                        pending = false;
                        return route.fulfill({ json: { status: 'updated' } });
                         } catch {
                             errors.push('Unexpected command');
                            return route.fulfill({ status: 400, json: { error: 'Invalid synthetic command' } });
                        }
                    }
                    if (path.endsWith('/me/notices')) return route.fulfill({ json: [] });
                    if (path.endsWith('/me/integration')) return route.fulfill({ json: { isAdministrator: true, deviceBell: false } });
                    if (path.endsWith('/removal')) removalReads++;
                    if (path.endsWith('/removal')) return route.fulfill({ json: { canPropose: true, proposals: [{ id, status: 'Blocked', revision: 7,
                        ownSnapshot: 'reviewed-snapshot', ownAnswer: 1, canConsent: true, canUndo: false }] } });
                    if (path.endsWith('/admin/approvals')) return route.fulfill({ json: pending ? [{ id, title: 'Synthetic approval', status: 'Blocked',
                        reason: 'AdministratorApprovalRequired', revision: 7, canApprove: true, canConsent: false,
                        administratorApprovalSnapshot: 'reviewed-snapshot' }] : [] });
                    if (path.endsWith('/proposals')) return route.fulfill({ json: [] });
                    return route.continue();
                });
                await page.goto(relay.baseUrl + '/web/index.html#/home');
                await page.waitForFunction(() => !!window.__deletionQueueWeb);
                // The injection flag is set before native session restoration.
                // Wait for the authenticated integration, not merely script load.
                await page.locator('.dq-local-shortcut').waitFor();
                if (name === 'queue-consent') {
                    await page.evaluate(item => {
                        const player = document.createElement('div');
                        player.id = 'videoOsdPage';
                        player.innerHTML = '<button class="btnMore itemAction"></button><div class="actionSheet"><div class="actionSheetScroller"></div></div>';
                        player.firstChild.dataset.id = item;
                        document.body.append(player);
                        player.firstChild.click();
                    }, item);
                    await page.locator('.dq-local-shortcut').waitFor({ state: 'detached' });
                    await page.locator('#videoOsdPage').evaluate(player => player.remove());
                    await page.locator('.dq-local-shortcut').waitFor();
                    assert.equal(removalReads, 0, 'Player menu commands must not query removal eligibility');
                }
                const sent = page.waitForResponse(response => response.request().method() === 'POST' &&
                    response.url().includes('/' + id + '/')).then(response => ({ response }), error => ({ error }));
                if (name === 'queue-consent') {
                    await page.evaluate(item => {
                        const card = document.createElement('div'); card.className = 'itemAction'; card.dataset.id = item;
                        document.body.append(card); card.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true }));
                        const menu = document.createElement('dialog'); menu.className = 'dialog actionSheet'; menu.id = 'synthetic-removal-menu';
                        menu.innerHTML = '<div class="actionSheetScroller"></div>';
                        document.body.append(menu); menu.showModal();
                    }, item);
                    await page.locator('#synthetic-removal-menu').getByRole('button', { name: 'Allow removal', exact: true }).click();
                } else {
                    await page.locator('.dq-local-shortcut').click();
                    await page.getByRole('heading', { name: 'Synthetic approval', exact: true }).waitFor();
                    assert.equal(await page.locator('dialog.dq-panel [data-answer]').count(), 0, 'Approval cannot impersonate viewer consent');
                    await page.getByRole('button', { name: 'Approve deletion', exact: true }).click();
                }
                const outcome = await sent;
                assert.ifError(outcome.error);
                assert.equal(outcome.response.status(), 200, errors.join('\n'));
                assert.equal(writes.length, 1, 'One user action must issue exactly one scoped command');
                assert.deepEqual(errors, []);
                checks.push(name);
            } finally { await page.close(); }
        });
        await results.run('rule-draft-navigation', async () => {
            const page = await context.newPage(), writes = [];
            const draft = 'Unsaved browser navigation rule';
            const home = '#/home', admin = '#/configurationpage?name=DeletionQueueAdmin';
            const draftTitle = page.locator('.ar-rule legend span').filter({ hasText: draft });
            const verifyDraft = async phase => {
                try { await draftTitle.waitFor({ timeout: 10000 }); }
                 catch { console.error(`${phase}: draft not visible`); throw Error('Draft not visible'); }
            };
            const openRules = async () => {
                const tabs = page.locator('[data-suite-plugin="deletion-queue"]');
                await tabs.getByRole('tab', { name: 'Rules', exact: true }).click();
                await page.locator('#arAddRule').waitFor();
            };
            page.on('request', request => {
                if (/\/DeletionQueue\/admin\/(?:rules|workflows\/rules)(?:[/?]|$)/.test(request.url()) && request.method() === 'PUT')
                    writes.push(request.method());
            });
            try {
                await page.goto(relay.baseUrl + '/web/index.html' + home);
                await page.waitForFunction(() => !!window.ApiClient?.accessToken?.());
                await page.evaluate(hash => { location.hash = hash; }, admin);
                await openRules();
                await page.locator('#arAddRule').click();
                await page.locator('#arNewTitle').fill(draft);
                await page.locator('#arNewCreate').click();
                await verifyDraft('After creating the draft');

                await page.goBack();
                await page.waitForURL(url => url.hash === home);
                await page.goForward();
                await page.waitForURL(url => url.hash === admin);
                await openRules();
                await verifyDraft('After Forward');

                await page.evaluate(hash => { location.hash = hash; }, home);
                await page.waitForURL(url => url.hash === home);
                await page.goBack();
                await page.waitForURL(url => url.hash === admin);
                await openRules();
                await verifyDraft('After Back');
                assert.deepEqual(writes, [], 'Native navigation must not submit or replay a rule draft');
                checks.push('rule-draft-navigation');
            } finally { await page.close(); }
        });
        results.finish();
        console.log(JSON.stringify({ checks, scopedCommands: true, syntheticEffectsOnly: true }));
    } finally { await browser.close(); await relay.close(); }
})().catch(() => { console.error('Browser workflow acceptance failed.'); process.exitCode = 1; });
