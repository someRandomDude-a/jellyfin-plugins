import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { JSDOM } from 'jsdom';

const directory = new URL('../../src/Jellyfin.Plugin.PrivateSyncPlay/Web/', import.meta.url);
const source = await readFile(new URL('ui.js', directory), 'utf8');
function page() {
    const dom = new JSDOM('<!doctype html><html><head></head><body></body></html>', { url:'https://party.example/web/', runScripts:'outside-only' });
    const script = dom.window.document.createElement('script'); script.src='https://party.example/PrivateSyncPlay/assets/ui.js';
    Object.defineProperty(dom.window.document, 'currentScript', { value:script });
    dom.window.eval(source);
    return dom;
}
test('disabled permission checkboxes cannot be toggled through their label', () => {
    const dom=page(), {document,PrivateSyncPlayUI:UI}=dom.window;
    const input=UI.field('Allow guests','checkbox',false,document.body);
    input.labels[0].click(); assert.equal(input.checked,true);
    input.disabled=true; input.labels[0].click(); assert.equal(input.checked,true);
    dom.window.close();
});
test('backdrop dismissal clears the party dialog draft and restores the launcher', () => {
    const dom=page(), w=dom.window, {document,PrivateSyncPlayUI:UI}=w;
    try {
        const opener=UI.button('Open party', document.body, () => {}); opener.focus();
        const {dialog,content}=UI.dialog('Party'); dialog.open=true;
        const field=UI.field('Invitation code','text','unsent draft',content); field.focus();
        dialog.getBoundingClientRect=()=>({left:10,right:100,top:10,bottom:100});
        dialog.close=()=>{dialog.open=false;dialog.dispatchEvent(new w.Event('close'));};
        const gesture=(type,x)=>dialog.dispatchEvent(new w.MouseEvent(type,{button:0,clientX:x,clientY:x}));
        gesture('pointerdown',20);gesture('click',0);
        assert(dialog.open);
        gesture('pointerdown',0);gesture('click',0);
        assert(!dialog.isConnected);assert.equal(field.value,'');assert.equal(document.activeElement,opener);
    } finally {w.close();}
});
test('party dialogs isolate typing and scrolling from player shortcuts without cancelling default input behavior',()=>{
    const dom=page(), w=dom.window, {document,PrivateSyncPlayUI:UI}=w;
    try {
        const d=UI.dialog('Invitation');d.dialog.setAttribute('open','');
        const field=UI.field('Party name','text','',d.content);
        let playerKeys=0,playerWheels=0,commands=0,targetKeys=0;
        document.addEventListener('keydown',()=>playerKeys++);document.addEventListener('keyup',()=>playerKeys++);
        document.addEventListener('wheel',()=>playerWheels++);
        w.addEventListener('command',()=>commands++);
        field.addEventListener('keydown',()=>targetKeys++);
        for(const key of ['m','f',' ','ArrowUp','ArrowDown','Tab','Escape']){
            const event=new w.KeyboardEvent('keydown',{key,bubbles:true,cancelable:true});
            field.dispatchEvent(event);assert(!event.defaultPrevented,'Typing, browser focus/navigation and escape must retain their defaults');
            field.dispatchEvent(new w.KeyboardEvent('keyup',{key,bubbles:true}));
        }
        const wheel=new w.WheelEvent('wheel',{deltaY:80,bubbles:true,cancelable:true});
        d.content.dispatchEvent(wheel);assert(!wheel.defaultPrevented,'Scrolling remains a normal browser action');
        assert.equal(playerKeys,0);assert.equal(playerWheels,0);assert.equal(targetKeys,7);
        for(const target of [field,document.body,w]){
            const command=new w.CustomEvent('command',{detail:{command:'togglemute'},bubbles:true,cancelable:true});
            target.dispatchEvent(command);assert(command.defaultPrevented,'Native inputManager must see the command as handled');
        }
        assert.equal(commands,0);
        const nested=UI.dialog('Confirm');nested.dialog.setAttribute('open','');d.dialog.remove();
        assert(!windowDispatch('volumeup'));
        nested.dialog.remove();assert(windowDispatch('togglemute'));assert.equal(commands,1);
        document.body.dispatchEvent(new w.KeyboardEvent('keydown',{key:'m',bubbles:true}));assert.equal(playerKeys,1);
        function windowDispatch(command){return w.dispatchEvent(new w.CustomEvent('command',{detail:{command},cancelable:true}));}
    } finally {dom.window.close();}
});
test('public guest shell does not load the native authenticated app client', async () => {
    const html=await readFile(new URL('guest.html',directory),'utf8');
    const dom=new JSDOM(html);
    assert.doesNotMatch(html,/main\.jellyfin.*\.js|ApiClient/);
    const settings=await readFile(new URL('settings.html',directory),'utf8');
    const settingsDom=new JSDOM(settings); const script=settingsDom.window.document.querySelector('script').textContent;
    assert.doesNotThrow(()=>new Function(script));
    dom.window.close(); settingsDom.window.close();
});
