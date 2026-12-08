(() => {
    'use strict';
    if (window.NotificationsAudit) return;
    window.NotificationsAudit = { mount(root, request, { signal, session = () => '' } = {}) {
        const originalSession = session();
        let disposed = false, busy = false, before = 0, next = null, download;
        const make = (tag, text) => { const node = document.createElement(tag); if (text !== undefined) node.textContent = text; return node; };
        const status = make('p'); status.setAttribute('role', 'status');
        const rows = make('div'), controls = make('div');
        const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });
        const clearDownload = () => { if (download) URL.revokeObjectURL(download); download = null; };
        const sessionChanged = () => { if (session() !== originalSession) dispose(); };
        const dispose = () => { disposed = true; clearDownload(); root.replaceChildren(); signal?.removeEventListener('abort', dispose); window.removeEventListener('storage', sessionChanged); window.removeEventListener('focus', sessionChanged); };
        function alive() { if (disposed || signal?.aborted) return false; if (session() !== originalSession) { dispose(); return false; } return true; }
        function button(label, action) {
            const node = make('button', label); node.type = 'button'; node.className = 'emby-button raised'; controls.append(node);
            node.onclick = async () => {
                if (!alive() || busy) return;
                busy = true; for (const b of controls.children) b.disabled = true;
                clearDownload();
                try { await action(); } catch { if (alive()) { rows.replaceChildren(); status.textContent = 'Audit unavailable. Check administrator access and original storage/keys, then retry.'; } }
                finally { busy = false; if (alive()) { for (const b of controls.children) b.disabled = false; older.disabled = next === null; } }
            }; return node;
        }
        async function load(cursor) {
            status.textContent = 'Loading audit history…';
            const data = await request('audit?before=' + cursor + '&limit=25'); if (!alive()) return;
            before = cursor; next = data.page.nextBefore;
            rows.replaceChildren();
            status.textContent = data.hubForwardingConfigured ? 'View forwarded events in Accounts → Audit.' : '';
            if (!data.page.items.length) { rows.append(make('p', 'No local audit records.')); return; }
            const wrap = make('div'), table = make('table'), header = make('tr'), head = make('thead'), body = make('tbody');
            wrap.className = 'suiteTableWrap'; wrap.tabIndex = 0; wrap.setAttribute('role','region'); wrap.setAttribute('aria-label','Local audit records');
            for (const label of ['When','Source','Event','Outcome','Details']) { const cell = make('th',label); cell.scope = 'col'; header.append(cell); }
            head.append(header); table.append(head,body); wrap.append(table); rows.append(wrap);
            for (const item of data.page.items) {
                const date = new Date(item.occurredAt), valid = item.occurredAt && Number.isFinite(date.getTime());
                const time = valid ? make('time',dateFormat.format(date)) : make('span','Unknown time');
                if (valid) time.dateTime = date.toISOString();
                const details = make('details'); details.append(make('summary','Event ID'),make('code',item.eventId));
                const outcomes = new Map([['success',['Succeeded','success']],['failure',['Failed','danger']],['denied',['Denied','danger']]]);
                const [label,tone] = outcomes.get(item.outcome) ?? [item.outcome || 'Not recorded','neutral'];
                const badge = window.SuiteAdminUI?.badge(label,tone) ?? make('span',label);
                const row = make('tr');
                for (const node of [time,make('span',item.source),make('code',item.eventType),badge,details]) {
                    const cell = make('td'); cell.append(node); row.append(cell);
                }
                body.append(row);
            }
        }
        button('Newest audit records', () => load(0));
        const older = button('Older audit records', () => load(next)); older.disabled = true;
        for (const format of ['json', 'csv']) button('Export current audit page (' + format.toUpperCase() + ')', async () => {
            const data = await request('audit/export', 'POST', { before, limit: 25, format }); if (!alive()) return;
            download = URL.createObjectURL(new Blob([data.content], { type: format === 'csv' ? 'text/csv;charset=utf-8' : 'application/json' }));
            const link = make('a'); link.href = download; link.download = 'notifications-local-audit.' + format; root.append(link); link.click(); link.remove(); clearDownload();
        });
        root.replaceChildren(make('p', 'Local Notifications history.'), controls, status, rows);
        signal?.addEventListener('abort', dispose, { once: true });
        window.addEventListener('storage', sessionChanged); window.addEventListener('focus', sessionChanged);
        // Explicit loading avoids extra reads when an administrator only edits delivery settings.
        if (signal?.aborted) dispose();
        return dispose;
    } };
})();
