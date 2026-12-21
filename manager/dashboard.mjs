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
    return `<nav class="jmNav" aria-label="Jellyfin Manager">` +
        sections.map(([key, title, , icon]) => `<a href="${href(key)}"${key === name || name === 'privateSyncPlayPlayer' && key === 'privateSyncPlay' ? ' aria-current="page"' : ''}><span class="material-icons" aria-hidden="true">${icon}</span>${title}</a>`).join('') + '</nav>';
}
const css = `<style>${await readFile(new URL('Web/dashboard.css', import.meta.url), 'utf8')}</style>`;
const href = name => `#/configurationpage?name=${name}`;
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
    const section = page.replace('data-workspace-tab="diagnostics">Diagnostics', 'data-workspace-tab="diagnostics">Checks &amp; history')
        .replace('<div data-dq-diagnostics></div>', '');
    await writeFile(join(output, resource ?? file.split('/').slice(-3).join('.')), section
        .replace("querySelector('.accountHubPage')", "querySelector('.accountHubPage:not([data-manager-entry])')"));
    if (name === 'AccountHub') await writeFile(join(output, 'Jellyfin.Manager.Web.home.html'), section
        .replace('data-role="page"', 'data-role="page" data-manager-entry')
        .replace("querySelector('.accountHubPage')", "querySelector('[data-manager-entry]')"));
}
