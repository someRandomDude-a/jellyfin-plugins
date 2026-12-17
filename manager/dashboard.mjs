import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

// Compose native configuration pages at build time. Only the selected section
// loads its scripts, permissions and data, including on Back/Forward navigation.
const output = process.argv[2];
await mkdir(output, { recursive: true });
const id = '280b0e25-bd86-4b8e-bd44-5d78ef04547d';
const modules = [
    ['AccountHub', 'Accounts', 'People, invitations and recovery', 'group', 'account-hub/src/AccountHub/Configuration/configPage.html', 'AccountHub.Configuration.configPage.html'],
    ['Notifications', 'Notifications', 'Inbox, delivery and templates', 'notifications', 'notifications/src/Jellyfin.Plugin.Notifications/Web/admin.html'],
    ['privateSyncPlay', 'Watch parties', 'Invites, guests and playback', 'play_circle', 'private-syncplay/src/Jellyfin.Plugin.PrivateSyncPlay/Web/settings.html'],
    ['DeletionQueueAdmin', 'Deletion requests', 'Approvals, rules and providers', 'delete_outline', 'deletion-queue/src/Jellyfin.Plugin.DeletionQueue/Web/admin.html'],
    ['DiscordBridge', 'Discord', 'Bot, channels and commands', 'chat', 'discord-bridge/src/Jellyfin.Plugin.DiscordBridge/Web/settings.html']
];
const sections = [...modules, ['ManagerDiagnostics','Diagnostics','Health, tasks and error history','monitor_heart']];
function navigation(name) {
    return `<nav class="jmNav" aria-label="Jellyfin Manager"><a href="${href('JellyfinManager')}">Manager</a>` +
        sections.map(([key, title]) => `<a href="${href(key)}"${key === name || name === 'privateSyncPlayPlayer' && key === 'privateSyncPlay' ? ' aria-current="page"' : ''}>${title}</a>`).join('') + '</nav>';
}
const css = `<style>${await readFile(new URL('Web/dashboard.css', import.meta.url), 'utf8')}</style>`;
const href = name => `#/configurationpage?name=${name}`;
const home = `<div data-role="page" class="page type-interior pluginConfigurationPage jmHome">
${css}<div data-role="content"><main class="content-primary">
<h1 class="sectionTitle">Jellyfin Manager</h1>
<nav aria-label="Manager sections">${sections.map(([name, label, detail, icon]) =>
    `<a href="${href(name)}"><span class="material-icons" aria-hidden="true">${icon}</span>
    <span><strong>${label}</strong><small>${detail}</small></span><span aria-hidden="true">›</span></a>`).join('')}
</nav>
<h2>Quick access</h2>
<div class="jmActions">
<a href="${href('AccountHub')}&amp;section=settings">Account settings</a>
<a href="${href('AccountHub')}&amp;section=invitation-settings">Invitation settings</a>
<a href="${href('AccountHub')}&amp;section=templates">Access templates</a>
<a href="${href('DeletionQueueAdmin')}&amp;deletionQueueSection=connections">Media connections</a>
<a href="${href('DeletionQueueAdmin')}&amp;deletionQueueSection=rules">Automatic rules</a>
<a href="${href('privateSyncPlayPlayer')}">Guest player</a>
</div></main></div></div>`;
await writeFile(join(output, 'Jellyfin.Manager.Web.home.html'), home);
const sources = ['account-hub','notifications','private-syncplay','deletion-queue','discord-bridge'];
const diagnostics = await readFile(new URL('Web/diagnostics.html', import.meta.url),'utf8');
await writeFile(join(output,'Jellyfin.Manager.Web.diagnostics.html'), diagnostics
    .replace('<!-- navigation -->', () => css + navigation('ManagerDiagnostics'))
    .replace('<!-- sources -->', () => modules.map(([,label],i)=>`<option value="${sources[i]}">${label}</option>`).join(''))
    .replace('data-role="page"', `data-role="page" data-manager-id="${id}"`));
const designer = ['privateSyncPlayPlayer', 'Guest player', '', '', 'private-syncplay/src/Jellyfin.Plugin.PrivateSyncPlay/Web/player-settings.html'];
for (const [name, label, , , file, resource] of [...modules, designer]) {
    const html = await readFile(new URL('../plugins/' + file, import.meta.url), 'utf8');
    if (!html.includes('data-role="page"') || !html.includes('<h1 class="sectionTitle">')) throw Error(`Missing dashboard anchor: ${name}`);
    const page = html.replace('data-role="page"', `data-role="page" data-manager-id="${id}"`)
        .replace(/<p><a [^>]*href="#\/configurationpage\?name=privateSyncPlay">Party settings<\/a><\/p>/, '')
        .replace(/<h1 class="sectionTitle">[^<]*<\/h1>/, () => `${css}${navigation(name)}<h1 class="sectionTitle">${label}</h1>`)
        .replace(/configurationpage\?name=(?:AccountHub|DiscordBridge|Notifications|DeletionQueue|PrivateSyncPlay)AdminUI\.js/g, 'configurationpage?name=ManagerAdminUI.js');
    await writeFile(join(output, resource ?? file.split('/').slice(-3).join('.')), page);
}
