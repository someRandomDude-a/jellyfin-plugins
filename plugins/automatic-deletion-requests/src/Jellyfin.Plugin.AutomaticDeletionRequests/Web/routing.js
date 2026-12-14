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
        const entryStart = Math.max(rules.length, 1);
        root.append(stage);
        const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
        svg.setAttribute('preserveAspectRatio', 'none');
        svg.setAttribute('aria-hidden', 'true');
        stage.append(svg);
        const names = new Map(libraries.map(item => [item.id, item.name]));
        const rulesById = new Map(rules.map(rule => [rule.id, rule]));
        const linkedRules = new Set(), cards = new Map(), wires = [];
        function wire(sourceKey, targetKey) {
            const path = document.createElementNS(svg.namespaceURI, 'path');
            path.setAttribute('vector-effect', 'non-scaling-stroke');
            svg.append(path);
            wires.push({ path, sourceKey, targetKey });
        }
        function alignWires() {
            if (!svg.clientWidth || !stage.clientHeight) return;
            svg.setAttribute('viewBox', `0 0 ${stage.clientWidth} ${stage.clientHeight}`);
            const bounds = new Map([...cards].map(([key, card]) => [
                key, { left: card.offsetLeft, right: card.offsetLeft + card.offsetWidth, y: card.offsetTop + card.offsetHeight / 2 }
            ]));
            for (const { path, sourceKey, targetKey } of wires) {
                const source = bounds.get(sourceKey), target = bounds.get(targetKey);
                const leftToRight = source.left < target.left;
                const x = leftToRight ? source.right : source.left;
                const targetX = leftToRight ? target.left : target.right;
                const middle = (x + targetX) / 2;
                path.setAttribute('d', `M ${x} ${source.y} C ${middle} ${source.y}, ${middle} ${target.y}, ${targetX} ${target.y}`);
            }
        }
        function card(kind, data, position, detail, state, tone, destinations = []) {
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
            if (destinations.length) card.append(node('span', `Routes to: ${destinations.join(', ')}`, 'ar-wiring-destinations'));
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
        group('filter', 'Library inputs', filters.length ? '' : 'No library inputs');
        for (const [i, filter] of filters.entries()) {
            const destinations = [...new Set(filter.outputs || [])].map(id => rulesById.get(id)).filter(Boolean);
            for (const rule of destinations) {
                linkedRules.add(rule.id);
                wire(cardKey('filter', filter.id), cardKey('rule', rule.id));
            }
            const library = names.get(filter.libraryId);
            card('filter', filter, i, library === filter.name ? '' : library,
                !library ? 'Library unavailable' : !destinations.length ? 'Not connected' : '', 'warning',
                destinations.map(rule => rule.name));
        }
        group('rule', 'Rules', rules.length ? '' : 'No automatic rules yet');
        for (const [i, rule] of rules.entries()) {
            card('rule', rule, i, rule.proposesRemoval ? 'Removal request' : 'No removal request',
                linkedRules.has(rule.id) ? rule.enabled ? 'Enabled' : 'Disabled' : 'No library input', linkedRules.has(rule.id) ? rule.enabled ? 'success' : 'neutral' : 'warning');
        }
        for (const [index, entry] of entries.entries()) {
            const enabled = entry.enabled !== false, denied = entry.authority === 0 || entry.authority === 'Denied';
            const state = !enabled ? 'Disabled' : denied ? 'Denied' : 'Enabled';
            card('entry', { ...entry, name: entryName(entry) }, entryStart + index,
                `${matchLabel(entry.kind)} · Match priority ${entry.priority}`,
                state, state === 'Enabled' ? 'success' : 'neutral');
        }
        const help = node('details');
        help.append(node('summary', 'How priorities work'), node('p', 'Manual rules match selected accounts first, then account properties, then defaults. Higher match priority wins within a group. If rules request the same item, the highest shared request priority wins.'));
        root.append(help);
        alignWires();
        const observer = typeof ResizeObserver === 'function' ? new ResizeObserver(alignWires) : null;
        observer?.observe(stage);
        for (const card of stage.querySelectorAll('.ar-wiring-card')) observer?.observe(card);
        return {
            stage, help, cards,
            select(selection) {
                const key = selection && cardKey(selection.kind, selection.id);
                for (const [id, card] of cards) card.setAttribute('aria-pressed', String(id === key));
                for (const { path, sourceKey, targetKey } of wires) path.dataset.selected = String(key === sourceKey || key === targetKey);
            },
            dispose() { observer?.disconnect(); root.remove(); }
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
