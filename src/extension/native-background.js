// Only trusted extension pages can open this route; web content scripts cannot.
export function installSharedLibraryBridge(api){
  api.runtime.onConnect.addListener(page=>{
    if(page.name!=='leaf-shared'||page.sender?.id!==api.runtime.id||!page.sender?.url?.startsWith(api.runtime.getURL(''))){page.disconnect();return;}
    let native,closed=false;const queued=[];
    page.onMessage.addListener(message=>{if(closed)return;if(JSON.stringify(message).length>250000){page.postMessage({id:message.id,ok:false,error:{code:'ResourceLimit',message:'The shared library request is too large.'}});return;}if(native)native.postMessage(message);else if(queued.length<16)queued.push(message);});
    page.onDisconnect.addListener(()=>{closed=true;native?.disconnect();});
    api.storage.local.get('leafNativeHost').then(settings=>{
      if(closed)return;const host=settings.leafNativeHost??'com.leaf.reader';if(!/^com\.leaf\.[a-z0-9_.]+$/.test(host))throw new Error('Invalid Native host name.');
      native=api.runtime.connectNative(host);native.onMessage.addListener(message=>{if(!closed)page.postMessage(message);});
      native.onDisconnect.addListener(()=>{void api.runtime.lastError;closed=true;page.disconnect();});for(const message of queued)native.postMessage(message);queued.length=0;
    }).catch(()=>{closed=true;page.disconnect();});
  });
}
