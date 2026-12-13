(() => {
    'use strict';
    const page = document.getElementById('deletionQueueAdmin'), section = page?.querySelector('#dqPresentation'); if (!section || section.dataset.bound) return; section.dataset.bound = 'true';
    const host = section.querySelector('[data-presentation-editor]'), status = section.querySelector('[data-presentation-status]');
    let active = true, epoch = 0, settings, controllers = new Set(), studios = [], loading = null, pendingAction = null, fieldId = 0, token = ApiClient.accessToken();
    let closeVariableMenu;
    const visible = () => !section.closest('[data-workspace-panel]')?.hidden;
    const current = generation => active && generation === epoch && token === ApiClient.accessToken();
    const get = (o, key) => o?.[key] ?? o?.[key[0].toUpperCase() + key.slice(1)];
    const node = (tag, text) => { const n = document.createElement(tag); if (text !== undefined) n.textContent = text; return n; };
    const newId = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, '0')).join('');
    function disposeStudios() {
        closeVariableMenu?.();
        for (const studio of studios) studio.dispose();
        studios = [];
    }
    async function api(suffix = '', method = 'GET', body) {
        const generation = epoch, controller = new AbortController(); controllers.add(controller);
        try {
            if (!current(generation)) throw new DOMException('Session changed', 'AbortError');
            const response = await fetch(ApiClient.getUrl('DeletionQueue/admin/presentation' + suffix), { method, cache: 'no-store', credentials: 'omit', signal: controller.signal,
                headers: { Authorization: 'MediaBrowser Token="' + encodeURIComponent(ApiClient.accessToken()) + '"', ...(body ? { 'Content-Type': 'application/json' } : {}) }, body: body ? JSON.stringify(body) : undefined });
            if (!current(generation)) throw new DOMException('View closed', 'AbortError');
            if (!response.ok) {
                const data = await response.json().catch(() => ({}));
                const error = { responseJSON: data, status: response.status, headers: response.headers };
                throw Object.assign(new Error(window.DeletionRequestsUI?.failure?.(error) || 'Settings unavailable. Try again.'), {
                    code: get(data, 'code') ?? get(data.error, 'code'), status: response.status
                });
            }
            const result = response.status === 204 ? null : await response.json();
            if (!current(generation)) throw new DOMException('Session changed', 'AbortError');
            return result;
        } finally { controllers.delete(controller); }
    }
    function field(parent, text, type, value, options) {
        const kind = options ? 'emby-select' : type === 'checkbox' ? 'emby-checkbox' : 'emby-input';
        // Parse the complete native control tree before upgrade: Jellyfin's
        // checkbox constructor needs its label/parent to exist already.
        const row = node('div'); row.className = options ? 'selectContainer' : type === 'checkbox' ? 'checkboxContainer' : 'inputContainer';
        row.innerHTML = type === 'checkbox' ? '<label><input is="emby-checkbox" type="checkbox"><span data-caption></span></label>' : options ? '<label></label><select is="emby-select"></select>' : '<label></label><input is="emby-input">';
        const label = row.querySelector('label'), input = row.querySelector('input,select');
        input.id = 'dq-art-' + ++fieldId; label.htmlFor = input.id; input.setAttribute('is', kind);
        if (options) for (const [id, title] of options) { const option = node('option', title); option.value = id; input.append(option); }
        else input.type = type;
        if (type === 'checkbox') input.checked = !!value; else input.value = value ?? '';
        if (type === 'checkbox') row.querySelector('[data-caption]').textContent = text; else label.textContent = text;
        parent.append(row); return input;
    }
    function button(parent, text, run) {
        const holder = node('div'); holder.innerHTML = '<button is="emby-button" type="button" class="raised"></button>';
        const b = holder.firstElementChild; b.textContent = text;
        b.onclick = () => { if (!pendingAction && current(epoch)) run(b); };
        parent.append(b); return b;
    }
    function action(parent, text, run, feedback = status) {
        return button(parent, text, async control => {
            const generation = epoch, operation = {};
            pendingAction = operation;
            try { await run(generation); }
            catch (e) { if (current(generation)) failed(e, feedback); }
            finally {
                if (pendingAction === operation) pendingAction = null;
                if (current(generation) && document.activeElement === document.body && control?.isConnected && !control.closest('[hidden]')) control.focus();
            }
        });
    }
    function templateEditor(parent, title, value, portrait, variables) {
        const box = node('fieldset'); box.className = 'dq-art-template'; box.dataset.artworkLayout = portrait ? 'portrait' : 'landscape'; box.append(node('legend', title)); parent.append(box);
        const studio = window.DeletionQueueOverlayEditor.mount(box, value, portrait, variables); studios.push(studio);
        const initial = JSON.stringify(studio.read());
        return { ...studio, readDraft: studio.read, read: () => {
            const design = studio.read();
            return JSON.stringify(design) === initial ? value : design;
        } };
    }
    const variableTypes = ['Text', 'Number', 'Date', 'Boolean'];
    const canvasType = 'From canvas';
    function typePicker(parent, label, value, update) {
        const picker = field(parent, label, '', value, [[canvasType, canvasType], ...variableTypes.map(type => [type, '● ' + type])]);
        picker.dataset.artType = value;
        for (const option of picker.options) option.dataset.artType = option.value;
        picker.onchange = () => { picker.dataset.artType = picker.value; update?.(picker.value); };
        return picker;
    }
    function variableDialog(parent, trigger, title, build) {
        const dialog = node('dialog'); dialog.className = 'dq-modal dq-art-variable-dialog';
        const heading = node('h3', title);
        heading.id = 'dq-art-variable-title'; dialog.setAttribute('aria-labelledby', heading.id); dialog.append(heading);
        const actions = node('div'); actions.className = 'dq-actions';
        let restore = () => { if (trigger.isConnected) trigger.focus(); };
        const close = focus => { if (focus) restore = focus; dialog.close(); };
        build(dialog, actions, close);
        button(actions, 'Close', () => close());
        dialog.append(actions); parent.append(dialog);
        dialog.addEventListener('close', () => { dialog.remove(); restore(); }, { once: true });
        const outside = event => {
            const box = dialog.getBoundingClientRect();
            return event.target === dialog && (event.clientX < box.left || event.clientX >= box.right || event.clientY < box.top || event.clientY >= box.bottom);
        };
        let pressedOutside = false;
        dialog.onpointerdown = event => { pressedOutside = outside(event); };
        dialog.onpointercancel = () => { pressedOutside = false; };
        dialog.onclick = event => { if (pressedOutside && outside(event)) close(); pressedOutside = false; };
        if (typeof dialog.showModal === 'function') dialog.showModal(); else dialog.remove();
    }
    function variableMenu(parent, trigger, anchor, title, build, fallback) {
        closeVariableMenu?.();
        const menu = node('div'); menu.className = 'dq-art-variable-menu';
        menu.setAttribute('role', 'dialog');
        menu.setAttribute('aria-label', title);
        const header = node('div'), label = node('code', title), dismiss = node('button', '×');
        header.className = 'dq-art-variable-menu-header';
        dismiss.type = 'button'; dismiss.setAttribute('aria-label', 'Close variable menu');
        header.append(label, dismiss); menu.append(header);
        const events = new AbortController(), { signal } = events;
        const originalTrigger = trigger.getBoundingClientRect();
        let resize;
        function close(restore = false) {
            if (signal.aborted) return;
            events.abort(); resize?.disconnect(); menu.remove(); closeVariableMenu = null;
            if (restore) {
                if (trigger.isConnected) trigger.focus({ preventScroll: true });
                else fallback();
            }
        }
        closeVariableMenu = close;
        dismiss.onclick = () => close(true);
        const initialFocus = build(menu, () => close(true)) || dismiss;
        const topLayer = typeof menu.showPopover === 'function';
        if (topLayer) menu.setAttribute('popover', 'manual');
        parent.append(menu);
        if (topLayer) menu.showPopover();

        const viewport = window.visualViewport;
        function place() {
            if (signal.aborted) return;
            const leftEdge = (viewport?.offsetLeft ?? 0) + 8, topEdge = (viewport?.offsetTop ?? 0) + 8;
            const availableWidth = (viewport?.width ?? window.innerWidth) - 16;
            const availableHeight = (viewport?.height ?? window.innerHeight) - 16;
            menu.style.maxWidth = `${availableWidth}px`;
            menu.style.maxHeight = `${availableHeight}px`;
            const { width, height } = menu.getBoundingClientRect();
            const source = trigger.isConnected ? trigger.getBoundingClientRect() : originalTrigger;
            const x = anchor.left + source.left - originalTrigger.left;
            const shiftY = source.top - originalTrigger.top;
            const below = anchor.bottom + shiftY + 5, above = anchor.top + shiftY - height - 5;
            const left = Math.min(x, leftEdge + availableWidth - width);
            const top = Math.min(below + height <= topEdge + availableHeight ? below : above, topEdge + availableHeight - height);
            menu.style.left = `${Math.max(leftEdge, left)}px`;
            menu.style.top = `${Math.max(topEdge, top)}px`;
        }
        menu.addEventListener('keydown', event => {
            if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); close(true); }
        });
        menu.addEventListener('focusout', event => {
            if (event.relatedTarget && !menu.contains(event.relatedTarget)) close();
        });
        document.addEventListener('pointerdown', event => { if (!menu.contains(event.target)) close(); }, { capture: true, signal });
        document.addEventListener('scroll', event => {
            const scroller = event.target;
            if (scroller === trigger || scroller.contains?.(trigger) || scroller.contains?.(parent)) place();
        }, { capture: true, signal });
        window.addEventListener('resize', place, { signal });
        viewport?.addEventListener('resize', place, { signal });
        viewport?.addEventListener('scroll', place, { signal });
        initialFocus.focus({ preventScroll: true });
        if (signal.aborted) return;
        place();
        resize = typeof ResizeObserver === 'function' ? new ResizeObserver(place) : null;
        resize?.observe(menu);
    }
    function artworkFields(fields, preset) {
        const { defaultVariables, variableNames } = window.DeletionQueueOverlayEditor;
        const types = new Map((get(preset, 'inputs') ?? []).map(input => [get(input, 'name'), get(input, 'type')]));
        const typeOf = name => defaultVariables.get(name)?.type ?? types.get(name) ?? canvasType;
        const code = name => {
            const token = node('code', `{${name}}`); token.dataset.artVariable = name; token.dataset.artType = typeOf(name);
            return token;
        };
        function setType(name, type) {
            if (type === canvasType) types.delete(name);
            else types.set(name, type);
            for (const control of fields.querySelectorAll('[data-art-variable]')) {
                if (control.dataset.artVariable !== name) continue;
                control.dataset.artType = type;
                if (control.tagName === 'SELECT') control.value = type;
            }
        }
        const variables = { typeOf, open: (name, trigger, anchor) => variableMenu(fields, trigger, anchor, `{${name}}`, (menu, close) => {
            const standard = defaultVariables.get(name);
            if (standard) {
                const type = node('strong', standard.type); type.dataset.artType = standard.type;
                const info = node('p'); info.append('Data type: ', type);
                menu.append(info, node('p', standard.description));
                return;
            }
            return typePicker(menu, 'Data type', typeOf(name), value => { setType(name, value); close(); });
        }, () => activeStudio().focusText()) };
        let activeLayout = 'portrait';
        const layouts = node('div'); layouts.className = 'dq-actions dq-art-layout-tabs';
        layouts.setAttribute('role', 'tablist'); layouts.setAttribute('aria-label', 'Artwork layout');
        fields.append(layouts);
        const layoutNote = node('div');
        layoutNote.className = 'dq-art-layout-note';
        const help = window.SuiteAdminUI?.help(
            'Portrait is used for tall or square images, and Landscape for wide images. If both image shapes exist, both are updated. Missing images aren’t created.',
            'How artwork layouts are applied');
        if (help) { layoutNote.append(help); layouts.append(layoutNote); }
        const templates = node('div'); templates.className = 'dq-overlay-templates'; fields.append(templates);
        const portrait = templateEditor(templates, 'Portrait', get(preset, 'portrait'), true, variables);
        const landscape = templateEditor(templates, 'Landscape', get(preset, 'landscape'), false, variables);
        const activeStudio = () => activeLayout === 'portrait' ? portrait : landscape;
        function inputs() {
            const names = new Set();
            for (const template of [portrait.read(), landscape.read()]) {
                const layers = get(template, 'layers');
                const texts = layers?.length ? layers.filter(layer => get(layer, 'kind') === 'text').map(layer => get(layer, 'text')) : [get(template, 'text')];
                for (const text of texts) for (const name of variableNames(text))
                    if (!defaultVariables.has(name)) names.add(name);
            }
            return [...names].sort().map(name => ({ name, type: typeOf(name) }));
        }
        const tools = node('div'), feedback = node('p');
        feedback.className = 'dq-page-status'; feedback.setAttribute('role', 'status');
        const actions = node('div'); actions.className = 'dq-actions';
        button(actions, 'Add variable', trigger => variableDialog(fields, trigger, 'Add user-defined variable', (dialog, dialogActions, close) => {
            const name = field(dialog, 'Variable name', 'text', '');
            name.required = true; name.maxLength = 32; name.pattern = '[A-Za-z][A-Za-z0-9_\\-]{0,31}';
            name.placeholder = 'remaining_days';
            const type = typePicker(dialog, 'Data type', canvasType);
            dialog.append(node('p', 'Enter a name such as remaining_days, without braces. The artwork editor adds the braces when inserting it.'));
            const error = node('p'); error.className = 'dq-page-status'; error.setAttribute('role', 'status'); dialog.append(error);
            button(dialogActions, 'Insert variable', () => {
                if (!name.reportValidity()) return;
                const value = name.value, key = value.toLowerCase(), defined = inputs();
                if (defaultVariables.has(value) || defined.some(input => input.name.toLowerCase() === key)) {
                    error.textContent = 'That name is already in use. Insert the existing variable from the list.';
                    return;
                }
                if (defined.length >= 12) { error.textContent = 'A preset can use up to 12 user-defined variables.'; return; }
                error.textContent = activeStudio().insertVariable(value);
                if (error.textContent) return;
                setType(value, type.value);
                close(activeStudio().focusText);
            }).classList.add('button-submit');
        }));
        const reference = node('details'); reference.className = 'dq-rule-options';
        const defaults = node('ul'); defaults.className = 'dq-art-variable-list';
        reference.append(node('summary', 'Default variables'), defaults);
        const timingHelp = window.SuiteAdminUI?.help?.('Dates and countdowns show the earliest verified removal time, or “pending” if it is unknown. To show a specific Delay block instead, connect its Remaining seconds output to a Number variable on Update artwork. The artwork task refreshes that value while the delay is active.', 'Dates and countdowns');
        if (timingHelp) reference.querySelector('summary').append(timingHelp);
        function insert(parent, name) {
            const control = button(parent, 'Insert', () => { feedback.textContent = activeStudio().insertVariable(name); });
            control.setAttribute('aria-label', `Insert {${name}}`);
        }
        for (const [name, value] of defaultVariables) {
            const row = node('li'), caption = node('div'), kind = node('small', value.type);
            kind.dataset.artType = value.type;
            caption.append(code(name), ' ', kind, node('span', value.description));
            row.append(caption); insert(row, name); defaults.append(row);
        }
        const ports = node('details'); ports.className = 'dq-rule-options';
        const summary = node('summary'), custom = node('ul'); custom.className = 'dq-art-variable-list';
        const empty = node('p', 'Choose Add variable or type a placeholder such as {score} in Layer text.');
        ports.append(summary, custom, empty);
        const portHelp = window.SuiteAdminUI?.help?.('“From canvas” uses a wire with the same name. Choosing a type adds a matching input to the preset. Missing values show “Unavailable”.', 'How custom variables connect to blocks');
        if (portHelp) summary.append(portHelp);
        tools.append(actions, feedback, reference, ports);
        let shown;
        function refreshInputs() {
            const all = inputs(), signature = all.map(input => input.name).join(',');
            if (signature === shown) return;
            shown = signature;
            if (summary.firstChild?.nodeType === Node.TEXT_NODE) summary.firstChild.textContent = `User-defined variables (${all.length})`;
            else summary.prepend(document.createTextNode(`User-defined variables (${all.length})`));
            empty.hidden = all.length > 0;
            custom.replaceChildren();
            for (const { name, type } of all) {
                const row = node('li');
                const picker = typePicker(row, `{${name}}`, type, value => setType(name, value));
                picker.dataset.artVariable = name;
                picker.parentElement.querySelector('label').replaceChildren(code(name), node('span', ' Data type'));
                picker.setAttribute('aria-label', `Data type for {${name}}`);
                insert(row, name); custom.append(row);
            }
        }
        const layoutTabs = [...templates.children].map((box, index) => {
            const key = box.dataset.artworkLayout, id = 'dq-artwork-layout-' + newId();
            const tab = button(layouts, index === 0 ? 'Portrait' : 'Landscape', () => showLayout(key));
            tab.id = id; box.id = id + '-panel';
            tab.setAttribute('role', 'tab'); tab.setAttribute('aria-controls', box.id);
            box.setAttribute('role', 'tabpanel'); box.setAttribute('aria-labelledby', id);
            tab.onkeydown = event => {
                if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
                event.preventDefault();
                const next = event.key === 'Home' ? 0 : event.key === 'End' ? 1 : 1 - index;
                showLayout(layoutTabs[next].key); layoutTabs[next].tab.focus({ preventScroll: true });
            };
            return { box, key, tab };
        });
        function showLayout(key) {
            closeVariableMenu?.();
            activeLayout = key;
            for (const { box, key: name, tab } of layoutTabs) {
                box.hidden = name !== key;
                tab.tabIndex = box.hidden ? -1 : 0;
                tab.setAttribute('aria-selected', String(!box.hidden));
            }
            feedback.textContent = '';
            activeStudio().variableTools.append(tools);
        }
        showLayout(activeLayout);
        templates.addEventListener('dq-artwork-change', refreshInputs);
        refreshInputs();
        function validate() {
            const seen = new Map();
            for (const [key, studio] of [['portrait', portrait], ['landscape', landscape]]) {
                const design = studio.readDraft();
                const textLayers = design.layers.length ? design.layers.filter(layer => layer.kind === 'text') : [{ text: design.text }];
                for (const layer of textLayers) {
                    const { text } = layer;
                    let message;
                    if (/[{}]/.test(text.replace(/\{[A-Za-z][A-Za-z0-9_-]{0,31}\}/g, ''))) {
                        message = 'Use variable names like {remaining_days}. Check for extra or unmatched braces.';
                    } else if (text.split('\n').length > 4) {
                        message = 'Use at most four lines of text per layer.';
                    } else {
                        for (const name of variableNames(text)) {
                            if (defaultVariables.has(name)) continue;
                            const lower = name.toLowerCase(), previous = seen.get(lower);
                            if (previous && previous !== name) {
                                message = `Use the same capitalization for {${previous}} and {${name}}.`;
                                break;
                            }
                            seen.set(lower, name);
                            if (seen.size > 12) {
                                message = 'Use up to 12 different user-defined variables across both layouts.';
                                break;
                            }
                        }
                    }
                    if (message) {
                        showLayout(key);
                        studio.focusText(layer.id);
                        return message;
                    }
                }
            }
        }
        return {
            read: () => ({ portrait: portrait.read(), landscape: landscape.read(), inputs: inputs().filter(input => input.type !== canvasType) }),
            validate
        };
    }
    function presetGuide() {
        const layout = { text: '{title} · {score}', position: 'bottom', bandHeight: .16,
            fontSize: .055, foreground: '#FFFFFF', background: '#242424', opacity: 220 };
        const sample = {
            artworkPresets: [{ id: 'sample-artwork', name: 'Title and score', portrait: layout,
                landscape: { ...layout, bandHeight: .22, fontSize: .045 }, inputs: [{ name: 'score', type: 'Number' }] }]
        };
        return `# Deletion Requests — artwork presets

Generate native JSON using the version and format below. Use synthetic examples; never ask for connection credentials or production paths. Import adds local drafts with new preset IDs. Save each preset after review, then select it in the intended handler or automatic-rule block. Importing or saving a new preset does not attach it to existing blocks.

## Layouts and variables
- Supply both portrait and landscape. Portrait applies to tall or square images, Landscape to wide images. Existing images only; no source image is created.
- Built-in tokens: {title}, {date}, {days}, {hours}, {quality}, {handler}, {status}. The editor previews today's local date; runtime date and timing values come from the request.
- Use up to 12 custom {variable} names across both layouts. Start with an ASCII letter and use up to 32 letters, digits, underscores or hyphens. A token can use a named canvas wire directly. For a preset-defined typed input, include its name and type (Text, Number, Date or Boolean) in inputs. Missing or unwired values display Unavailable.
- A layout uses a top/bottom band or an optional layers array of up to 12 text or rectangle layers. Layer position and size are fractions of the image; keep the whole layer inside the canvas. Use #RRGGBB colors and opacity 0–255. Use an exported preset as a schema example for layer geometry and styling.
- In the canvas, Update artwork needs a Boolean trigger and the matching typed inputs. Artwork actions can run independently of collection changes or removal requests.

## Example
\`\`\`json
${JSON.stringify({ version: 1, format: 'deletion-requests-presets', ...sample }, null, 2)}
\`\`\`
`;
    }
    let retainPresets;
    function presetEditors(form) {
        const drafts = window.DeletionRequestsUI?.editorDraft?.('artwork', token) ?? new Map();
        const keep = () => window.DeletionRequestsUI?.editorDraft?.('artwork', token, drafts.size ? drafts : null);
        const groups = [
            { key: 'artworkPresets', label: 'artwork', title: 'Artwork presets', empty: 'No artwork presets yet.', drafts }
        ];
        const library = node('div'); library.className = 'dq-art-selection-grid';
        const panel = node('section'); panel.className = 'dq-preset-editor'; panel.hidden = true; panel.setAttribute('aria-labelledby', 'dqPresetTitle');
        form.append(library, panel);
        const saved = group => get(settings, group.key) ?? [];
        const documentFor = presets => ({ version: 1, format: 'deletion-requests-presets', ...presets });
        const exportSet = group => [...new Map([
            ...saved(group).map(preset => [get(preset, 'id'), preset]),
            ...[...group.drafts].map(([id, draft]) => [id, draft.preset])
        ]).values()];
        function exchange(parent, group, preset) {
            const generation = epoch;
            const valid = () => current(generation) && visible() && !pendingAction;
            if (preset) {
                window.RemovalCanvas.jsonExchange(parent, {
                    title: `Export ${group.label} preset`, valid,
                    exports: [[`Export this ${group.label} preset`, `deletion-requests-${group.label}.json`, () => documentFor({ [group.key]: [preset()] })]],
                    guide: [`${group.title} guide`, () => presetGuide(group.label === 'artwork')]
                });
                return;
            }
            window.RemovalCanvas.jsonExchange(parent, {
                title: `Import / export ${group.label} presets`, label: `${group.title} (JSON)`, valid,
                exports: [
                    [`Export all ${group.label} presets`, `deletion-requests-${group.label}.json`, () => documentFor({ [group.key]: exportSet(group) })]
                ],
                imports: [['Add preset drafts', async (document, current) => {
                    const result = await api('/import', 'POST', { document });
                    if (!current()) return;
                    if ((get(result, 'collectionPresets') || []).length)
                        throw Object.assign(new Error(), { importMessage: 'Choose collections directly in workflow blocks. Nothing imported.' });
                    const incoming = groups.map(group => [group, get(result, group.key) ?? []]);
                    if (incoming.some(([group, presets]) => exportSet(group).length + presets.length > (group.label === 'artwork' ? 25 : 50)))
                        throw Object.assign(new Error(), { importMessage: 'This import would exceed the preset limit. Nothing imported.' });
                    for (const [group, presets] of incoming) for (const preset of presets) {
                        const id = newId();
                        const { Id, ...value } = preset;
                         group.drafts.set(id, { preset: { ...value, id }, previous: null });
                    }
                    showLibrary(group);
                    status.textContent = 'Presets imported as drafts. Open each preset to review and save.';
                }]],
                guide: [`${group.title} guide`, () => presetGuide(group.label === 'artwork')]
            });
        }
        function newTemplate(layout) {
            const defaults = get(settings, layout);
            const fields = ['position', 'bandHeight', 'fontSize', 'foreground', 'background', 'opacity'];
            return { text: '{title}', ...Object.fromEntries(fields.map(key => [key, get(defaults, key)])) };
        }
        function publishPresets() {
            page.dispatchEvent(new CustomEvent('dq-presentation-presets-saved', { detail: {
                artworkPresets: (get(settings, 'artworkPresets') ?? []).map(preset => ({ id: get(preset, 'id'), name: get(preset, 'name'), inputs: get(preset, 'inputs') })),
                collectionPresets: get(settings, 'collectionPresets') ?? []
            } }));
        }
        function showLibrary(focusGroup, focusId) {
            retainPresets = keep;
            disposeStudios();
            panel.hidden = true; panel.replaceChildren();
            library.hidden = false; library.replaceChildren();
            let focus;
            for (const group of groups) {
                const card = node('section'); card.className = 'dq-settings-card dq-preset-card';
                const heading = node('h3', group.title); heading.id = `dq-${group.label}-presets`; card.setAttribute('aria-labelledby', heading.id);
                const header = node('div'); header.className = 'dq-section-heading';
                const title = node('div'); title.className = 'dq-title-help'; title.append(heading);
                const help = window.SuiteAdminUI?.help?.('Create a portrait and landscape design, then choose the preset in an Update artwork block in a rule or handler.', 'How artwork presets are used');
                if (help) title.append(help);
                header.append(title); card.append(header);
                const create = button(header, `New ${group.label} preset`, () => open(group));
                if (focusGroup === group) focus = create;
                const items = new Map(saved(group).map(preset => [get(preset, 'id'), preset]));
                for (const [id, draft] of group.drafts) items.set(id, draft.preset);
                if (items.size) {
                    const list = node('ul'); list.className = 'dq-preset-list'; card.append(list);
                    for (const [id, item] of items) {
                        const row = node('li'), title = get(item, 'name') || `Untitled ${group.label} preset`;
                        const description = node('div'); description.className = 'dq-preset-description'; description.append(node('strong', title)); row.append(description);
                        const sample = node('span'); sample.className = 'dq-preset-sample'; sample.setAttribute('aria-hidden', 'true');
                        for (const layout of ['portrait', 'landscape']) {
                            const swatch = node('span'); swatch.dataset.layout = layout;
                            const color = get(get(item, layout), 'background');
                            if (/^#[0-9a-f]{6}$/i.test(color || '')) swatch.style.setProperty('--dq-preset-accent', color);
                            sample.append(swatch);
                        }
                        description.prepend(sample);
                        if (group.drafts.has(id)) description.append(node('small', 'Unsaved draft'));
                        const edit = button(row, 'Edit', () => open(group, id));
                        edit.setAttribute('aria-label', `Edit ${group.label} preset: ${title}`);
                        if (focusGroup === group && focusId === id) focus = edit;
                        list.append(row);
                    }
                } else card.append(node('p', group.empty));
                exchange(card, group);
                library.append(card);
            }
            focus?.focus({ preventScroll: true });
        }
        function open(group, id = newId()) {
            const { label, drafts } = group;
            const latestSaved = saved(group).find(preset => get(preset, 'id') === id) ?? null;
            const draft = drafts.get(id);
            let previous = draft ? draft.previous : latestSaved;
            const preset = draft?.preset ?? previous ?? { id, name: '',
                portrait: newTemplate('portrait'), landscape: newTemplate('landscape'), inputs: []
            };
            status.textContent = '';
            const heading = node('h3', `${previous || drafts.has(id) ? 'Edit' : 'New'} ${label} preset`);
            heading.id = 'dqPresetTitle'; heading.tabIndex = -1;
            const header = node('div'); header.className = 'dq-section-heading'; header.append(heading); panel.append(header);
            const actions = node('div'); actions.className = 'dq-actions'; header.append(actions);
            const feedback = node('p'); feedback.className = 'dq-page-status'; feedback.setAttribute('role', 'status'); panel.append(feedback);
            const fields = node('div'); panel.append(fields);
            const name = field(fields, 'Preset name', 'text', get(preset, 'name'));
            name.maxLength = 100; name.required = true;
            let readFields;
            try {
                readFields = artworkFields(fields, preset);
            } catch {
                showLibrary(group, id);
                status.textContent = 'Could not open this preset. Reload the page and try again.';
                return;
            }
            const capture = () => ({ id, name: name.value.trim(), ...readFields.read() });
            exchange(panel, group, capture);
            const initial = JSON.stringify(capture());
            const draftChanged = () => JSON.stringify(capture()) !== initial;
            function remember() {
                if (draftChanged() || drafts.has(id)) drafts.set(id, { preset: capture(), previous });
            }
            retainPresets = () => { remember(); keep(); };
            button(actions, 'Back to presets', () => {
                remember();
                showLibrary(group, id);
            });
            const conflict = node('div'); conflict.hidden = true; panel.append(conflict);
            conflict.tabIndex = -1;
            let unresolved = false, needsRefresh = false;
            function reviewConflict(latest) {
                unresolved = true;
                conflict.hidden = false;
                conflict.replaceChildren(node('h4', 'Saved version changed'), node('p', latest
                    ? `Current saved preset: ${get(latest, 'name')}. Open it to review the latest design.`
                    : 'This preset was deleted while you were editing it.'));
                button(conflict, latest ? 'Open saved version' : 'Back to presets', () => {
                    drafts.delete(id); showLibrary(group, id); if (latest) open(group, id);
                });
                button(conflict, latest ? 'Keep my draft' : 'Keep as a new preset', () => {
                    if (!latest) {
                        const copy = newId();
                        drafts.delete(id); drafts.set(copy, { preset: { ...capture(), id: copy }, previous: null });
                        showLibrary(group, copy); open(group, copy);
                        return;
                    }
                    previous = latest; remember(); unresolved = false; conflict.hidden = true;
                    feedback.textContent = 'Draft kept. Saving will replace the current preset.';
                });
                feedback.textContent = 'Refreshed saved presets. Your draft is still open.';
                conflict.focus();
            }
            if (draft && JSON.stringify(previous) !== JSON.stringify(latestSaved)) reviewConflict(latestSaved);
            async function refreshPreset() {
                settings = get(await api('?includeCatalog=false'), 'settings');
                needsRefresh = false;
                publishPresets();
                const latest = saved(group).find(item => get(item, 'id') === id) ?? null;
                if (JSON.stringify(latest) !== JSON.stringify(previous)) reviewConflict(latest);
                else feedback.textContent = 'The saved preset is unchanged. Review your draft before saving again.';
            }
            async function commit(generation, message, next, success, focusId) {
                if (unresolved) { feedback.textContent = 'Review the saved changes below before saving again.'; return; }
                if (needsRefresh) { await refreshPreset(); return; }
                if (message && !await window.DeletionRequestsUI?.confirm(message, next
                    ? { confirmLabel: 'Save preset' }
                    : { confirmLabel: 'Delete preset', destructive: true })) return;
                if (!current(generation)) return;
                fields.inert = true;
                feedback.textContent = 'Saving…';
                try {
                    settings = await api('/artwork-presets/' + encodeURIComponent(id), 'PUT', {
                        confirmChanges: true, previous: previous ?? null, preset: next
                    });
                    publishPresets();
                    drafts.delete(id);
                    showLibrary(group, focusId);
                    status.textContent = success;
                } catch (error) {
                    if (error.name === 'AbortError' || error.status && error.status < 500 && error.status !== 408 &&
                        error.code !== 'RevisionChanged') throw error;
                    needsRefresh = true;
                    try { await refreshPreset(); }
                    catch (refreshError) {
                        if (refreshError.name === 'AbortError') throw refreshError;
                        feedback.textContent = 'Could not confirm the save. The saved version must be checked before saving again.';
                    }
                } finally { fields.inert = false; }
            }
            action(actions, 'Save preset', generation => {
                name.value = name.value.trim();
                if (!name.reportValidity()) return;
                const next = capture();
                const validation = readFields.validate();
                if (validation) { feedback.textContent = validation; return; }
                const priorInputs = get(previous, 'inputs') ?? [];
                const inputsChanged = priorInputs.length !== next.inputs.length || priorInputs.some(input =>
                    !next.inputs.some(nextInput => nextInput.name === get(input, 'name') && nextInput.type === get(input, 'type')));
                const message = previous && inputsChanged
                    ? 'Save these new inputs? Refresh the inputs on any handler or rule blocks that use this preset before their artwork can update.'
                    : null;
                return commit(generation, message, next, 'Preset saved.', id);
            }, feedback).classList.add('button-submit');
            action(actions, 'Discard changes', async generation => {
                if ((drafts.has(id) || draftChanged()) && !await window.DeletionRequestsUI?.confirm('Discard the unsaved changes to this preset?',
                    { confirmLabel: 'Discard changes', destructive: true })) return;
                if (!current(generation)) return;
                drafts.delete(id); showLibrary(group, id);
            }, feedback);
            if (previous) action(actions, 'Delete preset', generation => commit(generation,
                'Delete this preset? Blocks that use it will become unavailable.',
                null, 'Preset deleted.'), feedback).dataset.tone = 'danger';
            library.hidden = true; panel.hidden = false;
            (previous || drafts.has(id) ? heading : name).focus({ preventScroll: true });
        }
        showLibrary();
    }
    async function load() {
        const generation = epoch, data = await api('?includeCatalog=false'); if (!active || generation !== epoch) return;
        settings = get(data, 'settings'); disposeStudios(); host.replaceChildren();
        const form = node('form'); form.onsubmit = e => e.preventDefault(); host.append(form);
        presetEditors(form);
        const maintenance = node('details'); maintenance.className = 'dq-rule-options';
        const feedback = node('p'); feedback.setAttribute('role', 'status');
        const actions = node('div'); actions.className = 'dq-actions';
        maintenance.append(node('summary', 'Artwork and collection maintenance'), actions, feedback);
        host.append(maintenance);
        for (const [key, label] of [['collectionEnabled', 'Turn off automatic collection'], ['overlaysEnabled', 'Turn off automatic artwork']]) {
            if (!get(settings, key)) continue;
            const control = action(actions, label, async generation => {
                if (!await window.DeletionRequestsUI?.confirm('Turn off this existing assignment? Use canvas blocks to choose presets.') || !current(generation)) return;
                settings = await api('', 'PUT', { confirmChanges: true, settings: { ...settings, [key]: false, handlerArtwork: null } });
                feedback.textContent = 'Assignment turned off.';
                control.remove(); maintenance.querySelector('summary').focus({ preventScroll: true });
            }, feedback);
        }
        action(actions, 'Sync / restore now', async () => {
            feedback.textContent = 'Syncing…';
            await api('/sync', 'POST', {});
            feedback.textContent = presentationStatus(await api('?includeCatalog=false'));
        }, feedback);
        feedback.textContent = presentationStatus(data, false);
        status.textContent = '';
    }
    function presentationStatus(data, showSuccess = true) {
        const status = get(data, 'status');
        const labels = { idle: '', syncing: 'Syncing…', ready: showSuccess ? 'Sync complete.' : '' };
        return labels[status] ?? status ?? '';
    }
    function hide() {
        if (active && token === ApiClient.accessToken()) retainPresets?.();
        retainPresets = null; active = false; epoch++; pendingAction = null;
        controllers.forEach(c => c.abort()); disposeStudios(); host.replaceChildren(); settings = null;
    }
    for (const event of ['viewhide','viewdestroy','pagehide']) page.addEventListener(event, hide);
    const failed = (e, feedback) => { if (e.name !== 'AbortError') feedback.textContent = e.message; };
    function ensureLoaded() {
        if (loading?.epoch === epoch) return loading.promise;
        const entry = { epoch, promise: null }; loading = entry;
        status.textContent = 'Loading presets…';
        entry.promise = load().catch(error => {
            if (!current(entry.epoch) || error.name === 'AbortError') return;
            settings = null;
            failed(error, status);
            host.replaceChildren();
            button(host, 'Retry loading presets', ensureLoaded);
        }).finally(() => { if (loading === entry) loading = null; });
        return entry.promise;
    }
    page.addEventListener('viewshow', () => { if (!active) { active = true; token = ApiClient.accessToken(); if (visible()) ensureLoaded(); } });
    page.addEventListener('dq-section', event => {
        if (event.detail.section !== 'presentation') closeVariableMenu?.();
            else if (!settings) ensureLoaded();
    });
    if (visible()) ensureLoaded();
})();
