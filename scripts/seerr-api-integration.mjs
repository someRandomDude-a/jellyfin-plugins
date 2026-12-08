// Disposable public-API acceptance: no Seerr private-state access, .env, or CLI secrets.
import { spawnSync } from 'node:child_process';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { tmpdir } from 'node:os';
import { randomUUID, randomBytes } from 'node:crypto';
import assert from 'node:assert/strict';
import { ensureTargets, jellyfinTarget, assertRuntimeVersion, releaseVersion } from './latest-releases.mjs';
import { verifyFixturePackage } from './fixture-package-integrity.mjs';
const targets = await ensureTargets(['jellyfin', 'seerr'], { pull: ['jellyfin', 'seerr'] });
const target = jellyfinTarget(targets.jellyfin);
const suffix = randomUUID().slice(0, 8);
// Keep Node alive while undici waits on its unreferenced connection/timeout handles.
const keepAlive = setInterval(() => {}, 1000);
const network = `seerr-api-${suffix}`;
const jf = `${network}-jf`, seerr = `${network}-seerr`;
function docker(...args) {
  const r = spawnSync('docker', args, { encoding: 'utf8', timeout: 180000 });
  if (r.status !== 0) throw new Error(`Docker ${args[0]} failed (output withheld)`);
  return r.stdout.trim();
}
const sleep = ms => new Promise(r => setTimeout(r, ms));
let cookie, key;
const packages = process.argv.find(arg => arg.startsWith('--packages='))?.slice('--packages='.length);
let pluginDirectory;
let networkId, jellyfinContainer, seerrContainer;
async function api(base, path, body, method = body === undefined ? 'GET' : 'POST', auth = {}) {
  let response;
  // Startup/reconfiguration can close upstream sockets. Use fresh fixture
  // connections instead of retrying an ambiguous mutation on a stale connection.
  try { response = await fetch(base + path, { method, headers: { Connection: 'close', 'Content-Type': 'application/json', ...auth }, body: body === undefined ? undefined : JSON.stringify(body), signal: AbortSignal.timeout(30000) }); }
  catch (error) {
    const value = error.cause?.code || error.name;
    const code = /^[A-Za-z0-9_]{1,80}$/.test(value || '') ? value : 'transport_failure';
    throw new Error(`${method} ${path}: ${code} (transport details withheld)`);
  }
  if (!response.ok) {
    let code = '';
    if (path.startsWith('/AccountHub/api/v1/')) {
      try { const value = (await response.json()).error?.code; if (/^[a-z0-9_.-]{1,80}$/.test(value || '')) code = '; code=' + value; } catch { /* Never emit raw responses. */ }
    }
    throw new Error(`${method} ${path}: HTTP ${response.status}${code} (body withheld)`);
  }
  if (response.headers.get('set-cookie')) cookie = response.headers.get('set-cookie').split(';')[0];
  const text = await response.text();
  return text ? JSON.parse(text) : null;
}
async function wait(base, path) {
  for (let i = 0; i < 120; i++) {
    try { return await api(base, path); } catch { await sleep(1000); }
  }
  throw new Error(`Readiness timeout: ${path}`);
}
try {
  if (packages) {
    const directory = resolve(packages);
    const manifest = JSON.parse(await readFile(join(directory, 'manifest.json'), 'utf8'));
    const hubs = manifest.filter(plugin => plugin.name === 'Account Hub');
    assert.equal(hubs.length, 1, 'Choose one Account Hub package');
    const entry = hubs[0].versions[0];
    assert.match(entry.version, /^\d+\.\d+\.\d+\.\d+$/);
    assert.equal(entry.targetAbi, target.abi);
    const archive = join(directory, `AccountHub-${entry.version}-linux-x64.zip`);
    await verifyFixturePackage(archive, entry.checksum);
    pluginDirectory = await mkdtemp(join(process.env.RUNNER_TEMP || tmpdir(), 'seerr-plugin-'));
    const extracted = spawnSync(process.env.PWSH || 'pwsh', ['-NoProfile', '-CommandWithArgs', '[IO.Compression.ZipFile]::ExtractToDirectory($args[0],$args[1])', archive, join(pluginDirectory, 'plugins', `Account Hub_${entry.version}`)], { encoding: 'utf8' });
    assert.equal(extracted.status, 0, 'Hub fixture extraction failed (output withheld)');
  }
  networkId = docker('network', 'create', network);
  // Seed an anonymous Docker volume before startup. Jellyfin can write plugin
  // metadata there without leaving root-owned files in the runner's temp folder.
  jellyfinContainer = docker('create', '--pull=always', '--name', jf, '--network', network, '-p', '127.0.0.1::8096', '--volume', '/config', '--tmpfs', '/cache', target.image);
  if (pluginDirectory) docker('cp', join(pluginDirectory, 'plugins'), `${jellyfinContainer}:/config/`);
  docker('start', jellyfinContainer);
  seerrContainer = docker('create', '--pull=always', '--name', seerr, '--network', network, '-p', '127.0.0.1::5055', '--tmpfs', '/app/config:uid=1000,gid=1000', targets.seerr.imageDigest);
  docker('start', seerrContainer);
  const port = name => docker('port', name, name === jf ? '8096/tcp' : '5055/tcp').split(':').at(-1);
  const j = `http://127.0.0.1:${port(jf)}`, s = `http://127.0.0.1:${port(seerr)}/api/v1`;
  const [jellyfinInfo,seerrInfo] = await Promise.all([wait(j, '/System/Info/Public'), wait(s, '/status?checkUpdateAvailable=false')]);
  assertRuntimeVersion(jellyfinInfo.Version || jellyfinInfo.version, target.version, 'Jellyfin');
  assertRuntimeVersion(seerrInfo.version, targets.seerr.version, 'Seerr');
  // Public version info can be served by the startup placeholder while plugin
  // loading still returns 503 for setup. Poll a read, never replay the setup POST.
  await wait(j, '/Startup/Configuration');
  const password = randomBytes(24).toString('hex');
  await api(j, '/Startup/Configuration', { UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' });
  await api(j, '/Startup/User');
  await api(j, '/Startup/User', { Name: 'acceptance-owner', Password: password });
  await api(j, '/Startup/RemoteAccess', { EnableRemoteAccess: true, EnableAutomaticPortMapping: false });
  await api(j, '/Startup/Complete', {});
  const nativeAuth = { Authorization: 'MediaBrowser Client="SeerrAcceptance", Device="Disposable", DeviceId="acceptance", Version="1"' };
  const login = await api(j, '/Users/AuthenticateByName', { Username: 'acceptance-owner', Pw: password }, 'POST', nativeAuth);
  const nativeToken = login.AccessToken ?? login.accessToken;
  assert.ok(nativeToken, 'Native authentication must return a token');
  const nativeAdminHeaders = { Authorization: nativeAuth.Authorization + `, Token="${nativeToken}"` };
  const user = await api(j, '/Users/New', { Name: 'acceptance-user', Password: randomBytes(24).toString('hex') }, 'POST', nativeAdminHeaders);
  const nativeId = user.Id ?? user.id;
  await api(s, '/auth/jellyfin', { username: 'acceptance-owner', password, hostname: jf, port: 8096, useSsl: false, urlBase: '', serverType: 2, email: 'owner@example.test' });
  const main = await api(s, '/settings/main', undefined, 'GET', { Cookie: cookie });
  key = main.apiKey;
  assert.ok(key, 'API key must be obtainable via public authenticated settings');
  const auth = { 'X-Api-Key': key };
  await api(s, '/settings/initialize', {}, 'POST', auth);
  const imported = await api(s, '/user/import-from-jellyfin', { jellyfinUserIds: [nativeId] }, 'POST', auth);
  assert.equal(imported.length, 1);
  const account = await api(s, `/user/jellyfin/${nativeId}`, undefined, 'GET', auth);
  assert.equal(account.jellyfinUserId.replaceAll('-', ''), nativeId.replaceAll('-', ''));
  assert.equal(account.userType, 3);
  assert.notEqual(account.id, 1);
  const profile = await api(s, `/user/${account.id}/settings/main`, undefined, 'GET', auth);
  const preserved = Object.fromEntries(['username', 'email', 'locale', 'discoverRegion', 'streamingRegion', 'originalLanguage', 'watchlistSyncMovies', 'watchlistSyncTv'].filter(k => k in profile).map(k => [k, profile[k]]));
  await api(s, `/user/${account.id}/settings/main`, { ...preserved, movieQuotaLimit: 10, movieQuotaDays: 7, tvQuotaLimit: null, tvQuotaDays: null }, 'POST', auth);
  const quota = await api(s, `/user/${account.id}/settings/main`, undefined, 'GET', auth);
  assert.equal(quota.movieQuotaLimit, 10); assert.equal(quota.movieQuotaDays, 7);
  assert.equal(quota.tvQuotaLimit, null); assert.equal(quota.tvQuotaDays, null);
  await api(s, `/user/${account.id}/settings/permissions`, { permissions: 32 }, 'POST', auth);
  assert.equal((await api(s, `/user/${account.id}`, undefined, 'GET', auth)).permissions, 32);
  assert.deepEqual((await api(s, `/user/${account.id}/requests?take=10&skip=0`, undefined, 'GET', auth)).results, []);
  await api(s, `/user/${account.id}`, undefined, 'DELETE', auth);
  const absent = await fetch(`${s}/user/jellyfin/${nativeId}`, { headers: auth });
  assert.equal(absent.status, 404);
  if (packages) {
    const nativeHeaders = { Authorization: nativeAuth.Authorization + `, Token="${nativeToken}"` };
    const hub = async (path, body) => {
      const reply = await api(j, '/AccountHub/api/v1/' + path, body, body === undefined ? 'GET' : 'POST', nativeHeaders);
      assert.equal(reply.ok, true, 'Hub API rejected operation'); return reply.data;
    };
    let hubReady = false;
    for (let i = 0; i < 120; i++) { try { await hub('workspace'); hubReady = true; break; } catch { await sleep(1000); } }
    assert(hubReady, 'Installed Hub did not become available');
    const revision = async () => (await hub('workspace')).revision;
    const command = async (path, payload) => hub(path, { commandId: randomUUID(), revision: await revision(), confirmation: 'CONFIRM ACCOUNT HUB CHANGE', payload });
    await command('commands/settings.seerr', { baseUrl: `http://${seerr}:5055`, allowHttp: true, allowPrivateNetwork: true });
    await hub('settings/secrets/seerr.apiKey', { commandId: randomUUID(), revision: await revision(), confirmation: 'CONFIRM ACCOUNT HUB CHANGE', secret: key });
    const discovery = await hub('seerr/test', {});
    assert.equal(releaseVersion(discovery.capabilities.version), targets.seerr.version);
    const jellyfinId = id => id.replaceAll('-', '').replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5');
    const fresh = await api(j, '/Users/New', { Name: 'plugin-managed-user', Password: password }, 'POST', nativeHeaders);
    const id = fresh.Id ?? fresh.id;
    const dashed = jellyfinId(id);
    const desired = { permissions: 32, movieQuota: { limit: 8, days: 7 }, tvQuota: { limit: null, days: null } };
    const provision = await command('seerr/commands/provision', { userId: dashed, desired });
    async function completed(jobId) {
      for (let i = 0; i < 120; i++) {
        const jobs = await hub('seerr/jobs?skip=0&limit=100'); const job = jobs.items.find(entry => entry.id === jobId);
        if (job?.state === 'completed') return job;
        assert(!['failed', 'blocked'].includes(job?.state), 'Installed Seerr job failed: ' + (job?.error || 'unknown'));
        await sleep(1000);
      }
      assert.fail('Installed Seerr job did not complete within fixture deadline');
    }
    await completed(provision.id);
    const signedIn = await api(s, '/auth/jellyfin', { username: 'plugin-managed-user', password });
    assert.equal(signedIn.userType, 3, 'Provisioned user signs in through Jellyfin');
    const drift = await hub(`users/${dashed}/seerr`); assert.equal(drift.linked, true); assert.equal(drift.drift, false);
    assert.deepEqual(drift.actual, desired);
    assert.deepEqual((await hub(`users/${dashed}/seerr/requests?skip=0&limit=10`)).items, []);
    await api(s, '/user/import-from-jellyfin', { jellyfinUserIds: [nativeId] }, 'POST', auth);
    const importedLinks = await command('seerr/commands/import-links', {});
    assert.equal(importedLinks.added, 1);
    assert.equal(importedLinks.unchanged, 1);
    const importedPolicy = await hub(`group-policy/template-source/${dashed}`);
    assert.deepEqual(importedPolicy.seerr, desired);
    const templateId = randomUUID();
    const saveTemplate = (groupRevision, sessions, seerrPolicy) => command('group-policy/commands/group.save', {
      id: templateId, groupRevision, name: 'Fixture access', description: '', managedFields: { MaxActiveSessions: sessions },
      settings: { version: 1, allowInvitationCreation: true, seerr: seerrPolicy }
    });
    await saveTemplate(0, 2, importedPolicy.seerr);
    await command('group-policy/commands/assign', { userId: dashed, assignmentRevision: 0, groupId: templateId, groupRevision: 1, overrides: {} });
    const changed = { ...desired, movieQuota: { limit: 3, days: 14 } };
    await saveTemplate(1, 3, changed);
    for (let i = 0; i < 120; i++) {
      const jobs = await hub(`seerr/jobs?userId=${dashed}&limit=100`);
      const sync = jobs.items.find(job => job.id !== provision.id && job.desired?.movieQuota?.limit === 3);
      if (sync) { await completed(sync.id); break; }
      if (i === 119) assert.fail('Template change did not queue the member’s Seerr update');
      await sleep(1000);
    }
    const updatedUser = await api(j, '/Users/' + id, undefined, 'GET', nativeHeaders);
    assert.equal((updatedUser.Policy ?? updatedUser.policy).MaxActiveSessions ?? updatedUser.policy?.maxActiveSessions, 3);
    assert.deepEqual((await hub(`users/${dashed}/seerr`)).actual, changed);
    await api(j, '/Users/' + id, undefined, 'DELETE', nativeHeaders);
    for (let i = 0; i < 120; i++) {
      const jobs = await hub('seerr/jobs?skip=0&limit=100'); const deletion = jobs.items.find(entry => entry.userId === dashed && entry.kind === 'delete');
      if (deletion) { await completed(deletion.id); break; }
      if (i === 119) assert.fail('Native deletion did not enqueue a Seerr follow-up');
      await sleep(1000);
    }
    assert.equal((await fetch(`${s}/user/jellyfin/${id}`, { headers: auth, signal: AbortSignal.timeout(30000) })).status, 404);
    console.log('PASS: installed Hub discovery, Jellyfin-only account provisioning and sign-in, bulk links, template quota import and member updates, drift/requests, and native-deletion follow-up.');
  }
  console.log('PASS: latest real Seerr ' + targets.seerr.version + ' HTTP API; native onboarding, API-key discovery, targeted import, immutable lookup, quota/null inheritance, permissions, request paging, deletion.');
} catch (error) {
  console.error(error.message); process.exitCode = 1;
  for (const [label, id] of [['Jellyfin fixture:', jellyfinContainer], ['Seerr fixture:', seerrContainer]]) {
    if (!id) continue;
    const state = spawnSync('docker', ['inspect', '--format', '{{.State.Status}} exit={{.State.ExitCode}} oom={{.State.OOMKilled}}', id], { encoding: 'utf8', timeout: 30000 });
    if (state.status === 0 && /^[a-z]+ exit=-?\d+ oom=(true|false)\s*$/.test(state.stdout)) console.error(label, state.stdout.trim());
  }
} finally {
  const failures = [];
  for (const id of [seerrContainer, jellyfinContainer]) {
    if (!id) continue;
    try { docker('rm', '-f', '-v', id); } catch { failures.push('container and volumes'); }
  }
  if (networkId) {
    try { docker('network', 'rm', networkId); } catch { failures.push('network'); }
  }
  if (pluginDirectory) {
    try { await rm(pluginDirectory, { recursive: true, force: true }); } catch { failures.push('temporary package directory'); }
  }
  clearInterval(keepAlive);
  if (failures.length) {
    console.error('Failed to clean up disposable Seerr acceptance: ' + failures.join(', '));
    process.exitCode = 1;
  }
}
