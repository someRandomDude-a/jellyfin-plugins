// Installs locally generated packages into a NEW disposable Jellyfin; never mounts user data.
import { spawnSync } from 'node:child_process';
import { mkdir, readFile, writeFile, rm, stat, rename } from 'node:fs/promises';
import { resolve, join, dirname } from 'node:path';
import { randomUUID, randomBytes, createHash, createHmac } from 'node:crypto';
import { request as httpRequest } from 'node:http';
import assert from 'node:assert/strict';
import { ensureTargets, jellyfinTarget, downloadSecurity, assertRuntimeVersion, freshDockerArguments } from './latest-releases.mjs';
import { interactionsCompleted, accountInteractionsCompleted, accountResetCompleted, ownedInvitation, invitationInteractionsCompleted, invitationRedemptionCompleted, invitationHumanConfirmed } from './discord-acceptance.mjs';
import { startDiscordTunnel, probeDiscordTunnel, probeTrustedProxyAuth } from './discord-tunnel.mjs';
import { requireFixturePowerShell } from './fixture-tools.mjs';
import { moveFixtureState } from './fixture-state-files.mjs';
import { verifyFixturePackage } from './fixture-package-integrity.mjs';
import { verifyDiscordTransportSettings } from './discord-settings-acceptance.mjs';
import { testResults } from './test-results.mjs';

const option = name => process.argv.find(value => value.startsWith('--' + name + '='))?.split('=').slice(1).join('=');
const liveDiscord = process.argv.includes('--live-discord');
const interactiveDiscord = process.argv.includes('--interactive-discord');
const humanAccounts = process.argv.includes('--human-accounts');
const humanInvitations = process.argv.includes('--human-invitations');
const humanWindow = humanAccounts || humanInvitations;
const readyFile = option('ready-file');
const humanWaitMinutes = Number(option('human-wait-minutes')||15);
assert(Number.isInteger(humanWaitMinutes)&&humanWaitMinutes>=15&&humanWaitMinutes<=120,'Human acceptance window must be 15–120 minutes');
assert(!option('human-wait-minutes')||humanWindow,'Custom human acceptance window requires explicit human acceptance');
assert(!humanAccounts||interactiveDiscord,'--human-accounts requires explicit interactive Discord acceptance');
assert(!humanInvitations||interactiveDiscord&&!humanAccounts,'--human-invitations requires interactive Discord mode and cannot combine with reset acceptance');
assert(!readyFile||humanWindow,'--ready-file is only for human acceptance');
assert(!humanWindow||readyFile,'Human acceptance requires a unique readiness file for operator handoff');
if(readyFile)for(const file of [resolve(readyFile),resolve(readyFile)+'.complete']){
    try{await stat(file);}catch(error){if(error.code==='ENOENT')continue;throw error;}
    assert.fail('Human acceptance requires absent readiness and confirmation files; existing files are preserved');
}
const discordTunnel = process.argv.includes('--discord-tunnel');
assert(!discordTunnel || interactiveDiscord, '--discord-tunnel requires explicit interactive Discord acceptance');
let interrupted = false;
const interrupt = () => { interrupted = true; process.exitCode = 130; };
if (interactiveDiscord) { process.once('SIGINT', interrupt); process.once('SIGTERM', interrupt); }
if (interactiveDiscord) assert(liveDiscord, '--interactive-discord requires explicit live Discord mode');
if (process.argv.includes('--load-test-env') || process.argv.includes('--env-file')) { assert(liveDiscord, 'Test environment loading is only for explicitly enabled live tests'); process.loadEnvFile('.env'); }
const botToken = liveDiscord ? process.env.DISCORD_TEST_BOT_TOKEN : undefined;
const guildId = process.env.DISCORD_TEST_GUILD_ID, channelId = process.env.DISCORD_TEST_CHANNEL_ID;
if (liveDiscord) {
    assert(process.env.DISCORD_LIVE_TESTS === 'true', 'Live tests require DISCORD_LIVE_TESTS=true');
    assert(botToken && !/\s/.test(botToken), 'A valid disposable bot token is required');
    assert([guildId, channelId].every(id => /^\d{1,20}$/.test(id || '')), 'Disposable guild/channel IDs are required');
    assert(!process.argv.includes('--keep'), 'Live tests must not retain credential-bearing containers');
}
if (interactiveDiscord) {
    assert(/^\d{1,20}$/.test(process.env.DISCORD_TEST_RECIPIENT_ID || ''), 'Interactive DM acceptance requires a consenting disposable recipient');
    assert(!discordTunnel || !process.env.DISCORD_TEST_PUBLIC_BASE_URL, 'Choose a generated tunnel OR an explicit public base URL, not both');
    if (!discordTunnel) {
        const url = new URL(process.env.DISCORD_TEST_PUBLIC_BASE_URL || 'about:blank');
        assert(url.protocol === 'https:' && !url.username && !url.password && !url.search && !url.hash, 'Interactive checks require DISCORD_TEST_PUBLIC_BASE_URL or --discord-tunnel');
    }
}
const liveMessages = [];
let liveStage = 'startup';
async function discordApi(path, method = 'GET', body) {
    const response = await fetch('https://discord.com/api/v10/' + path, { method, headers: { Authorization: 'Bot ' + botToken, ...(body ? { 'Content-Type': 'application/json' } : {}) }, ...(body ? { body: JSON.stringify(body) } : {}), signal: AbortSignal.timeout(20000), redirect: 'error' });
    assert(response.ok, 'Discord API verification failed (HTTP ' + response.status + '; body withheld)');
    return response.status === 204 ? null : response.json();
}
const root = resolve(option('root') || join(process.env.TEMP || '/tmp', 'opencode', 'suite-integration-' + randomUUID()));
const packages = resolve(option('packages') || 'artifacts/runtime-review/packages');
const platform = option('platform') || 'linux/amd64';
assert(['linux/amd64', 'linux/arm64'].includes(platform), 'Only Linux amd64/arm64 disposable Docker fixtures are supported');
requireFixturePowerShell();
const targets = await ensureTargets(['jellyfin', ...(option('security') ? ['security'] : [])], { platform, pull: ['jellyfin'] });
const target = jellyfinTarget(targets.jellyfin);
const pluginNames = { hub: 'Account Hub', discord: 'Discord Bridge', deletion: 'Deletion Requests', syncplay: 'Private SyncPlay', notifications: 'Notifications' };
const selected = option('plugins') === 'none' ? [] : [...new Set((option('plugins') || 'hub,discord,deletion,syncplay,notifications').split(','))];
assert(selected.every(key => key in pluginNames), 'Unknown plugin selection');
const manager = process.argv.includes('--manager');
const upgrade = option('manager-upgrade');
const from31 = process.argv.includes('--from-manager-v31');
const from32 = process.argv.includes('--from-manager-v32');
const from2 = process.argv.includes('--from-manager-v2');
assert([from2, from31, from32].filter(Boolean).length <= 1, 'Select a single published baseline');
const unifiedUpgrade = from32 || from31 || from2;
const baselineVersion = from32 ? '3.2.0.0' : from31 ? '3.1.0.0' : from2 ? '2.0.0.0' : '1.3.1.0';
const subset = option('upgrade-only');
if (unifiedUpgrade) assert(upgrade && !subset);
if (subset) assert(upgrade && ['AccountHub','DeletionQueue'].includes(subset) && !process.argv.includes('--keep'),
    'Subset checks require a disposable published upgrade');
if (upgrade) assert(manager && platform === 'linux/amd64' && !option('security') && !liveDiscord,
    'Manager upgrade uses local, isolated Linux x64 fixtures only');
if (manager) {
    assert.equal(selected.length, Object.keys(pluginNames).length, 'Manager installs every module');
    for (const key of selected) pluginNames[key] = 'Jellyfin Manager';
}
const has = key => selected.includes(key === 'automatic' ? 'deletion' : key);
const name = 'jellyfin-suite-test-' + randomUUID().slice(0, 8), keep = process.argv.includes('--keep');
const run = (exe, args) => { const result = spawnSync(exe, args, { encoding: 'utf8', maxBuffer: 8 * 1024 * 1024 }); if (result.status !== 0) throw Error(`${exe} ${args[0]} failed: ${result.error?.code || result.stderr || result.stdout || 'no process result'}`); return result.stdout.trim(); };
const docker = (...args) => run('docker', freshDockerArguments(args));
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const normal = x => Array.isArray(x) ? x.map(normal) : x && typeof x === 'object' ? Object.fromEntries(Object.entries(x).map(([k, v]) => [k[0].toLowerCase() + k.slice(1), normal(v)])) : x;
const guid = value => value.replaceAll('-', '').replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5');
const libraryFixture = process.argv.includes('--library');
const extendedSecurity = process.argv.includes('--extended-security');
const invitationProfiles = process.argv.includes('--invitation-profiles');
assert(!invitationProfiles || has('hub') && !liveDiscord && !option('security') && !process.argv.includes('--database-safety') && !process.argv.includes('--storage-recovery'), 'Invitation profile checks require a disposable Hub without live providers, Security enrollment or stopped-storage checks');
const v1Flows = process.argv.includes('--v1-flows');
const databaseSafety = process.argv.includes('--database-safety');
const storageRecovery = process.argv.includes('--storage-recovery');
const permissionsCheck = process.argv.includes('--permissions-check');
assert(!permissionsCheck || !liveDiscord, 'Permission checks require a disposable server without live Discord credentials');
const wiringCheck = process.argv.includes('--wiring-check');
assert(!wiringCheck || !liveDiscord, 'Wiring checks require a disposable server without live Discord credentials');
const resetSession = process.argv.includes('--reset-session');
assert(!process.argv.includes('--reset-proof'), 'The fresh-code reset scenario is superseded; use --reset-session');
assert(!resetSession || !liveDiscord && has('hub') && option('security') && process.argv.includes('--proof'), 'Reset session checks require disposable Hub and pinned native Security');
const browserWorkflows = process.argv.includes('--browser-workflows');
assert(!process.argv.some(arg => ['--theme-check', '--notification-studio', '--account-responsive'].includes(arg)), 'Visual gates were retired; use --browser-workflows for scoped commands and the manual UI checklist');
const diagnosticsUi = process.argv.includes('--diagnostics-ui');
assert(!diagnosticsUi||selected.length&&!liveDiscord&&!option('security'),'Diagnostics UI checks require a disposable installed plugin without live credentials or native factor enrollment');
const publicOnboardingUi=process.argv.includes('--public-onboarding-ui');
assert(!publicOnboardingUi||has('hub')&&has('notifications')&&!liveDiscord&&!option('security'),'Public onboarding UI checks require disposable Hub and Notifications without live credentials or native factor enrollment');
const publicLinkUi=process.argv.includes('--public-link-ui');
assert(!publicLinkUi||has('hub')&&!liveDiscord,'Public link UI checks require disposable Hub without live credentials');
const publicLinkFactor=process.argv.includes('--public-link-factor');
assert(!publicLinkFactor||publicLinkUi&&option('security'),'Factor-enrolled link acceptance requires native Security and --public-link-ui');
assert(!browserWorkflows || !liveDiscord && has('deletion') && has('notifications'), 'Browser workflows require disposable Queue and Notifications without live credentials');
assert(!storageRecovery || has('hub') && !liveDiscord, 'Storage-loss checks require disposable Hub without live credentials');
assert(!databaseSafety || !liveDiscord, 'Abrupt-restart checks must not run with live credentials or external sends');
if (v1Flows) assert(has('hub'), 'V1 onboarding/group checks require Hub');
if (extendedSecurity) assert(has('hub') && option('security') && process.argv.includes('--proof'), 'Extended Security checks require Hub, pinned Security and --proof');
if (liveDiscord) assert(libraryFixture && has('discord'), 'Live checks require --library and Discord Bridge');
function totp(secret) {
    const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'; let bits = '';
    for (const letter of secret.toUpperCase().replace(/[=\s]/g, '')) { const value = alphabet.indexOf(letter); assert(value >= 0); bits += value.toString(2).padStart(5, '0'); }
    const key = Buffer.from((bits.match(/.{8}/g) || []).map(byte => parseInt(byte, 2)));
    const counter = Buffer.alloc(8); counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
    const digest = createHmac('sha1', key).update(counter).digest(), offset = digest[19] & 15;
    return ((digest.readUInt32BE(offset) & 0x7fffffff) % 1000000).toString().padStart(6, '0');
}
let base, admin, started = false;
let interactiveAccount, interactiveReadiness, readyCreated=false;
let temporaryTunnel;
async function request(path, { method = 'GET', body, auth = admin, expected = 200, headers = {}, raw } = {}) {
    if (auth) headers.Authorization = `MediaBrowser Client="SuiteTest", Device="Disposable", DeviceId="${auth.device || 'suite-test'}", Version="1", Token="${auth.token || ''}"`;
    if (body !== undefined || raw !== undefined) headers['Content-Type'] = 'application/json';
    const response = await new Promise((resolve, reject) => {
        const deadline = setTimeout(() => { outgoing.destroy(); reject(Error('HTTP deadline exceeded')); }, 30000);
        const outgoing = httpRequest(base + '/' + path, { method, headers, agent: false }, incoming => {
            const chunks = []; let size = 0;
            incoming.on('data', chunk => { size += chunk.length; if (size > 4 * 1024 * 1024) outgoing.destroy(Error('Response exceeds test limit')); else chunks.push(chunk); });
            incoming.on('end', () => { clearTimeout(deadline); resolve({ status: incoming.statusCode, text: Buffer.concat(chunks).toString(), headers: new Headers(Object.entries(incoming.headers).flatMap(([key, value]) => [value].flat().map(item => [key, item]))) }); });
        });
        outgoing.on('error', error => { clearTimeout(deadline); reject(error); });
        const payload = raw ?? (body !== undefined ? JSON.stringify(body) : undefined); if (payload !== undefined) outgoing.write(payload); outgoing.end();
    });
    const text = response.text; let data; try { data = normal(JSON.parse(text)); } catch { data = text; }
    // Native authentication/setup errors can include one-time challenge material. Never print bodies.
    if(expected!==null&&![expected].flat().includes(response.status)&&method==='GET'&&path==='AccountHub/api/v1/security/devices'){
        // Read-only distinction between a missing Hub route and a forwarded
        // native denial. Retain no response prose, device rows or session tokens.
        const native=await request('TwoFactorAuth/AllTrustedDevices',{auth,expected:null});
        const id=response.headers.get('X-Suite-Error-Id');
        const nativeUserDirectory=await stat(join(root,'config','plugins','configurations','TwoFactorAuth','users')).then(value=>value.isDirectory()).catch(()=>false);
        await writeFile(join(root,'security-read-failure.json'),JSON.stringify({hubStatus:response.status,hubEnvelope:data?.apiVersion==='1',nativeStatus:native.status,nativeArray:Array.isArray(native.data),nativeUserDirectory,errorId:/^[a-f0-9-]{36}$/i.test(id||'')?id:null},null,2));
    }
    if (expected !== null) assert([expected].flat().includes(response.status), `${method} ${path.split('?')[0]} expected ${expected}, got ${response.status} (response body withheld)`);
    return { status: response.status, data, text, headers: response.headers };
}
async function until(check, label, seconds = 120) {
    const deadline = Date.now() + seconds * 1000;
    do {
        if (interrupted) throw Error('Interactive fixture interrupted; cleaning owned resources');
        if (await check()) return;
        await wait(1000);
    } while (Date.now() < deadline);
    assert.fail('Timed out: ' + label);
}
async function nativeFixtureUser(body) {
    return await request('Users/New', { method: 'POST', body });
}
async function testConsolidatedWorkflowContracts(member) {
    // A fixture-owned administrator isolates this group's API resource budget.
    // This is installed API/packaging evidence, not browser or destructive acceptance.
    const user = (await nativeFixtureUser({ Name: 'consolidated-workflow-admin' })).data;
    try {
    await request('Users/' + user.id + '/Policy', { method: 'POST', expected: 204,
        body: { ...(await request('Users/' + user.id)).data.policy, isAdministrator: true } });
    const login = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'workflow-contracts' }, body: { Username: user.name, Pw: '' } })).data;
    const auth = { token: login.accessToken }, endpoint = 'DeletionQueue/admin/workflows';
    const call = (suffix = '', options = {}) => request(endpoint + suffix, { auth, ...options });
    const initial = (await call()).data;
    assert.equal(initial.requestStateIntegrated, true); assert.equal(initial.executionIntegrated, true);
    assert.deepEqual((await request('DeletionQueue/admin/status?storageOnly=true', { auth })).data, { storageAvailable: true });
    const policy = (await request('DeletionQueue/admin/status', { auth })).data.policy;
    const graph = initial.ruleWorkflows.manual[0].graph;
    const handler = { id: 'published-exchange', name: 'Synthetic exchange', enabled: true, graph };
    const saveRules = (revision, changes = {}, confirmChanges = true, expected = 200) => call('/rules', {
        method: 'PUT', expected, body: { commandId: randomUUID(), revision,
            manual: [], automatic: [], removeManual: [], removeAutomatic: [], ...changes, confirmChanges }
    });
    const cases = testResults();
    await cases.run('Arr save requires a same-origin native administrator and leaves unreachable settings unchanged', async () => {
        const adminStatus = async () => (await request('DeletionQueue/admin/status', { auth })).data;
        const beforeStatus = await adminStatus();
        assert.equal(beforeStatus.executionAvailable, true);
        assert.equal(beforeStatus.arrRemovalConfigured, false);
        for (const source of ['radarr', 'sonarr']) {
            const path = 'DeletionQueue/admin/arr/' + source;
            const before = (await request(path, { auth })).data;
            assert.deepEqual(before.pathMappings, []); assert.equal(before.effectsEnabled, false);
            const body = { commandId: randomUUID(), connection: { revision: before.revision,
                baseUrl: 'https://synthetic-arr.invalid', apiKey: 'synthetic-not-a-live-key', effectsEnabled: true,
                pathMappings: [{ version: 1, arrPath: '/arr', jellyfinPath: '/native' }] } };
            for (const unauthorized of [null, member]) {
                await request(path, { auth: unauthorized, expected: [401,403] });
                await request(path, { method: 'PUT', auth: unauthorized, body, expected: [401,403] });
            }
            await request(path, { method: 'PUT', auth, body, headers: { Origin: 'https://attacker.invalid' }, expected: 403 });
            assert.deepEqual((await request(path, { auth })).data, before);
            const denied = (await request(path, { method: 'PUT', auth, body, headers: { Origin: new URL(base).origin }, expected: 409 })).data;
            assert.equal(denied.code, 'ConnectionVerificationFailed');
            assert.deepEqual((await request(path, { auth })).data, before);
        }
        const afterStatus = await adminStatus();
        assert.equal(afterStatus.arrRemovalConfigured, false);
        assert.equal(afterStatus.radarrRemovalConfigured, false);
        assert.equal(afterStatus.sonarrRemovalConfigured, false);
        assert.deepEqual(afterStatus.policy, beforeStatus.policy);
        assert.deepEqual(afterStatus.seerr, beforeStatus.seerr);
    });
    await cases.run('workflow native authorization and same-origin boundaries', async () => {
        const operations = [
            ['', {}],
            ['/rules', { method: 'PUT', body: { commandId: randomUUID(), revision: initial.ruleWorkflows.revision,
                manual: [], automatic: [], removeManual: [], removeAutomatic: [], confirmChanges: true } }],
            ['/preview', { method: 'POST', body: { graph, proposalId: null } }],
            ['/import', { method: 'POST', body: { document: '{}' } }],
            ['/export', { method: 'POST', body: { handler, external: false } }]
        ];
        for (const [suffix, options] of operations) {
            await call(suffix, { ...options, auth: null, expected: [401,403] });
            await call(suffix, { ...options, auth: member, expected: [401,403] });
            if (options.method) await call(suffix, { ...options, headers: { Origin: 'https://attacker.invalid' }, expected: 403 });
        }
        await call('', { method: 'PUT', body: {}, expected: 405 });
    });
    await cases.run('workflow pure preview and disabled lossless exchange', async () => {
        const preview = (await call('/preview', { method: 'POST', body: { graph, proposalId: null } })).data;
        assert.equal(preview.report.previewOnly, true); assert.equal(preview.report.noEffects, true);
        assert.equal(preview.report.simulation, true); assert.equal(preview.report.outcome, 'Pending');
        assert.equal(typeof preview.yaml, 'string'); assert(Array.isArray(preview.report.trace));
        const exported = (await call('/export', { method: 'POST', body: { handler, external: false } })).data;
        assert.equal(exported.format, 'deletion-requests');
        const imported = (await call('/import', { method: 'POST', body: { document: JSON.stringify(exported) } })).data;
        assert.equal(imported.persisted, false); assert.equal(imported.handler.enabled, false);
        assert.deepEqual(imported.handler.graph, graph);
        const unsupported = (await call('/import', { method: 'POST', body: { document: '{"unreviewedCondition":{"exact":true}}' } })).data;
        assert.equal(unsupported.handler.enabled, false); assert.equal(unsupported.handler.graph.nodes[0].kind, 'Unsupported');
        assert.match(unsupported.handler.graph.nodes[0].unsupportedPayload, /unreviewedCondition/);
        const external = (await call('/export', { method: 'POST', body: { handler, external: true }, expected: 409 })).data;
        assert.equal(external.code, 'UnsupportedWorkflowDocumentVersion');
        await call('/import', { method: 'POST', body: { document: JSON.stringify({ ...exported, format: 'maintainerr-exchange-draft' }) }, expected: 409 });
        const after = (await call()).data.ruleWorkflows;
        assert.deepEqual(after, initial.ruleWorkflows, 'Preview/import/export cannot commit graphs, requests or inbox intents');
        assert.deepEqual((await request('DeletionQueue/admin/status', { auth })).data.policy, policy);
    });
    await cases.run('workflow persisted revision and confirmation contract', async () => {
        const current = (await call()).data.ruleWorkflows;
        await saveRules(current.revision, {}, false, 409);
        const saved = (await saveRules(current.revision)).data;
        assert.equal(saved.configuration.revision, current.revision + 1);
        await saveRules(current.revision, {}, true, 409);
        assert.deepEqual((await call()).data.ruleWorkflows, saved.configuration);
        assert.deepEqual((await request('DeletionQueue/admin/status', { auth })).data.policy, policy, 'Saving a rule cannot silently rewrite the legacy policy');
    });
    await cases.run('artwork preset saves isolate edits and reject a stale edit to the same preset', async () => {
        const path = 'DeletionQueue/admin/presentation';
        const before = (await request(path + '?includeCatalog=false', { auth })).data.settings;
        const make = id => ({ id, name: 'Synthetic ' + id, portrait: {}, landscape: {}, inputs: [] });
        const first = make('first-preset'), second = make('second-preset');
        const save = (id, previous, preset, options = {}) => request(`${path}/artwork-presets/${id}`, {
            auth, method: 'PUT', body: { previous, preset, confirmChanges: true }, ...options
        });
        for (const unauthorized of [null, member])
            await save(first.id, null, first, { auth: unauthorized, expected: [401, 403] });
        await save(first.id, null, first, { headers: { Origin: 'https://foreign.invalid' }, expected: 403 });
        await save(first.id, null, first, { body: { previous: null, preset: first, confirmChanges: false }, expected: 409 });
        const created = (await save(first.id, null, first)).data;
        assert.equal(created.revision, before.revision + 1);
        const savedFirst = created.artworkPresets.find(preset => preset.id === first.id);
        const withSecond = (await save(second.id, null, second)).data;
        const edited = (await save(first.id, savedFirst, { ...savedFirst, name: 'Edited first preset' })).data;
        const updatedFirst = edited.artworkPresets.find(preset => preset.id === first.id);
        assert.deepEqual(edited.artworkPresets.find(preset => preset.id === second.id),
            withSecond.artworkPresets.find(preset => preset.id === second.id));
        const rejected = await save(first.id, savedFirst, { ...savedFirst, name: 'Stale edit' }, { expected: 409 });
        assert.equal(rejected.data.code, 'RevisionChanged');
        assert.deepEqual((await request(path + '?includeCatalog=false', { auth })).data.settings, edited);
        await save(first.id, updatedFirst, null);
        await save(second.id, edited.artworkPresets.find(preset => preset.id === second.id), null);
    });
    await cases.run('rule-owned priorities round-trip independently and reject out-of-range edits', async () => {
        const before = (await call()).data.ruleWorkflows;
        const manual = before.manual[0];
        assert.equal(manual.requestPriority, 100);
        const automatic = { ruleId: 'fixture-priority', enabled: true, priority: 200, graph };
        const saved = (await saveRules(before.revision, { manual: [{ ...manual, requestPriority: 50 }], automatic: [automatic] })).data.configuration;
        assert.equal(saved.manual.find(rule => rule.id === manual.id).requestPriority, 50);
        assert.equal(saved.automatic.find(rule => rule.ruleId === automatic.ruleId).priority, 200);
        assert.deepEqual((await call()).data.ruleWorkflows, saved);
        const denied = await saveRules(saved.revision, { manual: [{ ...manual, requestPriority: 1000001 }] }, true, 409);
        assert.equal(denied.data.code, 'InvalidRuleWorkflows');
        assert.deepEqual((await call()).data.ruleWorkflows, saved);
        await saveRules(saved.revision, { manual: [manual], removeAutomatic: [automatic.ruleId] });
    });
    await cases.run('typed values round-trip and preview without effects, and incompatible values reject atomically', async () => {
        const typedGraph = { version: 1, nodes: [
            { id: 'left', kind: 'Literal', factType: 'Number', number: 42 },
            { id: 'right', kind: 'Literal', factType: 'Number', number: 42 },
            { id: 'compare', kind: 'Condition', inputType: 'Number', compareWithInput: true, operator: 'equals' }
        ], wires: [{ from: 'left', output: 'value', to: 'compare', input: 'values' }, { from: 'right', output: 'value', to: 'compare', input: 'reference' }] };
        const preview = (await call('/preview', { method: 'POST', body: { graph: typedGraph, proposalId: null } })).data;
        assert.equal(preview.report.noEffects, true); assert.equal(preview.report.trace.find(t => t.nodeId === 'compare').outputs.out.boolean, true);
        const invalid = structuredClone(typedGraph); invalid.nodes[1].factType = 'Text';
        const refusal = await call('/preview', { method: 'POST', body: { graph: invalid, proposalId: null }, expected: 409 }); assert.equal(refusal.data.code, 'InvalidWorkflowWire');
        const path = 'DeletionQueue/admin/rules', before = (await request(path, { auth })).data.configuration;
        const condition = { field: 'year', operator: 'less', value: 2000 }, rule = { id: 'typed-values', name: 'Synthetic typed values', enabled: false, match: 'all', conditions: [condition], circuit: { version: 3, nodes: [
            { id: 'metadata', kind: 'metadata', source: 'jellyfin', x: 0, y: 0, inputs: [] },
            { id: 'value', kind: 'value', valueType: 'number', value: 2000, x: 0, y: 100, inputs: [] },
            { id: 'compare', kind: 'condition', condition, valueInput: true, x: 300, y: 0, inputs: ['metadata','value'] },
            { id: 'output', kind: 'delete', x: 600, y: 0, inputs: ['compare'] }
        ] } };
        const saved = (await request(path, { auth, method: 'PUT', body: { confirmAutomation: false, configuration: { ...before, enabled: false, filters: [], rules: [rule] } } })).data;
        assert.equal(saved.rules[0].circuit.version, 3); assert.equal(saved.rules[0].circuit.nodes.find(n => n.id === 'value').value, 2000);
        const wrong = structuredClone(saved); wrong.rules[0].circuit.nodes.find(n => n.id === 'value').valueUnit = 'hours';
        const rejected = await request(path, { auth, method: 'PUT', body: { confirmAutomation: false, configuration: wrong }, expected: 409 }); assert.equal(rejected.data.code, 'InvalidRuleConfiguration');
        assert.deepEqual((await request(path, { auth })).data.configuration, saved);
        await request(path, { auth, method: 'PUT', body: { confirmAutomation: false, configuration: { ...before, revision: saved.revision } } });
    });
    await cases.run('workflow unsupported input rejects atomically', async () => {
        const before = (await call()).data.ruleWorkflows;
        for (const document of ['{"apiKey":"synthetic-not-a-live-key"}', '{"format":"deletion-requests","version":999}', '{"condition":true,"Condition":false}'])
            await call('/import', { method: 'POST', body: { document }, expected: 409 });
        assert.deepEqual((await call()).data.ruleWorkflows, before);
    });
    await cases.run('automatic rules can only use their own enabled request workflow', async () => {
        const endpoint = 'DeletionQueue/admin/rules';
        const initial = (await request(endpoint, { auth })).data;
        const rule = { id: 'workflow-contract', name: 'Synthetic request rule', enabled: true, handlerId: 'ignored', match: 'all', conditions: [{ field: 'year', operator: 'less', value: 2000 }] };
        const configuration = { ...initial.configuration, enabled: false, filters: [], rules: [rule] };
        const save = (configuration, expected = 200) => request(endpoint, { auth, method: 'PUT', expected, body: { configuration, confirmAutomation: false } });
        const refused = await save(configuration, 409);
        assert.equal(refused.data.code, 'RuleWorkflowUnavailable');
        const workflows = (await call()).data.ruleWorkflows;
        await saveRules(workflows.revision, { automatic: [{ ruleId: rule.id, enabled: true, priority: 0, graph }] });
        const saved = (await save(configuration)).data;
        await save({ ...saved, rules: [{ ...rule, id: 'different-rule' }] }, 409);
        assert.deepEqual((await request(endpoint, { auth })).data.configuration, saved);
        await save({ ...initial.configuration, revision: saved.revision });
        assert(!(await call()).data.ruleWorkflows.automatic.some(workflow => workflow.ruleId === rule.id));
    });
    await cases.run('submission review requires native administrator, same origin and an explicit decision', async () => {
        const path = 'DeletionQueue/admin/rule-reviews', id = randomUUID();
        assert.deepEqual((await request(path, { auth })).data, []);
        const body = { commandId: randomUUID(), revision: 1, snapshot: 'A'.repeat(64), submit: true };
        for (const unauthorized of [null, member]) await request(path + '/' + id, { method: 'POST', auth: unauthorized, body, expected: [401,403] });
        await request(path + '/' + id, { method: 'POST', auth, headers: { Origin: 'https://attacker.invalid' }, body, expected: 403 });
        const missing = { ...body }; delete missing.submit;
        const rejected = await request(path + '/' + id, { method: 'POST', auth, body: missing, expected: 409 });
        assert.equal(rejected.data.code, 'SubmissionReviewDecisionRequired');
        assert.deepEqual((await request(path, { auth })).data, []);
    });
    cases.finish();
    console.log('PASS installed consolidated workflow API: native/origin denial, pure preview, lossless disabled exchange, retained unsupported blocks, confirmation/revision persistence and unchanged live policy');
    } finally {
        await request('Users/' + user.id, { method: 'DELETE', expected: 204 });
        await request('Users/' + user.id, { expected: 404 });
    }
}
async function testAccountProfile() {
    const endpoint = 'AccountHub/api/v1/profile';
    const user = (await nativeFixtureUser({Name:'profile-rename-check'})).data;
    const signIn = async name => (await request('Users/AuthenticateByName',{method:'POST', auth:{device:'profile-check'}, body:{Username:name,Pw:''}})).data;
    const auth = {token:(await signIn(user.name)).accessToken};
    const settings = (await request(endpoint+'/settings')).data.data;
    assert.equal(settings.enabled,false);
    assert.equal(settings.rename,false);
    assert(!('password' in settings));
    const save = async (revision,rename,expected=200) => request(endpoint+'/settings',{method:'POST',expected,
        body:{revision,rename,enabled:false,confirmation:'CONFIRM ACCOUNT HUB CHANGE'}});
    const change = (username,expected) => request(endpoint+'/username',{method:'POST',auth,expected,body:{username,previous:user.name}});
    try {
        await change('profile-updated',403);
        await request(endpoint+'/email',{method:'POST',auth,body:{email:'member@example.invalid'},expected:503});
        const saved = (await save(settings.revision,true)).data.data;
        try {
            await save(settings.revision,false,409);
            const duplicate = await change('SUITE-ADMIN',400);
            const malformed = await change('bad/name',400);
            const rejection = ({data:{error:{code,nature,message}}}) => ({code,nature,message});
            assert.equal(duplicate.data.error.code,'invalid_username');
            assert.deepEqual(rejection(duplicate),rejection(malformed));
            await change('profile-updated',200);
            assert.equal((await signIn('profile-updated')).user.id,user.id);
        } finally { await save(saved.revision,false); }
    } finally { await request('Users/'+user.id,{method:'DELETE',expected:204}); }
    console.log('PASS installed profile: disabled mail and rename, settings revisions, generic rejection, native sign-in and stable identity.');
}
async function testPermissionSurfaces() {
    const endpoints = [
        ['hub', 'AccountHub/api/v1/workspace'], ['discord', 'DiscordBridge/admin/v1/settings'],
        ['hub', 'AccountHub/api/v1/seerr/connection'],
        ['hub', 'AccountHub/api/v1/profile/settings'],
        ['deletion', 'DeletionQueue/admin/status'], ['syncplay', 'PrivateSyncPlay/admin/account-hub/v1/settings'],
        ['deletion', 'DeletionQueue/admin/arr/radarr'], ['deletion', 'DeletionQueue/admin/arr/sonarr'],
        ['deletion', 'DeletionQueue/admin/account-hub/v1/settings'],
        ['notifications', 'Notifications/api/v1/settings/notifications'], ['notifications', 'Notifications/api/v1/audit'], ['deletion', 'DeletionQueue/admin/rules'], ['deletion', 'DeletionQueue/admin/workflows'], ['deletion', 'DeletionQueue/admin/rule-reviews']
    ].filter(([plugin]) => has(plugin));
    if(selected.includes('deletion'))endpoints.push(['deletion','DeletionQueue/admin/status?storageOnly=true']);
    if(selected.length)endpoints.push(['diagnostics','SuiteDiagnostics/api/v1/errors']);
    const ordinary = (await nativeFixtureUser({ Name: 'permission-member' })).data;
    const temporaryAdmin = (await nativeFixtureUser({ Name: 'permission-administrator' })).data;
    const policy = async (user, patch) => request(`Users/${user.id}/Policy`, { method: 'POST', body: { ...(await request(`Users/${user.id}`)).data.policy, ...patch }, expected: 204 });
    const signIn = async (user, device) => (await request('Users/AuthenticateByName', { method: 'POST', auth: { device }, body: { Username: user.name, Pw: '' } })).data;
    const member = await signIn(ordinary, 'permission-member');
    await policy(temporaryAdmin, { isAdministrator: true });
    const elevated = await signIn(temporaryAdmin, 'permission-administrator');
    if (has('discord')) {
        const path = 'DiscordBridge/admin/v1/settings', snapshot = (await request(path)).data.data;
        assert(snapshot.permissionActions.some(action => action.id === 'party.guests'));
        assert.deepEqual(snapshot.permissionActions.map(action=>action.id).sort(),
            ['help','signup.verify','link','unlink','status','reset','invite.create','invite.dm',
                'party.invite','party.guests','party.share.dm','party.share.channel','party.details'].sort());
        for (const id of ['invite.dm','party.details','party.guests','invite.create'])
            assert.equal(snapshot.permissionActions.find(action=>action.id===id).defaultAllowed,false);
        assert(snapshot.permissionUsers.some(user => user.id.replaceAll('-', '') === ordinary.id.replaceAll('-', '')));
        const previewPath = 'DiscordBridge/admin/v1/library-embed/preview';
        const template = JSON.stringify({ title: 'Latest {{kind}}', description: '{{title}}', thumbnail: { url: '{{artwork}}' } });
        const previewBody = { kind: 'episode', template, artwork: false };
        for (const auth of [null, { token: member.accessToken }])
            await request(previewPath, { method: 'POST', auth, body: previewBody, expected: [401, 403] });
        await request(previewPath, { method: 'POST', body: previewBody, headers: { Origin: 'https://foreign.invalid' }, expected: 403 });
        const example = (await request(previewPath, { method: 'POST', body: previewBody })).data.data;
        assert.equal(example.title, 'Latest Episode');
        assert.equal(example.thumbnail, false);
        const invalid = await request(previewPath, { method: 'POST', body: { ...previewBody, template: '{"title":"{{unknown}}"}' }, expected: 400 });
        assert.equal(invalid.data.error.code, 'invalid_embed_variable');
        assert.equal((await request(path)).data.data.revision, snapshot.revision, 'Preview must not save the template');
        const permissions = { defaults: { ...snapshot.settings.permissions.defaults, 'party.share.channel': false }, users: { ...snapshot.settings.permissions.users, [guid(ordinary.id)]: { reset: false, link: false } } };
        const body = { revision: snapshot.revision, settings: { ...snapshot.settings, permissions, inviteDefaultUses: 2, inviteMaxUses: 4, inviteDefaultExpiryMinutes: 90, inviteMaxExpiryMinutes: 120, watchPartyUses: 3, libraryEmbedTemplateV1: template }, confirmation: 'CONFIRM ACCOUNT HUB CHANGE' };
        await request(path, { method: 'PUT', body });
        const saved = (await request(path)).data.data;
        assert.equal(saved.settings.permissions.users[guid(ordinary.id)].reset, false);
        const { permissions: omitted, inviteDefaultUses, inviteMaxUses, inviteDefaultExpiryMinutes, inviteMaxExpiryMinutes, watchPartyUses, watchPartyExpiryMinutes, watchPartyGuests, libraryEmbedTemplateV1, ...legacySettings } = saved.settings;
        await request(path, { method: 'PUT', body: { revision: saved.revision, settings: legacySettings } });
        const retained = (await request(path)).data.data;
        assert.equal(retained.settings.permissions.users[guid(ordinary.id)].link, false, 'Legacy settings omission must preserve permission denials');
        assert.equal(retained.settings.inviteMaxUses, 4); assert.equal(retained.settings.inviteDefaultUses, 2);
        assert.equal(retained.settings.watchPartyUses, 3, 'Legacy settings writes retain invitation limits');
        assert.equal(retained.settings.libraryEmbedTemplateV1, template, 'Legacy settings writes retain the announcement embed');
        await request(path, { method: 'PUT', body, expected: 409 });
        for (const auth of [null, { token: member.accessToken }]) await request(path, { method: 'PUT', auth, body: { ...body, revision: retained.revision }, expected: [401, 403] });
        if (has('hub')) await request('AccountHub/api/v1/discord/link/confirm', { method: 'POST', auth: { token: member.accessToken }, body: { confirmation: 'LINK MY DISCORD ACCOUNT', userId: guid(ordinary.id), token: 'a'.repeat(43) }, expected: 403 });
        await request(path, { method: 'PUT', body: { revision: retained.revision, settings: snapshot.settings } });
        console.log('PASS installed Discord action policy/user editor data, durable defaults/overrides, legacy-client preservation, stale/anonymous/ordinary-write denial and native link-confirmation ceiling.');
        console.log('PASS installed Discord embed validation, synthetic preview, native administrator/origin checks, and legacy settings preservation.');
    }
    await request('Auth/Keys?app=SuitePermissionChecks', { method: 'POST', expected: 204 });
    const key = (await request('Auth/Keys')).data.items.find(item => item.appName === 'SuitePermissionChecks'); assert(key?.accessToken);
    for (const [, path] of endpoints) {
        await request(path, { auth: { token: elevated.accessToken } });
        for (const auth of [null, { token: member.accessToken }, { token: key.accessToken }]) await request(path, { auth, expected: [401,403] });
    }
    if (has('notifications')) {
        const path = 'Notifications/api/v1/audit/export', body = { before: 0, limit: 25, format: 'csv' };
        for (const auth of [null, { token: member.accessToken }, { token: key.accessToken }]) await request(path, { method: 'POST', auth, body, expected: [401,403] });
        await request(path, { method: 'POST', body, headers: { Origin: 'https://foreign.invalid' }, expected: 403 });
    }
    await policy(temporaryAdmin, { isAdministrator: false });
    for (const [, path] of endpoints) await request(path, { auth: { token: elevated.accessToken }, expected: [401,403] });
    await policy(ordinary, { isDisabled: true });
    for (const [, path] of endpoints) await request(path, { auth: { token: member.accessToken }, expected: [401,403] });
    const personal = [['hub', 'AccountHub/api/v1/self'], ['deletion', 'DeletionQueue/proposals'], ['syncplay', 'PrivateSyncPlay/Me'], ['notifications', 'Notifications/api/v1/notifications']].filter(([plugin]) => has(plugin));
    for (const [, path] of personal) {
        await request(path, { auth: { token: member.accessToken }, expected: [401,403] });
        await request(path, { auth: { token: key.accessToken }, expected: [401,403] });
    }
    await request(`Users/${ordinary.id}`, { method: 'DELETE', expected: 204 });
    await request(`Users/${temporaryAdmin.id}`, { method: 'DELETE', expected: 204 });
    console.log('PASS installed authorization surfaces for ' + selected.length + ' plugins and shared diagnostics: anonymous/non-admin/API-key denial, stale-session demotion/disable and personal endpoint restrictions.');
}
async function testSharedDiagnostics(){
    if(!selected.length)return;
    const endpoint='SuiteDiagnostics/api/v1/',sources={hub:'account-hub',discord:'discord-bridge',deletion:'deletion-queue',syncplay:'private-syncplay',notifications:'notifications'};
    const before=(await request(endpoint+'errors')).data.data;
    assert.deepEqual(before.plugins.map(plugin=>plugin.source).sort(),selected.map(plugin=>sources[plugin]).sort(),'One combination-independent diagnostics owner must discover every installed plugin');
    const protectedPath={hub:'AccountHub/api/v1/workspace',discord:'DiscordBridge/admin/v1/settings',deletion:'DeletionQueue/admin/status',syncplay:'PrivateSyncPlay/admin/account-hub/v1/settings',notifications:'Notifications/api/v1/settings/notifications'}[selected[0]];
    const failure=await request(protectedPath,{auth:null,expected:[401,403]});const id=failure.headers.get('X-Suite-Error-Id');assert.match(id||'',/^[a-f0-9-]{36}$/i);
    const found=(await request(endpoint+'errors?id='+id)).data.data.items;assert.equal(found.length,1);assert.equal(found[0].source,sources[selected[0]]);assert.equal(found[0].id,id);assert.equal(found[0].isFailure,true);
    assert(!JSON.stringify(found).includes(admin.token),'Diagnostics must never capture native authentication material');
    await request(endpoint+'errors?id='+id,{auth:null,expected:[401,403]});
    await request(endpoint+'settings',{method:'POST',headers:{Origin:'https://attacker.invalid'},body:{revision:before.settings.revision,minimumLevel:'debug'},expected:[401,403]});
    await request(endpoint+'clear',{method:'POST',body:{confirmation:'incorrect',ids:[id]},expected:400});assert.equal((await request(endpoint+'errors?id='+id)).data.data.items.length,1);
    await request(endpoint+'settings',{method:'POST',body:{revision:before.settings.revision,minimumLevel:'critical'}});
    await request(endpoint+'settings',{method:'POST',body:{revision:before.settings.revision,minimumLevel:'debug'},expected:409});
    const second=await request(protectedPath,{auth:null,expected:[401,403]});const secondId=second.headers.get('X-Suite-Error-Id');assert.match(secondId||'',/^[a-f0-9-]{36}$/i);assert.notEqual(id,secondId);assert.equal((await request(endpoint+'errors?id='+secondId)).data.data.items.length,1,'User-facing failure IDs remain searchable regardless of background level');
    await request(endpoint+'clear',{method:'POST',body:{confirmation:'CLEAR DIAGNOSTICS',ids:[id]}});assert.equal((await request(endpoint+'errors?id='+id)).data.data.items.length,0);assert.equal((await request(endpoint+'errors?id='+secondId)).data.data.items.length,1);
    const settings=(await request(endpoint+'errors')).data.data.settings;await request(endpoint+'settings',{method:'POST',body:{revision:settings.revision,minimumLevel:before.settings.minimumLevel}});
    console.log('PASS shared diagnostics for this exact plugin combination: one searchable store, opaque failure IDs, owner/source discovery, anonymous/origin denial, revisioned levels, failure retention and explicit selected-only clear.');
}
async function testSuiteWiring() {
    await testSharedDiagnostics();
    if (has('discord')) {
        const bridge = (await request('DiscordBridge/admin/v1/settings')).data.data;
        assert.equal(bridge.features.find(feature => feature.id === 'notifications').available, has('notifications'), 'Bridge must discover the standalone Notifications owner, not the legacy Hub adapter');
    }
    if (!has('notifications')) return;
    const endpoint = 'Notifications/api/v1/';
    const credential = (await request(endpoint + 'settings/notifications/producer-tokens', { method: 'POST', expected: 201, body: { source: 'private-syncplay', scopes: ['audit:write'] } })).data.data;
    const eventId = randomUUID(), eventType = 'syncplay.wiring.checked';
    const publication = { apiVersion: '1', operation: 'audit.publish', requestId: randomUUID(), payload: {
        schemaVersion: 1, eventId, source: 'private-syncplay', eventType, outcome: 'success', occurredAt: new Date().toISOString(), metadata: { reason: 'disposable_wiring_check' }
    } };
    const send = body => request(endpoint + 'producer/audit', { method: 'POST', auth: null, headers: { Authorization: 'Bearer ' + credential.token }, body });
    const accepted = await send(publication), repeated = await send(publication);
    assert.equal(accepted.data.data.status, 'accepted'); assert.equal(repeated.data.data.status, 'duplicate');
    const denied = await request(endpoint + 'producer/audit', { method: 'POST', auth: null, expected: [400,401,403], body: publication });
    assert.notEqual(denied.data.ok, true);
    if (has('hub')) {
        assert(accepted.data.data.auditId, 'Notifications must return the owning Hub audit acknowledgment');
        assert.equal(repeated.data.data.auditId, accepted.data.data.auditId);
        const history = (await request('AccountHub/api/v1/audit/query', { method: 'POST', body: { eventType, limit: 50 } })).data.data.items;
        assert.equal(history.filter(row => row.event.eventId === eventId && row.event.source === 'private-syncplay').length, 1, 'The forwarded audit must exist exactly once in the Hub ledger');
    }
    await request(endpoint + 'producer/notifications', { method: 'POST', auth: null, headers: { Authorization: 'Bearer ' + credential.token }, body: { ...publication, operation: 'notifications.publish' }, expected: [400,401,403] });
    console.log('PASS installed Notifications audit routing to ' + (has('hub') ? 'the single Hub ledger' : 'its independent owner') + ', stable duplicate acknowledgment, anonymous/scope denial and accurate Bridge dependency discovery.');
}
async function testResetSession() {
    const user = (await nativeFixtureUser({ Name: 'reset-session-user' })).data;
    const beforePassword = 'Disposable-Before-9427!', afterPassword = 'Disposable-After-9427!';
    await request(`Users/${user.id}/Password`, { method: 'POST', body: { CurrentPw: '', NewPw: beforePassword, ResetPassword: false }, expected: 204 });
    const login = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'reset-session-before' }, body: { Username: user.name, Pw: beforePassword } })).data;
    const auth = { device: 'reset-session-before', token: login.accessToken };
    const seed = () => {
        const token = randomBytes(32).toString('base64url'), hash = createHash('sha256').update(token).digest('hex');
        // Synthetic issuance into this NEW fixture's own lifecycle database only.
        // Native factors are enrolled/verified exclusively through public Security APIs.
        const script = "import sqlite3,sys,time; c=sqlite3.connect('/fixture/account-hub.db',timeout=10); n=int(time.time()*1000); c.execute('INSERT INTO reset_tokens(TokenHash,JellyfinUserId,CreatedByUserId,CreatedAt,ExpiresAt) VALUES(?,?,?,?,?)',(sys.argv[1],sys.argv[2],'reset-session-fixture',n,n+300000)); c.commit(); c.close()";
        docker('run','--rm','--network=none','--read-only','--mount',`type=bind,source=${join(root,'config','plugins','configurations','AccountHub')},target=/fixture`,'python:alpine','python','-c',script,hash,user.id.replaceAll('-',''));
        return token;
    };
    const complete = (caller, token, expected = 403, flags = {}) => request('AccountHub/public/v1/resets/complete', { method: 'POST', auth: caller, body: { token, password: afterPassword, ...flags }, expected });
    const ready = (caller, token, expected = 403, flags = {}) => request('AccountHub/public/v1/resets/session', { method: 'POST', auth: caller, body: { token, ...flags }, expected });
    const valid = async token => assert.equal((await request('AccountHub/public/v1/resets/lookup', { method: 'POST', auth: null, body: { token } })).data.data.valid, true, 'Denied session checks must not consume recovery');
    const anonymous = seed(); await ready(null, anonymous, [401,403]); await complete(null, anonymous, [401,403]);
    const wrongAccount = seed();
    assert.equal((await ready(admin, wrongAccount)).data.error.code, 'reset_account_mismatch');
    assert.equal((await complete(admin, wrongAccount)).data.error.code, 'reset_account_mismatch');
    await request('Auth/Keys?app=ResetSessionChecks', { method: 'POST', expected: 204 });
    const key = (await request('Auth/Keys')).data.items.find(item => item.appName === 'ResetSessionChecks'); assert(key?.accessToken);
    const keyed = seed(); await ready({ token: key.accessToken }, keyed, [401,403]); await complete({ token: key.accessToken }, keyed, [401,403]);
    const unmarked = seed(), flags = { verified: true, twoFactorVerified: true };
    assert.equal((await ready(auth, unmarked, 403, flags)).data.error.code, 'reset_session_required');
    assert.equal((await complete(auth, unmarked, 403, flags)).data.error.code, 'reset_session_required');
    await valid(unmarked);
    const enrollment = (await request('TwoFactorAuth/Setup/Totp', { method: 'POST', auth, body: {} })).data;
    try {
        await request('TwoFactorAuth/Setup/Totp/Confirm', { method: 'POST', auth, body: { Code: totp(enrollment.secretKey) } });
        const signIn = async (device, password) => {
            const pending = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device }, body: { Username: user.name, Pw: password }, expected: 401 })).data;
            assert.equal(pending.twoFactorRequired, true); assert.equal(pending.accessToken, undefined);
            try {
                const denied = seed(); await ready({ device, token: pending.challengeToken }, denied, [401,403]); await complete({ device, token: pending.challengeToken }, denied, [401,403]);
                await wait(30000 - Date.now() % 30000 + 1000);
                const signedIn = (await request('TwoFactorAuth/Verify', { method: 'POST', auth: { device }, body: { ChallengeToken: pending.challengeToken, Method: 'totp', Code: totp(enrollment.secretKey), TrustDevice: false } })).data;
                assert(signedIn.accessToken, 'Completed native 2FA must provide a native session');
                return { device, token: signedIn.accessToken };
            } finally { pending.challengeToken = pending.challengePageUrl = pending.enrollmentPageUrl = null; }
        };
        const token = seed(), verified = await signIn('reset-session-verified', beforePassword);
        assert.equal((await ready(verified, token, 200)).data.data.ready, true, 'Readiness must read the running native plugin verdict');
        await request('Sessions/Logout', { method: 'POST', auth: verified, expected: 204 });
        await ready(verified, token, [401,403]); await complete(verified, token, [401,403]); await valid(token);
        const fresh = await signIn('reset-session-final', beforePassword);
        assert.equal((await ready(fresh, token, 200)).data.data.ready, true);
        await complete(fresh, token, 200); // Deliberately no code or stepUp object.
        await request('Users/Me', { auth: fresh, expected: [401,403] });
        await request('Users/Me', { auth, expected: [401,403] });
        const old = await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'reset-session-after' }, body: { Username: user.name, Pw: beforePassword }, expected: 401 });
        assert.notEqual(old.data.twoFactorRequired, true, 'The previous password must not get a native factor challenge');
        const after = await signIn('reset-session-after', afterPassword);
        assert.equal((await request('TwoFactorAuth/MyStatus', { auth: after })).data.totpEnabled, true, 'Reset preserves native factors');
        await ready(after, token, 400); await complete(after, token, 400);
        console.log('PASS installed reset reads the exact same-account native verified-session verdict with no fresh code; anonymous/API-key/wrong-account/unmarked/pending/revoked sessions denied, client flags ignored, readiness revocation rechecked, denied checks preserve tokens, success is one-use and revokes sessions while preserving native factors.');
    } finally { enrollment.secretKey = enrollment.manualEntryKey = enrollment.qrCodeBase64 = null; }
}
async function testLibraryAdditions() {
    assert(has('notifications'), '--library requires the Notifications owner');
    const notificationApi='Notifications/api/v1/';
    const media = join(root, 'media');
    for (const path of ['movies/Baseline', 'movies/Future', 'tv/Disposable Series/Season 01']) await mkdir(join(media, path), { recursive: true });
    const video = path => docker('exec', name, '/usr/lib/jellyfin-ffmpeg/ffmpeg', '-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i', 'color=c=black:s=64x64:r=1', '-t', '1', '-c:v', 'mpeg4', '-y', '/media/' + path);
    video('movies/Baseline/Baseline (2026).mp4');
    video('tv/Disposable Series/Season 01/Disposable Series S01E00.mp4');
    const options = { EnableRealtimeMonitor: false, AutomaticRefreshIntervalDays: 0, TypeOptions: ['Movie', 'Series', 'Season', 'Episode'].map(Type => ({ Type, MetadataFetchers: [], ImageFetchers: [], MetadataFetcherOrder: [], ImageFetcherOrder: [] })) };
    await request('Library/VirtualFolders?name=DisposableMovies&collectionType=movies&paths=%2Fmedia%2Fmovies', { method: 'POST', body: { LibraryOptions: options }, expected: 204 });
    await request('Library/VirtualFolders?name=DisposableTV&collectionType=tvshows&paths=%2Fmedia%2Ftv', { method: 'POST', body: { LibraryOptions: options }, expected: 204 });
    await request('Library/Refresh', { method: 'POST', expected: 204 });
    const mediaItems = async () => (await request('Items?Recursive=true&IncludeItemTypes=Movie,Episode')).data.items;
    await until(async () => (await mediaItems()).length === 2, 'initial synthetic-media scan');
    assert.equal((await request(notificationApi+'settings/notifications/library')).data.data.health.retained, 0, 'Disabled notifications must not retain media/audience details');
    const nativeFolders = (await request('Library/VirtualFolders')).data;
    // Other enabled acceptance flows may already own a separate library fixture.
    const libraries = nativeFolders.filter(folder => ['DisposableMovies', 'DisposableTV'].includes(folder.name)).map(folder => guid(folder.itemId)); assert.equal(libraries.length, 2);
    const password = 'Disposable-Library-Only-9714!';
    const createUser = async username => {
        const user = (await nativeFixtureUser({ Name: username })).data;
        await request(`Users/${user.id}/Password`, { method: 'POST', body: { CurrentPw: '', NewPw: password, ResetPassword: false }, expected: 204 });
        const login = (await request('Users/AuthenticateByName', { method: 'POST', auth: {}, body: { Username: username, Pw: password } })).data;
        return { id: user.id, token: login.accessToken, policy: user.policy };
    };
    const ordinary = await createUser('library-ordinary'), blocked = await createUser('library-blocked');
    let watchlisted, favourited;
    {
        // Seed native interest flags while capture is disabled, not in a race
        // with the 30-second addition publication window. No history is rewritten.
        const series = (await request('Items?Recursive=true&IncludeItemTypes=Series')).data.items.find(item => item.name === 'Disposable Series');
        assert(series, 'Synthetic baseline series must be available');
        watchlisted = await createUser('library-watchlisted'); favourited = await createUser('library-favorited');
        const liked = await request(`UserItems/${series.id}/Rating?likes=true`, { method: 'POST', auth: watchlisted });
        assert.equal(liked.data.likes, true); assert.equal(liked.data.isFavorite, false, 'Watchlist must not modify Favorites');
        const favorite = await request(`UserFavoriteItems/${series.id}`, { method: 'POST', auth: favourited });
        assert.equal(favorite.data.isFavorite, true); assert.notEqual(favorite.data.likes, true, 'Favorites must not modify the watchlist');
        for (const auth of [admin, ordinary, blocked]) await request(`UserFavoriteItems/${series.id}`, { method: 'POST', auth });
        for (const [auth, category, importance] of [[watchlisted, 'watchlisted', 'low'], [favourited, 'favourite', 'silent'], [admin, 'favourite', 'low'], [ordinary, 'favourite', 'low'], [blocked, 'favourite', 'low']])
            await request(notificationApi+'notifications/preferences/rule', { method:'PUT', auth, body:
                { source:'notifications', type:'category.library.'+category, channel:'in-app', enabled:true, importance }
            });
        await request(`Users/${blocked.id}/Policy`, { method: 'POST', body: { ...blocked.policy, EnableAllFolders: false, EnabledFolders: [] }, expected: 204 });
        const ownerSettings = (await request(notificationApi+'settings/notifications/library')).data.data;
        assert.deepEqual(ownerSettings.libraries.map(folder=>folder.id).sort(),nativeFolders.map(folder=>guid(folder.itemId)).sort(),'Library selector IDs must use the same canonical format as saved scope');
        const current=ownerSettings.settings;
        await request(notificationApi+'settings/notifications/library', { method: 'PUT', body: { ...current, enabled: true, libraryIds:libraries } });
        assert.deepEqual((await request(notificationApi+'settings/notifications/library')).data.data.settings.libraryIds.sort(),libraries.slice().sort());
        await request(notificationApi+'notifications/preferences/rule', { method: 'PUT', auth: ordinary, body: { source: 'notifications', type: 'library.episode.added', channel: 'in-app', enabled: false } });
    }
    if (has('discord')) {
        const config = (await request('DiscordBridge/admin/v1/settings')).data.data;
        assert.equal(config.libraryFolders.length, nativeFolders.length, 'Bridge must discover every native library ID');
        await request('DiscordBridge/admin/v1/settings', { method: 'PUT', body: { revision: config.revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', ...(liveDiscord ? { token: botToken } : {}), settings: { ...config.settings, ...(liveDiscord ? { enabled: true, guildId } : {}), libraryAnnouncementsEnabled: true, libraryDisclosureAcknowledged: true, allowedChannelIds: [liveDiscord ? channelId : '1234567890'], libraryChannelIds: [liveDiscord ? channelId : '1234567890'], libraryIds: libraries } } });
        if (liveDiscord) {
            const channel = await discordApi('channels/' + channelId); assert.equal(channel.guild_id, guildId, 'Test channel must belong to the selected guild');
            await until(async () => { const state = (await request('DiscordBridge/admin/v1/settings')).data.data; return state.connected && state.state === 'connected'; }, 'live gateway and guild command registration');
            const bot = await discordApi('users/@me');
            const commands = await discordApi(`applications/${bot.id}/guilds/${guildId}/commands`);
            for (const name of ['help', 'link', 'unlink', 'reset', 'status', 'invite', 'watchparty']) assert(commands.some(command => command.name === name), 'Expected guild command missing');
            console.log('PASS real bot gateway connection, guild/channel scope and slash-command registration.');
        }
    }
    const inbox = async auth => (await request(notificationApi+'notifications?limit=100', { auth })).data.data.notifications.filter(row => row.event.type.startsWith('library.'));
    assert.equal((await inbox(admin)).length, 0, 'Enabling must not backfill existing media');
    await wait(1100);
    liveStage = 'new-media-scan';
    video('movies/Future/Future (2026).mp4'); video('tv/Disposable Series/Season 01/Disposable Series S01E01.mp4');
    await request('Library/Refresh', { method: 'POST', expected: 204 });
    await until(async () => (await mediaItems()).length === 4, 'new episode and movie scan');
    const movie = (await mediaItems()).find(item => item.name === 'Future');
    assert(movie, 'Synthetic new movie must be available');
    // ItemAdded waits for the native scan to settle before freezing interests.
    for (const auth of [admin, ordinary]) await request(`UserFavoriteItems/${movie.id}`, { method: 'POST', auth });
    {
        liveStage = 'inbox-permissions';
        await until(async () => (await inbox(admin)).length === 2, 'permission-aware episode/movie inbox notifications');
        assert.deepEqual((await inbox(admin)).map(row => row.event.type).sort(), ['library.episode.added', 'library.movie.added']);
        assert.equal((await inbox(ordinary)).length, 1, 'Episode-specific personal mute must not mute movies');
        assert.equal((await inbox(blocked)).length, 0, 'Inaccessible library metadata must not enter another user inbox');
        for (const [auth, category, importance] of [[watchlisted, 'watchlisted', 'low'], [favourited, 'favourite', 'silent']]) {
            const rows = await inbox(auth); assert.equal(rows.length, 1, 'Interest-only preferences must exclude unrelated new movies');
            assert.equal(rows[0].event.type, 'library.episode.added'); assert.equal(rows[0].event.importance, importance);
            assert.equal(rows[0].event.metadata.libraryCategories, 'all,' + category, 'Only the recipient\'s own native interest belongs in the notice');
        }
        if(!liveDiscord){
            const catalog=async()=>(await request(notificationApi+'settings/notifications/types')).data.data.catalogs.find(value=>value.source==='notifications');
            const before=await catalog();assert.equal(before.grouping.metadataKey,'groupId');
            const rows=await inbox(admin);assert.equal(rows.length,2);
            for(const row of rows){assert.match(row.event.group?.key||'',/^[a-f0-9]{64}$/i);assert.equal(row.event.group.source,'notifications');assert(row.event.group.label);}
            assert.notEqual(rows[0].event.group.key,rows[1].event.group.key,'A show and unrelated movie must not share a group');
            const setDefault=async enabled=>request(notificationApi+'settings/notifications/grouping',{method:'PUT',body:{source:'notifications',revision:(await catalog()).revision,enabled}});
            const personal=enabled=>request(notificationApi+'notifications/grouping',{method:'PUT',body:{source:'notifications',enabled}});
            await setDefault(false);assert((await inbox(admin)).every(row=>!row.event.group));assert((await inbox(watchlisted)).every(row=>!row.event.group));
            await request(notificationApi+'settings/notifications/grouping',{method:'PUT',body:{source:'notifications',revision:before.revision,enabled:true},expected:409});
            await personal(true);assert((await inbox(admin)).every(row=>row.event.group));assert((await inbox(watchlisted)).every(row=>!row.event.group),'One user override must not change another recipient');
            await personal(null);assert((await inbox(admin)).every(row=>!row.event.group));
            await setDefault(true);await personal(false);assert((await inbox(admin)).every(row=>!row.event.group));assert((await inbox(watchlisted)).every(row=>row.event.group));
            await personal(null);assert((await inbox(admin)).every(row=>row.event.group));
            console.log('PASS real native-library grouping identities, revisioned plugin defaults and per-user inherit/on/off isolation without delivery-preference changes or notification replay.');
        }
        await request(`Users/${ordinary.id}/Policy`, { method: 'POST', body: { ...ordinary.policy, EnableAllFolders: false, EnabledFolders: [] }, expected: 204 });
        assert.equal((await inbox(ordinary)).length, 0, 'Permission revocation must hide queued/stored media details');
        assert.equal((await request(notificationApi+'notifications/unread-count', { auth: ordinary })).data.data.count, 0);
    }
    liveStage = 'discord-queue-completion';
    if (has('discord')) await until(async () => { const health = (await request('DiscordBridge/admin/v1/settings')).data.data.libraryHealth; return health.retained === 2 && health.pending === (liveDiscord ? 0 : 2) && health.uncertainDiscord === 0; }, 'exactly one durable Discord announcement per new item');
    let liveAfter;
    const announcementTitles = ['New episode available', 'New movie available'];
    const matchesAnnouncement = (message, botId, title) =>
        message.author.id === botId && message.embeds?.[0]?.title === title &&
        /Disposable Series|Future/.test(message.embeds[0].description || '');
    if (liveDiscord) {
        liveStage = 'discord-message-verification';
        // Only inspect messages created during this test by this bot. Never print channel history.
        liveAfter = ((BigInt(liveStarted) - 1420070400000n) << 22n).toString();
        const bot = await discordApi('users/@me');
        let messages = [];
        // Queue completion and Discord's history read may become visible at different times.
        // Retry only read-side verification, never a message send or uncertain delivery.
        liveStage = 'card-history-visibility';
        await until(async () => {
            messages = await discordApi(`channels/${channelId}/messages?after=${liveAfter}&limit=100`);
            return announcementTitles.every(title => messages.some(message => matchesAnnouncement(message, bot.id, title)));
        }, 'Discord card history visibility', 20);
        for (const title of announcementTitles) {
            const matches = messages.filter(message => matchesAnnouncement(message, bot.id, title));
            liveStage = 'card-match-count';
            console.log('Sanitized card match count:', matches.length);
            assert.equal(matches.length, 1, 'Expected one real synthetic-media announcement per kind');
            liveMessages.push(matches[0].id);
            assert.equal(matches[0].content, '', 'The embed supplies the complete announcement');
            assert.equal(matches[0].mention_everyone, false);
            const card = matches[0].embeds[0];
            for (const key of ['author', 'footer', 'url', 'image', 'thumbnail']) { liveStage = 'card-prohibited-' + key; assert(!card[key], 'Text-only announcements must not disclose identity, links or images'); }
            assert.equal(matches[0].attachments.length, 0, 'Artwork requires separate opt-in');
            assert.equal(card.color, title.includes('episode') ? 0x5865F2 : 0x248046);
            assert.equal(card.fields?.length || 0, 0);
            liveStage = 'card-user-mentions';
            assert.equal(matches[0].mentions.length, 0, 'No user mentions are allowed');
            liveStage = 'card-identity-exclusion';
            for (const id of [ordinary.id, blocked.id, watchlisted?.id, favourited?.id, ...libraries].filter(Boolean)) assert(!JSON.stringify(card).includes(id), 'No audience or library identities are allowed in shared cards');
        }
        console.log('PASS real installed-plugin Discord episode/movie cards, one per kind, media-only fields, no identities/URLs/images or user/everyone mentions.');
        if(has('notifications')){
            liveStage='notifications-through-bridge';
            const settingsPath=notificationApi+'settings/notifications',before=(await request(settingsPath)).data.data;
            const route={id:randomUUID(),source:'account-hub',type:'notifications.test',channel:'discord',destination:channelId,adminOnly:true,directMessage:false,allowPrivate:false,allowHttp:false};
            await request(settingsPath,{method:'PUT',body:{...before,routes:[...before.routes,route]}});
            try{
                const prior=new Set(messages.map(message=>message.id));
                const catalogs=(await request(settingsPath+'/types')).data.data.catalogs;
                const definition=catalogs.find(catalog=>catalog.source==='account-hub')?.types.find(type=>type.type==='*');
                const sharedText=definition?definition.name+' — '+definition.trigger+'. Open Jellyfin to review.':'A plugin reported an update. Open Jellyfin to review.';
                await request(settingsPath+'/test',{method:'POST',body:{}});
                let delivered;
                await until(async()=>{const current=await discordApi(`channels/${channelId}/messages?after=${liveAfter}&limit=100`);delivered=current.filter(message=>!prior.has(message.id)&&message.author.id===bot.id&&message.content===sharedText);return delivered.length>0;},'Notifications delivery through shared Bridge',30);
                for(const message of delivered)liveMessages.push(message.id);
                assert.equal(delivered.length,1);assert.equal(delivered[0].mention_everyone,false);assert.equal(delivered[0].mentions.length,0);
                console.log('PASS real Notifications → Discord Bridge approved-channel delivery with generic privacy-safe summary and no mentions.');
            }finally{const current=(await request(settingsPath)).data.data;await request(settingsPath,{method:'PUT',body:{...current,routes:current.routes.filter(value=>value.id!==route.id)}});}
        }
    }
    await request('Library/Refresh', { method: 'POST', expected: 204 }); await wait(10000);
    assert.equal((await inbox(admin)).length, 2, 'Rescanning must not duplicate inbox notices');
    if (has('discord')) assert.equal((await request('DiscordBridge/admin/v1/settings')).data.data.libraryHealth.retained, 2, 'Hub plus Bridge must not duplicate announcement intake');
    if (liveDiscord) {
        const bot = await discordApi('users/@me');
        const messages = await discordApi(`channels/${channelId}/messages?after=${liveAfter}&limit=100`);
        assert.equal(messages.filter(message => announcementTitles.some(title => matchesAnnouncement(message, bot.id, title))).length, 2, 'Rescan must not duplicate real Discord messages');
    }
    console.log('PASS synthetic episode/movie additions: explicit interests, no backfill, native-library discovery, current access, permission revocation and rescan deduplication.' +
        (has('discord') ? ' One durable Bridge intake per item.' : ' No Bridge installed.') +
        (has('hub') ? '' : ' Standalone observer without Hub.'));
    if (has('discord') && !liveDiscord) console.log('NOTE Discord external delivery not tested: no disposable bot credentials configured.');
}
async function invitationLinkNotice(inviteId, auth = admin, previousNotice = null) {
    let notice;
    await until(async () => {
        const inbox = (await request('Notifications/api/v1/notifications', { auth })).data.data.notifications;
        notice = inbox.find(row => row.event?.type === 'account.invite.link' && row.event.correlationId === inviteId &&
            row.event.eventId !== previousNotice && row.event.commands?.some(command => command.id === 'reveal'));
        return notice;
    }, 'requester signup link notification', 90);
    assert.equal(notice.event.link ?? null, null, 'A stored notice must not contain a signup link');
    assert(!JSON.stringify(notice).includes('#token='));
    return notice;
}
const viewInvitationLink = (notice, auth = admin, expected = 200, notificationId = notice.id) =>
    request(`AccountHub/api/v1/self/invites/inbox/${notice.event.eventId}/view`, { method: 'POST', auth, expected, body: { notificationId } });

async function testV1Flows(person) {
    const send = async (route, payload, stable) => {
        const revision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
        const body = stable || { commandId: randomUUID(), revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', payload };
        return { reply: await request('AccountHub/api/v1/group-policy/commands/' + route, { method: 'POST', body }), body };
    };
    const groupId = randomUUID();
    const people=(await request('AccountHub/api/v1/users?skip=0&limit=100')).data.data.items;
    assert.equal(people.find(user=>guid(user.id)===guid(person.id)).discordLinked,false);
    await request('AccountHub/api/v1/commands/user.discord.unlink',{method:'POST',body:{commandId:randomUUID(),revision:(await request('AccountHub/api/v1/workspace')).data.data.revision,confirmation:'CONFIRM ACCOUNT HUB CHANGE',payload:{userId:person.id}}});
    const copiedGroupId=randomUUID();
    const copyPayload = { id: copiedGroupId, sourceUserId: guid(person.id).replaceAll('-', ''), name: 'Copied native access' };
    const copyRevision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
    await request('AccountHub/api/v1/group-policy/commands/group.copy-user', { method: 'POST', expected: 400, body: {
        commandId: randomUUID(), revision: copyRevision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE',
        payload: { ...copyPayload, sourceUserId: 'invalid-native-id' }
    } });
    assert.equal((await request('AccountHub/api/v1/workspace')).data.data.revision, copyRevision, 'Invalid copy input must not claim a command');
    await send('group.copy-user', copyPayload);
    await request('AccountHub/api/v1/invite-defaults',{auth:null,expected:[401,403]});
    let defaultsRevision=(await request('AccountHub/api/v1/workspace')).data.data.revision;
    await request('AccountHub/api/v1/invite-defaults',{method:'POST',body:{commandId:randomUUID(),revision:defaultsRevision,confirmation:'CONFIRM ACCOUNT HUB CHANGE',settings:{defaultGroupId:copiedGroupId,discordCreationEnabled:false,allowedCreators:[person.id],discordExpiryMinutes:60,dailyLimit:5}}});
    const inviteDefaults=(await request('AccountHub/api/v1/invite-defaults')).data.data;
    assert.equal(guid(inviteDefaults.defaultGroupId),guid(copiedGroupId));assert.equal(inviteDefaults.discordCreationEnabled,false);
    assert.deepEqual(inviteDefaults.allowedCreators.map(guid),[guid(person.id)]);
    const copiedGroups=(await request('AccountHub/api/v1/group-policy/groups?skip=0&limit=100')).data.data.items;
    const copied=copiedGroups.find(group=>guid(group.id)===guid(copiedGroupId));assert(copied);assert(!Object.hasOwn(JSON.parse(copied.policyJson),'IsAdministrator'),'Templates must not copy administrator privileges');
    await request('AccountHub/api/v1/invite-defaults',{method:'POST',body:{commandId:randomUUID(),revision:(await request('AccountHub/api/v1/workspace')).data.data.revision,confirmation:'CONFIRM ACCOUNT HUB CHANGE',settings:{allowedCreators:['not-a-native-id']}},expected:400});
    const defaultInvite=(await request('AccountHub/api/v1/invites',{method:'POST',body:{commandId:randomUUID(),revision:(await request('AccountHub/api/v1/workspace')).data.data.revision,confirmation:'CONFIRM ACCOUNT HUB CHANGE',note:'Default template fixture'}})).data.data;
    const defaultDetail=(await request('AccountHub/api/v1/invites/'+defaultInvite.id)).data.data;
    assert.equal(guid(defaultDetail.groupId),guid(copiedGroupId));assert.equal(defaultDetail.status,'pending_approval','Selecting a default template must not bypass approval');
    console.log('PASS native permission-template copying, persisted default invite template and administrator-only Discord invitation delegation settings.');
    const ratingBeforeGroup = (await request(`Users/${person.id}`)).data.policy;
    const saved = await send('group.save', { id: groupId, groupRevision: 0, name: 'V1 disposable group', description: 'Generated fixture only', managedFields: { EnableMediaPlayback: true, EnableContentDownloading: false, MaxActiveSessions: 3, MaxParentalRating: 17, MaxParentalSubRating: 2 } });
    const groupRevision = saved.reply.data.data.revision;
    await send('assign', { userId: guid(person.id), assignmentRevision: 0, groupId, groupRevision, overrides: {} });
    let preview = (await request('AccountHub/api/v1/group-policy/preview', { method: 'POST', body: { targets: [{ userId: guid(person.id), revision: 0 }], mode: 'apply' } })).data.data;
    const targets = preview.map(view => ({ userId: view.userId, revision: view.revision, groupRevision: view.groupRevision }));
    const applied = await send('apply', { targets });
    await send('apply', null, applied.body);
    assert.equal((await request(`Users/${person.id}`)).data.policy.maxActiveSessions, 3);
    const groupAppliedPolicy = (await request(`Users/${person.id}`)).data.policy;
    assert.equal(groupAppliedPolicy.maxParentalRating, 17); assert.equal(groupAppliedPolicy.maxParentalSubRating, 2);
    let native = (await request(`Users/${person.id}`)).data;
    await request(`Users/${person.id}/Policy`, { method: 'POST', body: { ...native.policy, maxActiveSessions: 7 }, expected: 204 });
    const drift = (await request(`AccountHub/api/v1/group-policy/users/${guid(person.id)}/drift`)).data.data;
    assert(drift.changedFields.includes('MaxActiveSessions'), 'Native changes must appear as drift');
    assert.equal((await request(`Users/${person.id}`)).data.policy.maxActiveSessions, 7, 'Observing drift must not silently reconcile');
    preview = (await request('AccountHub/api/v1/group-policy/preview', { method: 'POST', body: { targets, mode: 'reset' } })).data.data;
    await send('reset', { targets: preview.map(view => ({ userId: view.userId, revision: view.revision, groupRevision: view.groupRevision })) });
    assert.equal((await request(`AccountHub/api/v1/group-policy/users/${guid(person.id)}/drift`)).data.data.groupId, null);
    const groupResetPolicy = (await request(`Users/${person.id}`)).data.policy;
    assert.equal(groupResetPolicy.maxParentalRating, ratingBeforeGroup.maxParentalRating);
    assert.equal(groupResetPolicy.maxParentalSubRating, ratingBeforeGroup.maxParentalSubRating);
    const revision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
    const created = (await request('AccountHub/api/v1/invites', { method: 'POST', body: { commandId: randomUUID(), revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', expiresInMinutes: 30, maxUses: 1, groupId, note: 'Disposable v1 onboarding' } })).data.data;
    const approval = { commandId: randomUUID(), revision: (await request('AccountHub/api/v1/workspace')).data.data.revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE' };
    const issued = (await request(`AccountHub/api/v1/invites/${created.id}/approve`, { method: 'POST', body: approval })).data.data;
    assert.equal(issued.oneTimeLink, null, 'Approval must never disclose the credential');
    assert.equal(issued.result.linkInNotifications, true);
    const repeated = (await request(`AccountHub/api/v1/invites/${created.id}/approve`, { method: 'POST', body: approval })).data.data;
    assert(!repeated.oneTimeLink, 'Completed approval retries must never disclose credentials again');
    if (!has('notifications')) {
        console.log('BLOCKED installed v1 invitation redemption and mixed native/Hub races: requester link delivery requires Notifications.');
        return;
    }
    const notice = await invitationLinkNotice(created.id);
    const token = new URL((await viewInvitationLink(notice)).data.data.oneTimeLink, base).hash.slice('#token='.length);
    assert(/^[A-Za-z0-9_-]{43}$/.test(token), 'The requester can view one valid link from Notifications');
    await viewInvitationLink(notice, admin, 404);
    const claimId = randomUUID(), username = 'v1-invited-' + randomUUID().slice(0, 8), password = 'Disposable-V1-Only-9714!';
    const redeemed = await request('AccountHub/public/v1/invites/redeem', { method: 'POST', auth: null, body: { token, claimId, username, password } });
    assert.equal(redeemed.data.data.status, 'completed', 'Native invite saga must finish, not return fake success');
    await request('AccountHub/public/v1/invites/redeem', { method: 'POST', auth: null, body: { token, claimId, username, password: 'Must-not-replace-the-password!' } });
    const login = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'v1-invite-test' }, body: { Username: username, Pw: password } })).data;
    await request('AccountHub/api/v1/invite-defaults',{auth:{token:login.accessToken},expected:403});
    assert(login.accessToken, 'Redeeming user must be able to sign in with only their chosen password');
    assert(!login.user.policy.isAdministrator && !login.user.policy.isDisabled && login.user.policy.isHidden, 'New accounts must be enabled non-admins hidden from public login tiles');
    assert.equal(login.user.policy.maxActiveSessions, 3);
    assert.equal(login.user.policy.maxParentalRating, 17); assert.equal(login.user.policy.maxParentalSubRating, 2);
    assert(!(await request('Users/Public', { auth: null })).data.some(user => user.name === username), 'Invite onboarding must not publish the new username');
    assert.equal((await request(`AccountHub/api/v1/group-policy/users/${guid(login.user.id)}/drift`)).data.data.groupId, groupId);
    const detail = await request(`AccountHub/api/v1/invites/${created.id}`);
    assert.equal(detail.data.data.completedUses, 1); assert.equal(detail.data.data.reservedUses, 1);
    assert(!detail.text.includes(token), 'Administrator history must not return invite credentials');
    const reconcilePath = `AccountHub/api/v1/invite-reservations/${detail.data.data.reservations[0].id}/reconcile`;
    const reconcile = { commandId: randomUUID(), revision: (await request('AccountHub/api/v1/workspace')).data.data.revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE' };
    assert.equal((await request(reconcilePath, { method: 'POST', body: reconcile })).data.data.status, 'completed');
    assert.equal((await request(reconcilePath, { method: 'POST', body: reconcile })).data.data.status, 'completed', 'Reconciliation retries must return their durable result');
    await request('AccountHub/public/v1/invites/redeem', { method: 'POST', auth: null, body: { token, claimId: randomUUID(), username: 'must-not-create', password }, expected: 400 });
    if (databaseSafety) {
        const createBody = { commandId: randomUUID(), revision: (await request('AccountHub/api/v1/workspace')).data.data.revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', expiresInMinutes: 30, maxUses: 3, groupId };
        const concurrentInvite = (await request('AccountHub/api/v1/invites', { method: 'POST', body: createBody })).data.data;
        const approved = (await request(`AccountHub/api/v1/invites/${concurrentInvite.id}/approve`, { method: 'POST', body: { commandId: randomUUID(), revision: (await request('AccountHub/api/v1/workspace')).data.data.revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE' } })).data.data;
        assert.equal(approved.oneTimeLink, null);
        const concurrentNotice = await invitationLinkNotice(concurrentInvite.id);
        const concurrentToken = new URL((await viewInvitationLink(concurrentNotice)).data.data.oneTimeLink, base).hash.slice('#token='.length);
        const suffix = randomUUID().slice(0, 8);
        const native = (username, options = {}) => request('Users/New', { method: 'POST', body: { Name: username, Password: password }, ...options });
        const invite = (username, expected = 200) => request('AccountHub/public/v1/invites/redeem', { method: 'POST', auth: null, body: { token: concurrentToken, claimId: randomUUID(), username, password }, expected });
        const races = testResults();
        await races.run('native route retains authorization and the old override is gone', async () => {
            await native('unadmitted-' + suffix, { auth: null, expected: [401, 403] });
            await request('AccountHub/api/v1/user-creation/native-override', { method: 'POST', body: {}, expected: 404 });
            await request('UserManager/api/admin/users', { method: 'POST', body: {}, expected: 404 });
        });
        await races.run('different names through both admission paths', async () => {
            const names = ['native-one-', 'native-two-', 'invite-one-', 'invite-two-'].map(p => p + suffix);
            const results = await Promise.all([native(names[0]), native(names[1]), invite(names[2]), invite(names[3])]);
            assert.equal(results[0].data.name, names[0]); assert.equal(results[1].data.name, names[1]);
            const users = (await request('Users')).data.filter(u => names.includes(u.name));
            assert.equal(new Set(users.map(u => u.id)).size, names.length);
            assert(users.filter(u => u.name.startsWith('invite-')).every(u => u.policy.isHidden && !u.policy.isAdministrator));
        });
        for (const withInvite of [false, true]) {
            await races.run(withInvite ? 'same name across native and Hub' : 'same name across native requests', async () => {
                const username = (withInvite ? 'mixed-same-' : 'native-same-') + suffix;
                const replies = await Promise.all([
                    native(username, { expected: null }),
                    withInvite ? invite(username.toUpperCase(), null) : native(username.toUpperCase(), { expected: null })
                ]);
                assert.equal(replies.filter(r => r.status === 200).length, 1, 'Exactly one same-name create must succeed');
                assert(replies.some(r => [400, 409].includes(r.status)), 'Duplicate must return a conflict or validation error');
                assert.equal((await request('Users')).data.filter(u => u.name.toLowerCase() === username).length, 1);
            });
        }
        races.finish();
        console.log('PASS concurrent distinct and same-name native/native and native/Hub creation; internal ID uniqueness is checked after restart.');
    }
    console.log('PASS installed v1 groups/assignment, explicit apply/retry, native drift/reset, approval-only invite issuance, one-time readback, native password saga, hidden non-admin creation, primary group and slot deduplication.');
}
const liveStarted = Date.now();
let rootCreated = false,linkFactor;
try {
    // Refuse to reuse any existing directory, even one from an earlier test.
    await mkdir(dirname(root), { recursive: true });
    await mkdir(root, { recursive: false });
    rootCreated = true;
    await writeFile(join(root, 'targets.json'), await readFile(process.env.SUITE_TEST_TARGETS));
    await mkdir(join(root, 'config', 'config'), { recursive: true }); await mkdir(join(root, 'cache')); if (libraryFixture) await mkdir(join(root, 'media'));
    const manifest = JSON.parse(await readFile(join(packages, 'manifest.json'), 'utf8'));
    if (manager) assert.deepEqual(manifest.map(item=>item.guid), ['280b0e25-bd86-4b8e-bd44-5d78ef04547d']);
    assert(Array.isArray(manifest) && manifest.length >= 1 && manifest.length <= Object.keys(pluginNames).length, 'Expected selected-plugin or aggregate package catalog');
    assert.equal(new Set(manifest.map(plugin=>plugin.name)).size,manifest.length,'Duplicate plugin package');
    assert(manifest.every(plugin=>Object.values(pluginNames).includes(plugin.name)),'Unknown plugin package');
    for(const key of selected)assert(manifest.some(plugin=>plugin.name===pluginNames[key]),'Selected plugin package missing: '+key);
    const packageRuntime = platform === 'linux/arm64' ? 'linux-arm64' : 'linux-x64';
    assert(manifest.every(plugin => new URL(plugin.versions[0].sourceUrl).pathname.endsWith('-' + packageRuntime + '.zip')), 'Packages must match the actual server architecture');
    const pluginRoot = join(root, 'config', 'plugins');
    // Keep the staging parent owned by the fixture runner on Linux. Otherwise
    // Docker creates it as root and the stopped-server fault injection fails.
    if (subset) await mkdir(join(pluginRoot, 'configurations'), { recursive: true });
    const previous = [];
    const candidateFolder = manager ? `Jellyfin Manager_${manifest[0].versions[0].version}` : null;
    if (manager) assert.match(candidateFolder, /^Jellyfin Manager_\d+\.\d+\.\d+\.\d+$/);
    if (upgrade) {
        const packages131 = {
            AccountHub:'1b3a004ff47ead463d47cf2ac742d877e6fc28502921ac4a81353287f4e550f5',
            DeletionQueue:'40c54bd29a250b83ebefb842c19b8375df709bb280cac3ce4df06e75d12907f8',
            DiscordBridge:'3091d60ada41ceb377b48917ad150e94c9b7ceb48a33537a2d680c6181316773',
            Notifications:'f264d5ff935a902ef9f97fa7d5f6e8fffba44a8416a2c7938db6c541dc8f878d',
            PrivateSyncPlay:'1a145b46a3921bd545929d6fbbc48856228b2ff7a1fbe0e0db79c0c6ba7cdc6d'
        };
        const baseline = from32 ? { JellyfinManager:'405ab2115e15369542447a3c4c895ed62886d13064f7b27b9a0e8e61da909c7e' }
            : from31 ? { JellyfinManager:'e53884f65c36ab9076b53d39837a7ecd50e914793ddcf6d5be16e708182db3e6' }
            : unifiedUpgrade ? { JellyfinManager:'2e4ffca2d729633cbb949f280e5a2d8077b6e5eab2e3daec412fe21e05f1e949' } : packages131;
        for (const [asset, digest] of Object.entries(baseline)) {
            if (subset && subset !== asset) continue;
            const zip = resolve(upgrade, `${asset}-${baselineVersion}-linux-x64.zip`);
            assert((await stat(zip)).size < 256*1024*1024);
            assert.equal(createHash('sha256').update(await readFile(zip)).digest('hex'),digest);
            previous.push(asset);
            run(process.env.PWSH || 'pwsh', ['-NoProfile','-CommandWithArgs','[IO.Compression.ZipFile]::ExtractToDirectory($args[0],$args[1])',zip,join(pluginRoot,asset)]);
        }
    }
    for (const plugin of manifest.filter(item => selected.some(key => pluginNames[key] === item.name))) {
        assert.equal(plugin.versions[0].targetAbi, target.abi, 'Package must be built against this run\'s latest Jellyfin SDK');
        const zip = join(packages, new URL(plugin.versions[0].sourceUrl).pathname.split('/').at(-1));
        await verifyFixturePackage(zip,plugin.versions[0].checksum);
        const destination = upgrade ? join(root,'candidate') : join(pluginRoot, plugin.name + '_' + plugin.versions[0].version);
        run(process.env.PWSH || 'pwsh', ['-NoProfile', '-CommandWithArgs', '[IO.Compression.ZipFile]::ExtractToDirectory($args[0],$args[1])', zip, destination]);
    }
    if (option('security')) {
        const zip = option('security') === 'latest' ? await downloadSecurity(targets.security, join(root, 'security-latest.zip')) : resolve(option('security'));
        assert.equal(createHash('sha256').update(await readFile(zip)).digest('hex'), targets.security.sha256, 'Security fixture must match the latest release discovered for this run');
        targets.security.assetAssemblyVersion = run(process.env.PWSH || 'pwsh', ['-NoProfile', '-File', resolve('scripts/read-security-version.ps1'), '-ZipPath', zip, '-Sha256', targets.security.sha256]);
        const evidence = JSON.parse(await readFile(join(root, 'targets.json'), 'utf8'));
        evidence.targets.security = targets.security;
        await writeFile(join(root, 'targets.json'), JSON.stringify(evidence, null, 2));
        run(process.env.PWSH || 'pwsh', ['-NoProfile', '-CommandWithArgs', '[IO.Compression.ZipFile]::ExtractToDirectory($args[0],$args[1])', zip, join(root, 'config', 'plugins', 'JellyfinSecurity_' + targets.security.version)]);
    }
    // cloudflared reaches this fixture only over its shared loopback namespace.
    // Let native Jellyfin honor that exact proxy's HTTPS forwarding information;
    // otherwise strict same-origin POST authorization correctly rejects HTTPS
    // browser requests seen as backend HTTP. Never trust arbitrary proxy ranges.
    const trustedTunnelProxy=discordTunnel?'<KnownProxies><string>127.0.0.1</string></KnownProxies>':'';
    await writeFile(join(root, 'config', 'config', 'network.xml'), '<?xml version="1.0"?><NetworkConfiguration><BaseUrl>/suite</BaseUrl><EnableIPv4>true</EnableIPv4><EnableIPv6>false</EnableIPv6><EnableRemoteAccess>true</EnableRemoteAccess><InternalHttpPort>8096</InternalHttpPort>'+trustedTunnelProxy+'</NetworkConfiguration>');
    docker('run', '-d', '--platform', platform, '--name', name, '-p', '127.0.0.1::8096', '-v', `${join(root, 'config')}:/config`, '-v', `${join(root, 'cache')}:/cache`, ...(libraryFixture ? ['-v', `${join(root, 'media')}:/media`] : []), target.image); started = true;
    if (platform === 'linux/arm64') assert.equal(docker('exec', name, 'uname', '-m'), 'aarch64', 'ARM fixture must execute the ARM server image, not just ARM-named plugin ZIPs');
    base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
    let ready = false;
    for (let i = 0; i < (platform === 'linux/arm64' ? 300 : 90); i++) { try { if ((await request('Startup/Configuration', { auth: null, expected: null })).status === 200) { ready = true; break; } } catch {} await wait(1000); }
    assert(ready, 'Jellyfin startup timed out');
    assertRuntimeVersion((await request('System/Info/Public', { auth: null })).data.version, target.version, 'Jellyfin');
    const password = interactiveDiscord?'Disposable-Admin-'+randomBytes(24).toString('base64url')+'!':'Disposable-Only-Suite-9714!';
    await request('Startup/Configuration', { method: 'POST', auth: null, body: { UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' }, expected: 204 });
    await request('Startup/User', { auth: null });
    await request('Startup/User', { method: 'POST', auth: null, body: { Name: 'suite-admin', Password: password }, expected: 204 });
    await request('Startup/RemoteAccess', { method: 'POST', auth: null, body: { EnableRemoteAccess: true, EnableAutomaticPortMapping: false }, expected: 204 });
    await request('Startup/Complete', { method: 'POST', auth: null, expected: 204 });
    const login = await request('Users/AuthenticateByName', { method: 'POST', auth: {}, body: { Username: 'suite-admin', Pw: password } }); admin = { token: login.data.accessToken };
    if (subset) await partialReplacement();
    else await installedScenarios();

    async function partialReplacement() {
        const routes = {
            AccountHub:'AccountHub/api/v1/workspace', Notifications:'Notifications/api/v1/notifications',
            DeletionQueue:'DeletionQueue/admin/status', PrivateSyncPlay:'PrivateSyncPlay/admin/account-hub/v1/settings',
            DiscordBridge:'DiscordBridge/admin/v1/settings'
        };
        await request(routes[subset]);
        docker('stop','--time=30',name);
        await rename(join(pluginRoot,subset),join(root,'previous-'+subset));
        await rename(join(root,'candidate'),join(pluginRoot,candidateFolder));
        const config = join(pluginRoot,'configurations','JellyfinManager');
        await mkdir(config+'.new');
        await writeFile(join(config+'.new','modules.json'), '{"Version":');
        for (const stage of ['interrupted setup','restart','unsupported revision']) {
            if (stage === 'unsupported revision') await writeFile(join(config,'modules.json'),
                JSON.stringify({Version:2,Accounts:true,Notifications:true,Requests:true,Parties:true,Discord:true}));
            docker('start',name);
            base=`http://127.0.0.1:${docker('port',name,'8096/tcp').split(':').at(-1)}/suite`;
            await until(async()=>{try{return (await request('Plugins',{expected:null})).status===200;}catch{return false;}},stage,90);
            assert((await request('Plugins')).data.some(p=>p.name==='Jellyfin Manager' && p.status==='Active'));
            for(const [asset,path] of Object.entries(routes))
                await request(path,{expected:stage !== 'unsupported revision' && subset === asset ? 200 : 404});
            if(stage !== 'unsupported revision' && subset === 'DeletionQueue') {
                const dependencies=(await request('DeletionQueue/admin/dependencies')).data.data.items;
                for(const id of ['account-hub','discord']) assert.equal(dependencies.find(item=>item.id===id).available,false);
            }
            docker('stop','--time=30',name);
            const selection=JSON.parse(await readFile(join(config,'modules.json'),'utf8'));
            if(stage === 'unsupported revision') assert.equal(selection.Version,2);
            else assert.deepEqual(selection,{Version:1,Accounts:subset==='AccountHub',Notifications:false,Requests:subset==='DeletionQueue',Parties:false,Discord:false});
        }
        console.log('PASS partial published replacement:',subset,'interruption, disabled routes, restart and future revision containment.');
    }
    async function installedScenarios() {
    if (upgrade) {
        const baselinePlugins = (await request('Plugins')).data;
        const installed = baselinePlugins.filter(p=>p.status==='Active');
        if (unifiedUpgrade) assert(installed.some(p=>p.name==='Jellyfin Manager' && p.version===baselineVersion));
        else assert.equal(installed.filter(p=>p.version==='1.3.1.0').length,5, JSON.stringify(baselinePlugins.map(({name,version,status})=>({name,version,status}))));
        const partyPath='PrivateSyncPlay/admin/account-hub/v1/settings';
        const original=(await request(partyPath)).data.data;
        await request(partyPath,{method:'PUT',body:{revision:original.revision,commandId:randomUUID(),settings:{
            hubIntegrationEnabled:true,publishAudit:true,notificationMode:'Hub',nativeNotifications:false
        }}});
        const party=(await request(partyPath)).data.data;
        assert.equal(party.settings.nativeNotifications,false);
        await request('Notifications/api/v1/settings/notifications/test',{method:'POST'});
        const notice=(await request('Notifications/api/v1/notifications')).data.data.notifications[0].id;
        const bridge=(await request('DiscordBridge/admin/v1/settings')).data.data;
        await request('DeletionQueue/admin/status');
        await request('AccountHub/api/v1/workspace');
        docker('stop','--time=30',name);
        for (const folder of previous) await rename(join(pluginRoot,folder),join(root,'previous-'+folder));
        await rename(join(root,'candidate'),join(pluginRoot,candidateFolder));
        for (const stage of ['replacement','restart']) {
            docker('start',name);
            base=`http://127.0.0.1:${docker('port',name,'8096/tcp').split(':').at(-1)}/suite`;
            await until(async()=>{try{return (await request('Plugins',{expected:null})).status===200;}catch{return false;}},stage,90);
            const currentPlugins = (await request('Plugins')).data;
            assert(currentPlugins.some(p=>p.name==='Jellyfin Manager' && p.status==='Active' && p.version===manifest[0].versions[0].version),
                JSON.stringify(currentPlugins.map(({name,version,status})=>({name,version,status}))));
            const current=(await request(partyPath)).data.data;
            assert.equal(current.revision,party.revision);
            assert.equal(current.settings.nativeNotifications,false);
            assert((await request('Notifications/api/v1/notifications')).data.data.notifications.some(row=>row.id===notice));
            assert.equal((await request('DiscordBridge/admin/v1/settings')).data.data.revision,bridge.revision);
            await request('DeletionQueue/admin/status');
            await request('AccountHub/api/v1/workspace');
            if(stage==='replacement') docker('stop','--time=30',name);
        }
        console.log(`PASS published v${baselineVersion.slice(0,-2)} replacement and restart: party settings, inbox, Discord revision, queue and account access.`);
    }
    const installed = (await request('Plugins')).data;
    if (manager) {
        assert.equal(installed.filter(p=>p.name==='Jellyfin Manager' && p.status==='Active').length,1);
        assert(!installed.some(p=>['Account Hub','Discord Bridge','Deletion Requests','Private SyncPlay','Notifications'].includes(p.name) && p.status==='Active'));
    }
    if (option('security')) {
        const security = installed.find(plugin => plugin.id.replaceAll('-', '') === '94879a0cda244eb1aa06f28b4b9333b1');
        assert.equal(security?.status, 'Active', 'Latest Security must actually load');
        assertRuntimeVersion(security.version, targets.security.assetAssemblyVersion, 'Security');
    }
    for (const plugin of manifest) {
        const wanted = selected.some(key => pluginNames[key] === plugin.name);
        const active = installed.some(p => p.id.replaceAll('-', '') === plugin.guid.replaceAll('-', '') && p.status === 'Active');
        assert.equal(active, wanted, `${plugin.name} installed state must match selection`);
    }
    const scheduled = (await request('ScheduledTasks')).data;
    assert(!installed.some(p => p.id.replaceAll('-', '').toLowerCase() === 'a6429fb2c67c459db6a7579c4a05dace'), 'Consolidated fixtures must not install the retired automation runtime');
    assert(!scheduled.some(t => t.key === 'AutomaticDeletionRequests.RuleMaintenance'), 'The retired automation task must not run beside consolidated request maintenance');
    for (const [plugin, key] of [['deletion', 'DeletionQueue.RemovalMaintenance'], ['deletion', 'DeletionQueue.OverlayGeneration']]) {
        assert.equal(scheduled.filter(t => t.key === key).length, has(plugin) ? 1 : 0, 'Exactly one runtime owner for ' + key);
        const task = scheduled.find(t => t.key === key);
        assert.equal(!!task, has(plugin), 'Native scheduled task discovery: ' + key);
        if (!task) continue;
        assert(task.triggers.some(t => t.type === 'DailyTrigger'), key + ' must default to a native daily trigger');
        const before = task.lastExecutionResult?.endTimeUtc;
        await request('ScheduledTasks/Running/' + task.id, { method: 'POST', expected: 204 });
        await until(async () => {
            const current = (await request('ScheduledTasks')).data.find(t => t.id === task.id);
            return current.state === 'Idle' && current.lastExecutionResult?.endTimeUtc !== before && current.lastExecutionResult?.status === 'Completed';
        }, 'daily scheduled task can run manually: ' + key);
    }
    for (const [key, prefix] of [['deletion', 'DeletionQueue'], ['syncplay', 'PrivateSyncPlay']]) if (has(key)) {
        const dependencies = (await request(prefix + '/admin/dependencies')).data.data.items;
        assert.equal(dependencies.find(item => item.id === 'account-hub').available, has('hub'));
        assert.equal(dependencies.find(item => item.id === 'discord').available, has('discord'));
    }
    if (permissionsCheck) await testPermissionSurfaces();
    if (permissionsCheck && manager && !option('security')) await testAccountProfile();
    if (wiringCheck) await testSuiteWiring();
    if(has('deletion')){
        await request('DeletionQueue/admin/approvals',{auth:null,expected:[401,403]});
        assert(Array.isArray((await request('DeletionQueue/admin/approvals')).data),'Approval view must be an administrator-authorized, focused projection');
    }
    if(has('notifications')) {
        const endpoint='Notifications/api/v1/';
        await request(endpoint+'notifications',{auth:null,expected:[401,403]});
        const worker=(await request(endpoint+'notifications/push/sw.js',{auth:null})).text;assert(worker.includes('showNotification'),'Narrow push worker must be public without exposing any session');
        await request(endpoint+'notifications/push',{auth:null,expected:[401,403]});
        let push=(await request(endpoint+'settings/notifications/push')).data.data;assert.equal(push.enabled,false,'Web Push must default off');assert(!('privateKey'in push));
        const defaultConsent='Would you like to allow us to send you push notifications? You can turn this off at any time';assert.equal(push.consentMessage,defaultConsent);
        for(const consentMessage of ['', 'x'.repeat(1001),'line\nbreak'])await request(endpoint+'settings/notifications/push',{method:'PUT',body:{revision:push.revision,enabled:true,consentMessage},expected:400});
        assert.equal((await request(endpoint+'settings/notifications/push')).data.data.revision,push.revision,'Invalid consent must not advance the configuration');
        await request(endpoint+'settings/notifications/push',{method:'PUT',body:{revision:push.revision,enabled:true,consentMessage:'Disposable custom consent?'}});
        const enabledPush=(await request(endpoint+'notifications/push')).data.data;assert(enabledPush.enabled&&enabledPush.publicKey.length===87);assert.equal(enabledPush.consentMessage,'Disposable custom consent?');assert(!('privateKey'in enabledPush));
        push=(await request(endpoint+'settings/notifications/push')).data.data;await request(endpoint+'settings/notifications/push',{method:'PUT',body:{revision:push.revision,enabled:false,consentMessage:defaultConsent}});
        const ticket=(await request(endpoint+'notifications/live-ticket',{method:'POST'})).data.data.ticket;assert(/^[A-F0-9]{64}$/.test(ticket));
        const handshake=()=>new Promise((resolve,reject)=>{
            const address=new URL(endpoint+'notifications/live',base+'/');
            const req=httpRequest(address,{headers:{Connection:'Upgrade',Upgrade:'websocket','Sec-WebSocket-Version':'13','Sec-WebSocket-Key':randomBytes(16).toString('base64'),'Sec-WebSocket-Protocol':'notifications.v1, ticket.'+ticket,Origin:address.origin}});
            req.setTimeout(10000,()=>req.destroy(Error('Live socket timeout')));req.on('error',reject);
            req.on('upgrade',(response,socket)=>{assert.equal(response.headers['sec-websocket-protocol'],'notifications.v1');socket.destroy();resolve(response.statusCode);});
            req.on('response',response=>{response.resume();resolve(response.statusCode);});req.end();
        });
        assert.equal(await handshake(),101,'Native installed socket must accept a valid grant without a URL token');assert.equal(await handshake(),401,'Native socket grant must not be replayable');
        console.log('PASS installed Web Push defaults/custom consent validation/contact/enable/disable/authentication, anonymous scoped worker and native single-use live handshake');
        const before=(await request(endpoint+'notifications/unread-count')).data.data.count;
        await request(endpoint+'settings/notifications/test',{method:'POST'});
        const inbox=(await request(endpoint+'notifications')).data.data.notifications;
        assert(inbox.length>=1,'Standalone provider must persist and return notifications');
        assert.equal((await request(endpoint+'notifications/unread-count')).data.data.count,before+1);
        await request(endpoint+'notifications/'+inbox[0].id+'/read',{method:'POST'});
        assert.equal((await request(endpoint+'notifications/unread-count')).data.data.count,before);
        const credential=(await request(endpoint+'settings/notifications/producer-tokens',{method:'POST',expected:[201],body:{source:'account-hub',scopes:['notifications:write']}})).data.data;
        const eventId=randomUUID();
        const publication={apiVersion:'1',operation:'notifications.publish',requestId:randomUUID(),payload:{schemaVersion:1,eventId,source:'account-hub',type:'test.notification',severity:'info',title:'Disposable integration notification',body:'No media was changed.',audience:[guid(login.data.user.id)],adminOnly:false,occurredAt:new Date().toISOString()}};
        const published=await request(endpoint+'producer/notifications',{method:'POST',auth:null,headers:{Authorization:'Bearer '+credential.token},body:publication});
        assert.equal(published.data.data.status,'accepted');
        const repeated=await request(endpoint+'producer/notifications',{method:'POST',auth:null,headers:{Authorization:'Bearer '+credential.token},body:publication});
        assert.equal(repeated.data.data.status,'duplicate');
        assert.equal((await request(endpoint+'notifications/unread-count')).data.data.count,before+1,'Producer replay must not duplicate the inbox');
        await request(endpoint+'producer/notifications',{method:'POST',auth:null,body:publication,expected:[400,401,403]});
        await request(endpoint+'notifications/'+inbox[0].id+'/dismiss',{method:'POST'});
        const archived=(await request(endpoint+'notifications?history=true')).data.data.notifications;
        assert(archived.some(row=>row.id===inbox[0].id&&row.dismissed&&row.read),'Dismissed notification must remain in recipient history');
        assert(!(await request(endpoint+'notifications')).data.data.notifications.some(row=>row.id===inbox[0].id),'Dismissed notification must leave the active inbox');
        const historySearch=endpoint+'notifications?history=true&search=';
        const term=encodeURIComponent(inbox[0].event.title.toUpperCase());
        assert((await request(historySearch+term)).data.data.notifications.some(row=>row.id===inbox[0].id&&row.event.commands.length===0));
        assert.deepEqual((await request(historySearch+'not-a-fixture-notification')).data.data.notifications,[]);
        await request(endpoint+'notifications?search=notice',{expected:400});
        await request(historySearch+'notice&search=other',{expected:400});
        await request(historySearch+'x'.repeat(101),{expected:400});
        if(process.argv.includes('--notifications-restart')) {
            docker('restart',name);
            base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
            let ready=false;
            for(let i=0;i<90;i++){try{if((await request('System/Info/Public',{auth:null,expected:null})).status===200){ready=true;break;}}catch{}await wait(1000);}
            assert(ready,'Notification restart fixture did not recover');
            assert.equal((await request(endpoint+'notifications/unread-count')).data.data.count,before+1,'Read state/inbox must survive restart');
        }
        const html=(await request('web/index.html',{auth:null})).text;
        const mutedType='test.blocked';
        await request(endpoint+'notifications/preferences/rule',{method:'PUT',body:{source:'account-hub',type:mutedType,channel:'in-app',enabled:false}});
        const mutedEvent={...publication.payload,eventId:randomUUID(),type:mutedType,title:'Disposable blocked notification'};
        const mutedReply=await request(endpoint+'producer/notifications',{method:'POST',auth:null,headers:{Authorization:'Bearer '+credential.token},body:{...publication,requestId:randomUUID(),payload:mutedEvent}});assert.deepEqual(mutedReply.data.data.notificationIds,[]);
        const blockedRows=(await request(endpoint+'notifications?blocked=true')).data.data.notifications;assert(blockedRows.some(row=>row.event.eventId===mutedEvent.eventId));assert(!(await request(endpoint+'notifications')).data.data.notifications.some(row=>row.event.eventId===mutedEvent.eventId));
        await request(endpoint+'notifications/preferences/rule',{method:'PUT',body:{source:'account-hub',type:mutedType,channel:'in-app',enabled:true,importance:'silent'}});
        const restored=(await request(endpoint+'notifications')).data.data.notifications.find(row=>row.event.eventId===mutedEvent.eventId);assert(restored?.event.retroactive);assert.equal(restored.event.importance,'silent');assert(!(await request(endpoint+'notifications?blocked=true')).data.data.notifications.some(row=>row.event.eventId===mutedEvent.eventId));
        assert((await request(endpoint+'notifications/categories')).data.data.isAdministrator);
        const personalUser = (await nativeFixtureUser({ Name: 'notification-preferences-user' })).data;
        const personalLogin = (await request('Users/AuthenticateByName', { method:'POST', auth:{}, body:{ Username:personalUser.name, Pw:'' } })).data;
        const personal = { token: personalLogin.accessToken };
        assert.deepEqual((await request(historySearch+term,{auth:personal})).data.data.notifications,[]);
        await request(endpoint+'audit', { auth:personal, expected:[401,403] });
        const audit = (await request(endpoint+'audit?limit=1')).data.data;
        assert.equal(audit.page.scope, 'notifications-local'); assert.equal(audit.hubForwardingConfigured, has('hub'));
        assert.equal(audit.page.items.length, 1, 'Settings operations must remain available in local audit history');
        for (const format of ['json','csv']) {
            const exported = (await request(endpoint+'audit/export', { method:'POST', body:{before:0,limit:1,format} })).data.data;
            assert.equal(exported.scope, 'notifications-local'); assert.equal(exported.format, format); assert(exported.content.length > 0);
        }
        await request(endpoint+'audit/export', { method:'POST', body:{limit:101,format:'json'}, expected:400 });
        const auditAsset = (await request('Notifications/assets/audit.js', { auth:null })).text; assert(auditAsset.includes('NotificationsAudit'));
        console.log('PASS installed local-only Notifications audit paging, JSON/CSV export, bounded input and ordinary-user denial');
        const adminPreferences = (await request(endpoint+'notifications/preferences')).data.data.preferences;
        const personalCatalog = (await request(endpoint+'notifications/categories', { auth: personal })).data.data;
        assert.equal(personalCatalog.isAdministrator, false);
        const notificationCategories = personalCatalog.catalogs.find(c=>c.source==='notifications');
        const requestedCategory=notificationCategories.preferenceCategories.find(c=>c.type==='category.library.requested');
        assert.deepEqual(requestedCategory.disabledBy,[]);
        assert.equal(requestedCategory.parentType,'category.library.*');
        assert(!notificationCategories.preferenceCategories.some(c=>c.type==='category.library.all'));
        assert.equal(notificationCategories.types.filter(c=>c.type==='library.movie.added').length,1);
        const groupPath=endpoint+'notifications/grouping/category';
        await request(groupPath,{method:'PUT',auth:null,body:{source:'notifications',type:'library.movie.added',enabled:false},expected:[401,403]});
        await request(groupPath,{method:'PUT',auth:personal,body:{source:'notifications',type:'library.movie.added',enabled:false}});
        const personalGroup=(await request(endpoint+'notifications/categories',{auth:personal})).data.data.catalogs.find(c=>c.source==='notifications').types.find(c=>c.type==='library.movie.added').grouping;
        assert.equal(personalGroup.enabled,false);
        assert.equal((await request(endpoint+'notifications/categories')).data.data.catalogs.find(c=>c.source==='notifications').types.find(c=>c.type==='library.movie.added').grouping.enabled,true);
        await request(groupPath,{method:'PUT',auth:personal,body:{source:'notifications',type:'missing.type',enabled:true},expected:404});
        if (has('deletion')) assert(!personalCatalog.catalogs.find(c => c.source === 'deletion-queue')?.types.some(t => t.type === 'proposal.approval_required' || t.type === 'alert.removal_uncertain'), 'Personal category discovery must omit administrative types');
        for (const type of ['category.library.watchlisted', 'category.library.favourite', 'test.personal'])
            await request(endpoint+'notifications/preferences/rule', { method:'PUT', auth:personal, body:{ source:'account-hub', type, channel:'in-app', enabled:true, importance:'low' } });
        const personalRules=(await request(endpoint+'notifications/preferences', { auth:personal })).data.data.preferences;
        assert.equal(personalRules.length, 5); // Three saved rules plus two legacy library-owner aliases.
        assert(personalRules.some(rule=>rule.source==='notifications'&&rule.type==='category.library.watchlisted'&&rule.importance==='low'));
        assert.deepEqual((await request(endpoint+'notifications/preferences')).data.data.preferences, adminPreferences, 'Personal changes must not edit administrator preferences');
        await request(endpoint+'settings/notifications/types', { auth:personal, expected:[401,403] });
        const personalEvent = { ...publication.payload, eventId:randomUUID(), type:'test.personal', audience:[guid(personalUser.id)] };
        await request(endpoint+'producer/notifications', { method:'POST', auth:null, headers:{ Authorization:'Bearer '+credential.token }, body:{ ...publication, requestId:randomUUID(), payload:personalEvent } });
        assert.equal((await request(endpoint+'notifications', { auth:personal })).data.data.notifications.find(row => row.event.eventId === personalEvent.eventId)?.event.importance, 'low');
        assert(!(await request(endpoint+'notifications')).data.data.notifications.some(row => row.event.eventId === personalEvent.eventId), 'A personal notification must not enter another inbox');
        await request('Users/'+personalUser.id, { method:'DELETE', expected:204 });
        console.log('PASS installed per-plugin/category importance, retained Blocked inbox and retroactive visibility without external replay');
        console.log('PASS ordinary-user category discovery/importance, administrator-type filtering, personal preference/inbox isolation and server-management denial');
        assert(html.includes('data-notifications-bootstrap'),'Standalone Notifications owns Web injection');
        assert(!html.includes('data-account-hub-bootstrap'),'Hub must not inject a competing bell');
        assert.equal((html.match(/data-notifications-bootstrap/g)||[]).length,1);
        console.log('PASS standalone notification inbox, native authorization, read state and exclusive Web ownership');
    }
    if (has('automatic')) {
        const queueWeb = 'plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/';
        const rulesWeb = 'plugins/automatic-deletion-requests/src/Jellyfin.Plugin.AutomaticDeletionRequests/Web/';
        const assets = {
            DeletionQueueAdmin: queueWeb + 'admin.html',
            'DeletionQueueAdmin.js': queueWeb + 'admin.js',
            'DeletionQueueWorkspace.js': queueWeb + 'workspace.js',
            'DeletionQueueArrConnections.js': queueWeb + 'arr-connections.js',
            'DeletionQueueWorkflows.js': queueWeb + 'workflows.js',
            'DeletionQueueRules.js': queueWeb + 'rules.js',
            'DeletionQueueRulesEngine.js': rulesWeb + 'admin.js',
            'DeletionQueueRulesCircuit.js': rulesWeb + 'circuit.js',
            'DeletionQueueRulesRouting.js': rulesWeb + 'routing.js',
            'DeletionQueueTimeline.js': queueWeb + 'timeline.js',
            'DeletionQueuePresentation.js': queueWeb + 'presentation.js',
            'DeletionQueueOverlayEditor.js': queueWeb + 'overlay-editor.js',
            [manager?'ManagerAdminUI.js':'DeletionQueueAdminUI.js']: 'shared/Web/admin-ui.js'
        };
        if (manager) {
            const output=join(root,'expected-dashboard');
            run(process.execPath,['manager/dashboard.mjs',output]);
            for(const [page,resource] of Object.entries({
                JellyfinManager:'Jellyfin.Manager.Web.home.html',
                ManagerDiagnostics:'Jellyfin.Manager.Web.diagnostics.html',
                AccountHub:'AccountHub.Configuration.configPage.html',
                Notifications:'Jellyfin.Plugin.Notifications.Web.admin.html',
                DiscordBridge:'Jellyfin.Plugin.DiscordBridge.Web.settings.html',
                privateSyncPlay:'Jellyfin.Plugin.PrivateSyncPlay.Web.settings.html',
                privateSyncPlayPlayer:'Jellyfin.Plugin.PrivateSyncPlay.Web.player-settings.html',
                DeletionQueueAdmin:'Jellyfin.Plugin.DeletionQueue.Web.admin.html'
            })) assets[page]=join(output,resource);
        }
        const assetResults = testResults();
        for (const [name, path] of Object.entries(assets)) await assetResults.run(name, async () => {
            const shipped = (await request('web/configurationpage?name=' + encodeURIComponent(name))).text;
            assert.equal(shipped, await readFile(path, 'utf8'), 'Installed consolidated asset must match the tested source: ' + name);
        });
        await assetResults.run('workspace stylesheet', async () => {
            const css = (await request('DeletionQueue/assets/admin.css', { auth: null })).text;
            assert.equal(css, await readFile(queueWeb + 'admin.css', 'utf8'), 'Installed consolidated workspace stylesheet must match the tested source');
        });
        assetResults.finish();
        await request('AutomaticDeletionRequests/admin', { expected: 404 });
        await request('DeletionQueue/admin/rules', { auth: null, expected: [401,403] });
        const rules = (await request('DeletionQueue/admin/rules')).data;
        assert.equal(rules.configuration.enabled, false, 'Automation must be disabled by default');
        assert.equal(rules.queueAvailable, has('deletion'));
        const user = (await nativeFixtureUser({ Name: 'automation-nonadmin' })).data;
        const ordinary = (await request('Users/AuthenticateByName', { method: 'POST', auth: {}, body: { Username: user.name, Pw: '' } })).data;
        await request('DeletionQueue/admin/rules', { auth: { token: ordinary.accessToken }, expected: [401,403] });
        if (has('deletion')) await request('DeletionQueue/admin/presentation', { auth: { token: ordinary.accessToken }, expected: [401,403] });
        if (has('deletion')) await request('DeletionQueue/admin/seerr/test', { method: 'POST', body: {}, auth: { token: ordinary.accessToken }, expected: [401,403] });
        await request('DeletionQueue/admin/rules', { method: 'PUT', body: { configuration: rules.configuration, confirmAutomation: false }, headers: { Origin: 'https://attacker.invalid' }, expected: 403 });
        await testConsolidatedWorkflowContracts({ token: ordinary.accessToken });
        await request('Users/' + user.id, { method: 'DELETE', expected: 204 });
        console.log('PASS installed consolidated rules: one runtime/task owner, exact-source embedded assets, disabled defaults, dependency discovery and native administrator authorization');
    }
    if (has('deletion')) {
        await request('DeletionQueue/admin/presentation', { auth: null, expected: [401,403] });
        await request('DeletionQueue/admin/seerr/test', { method: 'POST', body: {}, auth: null, expected: [401,403] });
        assert.equal((await request('DeletionQueue/admin/seerr/test', { method: 'POST', body: {} })).data.working, false, 'An unconfigured saved connection cannot pass a test');
        const initial = (await request('DeletionQueue/admin/presentation')).data;
        assert.equal(initial.settings.overlaysEnabled, false); assert.equal(initial.settings.collectionEnabled, false);
        await request('DeletionQueue/admin/presentation', { method: 'PUT', body: { settings: { ...initial.settings, collectionEnabled: true }, confirmChanges: false }, expected: [400,409] });
        const enabled = (await request('DeletionQueue/admin/presentation', { method: 'PUT', body: { settings: { ...initial.settings, collectionEnabled: true }, confirmChanges: true } })).data;
        await request('DeletionQueue/admin/presentation/sync', { method: 'POST', body: {}, expected: 204 });
        const managed = (await request('DeletionQueue/admin/presentation')).data;
        assert(managed.managedCollectionId, 'Native managed collection creation must persist its receipt');
        assert(managed.collections.some(c => c.id === managed.managedCollectionId));
        await request('DeletionQueue/admin/presentation', { method: 'PUT', body: { settings: initial.settings, confirmChanges: false }, expected: 409 });
        const { artworkPresets: _artwork, collectionPresets: _collections, ...presentationFlags } = enabled;
        await request('DeletionQueue/admin/presentation', { method: 'PUT', body: { settings: { ...presentationFlags, collectionEnabled: false }, confirmChanges: false } });
        await request('DeletionQueue/admin/presentation/sync', { method: 'POST', body: {}, expected: 204 });
        const restored = (await request('DeletionQueue/admin/presentation')).data;
        assert(restored.collections.some(c => c.id === managed.managedCollectionId), 'Disabling must retain the native collection');
        console.log('PASS installed presentation defaults, confirmation/revision checks, native collection creation and non-destructive disabling');
        const preview = await request('DeletionQueue/targets/items/11111111-1111-1111-1111-111111111111/preview', { method: 'POST', body: {}, expected: [404,409,503] });
        assert.notEqual(preview.data.code, 'InvalidJson', 'Removal preview must reach dependency/target validation');
        if (!has('notifications')) assert.equal(preview.data.code, 'NotificationsRequired');
    }
    if (has('discord')) {
        const bridge = (await request('DiscordBridge/admin/v1/settings')).data.data;
        assert.equal(bridge.state, 'disabled');
        assert.equal(bridge.features.find(item => item.id === 'identity').available, has('hub'));
        assert.equal(bridge.features.find(item => item.id === 'watchparty').available, has('hub') && has('syncplay'));
        assert.equal(bridge.features.find(item => item.id === 'transport').available, true);
        await request('DiscordBridge/admin/v1/settings', { method: 'PUT', body: { revision: bridge.revision, settings: bridge.settings, confirmation: 'CONFIRM ACCOUNT HUB CHANGE' } });
        // Transport configuration is operational, not a fresh-factor or typed-confirmation action.
        await request('DiscordBridge/admin/v1/settings', { method: 'PUT', body: { revision: bridge.revision + 1, settings: bridge.settings } });
        await request('DiscordBridge/admin/v1/settings', { method: 'PUT', body: { revision: bridge.revision + 2, settings: { ...bridge.settings, publicServerUrl: 'http://insecure.invalid' } }, expected: 400 });
        await request('DiscordBridge/admin/v1/settings', { method: 'PUT', body: { revision: bridge.revision, settings: bridge.settings }, expected: 409 });
        await request('DiscordBridge/admin/v1/settings', { method: 'PUT', raw: '{"revision":1,"revision":1}', expected: 400 });
        await request('DiscordBridge/admin/v1/settings', { headers: { Origin: 'https://attacker.invalid' }, expected: 403 });
    }
    if (!has('hub')) await request('AccountHub/api/v1/workspace', { expected: 404 });
    if (has('hub')) {
    const workspace = await request('AccountHub/api/v1/workspace'); assert.equal(workspace.data.ok, true);
    const dependencies = (await request('AccountHub/api/v1/dependencies')).data.data.items;
    assert.equal(dependencies.find(item => item.id === 'discord').available, has('discord'));
    assert.equal(dependencies.find(item => item.id === 'private-syncplay').available, has('syncplay'));
    assert.equal(dependencies.find(item => item.id === 'deletion-queue').available, has('deletion'));
    assert.equal(dependencies.find(item => item.id === 'automatic').available, has('automatic'));
    await request('AccountHub/api/v1/workspace', { auth: null, expected: [401, 403] });
    await request('AccountHub/api/v1/workspace', { headers: { Origin: 'https://attacker.invalid' }, expected: 403 });
    const people = await request('AccountHub/api/v1/users'); assert.equal(people.data.data.items.length, 1);
    for (const [key, domain] of [['deletion','deletion-queue'], ['syncplay','private-syncplay']]) if (has(key)) assert.equal((await request('AccountHub/api/v1/domains/' + domain + '/capabilities')).data.ok, true);
    assert.equal((await request('AccountHub/api/v1/notifications/unread-count')).data.ok, true);
    await request('AccountHub/api/v1/policy/preview', { method: 'POST', raw: '{"userIds":[],"userIds":[]}', expected: 400 });
    await request('AccountHub/api/v1/security/jellyfin-security', { method: 'POST', auth: null, body: {}, expected: [400, 401] });
    const html = await request('web/index.html', { auth: null }); assert(html.text.includes(has('notifications')?'data-notifications-bootstrap':'data-account-hub-bootstrap'), 'Hosted web must include bounded bell bootstrap');
    const reset = await request('AccountHub/reset', { auth: null }); assert(reset.text.includes('/suite/AccountHub/'), 'Public shell must preserve BaseUrl'); assert.equal(reset.headers.get('referrer-policy'), 'no-referrer');
    for (const route of ['public/v1/resets/lookup','public/v1/resets/session','public/v1/resets/complete','api/v1/discord/link/lookup','api/v1/discord/link/confirm']) {
        for (const body of [{token:null},{token:1},[],{}]) {
            const rejected = await request('AccountHub/'+route,{method:'POST',auth:route.endsWith('resets/lookup')?null:admin,body,expected:400});
            assert.equal(rejected.data.ok,false);assert.equal(rejected.data.error.code,'invalid_request');assert.equal(rejected.data.error.retryable,false);
        }
    }
    await request('AccountHub/public/v1/resets/complete',{method:'POST',body:{token:'a'.repeat(43),password:null},expected:400});
    await request('AccountHub/api/v1/discord/link/confirm',{method:'POST',body:{token:'a'.repeat(43),confirmation:{},userId:login.data.user.id},expected:400});
    await request('AccountHub/public/v1/resets/lookup',{method:'POST',auth:null,raw:'{"token":"'+ 'a'.repeat(43)+'","token":"'+ 'b'.repeat(43)+'"}',expected:400});
    console.log('PASS installed malformed recovery/link input contracts: null/wrong-kind/missing/duplicate fields return safe 400 without password or link effects.');
    if (!option('security')) {
        for (const risk of ['Destructive','Configuration','Operational','Audit']) {
            const verification = await request('AccountHub/api/v1/security/verification?risk=' + risk);
            assert.equal(verification.data.data.required, false, 'Absent Security must not request a verification code');
            assert.match(verification.headers.get('cache-control'), /no-store/);
        }
        await request('AccountHub/api/v1/security/verification?risk=Destructive', { auth: null, expected: 401 });
        console.log('PASS installed account-scoped verification hint: absent Security requires no code, no-store response and anonymous denial.');
    }
    const key = randomUUID(), command = { commandId: key, revision: workspace.data.data.revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', payload: { name: 'Disposable', managedFields: { EnableMediaPlayback: true, EnableContentDownloading: false } } };
    const created = await request('AccountHub/api/v1/commands/group.save', { method: 'POST', body: command }); assert.equal(created.data.data.status, 'saved');
    const retry = await request('AccountHub/api/v1/commands/group.save', { method: 'POST', body: command }); assert.deepEqual(retry.data, created.data, 'Completed retry must not replay the effect');
    await request('AccountHub/api/v1/commands/group.save', { method: 'POST', body: { ...command, payload: { ...command.payload, name: 'Changed' } }, expected: 409 });
    const person = (await nativeFixtureUser({ Name: 'suite-user' })).data;
    const ownAccount=(await request('AccountHub/api/v1/self')).data.data;
    assert.equal(guid(ownAccount.userId),guid(login.data.user.id));assert.equal(ownAccount.discordLinked,false);
    await request('AccountHub/api/v1/discord/link/confirm',{method:'POST',body:{token:'a'.repeat(43),confirmation:'LINK MY DISCORD ACCOUNT',userId:person.id},expected:409});
    const accountPassword=humanWindow?'Discord-Test-'+randomBytes(12).toString('hex')+'!':password;
    await request(`Users/${person.id}/Password`, { method: 'POST', body: { CurrentPw: '', NewPw: accountPassword, ResetPassword: false }, expected: 204 });
    const userLogin = (await request('Users/AuthenticateByName', { method: 'POST', auth: {}, body: { Username: 'suite-user', Pw: accountPassword } })).data;
    if(humanWindow)interactiveAccount={id:person.id,username:'suite-user',password:accountPassword,token:userLogin.accessToken};
    await request('AccountHub/api/v1/workspace', { auth: { token: userLogin.accessToken }, expected: 403 });
    await request('Auth/Keys?app=DisposableSuiteTest', { method: 'POST', expected: 204 });
    const apiKey = (await request('Auth/Keys')).data.items.find(item => item.appName === 'DisposableSuiteTest'); assert(apiKey?.accessToken);
    await request('AccountHub/api/v1/workspace', { auth: { token: apiKey.accessToken }, expected: 403 });
    const policyBeforeApply = (await request(`Users/${person.id}`)).data.policy;
    const revision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
    const changed = await request('AccountHub/api/v1/commands/policy.apply', { method: 'POST', body: { commandId: randomUUID(), revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', payload: { userIds: [person.id, login.data.user.id], managedFields: { EnableContentDownloading: false, MaxActiveSessions: 3, MaxParentalRating: 1500, MaxParentalSubRating: 3 } } } });
    assert(changed.data.data.outcomes.some(item => item.status === 'administrator_skipped'));
    const applied = changed.data.data.outcomes.find(item => item.status === 'applied');
    assert(applied, 'Policy apply failed: ' + JSON.stringify(changed.data.data.outcomes.map(({ status, code }) => ({ status, code }))));
    const snapshot = applied.snapshotId; assert(snapshot);
    const history = (await request('AccountHub/api/v1/policy/snapshots', { method: 'POST', body: { userId: person.id } })).data.data;
    const reviewedSnapshot = history.items.find(item => item.snapshotId === snapshot);
    assert(reviewedSnapshot, 'Rollback history must expose the stored snapshot ID used by the command');
    assert.notEqual(reviewedSnapshot.eventId, reviewedSnapshot.snapshotId);
    assert.equal((await request(`Users/${person.id}`)).data.policy.maxActiveSessions, 3);
    const pairedPolicy = (await request(`Users/${person.id}`)).data.policy;
    assert.equal(pairedPolicy.maxParentalRating, 1500); assert.equal(pairedPolicy.maxParentalSubRating, 3);
    const nextRevision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
    await request('AccountHub/api/v1/commands/policy.rollback', { method: 'POST', body: { commandId: randomUUID(), revision: nextRevision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', payload: { userIds: [guid(person.id)], snapshotId: reviewedSnapshot.snapshotId } } });
    assert.notEqual((await request(`Users/${person.id}`)).data.policy.maxActiveSessions, 3);
    const rolledBackPolicy = (await request(`Users/${person.id}`)).data.policy;
    assert.equal(rolledBackPolicy.maxParentalRating, policyBeforeApply.maxParentalRating);
    assert.equal(rolledBackPolicy.maxParentalSubRating, policyBeforeApply.maxParentalSubRating);
    console.log('PASS non-admin/API-key rejection, managed-policy apply, administrator exclusion, durable snapshot and managed-only rollback.');
    if (!liveDiscord) {
        const currentWorkspace = async () => (await request('AccountHub/api/v1/workspace')).data.data;
        const accountCommand = async (operation, userId, expected = 200) => request('AccountHub/api/v1/commands/' + operation, { method: 'POST', body: { commandId: randomUUID(), revision: (await currentWorkspace()).revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', payload: { userId } }, expected });
        await accountCommand('user.disable', login.data.user.id, 403);
        await accountCommand('user.disable', person.id);
        assert.equal((await request(`Users/${person.id}`)).data.policy.isDisabled, true);
        await request('Users/Me', { auth: { token: userLogin.accessToken }, expected: [401, 403] });
        await accountCommand('user.enable', person.id);
        assert.equal((await request(`Users/${person.id}`)).data.policy.isDisabled, false);
        const session = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'workspace-session-test' }, body: { Username: 'suite-user', Pw: accountPassword } })).data;
        await accountCommand('user.sessions.revoke', person.id);
        await request('Users/Me', { auth: { token: session.accessToken }, expected: [401, 403] });
        const initial = await currentWorkspace(), retention = async days => request('AccountHub/api/v1/settings/retention', { method: 'POST', body: { commandId: randomUUID(), revision: (await currentWorkspace()).revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', auditRetentionDays: days, notificationRetentionDays: initial.notificationRetentionDays } });
        await retention(initial.auditRetentionDays === 30 ? 31 : 30);
        assert.notEqual((await currentWorkspace()).auditRetentionDays, initial.auditRetentionDays);
        await retention(initial.auditRetentionDays);
        const config = await currentWorkspace();
        await request('AccountHub/api/v1/security/settings', { method: 'PUT', body: { commandId: randomUUID(), revision: config.revision, confirmation: 'CHANGE SECURITY SETTINGS', settings: { stepUpLevelMirror: config.stepUpLevelMirror, alertMode: config.securityAlertMode, passwordLoginPolicy: config.passwordLoginPolicy } } });
        const savedConfig = await currentWorkspace();
        for (const key of ['stepUpLevelMirror', 'securityAlertMode', 'passwordLoginPolicy']) assert.equal(savedConfig[key], config[key]);
        assert.equal((await request('AccountHub/api/v1/audit/verify', { method: 'POST', body: {} })).data.data.valid, true);
        const audit = (await request('AccountHub/api/v1/audit/query', { method: 'POST', body: { eventType: 'user.disable.completed', limit: 50 } })).data.data;
        assert(audit.items.length > 0); assert(audit.items.every(row => row.event.eventType === 'user.disable.completed'));
        for (const format of ['csv', 'json']) {
            const exported = (await request('AccountHub/api/v1/audit/export', { method: 'POST', body: { format } })).data.data;
            if (format === 'json') assert(Array.isArray(JSON.parse(exported.content))); else assert(exported.content.startsWith('sequence,event,hash\r\n'));
            assert.equal(exported.format, format); assert.equal(exported.contentBytes, Buffer.byteLength(exported.content));
            assert(exported.contentBytes <= 1024 * 1024); assert(exported.rowCount > 0 && exported.rowCount <= 10000);
            assert.equal(typeof exported.hasMore, 'boolean'); assert.equal(exported.hasMore, exported.nextBefore !== null);
        }
        const exportHistory = async () => (await request('AccountHub/api/v1/audit/query', { method: 'POST', body: { eventType: 'audit.exported', limit: 200 } })).data.data.items;
        const beforeInvalid = (await exportHistory()).map(row => row.event.eventId);
        for (const body of [{ format: 'xml' }, { format: 'json', before: 0 }, { format: 'csv', before: -1 }])
            await request('AccountHub/api/v1/audit/export', { method: 'POST', body, expected: 400 });
        assert.deepEqual((await exportHistory()).map(row => row.event.eventId), beforeInvalid, 'Rejected exports must not append successful export events');
        const emptyExport = (await request('AccountHub/api/v1/audit/export', { method: 'POST', body: { format: 'json', before: 1 } })).data.data;
        assert.deepEqual(JSON.parse(emptyExport.content), []); assert.equal(emptyExport.rowCount, 0); assert.equal(emptyExport.hasMore, false); assert.equal(emptyExport.nextBefore, null);
        for (const route of ['policy/snapshots', 'audit/query', 'audit/export', 'settings/retention']) await request('AccountHub/api/v1/' + route, { method: 'POST', auth: { token: apiKey.accessToken }, body: {}, expected: 403 });
        // Later native Security checks need a new session, not a token deliberately revoked above.
        userLogin.accessToken = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'suite-user-followups' }, body: { Username: 'suite-user', Pw: accountPassword } })).data.accessToken;
        console.log('PASS installed account enable/disable, protected administrator, native session revocation, retention/Security settings persistence and filtered/verified bounded CSV/JSON audit exports, continuation and rejected-format nonmutation.');
        if (has('deletion')) {
            const route = 'AccountHub/api/v1/domains/deletion-queue/', readPolicy = async () => (await request(route + 'policy')).data.data;
            const send = async (path, method, payload, expected = 200) => request(route + 'command', { method: 'POST', body: { commandId: randomUUID(), hubRevision: (await currentWorkspace()).revision, route: path, method, payload }, expected });
            const before = await readPolicy(), users = [{ userId: guid(person.id), policy: { authority: 'Denied' } }, { userId: guid(login.data.user.id), policy: { authority: 'Denied' } }];
            const preview = (await send('policy/preview', 'POST', { revision: before.revision, userIds: users.map(user => user.userId), users })).data.data;
            assert(preview.skippedAdmins.map(guid).includes(guid(login.data.user.id)));
            assert.equal((await readPolicy()).revision, before.revision, 'Permission preview must not mutate Queue state');
            const applied = (await send('policy', 'PUT', { revision: before.revision, users })).data.data;
            assert(applied.skippedAdmins.map(guid).includes(guid(login.data.user.id)));
            const effective = (await request(route + `users/${guid(person.id)}/effective-policy`)).data.data;
            assert.equal(effective.policy.authority, 'Denied'); assert.equal(effective.policy.source, 'override');
            const deniedRevision = (await readPolicy()).revision;
            const deniedCommand = { commandId: randomUUID(), hubRevision: (await currentWorkspace()).revision, route: `users/${guid(login.data.user.id)}/policy`, method: 'PUT', payload: { revision: deniedRevision, policy: { authority: 'AnyAccessibleItem' } } };
            const denied = await request(route + 'command', { method: 'POST', body: deniedCommand, expected: 403 });
            const deniedAgain = await request(route + 'command', { method: 'POST', body: deniedCommand, expected: 403 });
            assert.deepEqual(deniedAgain.data, denied.data, 'Domain replay must retain its exact denial envelope');
            assert.equal((await readPolicy()).revision, deniedRevision, 'Denied domain command and replay must not change policy');
            const denials = (await request('AccountHub/api/v1/audit/query', { method: 'POST', body: { eventType: 'domain.command.denied', limit: 200 } })).data.data.items;
            const ownDenial = denials.filter(row => row.event.correlationId && guid(row.event.correlationId) === guid(deniedCommand.commandId));
            assert.equal(ownDenial.length, 1); assert.equal(ownDenial[0].event.outcome, 'denied');
            await send(`users/${guid(person.id)}/policy`, 'PUT', { revision: (await readPolicy()).revision, policy: { authority: null } });
            const restored = (await request(route + `users/${guid(person.id)}/effective-policy`)).data.data;
            assert.equal(restored.policy.source, 'default'); assert.equal(restored.policy.authority, before.defaults.defaultAuthority);
            const ordinary = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'permission-test' }, body: { Username: 'suite-user', Pw: accountPassword } })).data;
            if(has('automatic'))await request('DeletionQueue/admin/rules/preview', { method:'POST', body:{}, expected:404 });
            for (const auth of [{ token: ordinary.accessToken }, { token: apiKey.accessToken }]) {
                await request('DeletionQueue/admin/status', { auth, expected: [401,403] });
                await request('DeletionQueue/admin/approvals', { auth, expected: [401,403] });
                await request(route + 'policy', { auth, expected: [401,403] });
                if (has('automatic')) {
                    await request('DeletionQueue/admin/rules', { auth, expected: [401,403] });
                    await request('DeletionQueue/admin/rules/test', { method: 'POST', body: {
                        rule: { id: 'permission-test', name: 'Permission test', enabled: false, match: 'all', conditions: [{ field: 'year', operator: 'less', value: 2000 }] },
                        itemId: randomUUID(), libraryId: randomUUID()
                    }, auth, expected: [401,403] });
                }
            }
            console.log('PASS installed Queue permission preview/apply/inheritance through Hub, administrator exclusion, honest domain-denial audit/exact replay and non-admin/API-key rejection across Queue approvals/policy and automatic rules.');
        }
    }
    if (v1Flows) await testV1Flows(person);
    if (libraryFixture) await testLibraryAdditions();
    if(publicLinkUi){
        // Provision before optional administrator factor enrollment.
        const member=(await nativeFixtureUser({Name:'link-ui-member'})).data;
        await request(`Users/${member.id}/Password`,{method:'POST',body:{CurrentPw:'',NewPw:'Disposable-Link-Only-4298!',ResetPassword:false},expected:204});
        await request(`Users/${member.id}/Policy`,{method:'POST',body:{...member.policy,isHidden:true},expected:204});
        if(publicLinkFactor){
            const login=(await request('Users/AuthenticateByName',{method:'POST',auth:{device:'link-factor-enrollment'},body:{Username:'link-ui-member',Pw:'Disposable-Link-Only-4298!'}})).data;
            const auth={token:login.accessToken,device:'link-factor-enrollment'};
            const enrollment=(await request('TwoFactorAuth/Setup/Totp',{method:'POST',auth,body:{}})).data;
            await request('TwoFactorAuth/Setup/Totp/Confirm',{method:'POST',auth,body:{Code:totp(enrollment.secretKey)}});
            assert.equal((await request('TwoFactorAuth/MyStatus',{auth})).data.totpEnabled,true,'Disposable link factor must be enabled before browser acceptance');
            linkFactor={secret:enrollment.secretKey,enrolledStep:Math.floor(Date.now()/30000)};
            enrollment.secretKey=enrollment.manualEntryKey=enrollment.qrCodeBase64=login.accessToken=null;
        }
    }
    if (option('security')) {
        const security = await request('AccountHub/api/v1/security/status'); assert.equal(security.data.data.compatibility, 'ok');
        await request('AccountHub/api/v1/security/users'); await request('AccountHub/api/v1/security/devices');
        const secret = 'disposable-signing-secret-' + randomUUID();
        const current = (await request('AccountHub/api/v1/workspace')).data.data;
        await request('AccountHub/api/v1/settings/secrets/security.webhookSecret', { method: 'POST', body: { commandId: randomUUID(), revision: current.revision, secret, confirmation: 'CONFIRM ACCOUNT HUB CHANGE' } });
        const raw = JSON.stringify({ event: 'lockout', timestamp: new Date().toISOString(), username: 'disposable-user', ip: '192.0.2.5' });
        const timestamp = Math.floor(Date.now() / 1000).toString(), signature = 'sha256=' + createHmac('sha256', secret).update(timestamp + '.' + raw).digest('hex');
        const headers = { 'X-2FA-Timestamp': timestamp, 'X-2FA-Signature': signature };
        await request('AccountHub/api/v1/security/jellyfin-security', { method: 'POST', auth: null, raw, headers, expected: 202 });
        const replay = await request('AccountHub/api/v1/security/jellyfin-security', { method: 'POST', auth: null, raw, headers, expected: 202 }); assert.equal(replay.data.data.status, 'duplicate');
        await request('AccountHub/api/v1/security/jellyfin-security', { method: 'POST', auth: null, raw: raw + ' ', headers, expected: 401 });
        const oversized = raw + ' '.repeat(65536);
        const oversizedHeaders = { ...headers, 'X-2FA-Signature': 'sha256=' + createHmac('sha256', secret).update(timestamp + '.' + oversized).digest('hex') };
        for (const lengths of [{ 'Content-Length': Buffer.byteLength(oversized) }, { 'Transfer-Encoding': 'chunked' }]) {
            const rejected = await request('AccountHub/api/v1/security/jellyfin-security', {
                method: 'POST', auth: null, raw: oversized, headers: { ...oversizedHeaders, ...lengths }, expected: 413
            });
            assert.equal(rejected.data.error.code, 'payload_too_large');
        }
        console.log('PASS latest real Security ' + targets.security.version + ' status/users/devices, authorized signing-secret write, raw-body HMAC acceptance, replay dedupe, tamper rejection and bounded request bodies.');
        if (resetSession) await testResetSession();
        if (process.argv.includes('--proof')) {
            // Self-enrollment only, using public native APIs on this disposable account. Never
            // inspect Security's private records or persist factor material in Hub/evidence.
            const enrollment = (await request('TwoFactorAuth/Setup/Totp', { method: 'POST', body: {} })).data;
            assert(enrollment.secretKey, 'Native self-enrollment must return a one-time secret');
            await request('TwoFactorAuth/Setup/Totp/Confirm', { method: 'POST', body: { Code: totp(enrollment.secretKey) } });
            if (manager) {
                const profile = (await request('AccountHub/api/v1/profile')).data.data;
                assert.equal(profile.factor, true, 'My account must show the enrolled native factor');
                assert.equal(profile.enabled, false, 'Factor enrollment must not enable SMTP');
            }
            const revision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
            const payload = { userIds: [guid(person.id)], managedFields: { MaxActiveSessions: 4 } };
            await request('AccountHub/api/v1/commands/policy.apply', { method: 'POST', body: { commandId: randomUUID(), revision, payload, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', stepUp: { code: 'not-a-code' } }, expected: 403 });
            await wait(30000 - Date.now() % 30000 + 1000); // A fresh step: enrollment consumed the previous code.
            const code = totp(enrollment.secretKey), proofCommand = { commandId: randomUUID(), revision, payload, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', stepUp: { code } };
            await request('AccountHub/api/v1/commands/policy.apply', { method: 'POST', body: proofCommand });
            await request('AccountHub/api/v1/commands/policy.apply', { method: 'POST', body: proofCommand }); // completed retry must not consume proof again
            const nextRevision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
            await request('AccountHub/api/v1/commands/policy.apply', { method: 'POST', body: { ...proofCommand, commandId: randomUUID(), revision: nextRevision, payload: { ...payload, managedFields: { MaxActiveSessions: 5 } } }, expected: 403 });
            assert.equal((await request(`Users/${person.id}`)).data.policy.maxActiveSessions, 4);
            const pendingLogin = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'suite-pending-factor' }, body: { Username: 'suite-admin', Pw: password }, expected: 401 })).data;
            assert.equal(pendingLogin.twoFactorRequired, true); assert.equal(pendingLogin.accessToken, undefined, 'Native Security must not mint a new Jellyfin token before completing 2FA');
            if (extendedSecurity) {
                // Native self-service only: never inspect factor records or store the generated list.
                await request('AccountHub/api/v1/workspace', { auth: { device: 'suite-pending-factor', token: pendingLogin.challengeToken }, expected: [401, 403] });
                await wait(30000 - Date.now() % 30000 + 1000);
                const recovery = (await request('TwoFactorAuth/RecoveryCodes/Generate', { method: 'POST', body: { Code: totp(enrollment.secretKey) } })).data;
                let verifiedDevice;
                try {
                    assert(Array.isArray(recovery.codes) && recovery.codes.length >= 4, 'Native self-service recovery generation must return a one-time list');
                    const before = (await request('TwoFactorAuth/RecoveryCodes/Status')).data.remaining;
                    const current = (await request('AccountHub/api/v1/workspace')).data.data.revision;
                    const recoveryCommand = { commandId: randomUUID(), revision: current, payload: { userIds: [guid(person.id)], managedFields: { MaxActiveSessions: 6 } }, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', stepUp: { code: recovery.codes[0] } };
                    await request('AccountHub/api/v1/commands/policy.apply', { method: 'POST', body: recoveryCommand });
                    await request('AccountHub/api/v1/commands/policy.apply', { method: 'POST', body: recoveryCommand });
                    const consumedRevision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
                    await request('AccountHub/api/v1/commands/policy.apply', { method: 'POST', body: { ...recoveryCommand, commandId: randomUUID(), revision: consumedRevision }, expected: 403 });
                    recoveryCommand.stepUp.code = null;
                    assert.equal((await request('TwoFactorAuth/RecoveryCodes/Status')).data.remaining, before - 1, 'Recovery proof is consumed once; completed retry must not consume again');
                    // Challenges freeze their allowed factors at issuance. Recovery codes were
                    // generated after the earlier challenge, so obtain a fresh native challenge.
                    const recoveryPending = (await request('Users/AuthenticateByName', { method: 'POST', auth: { device: 'suite-pending-factor' }, body: { Username: 'suite-admin', Pw: password }, expected: 401 })).data;
                    try {
                        verifiedDevice = (await request('TwoFactorAuth/Verify', { method: 'POST', auth: { device: 'suite-pending-factor' }, body: { ChallengeToken: recoveryPending.challengeToken, Method: 'recovery', Code: recovery.codes[1], TrustDevice: true } })).data;
                    } finally { recoveryPending.challengeToken = recoveryPending.challengePageUrl = recoveryPending.enrollmentPageUrl = null; }
                    assert(verifiedDevice.accessToken, 'Successful native challenge completion must return a native session');
                    const deviceAuth = { device: 'suite-pending-factor', token: verifiedDevice.accessToken };
                    await request('Users/Me', { auth: deviceAuth });
                    const devices = (await request('TwoFactorAuth/Devices')).data;
                    const trusted = devices.find(device => device.deviceId === 'suite-pending-factor');
                    assert(trusted, 'Native challenge trust must create a public trusted-device record');
                    const userId = guid(login.data.user.id), deviceRevision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
                    await request(`AccountHub/api/v1/security/devices/${userId}/${encodeURIComponent(trusted.id)}/revoke`, { method: 'POST', body: { commandId: randomUUID(), revision: deviceRevision, confirmation: 'REVOKE TRUST ' + userId, stepUp: { code: recovery.codes[2] } } });
                    assert(!(await request('TwoFactorAuth/Devices')).data.some(device => device.id === trusted.id), 'Revoked trust must disappear from native public state');
                    // Revoking trust is not a promise to revoke every live Jellyfin session.
                    // Session termination is the separately confirmed native Force Logout action.
                    // Target the disposable non-admin: Hub deliberately forbids self-force-logout.
                    await request('Users/Me', { auth: { token: userLogin.accessToken } });
                    const logoutTarget = guid(person.id);
                    const logoutRevision = (await request('AccountHub/api/v1/workspace')).data.data.revision;
                    await request(`AccountHub/api/v1/security/users/${logoutTarget}/force-logout`, { method: 'POST', body: { commandId: randomUUID(), revision: logoutRevision, confirmation: 'FORCE LOGOUT ' + logoutTarget, stepUp: { code: recovery.codes[3] } } });
                    await request('Users/Me', { auth: { token: userLogin.accessToken }, expected: [401, 403] });
                    console.log('PASS real native recovery-code proof/consumption/replay rejection, pending challenge rejection, native challenge completion, trusted-device revocation and native session termination.');
                } finally {
                    recovery.codes?.fill(null);
                    if (verifiedDevice) verifiedDevice.accessToken = verifiedDevice.deviceToken = null;
                }
            }
            await request('AccountHub/api/v1/workspace', { auth: null, expected: [401, 403] });
            await request('AccountHub/api/v1/security/jellyfin-security', { method: 'POST', auth: null, raw, headers, expected: 202 });
            pendingLogin.challengeToken = pendingLogin.challengePageUrl = pendingLogin.enrollmentPageUrl = null;
            enrollment.secretKey = enrollment.manualEntryKey = enrollment.qrCodeBase64 = null; proofCommand.stepUp.code = null;
            console.log('PASS native disposable self-enrollment, invalid-proof denial, fresh real TOTP authorization, completed-command retry and proof replay rejection with no second effect.');
            console.log('PASS real native login requires 2FA without minting a Jellyfin token; anonymous Hub reads remain denied while token-free signed ingress works.');
        }
    }
    }
    if (!has('hub') && libraryFixture) await testLibraryAdditions();
    if (!has('hub') && has('discord') && option('security') && process.argv.includes('--proof')) {
        assert(!liveDiscord, 'Standalone Security authorization acceptance requires a disposable non-live fixture');
        await verifyDiscordTransportSettings({ request, totp, administratorId: login.data.user.id });
        console.log('PASS standalone Discord operational settings with an enrolled native Security factor: administrator writes without fresh proof, anonymous/ordinary/API-key denial without changes, and stale revision rejection; no Hub.');
    }
    if (databaseSafety) {
        const identities = async () => (await request('Users')).data.map(user => ({ id: user.id, name: user.name, policy: user.policy })).sort((a, b) => a.id.localeCompare(b.id));
        const before = await identities();
        const revision = has('hub') ? (await request('AccountHub/api/v1/workspace')).data.data.revision : null;
        docker('kill', '--signal=KILL', name);
        docker('start', name);
        // Docker may allocate a different ephemeral host port when a container starts again.
        base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
        await until(async () => { try { return (await request('System/Info/Public', { auth: null, expected: null })).status === 200; } catch { return false; } }, 'native restart after abrupt termination');
        if (has('hub')) await until(async () => { try { return (await request('AccountHub/api/v1/workspace', { expected: null })).status === 200; } catch { return false; } }, 'Hub database recovery after restart');
        assert.deepEqual(await identities(), before, 'Native identities and policies must survive abrupt restart unchanged');
        if (has('hub')) assert.equal((await request('AccountHub/api/v1/workspace')).data.data.revision, revision, 'Hub revision must survive restart');
        docker('stop', '--time=30', name);
        const checker = await readFile(new URL('./check-fixture-databases.py', import.meta.url), 'utf8');
        const result = JSON.parse(docker('run', '--rm', '--network=none', '--read-only', '--tmpfs', '/tmp:rw,noexec,nosuid,size=512m', '--mount', `type=bind,source=${join(root, 'config')},target=/fixture,readonly`, 'python:alpine', 'python', '-c', checker));
        await writeFile(join(root, 'database-safety.json'), JSON.stringify(result, null, 2));
        console.log('PASS abrupt restart preserves native identities/policies and Hub revision; read-only SQLite integrity, foreign keys and native ID uniqueness:', result.length, 'databases.');
    }
    if (storageRecovery) {
        docker('stop', '--time=30', name);
        const move=(source,destination)=>moveFixtureState(join(root,'config'),source,destination,{container:name,docker});
        const database = join(root, 'config', 'plugins', 'configurations', 'AccountHub', 'account-hub.db');
        const moved = [];
        const exists = async path => { try { await stat(path); return true; } catch (error) { if (error.code === 'ENOENT') return false; throw error; } };
        try {
            for (const suffix of ['', '-wal', '-shm', '-journal']) if (await exists(database + suffix)) { await move(database + suffix, database + suffix + '.preserved'); moved.push(suffix); }
            assert(moved.includes(''), 'Expected an initialized owned Hub database');
            docker('start', name); base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
            await until(async () => { try { return (await request('System/Info/Public', { auth: null, expected: null })).status === 200; } catch { return false; } }, 'native startup with missing Hub database');
            const health = await request('AccountHub/api/v1/health', { expected: 503 });
            assert.equal(health.data.data.ready, false); assert.equal(health.data.data.errorCode, 'storage_recovery_required');
            assert(!await exists(database), 'No module may silently create a replacement Hub database');
        } finally {
            docker('stop', '--time=30', name);
            for (const suffix of ['', '-wal', '-shm', '-journal']) if (await exists(database + suffix)) await move(database + suffix, database + suffix + '.unexpected');
            for (const suffix of moved) await move(database + suffix + '.preserved', database + suffix);
        }
        docker('start', name); base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
        await until(async () => { try { return (await request('AccountHub/api/v1/health', { expected: null })).status === 200; } catch { return false; } }, 'Hub recovery after original database restore');
        console.log('PASS missing Hub database leaves native Jellyfin available, refuses replacement state, and recovers after original fixture restoration.');
        {
            const failure=await request('AccountHub/api/v1/workspace',{auth:null,expected:[401,403]});
            const diagnosticId=failure.headers.get('X-Suite-Error-Id');assert.match(diagnosticId||'',/^[a-f0-9-]{36}$/i);
            const query='SuiteDiagnostics/api/v1/errors?id='+diagnosticId;
            assert.equal((await request(query)).data.data.items.length,1,'Expected an existing retained fixture diagnostic');
            const directory=join(root,'config','plugins','configurations','SuiteDiagnostics'),file=join(directory,'diagnostics.db'),preserved=[];
            docker('stop','--time=30',name);
            try{
                for(const suffix of ['','-wal','-shm','-journal'])if(await exists(file+suffix)){await move(file+suffix,file+suffix+'.preserved');preserved.push(suffix);}
                assert(preserved.includes(''),'Expected an initialized owned diagnostics database');
                assert.equal(docker('inspect','--format','{{.State.Running}}',name),'false');
                docker('run','--rm','--network=none','--read-only','--mount',`type=bind,source=${directory},target=/fixture`,'python:alpine','python','-c','from pathlib import Path; p=Path("/fixture/diagnostics.db"); assert not p.exists() and not p.is_symlink(); p.touch(exist_ok=False)');
                docker('start',name);base=`http://127.0.0.1:${docker('port',name,'8096/tcp').split(':').at(-1)}/suite`;
                await until(async()=>{try{return(await request('AccountHub/api/v1/workspace',{expected:null})).status===200;}catch{return false;}},'native and Hub startup with replaced diagnostics storage');
                const unavailable=await request(query,{expected:503});assert.equal(unavailable.data.error.code,'diagnostics_unavailable');
                docker('run','--rm','--network=none','--read-only','--mount',`type=bind,source=${directory},target=/fixture,readonly`,'python:alpine','python','-c','import sqlite3; c=sqlite3.connect("file:/fixture/diagnostics.db?mode=ro",uri=True); assert c.execute("SELECT count(*) FROM sqlite_master WHERE type=\'table\' AND name NOT GLOB \'sqlite_*\'").fetchone()[0]==0; c.close()');
            }finally{
                docker('stop','--time=30',name);
                for(const suffix of ['','-wal','-shm','-journal'])if(await exists(file+suffix))await move(file+suffix,file+suffix+'.unexpected');
                for(const suffix of preserved)await move(file+suffix+'.preserved',file+suffix);
            }
            docker('start',name);base=`http://127.0.0.1:${docker('port',name,'8096/tcp').split(':').at(-1)}/suite`;
            await until(async()=>{try{return(await request(query,{expected:null})).status===200;}catch{return false;}},'diagnostics recovery after original fixture restore');
            assert.equal((await request(query)).data.data.items.length,1,'Original diagnostic history must survive unchanged');
            console.log('PASS an empty replacement diagnostics database fails closed without recreating history; native/Hub stay available and original diagnostic history restores.');
        }
        if (has('syncplay') && has('notifications')) {
            const endpoint = 'PrivateSyncPlay/admin/account-hub/v1/';
            const history = async () => (await request('AccountHub/api/v1/audit/query', { method: 'POST', body: { eventType: 'syncplay.policy.changed', limit: 100 } })).data.data.items;
            const before = new Set((await history()).map(row => row.event.eventId));
            const notificationDatabase = join(root, 'config', 'plugins', 'configurations', 'Notifications', 'notifications.db');
            const preserved = [];
            docker('stop', '--time=30', name);
            try {
                for (const suffix of ['', '-wal', '-shm', '-journal']) if (await exists(notificationDatabase + suffix)) {
                    await move(notificationDatabase + suffix, notificationDatabase + suffix + '.preserved'); preserved.push(suffix);
                }
                assert(preserved.includes(''), 'Expected an initialized owned Notifications database');
                docker('start', name); base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
                await until(async () => { try { return (await request(endpoint + 'settings', { expected: null })).status === 200; } catch { return false; } }, 'SyncPlay startup with unavailable Notifications');
                await request('AccountHub/api/v1/workspace');
                const current = (await request(endpoint + 'settings')).data.data;
                await request(endpoint + 'settings', { method: 'PUT', body: { revision: current.revision, commandId: randomUUID(), settings: {
                    hubIntegrationEnabled: true, publishAudit: true, notificationMode: 'Hub', nativeNotifications: !current.settings.nativeNotifications
                } } });
                await until(async () => (await history()).some(row => !before.has(row.event.eventId)), 'SyncPlay audit acknowledgment while Notifications is unavailable');
                assert(!await exists(notificationDatabase), 'Unavailable Notifications must not recreate its missing database');
            } finally {
                docker('stop', '--time=30', name);
                for (const suffix of ['', '-wal', '-shm', '-journal']) if (await exists(notificationDatabase + suffix)) await move(notificationDatabase + suffix, notificationDatabase + suffix + '.unexpected');
                for (const suffix of preserved) await move(notificationDatabase + suffix + '.preserved', notificationDatabase + suffix);
            }
            docker('start', name); base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
            await until(async () => { try { return (await request('Notifications/api/v1/settings/notifications', { expected: null })).status === 200; } catch { return false; } }, 'Notifications recovery after original database restore');
            console.log('PASS SyncPlay commits audit to Hub while Notifications storage is unavailable, without replacement storage; the original Notifications fixture restores.');
        }
        if (has('automatic')) {
            const endpoint = 'DeletionQueue/admin/rules';
            const historyEndpoint = 'DeletionQueue/admin/requests?view=closed';
            const original = (await request(endpoint)).data.configuration;
            const saved = (await request(endpoint, { method: 'PUT', body: { configuration: original, confirmAutomation: false } })).data;
            const file = join(root, 'config', 'data', 'automatic-deletion-requests', 'rules.sqlite3');
            assert(await exists(file + '.installed'), 'Rule state must retain its installation marker');
            docker('stop', '--time=30', name);
            const preservedRules = [];
            for (const suffix of ['', '-wal', '-shm', '-journal']) if (await exists(file + suffix)) {
                await move(file + suffix, file + suffix + '.preserved');
                preservedRules.push(suffix);
            }
            assert(preservedRules.includes(''), 'Expected the established rules database');
            try {
                docker('start', name); base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
                await until(async () => { try { return (await request('System/Info/Public', { auth: null, expected: null })).status === 200; } catch { return false; } }, 'native startup with missing rule state');
                const read = await request(endpoint, { expected: 503 });
                assert.equal(read.data.code, 'OperationUnavailable');
                const write = await request(endpoint, { method: 'PUT', body: { configuration: saved, confirmAutomation: false }, expected: 503 });
                assert.equal(write.data.code, 'OperationUnavailable');
                await request(historyEndpoint);
                assert(!await exists(file), 'Missing rule state must not silently reset configuration or receipts');
                assert(await exists(file + '.installed'), 'Rule state must retain its installation marker while unavailable');
            } finally {
                docker('stop', '--time=30', name);
                for (const suffix of ['', '-wal', '-shm', '-journal'])
                    if (await exists(file + suffix)) await move(file + suffix, file + suffix + '.unexpected');
                for (const suffix of preservedRules) await move(file + suffix + '.preserved', file + suffix);
            }
            docker('start', name); base = `http://127.0.0.1:${docker('port', name, '8096/tcp').split(':').at(-1)}/suite`;
            await until(async () => { try { return (await request(endpoint, { expected: null })).status === 200; } catch { return false; } }, 'rule state recovery after original restoration');
            assert.deepEqual((await request(endpoint)).data.configuration, saved);
            console.log('PASS missing automatic-rule state rejects reads/writes without replacing storage; Queue History stays available and restoring the original fixture recovers the saved rules.');
        }
    }
    if (interactiveDiscord) {
        liveStage = 'human interactive commands';
        assert(has('hub') && (humanAccounts||has('syncplay')), 'Interactive acceptance requires Hub; watch-party checks additionally need Private SyncPlay');
        if (discordTunnel) {
            liveStage='human tunnel startup';
            temporaryTunnel = await startDiscordTunnel(name, (...args) => {
                const result = spawnSync('docker', args, { encoding: 'utf8', timeout: 180000, maxBuffer: 1024 * 1024 });
                assert.equal(result.status, 0, 'Disposable tunnel Docker operation failed (details withheld)');
                return (result.stdout + (args[0] === 'logs' ? result.stderr : '')).trim();
            });
            process.env.DISCORD_TEST_PUBLIC_BASE_URL = temporaryTunnel.origin + '/suite';
        }
        const publicBaseUrl = process.env.DISCORD_TEST_PUBLIC_BASE_URL;
        liveStage='human public HTTPS reachability';
        const nativeInfo = (await request('System/Info/Public', { auth: null })).data;
        await until(async () => {
            try {
                if (temporaryTunnel) {
                    const response = probeDiscordTunnel(temporaryTunnel.origin, (...args) => {
                        const result = spawnSync('docker', args, { encoding: 'utf8', timeout: 30000, maxBuffer: 128 * 1024 });
                        assert.equal(result.status, 0, 'Public tunnel probe failed (details withheld)');
                        return result.stdout.trim();
                    });
                    return response.status === 200 && normal(JSON.parse(response.text)).id === nativeInfo.id;
                }
                const response = await fetch(publicBaseUrl + '/System/Info/Public', { redirect: 'error', signal: AbortSignal.timeout(10000) });
                return response.ok && normal(await response.json()).id === nativeInfo.id;
            } catch { return false; }
        }, 'trusted HTTPS tunnel reaches this disposable server', 300);
        await request('AccountHub/api/v1/commands/settings.public-url', { method: 'POST', body: { commandId: randomUUID(), revision: (await request('AccountHub/api/v1/workspace')).data.data.revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE', payload: { publicBaseUrl } } });
        if(humanInvitations){
            assert(has('syncplay')&&has('notifications')&&interactiveAccount,'Human invitation acceptance requires Notifications, the native party provider and owned account');
            const template=randomUUID();
            await request('AccountHub/api/v1/group-policy/commands/group.copy-user',{method:'POST',body:{commandId:randomUUID(),revision:(await request('AccountHub/api/v1/workspace')).data.data.revision,confirmation:'CONFIRM ACCOUNT HUB CHANGE',payload:{id:template,sourceUserId:interactiveAccount.id,name:'Disposable Discord signup access'}}});
            await request('AccountHub/api/v1/invite-defaults',{method:'POST',body:{commandId:randomUUID(),revision:(await request('AccountHub/api/v1/workspace')).data.data.revision,confirmation:'CONFIRM ACCOUNT HUB CHANGE',settings:{defaultGroupId:template,discordCreationEnabled:true,allowedCreators:[guid(interactiveAccount.id)],discordExpiryMinutes:60,discordDefaultUses:1,discordMaxUses:4,discordMaxExpiryMinutes:120,dailyLimit:5}}});
            const library=(await request('Notifications/api/v1/settings/notifications/library')).data.data.settings;
            await request('Notifications/api/v1/settings/notifications/library',{method:'PUT',body:{...library,enabled:false}});
        }
        liveStage='human bot public URL configuration';
        const bridgeConfig = (await request('DiscordBridge/admin/v1/settings')).data.data;
        await request('DiscordBridge/admin/v1/settings', { method: 'PUT', body: { revision: bridgeConfig.revision, confirmation: 'CONFIRM ACCOUNT HUB CHANGE',
            settings: { ...bridgeConfig.settings, publicServerUrl: publicBaseUrl, enableSelfServiceCommands: true, enableWatchPartyCommands: true,
                ...(humanInvitations?{inviteDefaultUses:1,inviteMaxUses:4,inviteDefaultExpiryMinutes:60,inviteMaxExpiryMinutes:120,watchPartyGuests:false,watchPartyUses:2,libraryAnnouncementsEnabled:false}:{}),
                permissions: { ...bridgeConfig.settings.permissions, defaults: { ...bridgeConfig.settings.permissions.defaults, 'party.share.channel': true },users:{...bridgeConfig.settings.permissions.users,...(humanInvitations?{[guid(interactiveAccount.id)]:{'invite.create':true}}:{})} } } } });
        await until(async () => (await request('DiscordBridge/admin/v1/settings')).data.data.connected, 'interactive bot configuration reconnect');
        if(humanWindow&&discordTunnel){
            liveStage='human trusted-proxy authorization';
            // Native middleware, not a plugin bypass, must reconstruct HTTPS
            // from this explicitly trusted loopback proxy before we say ready.
            const proxyCheck=probeTrustedProxyAuth(name,new URL(publicBaseUrl).origin,interactiveAccount.token);
            console.log('Native trusted-proxy authorization status codes:',JSON.stringify(proxyCheck));
            assert.equal(proxyCheck.sameOrigin,400,'Signed-in HTTPS proxy request must reach challenge validation');
            assert([401,403].includes(proxyCheck.hostileOrigin),'Hostile browser origins must remain denied');
            console.log('PASS trusted-proxy HTTPS link-review authentication; mismatched browser origins remain denied.');
        }
        console.log('Disposable HTTPS test endpoint:', publicBaseUrl);
        liveStage='human interactive commands';
        if (!discordTunnel) console.log('Disposable reverse proxy must forward to this fixture endpoint:', base);
        if(humanInvitations){
            docker('exec',name,'/usr/lib/jellyfin-ffmpeg/ffmpeg','-hide_banner','-loglevel','error','-f','lavfi','-i','testsrc2=size=640x360:rate=24','-f','lavfi','-i','sine=frequency=440','-t','300','-c:v','libx264','-preset','ultrafast','-g','48','-pix_fmt','yuv420p','-c:a','aac','/media/movies/Human watch party (2026).mp4');
            await request('Library/Refresh',{method:'POST',expected:204});
            await until(async()=>(await request('Items?Recursive=true&IncludeItemTypes=Movie')).data.items.some(item=>item.name.includes('Human watch party')),'synthetic native watch-party media scan');
            interactiveReadiness={status:'ready',scope:'native-signup-and-watchparty-human-acceptance',publicBaseUrl,loginUrl:publicBaseUrl+'/web/index.html#/login',username:interactiveAccount.username,password:interactiveAccount.password,botUsername:bridgeConfig.botUsername,botId:bridgeConfig.botId,expiresAt:new Date(Date.now()+humanWaitMinutes*60000).toISOString()};
            await writeFile(resolve(readyFile),JSON.stringify(interactiveReadiness,null,2),{flag:'wx'});readyCreated=true;
            console.log('READY for real human Discord invitation commands. In the dedicated guild use /help, /link and confirm the disposable account, /status; /invite uses:5 must be rejected; /invite uses:2 expires-in-minutes:60 must create a signup link. Redeem it twice using distinct test usernames, verify a third use is denied. Start Human watch party on a real native Jellyfin device, run /watchparty in the approved test channel and /watchparty user:@user for the consenting configured recipient. Inspect privacy and redeem both native links. Do not post passwords, bearer links or proof codes in logs/chat. No interactions are forged or replayed.');
        }else if(humanAccounts){
            assert(interactiveAccount,'Disposable human account was not initialized');
            if(readyFile){interactiveReadiness={status:'ready',publicBaseUrl,loginUrl:publicBaseUrl+'/web/index.html#/login',username:interactiveAccount.username,password:interactiveAccount.password,botUsername:bridgeConfig.botUsername,botId:bridgeConfig.botId,serverReference:bridgeConfig.instanceCode,expiresAt:new Date(Date.now()+humanWaitMinutes*60000).toISOString()};await writeFile(resolve(readyFile),JSON.stringify(interactiveReadiness,null,2),{flag:'wx'});readyCreated=true;}
            console.log('READY for human account acceptance. Use the configured consenting Discord account in the test guild/channel: /link, open the private link, sign in to the disposable suite-user account and Review/Confirm; /status; /reset; open the bot DM, choose a NEW test-only password, then sign in with it. Never paste bearer links or chosen passwords into logs/chat. This fixture expires in '+humanWaitMinutes+' minutes.');
        }else console.log('ACTION REQUIRED in the disposable Discord guild: execute /help, /status, /link, complete verified linking to this disposable Jellyfin server, then /watchparty twice: once with @user for the configured consenting test recipient and once with no options in the approved test channel. Use no other destinations. Inspect both messages privately. Do not paste bearer links, passwords or proof codes into logs/chat. No commands are forged or automatically replayed.');
        let linkedVerified=false,nextAudit=0;const humanStarted=Date.now();
        await until(async () => {
            const counters = (await request('DiscordBridge/admin/v1/settings')).data.data.interactions || {};
            if(humanInvitations){
                if(!invitationInteractionsCompleted(counters)||Date.now()<nextAudit)return false;nextAudit=Date.now()+3000;
                const self=(await request('AccountHub/api/v1/self',{auth:{token:interactiveAccount.token}})).data.data;
                if(!self.discordLinked||self.discordId!==process.env.DISCORD_TEST_RECIPIENT_ID)return false;
                const invites=(await request('AccountHub/api/v1/invites?limit=100')).data.data.items;
                return invitationRedemptionCompleted(invites,interactiveAccount.id,humanStarted);
            }
            if(!humanAccounts)return interactionsCompleted(counters);
            if(!accountInteractionsCompleted(counters)||Date.now()<nextAudit)return false;nextAudit=Date.now()+3000;
            if(!linkedVerified){
                // Inspect only owned plugin link state, read-only, and return one
                // Boolean. Never read native factors, message bodies or secrets.
                // SQLite may need a new shared-memory file to read WAL. Keep
                // original storage read-only and let SQLite open a private tmpfs
                // snapshot instead; never checkpoint or modify live fixture data.
                const script="import sqlite3,sys,tempfile,shutil,pathlib; t=tempfile.TemporaryDirectory(); src=pathlib.Path('/fixture/account-hub.db'); dst=pathlib.Path(t.name)/'snapshot.db'; shutil.copyfile(src,dst); wal=pathlib.Path(str(src)+'-wal'); shutil.copyfile(wal,str(dst)+'-wal') if wal.exists() else None; c=sqlite3.connect(dst); print(c.execute('SELECT COUNT(*) FROM linked_accounts WHERE JellyfinUserId=? AND DiscordUserId=?',(sys.argv[1],sys.argv[2])).fetchone()[0]); c.close(); t.cleanup()";
                linkedVerified=docker('run','--rm','--network=none','--read-only','--tmpfs','/tmp:rw,noexec,nosuid,size=32m','--mount',`type=bind,source=${join(root,'config','plugins','configurations','AccountHub')},target=/fixture,readonly`,'python:alpine','python','-c',script,interactiveAccount.id.replaceAll('-',''),process.env.DISCORD_TEST_RECIPIENT_ID)==='1';
                if(!linkedVerified)return false;
            }
            const rows=(await request('AccountHub/api/v1/audit/query',{method:'POST',body:{eventType:'password.reset',limit:50}})).data.data.items;
            if(!accountResetCompleted(rows,interactiveAccount.id,humanStarted))return false;
            await request('Users/Me',{auth:{token:interactiveAccount.token},expected:[401,403]});
            await request('Users/AuthenticateByName',{method:'POST',auth:{device:'human-old-password-check'},body:{Username:interactiveAccount.username,Pw:interactiveAccount.password},expected:401});
            return true;
        }, humanInvitations?'actual invitation handlers, native verified link, bounded signup options and two completed native signups':humanAccounts?'human /link confirmation, private /reset delivery and completed native password reset':'human-invoked Discord self-service and selected-destination watch-party delivery',humanWindow?humanWaitMinutes*60:600);
        if(humanInvitations){
            interactiveReadiness.status='signup-verified-awaiting-party-and-privacy-confirmation';await writeFile(resolve(readyFile),JSON.stringify(interactiveReadiness,null,2));
            await until(async()=>{try{return invitationHumanConfirmed(JSON.parse(await readFile(resolve(readyFile)+'.complete','utf8')));}catch(error){if(error.code==='ENOENT'||error instanceof SyntaxError)return false;throw error;}},'explicit human confirmation of third-use denial, native channel/DM redemption and recipient privacy',Math.max(1,Math.ceil((Date.parse(interactiveReadiness.expiresAt)-Date.now())/1000)));
            console.log('PASS real human invitation command handlers, exact native Discord link, owner-bounded two-use/60-minute signup issuance and two native signups; third-use denial, both native party redemptions and recipient privacy are human-confirmed, not automated client certification.');
        }
        if(humanAccounts){
            interactiveReadiness.status='reset-verified-awaiting-signin-confirmation';await writeFile(resolve(readyFile),JSON.stringify(interactiveReadiness,null,2));
            console.log('Human reset and old-session revocation verified. Sign in with your NEW password, then tell the operator you have finished. The fixture remains available until the original expiry.');
            await until(async()=>{try{return(await readFile(resolve(readyFile)+'.complete','utf8')).trim()==='confirmed';}catch(error){if(error.code==='ENOENT')return false;throw error;}},'human confirmation of new-password native sign-in',Math.max(1,Math.ceil((Date.parse(interactiveReadiness.expiresAt)-Date.now())/1000)));
        }
        const bot = await discordApi('users/@me');
        const recent = await discordApi(`channels/${channelId}/messages?limit=100`);
        for (const message of recent) if (ownedInvitation(message, bot.id, liveStarted, publicBaseUrl)) liveMessages.push(message.id);
        if(!humanInvitations)console.log(humanAccounts?'PASS human /link confirmation for the configured consenting Discord identity, /status, private /reset delivery, completed native password reset audit, old-password denial and prior native-session revocation. New-password sign-in remains human-confirmed; no chosen password was collected.':'PASS real gateway command handlers acknowledged self-service responses and selected-destination invitation delivery; metrics retain no actor, channel, link or message payload.');
    }
    if(databaseSafety&&!storageRecovery&&(browserWorkflows||diagnosticsUi||publicOnboardingUi||publicLinkUi)){
        // The offline SQLite checker intentionally stops the fixture.
        // Browser acceptance needs a fresh native startup afterward.
        docker('start',name);base=`http://127.0.0.1:${docker('port',name,'8096/tcp').split(':').at(-1)}/suite`;
        await until(async()=>{try{return(await request('System/Info/Public',{auth:null,expected:null})).status===200;}catch{return false;}},'native startup before browser acceptance');
        if(has('hub'))await until(async()=>{try{return(await request('AccountHub/api/v1/workspace',{expected:null})).status===200;}catch{return false;}},'account startup before browser acceptance');
    }
    const browserResults = testResults();
    if(publicLinkUi){ await browserResults.run('public-link', async () => {
        // Only this newly created fixture's challenge table is seeded. This is
        // synthetic issuance, NOT a Discord command or human acceptance pass.
        const challenges=Array.from({length:3},(_,index)=>({token:randomBytes(32).toString('base64url'),discordId:String(123456789012345670n+BigInt(index)),expires:Date.now()+(index===2?-1000:300000)}));
        const input=join(root,'synthetic-link-fixture.json');await writeFile(input,JSON.stringify({challenges,...(linkFactor?{factor:linkFactor}:{})}),{flag:'wx'});
        const seed='import json,sqlite3,hashlib\nf=json.load(open("/input/synthetic-link-fixture.json"))\nc=sqlite3.connect("/data/account-hub.db",timeout=30)\nfor row in f["challenges"]: c.execute("INSERT INTO discord_challenges (TokenHash,DiscordId,ExpiresAtUnixMs,ConsumedBy) VALUES (?,?,?,NULL)",(hashlib.sha256(row["token"].encode()).hexdigest(),row["discordId"],row["expires"]))\nc.commit()\nc.close()';
        try{
            docker('run','--rm','--network=none','--read-only','--mount',`type=bind,source=${root},target=/input,readonly`,'--mount',`type=bind,source=${join(root,'config','plugins','configurations','AccountHub')},target=/data`,'python:alpine','python','-c',seed);
            await mkdir(join(root,'link-screenshots'),{recursive:true});
            console.log(docker('run','--rm','--network','container:'+name,'--mount',`type=bind,source=${resolve('scripts')},target=/checks,readonly`,'--mount',`type=bind,source=${input},target=/synthetic-link-fixture.json,readonly`,'--mount',`type=bind,source=${join(root,'link-screenshots')},target=/evidence`,'--env','ADMIN_SCREENSHOTS=/evidence','--env','DISPOSABLE_THEME_TEST=true','--env','THEME_TEST_BASE_URL=http://127.0.0.1:8096/suite','mcr.microsoft.com/playwright:v1.66.1-noble@sha256:6e51ecafc37cbc4a35e851b5610767561f89e7f0de7d2e91032b74a24f854199','/bin/sh','/checks/run-public-link-acceptance.sh'));
        }finally{await rm(input,{force:true});if(linkFactor)linkFactor.secret=null;}
    }); }
    if(publicOnboardingUi){ await browserResults.run('public-onboarding', async () => {
        await mkdir(join(root,'signup-screenshots'),{recursive:true});
        console.log(docker('run','--rm','--network','container:'+name,'--mount',`type=bind,source=${resolve('scripts')},target=/checks,readonly`,'--mount',`type=bind,source=${join(root,'signup-screenshots')},target=/evidence`,'--env','ADMIN_SCREENSHOTS=/evidence','--env','DISPOSABLE_THEME_TEST=true','--env','THEME_TEST_BASE_URL=http://127.0.0.1:8096/suite','mcr.microsoft.com/playwright:v1.66.1-noble@sha256:6e51ecafc37cbc4a35e851b5610767561f89e7f0de7d2e91032b74a24f854199','/bin/sh','/checks/run-public-onboarding-acceptance.sh'));
    }); }
    if(diagnosticsUi){ await browserResults.run('diagnostics', async () => {
        const member=(await nativeFixtureUser({Name:'diagnostics-ui-member'})).data;
        await request(`Users/${member.id}/Password`,{method:'POST',body:{CurrentPw:'',NewPw:'Disposable-Diagnostics-Only-6328!',ResetPassword:false},expected:204});
        await request(`Users/${member.id}/Policy`,{method:'POST',body:{...member.policy,isHidden:true},expected:204});
        await mkdir(join(root,'diagnostics-screenshots'),{recursive:true});
        const startPage=has('notifications')?'Notifications':{hub:'AccountHub',discord:'DiscordBridge',deletion:'DeletionQueueAdmin',syncplay:'privateSyncPlay'}[selected[0]];
        const output=docker('run','--rm','--network','container:'+name,'--mount',`type=bind,source=${resolve('scripts')},target=/checks,readonly`,'--mount',`type=bind,source=${join(root,'diagnostics-screenshots')},target=/evidence`,'--env','ADMIN_SCREENSHOTS=/evidence','--env','DISPOSABLE_THEME_TEST=true','--env','THEME_TEST_BASE_URL=http://127.0.0.1:8096/suite','--env','DIAGNOSTICS_START_PAGE='+startPage,'mcr.microsoft.com/playwright:v1.66.1-noble@sha256:6e51ecafc37cbc4a35e851b5610767561f89e7f0de7d2e91032b74a24f854199','/bin/sh','/checks/run-diagnostics-acceptance.sh');
        console.log(output);
    }); }
    if (browserWorkflows) { await browserResults.run('scoped-browser-commands', async () => {
        const output = docker('run', '--rm', '--network', 'container:' + name,
            '--mount', `type=bind,source=${resolve('scripts')},target=/checks,readonly`,
            '--env', 'DISPOSABLE_BROWSER_TEST=true', '--env', 'BROWSER_TEST_BASE_URL=http://127.0.0.1:8096/suite',
            'mcr.microsoft.com/playwright:v1.66.1-noble@sha256:6e51ecafc37cbc4a35e851b5610767561f89e7f0de7d2e91032b74a24f854199',
            '/bin/sh', '/checks/run-browser-workflows.sh');
        const line = output.split(/\r?\n/).find(line => line.startsWith('{"checks":'));
        assert(line, 'Browser check result missing');
        const result = JSON.parse(line);
        assert.deepEqual(result.checks, ['queue-consent', 'queue-approval', 'rule-draft-navigation']);
        assert(result.scopedCommands && result.syntheticEffectsOnly, 'Browser command coverage incomplete');
        await writeFile(join(root, 'browser-results.json'), JSON.stringify(result, null, 2));
        console.log('PASS installed consent/approval command scope and automatic-rule draft restoration through native Back/Forward.');
    }); }
    if (invitationProfiles) { await browserResults.run('invitation-profiles', async () => {
        const member = (await nativeFixtureUser({ Name: 'profile-invite-creator' })).data;
        const other = (await nativeFixtureUser({ Name: 'profile-other-user' })).data;
        const memberSession = (await request('Users/AuthenticateByName', { method: 'POST', auth: {}, body: { Username: member.name, Pw: '' } })).data;
        const otherSession = (await request('Users/AuthenticateByName', { method: 'POST', auth: {}, body: { Username: other.name, Pw: '' } })).data;
        const memberAuth = { token: memberSession.accessToken }, otherAuth = { token: otherSession.accessToken };
        const revision = async () => (await request('AccountHub/api/v1/workspace')).data.data.revision;
        const mutate = async (path, payload, auth = admin, expected = 200) => request('AccountHub/api/v1/' + path, { method: 'POST', auth, expected, body: { ...payload, commandId: randomUUID(), revision: await revision(), confirmation: 'CONFIRM ACCOUNT HUB CHANGE' } });
        const beforeAccess = (await request('Users/' + member.id)).data.policy;
        const additionalAccess = { EnableLiveTvAccess: !beforeAccess.enableLiveTvAccess, EnableSubtitleManagement: !beforeAccess.enableSubtitleManagement };
        const accessResult = (await mutate('commands/policy.apply', { payload: { userIds: [guid(member.id)], managedFields: additionalAccess } })).data.data;
        assert.equal(accessResult.outcomes[0].status, 'applied', 'Additional per-person settings must reach the native managed writer');
        const afterAccess = (await request('Users/' + member.id)).data.policy;
        assert.equal(afterAccess.enableLiveTvAccess, additionalAccess.EnableLiveTvAccess); assert.equal(afterAccess.enableSubtitleManagement, additionalAccess.EnableSubtitleManagement);
        assert.equal(afterAccess.enableContentDeletion, beforeAccess.enableContentDeletion); assert.equal(afterAccess.isAdministrator, false);
        await mutate('commands/policy.apply', { payload: { userIds: [guid(member.id)], managedFields: { EnableLiveTvAccess: beforeAccess.enableLiveTvAccess, EnableSubtitleManagement: beforeAccess.enableSubtitleManagement } } });
        await request('AccountHub/api/v1/seerr/jobs?userId=' + member.id, { auth: memberAuth, expected: 403 });
        const personJobs = (await request('AccountHub/api/v1/seerr/jobs?userId=' + member.id)).data.data;
        assert(personJobs.items.every(job => guid(job.userId) === guid(member.id)), 'Per-person modal jobs must remain native-ID scoped');
        await request('AccountHub/api/v1/seerr/jobs?userId=00000000-0000-0000-0000-000000000000', { expected: 400 });
        await request('AccountHub/api/v1/invitation-policy', { auth: null, expected: [401,403] });
        await request('AccountHub/api/v1/invitation-policy', { auth: memberAuth, expected: 403 });
        await mutate('invitation-policy/owner', { ownerConfirmed: true });
        const owner = (await request('AccountHub/api/v1/invitation-policy')).data.data;
        assert(owner.isOwner && owner.ownerId, 'Owner claim must be native-account bound');
        const connection = (await request('AccountHub/api/v1/seerr/connection')).data.data;
        assert.deepEqual(connection.permissionCatalog, owner.seerrPermissionCatalog, 'Account and invitation editors must share the reviewed permission contract');
        assert(connection.permissionCatalog.some(p => p.value === 32) && !connection.permissionCatalog.some(p => p.value === 2), 'Managed catalog must offer Request but never Admin');
        assert.equal(connection.keyConfigured, false, 'This fixture must not contain a Seerr credential');
        await mutate('settings/secrets/seerr.apiKey', { secret: 'owned-synthetic-key-never-dispatch', expectedEndpoint: 'https://not-the-reviewed-endpoint.invalid' }, admin, 409);
        assert.equal((await request('AccountHub/api/v1/seerr/connection')).data.data.keyConfigured, false, 'Endpoint mismatch must not store the proposed credential');
        const linksPath = 'AccountHub/api/v1/seerr/links?userIds=' + member.id + '&userIds=' + member.id + '&userIds=' + other.id;
        await request(linksPath, { auth: null, expected: [401,403] });
        await request(linksPath, { auth: memberAuth, expected: 403 });
        const savedLinks = (await request(linksPath)).data.data.items;
        assert.equal(savedLinks.length, 2, 'Saved-link summaries deduplicate native identities');
        assert(savedLinks.every(link => link.seerrId === null && link.jobs.length === 0), 'Listing identities must not import or invent a link');
        for (const query of ['', '?userIds=invalid', '?userIds=00000000-0000-0000-0000-000000000000', '?' + Array.from({length:101}, () => 'userIds=' + member.id).join('&')])
            await request('AccountHub/api/v1/seerr/links' + query, { expected: 400 });
        await mutate('invitation-policy/owner', { ownerConfirmed: true }, admin, 409);
        const profileId = randomUUID(), templateId = randomUUID(), replacementId = randomUUID();
        const seerrPolicy = {permissions:32,movieQuota:{limit:5,days:7},tvQuota:{limit:10,days:7}};
        const saveTemplate = (id, name, managedFields, allowInvitationCreation, seerr) => mutate('group-policy/commands/group.save', {
            payload: { id, groupRevision:0, name, description:'', managedFields, settings:{version:1,allowInvitationCreation,seerr} }
        });
        await saveTemplate(templateId, 'Invitation access', {MaxActiveSessions:3}, true, seerrPolicy);
        await saveTemplate(replacementId, 'Replacement access', {MaxActiveSessions:4}, false, null);
        const creator = (await request('AccountHub/api/v1/group-policy/users/'+guid(member.id)+'/drift')).data.data;
        await mutate('group-policy/commands/assign',{payload:{userId:guid(member.id),assignmentRevision:creator.revision,groupId:templateId,groupRevision:1,overrides:creator.overrides}});
        const settings = { version:1, defaultAllowed:false, defaultProfileId:profileId, defaultApproval:false, mandatoryApproval:true,
            profiles:[{id:profileId,name:'Disposable profile',groupId:templateId,minUses:1,maxUses:2,defaultUses:1,minExpiryMinutes:15,maxExpiryMinutes:120,defaultExpiryMinutes:60,dailyLimit:5,approval:false,requireDiscord:false,seerr:null}],users:[] };
        await mutate('invitation-policy', { settings });
        await mutate('invitation-policy', { settings }, memberAuth, 403);
        const options = (await request('AccountHub/api/v1/self/invites/options', {auth:memberAuth})).data.data;
        assert(options.effective.allowed && options.profile.id===profileId && options.profiles===null, 'Member must receive only the assigned profile');
        await mutate('self/invites', {uses:1,expiresInMinutes:60,profileId}, memberAuth,403);
        await mutate('self/invites', {uses:3,expiresInMinutes:60}, memberAuth,400);
        const livePath = 'AccountHub/api/v1/self/invites/live';
        await request(livePath, {auth:null, expected:[401,403]});
        const stopLive = new AbortController();
        const liveSignal = AbortSignal.any([stopLive.signal, AbortSignal.timeout(25_000)]);
        async function openLive(auth) {
            const response = await fetch(`${base}/${livePath}`, {signal:liveSignal,
                headers:{Authorization:`MediaBrowser Token="${auth.token}"`}});
            assert.equal(response.status, 200);
            assert.match(response.headers.get('Content-Type'), /^text\/event-stream/);
            const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
            let pending = '';
            return async () => {
                while (!pending.includes('\n\n')) {
                    const {value, done} = await reader.read();
                    assert(!done, 'Invitations stream ended');
                    pending += value;
                    assert(pending.length < 4096);
                }
                const end = pending.indexOf('\n\n'), frame = pending.slice(0, end);
                pending = pending.slice(end + 2);
                return frame;
            };
        }
        let pending;
        try {
            const streams = await Promise.all([admin, memberAuth, otherAuth].map(openLive));
            assert.deepEqual(await Promise.all(streams.map(next => next())), Array(3).fill('data: ready'));
            const otherFrame = streams[2]().then(() => 'received', error => {
                if (stopLive.signal.aborted && error.name === 'AbortError') return 'closed';
                throw error;
            });
            // Keep rejection handled even when a prerequisite below fails.
            void otherFrame.catch(() => {});
            pending = (await mutate('self/invites',{uses:1,expiresInMinutes:60},memberAuth)).data.data;
            assert.deepEqual(await Promise.all([streams[0](), streams[1]()]), ['data: changed', 'data: changed']);
            await wait(500);
            stopLive.abort();
            assert.equal(await otherFrame, 'closed', 'Other members receive no invitation invalidation');
            console.log('PASS installed invitation live updates: authenticated, requester and administrator scoped, and no cross-account event.');
        } finally { stopLive.abort(); }
        assert.equal(pending.result.status,'pending_approval');assert.equal(pending.oneTimeLink,null);
        await request('AccountHub/api/v1/invites/pending', {auth:null,expected:[401,403]});
        await request('AccountHub/api/v1/invites/pending', {auth:memberAuth,expected:403});
        const review = (await request('AccountHub/api/v1/invites/pending?limit=25')).data.data.items;
        assert(review.some(i=>i.id===pending.result.id && i.createdByName===member.name));
        assert(review.every(i=>i.status==='pending_approval' && !i.oneTimeLink));
        assert((await request('AccountHub/api/v1/self/invites',{auth:memberAuth})).data.data.items.some(i=>i.id===pending.result.id));
        assert(!(await request('AccountHub/api/v1/self/invites',{auth:otherAuth})).data.data.items.some(i=>i.id===pending.result.id));
        await mutate('self/invites/'+pending.result.id+'/approve',{},memberAuth,403);
        await mutate('self/invites/'+pending.result.id+'/resend',{},otherAuth,403);
        let approvalSnapshot;
        if (has('notifications')) {
            let notice;
            await until(async () => {
                notice = (await request('Notifications/api/v1/notifications')).data.data.notifications
                    .find(n => n.event?.eventId === pending.result.id);
                return notice;
            }, 'administrator approval notification', 90);
            assert.equal(notice.event.title, 'Invitation request');
            assert.equal(notice.event.details, 'Requested by: profile-invite-creator\nSignups: 1\nExpires: 60 min after opening the link\nAccess template: Invitation access');
            assert(notice.event.link.endsWith('&invite=' + pending.result.id));
            assert.deepEqual(notice.event.commands.map(command => [command.id, command.label, command.interactive]),
                [['approve', 'Accept', true], ['deny', 'Reject', true]]);
            const ordinary = (await request('Notifications/api/v1/notifications', { auth: memberAuth })).data.data.notifications;
            assert(!ordinary.some(n => n.event?.eventId === pending.result.id));
            const approve = notice.event.commands[0];
            await request('Notifications/api/v1/notifications/' + notice.id + '/actions', { method: 'POST', expected: 409,
                body: { id: approve.id, commandId: randomUUID(), revision: approve.revision, snapshot: approve.snapshot } });
            approvalSnapshot = approve.snapshot;
        }
        const found = (await request('AccountHub/api/v1/invites?scope=current&limit=1&focus=' + pending.result.id)).data.data;
        assert.equal(found.scope, 'pending'); assert.equal(found.items[0].id, pending.result.id);
        const approved = (await mutate('invites/'+pending.result.id+'/approve', approvalSnapshot ? { approvalSnapshot } : {})).data.data;
        assert.equal(approved.oneTimeLink, null);
        assert.equal(approved.result.linkInNotifications, true);
        if (approvalSnapshot) await mutate('invites/'+pending.result.id+'/deny', { approvalSnapshot }, admin, 409);
        assert(!(await request('AccountHub/api/v1/invites/pending')).data.data.items.some(i=>i.id===pending.result.id));
        let issued;
        if (has('notifications')) {
            const notice = await invitationLinkNotice(pending.result.id, memberAuth);
            const ownLinkPath = `AccountHub/api/v1/self/invites/${pending.result.id}/link/view`;
            const ownReveal = (auth, expected, headers) => request(ownLinkPath, { method: 'POST', auth, expected, headers });
            const currentInvite = async () => (await request('AccountHub/api/v1/self/invites', { auth: memberAuth })).data.data.items
                .find(i => i.id === pending.result.id);
            const beforeReveal = await currentInvite();
            assert.equal(beforeReveal.linkReady, true);
            assert.equal(beforeReveal.expiresAt ?? null, null);
            assert.equal(beforeReveal.expiresInMinutes, 60);
            for (const auth of [admin, otherAuth]) {
                const inbox = (await request('Notifications/api/v1/notifications', { auth })).data.data.notifications;
                assert(!inbox.some(row => row.event?.eventId === notice.event.eventId));
                await viewInvitationLink(notice, auth, 404);
                await ownReveal(auth, 404);
            }
            await ownReveal(null, [401, 403]);
            await ownReveal(memberAuth, 403, { Origin: 'https://different-origin.invalid' });
            await viewInvitationLink(notice, memberAuth, 404, randomUUID());
            await viewInvitationLink(notice, null, [401, 403]);
            const scoped = `AccountHub/api/v1/self/invites/inbox/${notice.event.eventId}/view`;
            await request(scoped, { method: 'POST', auth: memberAuth, body: { notificationId: 42 }, expected: 400 });
            await request(scoped, { method: 'POST', auth: memberAuth, body: { notificationId: notice.id },
                headers: { Origin: 'https://different-origin.invalid' }, expected: 403 });
            const reveal = notice.event.commands.find(command => command.id === 'reveal');
            await request(`Notifications/api/v1/notifications/${notice.id}/actions`, { method: 'POST', auth: memberAuth, expected: 409,
                body: { id: reveal.id, commandId: randomUUID(), revision: reveal.revision, snapshot: reveal.snapshot } });
            const attempts = await Promise.all([viewInvitationLink(notice, memberAuth, [200,404]), ownReveal(memberAuth, [200,404])]);
            assert.equal(attempts.filter(reply => reply.status === 200).length, 1, 'Inbox and My invitations share a single-use reveal');
            const first = attempts.find(reply => reply.status === 200).data.data.oneTimeLink;
            await viewInvitationLink(notice, memberAuth, 404);
            await ownReveal(memberAuth, 404);
            const afterReveal = await currentInvite();
            assert.equal(afterReveal.linkReady, false);
             assert(afterReveal.expiresAt > Date.now() + 59 * 60_000 && afterReveal.expiresAt <= Date.now() + 60 * 60_000);
            const rotate = (await mutate('self/invites/'+pending.result.id+'/resend',{},memberAuth)).data.data;
            assert.equal(rotate.oneTimeLink, null);
            assert.equal(rotate.result.linkInNotifications, true);
            assert.equal((await request('AccountHub/public/v1/invites/lookup', { method: 'POST', auth: null,
                body: { token: new URLSearchParams(new URL(first, base).hash.slice(1)).get('token') } })).data.data.valid, false);
            const replacementNotice = await invitationLinkNotice(pending.result.id, memberAuth, notice.event.eventId);
            issued = (await viewInvitationLink(replacementNotice, memberAuth)).data.data;
            assert.equal((await currentInvite()).expiresAt, afterReveal.expiresAt);
            await viewInvitationLink(replacementNotice, memberAuth, 404);
            console.log('PASS installed private invitation link inbox isolation, exact notification binding, concurrent one-time viewing, and replacement.');
        }
        const replacement = {...settings, profiles:settings.profiles.map(profile=>({...profile,groupId:replacementId}))};
        await mutate('invitation-policy',{settings:replacement});
        if (issued) {
            const token=new URLSearchParams(new URL(issued.oneTimeLink,base).hash.slice(1)).get('token');
            const username='profile-signup-'+randomUUID().slice(0,8);
            const signup=(await request('AccountHub/public/v1/invites/redeem',{method:'POST',auth:null,body:{token,claimId:randomUUID(),username,password:'Disposable-Profile-Only-7392!'}})).data.data;
            assert.equal(signup.status,'completed');
            const newUser = (await request('AccountHub/api/v1/users?search='+encodeURIComponent(username))).data.data.items.find(user=>user.username===username);
            const memberIntent = (await request('AccountHub/api/v1/group-policy/users/'+newUser.id+'/drift')).data.data;
            assert.equal(memberIntent.groupId,templateId);
            assert.equal(memberIntent.current.maxActiveSessions,3);
            const queue=(await request('AccountHub/api/v1/invitation-policy/seerr')).data.data;
            assert(queue.items.some(h=>h.state==='pending'),'Absent Seerr must leave durable pending intent without blocking Jellyfin signup');
        } else console.log('BLOCKED approved profile signup and Seerr handoff: requester link delivery requires Notifications.');
        const override={...replacement,mandatoryApproval:false,users:[{userId:guid(member.id),allowed:true,profileId:null}]};
        await mutate('invitation-policy',{settings:override});
        assert((await request('AccountHub/api/v1/self/invites/options',{auth:memberAuth})).data.data.effective.allowed);
        assert(!(await request('AccountHub/api/v1/self/invites/options',{auth:otherAuth})).data.data.effective.allowed);
        const immediate=(await mutate('self/invites',{uses:1,expiresInMinutes:60},memberAuth)).data.data;
        assert.equal(immediate.result.status,'active');assert(immediate.oneTimeLink);
        const later = (await request('AccountHub/api/v1/invites?skip=0&limit=100')).data.data.items.find(invite=>invite.id===immediate.result.id);
        assert.equal(later?.groupId,replacementId);
        await mutate('invites/'+immediate.result.id+'/deny',{},admin,400);
        await mutate('invitation-policy',{settings:{...override,mandatoryApproval:true}});
        const deniedId = (await mutate('self/invites',{uses:1,expiresInMinutes:60},memberAuth)).data.data.result.id;
        const denyPath = 'invites/'+deniedId+'/deny';
        await mutate(denyPath,{},memberAuth,403);
        await mutate(denyPath,{reason:42},admin,400);
        await mutate(denyPath,{reason:'x'.repeat(501)},admin,400);
        const reason = 'Please request a new invitation next week.';
        const decision = {commandId:randomUUID(),revision:await revision(),confirmation:'CONFIRM ACCOUNT HUB CHANGE',reason:` ${reason} `};
        const deny = (body, expected=200) => request('AccountHub/api/v1/'+denyPath,{method:'POST',auth:admin,body,expected});
        for (const _ of [0,1]) {
            const reply = (await deny(decision)).data.data;
            assert.equal(reply.result.status,'denied');
            assert.equal(reply.oneTimeLink,null);
        }
        await deny({...decision,reason:'Different reason'},409);
        for (const action of ['approve','enable','resend','revoke','deny'])
            await mutate('invites/'+deniedId+'/'+action,{},admin,400);
        assert(!(await request('AccountHub/api/v1/invites/pending')).data.data.items.some(i=>i.id===deniedId));
        const own = auth => request('AccountHub/api/v1/self/invites',{auth});
        const denied = (await own(memberAuth)).data.data.items.find(i=>i.id===deniedId);
        assert.equal(denied?.status,'denied'); assert.equal(denied.denialReason,reason);
        assert(!(await own(otherAuth)).data.data.items.some(i=>i.id===deniedId || i.denialReason===reason));
        const noReasonId = (await mutate('self/invites',{uses:1,expiresInMinutes:60},memberAuth)).data.data.result.id;
        const noReason = (await mutate('invites/'+noReasonId+'/deny',{})).data.data;
        assert.equal(noReason.result.status,'denied'); assert.equal(noReason.oneTimeLink,null);
        assert.equal((await own(memberAuth)).data.data.items.find(i=>i.id===noReasonId)?.denialReason,null);
        await mutate('invites/' + noReasonId + '/archive', {});
        const archived = (await request('AccountHub/api/v1/invites?scope=archived&limit=1&focus=' + noReasonId)).data.data;
        assert.equal(archived.scope, 'archived'); assert.equal(archived.items[0].id, noReasonId);
        const active = (await request('AccountHub/api/v1/invites?scope=current')).data.data;
        assert(active.items.every(invite => invite.status === 'active' && invite.completedUses < invite.maxUses));
        assert(!active.items.some(invite => invite.id === noReasonId));
        if (keep) {
            await mutate('invitation-policy',{settings:{...override,mandatoryApproval:true,profiles:override.profiles.map(profile=>({...profile,dailyLimit:10}))}});
            await mutate('self/invites',{uses:1,expiresInMinutes:60},memberAuth);
            await request(`Users/${member.id}/Password`, {method:'POST',body:{CurrentPw:'',NewPw:'Disposable-Profile-Review-9714!',ResetPassword:false},expected:204});
        }
        console.log('PASS installed invitation denial: native administrator only, pending only, optional bounded reason, owner isolation, idempotence and no reissue.');
        console.log('PASS installed invitation owner setup, inherited/per-user permissions, profile limits and mandatory approval' + (issued ? ', administrator notice, native signup and queued Seerr handoff.' : '.'));
    }); }
    if(keep&&has('notifications')&&!liveDiscord&&!option('security')){
        // Manual-review fixture only: remove this fixture account's synthetic test rules,
        // and enable the server capability so the first-visit device choice can be reviewed.
        await request('Notifications/api/v1/notifications/preferences',{method:'PUT',body:[]});
        const settings=(await request('Notifications/api/v1/settings/notifications/push')).data.data;
        await request('Notifications/api/v1/settings/notifications/push',{method:'PUT',body:{revision:settings.revision,enabled:true,defaultOn:false}});
        console.log('Manual-review fixture: synthetic preference rules cleared; Web Push capability enabled, device enrollment still requires consent.');
    }
    browserResults.finish();
    const nativeLog=docker('logs',name);
    assert(!(nativeLog.includes('StatusCode cannot be set because the response has already started.')&&nativeLog.includes('SuiteDiagnostics.DiagnosticsResultFilter')),'Diagnostics must not rewrite an already-started native response');
    console.log('PASS combination:', selected.join('+') || 'none', option('security') ? '+ native Security' : '(no native Security)', '— independent startup/configuration, optional-dependency health and installed-feature checks.');
    console.log('Server platform:', platform, '(ARM execution on an x64 Docker host uses emulation; this is not hardware/performance certification).');
    if (!liveDiscord) console.log('Disposable evidence:', root);
    else console.log('Live fixture passed; credential-bearing disposable state is removed during cleanup.');
    }
} catch (error) {
    if (liveDiscord) {
        if(readyFile&&!readyCreated){try{await writeFile(resolve(readyFile),JSON.stringify({status:'failed',stage:liveStage}),{flag:'wx'});}catch{}}
        try {
            const health = (await request('DiscordBridge/admin/v1/settings')).data.data.libraryHealth;
            console.error('Sanitized library queue:', JSON.stringify(Object.fromEntries(['retained', 'pending', 'uncertainDiscord', 'failed'].map(key => [key, Number(health[key])]))));
        } catch { /* No raw diagnostics or credentials. */ }
        throw Error('Live Discord fixture failed at ' + liveStage + '; sensitive details withheld.');
    }
    throw error;
} finally {
    if(readyCreated){await rm(resolve(readyFile),{force:true});await rm(resolve(readyFile)+'.complete',{force:true});}
    try { temporaryTunnel?.stop(); }
    catch { console.error('Temporary tunnel cleanup could not be verified; remove the owned jellyfin-suite-tunnel container manually.'); process.exitCode = 1; }
    try { if (started && !keep) docker('rm', '-f', name); }
    finally {
        if (liveDiscord) {
            try {
                if (interactiveDiscord) {
                    try {
                        const bot = await discordApi('users/@me');
                        const recent = await discordApi(`channels/${channelId}/messages?limit=100`);
                        for (const message of recent) if (ownedInvitation(message, bot.id, liveStarted, process.env.DISCORD_TEST_PUBLIC_BASE_URL)) liveMessages.push(message.id);
                        const recipient = process.env.DISCORD_TEST_RECIPIENT_ID;
                        if (/^\d{1,20}$/.test(recipient || '')) {
                            const dm = await discordApi('users/@me/channels', 'POST', { recipient_id: recipient });
                            const messages = await discordApi(`channels/${dm.id}/messages?limit=100`);
                            for (const message of messages) if (ownedInvitation(message, bot.id, liveStarted, process.env.DISCORD_TEST_PUBLIC_BASE_URL)) await discordApi(`channels/${dm.id}/messages/${message.id}`, 'DELETE');
                        }
                    } catch { console.error('Interactive message cleanup could not be fully verified; inspect the dedicated test channel/recipient DMs manually. No message content is logged.'); }
                }
                for (const id of new Set(liveMessages)) await discordApi(`channels/${channelId}/messages/${id}`, 'DELETE');
            }
            finally { if (rootCreated) await rm(root, { recursive: true, force: true }); }
        }
    }
    if (started && keep) console.log('Retained isolated test container:', name, 'URL:', base);
    process.removeListener('SIGINT', interrupt); process.removeListener('SIGTERM', interrupt);
}
