(() => {
    'use strict';
    const node = (tag, text, className) => {
        const el = document.createElement(tag);
        if (text) el.textContent = text;
        if (className) el.className = className;
        return el;
    };
    const matchGroup = kind => ({ Default: 0, Property: 1, Users: 2 })[kind] ?? kind;
    const matchLabel = kind => ['Default', 'Account property', 'Selected accounts'][matchGroup(kind)] ?? 'Unavailable match';
    const entryName = entry => entry.name?.trim() || matchLabel(entry.kind);
    const proposesRemoval = rule => !rule.circuit || !!rule.circuit.nodes.find(n => n.kind === 'delete')?.inputs[0];
    const cardKey = (kind, id) => `${kind}:${id}`;
    function mount(host, { filters, rules, libraries, entryPoints = [], edit }) {
        const root = node('div', '', 'ar-wiring');
        host.append(root);
        const stage = node('div', '', 'ar-wiring-stage');
        stage.tabIndex = -1;
        const entries = [...entryPoints].sort((a, b) => matchGroup(b.kind) - matchGroup(a.kind) || b.priority - a.priority || a.id.localeCompare(b.id));
        root.append(stage);
        const names = new Map(libraries.map(item => [item.id, item.name]));
        const cards = new Map(), scopes = new Map();
        for (const filter of filters) for (const id of filter.outputs) {
            if (!scopes.has(id)) scopes.set(id, new Set());
            scopes.get(id).add(names.get(filter.libraryId) || 'Unavailable library');
        }
        function card(kind, data, position, detail, state, tone) {
            const card = node('button', '', 'ar-wiring-card');
            card.dataset.kind = kind;
            card.dataset.id = data.id;
            card.style.setProperty('--ar-wiring-row', position + 2);
            card.append(node('strong', data.name));
            if (detail) card.append(node('span', detail, 'ar-wiring-detail'));
            if (kind === 'entry' && data.description) {
                const description = node('span', data.description, 'ar-wiring-detail');
                description.title = data.description;
                card.append(description);
            }
            if (state) card.append(window.SuiteAdminUI?.badge?.(state, tone) || node('span', state, 'ar-wiring-state'));
            card.type = 'button';
            cards.set(cardKey(kind, data.id), card);
            card.addEventListener('click', () => edit(kind, data.id));
            stage.append(card);
        }
        function group(kind, title, emptyText) {
            const heading = node('h3', title);
            heading.dataset.kind = kind;
            stage.append(heading);
            if (!emptyText) return;
            const empty = node('p', emptyText, 'ar-wiring-empty');
            empty.dataset.kind = kind;
            stage.append(empty);
        }
        group('rule', 'Automatic', rules.length ? '' : 'No scheduled rules');
        for (const [i, rule] of rules.entries()) {
            const scope = scopes.get(rule.id);
            const action = rule.proposesRemoval ? 'Removal request' : 'No removal request';
            card('rule', rule, i, scope ? action + ' · ' + [...scope].join(', ') : action,
                !scope ? 'Choose libraries' : rule.enabled ? 'Enabled' : 'Disabled',
                !scope ? 'warning' : rule.enabled ? 'success' : 'neutral');
        }
        group('entry', 'Manual', entries.length ? '' : 'No manual rules');
        for (const [index, entry] of entries.entries()) {
            const enabled = entry.enabled !== false, denied = entry.authority === 0 || entry.authority === 'Denied';
            const state = !enabled ? 'Disabled' : denied ? 'Denied' : 'Enabled';
            card('entry', { ...entry, name: entryName(entry) }, index,
                `${matchLabel(entry.kind)} · Match priority ${entry.priority}`,
                state, state === 'Enabled' ? 'success' : 'neutral');
        }
        const help = node('details');
        help.append(node('summary', 'How priorities work'), node('p', 'Manual rules match selected accounts first, then account properties, then defaults. Higher match priority wins within a group. If rules request the same item, the highest shared request priority wins.'));
        root.append(help);
        return {
            stage, help, cards,
            select(selection) {
                const key = selection && cardKey(selection.kind, selection.id);
                for (const [id, card] of cards) card.setAttribute('aria-pressed', String(id === key));
            },
            dispose() { root.remove(); }
        };
    }
    function overview(host, edit) {
        let view, previous;
        return {
            update({ rules, filters, libraries, entryPoints }, selected) {
                const data = {
                    rules: rules.map(({ id, name, enabled, circuit }) => ({ id, name, enabled, proposesRemoval: proposesRemoval({ circuit }) })),
                    filters: filters.map(({ id, name, libraryId, outputs }) => ({ id, name, libraryId, outputs })),
                    libraries: libraries.map(({ id, name }) => ({ id, name })),
                    entryPoints: entryPoints.map(({ id, name, description, kind, enabled, authority, priority }) =>
                        ({ id, name, description, kind, enabled, authority, priority }))
                };
                const signature = JSON.stringify(data);
                if (previous !== signature) {
                    const old = view;
                    const focus = document.activeElement;
                    view = mount(host, { ...data, edit });
                    if (old) {
                        view.help.open = old.help.open;
                        const { kind, id } = focus.dataset;
                        if (old.stage.contains(focus)) (view.cards.get(cardKey(kind, id)) || view.stage).focus({ preventScroll: true });
                        else if (old.help.contains(focus)) view.help.querySelector('summary').focus({ preventScroll: true });
                        old.dispose();
                    }
                    previous = signature;
                }
                view.select(selected);
            },
            clear() { view?.dispose(); view = previous = undefined; }
        };
    }
    const page = document.getElementById('deletionQueueAdmin');
    const host = page?.querySelector('[data-rule-overview]');
    if (!host) return;
    const view = overview(host, (kind, id) => {
        if (kind === 'entry') page.dispatchEvent(new CustomEvent('dq-edit-entry', { detail: id }));
        else page.dispatchEvent(new CustomEvent('dq-edit-rule-card', { detail: { kind, id } }));
    });
    let rules, workflows, section = 'requests';
    function update() {
        const draft = workflows?.draft || rules?.saved;
        if (!rules && !draft) { view.clear(); return; }
        const selected = section === 'rules' ? rules?.selected : section === 'manual' ? workflows?.selected : null;
        view.update({
            filters: rules?.filters || [], rules: rules?.rules || [], libraries: rules?.libraries || [],
            entryPoints: draft?.entryPoints || []
        }, selected);
    }
    page.addEventListener('dq-rule-routing', event => { rules = event.detail; update(); });
    page.addEventListener('dq-workflow-routing', event => { workflows = event.detail; update(); });
    page.addEventListener('dq-section', event => { section = event.detail.section; update(); });
})();
