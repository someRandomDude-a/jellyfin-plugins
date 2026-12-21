(() => {
    'use strict';
    const copy = x => JSON.parse(JSON.stringify(x));
    const id = () => {
        if (typeof crypto.randomUUID === 'function') return crypto.randomUUID();
        const bytes = crypto.getRandomValues(new Uint8Array(16));
        bytes[6] = (bytes[6] & 15) | 64;
        bytes[8] = (bytes[8] & 63) | 128;
        const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
        return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
    };
    const fallback=['title','year','added','rating','kind','seerr.ownRequest','seerr.is4k','seerr.requestOnly','seerr.requesterId'].map(id=>({id,source:id.startsWith('seerr.')?'seerr':'jellyfin',label:id,type:id==='seerr.requesterId'?'user':id.startsWith('seerr.')?'boolean':id==='added'?'date':['title','kind'].includes(id)?'text':'number'}));
    const catalog=()=>window.RemovalMetadataCatalog||fallback;
    const definition=f=>catalog().find(x=>x.id===f);
    const operatorLabel=op=>({'equals':'is equal to','not-equals':'is not equal to',greater:'is greater than',less:'is less than',before:'is before',after:'is after','older-days':'is older than (days)','newer-days':'is newer than (days)','older-hours':'is older than (hours)','newer-hours':'is newer than (hours)','in-next-days':'is in the next (days)','in-last-days':'is in the last (days)',exists:'is available','not-exists':'is confirmed absent','is-unknown':'has a confirmed missing value'})[op]||op.replaceAll('-',' ');
    const booleanField = f => definition(f)?.type==='boolean';
    const textField = f => ['text','user'].includes(definition(f)?.type);
    const ops = f => definition(f)?.operators|| (booleanField(f)||definition(f)?.type==='user'?['equals','not-equals']:definition(f)?.type==='date'?['older-days','newer-days']:textField(f)?['equals','not-equals','contains']:['equals','not-equals','greater','less']);
    const singleList=op=>['contains','not-contains','contains-partial','not-contains-partial'].includes(op);
    const referenceFits=(condition,left,right)=>!!right&&(condition.conversion?.startsWith('difference-')?right.type==='date':
        left?.type==='list'?(condition.operator==='contains-all'?right.type==='list'&&right.elementType===left.elementType:right.type===(left.elementType||'text')):
        right.type===left?.type&&right.unit===left?.unit);
    const absoluteDate=(field,op)=>definition(field)?.type==='date'&&['before','after','equals','not-equals'].includes(op);
    const noOperand=op=>['exists','not-exists','is-unknown'].includes(op);
    const userField=f=>f?.type==='user'||f?.type==='list'&&f.elementType==='user';
    const presentationNames = { artwork: 'Update artwork', 'add-collection': 'Add to collection', 'remove-collection': 'Remove from collection' };
    const isPresentation = n => !!n && Object.hasOwn(presentationNames, n.kind);
    const fieldAt=(n,index)=>n.kind==='artwork'?n.artworkFields?.[index-1]:index===1?n.condition?.usersField||n.condition?.referenceField:n.condition?.field;
    const defaultValue=(field,operator)=>noOperand(operator)?null:booleanField(field)?true:textField(field)||absoluteDate(field,operator)?'':definition(field)?.type==='list'&&!operator.startsWith('count-')?(singleList(operator)?'':[]):30;
    const valueContract=c=>{const f=definition(c.field)||{};if(c.conversion)return {type:'number',unit:c.conversion==='count'?'items':c.conversion.endsWith('hours')?'hours':c.conversion.endsWith('days')?'days':c.conversion==='unix-seconds'?'seconds':null};if(f.type==='date'&&!absoluteDate(c.field,c.operator))return {type:'number',unit:c.operator.includes('hours')?'hours':'days'};if(f.type==='list')return c.operator.startsWith('count-')?{type:'number',unit:'items'}:singleList(c.operator)?{type:'text',unit:null}:{type:'list',unit:null};return {type:f.type,unit:f.unit||null};};
    const conditions = g => g.nodes.flatMap(n => n.kind === 'condition' ? [{...n.condition,...(n.valueInput?{value:g.nodes.find(x=>x.id===n.inputs.at(-1)&&x.kind==='value')?.value}:{} )}] : n.kind === 'custom' ? conditions(n.circuit) : []);
    const colors={boolean:'var(--dq-type-boolean,#74bd90)',number:'var(--dq-type-number,#e0b05c)',date:'var(--dq-type-date,#b59be3)',text:'var(--dq-type-text,#77b9dc)',user:'var(--dq-type-user,#db94b6)',list:'var(--dq-type-list,#70c3bc)',metadata:'var(--dq-type-metadata,#a6adb9)',request:'var(--dq-type-request,#e29377)'};
    const fanIn=kind=>['and','or','xor'].includes(kind);
    const gatePath=kind=>({and:'M10 5 H110 C250 5 250 115 110 115 H10 Z',or:'M10 5 Q145 5 215 60 Q145 115 10 115 Q65 60 10 5 Z',xor:'M24 5 Q145 5 215 60 Q145 115 24 115 Q77 60 24 5 Z M8 5 Q63 60 8 115',not:'M10 5 L200 60 L10 115 Z M225 60 A10 10 0 1 1 205 60 A10 10 0 1 1 225 60'})[kind];
    const logicName=n=>['and','or','xor','not'].includes(n.kind.toLowerCase())?n.kind.toUpperCase():null;
    const gateMeaning = { and: 'All true', or: 'Any true', xor: 'Exactly one true', not: 'Invert' };
    const gateLabel = kind => `${kind.toUpperCase()} · ${gateMeaning[kind.toLowerCase()]}`;
    const artworkTypes = { boolean: 'Boolean', date: 'Date', number: 'Number', text: 'Text' };
    const artworkBuiltIns = new Set(['date', 'days', 'hours', 'quality', 'title', 'handler', 'status']);

    function gateShape(kind, backdrop = false) {
        const ns = 'http://www.w3.org/2000/svg';
        const shape = document.createElementNS(ns, 'svg'), path = document.createElementNS(ns, 'path');
        shape.classList.add(backdrop ? 'ar-gate-shape' : 'dq-gate-icon');
        shape.setAttribute('viewBox', '0 0 230 120');
        shape.setAttribute('aria-hidden', 'true');
        if (backdrop) shape.setAttribute('preserveAspectRatio', 'none');
        path.setAttribute('d', gatePath(kind.toLowerCase()));
        shape.append(path);
        return shape;
    }

    function fixedSwitch(label, initial, update) {
        const toggle = document.createElement('button');
        toggle.type = 'button';
        toggle.className = 'dq-fixed-switch';
        toggle.setAttribute('role', 'switch');
        toggle.setAttribute('aria-label', label);
        const track = document.createElement('span'), text = document.createElement('span');
        track.className = 'dq-switch-track';
        track.setAttribute('aria-hidden', 'true');
        toggle.append(track, text);
        let value = Boolean(initial);
        const paint = () => {
            toggle.setAttribute('aria-checked', String(value));
            text.textContent = value ? 'True' : 'False';
        };
        toggle.onclick = () => {
            if (update(!value) === false) return;
            value = !value;
            paint();
        };
        paint();
        return toggle;
    }

    function mergeArtworkInputs(declared, current) {
        const names = new Set(declared.map(input => input.name.toLowerCase()));
        return [...declared, ...current.filter(input => !names.has(input.name.toLowerCase()))];
    }

    function artworkInputName(host, origin, inputs, type, apply) {
        if (host.querySelector('.dq-art-input-name[open]')) return;
        const dialog = element('dialog'), heading = element('h3', 'Name artwork input');
        dialog.className = 'dq-modal dq-art-input-name';
        heading.id = 'dq-art-input-' + id();
        dialog.setAttribute('aria-labelledby', heading.id);
        const label = element('label', 'Input name'), name = element('input'), hint = element('p', `${type} · Enter a name without braces, e.g. remaining_days.`);
        name.required = true;
        name.maxLength = 32;
        name.pattern = '[A-Za-z][A-Za-z0-9_\\-]{0,31}';
        name.title = 'Start with a letter; use letters, numbers, underscores or hyphens.';
        label.append(name);
        const actions = element('div'), submit = element('button', 'Connect'), cancel = element('button', 'Cancel');
        actions.className = 'dq-actions';
        submit.type = 'button';
        submit.className = 'emby-button raised button-submit';
        cancel.className = 'emby-button';
        cancel.type = 'button';
        actions.append(submit, cancel);
        dialog.append(heading, label, hint, actions);
        const lifecycle = new AbortController();
        dialog.onclose = () => {
            lifecycle.abort();
            dialog.remove();
            if (origin?.isConnected && !origin.closest('[hidden]')) origin.focus({ preventScroll: true });
        };
        cancel.onclick = () => dialog.close();
        const outside = event => {
            if (event.target !== dialog) return false;
            const { left, top, right, bottom } = dialog.getBoundingClientRect();
            return event.clientX < left || event.clientX >= right || event.clientY < top || event.clientY >= bottom;
        };
        let backdropPressed = false;
        dialog.onpointerdown = event => { backdropPressed = event.button === 0 && outside(event); };
        dialog.onpointercancel = () => { backdropPressed = false; };
        dialog.onclick = event => {
            if (backdropPressed && outside(event)) dialog.close();
            backdropPressed = false;
        };
        name.oninput = () => name.setCustomValidity('');
        name.onkeydown = event => {
            if (event.key !== 'Enter' || event.isComposing) return;
            event.preventDefault();
            submit.click();
        };
        submit.onclick = () => {
            if (!name.reportValidity()) return;
            const value = name.value, key = value.toLowerCase();
            if (artworkBuiltIns.has(value) || inputs.some(input => input.name.toLowerCase() === key)) {
                name.setCustomValidity('That name is already in use.');
                name.reportValidity();
                return;
            }
            dialog.close();
            apply({ name: value, type });
        };
        if (typeof dialog.showModal !== 'function') return;
        const page = host.closest('#deletionQueueAdmin');
        for (const event of ['dq-section', 'viewhide', 'viewdestroy', 'pagehide']) {
            page?.addEventListener(event, () => dialog.close(), { signal: lifecycle.signal });
        }
        host.append(dialog);
        dialog.showModal();
        name.focus();
    }
    const defaultHelp=(type,unit)=>'Default: '+(({boolean:'false',number:'0'+(unit?' '+unit:''),text:'empty text',list:'empty list',users:'empty list',date:'Unknown',user:'Unknown',userdates:'Unknown',usernumbers:'0',userbooleans:'false'})[type?.toLowerCase()]||'Unknown');
    const fieldDefault=f=>f?.default?'Default: '+f.default:defaultHelp(f?.type,f?.unit);
    const saveShortcut=event=>(event.ctrlKey||event.metaKey)&&!event.altKey&&!event.shiftKey&&event.key.toLowerCase()==='s';
    function blockLibrary(layout){
        const details=document.createElement('details'),summary=document.createElement('summary'),items=document.createElement('div');
        details.className='dq-block-library';summary.textContent='Add a block';items.className='dq-library-items';
        details.append(summary,items);layout.append(details);return {details,items};
    }
    function blockPlacement(viewport, stage, zoom, notice) {
        const preview = document.createElement('span');
        preview.className = 'dq-placement-preview';
        preview.hidden = true;
        preview.setAttribute('aria-hidden', 'true');
        viewport.after(preview);
        let selected, dragged;
        const clear = () => {
            selected?.button.removeAttribute('aria-pressed');
            selected = dragged = null;
            preview.hidden = true;
            delete viewport.dataset.placing;
        };
        function place(item, x, y) {
            const bounds = stage.getBoundingClientRect();
            clear();
            item.add(Math.round((x - bounds.left) / zoom()), Math.round((y - bounds.top) / zoom()));
        }
        viewport.addEventListener('pointermove', event => {
            if (!selected || event.pointerType === 'touch') return;
            preview.hidden = false;
            preview.style.left = event.clientX + 'px';
            preview.style.top = event.clientY + 'px';
        });
        viewport.addEventListener('pointerleave', () => preview.hidden = true);
        viewport.addEventListener('click', event => {
            if (!selected || event.button !== 0 || event.target.closest(canvasItem)) return;
            event.stopImmediatePropagation();
            place(selected, event.clientX, event.clientY);
        }, true);
        viewport.addEventListener('keydown', event => {
            if (!selected) return;
            if (event.key === 'Escape') clear();
            else if (event.key === 'Enter' && event.target === viewport) {
                const bounds = viewport.getBoundingClientRect();
                event.preventDefault();
                place(selected, bounds.left + bounds.width / 2, bounds.top + bounds.height / 2);
            }
        });
        viewport.addEventListener('dragover', event => {
            if (!dragged) return;
            event.preventDefault();
            event.dataTransfer.dropEffect = 'copy';
        });
        viewport.addEventListener('drop', event => {
            if (!dragged) return;
            event.preventDefault();
            place(dragged, event.clientX, event.clientY);
        });
        return (button, label, add) => {
            const item = { button, add };
            button.draggable = true;
            button.addEventListener('dragstart', event => {
                clear();
                dragged = item;
                event.dataTransfer.setData('text/plain', label);
                event.dataTransfer.effectAllowed = 'copy';
            });
            button.addEventListener('dragend', clear);
            return () => {
                clear();
                selected = item;
                button.setAttribute('aria-pressed', 'true');
                preview.textContent = label;
                viewport.dataset.placing = 'true';
                viewport.focus({ preventScroll: true });
                notice('Click empty canvas to place ' + label + ', or press Enter. Escape cancels.');
            };
        };
    }
    const providerNames = { jellyfin: 'Jellyfin', seerr: 'Seerr', radarr: 'Radarr', sonarr: 'Sonarr' };
    function markProvider(control, source) {
        if (Object.hasOwn(providerNames, source)) control.dataset.metadataProvider = source;
    }
    function wirePicker(host, origin, title, choices, apply) {
        if (host.querySelector('.dq-wire-picker[open]')) return;
        const dialog = document.createElement('dialog');
        dialog.className = 'dq-modal dq-wire-picker';
        const heading = document.createElement('h3');
        heading.id = 'dq-wire-' + id();
        heading.textContent = title;
        dialog.setAttribute('aria-labelledby', heading.id);
        dialog.append(heading);
        const field = document.createElement('label');
        const select = document.createElement('select');
        select.required = true;
        field.append('Connect from', select);
        const actions = document.createElement('div');
        actions.className = 'dq-actions';
        const connect = document.createElement('button'), cancel = document.createElement('button');
        connect.type = 'button'; connect.textContent = 'Connect'; connect.className = 'emby-button raised button-submit';
        connect.disabled = true;
        cancel.type = 'button'; cancel.textContent = choices.length ? 'Cancel' : 'Close'; cancel.className = 'emby-button';
        select.onchange = () => { connect.disabled = !select.value; };
        function populate(query = '') {
            select.replaceChildren(new Option('Choose an output', ''));
            choices.forEach(({ label }, index) => {
                if (label.toLowerCase().includes(query)) select.add(new Option(label, String(index)));
            });
            if (select.options.length === 1) select.options[0].textContent = 'No matching outputs';
            connect.disabled = true;
        }
        let search;
        actions.append(cancel);
        if (choices.length) {
            actions.prepend(connect);
            if (choices.length > 12) {
                const label = document.createElement('label');
                search = document.createElement('input'); search.type = 'search';
                label.append('Find an output', search); dialog.append(label);
                search.oninput = () => populate(search.value.trim().toLowerCase());
            }
            populate();
            dialog.append(field);
        } else {
            const empty = document.createElement('p');
            empty.textContent = 'No compatible outputs. Add a block that provides this input.';
            dialog.append(empty);
        }
        dialog.append(actions);
        const lifecycle = new AbortController();
        const page = host.closest('#deletionQueueAdmin');
        function dispose() { lifecycle.abort(); dialog.remove(); }
        function close(restoreFocus = true) {
            if (dialog.open) dialog.close();
            dispose();
            if (restoreFocus && origin.isConnected && !origin.closest('[hidden]')) origin.focus({ preventScroll: true });
        }
        cancel.onclick = () => close();
        dialog.oncancel = event => { event.preventDefault(); close(); };
        dialog.onclose = dispose;
        dialog.onclick = event => {
            if (event.target !== dialog) return;
            const bounds = dialog.getBoundingClientRect();
            if (event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom) close();
        };
        connect.onclick = () => {
            const choice = select.value && choices[Number(select.value)];
            if (!choice) return;
            close();
            if (origin.isConnected && !origin.closest('[hidden]')) apply(choice);
        };
        host.append(dialog);
        if (typeof dialog.showModal !== 'function') { dispose(); return; }
        for (const event of ['dq-section', 'viewhide', 'viewdestroy', 'pagehide']) {
            page?.addEventListener(event, () => close(false), { signal: lifecycle.signal });
        }
        dialog.showModal();
        (search || (choices.length ? select : cancel)).focus();
    }
    function canvasHelp(toolbar) {
        const guidance = 'Drag a block from the palette, or select it and click the canvas to place it. Choose an input or drag from an output to connect. Ctrl+scroll zooms. Middle-drag or swipe to pan. Escape cancels; Ctrl/Cmd+Z undoes.';
        const help = window.SuiteAdminUI?.help?.(guidance, 'Canvas help');
        if (help) { toolbar.append(help); return; }
        const details = document.createElement('details'), summary = document.createElement('summary'), text = document.createElement('p');
        details.className = 'dq-canvas-help-menu';
        summary.textContent = 'Canvas help';
        text.textContent = guidance;
        details.append(summary, text);
        toolbar.append(details);
    }
    function canvasNotice(root,anchor,status){
        const pop=document.createElement('div');pop.className='dq-canvas-note';pop.hidden=true;pop.setAttribute('aria-hidden','true');root.append(pop);
        let point=null,timer=null,invalid=null;
        const track=e=>{if(e.pointerType!=='touch')point={x:e.clientX,y:e.clientY};};
        root.addEventListener('pointermove',track);root.addEventListener('pointerdown',track);
        return (text,block)=>{
            if(!text)return;if(status.textContent!==text)status.textContent=text;
            const rect=anchor.getBoundingClientRect(),fallback=block?.getBoundingClientRect()||rect;
            const x=point?.x??fallback.left+16,y=point?.y??fallback.top+18;
            pop.hidden=true;invalid?.removeAttribute('data-invalid-cue');void pop.offsetWidth;
            pop.hidden=false;pop.textContent=text;pop.dataset.invalid=String(!!block);
            pop.style.left=Math.max(8,Math.min(x+12,window.innerWidth-pop.offsetWidth-8))+'px';
            pop.style.top=Math.max(8,Math.min(y+14,window.innerHeight-pop.offsetHeight-8))+'px';
            invalid=block;block?.setAttribute('data-invalid-cue','true');
            clearTimeout(timer);timer=setTimeout(()=>{pop.hidden=true;invalid?.removeAttribute('data-invalid-cue');invalid=null;},2600);
        };
    }
    const additive=event=>event.ctrlKey||event.metaKey;
    const canvasItem='[data-node-id],[data-id],.ar-block,button,input,select,textarea,path,a,[contenteditable=true]';
    const editable='button:not(.dq-editable-title),input,select,textarea,a,summary,[contenteditable=true],.ar-metadata-outputs,.dq-node-options';
    function panCanvas(viewport,read,update,begin,end=()=>{}){
        let drag=null;
        viewport.addEventListener('pointerdown',event=>{
            if(drag||viewport.dataset.placing||!(event.button===1||event.pointerType==='touch'&&!event.target.closest(canvasItem)))return;
            event.preventDefault();event.stopImmediatePropagation();
            const [x,y]=read();drag={pointer:event.pointerId,x,y,left:event.clientX,top:event.clientY};
            viewport.setPointerCapture?.(event.pointerId);viewport.dataset.panning='true';begin();
        },true);
        viewport.addEventListener('pointermove',event=>{
            if(drag&&drag.pointer===event.pointerId)update(drag.x+event.clientX-drag.left,drag.y+event.clientY-drag.top);
        });
        const stop=event=>{if(drag&&drag.pointer===event.pointerId){drag=null;viewport.dataset.panning='false';end();}};
        for(const type of ['pointerup','pointercancel','lostpointercapture'])viewport.addEventListener(type,stop);
        viewport.addEventListener('auxclick',e=>{if(e.button===1)e.preventDefault();},true);
    }
    // Keep one delta for the whole group, including when any block hits a limit.
    // Only a completed move commits; Escape and pointer cancellation restore it.
    function blockDrag(card,{select,toggle,items,zoom,locate=node=>node,position,redraw,commit,canCommit=()=>true,minimum=0}){
        let drag=null,moved=false;
        card.addEventListener('pointerdown',e=>{
            if(drag||e.button!==0||e.target.closest(editable))return;
            moved=false;e.preventDefault();
            if(additive(e))return;
            select();
            drag={pointer:e.pointerId,x:e.clientX,y:e.clientY,scale:zoom(),items:items().map(node=>{const {x,y}=locate(node);return {node,x,y};})};
            if(!e.target.closest('.dq-editable-title'))card.setPointerCapture?.(e.pointerId);
        },true);
        card.addEventListener('pointermove',e=>{
            if(!drag||drag.pointer!==e.pointerId)return;
            if(!moved&&Math.hypot(e.clientX-drag.x,e.clientY-drag.y)<4)return;
            if(!moved)card.setPointerCapture?.(e.pointerId);
            const dx=(e.clientX-drag.x)/drag.scale,dy=(e.clientY-drag.y)/drag.scale;
            const x=Math.max(...drag.items.map(p=>minimum-p.x),Math.min(dx,...drag.items.map(p=>10000-p.x)));
            const y=Math.max(...drag.items.map(p=>minimum-p.y),Math.min(dy,...drag.items.map(p=>10000-p.y)));
            moved=true;drag.dx=x;drag.dy=y;for(const p of drag.items)position(p.node,p.x+x,p.y+y);redraw();
        });
        const stop=(e,accepted)=>{
            if(!drag||e&&drag.pointer!==e.pointerId)return;
            const previous=drag;drag=null;
            if(!moved)return;
            if(!accepted||!canCommit()){for(const p of previous.items)position(p.node,p.x,p.y);redraw();}
            else if(previous.dx||previous.dy)commit(previous.items.map(p=>({node:p.node,x:p.x+previous.dx,y:p.y+previous.dy})));
        };
        card.addEventListener('pointerup',e=>stop(e,true));
        card.addEventListener('pointerleave',e=>{if(!moved)stop(e,false);});
        for(const type of ['pointercancel','lostpointercapture'])card.addEventListener(type,e=>stop(e,false));
        card.addEventListener('keydown',e=>{if(e.key==='Escape'&&drag){e.preventDefault();e.stopPropagation();stop(null,false);}});
        card.addEventListener('click',e=>{
            if(e.target.closest(editable))return;
            if(additive(e)||moved){e.preventDefault();e.stopImmediatePropagation();if(additive(e)&&!moved)toggle();moved=false;}
        },true);
    }
    function toggleId(ids,active,id){
        const next=new Set(ids.size?ids:active?[active]:[]);
        if(!next.delete(id))next.add(id);return next;
    }
    // Left drag on blank canvas selects; selection never becomes graph data.
    function boxSelection(viewport,cards,selected,change,begin=()=>{}){
        const box=document.createElement('div');box.className='dq-selection-box';box.hidden=true;box.setAttribute('aria-hidden','true');viewport.append(box);
        let drag=null;
        const bounds=(a,b)=>({left:Math.min(a.x,b.x),right:Math.max(a.x,b.x),top:Math.min(a.y,b.y),bottom:Math.max(a.y,b.y)});
        const point=e=>({x:e.clientX,y:e.clientY});
        viewport.addEventListener('pointerdown',event=>{
            if(drag||event.button!==0||event.pointerType==='touch'||event.target.closest(canvasItem))return;
            event.preventDefault();event.stopImmediatePropagation();viewport.focus({preventScroll:true});
            drag={start:point(event),pointer:event.pointerId,add:event.ctrlKey||event.metaKey};
            viewport.setPointerCapture?.(event.pointerId);box.hidden=false;draw(event);begin();
        },true);
        function draw(event){const area=bounds(drag.start,point(event)),r=viewport.getBoundingClientRect();Object.assign(box.style,{left:area.left-r.left+'px',top:area.top-r.top+'px',width:area.right-area.left+'px',height:area.bottom-area.top+'px'});}
        viewport.addEventListener('pointermove',event=>{if(drag&&drag.pointer===event.pointerId)draw(event);});
        function finish(event,commit){
            if(!drag||drag.pointer!==event.pointerId)return;
            const area=bounds(drag.start,point(event)),add=drag.add;drag=null;box.hidden=true;
            if(!commit)return;
            const ids=add?new Set(selected()):new Set();
            if(area.right-area.left>3||area.bottom-area.top>3)for(const [id,card]of cards()){
                const r=card.getBoundingClientRect();if(r.right>area.left&&r.left<area.right&&r.bottom>area.top&&r.top<area.bottom)ids.add(id);
            }
            change(ids);
        }
        viewport.addEventListener('pointerup',e=>finish(e,true));
        for(const type of ['pointercancel','lostpointercapture'])viewport.addEventListener(type,e=>finish(e,false));
        viewport.addEventListener('keydown',e=>{if(e.key==='Escape'&&drag){drag=null;box.hidden=true;}});
    }
    function downloadText(name, text, type = 'application/json') {
        const url = URL.createObjectURL(new Blob([text], { type })), link = document.createElement('a');
        link.href = url; link.download = name; link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }
    function authoringGuide(host, title, content) {
        const prior = [...host.querySelectorAll('[data-authoring-guide]')].find(guide => guide.dataset.authoringGuide === title);
        if(prior){prior.open=true;prior.querySelector('summary')?.focus();return;}
        const guide=document.createElement('details'),summary=document.createElement('summary'),actions=document.createElement('div');
        const text=window.SuiteAdminUI?.guideContent?.(content)||document.createElement('pre');if(text.tagName==='PRE')text.textContent=content;
        guide.dataset.authoringGuide=title;guide.className='dq-settings-card dq-authoring-guide';guide.open=true;summary.textContent=title;
        actions.className = 'dq-actions';
        toolButton(actions, 'Download guide', () => downloadText(title.toLowerCase().replaceAll(/[^a-z]+/g,'-')+'.md',content,'text/markdown'));
        copyButton(actions, 'Copy guide', content);
        guide.append(summary,actions,text);host.append(guide);summary.focus();
    }
    const element = (tag, text) => {
        const node = document.createElement(tag);
        if (text !== undefined) node.textContent = text;
        return node;
    };
    function toolButton(host, label, action) {
        const button = element('button', label);
        button.type = 'button'; button.className = 'emby-button raised'; button.onclick = action;
        host.append(button); return button;
    }
    function copyButton(host, label, text, selectable) {
        const feedback = element('span'); feedback.setAttribute('role', 'status');
        const button = toolButton(host, label, async () => {
            try {
                await navigator.clipboard.writeText(text);
                if (button.isConnected) feedback.textContent = 'Copied.';
            } catch {
                if (!button.isConnected) return;
                if (selectable) {
                    const selection = window.getSelection(), range = document.createRange();
                    range.selectNodeContents(selectable);
                    selection.removeAllRanges();
                    selection.addRange(range);
                    feedback.textContent = 'Text selected. Use Copy.';
                } else feedback.textContent = 'Copy unavailable. Download the guide instead.';
            }
        });
        host.append(feedback);
        return button;
    }
    function codeSample(text, language) {
        const pre = element('pre'); pre.className = 'dq-code'; pre.tabIndex = 0;
        pre.dataset.suiteJsonSkip = 'true'; pre.setAttribute('aria-label', `${language.toUpperCase()} code`);
        if (window.SuiteAdminUI?.renderCode) window.SuiteAdminUI.renderCode(pre, text, language);
        else pre.textContent = text;
        return pre;
    }
    function jsonExchange(host, { title = 'Import / export', description, label = 'Native JSON', inputId = `dq-json-${id()}`, imports = [], exports = [], guide, valid = () => true }) {
        const section = element('details'); section.className = 'dq-settings-card dq-json-exchange';
        const importActions = element('div'), exportActions = element('div'), helpActions = element('div');
        importActions.className = exportActions.className = helpActions.className = 'dq-actions';
        const feedback = element('p'); feedback.setAttribute('role', 'status'); feedback.className = 'dq-exchange-feedback';
        const input = element('textarea'); input.rows = 8; input.spellcheck = false; input.dataset.json = '';
        const caption = element('label', label); input.id = caption.htmlFor = inputId;
        const upload = element('input'); upload.type = 'file'; upload.accept = '.json,application/json'; upload.hidden = true;
        const output = element('details'); output.hidden = true;
        const code = element('div'); output.append(element('summary', 'Exported JSON'), code);
        const visible = () => section.isConnected && !section.closest('[hidden]') && valid();
        let busy = false, version = 0, uploadVersion = 0;
        if (imports.length) toolButton(importActions, 'Choose JSON file', () => { if (visible() && !busy) upload.click(); });
        upload.onchange = async () => {
            const uploadStamp = ++uploadVersion;
            const file = upload.files[0]; upload.value = '';
            if (!file || !visible() || busy) return;
            const before = input.value;
            try {
                if (file.size > 262144) throw new Error();
                const text = await file.text();
                if (uploadStamp !== uploadVersion || !visible() || busy || input.value !== before) return;
                input.value = text; input.dispatchEvent(new Event('suite-code-update'));
                feedback.textContent = 'File loaded. Choose an import action.';
            } catch { if (uploadStamp === uploadVersion && visible()) feedback.textContent = 'Choose a readable JSON file under 256 KiB.'; }
        };
        for (const [name, apply] of imports) toolButton(importActions, name, async () => {
            if (!visible() || busy) return;
            const document = input.value;
            if (!document.trim() || new Blob([JSON.stringify({ document })]).size > 262144) {
                feedback.textContent = 'Paste or choose JSON that fits within 256 KiB. Split large exports before importing.'; return;
            }
            const stamp = version, current = () => stamp === version && visible();
            busy = true; feedback.textContent = 'Checking JSON…';
            try { const message = await apply(document, current); if (current()) feedback.textContent = message || ''; }
            catch (error) {
                if (current()) feedback.textContent = error?.importMessage || 'Could not import this document. Check the format and references in the AI guide. Nothing imported.';
            } finally { if (stamp === version) busy = false; }
        });
        for (const [name, file, produce] of exports) toolButton(exportActions, name, async () => {
            if (!visible() || busy) return;
            const stamp = version, current = () => stamp === version && visible();
            busy = true;
            try {
                const value = await produce();
                if (!current() || value === undefined) return;
                const text = JSON.stringify(value, null, 2);
                const sample = codeSample(text, 'json'), tools = element('div');
                tools.className = 'dq-actions';
                code.replaceChildren(tools, sample); output.hidden = false;
                const download = toolButton(tools, 'Download JSON', () => {
                    if (current() && download.isConnected) downloadText(file, text);
                });
                copyButton(tools, 'Copy JSON', text, sample);
                output.open = true; output.querySelector('summary').focus();
                feedback.textContent = '';
            } catch (error) { if (current()) feedback.textContent = error?.importMessage || 'Could not export this draft.'; }
            finally { if (stamp === version) busy = false; }
        });
        if (guide) {
            const guideButton = toolButton(helpActions, 'AI guide', () => {
                if (visible()) authoringGuide(section, guide[0], guide[1]());
            });
            guideButton.classList.add('dq-ai-guide');
        }
        section.append(element('summary', title));
        if (description) {
            const note = element('p', description); note.className = 'dq-exchange-note';
            section.append(note);
        }
        const body = element('div'); body.className = 'dq-exchange-body';
        if (imports.length) {
            const panel = element('section'); panel.className = 'dq-exchange-panel';
            panel.append(element('h4', 'Import'), caption, input, upload, importActions);
            body.append(panel);
        }
        const tools = element('section'); tools.className = 'dq-exchange-panel';
        if (exports.length) tools.append(element('h4', 'Export'), exportActions);
        if (guide) tools.append(element('h4', 'Format help'), helpActions);
        if (tools.childElementCount) body.append(tools);
        section.append(body, feedback, output);
        host.append(section);
        return () => {
            version++; uploadVersion++; busy = false;
            input.value = upload.value = feedback.textContent = '';
            input.dispatchEvent(new Event('suite-code-update'));
            output.hidden = true; output.open = false; code.replaceChildren();
            section.querySelector('[data-authoring-guide]')?.remove();
        };
    }
    const signalLabels = { true: 'Active', available: 'Value available', false: 'Inactive', unavailable: 'Unavailable' };
    function markSignal(element, signal) {
        element.dataset.signal = signal;
        if (signalLabels[signal]) element.setAttribute('aria-description', signalLabels[signal]);
        else if (element.title) element.setAttribute('aria-description', element.title);
        else element.removeAttribute('aria-description');
    }
    function testLegend(parent, clear) {
        const legend = element('div'); legend.className = 'dq-test-legend'; legend.hidden = true;
        for (const signal of ['true', 'available', 'false', 'unavailable']) {
            const key = element('span', signalLabels[signal]);
            key.dataset.signal = signal;
            legend.append(key);
        }
        toolButton(legend, 'Clear trace', clear).classList.add('button-flat');
        parent.append(legend);
        return legend;
    }
    function previewDetails() {
        const panel = element('details'); panel.dataset.previewReport = ''; panel.hidden = true;
        panel.append(element('summary', 'Full preview report'));
        const content = element('div'); content.className = 'dq-report-content'; panel.append(content);
        const expanded = new Set(['summary']); let previous;
        function set(report, raw, groups) {
            if (report === previous) return;
            previous = report; panel.hidden = !report; content.replaceChildren();
            if (!report) return;
            const sections = [], list = element('div'); list.className = 'suiteJsonTree dq-report-tree';
            list.tabIndex = 0; list.setAttribute('role', 'region'); list.setAttribute('aria-label', 'Preview report sections');
            const actions = element('div'); actions.className = 'dq-actions';
            function disclosure(host, key, title, render, state) {
                const details = element('details'), summary = element('summary', title);
                if (state) {
                    const tone = state === 'True' ? 'success' : state === 'Unavailable' ? 'warning' : 'neutral';
                    const badge = window.SuiteAdminUI?.badge?.(state, tone);
                    summary.append(' ', badge || document.createTextNode(state));
                }
                details.append(summary);
                details.open = expanded.has(key); let rendered = false;
                function fill() {
                    if (!details.open || rendered) return;
                    rendered = true; render(details);
                }
                details.addEventListener('toggle', () => {
                    if (!details.isConnected) return;
                    if (details.open) expanded.add(key); else expanded.delete(key);
                    fill();
                });
                host.append(details); fill(); return details;
            }
            // Expand/collapse the report sections as a group. Trace rows inside a
            // section remain individually expandable to keep large reports bounded.
            toolButton(actions, 'Expand sections', () => sections.forEach(section => { section.open = true; }));
            toolButton(actions, 'Collapse sections', () => list.querySelectorAll('details[open]').forEach(item => { item.open = false; }));
            for (const [key, title, value, rows] of groups) {
                if (value === undefined) continue;
                const items = rows?.(value);
                sections.push(disclosure(list, key, items ? `${title} (${items.length})` : title, host => {
                    if (!items?.length) { host.append(codeSample(JSON.stringify(value, null, 2), 'json')); return; }
                    for (const [id, name, data, state] of items) disclosure(host, `${key}:${id}`, name,
                        row => row.append(codeSample(JSON.stringify(data, null, 2), 'json')), state);
                }));
            }
            const language = raw ? 'yaml' : 'json', text = raw || JSON.stringify(report, null, 2);
            const source = disclosure(content, 'raw', `Raw ${language.toUpperCase()}`, host => {
                toolButton(host, `Download ${language.toUpperCase()}`, () => {
                    if (host.isConnected && previous === report) downloadText(`preview.${language}`, text, 'text/plain');
                });
                host.append(codeSample(text, language));
            });
            source.className = 'dq-report-raw'; content.prepend(actions, list);
        }
        return { panel, set };
    }
    function ruleGuide(part) {
        return `# Deletion Requests — ${part} authoring guide

## Choose the right exchange
- \`Rules → Import / export rules\` transfers matching rules and library selections. Use \`Add disabled drafts\` to keep existing rules and give the imports new IDs. \`Replace draft\` keeps the file’s IDs and turns off scheduling in the draft. Nothing changes on the server until you save.
- \`Removal request settings → Workflow blocks\` transfers delay, checks and actions as separate workflow graph JSON. For a rule that creates requests, set up its own workflow before enabling it. Review local libraries, users and presets before saving. \`Test\` is read-only.
- \`Rule circuit → Import / export blocks\` reuses a matching circuit as a custom block. This uses a different document from workflow blocks.

## Ask an AI for a draft
Use native JSON. Share a synthetic or redacted example. Do not share passwords, API keys, session tokens, personal history or production paths. Do not invent library or Jellyfin user IDs. Ask for JSON plus a short explanation of what will and will not match.

## Documents
 - Rule set: { "version":2, "format":"deletion-requests-rules", "rules":[rule], "filters":[filter] }. Set targetScope to "season", "series", "movie", "movie-season" or null (movies and entire series). Version 1 rules keep their original movies-and-whole-series scope. Include every rule referenced by a library filter's outputs array, or use [] to import it disconnected. A filter has id, name, libraryId (a local Jellyfin library GUID), predicate (a rule without targetScope) and outputs (rule IDs). A disabled predicate means no extra filter: items still have to be in that library. Any independently matching connected library filter may qualify.
- Rule: { "id":"rule-id", "name":"Rule name", "enabled":false, "match":"all", "conditions":[condition] }. At least one declared condition is required, even with a circuit. A circuit, when present, controls evaluation. A flat rule uses "all" (AND) or "any" (OR). Select a library before enabling. reviewBeforeSubmission:true stages candidates for review. noMatchDays (1–365, default 30) sets the expiry window after a confirmed miss.
- A saved enabled rule can submit a request or change presentation when run. Submission review is separate from consent and administrator approval, and only Deletion Requests dispatches removal. Radarr handles movies and Sonarr handles whole series or seasons after opt-in and exact verification. Seerr supplies optional requester metadata.
- Import custom block takes a complete reusable circuit: { "version":3, "nodes":[node], "zoom":1, "panX":0, "panY":0 }. After import, place it from the palette and connect its Boolean output. Each node has id, kind, x, y and inputs (source node IDs). Use "metadata" with source and no inputs, "condition" with condition and matching metadata input, and one "delete" result with one Boolean input. No "start" node in formats 2 or 3. Nested "custom" nodes have a circuit and no inputs. A custom block cannot run arbitrary code or access the parent graph.

 - In a version 3 rule, use "artwork" with a presetId from Artwork, or "add-collection" and "remove-collection" with a Jellyfin collectionId. The first input is a Boolean trigger. Only true queues a change, independently of the removal proposal and submission review. These blocks are unavailable in filters and custom circuits. Leave the delete result's inputs as [""] for a presentation-only rule.
 - For "artwork", artworkInputs is an array of {name,type} after the trigger. Include the preset's declared inputs and any named canvas inputs used as {name} in the design. Supply matching source node IDs or "" for unavailable values. artworkFields is a parallel array of metadata field IDs or null per placeholder (omit identities, Seerr fields and paths). Missing values display Unavailable. Test remains read-only.
- Use "and", "or", "xor" with 2+ Boolean inputs. XOR requires distinct input sources and exactly one true, not parity. "not" has exactly one Boolean input. No immediate cycles. An unavailable value cannot become affirmative evidence through NOT; an independent known true OR branch still qualifies.
- Condition: { "field":"year", "operator":"less", "value":2000 }. For two metadata operands use referenceField and wire its source second. Dates are ISO 8601 or a numeric age for age operators. Compatible comparisons require matching types/units; use only documented conversions. "exists", "not-exists" and "is-unknown" take null, no operand. "is-unknown" matches confirmed absence for dates and users. Failed reads stay unavailable and do not match.
- For Last played of each selected user use field:"jellyfin.lastPlayedAt" and usersField with a user or user-list field (for example "seerr.requesterId" or "seerr.requesters"). Connect the Jellyfin metadata node first and the user metadata node second. Omit referenceField, conversion and valueInput. All selected users must pass, an empty list does not pass, and unavailable playback is not verified absence.
- Defaults shown in the editor describe missing values, not proof of a successful read. Do not build removal authority on failed reads or fabricate playback, user identity, consent, approval or target verification from a fallback.
- For a wired value use circuit format 3, a "value" node with valueType, value and optional valueUnit, and set valueInput:true on the condition and place the value node last in inputs. It must match the comparison operand's type/unit; do not wire a value to a presence test.
- Limits: 50 declared conditions per rule, 128 nodes per circuit, 256 across nesting, 4 nested levels, depth 64, IDs of 1–100 ASCII letters/digits/_/-. Review native JSON on canvas and test with representative matches and non-matches before enabling.

## Example disabled rule to import
\`\`\`json
 ${JSON.stringify({version:2,format:'deletion-requests-rules',rules:[{id:'older-seasons',name:'Review older seasons',targetScope:'season',enabled:false,match:'all',reviewBeforeSubmission:true,conditions:[{field:'jellyfin.lastEpisodeAdded',operator:'older-days',value:90}]}],filters:[]},null,2)}
\`\`\`

## Example custom circuit
\`\`\`json
${JSON.stringify({version:3,nodes:[{id:'native',kind:'metadata',source:'jellyfin',x:40,y:40,inputs:[]},{id:'old',kind:'condition',x:340,y:40,inputs:['native'],condition:{field:'year',operator:'less',value:2000}},{id:'result',kind:'delete',x:650,y:40,inputs:['old']}]},null,2)}
\`\`\`

## Metadata fields in this build
${catalog().map(f=>`- ${f.id}: ${f.label} (${f.source}, ${f.type}${f.unit?', '+f.unit:''}${f.elementType?', elements '+f.elementType:''}); ${fieldDefault(f)}; operators: ${ops(f.id).join(', ')}${f.conversions?.length?'; conversions: '+f.conversions.join(', '):''}`).join('\n')}
`;
    }
    const nodeLabel=n=>logicName(n)||n.name||presentationNames[n.kind]||
        (n.kind==='metadata' ? n.source[0].toUpperCase()+n.source.slice(1)+' metadata' :
            ({start:'Start',delete:'Result',condition:'Compare',value:'Value',custom:'Custom block'})[n.kind]||n.kind);
    const previewGraph=g=>({...g,nodes:g.nodes.map(({x,y,name,description,expanded,...n})=>n),zoom:undefined,panX:undefined,panY:undefined,sources:undefined});
    const historyGraph=g=>g?({...g,zoom:1,panX:0,panY:0,nodes:g.nodes.map(n=>n.circuit?({...n,circuit:historyGraph(n.circuit)}):n)}):g;
    function restoreGraphView(next,previous){if(!next)return next;for(const key of ['zoom','panX','panY'])if(previous?.[key]!==undefined)next[key]=previous[key];for(const n of next.nodes)if(n.circuit)restoreGraphView(n.circuit,previous?.nodes.find(old=>old.id===n.id)?.circuit);return next;}
    // One in-flight read, trailing debounce, no automatic retry, and no stale evidence.
    function livePreview(run,apply,clear,failed,valid=()=>true,delay=400){
        let timer=null,running=false,pending=null,key=null,generation=0,result,disposed=false;
        const drain=async()=>{timer=null;if(disposed||running||!pending)return;const job=pending;pending=null;if(!valid())return;running=true;try{const value=await run(job.data);if(!disposed&&valid()&&job.generation===generation){result=value;apply(value);}}catch(error){if(!disposed&&valid()&&job.generation===generation)failed(error);}finally{running=false;if(!disposed&&pending&&timer===null)void drain();}};
        const api={schedule(data,force=false,identity=data===null?null:JSON.stringify(data)){if(disposed)return;if(data===null){api.clear();return;}if(identity===key&&(!force||running||pending)){if(result!==undefined&&valid())apply(result);return;}key=identity;generation++;result=undefined;clear();pending={data:copy(data),generation};if(timer!==null)clearTimeout(timer);timer=null;if(force&&!running)void drain();else timer=setTimeout(drain,force?0:delay);},clear(){generation++;key=null;result=undefined;pending=null;if(timer!==null)clearTimeout(timer);timer=null;clear();},dispose(){api.clear();disposed=true;}};return api;
    }
    function inspectSignal(host, title, data, eject, block) {
        host.querySelector('.dq-signal-inspector')?.remove();
        const panel = document.createElement('aside'), heading = document.createElement('h4'), pre = document.createElement('pre');
        panel.className = 'dq-signal-inspector';
        panel.setAttribute('role', 'region');
        panel.setAttribute('aria-label', 'Test signal details');
        heading.textContent = title;
        pre.textContent = JSON.stringify(data, null, 2).slice(0, 32768);
        panel.append(heading, pre);
        if (block) {
            pre.dataset.codeLanguage = 'json';
            pre.tabIndex = 0;
            pre.setAttribute('aria-label', 'Block signal JSON');
            const closeOnBlur = event => {
                const next = event.relatedTarget;
                if (!panel.isConnected || !block.contains(next) && !panel.contains(next)) {
                    panel.remove();
                    block.removeEventListener('focusout', closeOnBlur);
                }
            };
            block.addEventListener('focusout', closeOnBlur);
            panel.addEventListener('focusout', closeOnBlur);
            pre.addEventListener('keydown', event => {
                if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'a') {
                    event.preventDefault();
                    const selection = window.getSelection(), range = document.createRange();
                    range.selectNodeContents(pre);
                    selection.removeAllRanges(); selection.addRange(range);
                } else if (event.key === 'Escape') {
                    event.stopPropagation(); block.focus({ preventScroll: true }); panel.remove();
                }
            });
        } else {
            if (eject) {
                const button = document.createElement('button');
                button.type = 'button';
                button.className = 'dq-eject';
                button.textContent = '⏏ Eject wire';
                button.onclick = eject;
                panel.append(button);
            }
            const close = document.createElement('button');
            close.type = 'button';
            close.textContent = 'Close details';
            close.onclick = () => panel.remove();
            panel.append(close);
        }
        host.append(panel);
        return panel;
    }
    function gradient(svg,path,x,y,tx,ty,from,to){const ns=svg.namespaceURI,defs=svg.querySelector('defs')||document.createElementNS(ns,'defs');if(!defs.parentNode)svg.prepend(defs);const grad=document.createElementNS(ns,'linearGradient'),key='wire-'+id();grad.id=key;grad.setAttribute('gradientUnits','userSpaceOnUse');for(const [k,v]of Object.entries({x1:x,y1:y,x2:tx,y2:ty}))grad.setAttribute(k,v);const length=Math.max(1,Math.hypot(tx-x,ty-y)),blend=Math.min(.8,Math.max(24,Math.min(100,length*.22))/length);for(const [offset,type]of [[0,from],[.5-blend/2,from],[.5+blend/2,to],[1,to]]){const stop=document.createElementNS(ns,'stop');stop.setAttribute('offset',Math.max(0,Math.min(1,offset)));stop.style.stopColor=colors[type]||colors.metadata;grad.append(stop);}defs.append(grad);path.style.stroke='url(#'+key+')';}
    // Local draft snapshots only: never tokens, preview receipts, revisions or commands.
    function history(read,write,updated=()=>{}) {
        let present=null,past=[],future=[],depth=0;
        const trim=stack=>{while(stack.length>40||stack.reduce((n,s)=>n+s.length*2,0)>4*1024*1024)stack.shift();};
        const api={reset(){present=read();past=[];future=[];updated();},clear(){present=null;past=[];future=[];depth=0;updated();},record(){if(depth||present===null)return;const next=read();if(next===present)return;past.push(present);trim(past);future=[];present=next;updated();},begin(){depth++;},end(){depth=Math.max(0,depth-1);api.record();},transaction(action){api.begin();try{return action();}finally{api.end();}},undo(){if(!past.length)return;future.push(present);trim(future);present=past.pop();write(present);updated();},redo(){if(!future.length)return;past.push(present);trim(past);present=future.pop();write(present);updated();},get canUndo(){return past.length>0;},get canRedo(){return future.length>0;}};return api;
    }
    function arrange(nodes,dependencies,size) {
        const levels=new Map(),visiting=new Set();
        function level(n){if(levels.has(n.id))return levels.get(n.id);if(visiting.has(n.id))return 0;visiting.add(n.id);const inputs=dependencies(n).map(id=>nodes.find(x=>x.id===id)).filter(Boolean);const value=Math.min(12,inputs.length?1+Math.max(...inputs.map(level)):0);visiting.delete(n.id);levels.set(n.id,value);return value;}
        const dimensions=new Map(nodes.map(n=>[n.id,size(n)])),columns=new Map();for(const n of nodes){const col=level(n);if(!columns.has(col))columns.set(col,[]);columns.get(col).push(n);}
        let x=40;for(const [,column]of [...columns].sort((a,b)=>a[0]-b[0])){let y=40;for(const n of column){n.x=x;n.y=y;y+=dimensions.get(n.id).height+48;}x+=Math.max(...column.map(n=>dimensions.get(n.id).width))+80;}
    }
    function fitBlocks(view, viewport, nodes, size) {
        if (!nodes.length || !viewport.clientWidth || !viewport.clientHeight) return;
        const left = Math.min(...nodes.map(n => n.x)), top = Math.min(...nodes.map(n => n.y));
        const width = Math.max(...nodes.map(n => n.x + size(n).width)) - left;
        const height = Math.max(...nodes.map(n => n.y + size(n).height)) - top;
        view.zoom = Math.max(.25, Math.min(1, (viewport.clientWidth - 60) / width, (viewport.clientHeight - 60) / height));
        view.panX = Math.max(24, (viewport.clientWidth - width * view.zoom) / 2) - left * view.zoom;
        view.panY = Math.max(24, (viewport.clientHeight - height * view.zoom) / 2) - top * view.zoom;
    }
    function nearInput(nodes,target,size,width=300,height=300){
        const targetSize=size(target),fits=p=>nodes.every(n=>{const s=size(n);return p.x+width+24<=n.x||n.x+s.width+24<=p.x||p.y+height+24<=n.y||n.y+s.height+24<=p.y;});
        for(let row=0;row<=nodes.length;row++){const offset=row*(height+48);for(const p of [{x:Math.max(0,target.x-width-48),y:target.y+offset},{x:target.x,y:target.y+targetSize.height+48+offset},{x:target.x+targetSize.width+48,y:target.y+offset}])if(fits(p))return p;}
        return {x:target.x,y:Math.max(...nodes.map(n=>n.y+size(n).height))+48};
    }
    function editableTitle(host,label,rename,allowed=()=>host.isConnected){
        const button=document.createElement('button');button.type='button';button.className='dq-editable-title';button.textContent=label;button.title='Rename block';button.setAttribute('aria-label','Rename '+label);host.append(button);
        button.onpointerdown=e=>e.stopPropagation();button.onclick=()=>{if(!allowed())return;const input=document.createElement('input');input.type='text';input.maxLength=100;input.value=button.textContent;input.setAttribute('aria-label','Block title');button.replaceWith(input);input.focus();input.select();let finished=false;
            const finish=apply=>{if(finished)return;finished=true;const value=input.value.trim();if(apply&&value&&value!==button.textContent&&allowed()){rename(value);button.textContent=value;button.setAttribute('aria-label','Rename '+value);}input.replaceWith(button);button.focus();};
            input.onpointerdown=e=>e.stopPropagation();input.onblur=()=>finish(true);input.onkeydown=e=>{if(e.key==='Enter'||e.key==='Escape'){e.preventDefault();e.stopPropagation();finish(e.key==='Enter');}};
        };return button;
    }
    function collectionCreator(parent, selected) {
        const panel = element('details'), label = element('label', 'Collection name'), input = element('input');
        const feedback = element('p'); feedback.setAttribute('role', 'status');
        input.className = 'emby-input'; input.maxLength = 100; input.required = true; label.append(input);
        const submit = toolButton(panel, 'Create collection', async () => {
            const name = input.value.trim();
            if (submit.disabled || !name || !input.reportValidity()) return;
            const client = window.ApiClient, token = client.accessToken();
            submit.disabled = true;
            try {
                const value = await client.ajax({ url: client.getUrl('DeletionQueue/admin/workflows/collections'),
                    type: 'POST', contentType: 'application/json', dataType: 'json', data: JSON.stringify({ name }) });
                if (!panel.isConnected || token !== client.accessToken()) return;
                selected({ id: value.id ?? value.Id, name: value.name ?? value.Name });
                input.value = ''; panel.open = false;
            } catch {
                if (panel.isConnected) feedback.textContent = 'Creation could not be confirmed. Check Jellyfin’s collections before trying again.';
                return;
            }
            finally { if (!feedback.textContent) submit.disabled = false; }
        });
        panel.prepend(element('summary', 'Create collection'), label); panel.append(feedback); parent.append(panel);
    }
    function collectionFinder(parent, selected) {
        const panel = element('details'), label = element('label', 'Collection name'), input = element('input'), results = element('div'), feedback = element('p');
        input.type = 'search'; input.maxLength = 100; label.append(input); feedback.setAttribute('role', 'status');
        panel.append(element('summary', 'Find a collection'), label);
        let loading = false, query = '', skip = 0;
        const load = async (start, search) => {
            if (loading) return;
            loading = true; feedback.textContent = 'Loading collections…';
            const client = window.ApiClient, token = client.accessToken();
            try {
                const parameters = new URLSearchParams({ search, skip: String(start) });
                const data = await client.ajax({ url: client.getUrl('DeletionQueue/admin/workflows/collections?' + parameters), type: 'GET', dataType: 'json' });
                if (!panel.isConnected || token !== client.accessToken()) return;
                skip = start; query = search;
                const items = data.items ?? data.Items ?? [];
                results.replaceChildren();
                for (const row of items) {
                    const item = { id: row.id ?? row.Id, name: row.name ?? row.Name };
                    toolButton(results, item.name, () => {
                        if (!panel.isConnected || token !== client.accessToken()) return;
                        selected(item); panel.open = false;
                    });
                }
                if (skip > 0) toolButton(results, 'Previous', () => load(skip - 50, query));
                if (data.more ?? data.More) toolButton(results, 'Next', () => load(skip + 50, query));
                feedback.textContent = items.length ? '' : 'No collections found.';
            } catch { if (panel.isConnected) feedback.textContent = 'Could not load collections. Try Search again.'; }
            finally { loading = false; }
        };
        toolButton(panel, 'Search', () => load(0, input.value.trim()));
        panel.append(results, feedback); parent.append(panel);
    }
    window.RemovalCanvas={colors,gradient,history,arrange,fitBlocks,nearInput,editableTitle,logicName,gateLabel,gateShape,fixedSwitch,artworkInputName,mergeArtworkInputs,nodeLabel,livePreview,previewGraph,inspectSignal,historyGraph,restoreGraphView,defaultHelp,authoringGuide,ruleGuide,saveShortcut,blockLibrary,blockPlacement,providerNames,markProvider,canvasNotice,boxSelection,panCanvas,blockDrag,toggleId,wirePicker,canvasHelp,jsonExchange,previewDetails,collectionCreator,collectionFinder,markSignal,testLegend,id};
    function legacy(rule) {
        const nodes = [{id:'start',kind:'start',x:40,y:40,inputs:[]}];
        rule.conditions.forEach((condition,i) => nodes.push({id:'c'+i,kind:'condition',x:80,y:160+i*190,inputs:[],condition:copy(condition)}));
        nodes.push({id:'group',kind:rule.match === 'any'?'or':'and',x:400,y:180,inputs:rule.conditions.map((_,i)=>'c'+i)});
        // A one-condition legacy group needs two sockets, without changing its meaning.
        if(rule.conditions.length===1)nodes.at(-1).inputs.push('c0');
        nodes.push({id:'delete',kind:'delete',x:720,y:180,inputs:['group','start']});
        return {version:1,nodes,zoom:1,panX:0,panY:0};
    }
    function upgrade(g) {
        if(g.version>=2)return g;
        const start=g.nodes.find(n=>n.kind==='start');g.nodes=g.nodes.filter(n=>n.kind!=='start');
        const cards=new Map();
        for(const n of g.nodes){if(n.kind==='delete')n.inputs=n.inputs.slice(0,1);if(n.kind==='custom')upgrade(n.circuit);if(n.kind==='condition'){n.inputs=[n.condition.field,n.condition.referenceField].filter(Boolean).map(field=>{const source=definition(field)?.source;if(!source)throw Error('Unknown metadata source');if(!cards.has(source))cards.set(source,{id:id(),kind:'metadata',source,expanded:false,x:start?.x||40,y:(start?.y||40)+cards.size*220,inputs:[]});return cards.get(source).id;});}}
        g.nodes.push(...cards.values());g.version=2;return g;
    }
    function mount(host, rule, changed, {sources=[],allSources=sources,filterMode=false,targets=[],route=null,artworkPresets=[],collectionPresets=[],collections=[],artworkFields=[],onSource=()=>{},onEditSource=onSource,onRoute=()=>{},onRouteChange=()=>{},draftHistory=null,autoArrange=true,validateImport}={}) {
        const el = element;
        rule.circuit = upgrade(rule.circuit||legacy(rule)); const g=rule.circuit,initialFrame=autoArrange&&!g.panX&&!g.panY;
        g.sources = Object.assign(Object.create(null),g.sources||{});
        if(autoArrange&&allSources.length&&g.panX===0){g.panX=380;g.zoom=Math.min(g.zoom,.6);}
        const root=el('div');root.className='ar-circuit dialog paperList';host.append(root);
        const toolbar=el('div');toolbar.className='ar-circuit-tools';root.append(toolbar);
        const btn=(parent,text,fn)=>{const b=el('button',text);b.type='button';b.onclick=()=>{if(!disposed&&root.isConnected)edits.transaction(fn);};parent.append(b);return b;};
        const message=el('span');message.setAttribute('role','status');message.className='dq-sr-only';
        const viewport=el('div');viewport.className='ar-viewport';viewport.tabIndex=0;
        const stage=el('div');stage.className='ar-stage';viewport.append(stage);
        const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');svg.classList.add('ar-wires');stage.append(svg);
        const layout=el('div');layout.className='dq-canvas-layout';layout.append(viewport);root.append(layout);
        const library=blockLibrary(layout),palette=library.items;palette.classList.add('ar-palette');library.details.open=true;
        const showNotice=canvasNotice(root,viewport,message),messages=new MutationObserver(()=>showNotice(message.textContent));messages.observe(message,{childList:true});
        const notice=(text,block)=>{showNotice(text,block);messages.takeRecords();};
        const selection=el('select');selection.setAttribute('aria-label','Block to edit');toolbar.append(selection);
        let selected, linking, linkingField, states={}, disposed=false, libraryLink=null, wireDrag=null, wheelFrame=null, boxed=new Set();
        const paintSelection=()=>{for(const card of stage.querySelectorAll('[data-id]'))card.dataset.boxSelected=String(boxed.has(card.dataset.id));};
        const cards=()=>[...stage.querySelectorAll('.ar-block[data-id]')].map(card=>[card.dataset.id,card]);
        const selectMany=ids=>{boxed=ids;selected=null;selection.value='';for(const [,card]of cards())card.dataset.selected='false';paintSelection();message.textContent=ids.size===1?'1 block selected':ids.size?ids.size+' blocks selected':'';};
        boxSelection(viewport,cards,()=>boxed.size?boxed:new Set(selected?[selected]:[]),ids=>{selectMany(ids);wires();},()=>closeMenu());
        viewport.setAttribute('aria-label',filterMode ? 'Saved filter canvas' : 'Rule canvas');
        const fieldSelections=new Map();
        let previewEvidence={},previewMeta={};
        const fieldsFor=n=>[...new Set(g.nodes.flatMap(other=>['condition','artwork'].includes(other.kind)?other.inputs.flatMap((source,index)=>source===n.id?[fieldAt(other,index)]:[]):[]))].filter(Boolean);
        const outputFor=(n,field)=>n.kind==='metadata'?{default:fieldDefault(definition(field)),...(previewEvidence[field]||{state:'unavailable',value:null})}:n.kind==='value'?{state:'available',value:n.value,unit:n.valueUnit}:states[n.id]===undefined?{state:'unavailable',value:null}:{state:states[n.id]===null?'unavailable':'available',value:states[n.id]};
        const traceSignal = value => value === undefined ? 'idle' : value === null ? 'unavailable' : String(value);
        function paintStates() {
            const testing = Object.keys(states).length > 0;
            viewport.dataset.testing = String(testing);
            const nodes = new Map(g.nodes.map(node => [node.id, node]));
            for (const card of stage.querySelectorAll('.ar-block')) {
                const n = nodes.get(card.dataset.id);
                let signal = 'idle';
                if (testing && n?.kind === 'metadata') {
                    const fields = fieldsFor(n);
                    signal = fields.some(field => outputFor(n, field).state !== 'unavailable') ? 'available'
                        : fields.length ? 'unavailable' : 'idle';
                } else if (testing && n) {
                     const used = n.kind === 'value' && n.valueType !== 'boolean' && g.nodes.some(node => node.inputs.includes(n.id));
                    signal = used ? 'available' : traceSignal(states[n.id]);
                } else if (testing && card.dataset.source) signal = traceSignal(states['filter:' + card.dataset.source]);
                markSignal(card, signal);
            }
        }
        function inspectNode(n,block){if(!Object.keys(states).length&&n.kind!=='metadata'&&n.kind!=='condition')return;inspectSignal(root,nodeLabel(n),{previewOnly:true,evaluatedAt:previewMeta.evaluatedAt,item:previewMeta.title,default:n.kind==='condition'?fieldDefault(definition(n.condition.field)):undefined,inputs:n.inputs.map((source,index)=>{const from=g.nodes.find(n=>n.id===source),field=fieldAt(n,index);return {source:from?nodeLabel(from):'Missing input',field,value:from?outputFor(from,field):{state:'unavailable'}};}),comparison:n.condition,outputs:n.kind==='metadata'?Object.fromEntries([...new Set([...fieldsFor(n),fieldSelections.get(n.id)].filter(Boolean))].map(field=>[field,outputFor(n,field)])):outputFor(n)},null,block);}
        function inspectEdge(n,index){const from=g.nodes.find(node=>node.id===n.inputs[index]);if(!from)return;const field=fieldAt(n,index);inspectSignal(root,nodeLabel(from)+' → '+nodeLabel(n),{previewOnly:true,evaluatedAt:previewMeta.evaluatedAt,from:nodeLabel(from),to:nodeLabel(n),input:index+1,field,output:outputFor(from,field)},()=>{if(!disposed)edits.transaction(()=>{disconnect(n,index);save();render();});});}
        const edits=draftHistory||history(()=>JSON.stringify(historyGraph(g)),value=>{const restored=restoreGraphView(JSON.parse(value),g);Object.keys(g).forEach(key=>delete g[key]);Object.assign(g,restored);selected=null;linking=null;states={};sync();render();viewport.focus({preventScroll:true});});
        root.title='Undo: Ctrl/Cmd+Z · Redo: Ctrl/Cmd+Shift+Z or Ctrl+Y';
        function setRoute(id, attached) {
            if (disposed || !root.isConnected || !targets.some(target => target.id === id)) return;
            route.outputs = attached ? [...new Set([...route.outputs, id])] : route.outputs.filter(output => output !== id);
            onRouteChange();
            render();
            stage.querySelector(`[data-route-target="${CSS.escape(id)}"] button`)?.focus({ preventScroll: true });
        }
        const sync=()=>{rule.conditions=conditions(g);changed();edits.record();};
        const transform=()=>{
            viewport.scrollTop=viewport.scrollLeft=0;
            stage.style.transform=`translate(${g.panX}px,${g.panY}px) scale(${g.zoom})`;
            viewport.workflowView?.(g);
        };
        viewport.moveToWorkflow=({panX,panY,zoom})=>{
            Object.assign(g,{panX,panY,zoom});
            transform();
        };
        const save=()=>{
            for (const literal of g.nodes.filter(n => n.kind === 'value')) {
                const [first, ...rest] = valueTargets(literal).map(n => valueContract(n.condition));
                if (first && valueOutputFits(literal, first.type) && rest.every(c => c.type === first.type && c.unit === first.unit))
                    adaptValue(literal, first);
            }
            for(const n of g.nodes)if(n.kind==='condition'&&n.valueInput&&n.inputs.length>1){const index=n.inputs.length-1,literal=g.nodes.find(x=>x.id===n.inputs[index]);if(!literal)continue;const contract=valueContract(n.condition),valid=literal.kind==='value'?!['exists','not-exists'].includes(n.condition.operator)&&(!n.condition.referenceField||!!n.condition.conversion)&&literal.valueType===contract.type&&(literal.valueUnit||null)===contract.unit:compatible(n,index,literal);if(!valid){n.inputs[index]='';message.textContent='This input needs a separate compatible value block or comparison mode.';}}
            for(const card of stage.querySelectorAll('[data-id]')){const n=g.nodes.find(n=>n.id===card.dataset.id),summary=card.querySelector('.dq-block-summary');if(n&&summary)summary.textContent=describe(n);}states={};sync();
        };
        function bindField(n,index,field){const source=definition(field)?.source;if(!source)return false;let card=g.nodes.find(m=>m.kind==='metadata'&&m.source===source);if(!card){if(g.nodes.length>=128){message.textContent='Circuit limit: 128 blocks.';return false;}card={id:id(),kind:'metadata',source,expanded:false,x:n.x-320,y:n.y+index*180,inputs:[]};g.nodes.push(card);}n.inputs[index]=card.id;return true;}
        btn(toolbar,'−',()=>{g.zoom=Math.max(.25,g.zoom-.1);transform();sync();}).setAttribute('aria-label','Zoom out');
        btn(toolbar,'+',()=>{g.zoom=Math.min(2,g.zoom+.1);transform();sync();}).setAttribute('aria-label','Zoom in');
        function fitCanvas(){
            const blocks = [...stage.querySelectorAll('.ar-block')];
            fitBlocks(g, viewport, blocks.map(b => ({ x: parseFloat(b.style.left), y: parseFloat(b.style.top), block: b })),
                ({ block }) => ({ width: block.offsetWidth || 230, height: block.offsetHeight || 120 }));
            transform(); wires(); sync();
        }
        btn(toolbar,'Fit canvas',fitCanvas);
        function arrangeBlocks(){
            const cards = new Map([...stage.querySelectorAll('.ar-block[data-id]')].map(card => [card.dataset.id, card]));
            arrange(g.nodes, n => n.inputs, n => {
                const card = cards.get(n.id);
                return { width: card?.offsetWidth || 230, height: card?.offsetHeight || 180 };
            });
            save(); render(); fitCanvas();
        }
        btn(toolbar,'Arrange blocks',arrangeBlocks);
        const advanced = el('details'), advancedTools = el('div');
        advanced.className = 'dq-canvas-help-menu';
        advancedTools.className = 'dq-actions';
        advanced.append(el('summary','More tools'),advancedTools);
        toolbar.append(advanced);
        canvasHelp(toolbar);
        btn(advancedTools,'Reset view',()=>{g.zoom=1;g.panX=g.panY=0;transform();sync();});
        function removeBlock(n,group=false) {
            if(disposed)return;const ids=group&&boxed.size?boxed:new Set(n?[n.id]:[]);
            const removable=new Set(g.nodes.filter(x=>ids.has(x.id)&&!['start','delete'].includes(x.kind)).map(x=>x.id));
            if(!removable.size){notice('Select a logic, condition or metadata block to delete. The result block is required.',n?stage.querySelector('[data-id="'+CSS.escape(n.id)+'"]'):null);return;}
            edits.transaction(()=>{g.nodes=g.nodes.filter(x=>!removable.has(x.id));for(const other of g.nodes)other.inputs=other.inputs.map((x,index)=>{if(!removable.has(x))return x;if(other.kind==='artwork'&&index>0)other.artworkFields[index-1]=null;return '';});if(removable.has(linking)){linking=null;linkingField=null;}selected=null;boxed=new Set();save();render();});
            viewport.focus({preventScroll:true});message.textContent=removable.size===1?'Block deleted · Undo to restore':removable.size+' blocks deleted · Undo to restore';
        }
        const custom=[];
        const part = filterMode ? 'Saved filter and custom blocks' : 'Rule circuit and custom blocks';
        jsonExchange(root, {
            title: 'Import / export blocks', label: 'Circuit JSON', valid: () => !disposed,
            description: 'Export this matching circuit or load a reusable custom block into the palette.',
            guide: [part + ' guide', () => ruleGuide(part)],
            exports: [['Export circuit', 'removal-circuit.json', () => g]],
            imports: validateImport ? [['Import custom block', async (document, current) => {
                const circuit = await validateImport(document);
                if (!current()) return;
                check(circuit);
                if (circuit.nodes.some(isPresentation)) throw Error();
                const name = (await window.DeletionRequestsUI?.prompt('Custom block name', 'Custom circuit'))?.trim();
                if (!name || name.length > 100 || !current()) return 'Import cancelled.';
                custom.push({ name, circuit });
                paletteButton(name, 'custom', custom.at(-1));
                return 'Block added to the palette. Place and connect it on the draft canvas.';
            }]] : []
        });
        btn(advancedTools,'Save as custom block',async()=>{try{check(g);if(g.nodes.some(isPresentation))throw Error();const name=await window.DeletionRequestsUI?.prompt('Custom block name','Custom circuit');if(!name||name.length>100||disposed)return;const item={name,circuit:copy(g)};custom.push(item);paletteButton(name,'custom',item);downloadText('custom-circuit.json',JSON.stringify(g,null,2));}catch{message.textContent='Custom blocks need a complete circuit without presentation blocks.';}});
        toolbar.append(message);
        function add(kind,x=120,y=160,custom) {
            if(g.nodes.length>=128){message.textContent='Circuit limit: 128 blocks.';return;}
            if (kind === 'switch') { kind = 'value'; custom = { type: 'boolean', value: false }; }
            const n={id:id(),kind,x,y,inputs:fanIn(kind)?['','']:kind==='not'?['']:[]};
            if(kind==='condition'){n.condition={field:'added',operator:'older-days',value:30};n.inputs=[''];}
            if(kind==='metadata'){n.source=custom.source;n.expanded=false;}
            else if(kind==='value'){g.version=3;n.valueType=custom?.type||'number';n.valueUnit=custom?.unit||null;n.value=custom?.value??0;}
            else if(isPresentation(n)){g.version=3;n.inputs=[''];if(kind==='artwork'){n.artworkInputs=[];n.artworkFields=[];}}
            else if(custom){n.circuit=upgrade(copy(custom.circuit));n.name=custom.name;}
            g.nodes.push(n);selected=n.id;save();render();return n;
        }
        const placeBlock = blockPlacement(viewport, stage, () => g.zoom, notice);
        const more = el('details'), extraBlocks = el('div');
        more.className = 'dq-palette-more';
        more.append(el('summary', 'More blocks'), extraBlocks);
        function paletteButton(label,kind,item){
            const b=btn(['metadata', 'custom'].includes(kind) ? extraBlocks : palette,label,()=>select());
            const select = placeBlock(b, label, (x, y) => {
                if (disposed || !viewport.isConnected) return;
                edits.transaction(() => add(kind, Math.max(-10000, Math.min(10000, x)), Math.max(-10000, Math.min(10000, y)), item));
            });
            b.dataset.kind=kind;b.setAttribute('aria-label',label);
            if (gatePath(kind)) b.prepend(gateShape(kind));
            else {const icon=el('span',kind==='metadata'?'storage':kind==='condition'?'filter_alt':kind==='switch'?'toggle_on':'extension');icon.className='material-icons';icon.setAttribute('aria-hidden','true');b.prepend(icon);}
            if (kind === 'metadata') markProvider(b, item.source);
        }
        for(const [source, name] of Object.entries(providerNames)) paletteButton(name+' metadata','metadata',{source});
        for(const kind of ['condition','and','or','xor','not'])paletteButton(kind==='condition'?'Condition':gateLabel(kind),kind);
        paletteButton('Fixed switch','switch');
        paletteButton('Value','value');
        if (!filterMode) for (const [kind, label] of Object.entries(presentationNames)) paletteButton(label, kind);
        palette.append(more);
        const valueTargets=literal=>g.nodes.filter(n=>n.kind==='condition'&&n.valueInput&&n.inputs.at(-1)===literal.id);
        const signalBound = literal => g.nodes.some(n => n.kind !== 'condition' && n.kind !== 'artwork' && n.inputs.includes(literal.id) ||
            n.kind === 'artwork' && n.inputs[0] === literal.id);
        const valueOutputFits = (literal, type) => (!signalBound(literal) || type === 'boolean') &&
            g.nodes.filter(n => n.kind === 'artwork').every(n =>
                n.inputs.every((source, index) => source !== literal.id || typeOfInput(n, index) === type));
        function adaptValue(n,contract){if(n.valueType===contract.type&&(n.valueUnit||null)===contract.unit)return;n.valueType=contract.type;n.valueUnit=contract.unit;n.value=contract.type==='number'?0:contract.type==='boolean'?false:contract.type==='list'?[]:contract.type==='date'?new Date().toISOString():'';message.textContent='Value type/unit updated for its input. Review the reset value.';}
        function valueFits(n, from) {
            const contract = valueContract(n.condition);
            return valueOutputFits(from, contract.type) && valueTargets(from).filter(target => target.id !== n.id).every(target => {
                const other = valueContract(target.condition);
                return other.type === contract.type && other.unit === contract.unit;
            });
        }
        const typeOfInput = (n, index) => n.kind === 'artwork' && index > 0 ? n.artworkInputs?.[index - 1]?.type.toLowerCase() :
            n.kind === 'condition' ? n.valueInput && index === n.inputs.length - 1 ? valueContract(n.condition).type : definition(fieldAt(n,index))?.type || 'metadata' : 'boolean';
        const newArtworkInput = -1;
        function compatible(n,index,from,field=linkingField){
            if(!n||!from||n.id===from.id||from.kind==='delete'||isPresentation(from))return false;
            if (isPresentation(n)) {
                if (index === 0) return from.kind !== 'metadata' && typeOf(from) === 'boolean';
                if (n.kind !== 'artwork' || from.kind === 'metadata' && (!artworkFields.includes(field) || definition(field)?.source !== from.source)) return false;
                const type = typeOf(from, field);
                return index === newArtworkInput ? n.artworkInputs.length < 12 && Object.hasOwn(artworkTypes, type) : typeOfInput(n, index) === type;
            }
            if(n.kind!=='condition')return !['metadata','value'].includes(n.kind)&&from.kind!=='metadata'&&typeOf(from)==='boolean';if(from.kind==='value')return !n.condition.usersField&&n.valueInput&&index===n.inputs.length-1&&!noOperand(n.condition.operator)&&(!n.condition.referenceField||!!n.condition.conversion)&&valueFits(n,from);if(from.kind!=='metadata'||n.valueInput&&index===n.inputs.length-1)return false;const f=definition(field);if(!f||f.source!==from.source)return false;if(index===0)return true;if(n.condition.usersField)return index===1&&userField(f);return referenceFits(n.condition,definition(n.condition.field),f);
        }
        function connect(target,index,source){if(!source)return false;const n=g.nodes.find(n=>n.id===target),from=g.nodes.find(n=>n.id===source);if(!compatible(n,index,from)){message.textContent='Incompatible input type or unit. No connection was changed.';return false;}
            if(n.inputs[index]===source&&(from.kind!=='metadata'||linkingField===fieldAt(n,index))){clearLink();return true;}
            if(n.kind==='xor'&&n.inputs.includes(source)){message.textContent='Connect a different Boolean output to XOR.';return false;}
            const reaches=(at,seen=new Set())=>{if(at===target)return true;if(seen.has(at))return false;seen.add(at);return (g.nodes.find(n=>n.id===at)?.inputs||[]).some(x=>reaches(x,seen));};
            if(reaches(source)){message.textContent='This connection would create a loop.';return false;}
            if(n.kind==='artwork'&&index>0)n.artworkFields[index-1]=from.kind==='metadata'?linkingField:null;
            else if(from.kind==='metadata'){const f=definition(linkingField);if(!f||f.source!==from.source)return;
                if(index===1){if(n.condition.usersField)n.condition.usersField=f.id;else n.condition.referenceField=f.id;}
                else{n.condition={field:f.id,operator:ops(f.id)[0],value:defaultValue(f.id,ops(f.id)[0])};n.valueInput=false;n.inputs=n.inputs.slice(0,1);}
            }
            if(from.kind==='value'&&n.kind==='condition')adaptValue(from,valueContract(n.condition));n.inputs[index]=source;clearLink();save();render();return true;
        }
        function connectArtwork(n, source, field, origin, original = null) {
            const from = g.nodes.find(node => node.id === source);
            if (!compatible(n, newArtworkInput, from, field)) {
                message.textContent = 'Choose a compatible artwork output.';
                return;
            }
            artworkInputName(root, origin, n.artworkInputs, artworkTypes[typeOf(from, field)], input => {
                if (disposed || !origin?.isConnected) return;
                edits.transaction(() => {
                    n.artworkInputs.push(input);
                    n.artworkFields.push(null);
                    linkingField = field;
                    const index = n.artworkInputs.length;
                    if (!connect(n.id, index, source)) {
                        n.artworkInputs.pop();
                        n.artworkFields.pop();
                        clearLink();
                        return;
                    }
                    if (original) {
                        const previous = g.nodes.find(node => node.id === original.target);
                        disconnect(previous, original.index);
                        save();
                        render();
                    }
                    stage.querySelector(`[data-owner="${CSS.escape(n.id)}"][data-port="${index}"]`)?.focus({ preventScroll: true });
                });
            });
        }
        const inputLabel = (n, index) => isPresentation(n) ? index === 0 ? 'When true' : index === newArtworkInput ? 'Add artwork input' : `{${n.artworkInputs[index - 1].name}}` :
            n.kind === 'condition' ? index === 0 ? 'Metadata' : n.valueInput && index === n.inputs.length - 1 ? 'Comparison value' : 'Compare with' :
                fanIn(n.kind) ? 'Input ' + (index + 1) : n.kind === 'not' ? 'Input' : 'When true';
        function paintLink() {
            const source = g.nodes.find(n => n.id === linking);
            for (const port of stage.querySelectorAll('[data-owner][data-port]')) {
                if (port.dataset.port === 'out') {
                    port.setAttribute('aria-pressed', String(port.dataset.owner === linking && (port.dataset.field || null) === linkingField));
                } else {
                    const target = g.nodes.find(n => n.id === port.dataset.owner);
                    port.dataset.compatible = String(!!source && compatible(target, Number(port.dataset.port), source, linkingField));
                }
            }
        }
        function selectOutput(n, field = null) {
            linking = n.id; linkingField = field; paintLink();
            message.textContent = 'Choose an input for ' + (definition(field)?.label || nodeLabel(n)) + '.';
        }
        function clearLink() { linking = linkingField = null; paintLink(); }
        function activateInput(n, index, origin) {
            const apply = (source, field) => {
                if (index === newArtworkInput) { connectArtwork(n, source, field, origin); return; }
                linkingField = field;
                if (!connect(n.id, index, source)) clearLink();
                stage.querySelector(`[data-owner="${CSS.escape(n.id)}"][data-port="${index}"]`)?.focus({ preventScroll: true });
            };
            if (linking) { apply(linking, linkingField); return; }
            const choices = g.nodes.flatMap(from => from.kind === 'metadata'
                ? catalog().filter(f => f.source === from.source && compatible(n, index, from, f.id))
                    .map(f => ({ label: nodeLabel(from) + ' · ' + f.label, source: from.id, field: f.id }))
                : compatible(n, index, from, null) ? [{ label: nodeLabel(from), source: from.id, field: null }] : []);
            wirePicker(root, origin, nodeLabel(n) + ' · ' + inputLabel(n, index), choices, choice => {
                if (disposed) return;
                edits.transaction(() => apply(choice.source, choice.field));
            });
        }
        function socket(n,index,out=false,extra=false){const b=el('button','●');b.type='button';b.className='ar-socket '+(out?'ar-output':'ar-input');b.dataset.port=out?'out':index;b.dataset.owner=n.id;b.title=out?'Output · '+(n.kind==='value'?n.valueType:'Boolean'):extra?'Connect another input':'Input '+(index+1);b.setAttribute('aria-label',n.kind+' '+b.title);b.style.setProperty('--ar-socket',colors[n.kind==='value'?n.valueType:n.kind==='metadata'?'metadata':'boolean']);
            const dataType=out?typeOf(n):typeOfInput(n,index);b.style.setProperty('--ar-socket',colors[dataType]||colors.metadata);b.title+=' · '+dataType;
            if(!out)b.setAttribute('aria-label',`${n.inputs[index] ? 'Change' : 'Connect'} ${nodeLabel(n)} · ${inputLabel(n,index)} · ${dataType}`);
            const source=out?n.id:n.inputs[index];if(states[source]!==undefined)b.dataset.signal=String(states[source]);
            b.onclick=e=>{e.stopPropagation();if(out)selectOutput(n);else activateInput(n,index,b);};
            b.onpointerdown=e=>{e.stopPropagation();if(out)startWire(e,n,null);else startInput(e,n,index);};
            return b;
        }
        function control(parent,value,values,change,label=values?'Condition comparison':'Condition value'){const input=el(values?'select':'input');if(values)for(const v of values){const o=el('option',Array.isArray(v)?v[1]:label==='Condition comparison'?operatorLabel(v):v);o.value=Array.isArray(v)?v[0]:v;input.append(o);}else input.type='text';input.value=value;input.setAttribute('aria-label',label);input.onchange=()=>change(input.value);parent.append(input);return input;}
        function startWire(event,node,field,original=null){if(event.button!==0||!node)return;event.preventDefault();linking=node.id;linkingField=field;const card=stage.querySelector('[data-id="'+CSS.escape(node.id)+'"]'),port=field?card?.querySelector('[data-field="'+CSS.escape(field)+'"]')||card?.querySelector('.ar-metadata-summary .ar-output'):card?.querySelector('.ar-output'),rect=(port||card)?.getBoundingClientRect();wireDrag={source:node.id,field,original,x:event.clientX,y:event.clientY,sx:rect?rect.x+rect.width/2:event.clientX,sy:rect?rect.y+rect.height/2:event.clientY,moved:false};root.setPointerCapture?.(event.pointerId);root.dataset.linking='true';}
        function startInput(event,n,index){if(event.button!==0)return;event.preventDefault();wireDrag={target:n.id,index,origin:event.currentTarget,x:event.clientX,y:event.clientY,moved:false};root.setPointerCapture?.(event.pointerId);root.dataset.linking='true';}
        function outputHit(event,pending){const n=g.nodes.find(n=>n.id===pending.target),hits=[];for(const port of stage.querySelectorAll('.ar-output[data-owner]')){const from=g.nodes.find(n=>n.id===port.dataset.owner),field=port.dataset.field||null;if(!compatible(n,pending.index,from,field))continue;const r=port.getBoundingClientRect(),distance=Math.hypot(event.clientX-r.x-r.width/2,event.clientY-r.y-r.height/2);if(distance<28)hits.push({from,field,distance});}return hits.sort((a,b)=>a.distance-b.distance)[0];}
        function snap(event) {
            if (!wireDrag) return null;
            const source = g.nodes.find(n => n.id === wireDrag.source), hits = [];
            const accepts = (n, index) => compatible(n, index, source, wireDrag.field);
            for (const socket of stage.querySelectorAll('.ar-input')) {
                const n = g.nodes.find(n => n.id === socket.dataset.owner), index = Number(socket.dataset.port);
                if (!accepts(n, index)) continue;
                const r = socket.getBoundingClientRect(), distance = Math.hypot(event.clientX - r.x - r.width / 2, event.clientY - r.y - r.height / 2);
                if (distance < 28) hits.push({ n, index, distance });
            }
            const hovered = document.elementFromPoint?.(event.clientX, event.clientY)?.closest('.ar-block[data-id]');
            const n = g.nodes.find(node => node.id === hovered?.dataset.id);
            if (n) {
                let index = fanIn(n.kind) ? n.inputs.indexOf('') : 0;
                if (index < 0) index = n.inputs.length;
                if (n.kind === 'condition' && source?.kind === 'value') index = n.inputs.length - 1;
                if (n.kind === 'artwork' && !accepts(n, index)) index = newArtworkInput;
                if (index < 128 && accepts(n, index)) hits.push({ n, index, distance: 28 });
            }
            return hits.sort((a, b) => a.distance - b.distance)[0] || null;
        }
        function disconnect(target,index){if(fanIn(target.kind))target.inputs.splice(index,1);else target.inputs[index]='';if(target.kind==='artwork'&&index>0)target.artworkFields[index-1]=null;}
        function typeOf(n,field){return n?.kind==='metadata'?definition(field)?.type||'metadata':n?.kind==='value'?n.valueType:'boolean';}
        function editPreset(block, n) {
            if (n.kind !== 'artwork') {
                const legacy = collectionPresets.find(preset => preset.id === n.presetId);
                const current = n.collectionId || legacy?.collectionId || n.presetId || '';
                const choices = [['', 'Choose a collection'], ...collections.map(item => [item.id, item.name])];
                if (current && !choices.some(([id]) => id === current)) choices.push([current, legacy?.name || 'Saved collection unavailable']);
                const choose = id => { n.collectionId = id || null; n.presetId = null; save(); };
                const picker = control(block, current, choices, choose, 'Collection');
                const selectCollection = item => {
                    if (!picker.isConnected) return;
                    if (!collections.some(collection => collection.id === item.id)) collections.push(item);
                    if (![...picker.options].some(option => option.value === item.id)) picker.append(new Option(item.name, item.id));
                    picker.value = item.id; choose(item.id);
                };
                window.RemovalCanvas.collectionFinder(block, selectCollection);
                window.RemovalCanvas.collectionCreator(block, selectCollection);
                return;
            }
            const presets = artworkPresets;
            const current = presets.find(preset => preset.id === n.presetId);
            const choices = [['', 'Choose an artwork preset'], ...presets.map(preset => [preset.id, preset.name])];
            if (!current && n.presetId) choices.push([n.presetId, 'Preset unavailable']);
            function choose(id) {
                const previous = n.artworkInputs || [], inputs = n.inputs, fields = n.artworkFields || [];
                const merged = mergeArtworkInputs(presets.find(preset => preset.id === id)?.inputs || [], previous);
                if (merged.length > 12) {
                    message.textContent = 'Remove unused artwork inputs before choosing this preset.';
                    render();
                    return;
                }
                n.presetId = id || null;
                n.artworkInputs = merged;
                const positions = merged.map(input => previous.findIndex(prior => prior.name === input.name && prior.type === input.type));
                n.inputs = [inputs[0], ...positions.map(index => index < 0 ? '' : inputs[index + 1])];
                n.artworkFields = positions.map(index => index < 0 ? null : fields[index] ?? null);
                save(); render();
            }
            control(block, n.presetId || '', choices, choose, 'Artwork preset');
            if (current?.inputs.some(input => !n.artworkInputs.some(port => port.name === input.name && port.type === input.type)))
                btn(block, 'Refresh preset inputs', () => choose(current.id));
        }
        function describe(n){return (n.kind==='condition'?(definition(n.condition.field)?.label||n.condition.field)+' '+operatorLabel(n.condition.operator)+' '+(n.valueInput?'wired value':n.condition.referenceField?'metadata':n.condition.value??''):n.kind==='value'?String(Array.isArray(n.value)?n.value.join(', '):n.value)+(n.valueUnit?' '+n.valueUnit:''):n.kind==='metadata'?g.nodes.filter(other=>other.inputs.includes(n.id)).length+' connected comparisons':n.kind==='delete'?'Removal proposal · not execution':n.kind.toUpperCase()).slice(0,180);}
        function render(){if(!Object.keys(states).length)root.querySelector('.dq-signal-inspector')?.remove();stage.querySelectorAll('.ar-block').forEach(e=>e.remove());selection.replaceChildren();const placeholder=el('option','Jump to block');placeholder.value='';selection.append(placeholder);
            for(const n of g.nodes){const option=el('option',nodeLabel(n));option.value=n.id;selection.append(option);const block=el('section');block.className='ar-block paperList';block.dataset.id=n.id;block.dataset.kind=n.kind;block.style.left=n.x+'px';block.style.top=n.y+'px';
                if(fanIn(n.kind)){n.inputs=n.inputs.filter(Boolean);while(n.inputs.length<2)n.inputs.push('');block.style.minHeight=(48+n.inputs.length*32)+'px';}
                block.tabIndex=0;block.style.setProperty('--ar-data-color',colors[typeOf(n,fieldSelections.get(n.id))]||colors.metadata);
                block.addEventListener('keydown',event=>{if(event.target===block&&event.key==='Enter'){event.preventDefault();event.stopPropagation();inspectNode(n,block);root.querySelector('.dq-signal-inspector pre')?.focus();}});
                block.addEventListener('focusin',event=>{if(event.target.closest('.ar-socket,.dq-eject'))return;selected=n.id;selection.value=n.id;for(const card of stage.querySelectorAll('.ar-block[data-id]'))card.dataset.selected=String(card===block);wires();});
                block.dataset.selected=String(selected===n.id);
                const title=el('header',nodeLabel(n));block.append(title);
                blockDrag(block,{select(){if(!boxed.has(n.id)){boxed.clear();paintSelection();}block.focus({preventScroll:true});selected=n.id;selection.value=n.id;for(const [,card]of cards())card.dataset.selected=String(card===block);},
                    toggle(){selectMany(toggleId(boxed,selected,n.id));viewport.focus({preventScroll:true});},
                    items:()=>boxed.has(n.id)?g.nodes.filter(node=>boxed.has(node.id)):[n],zoom:()=>g.zoom,
                    position(node,x,y){const card=stage.querySelector('[data-id="'+CSS.escape(node.id)+'"]');if(card){card.style.left=x+'px';card.style.top=y+'px';}
                        if(filterMode&&node.kind==='delete')for(const [i,target]of [...stage.querySelectorAll('.ar-route-target')].entries()){target.style.left=(x+330)+'px';target.style.top=(y+i*130)+'px';}},
                    redraw:()=>wires(),canCommit:()=>!disposed&&block.isConnected,commit(positions){for(const {node,x,y} of positions)Object.assign(node,{x,y});sync();},minimum:-10000});
                if(logicName(n)) {
                    block.classList.add('ar-logic-gate');
                    block.setAttribute('aria-label', gateLabel(n.kind));
                    block.prepend(gateShape(n.kind, true));
                }
                if(n.kind==='metadata'){
                    title.textContent=n.source[0].toUpperCase()+n.source.slice(1)+' metadata';
                    const expand=btn(block,n.expanded?'Collapse':'Show outputs',()=>{n.expanded=!n.expanded;render();sync();});expand.setAttribute('aria-expanded',String(!!n.expanded));
                    block.dataset.sourceType=n.source;
                    markProvider(block, n.source);
                    const outputs=el('div');outputs.className='ar-metadata-outputs';
                    if(n.expanded){const search=el('input');search.type='search';search.placeholder='Find metadata…';search.setAttribute('aria-label','Search '+n.source+' metadata');block.append(search,outputs);search.oninput=()=>{for(const row of outputs.children)row.hidden=!row.textContent.toLowerCase().includes(search.value.toLowerCase());wires();};outputs.onscroll=()=>wires();}
                    if(!n.expanded){const fields=catalog().filter(f=>f.source===n.source),chosen=fieldSelections.get(n.id)||fields[0]?.id;fieldSelections.set(n.id,chosen);const row=el('div');row.className='ar-metadata-summary';control(row,chosen,fields.map(f=>[f.id,f.label+' · '+f.type]),v=>{fieldSelections.set(n.id,v);render();},'Metadata output');const port=socket(n,0,true);port.dataset.field=chosen||'';port.style.setProperty('--ar-socket',colors[definition(chosen)?.type]||colors.metadata);port.onclick=e=>{e.stopPropagation();selectOutput(n,chosen);};port.onpointerdown=e=>{e.stopPropagation();startWire(e,n,chosen);};row.append(port);block.append(row);}
                    if(n.expanded)for(const f of catalog().filter(f=>f.source===n.source&&!fieldsFor(n).includes(f.id))){
                        const row=el('div');row.className='ar-metadata-row';row.append(el('span',f.label+' · '+f.type+(f.unit?' ('+f.unit+')':'')));
                        const port=el('button','●');port.type='button';port.className='ar-socket ar-output';port.dataset.field=f.id;port.dataset.owner=n.id;row.title=port.title=f.label+' · '+defaultHelp(f.type,f.unit);port.setAttribute('aria-label',n.source+' '+f.label+' output · '+defaultHelp(f.type,f.unit));
                        port.style.setProperty('--ar-socket',colors[f.type]||colors.metadata);port.onclick=e=>{e.stopPropagation();selectOutput(n,f.id);};port.onpointerdown=e=>{e.stopPropagation();startWire(e,n,f.id);};row.append(port);outputs.append(row);
                    }
                }
                if(n.kind==='value'){
                    const targets=valueTargets(n),bound=targets.length?valueContract(targets[0].condition):null;
                    const compact = n.valueType === 'boolean';
                    if (compact) {
                        block.classList.add('dq-switch-node');
                        block.append(fixedSwitch(n.name || 'Fixed switch', n.value, value => {
                            if (disposed || !block.isConnected) return false;
                            edits.transaction(() => { n.value = value; save(); });
                        }));
                    }
                    const artworkBound = g.nodes.some(node => node.kind === 'artwork' && node.inputs.includes(n.id));
                    if (!bound && !artworkBound && !signalBound(n))
                        control(block,n.valueType,['number','text','boolean','date','user','list'],v=>{adaptValue(n,{type:v,unit:null});save();render();},'Value type');
                    if (!compact || n.valueUnit) {
                        const units=bound?[bound.unit||'']:[...new Set(['',...catalog().map(f=>f.unit||''),'items','days','hours','seconds'])],unit=control(block,n.valueUnit||'',units.map(v=>[v,v||'No unit']),v=>{if(valueTargets(n).length)return;adaptValue(n,{type:n.valueType,unit:v||null});save();render();},'Value unit');unit.disabled=!!bound;
                    }
                    if(bound)block.append(el('p','Type and unit follow connected inputs. Eject to choose freely.'));
                    if (!compact) {
                        const input=control(block,n.valueType==='list'?JSON.stringify(n.value):String(n.value),null,v=>{try{const next=n.valueType==='number'?v.trim()===''?NaN:Number(v):n.valueType==='list'?JSON.parse(v):v;if(n.valueType==='number'&&!Number.isFinite(next)||n.valueType==='list'&&(!Array.isArray(next)||next.some(x=>typeof x!=='string'))||n.valueType==='date'&&!Number.isFinite(Date.parse(next))||n.valueType==='user'&&!/^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(next))throw Error();n.value=next;input.setCustomValidity('');save();}catch{input.setCustomValidity('Enter a usable '+n.valueType+' value.');input.reportValidity();}},'Value');if(n.valueType==='number')input.type='number';
                    }
                }
                if(n.kind==='condition'){
                    const c=n.condition,raw=definition(c.field),f=c.conversion?{...raw,type:'number',unit:c.conversion==='count'?'items':c.conversion.endsWith('hours')?'hours':c.conversion.endsWith('days')?'days':c.conversion==='unix-seconds'?'seconds':'number'}:raw,connected=g.nodes.some(m=>m.id===n.inputs[0]&&m.kind==='metadata'&&m.source===f?.source);
                    block.title=fieldDefault(raw);block.setAttribute('aria-description',block.title);
                    block.append(el('p',connected?f.label:'Connect a metadata output'));
                    control(block,c.field,catalog().map(field=>[field.id,field.source+' · '+field.label]),field=>{if(!bindField(n,0,field))return;n.condition={field,operator:ops(field)[0],value:defaultValue(field,ops(field)[0])};n.valueInput=false;n.inputs=n.inputs.slice(0,1);save();render();},'Metadata field');
                    if(connected){
                        const provider=raw.source==='radarr'?'sonarr':raw.source==='sonarr'?'radarr':null;
                        const equivalent=provider && definition(provider+'.'+c.field.split('.')[1]);
                        if(equivalent && equivalent.source===provider && equivalent.type===raw.type && equivalent.unit===raw.unit &&
                            !c.referenceField && !c.usersField && !n.valueInput && !['id','qualityProfileId'].includes(c.field.split('.')[1])){
                            btn(block,'Copy for '+(provider==='radarr'?'movies':'series'),()=>{
                                const needsSource=!g.nodes.some(m=>m.kind==='metadata'&&m.source===provider);
                                if(g.nodes.length+(needsSource?2:1)>128){notice('Circuit limit: 128 blocks.');return;}
                                const clone={id:id(),kind:'condition',condition:{...copy(c),field:equivalent.id},inputs:[''],
                                    x:n.x,y:n.y+block.offsetHeight+48};
                                if(!bindField(clone,0,equivalent.id))return;
                                g.nodes.push(clone);selected=clone.id;save();render();
                                notice('Comparison copied. Connect its output to use it.');
                            });
                        }
                        const conversions=raw.conversions||(raw.type==='date'?['age-days','age-hours','difference-days','difference-hours']:raw.type==='list'?['count']:[]);
                         if(c.field==='jellyfin.lastPlayedAt')control(block,c.usersField||'',[['','All media activity'],...catalog().filter(userField).map(f=>[f.id,f.label])],v=>{if(v&&!bindField(n,1,v))return;delete c.referenceField;delete c.conversion;n.valueInput=false;if(v)c.usersField=v;else delete c.usersField;n.inputs=n.inputs.slice(0,v?2:1);c.operator='older-days';c.value=30;save();render();},'Last played user source');
                         if(!c.usersField&&conversions.length)control(block,c.conversion||'none',[['none','Use original value'],...conversions.map(v=>[v,({'age-days':'Age → days (now − date)','age-hours':'Age → hours (now − date)','difference-days':'Subtract another date → days','difference-hours':'Subtract another date → hours',count:'List → item count','text-number':'Text → number (strict)','boolean-number':'Boolean → number (true = 1)','unix-seconds':'Date → Unix seconds'})[v]||v])],v=>{delete c.referenceField;n.valueInput=false;n.inputs=n.inputs.slice(0,1);if(v==='none'){delete c.conversion;c.operator=ops(c.field)[0];c.value=defaultValue(c.field,c.operator);}else{c.conversion=v;c.operator='greater';c.value=30;if(v.startsWith('difference-')){c.referenceField=c.field;n.inputs.push('');}}save();render();},'Metadata conversion');
                          const comparable=['equals','not-equals','greater','less','before','after',...(raw.type==='list'?['contains','not-contains','contains-all']:[])];control(block,c.operator,c.conversion?comparable.slice(0,4):c.referenceField?ops(c.field).filter(op=>comparable.includes(op)):ops(c.field),v=>{c.operator=v;c.value=c.conversion?30:defaultValue(c.field,v);if(c.referenceField&&!referenceFits(c,raw,definition(c.referenceField))){c.referenceField=c.field;n.inputs[1]='';}if(noOperand(v)){n.valueInput=false;n.inputs=n.inputs.slice(0,c.usersField?2:1);}save();render();});
                         if(!c.usersField&&!c.conversion&&comparable.includes(c.operator))control(block,n.valueInput?'node':c.referenceField?'metadata':'value',[['value','Compare with a value'],['node','Compare with a value node'],['metadata','Compare with metadata']],v=>{n.valueInput=v==='node';if(v==='metadata'){c.referenceField=c.field;n.inputs=[n.inputs[0],''];}else{delete c.referenceField;n.inputs=n.inputs.slice(0,1);if(n.valueInput){g.version=3;n.inputs.push('');}}save();render();},'Comparison operand');
                          if(!c.usersField&&!n.valueInput&&!noOperand(c.operator))btn(block,'Use value node',()=>{if(g.nodes.length>=128||c.referenceField&&!c.conversion)return;const contract=valueContract(c),position=nearInput(g.nodes,n,node=>{const card=stage.querySelector('[data-id="'+CSS.escape(node.id)+'"]');return {width:card?.offsetWidth||230,height:card?.offsetHeight||180};}),valueNode={id:id(),kind:'value',...position,inputs:[],valueType:contract.type,valueUnit:contract.unit,value:copy(c.value)};g.version=3;g.nodes.push(valueNode);n.valueInput=true;n.inputs.push(valueNode.id);save();render();});
                         if(n.valueInput){control(block,n.inputs.at(-1),[['','Choose compatible value'],...g.nodes.filter(source=>source.kind==='value'&&valueFits(n,source)).map(source=>[source.id,source.name||'Value · '+source.valueType])],source=>{if(source)connect(n.id,n.inputs.length-1,source);else{n.inputs[n.inputs.length-1]='';save();render();}},'Value node');}
                        if(c.referenceField)block.append(el('p','Connect operand 2: '+(definition(c.referenceField)?.label||c.referenceField)));
                         if(c.referenceField){const eligible=catalog().filter(field=>referenceFits(c,raw,field));control(block,n.inputs[1]?c.referenceField:'',[['','Choose second metadata field'],...eligible.map(field=>[field.id,field.source+' · '+field.label])],field=>{if(!field||!bindField(n,1,field))return;c.referenceField=field;save();render();},'Second metadata field');}
                         if(!n.valueInput&&(!c.referenceField||c.conversion)&&!noOperand(c.operator)){
                        const list=f.type==='list'&&!c.operator.startsWith('count-')&&!singleList(c.operator);
                        let values=!c.conversion&&booleanField(c.field)?['true','false']:null;
                        if(f.type==='user'&&window.RemovalMetadataUsers){values=[['','Choose a user'],...window.RemovalMetadataUsers.map(u=>[u.id,u.name])];if(c.value&&!values.some(v=>v[0]===c.value))values.push([c.value,'Saved user (unavailable)']);}
                        const input=control(block,list?JSON.stringify(c.value):c.value,values,v=>{try{c.value=c.conversion?Number(v):booleanField(c.field)?v==='true':list?JSON.parse(v):textField(c.field)||absoluteDate(c.field,c.operator)||f.type==='list'&&!c.operator.startsWith('count-')?v:Number(v);save();}catch{message.textContent='Enter a JSON list of text values.';}},'Condition value');
                        if(c.conversion||!booleanField(c.field)&&!textField(c.field)&&!list&&!(f.type==='list'&&!c.operator.startsWith('count-'))&&!absoluteDate(c.field,c.operator)){input.type='number';input.step=f.type==='date'||c.operator.startsWith('count-')?'1':'any';if(f.type==='date'||c.operator.startsWith('count-'))input.min='0';}
                        if(!c.conversion&&absoluteDate(c.field,c.operator)){
                            input.type='datetime-local';const value=new Date(c.value);if(!Number.isNaN(value.valueOf()))input.value=new Date(value.getTime()-value.getTimezoneOffset()*60000).toISOString().slice(0,16);
                            input.onchange=()=>{const date=new Date(input.value);if(!Number.isNaN(date.valueOf())){c.value=date.toISOString();save();}};
                        }
                        input.placeholder=f.type==='user'?'Jellyfin user ID':list?'["value"]':f.unit||'';
                        if(f.unit)block.append(el('p',f.unit));
                        if(c.conversion)block.append(el('p',c.conversion.startsWith('difference-')?'First date − second date. Signed, fractional '+f.unit+'.':c.conversion==='count'?'Number of items in the list.':c.conversion==='text-number'?'Only finite, unambiguous numeric text is accepted.':c.conversion==='boolean-number'?'True becomes 1; false becomes 0.':c.conversion==='unix-seconds'?'Seconds since 1970-01-01 UTC.':'Now − date. Future dates produce negative '+f.unit+'.'));
                        }
                    }
                }
                if(n.kind==='delete'){title.textContent=filterMode?'Library match':'Request removal';block.style.setProperty('--ar-data-color',colors[filterMode?'boolean':'request']);block.title=filterMode?'Matching items go to connected rules.':'Creates a removal request. Consent and approval still apply.';}
                if(n.kind==='custom')block.title='Reusable circuit · '+conditions(n.circuit).length+' conditions';
                if (isPresentation(n)) editPreset(block, n);
                for(let i=0;i<n.inputs.length;i++){
                    const row=el('div'), port=socket(n,i), from=g.nodes.find(other=>other.id===n.inputs[i]);
                    row.className='ar-port-row';row.append(port,el('span',inputLabel(n,i)));
                    row.onclick = event => { if (!event.target.closest('button')) { event.stopPropagation(); port.click(); } };
                    if(from){
                        const source = definition(fieldAt(n,i))?.label || nodeLabel(from);
                        port.setAttribute('aria-description','Connected to '+source);
                        const eject=btn(row,'×',()=>{disconnect(n,i);save();render();});
                        eject.className='dq-eject';eject.title='Disconnect';eject.setAttribute('aria-label','Disconnect '+source+' from '+nodeLabel(n));
                    } else if (n.kind === 'artwork' && i > 0 && !artworkPresets.find(preset => preset.id === n.presetId)?.inputs.some(input => input.name === n.artworkInputs[i - 1].name)) {
                        const remove = btn(row, '×', () => {
                            n.inputs.splice(i, 1);
                            n.artworkInputs.splice(i - 1, 1);
                            n.artworkFields.splice(i - 1, 1);
                            save();
                            render();
                        });
                        remove.className = 'dq-eject';
                        remove.setAttribute('aria-label', 'Remove artwork input ' + inputLabel(n, i));
                    }
                    block.append(row);
                }
                if (n.kind === 'artwork' && n.artworkInputs.length < 12) {
                    const add = el('button', '+ Artwork input');
                    add.type = 'button';
                    add.className = 'dq-add-art-input ar-input';
                    add.dataset.port = newArtworkInput;
                    add.dataset.owner = n.id;
                    add.onclick = event => { event.stopPropagation(); activateInput(n, newArtworkInput, add); };
                    add.onpointerdown = event => { event.stopPropagation(); startInput(event, n, newArtworkInput); };
                    block.append(add);
                }
                if(fanIn(n.kind)&&n.inputs.length<128&&n.inputs.every(Boolean)){const row=el('div');row.className='ar-port-row ar-extra-input';row.append(socket(n,n.inputs.length,false,true),el('span','Add input'));block.append(row);}
                if(!['delete','metadata'].includes(n.kind)&&!isPresentation(n))block.append(socket(n,0,true));
                else if(n.kind==='delete'&&filterMode&&route){
                    const port=btn(block,'●',()=>{message.textContent='Use Connect on a rule input, or drag this output onto the rule.';});
                    port.className='ar-socket ar-output';port.setAttribute('aria-label','Library filter output');
                    port.onpointerdown=event=>{if(event.button!==0)return;event.stopPropagation();port.setPointerCapture?.(event.pointerId);};
                    port.onpointerup=event=>{
                        const target=document.elementFromPoint(event.clientX,event.clientY)?.closest('[data-route-target]');
                        if(target && stage.contains(target)) edits.transaction(()=>setRoute(target.dataset.routeTarget,true));
                    };
                }
                const summary=el('p',describe(n));summary.className='dq-block-summary';
                if (!logicName(n) && !block.classList.contains('dq-switch-node')) block.append(summary);
                for(const child of block.children)if(child!==title&&child!==summary&&!child.matches('.ar-port-row,.ar-output,.ar-gate-shape,.dq-add-art-input,.dq-fixed-switch'))child.classList.add('ar-block-detail');
                if(n.kind==='metadata')for(const field of fieldsFor(n)){const f=definition(field),row=el('div');row.className='ar-connected-output ar-port-row';row.title=fieldDefault(f);row.append(el('span',f?.label||field));const port=socket(n,0,true);port.dataset.field=field;port.setAttribute('aria-label',(f?.label||field)+' connected output');port.style.setProperty('--ar-socket',colors[f?.type]||colors.metadata);port.onclick=e=>{e.stopPropagation();selectOutput(n,field);};port.onpointerdown=e=>{e.stopPropagation();startWire(e,n,field);};row.append(port);block.append(row);}
                const titleLabel=n.name||(n.kind==='value'&&n.valueType==='boolean'?'Fixed switch':title.textContent||n.kind.toUpperCase());title.replaceChildren();if(logicName(n))title.textContent=gateLabel(n.kind);else editableTitle(title,titleLabel,value=>{n.name=value;save();},()=>!disposed&&root.isConnected);
                block.addEventListener('click',event=>{if(event.target.closest('input,select,textarea,button,a'))return;block.focus({preventScroll:true});inspectNode(n,block);});
                stage.append(block);
            }
            if(!filterMode&&allSources.length){
                const scope=el('section');scope.className='ar-block ar-scope-anchor paperList';scope.style.left='-260px';scope.style.top='40px';scope.append(el('header','Library filters'));
                const port=btn(scope,'●',()=>{if(libraryLink){const source=libraryLink;libraryLink=null;onRoute(source,true);}});port.className='ar-socket ar-input';port.setAttribute('aria-label','Connect library filter');
                scope.onclick = event => { if (libraryLink && !event.target.closest('button')) port.click(); };
                stage.append(scope);
            }
            if(!filterMode)for(const [i,source]of allSources.entries()){
                const card=el('section');card.className='ar-block ar-source';const position=g.sources[source.id]||{x:-600,y:i*170};card.style.left=position.x+'px';card.style.top=position.y+'px';card.dataset.source=source.id;
                const attached=source.outputs?.includes(rule.id)??sources.some(s=>s.id===source.id);card.dataset.attached=String(attached);
                const title=el('header','LIBRARY FILTER · '+source.name);card.append(title);let moving,moved=false;
                title.onpointerdown=e=>{moved=false;moving={x:e.clientX,y:e.clientY,ox:position.x,oy:position.y};title.setPointerCapture?.(e.pointerId);};title.onpointermove=e=>{if(!moving)return;const dx=(e.clientX-moving.x)/g.zoom,dy=(e.clientY-moving.y)/g.zoom;moved ||= Math.abs(dx)+Math.abs(dy)>4;position.x=Math.max(-10000,Math.min(10000,moving.ox+dx));position.y=Math.max(-10000,Math.min(10000,moving.oy+dy));card.style.left=position.x+'px';card.style.top=position.y+'px';wires();};title.onpointerup=title.onpointercancel=()=>{moving=null;g.sources[source.id]=position;sync();};
                card.onclick=e=>{if(!moved&&!e.target.closest('button'))onEditSource(source);};card.tabIndex=0;card.setAttribute('role','group');card.setAttribute('aria-label','Library filter '+source.name);card.onkeydown=e=>{if(e.target===card&&(e.key==='Enter'||e.key===' ')){e.preventDefault();onEditSource(source);}};
                const port=btn(card,'●',()=>{libraryLink=source;message.textContent='Select Library filters to connect.';});port.className='ar-socket ar-output';port.setAttribute('aria-label','Library output '+source.name);
                btn(card,attached?'Disconnect':'Connect',()=>onRoute(source,!attached));btn(card,'Test path',()=>onSource(source));stage.append(card);
            }
            const output=g.nodes.find(n=>n.kind==='delete');
            if(filterMode&&output&&route)for(const [i,target]of targets.entries()){
                const card=el('section');card.className='ar-block ar-route-target';card.style.left=(output.x+330)+'px';card.style.top=(output.y+i*130)+'px';
                card.dataset.routeTarget=target.id;card.append(el('header','RULE · '+target.name));
                const attached=route.outputs.includes(target.id);
                const port=btn(card,attached?'● Disconnect':'○ Connect',()=>setRoute(target.id,!attached));
                port.className='ar-route-input';port.setAttribute('aria-label',(attached?'Disconnect ':'Connect ')+target.name);
                stage.append(card);
            }
            stage.querySelectorAll('.ar-block').forEach(block=>block.classList.add('paperList'));
            selection.value=selected||'';transform();paintSelection();paintStates();paintLink();wires();
        }
        selection.onchange=()=>{selected=selection.value;const n=g.nodes.find(n=>n.id===selected);if(!n)return;g.zoom=Math.max(.85,g.zoom);g.panX=viewport.clientWidth/2-(n.x+115)*g.zoom;g.panY=40-n.y*g.zoom;render();sync();};
        function wires(){svg.replaceChildren();for(const n of g.nodes)n.inputs.forEach((source,i)=>{
            if(!source)return;const from=g.nodes.find(n=>n.id===source),metadata=from?.kind==='metadata';
            const card=stage.querySelector(`[data-id="${CSS.escape(source)}"]`);
             const field=fieldAt(n,i);
             const dataValue = metadata || from?.kind === 'value' && from.valueType !== 'boolean';
            const a=metadata?card?.querySelector(`.ar-connected-output [data-field="${CSS.escape(field||'')}"]`)||card?.querySelector(`[data-field="${CSS.escape(field||'')}"]`)||card?.querySelector('.ar-metadata-summary .ar-output')||card?.querySelector('header'):card?.querySelector('.ar-output');
            const b=stage.querySelector(`[data-id="${CSS.escape(n.id)}"] [data-port="${i}"]`);if(!a||!b)return;
             const ar=a.getBoundingClientRect(),br=b.getBoundingClientRect(),r=stage.getBoundingClientRect(),bounds=(a.closest('.ar-metadata-outputs')||card).getBoundingClientRect();const x=((metadata?card.getBoundingClientRect().right:ar.x+ar.width/2)-r.x)/g.zoom,y=(Math.max(bounds.top+8,Math.min(bounds.bottom-8,ar.y+ar.height/2))-r.y)/g.zoom,tx=(br.x+br.width/2-r.x)/g.zoom,ty=(br.y+br.height/2-r.y)/g.zoom,d=Math.max(70,Math.abs(tx-x)/2);const p=document.createElementNS(svg.namespaceURI,'path');p.setAttribute('d',`M ${x} ${y} C ${x+d} ${y}, ${tx-d} ${ty}, ${tx} ${ty}`);p.dataset.signal=!Object.keys(states).length?'idle':dataValue?outputFor(from,field).state:traceSignal(states[source]);if(metadata)p.dataset.metadata=from.source;p.dataset.target=n.id;p.dataset.input=i;p.onclick=e=>{e.stopPropagation();if(Object.keys(states).length)inspectSignal(root,nodeLabel(from)+' → '+nodeLabel(n),{previewOnly:true,evaluatedAt:previewMeta.evaluatedAt,from:nodeLabel(from),to:nodeLabel(n),input:i+1,field,output:outputFor(from,field)},()=>{if(!disposed)edits.transaction(()=>{disconnect(n,i);save();render();});});else contextMenu(e,n,i);};gradient(svg,p,x,y,tx,ty,typeOf(from,field),n.kind==='delete'&&!filterMode?'request':typeOf(from,field));svg.append(p);const hit=p.cloneNode();hit.removeAttribute('style');hit.classList.add('ar-wire-hit');hit.onclick=p.onclick;hit.onpointerdown=e=>{e.stopPropagation();startWire(e,from,metadata?field:null,{target:n.id,index:i});};svg.append(hit);
            if(metadata){const title=document.createElementNS(svg.namespaceURI,'title');title.textContent=fieldDefault(definition(field));hit.append(title);b.setAttribute('aria-description',title.textContent);}
        });}
        const drawWires=wires;
        viewport.onwheel=event=>{if(!event.ctrlKey||event.target.closest('input,select,textarea,.ar-metadata-outputs'))return;event.preventDefault();const r=viewport.getBoundingClientRect(),x=event.clientX-r.left,y=event.clientY-r.top,old=g.zoom;g.zoom=Math.max(.25,Math.min(2,old*Math.exp(-Math.max(-120,Math.min(120,event.deltaY*(event.deltaMode===1?12:1)))*.0015)));g.panX=Math.max(-10000,Math.min(10000,x-(x-g.panX)*g.zoom/old));g.panY=Math.max(-10000,Math.min(10000,y-(y-g.panY)*g.zoom/old));transform();sync();};
        stage.addEventListener('pointerdown',event=>{const card=event.target.closest('.ar-source');if(card&&!event.target.closest('header,button,input,select,textarea'))card.querySelector('header').onpointerdown(event);});
        wires=function(){drawWires();const scope=stage.querySelector('.ar-scope-anchor');
            if (scope) for (const source of stage.querySelectorAll('[data-source][data-attached=true]')) {
                const x = parseFloat(source.style.left) + 230, y = parseFloat(source.style.top) + 45;
                const tx = parseFloat(scope.style.left), ty = parseFloat(scope.style.top) + 35;
                const path = document.createElementNS(svg.namespaceURI, 'path');
                const input = allSources.find(item => item.id === source.dataset.source);
                const result = states['filter:' + source.dataset.source];
                path.setAttribute('d', `M${x} ${y} C${x+100} ${y},${tx-100} ${ty},${tx} ${ty}`);
                path.dataset.scope = source.dataset.source;
                path.dataset.signal = traceSignal(result);
                path.onclick = event => {
                    event.stopPropagation();
                    if (!input) return;
                    if (viewport.dataset.testing === 'true')
                        inspectSignal(root, input.name + ' → rule', { previewOnly: true, result });
                    else onRoute(input, false);
                };
                svg.append(path);
            }
            const output=g.nodes.find(n=>n.kind==='delete'),source=output&&stage.querySelector('[data-id="'+CSS.escape(output.id)+'"] .ar-output');
            if(filterMode&&route&&source)for(const card of stage.querySelectorAll('[data-route-target]')){
                if(!route.outputs.includes(card.dataset.routeTarget))continue;
                const a=source.getBoundingClientRect(), b=card.querySelector('button').getBoundingClientRect(), r=stage.getBoundingClientRect();
                const x=(a.left+a.width/2-r.left)/g.zoom, y=(a.top+a.height/2-r.top)/g.zoom;
                const tx=(b.left-r.left)/g.zoom, ty=(b.top+b.height/2-r.top)/g.zoom, bend=Math.max(40,Math.abs(tx-x)/2);
                const p=document.createElementNS(svg.namespaceURI,'path');
                p.setAttribute('d',`M${x} ${y} C${x+bend} ${y},${tx-bend} ${ty},${tx} ${ty}`);
                p.dataset.signal=traceSignal(states[output.id]);svg.append(p);
            }};
        let menu=null;
        const closeMenu=()=>{menu?.remove();menu=null;};
        function contextMenu(event,target=null,input=0,pending=null,block=null) {
            closeMenu();menu=el('div');menu.className='ar-canvas-menu dialog paperList';menu.setAttribute('role','menu');
            const r=viewport.getBoundingClientRect(),x=(event.clientX-r.left-g.panX)/g.zoom,y=(event.clientY-r.top-g.panY)/g.zoom;
            const choice=(label,run)=>{const b=btn(menu,label,()=>{closeMenu();if(!disposed&&root.isConnected)run();});b.setAttribute('role','menuitem');};
            if(block)choice('Delete block',()=>removeBlock(block));
            else if(target){choice('Disconnect',()=>{disconnect(target,input);save();render();});const source=g.nodes.find(n=>n.id===target.inputs[input]);if(source?.kind==='metadata')choice('Insert Condition · Boolean output (disconnect downstream)',()=>{const field=input===1?target.condition?.referenceField:target.condition?.field;if(!definition(field)||g.nodes.length>=128)return;const n={id:id(),kind:'condition',x,y,inputs:[source.id],condition:{field,operator:ops(field)[0],value:defaultValue(field,ops(field)[0])}};g.nodes.push(n);disconnect(target,input);save();render();});else if(source&&source.kind!=='value')for(const kind of ['not','and','or'])choice('Insert '+kind.toUpperCase(),()=>{if(g.nodes.length>=128)return;const n={id:id(),kind,x,y,inputs:kind==='not'?[source.id]:[source.id,source.id]};g.nodes.push(n);if(compatible(target,input,n))target.inputs[input]=n.id;else disconnect(target,input);save();render();});}
            else if(pending){const source=g.nodes.find(n=>n.id===pending.source);if(source?.kind==='metadata'&&definition(pending.field))choice('Condition · '+definition(pending.field).label,()=>{const field=pending.field,n=add('condition',x,y);if(n){n.condition={field,operator:ops(field)[0],value:defaultValue(field,ops(field)[0])};n.inputs=[source.id];save();render();}});else if(source?.kind==='value'){for(const f of catalog()){const options=[...ops(f.id).filter(op=>!['exists','not-exists'].includes(op)).map(op=>({field:f.id,operator:op,value:defaultValue(f.id,op)})),...(f.conversions||[]).filter(v=>!v.startsWith('difference-')).map(conversion=>({field:f.id,operator:'greater',value:30,conversion}))];const c=options.find(c=>{const contract=valueContract(c);return contract.type===source.valueType&&contract.unit===(source.valueUnit||null);});if(!c)continue;choice('Compare '+f.label,()=>{const n=add('condition',x,y);if(!n)return;n.condition=c;bindField(n,0,f.id);n.valueInput=true;n.inputs.push(source.id);g.version=3;save();render();});}}else for(const kind of ['not','and','or'])choice(kind.toUpperCase(),()=>{const n=add(kind,x,y);if(n){n.inputs=kind==='not'?[pending.source]:[pending.source,pending.source];save();render();}});}
            else {for(const source of ['jellyfin','seerr','sonarr','radarr'])choice(source[0].toUpperCase()+source.slice(1)+' metadata',()=>add('metadata',x,y,{source}));for(const kind of ['condition','and','or','xor','not','value'])choice(kind==='condition'?'Condition':kind.toUpperCase(),()=>add(kind,x,y));for(const item of custom)choice(item.name,()=>add('custom',x,y,item));}
            choice('Cancel',()=>{});root.append(menu);menu.style.left=Math.max(0,Math.min(event.clientX-root.getBoundingClientRect().left,root.clientWidth-180))+'px';menu.style.top=Math.max(0,event.clientY-root.getBoundingClientRect().top)+'px';menu.querySelector('button')?.focus();
        }
        viewport.addEventListener('contextmenu',event=>{if(event.target.closest('.ar-source'))return;event.preventDefault();const wire=event.target.closest('path[data-target]'),block=g.nodes.find(n=>n.id===event.target.closest('.ar-block')?.dataset.id);contextMenu(event,wire?g.nodes.find(n=>n.id===wire.dataset.target):null,Number(wire?.dataset.input||0),null,block);});
        root.addEventListener('pointerup',()=>edits.begin(),true);
        root.addEventListener('keydown',event=>{if(event.target.closest('input,select,textarea,[contenteditable=true]'))return;if((event.ctrlKey||event.metaKey)&&['z','y'].includes(event.key.toLowerCase())){event.preventDefault();event.stopPropagation();if(event.key.toLowerCase()==='y'||event.shiftKey)edits.redo();else edits.undo();}if(event.key==='ContextMenu'||event.shiftKey&&event.key==='F10'){event.preventDefault();const r=viewport.getBoundingClientRect();contextMenu({clientX:r.left+40,clientY:r.top+40});}});
        panCanvas(viewport,()=>[g.panX,g.panY],(x,y)=>{g.panX=Math.max(-10000,Math.min(10000,x));g.panY=Math.max(-10000,Math.min(10000,y));transform();},closeMenu,()=>sync());
        root.addEventListener('keydown',event=>{if(event.target.closest('input,select,textarea,dialog,[contenteditable=true]'))return;if(event.key==='Escape'){wireDrag=null;clearLink();boxed.clear();paintSelection();root.removeAttribute('data-linking');closeMenu();wires();}if(event.key==='Delete'||event.key==='Backspace'){event.preventDefault();removeBlock(g.nodes.find(n=>n.id===selected),true);}});
        root.addEventListener('pointermove',event=>{if(!wireDrag)return;wireDrag.moved ||= Math.hypot(event.clientX-wireDrag.x,event.clientY-wireDrag.y)>4;const reverse=!!wireDrag.target,hit=reverse?null:snap(event);for(const card of stage.querySelectorAll('.ar-logic-gate')){card.dataset.wireHover=String(card.dataset.id===hit?.n.id);if(card.dataset.wireHover==='true')card.style.minHeight=(80+hit.n.inputs.length*32)+'px';else{const n=g.nodes.find(n=>n.id===card.dataset.id);card.style.minHeight=(48+n.inputs.length*32)+'px';}}svg.querySelector('[data-drag-preview]')?.remove();const path=document.createElementNS(svg.namespaceURI,'path'),r=stage.getBoundingClientRect(),x=(wireDrag.x-r.x)/g.zoom,y=(wireDrag.y-r.y)/g.zoom,tx=(event.clientX-r.x)/g.zoom,ty=(event.clientY-r.y)/g.zoom,bend=reverse?-80:80,target=reverse?g.nodes.find(n=>n.id===wireDrag.target):null,type=target?.kind==='condition'?target.valueInput&&wireDrag.index===target.inputs.length-1?valueContract(target.condition).type:'metadata':reverse?'boolean':typeOf(g.nodes.find(n=>n.id===wireDrag.source),wireDrag.field);path.dataset.dragPreview='true';path.setAttribute('d',`M${x} ${y} C${x+bend} ${y},${tx-bend} ${ty},${tx} ${ty}`);path.style.stroke=colors[type];path.style.pointerEvents='none';svg.append(path);});
        root.addEventListener('pointerup',event=>{
            if(!wireDrag)return;
            const pending=wireDrag,hit=pending.target?outputHit(event,pending):snap(event);
            wireDrag=null;root.removeAttribute('data-linking');svg.querySelector('[data-drag-preview]')?.remove();
            if(pending.target){
                const n=g.nodes.find(n=>n.id===pending.target);
                if(!pending.moved)activateInput(n,pending.index,pending.origin);
                else if(hit && pending.index === newArtworkInput) connectArtwork(n, hit.from.id, hit.field, pending.origin);
                else if(hit){linkingField=hit.field;if(!connect(n.id,pending.index,hit.from.id))clearLink();}
                else {clearLink();message.textContent='Choose a compatible output. Existing connections were kept.';}
                return;
            }
            if(!pending.moved){
                const n=g.nodes.find(n=>n.id===pending.original?.target);
                if(n){clearLink();if(Object.keys(states).length)inspectEdge(n,pending.original.index);else contextMenu(event,n,pending.original.index);}
                else selectOutput(g.nodes.find(n=>n.id===pending.source),pending.field);
                return;
            }
            linkingField=pending.field;
            if (hit?.index === newArtworkInput) {
                const origin = stage.querySelector(`[data-owner="${CSS.escape(hit.n.id)}"][data-port="${newArtworkInput}"]`);
                connectArtwork(hit.n, pending.source, pending.field, origin, pending.original);
                return;
            }
            if(hit&&connect(hit.n.id,hit.index,pending.source)){
                if(pending.original&&(pending.original.target!==hit.n.id||pending.original.index!==hit.index)){
                    const old=g.nodes.find(n=>n.id===pending.original.target);
                    if(old)disconnect(old,pending.original.index);
                    save();render();
                }
            } else {
                clearLink();
                if(pending.original)message.textContent='Connection kept. Drop it on a compatible input to move it.';
                else if(!hit)contextMenu(event,null,0,pending);
            }
        });
        root.addEventListener('pointercancel',()=>{wireDrag=null;clearLink();root.removeAttribute('data-linking');wires();});
        const clearHover=()=>{svg.querySelector('[data-drag-preview]')?.remove();for(const card of stage.querySelectorAll('.ar-logic-gate')){card.removeAttribute('data-wire-hover');const node=g.nodes.find(n=>n.id===card.dataset.id);if(node)card.style.minHeight=(48+node.inputs.length*32)+'px';}};
        root.addEventListener('pointerup',clearHover);root.addEventListener('pointercancel',clearHover);root.addEventListener('keydown',event=>{if(event.key==='Escape')clearHover();});
        root.addEventListener('pointerup',()=>edits.end());
        root.addEventListener('pointerdown',event=>{if(!event.target.closest('.ar-canvas-menu')&&!event.target.closest('path'))closeMenu();});
        let framed=false,resizeFrame=null;const frame=window.requestAnimationFrame?.bind(window)||(fn=>setTimeout(fn,16)),cancelFrame=window.cancelAnimationFrame?.bind(window)||clearTimeout;
        const observer=typeof ResizeObserver==='function'?new ResizeObserver(()=>{if(resizeFrame!==null)return;resizeFrame=frame(()=>{resizeFrame=null;if(disposed)return;if(!framed&&viewport.clientWidth&&viewport.clientHeight){framed=true;if(initialFrame)fitCanvas();else wires();}else wires();});}):null;observer?.observe(viewport);render();
        const bounds=g.nodes.map(n=>{const block=stage.querySelector('[data-id="'+CSS.escape(n.id)+'"]');return {n,width:block?.offsetWidth||230,height:block?.offsetHeight||180};});
        if(autoArrange&&bounds.some((a,i)=>!Number.isFinite(a.n.x)||!Number.isFinite(a.n.y)||bounds.slice(i+1).some(b=>a.n.x<b.n.x+b.width+24&&a.n.x+a.width+24>b.n.x&&a.n.y<b.n.y+b.height+24&&a.n.y+a.height+24>b.n.y)))arrangeBlocks();
        sync();if(!draftHistory)edits.reset();
        return {dispose(){disposed=true;if(resizeFrame!==null)cancelFrame(resizeFrame);if(wheelFrame!==null)cancelFrame(wheelFrame);closeMenu();root.querySelector('.dq-wire-picker[open],.dq-art-input-name[open]')?.close();observer?.disconnect();messages.disconnect();root.remove();},trace(values,report={}){if(!disposed){states=values;previewEvidence=report.evidence||{};previewMeta=report;if(!Object.keys(values).length)root.querySelector('.dq-signal-inspector')?.remove();paintStates();wires();}}};
    }
    function invalidBlock(node, message) {
        throw Object.assign(new Error(message), { blockId: node?.id });
    }
    function check(g,depth=0,budget={n:0}){
        if(!g||![1,2,3].includes(g.version)||depth>4||!Array.isArray(g.nodes)||g.nodes.length>128||(budget.n+=g.nodes.length)>256)
            invalidBlock(null, 'Check the circuit format and block limit.');
        const hasPresentation = g.nodes.some(isPresentation);
        const ids = new Map();
        for (const n of g.nodes) {
            if (!n || typeof n.id !== 'string' || !/^[a-zA-Z0-9_-]{1,100}$/.test(n.id) || ids.has(n.id) ||
                !isPresentation(n) && !['start','delete','condition','and','or','xor','not','custom','metadata','value'].includes(n.kind) ||
                !Number.isFinite(n.x) || !Number.isFinite(n.y) || !Array.isArray(n.inputs) || n.inputs.length > 128)
                invalidBlock(n, 'Replace or reconnect the invalid block.');
            ids.set(n.id, n);
            if (n.kind === 'xor' && (n.inputs.length < 2 || new Set(n.inputs).size !== n.inputs.length))
                invalidBlock(n, 'Connect at least two different inputs.');
            if (n.kind === 'custom') {
                try { check(n.circuit, depth + 1, budget); }
                catch (error) { invalidBlock(n, 'Open the custom block: ' + error.message); }
            }
            if (n.kind === 'value' && (g.version !== 3 || n.inputs.length || !['number','text','boolean','date','user','list'].includes(n.valueType)))
                invalidBlock(n, 'Choose a valid value type.');
        }
        const optional = (n, index) => n.kind === 'artwork' && index > 0 || n.kind === 'delete' && hasPresentation;
        const result = g.nodes.filter(n => n.kind === 'delete');
        if (g.nodes.filter(n => n.kind === 'start').length !== (g.version === 1 ? 1 : 0) || result.length !== 1)
            invalidBlock(result[0], 'Keep one result block and use the matching circuit format.');
        if (g.nodes.length < 3) invalidBlock(result[0], 'Connect the blocks that decide when this rule matches.');
        for (const n of g.nodes)
            if (n.inputs.some((id, index) => id === '' ? !optional(n, index) : !ids.has(id) || isPresentation(ids.get(id))))
                invalidBlock(n, 'Connect each required input to a compatible block.');
        for (const n of g.nodes.filter(isPresentation)) {
            const bound = n.kind !== 'artwork' && n.collectionId != null ?
                n.presetId == null && /^(?:[a-f0-9]{32}|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})$/i.test(n.collectionId) &&
                    !/^0+$/.test(n.collectionId.replaceAll('-', '')) :
                n.collectionId == null && /^[a-zA-Z0-9_-]{1,100}$/.test(n.presetId || '');
             if (!bound) invalidBlock(n, n.kind === 'artwork' ? 'Choose an artwork preset.' : 'Choose a collection.');
             if (depth !== 0 || g.version !== 3 ||
                  !n.inputs[0] || ['metadata','delete'].includes(ids.get(n.inputs[0]).kind) ||
                  ids.get(n.inputs[0]).kind === 'value' && ids.get(n.inputs[0]).valueType !== 'boolean')
                 invalidBlock(n, 'Connect a true/false signal to this action.');
             if (n.kind !== 'artwork') {
                 if (n.inputs.length !== 1) invalidBlock(n, 'Connect one input to this collection action.');
                 continue;
             }
            if (!Array.isArray(n.artworkInputs) || n.artworkInputs.length > 12 ||
                n.inputs.length !== n.artworkInputs.length + 1 || n.artworkFields?.length !== n.artworkInputs.length ||
                n.artworkInputs.some(input => !input || !/^[A-Za-z][A-Za-z0-9_-]{0,31}$/.test(input.name) ||
                     !['Text','Number','Date','Boolean'].includes(input.type))) invalidBlock(n, 'Check the artwork input names and types.');
        }
         for(const n of g.nodes){if(fanIn(n.kind)&&n.inputs.length<2)throw Error();if(g.version>=2){if(n.kind==='metadata'&&(!['jellyfin','seerr','sonarr','radarr'].includes(n.source)||n.inputs.length))throw Error();if(n.kind==='condition'){
             const c=n.condition, other=c?.referenceField||c?.usersField;
             if(!c||n.inputs.length!==(other?2:1)+(n.valueInput?1:0)||ids.get(n.inputs[0]).kind!=='metadata'||ids.get(n.inputs[0]).source!==definition(c.field)?.source)throw Error();
             if(other&&(ids.get(n.inputs[1]).kind!=='metadata'||ids.get(n.inputs[1]).source!==definition(other)?.source))throw Error();
             if(c.usersField&&(c.field!=='jellyfin.lastPlayedAt'||c.referenceField||c.conversion||n.valueInput||!userField(definition(c.usersField))))throw Error();
             if(n.valueInput){const literal=ids.get(n.inputs.at(-1)),contract=valueContract(c);if(literal.kind!=='value'||literal.valueType!==contract.type||(literal.valueUnit||null)!==contract.unit||c.referenceField&&!c.conversion||noOperand(c.operator))throw Error();}
         }if(n.kind==='delete'&&n.inputs.length!==1)throw Error();}}
        const active=new Set(),done=new Set();function visit(id,depth=0){if(active.has(id)||depth>64)throw Error();if(done.has(id))return;active.add(id);for(const input of ids.get(id).inputs)if(input)visit(input,depth+1);active.delete(id);done.add(id);}for(const n of g.nodes)visit(n.id);
        JSON.stringify(g);
    }
    window.RemovalCircuit={mount,check,conditions,upgrade};
})();
