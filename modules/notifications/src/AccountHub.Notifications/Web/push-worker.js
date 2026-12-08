/* Narrow scope: never replaces Jellyfin's own web service worker. */
'use strict';
const targetId=value=>typeof value==='string'&&/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i.test(value)&&value!=='00000000-0000-0000-0000-000000000000'?value.toLowerCase():null;
const workerBase=()=>self.location.pathname.match(/^(.*)\/(?:Notifications|AccountHub)\/api\/v1\/notifications\/push\/sw\.js$/);
const base64url=bytes=>btoa(String.fromCharCode(...new Uint8Array(bytes))).replaceAll('+','-').replaceAll('/','_').replace(/=+$/,'');
async function content(id){
    const base=workerBase();if(!id||!base)return null;
    const subscription=await self.registration.pushManager?.getSubscription();if(!subscription)return null;
    const auth=subscription.getKey('auth');if(!auth)return null;
    const deviceId=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(subscription.endpoint))),byte=>byte.toString(16).padStart(2,'0')).join('');
    const timestamp=Math.floor(Date.now()/1000),key=await crypto.subtle.importKey('raw',auth,{name:'HMAC',hash:'SHA-256'},false,['sign']);
    const proof=base64url(await crypto.subtle.sign('HMAC',key,new TextEncoder().encode('jellyfin-push-content-v1\n'+id+'\n'+timestamp)));
    const response=await fetch(new URL('content',self.location.href),{method:'POST',credentials:'omit',cache:'no-store',redirect:'error',referrerPolicy:'no-referrer',headers:{'Content-Type':'application/json'},body:JSON.stringify({deviceId,notificationId:id,timestamp,proof}),signal:AbortSignal.timeout(7000)});
    if(!response.ok||!response.body?.getReader)return null;
    const reader=response.body.getReader();let size=0;const chunks=[];
    try{while(true){const {done,value}=await reader.read();if(done)break;size+=value.byteLength;if(size>360000)throw Error('Push content too large');chunks.push(value);}}finally{await reader.cancel();}
    const data=new Uint8Array(size);let offset=0;for(const chunk of chunks){data.set(chunk,offset);offset+=chunk.byteLength;}
    const envelope=JSON.parse(new TextDecoder().decode(data)),value=envelope.data;
    if(envelope.ok!==true||typeof value?.title!=='string'||!value.title.trim()||value.title.length>160||typeof value.body!=='string'||value.body.length>500)return null;
    const image=typeof value.image==='string'&&value.image.length<=350000&&/^data:image\/jpeg;base64,[A-Za-z0-9+/]+={0,2}$/.test(value.image)?value.image:undefined;
    return {title:value.title,body:value.body,image};
}
self.addEventListener('push',event=>{
    // RFC 8291 carries only routing metadata. Rich text/artwork comes from our
    // access-checked endpoint using this device's existing subscription proof.
    let id=null;
    try{const text=event.data?.text();if(text&&text.length<=256){const value=JSON.parse(text);if(value.v===1)id=targetId(value.notificationId);}}catch{}
    event.waitUntil((async()=>{
        let value=null;try{value=await content(id);}catch{}
        const options={body:value?.body||'You have a new notification. Open Jellyfin to review it.',tag:id?'jellyfin-notification-'+id:'jellyfin-notifications',renotify:false,data:{notificationId:id}};
        if(value?.image){options.image=value.image;options.icon=value.image;}
        try{await self.registration.showNotification(value?.title||'Jellyfin',options);}
        catch{delete options.image;delete options.icon;await self.registration.showNotification(value?.title||'Jellyfin',options);}
    })());
});
self.addEventListener('notificationclick',event=>{
    event.notification.close();
    const match=workerBase();if(!match)return;
    const id=targetId(event.notification.data?.notificationId),url=new URL(match[1]+'/web/index.html',self.location.origin);
    url.searchParams.set('suiteNotification',id||'open');url.hash='/home';
    event.waitUntil((async()=>{
        const clients=await self.clients.matchAll?.({type:'window',includeUncontrolled:true})||[];
        for(const client of clients){const current=new URL(client.url);if(current.origin!==url.origin||current.pathname!==url.pathname)continue;
            try{await client.focus();client.postMessage({type:'jellyfin.notification.open',notificationId:id});return;}catch{}
        }
        await self.clients.openWindow(url.href);
    })());
});
// No credentials are stored here. Opening a target never bypasses native login,
// Security factors, current recipient visibility or producer-owned navigation.
