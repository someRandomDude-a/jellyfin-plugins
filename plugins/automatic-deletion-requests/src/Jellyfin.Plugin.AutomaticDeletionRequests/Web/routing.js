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
    function mount(host, { filters, rules, libraries, handlers, entryPoints = [], edit }) {
        const root = node('div', '', 'ar-wiring');
        host.append(root);
        const viewport = node('div', '', 'ar-wiring-viewport');
        viewport.tabIndex = 0;
        viewport.setAttribute('role', 'region');
        viewport.setAttribute('aria-label', 'Routing overview: library inputs, rules, manual entry points and handlers');
        const content = node('div', '', 'ar-wiring-content');
        const columns = node('div', '', 'ar-wiring-columns');
        columns.append(node('h4', 'Library inputs'), node('h4', 'Rules & manual entry points'), node('h4', 'Handlers'));
        const stage = node('div', '', 'ar-wiring-stage');
        const handlerList = [...handlers];
        for (const rule of rules.filter(rule => rule.proposesRemoval)) {
            const id = rule.handlerId ?? 'default';
            if (!handlerList.some(handler => handler.id === id))
                handlerList.push({ id, name: id === 'default' ? 'Default handler' : 'Unavailable handler', unavailable: true });
        }
        const entries = [...entryPoints].sort((a, b) => matchGroup(b.kind) - matchGroup(a.kind) || b.priority - a.priority || a.id.localeCompare(b.id));
        const entryStart = Math.max(rules.length, 1);
        const count = Math.max(1, filters.length, entryStart + entries.length, handlerList.length);
        stage.style.setProperty('--ar-wiring-rows', count);
        content.append(columns, stage);
        viewport.append(content);
        root.append(viewport);
        const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
        svg.setAttribute('preserveAspectRatio', 'none');
        svg.setAttribute('aria-hidden', 'true');
        stage.append(svg);
        const names = new Map(libraries.map(item => [item.id, item.name]));
        const ruleIndex = new Map(rules.map((rule, index) => [rule.id, index]));
        const handlerIndex = new Map(handlerList.map((handler, index) => [handler.id, index]));
        const linkedRules = new Set(), rowCards = new Map(), cards = new Map(), wires = [];
        function wire(from, to, x, tx, sourceKey, targetKey) {
            const path = document.createElementNS(svg.namespaceURI, 'path');
            path.setAttribute('vector-effect', 'non-scaling-stroke');
            svg.append(path);
            wires.push({ path, from, to, x, tx, sourceKey, targetKey });
        }
        function alignWires() {
            if (!stage.clientHeight) return;
            svg.setAttribute('viewBox', `0 0 100 ${stage.clientHeight}`);
            const centers = new Map([...rowCards].map(([row, card]) => [row, card.offsetTop + card.offsetHeight / 2]));
            for (const { path, from, to, x, tx } of wires) {
                const y = centers.get(from), target = centers.get(to), middle = (x + tx) / 2;
                path.setAttribute('d', `M ${x} ${y} C ${middle} ${y}, ${middle} ${target}, ${tx} ${target}`);
            }
        }
        for (const [i, filter] of filters.entries()) {
            for (const id of new Set(filter.outputs || [])) {
                if (!ruleIndex.has(id)) continue;
                linkedRules.add(id);
                wire(i, ruleIndex.get(id), 28, 36, cardKey('filter', filter.id), cardKey('rule', id));
            }
        }
        function card(kind, data, position, detail, state, tone) {
            const card = node(data.unavailable ? 'div' : 'button', '', 'ar-wiring-card');
            card.dataset.kind = kind;
            card.dataset.id = data.id;
            card.style.gridRow = position + 1;
            card.append(node('strong', data.name));
            if (detail) card.append(node('span', detail, 'ar-wiring-detail'));
            if (kind === 'entry' && data.description) {
                const description = node('span', data.description, 'ar-wiring-detail');
                description.title = data.description;
                card.append(description);
            }
            if (state) card.append(window.SuiteAdminUI?.badge?.(state, tone) || node('span', state, 'ar-wiring-state'));
            if (!data.unavailable) {
                card.type = 'button';
                cards.set(cardKey(kind, data.id), card);
                card.addEventListener('click', () => edit(kind, data.id));
            }
            stage.append(card);
            rowCards.set(position, card);
        }
        function drawEntries() {
          for (const [index, entry] of entries.entries()) {
            const target = handlerIndex.get(entry.handlerId), position = entryStart + index;
            const handler = handlerList[target];
            if (handler) wire(position, target, 64, 72, cardKey('entry', entry.id), cardKey('handler', handler.id));
            const enabled = entry.enabled !== false, denied = entry.authority === 0 || entry.authority === 'Denied';
            const state = !enabled ? 'Disabled' : denied ? 'Denied' : handler?.enabled ? 'Enabled' : 'Handler unavailable';
            card('entry', { ...entry, name: entryName(entry) }, position,
                `${matchLabel(entry.kind)} · Priority ${entry.priority} → ${handler?.name ?? 'Unavailable handler'}`,
                state, state === 'Enabled' ? 'success' : 'neutral');
          }
        }
        for (const [i, filter] of filters.entries()) {
            const connected = (filter.outputs || []).some(id => ruleIndex.has(id));
            const library = names.get(filter.libraryId);
            card('filter', filter, i, library === filter.name ? '' : library,
                !library ? 'Library unavailable' : !connected ? 'Not connected' : '', 'warning');
        }
        for (const [i, rule] of rules.entries()) {
            const id = rule.handlerId ?? 'default', target = handlerIndex.get(id);
            const routes = rule.proposesRemoval;
            if (routes) wire(i, target, 64, 72, cardKey('rule', rule.id), cardKey('handler', id));
            card('rule', rule, i, routes ? '→ '+handlerList[target].name : 'No removal request',
                linkedRules.has(rule.id) ? rule.enabled ? 'Enabled' : 'Disabled' : 'No library input', linkedRules.has(rule.id) ? rule.enabled ? 'success' : 'neutral' : 'warning');
        }
        drawEntries();
        for (const [i, handler] of handlerList.entries()) {
            card('handler', handler, i, handler.unavailable ? '' : `Priority: manual ${handler.manualPriority ?? 100} · rules ${handler.automaticPriority ?? 0}`, handler.unavailable ? 'Unavailable' : handler.enabled ? 'Enabled' : 'Disabled', handler.enabled ? 'success' : 'neutral');
        }
        for (const [kind, items, text] of [['filter', filters, 'No library inputs'], ['rule', rules, 'No rules yet'], ['handler', handlerList, 'No handlers yet']]) {
            if (items.length) continue;
            const empty = node('p', text, 'ar-wiring-empty');
            empty.dataset.kind = kind;
            stage.append(empty);
        }
        const help = node('details');
        help.append(node('summary', 'How priorities work'), node('p', 'Manual routing checks selected accounts, then account properties, then defaults. Higher priority wins within a group. For shared requests, the highest handler priority wins.'));
        root.append(help);
        alignWires();
        const observer = typeof ResizeObserver === 'function' ? new ResizeObserver(alignWires) : null;
        observer?.observe(stage);
        for (const card of stage.querySelectorAll('.ar-wiring-card')) observer?.observe(card);
        return {
            viewport, help, cards,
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
            update({ rules, filters, libraries, handlers, entryPoints }, selected) {
                const data = {
                    rules: rules.map(({ id, name, enabled, handlerId, circuit }) => ({ id, name, enabled, handlerId, proposesRemoval: proposesRemoval({ circuit }) })),
                    filters: filters.map(({ id, name, libraryId, outputs }) => ({ id, name, libraryId, outputs })),
                    libraries: libraries.map(({ id, name }) => ({ id, name })),
                    handlers: handlers.map(({ id, name, enabled, manualPriority, automaticPriority }) => ({ id, name, enabled, manualPriority, automaticPriority })),
                    entryPoints: entryPoints.map(({ id, name, description, kind, handlerId, enabled, authority, priority }) =>
                        ({ id, name, description, kind, handlerId, enabled, authority, priority }))
                };
                const signature = JSON.stringify(data);
                if (previous !== signature) {
                    const old = view;
                    const focus = document.activeElement;
                    view = mount(host, { ...data, edit });
                    if (old) {
                        view.help.open = old.help.open;
                        view.viewport.scrollLeft = old.viewport.scrollLeft;
                        view.viewport.scrollTop = old.viewport.scrollTop;
                        const { kind, id } = focus.dataset;
                        if (old.viewport.contains(focus)) (view.cards.get(cardKey(kind, id)) || view.viewport).focus({ preventScroll: true });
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
    window.RemovalRouting = { entryName };
    const page = document.getElementById('deletionQueueAdmin');
    const host = page?.querySelector('[data-rule-overview]');
    if (!host) return;
    const view = overview(host, (kind, id) => {
        if (kind === 'handler' || kind === 'entry') page.dispatchEvent(new CustomEvent(`dq-edit-${kind}`, { detail: id }));
        else page.dispatchEvent(new CustomEvent('dq-edit-rule-card', { detail: { kind, id } }));
    });
    let rules, workflows, section = 'requests';
    function update() {
        const draft = workflows?.draft || rules?.saved;
        if (!rules && !draft) { view.clear(); return; }
        const selected = section === 'rules' ? rules?.selected : ['handlers', 'manual'].includes(section) ? workflows?.selected : null;
        view.update({
            filters: rules?.filters || [], rules: rules?.rules || [], libraries: rules?.libraries || [],
            handlers: draft?.handlers || [], entryPoints: draft?.entryPoints || []
        }, selected);
    }
    page.addEventListener('dq-rule-routing', event => { rules = event.detail; update(); });
    page.addEventListener('dq-workflow-routing', event => { workflows = event.detail; update(); });
    page.addEventListener('dq-section', event => { section = event.detail.section; update(); });
})();
