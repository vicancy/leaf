const stateKey='leaf-development-view';

export function readDevelopmentState(storage){
  try{const value=JSON.parse(storage.getItem(stateKey));storage.removeItem(stateKey);return value&&typeof value==='object'?value:null;}catch{return null;}
}

// CSS stays in the current document. Code reloads wait until drafts have reached the host.
export function createDevelopmentReload({prepare,isReady,status,storage=sessionStorage,reload=()=>{
  const url=new URL(location.href);url.searchParams.set('leaf-dev',Date.now().toString());location.replace(url.href);
}}){
  let pending=false,reloading=false,timer;
  async function attempt(){
    if(!pending||reloading)return;
    if(!isReady()||document.querySelector('dialog[open],.library-popover')){
      status('Source changed. Finish the current edit to refresh.');timer=setTimeout(attempt,200);return;
    }
    reloading=true;
    try{const view=await prepare();storage.setItem(stateKey,JSON.stringify(view));await reload();}
    catch(error){pending=false;reloading=false;status('Live reload paused: '+error.message);}
  }
  return {
    changed(paths){
      if(!paths.length)return;
      if(paths.every(path=>path.toLowerCase().endsWith('.css'))){
        const modified=new Set(paths.map(path=>'/'+path.toLowerCase()));
        for(const link of document.querySelectorAll('link[rel="stylesheet"]')){
          const url=new URL(link.href);if(!modified.has(url.pathname.toLowerCase()))continue;
          url.searchParams.set('leaf-dev',Date.now().toString());link.href=url.href;
        }
        return;
      }
      pending=true;clearTimeout(timer);timer=setTimeout(attempt,80);
    },
    dispose(){pending=false;clearTimeout(timer);},
  };
}
