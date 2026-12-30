// Real registered daemon/relay, isolated browser profile; no UI automation.
import {chromium} from 'playwright';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import {execFileSync} from 'node:child_process';
import {randomUUID} from 'node:crypto';
import path from 'node:path';
import assert from 'node:assert/strict';

const data=path.resolve(process.argv[2]),service=path.resolve(process.argv[3]);
const channel=process.argv[4]||'msedge';assert(['msedge','chrome'].includes(channel));
const app=path.join(path.dirname(path.dirname(service)),'Leaf.exe');
const profile=JSON.parse(await readFile('native/extension-profiles.json','utf8')).development;
const manifest=JSON.parse(await readFile(path.join(data,'library.manifest.json'),'utf8'));
const root=path.join(data,'native-'+channel+'-'+randomUUID()),extension=path.join(root,'extension');await mkdir(extension,{recursive:true});
const hostName='com.leaf.reader.g1a_'+randomUUID().replaceAll('-','');
const origin=`chrome-extension://${profile.id}/`;
const hello={dataDirectory:data,libraryId:manifest.LibraryId,protocolMajor:1,schema:manifest.Schema,binaryVersion:'0.3.10',profile:manifest.Profile};
await writeFile(path.join(extension,'manifest.json'),JSON.stringify({manifest_version:3,name:'Leaf desktop bridge verification',version:'0.3.10',key:profile.key,permissions:['nativeMessaging'],background:{service_worker:'worker.js'}}));
await writeFile(path.join(extension,'page.html'),'<!doctype html><title>Leaf isolated verification</title><script src="page.js"></script>');
await writeFile(path.join(extension,'page.js'),'globalThis.verify=()=>chrome.runtime.sendMessage({run:true});');
await writeFile(path.join(extension,'worker.js'),`
chrome.runtime.onMessage.addListener((message,sender,respond)=>{
 if(!message.run)return;
 (async()=>{
  const port=chrome.runtime.connectNative(${JSON.stringify(hostName)}),pending=new Map();
  port.onMessage.addListener(value=>{if(pending.has(value.id)){pending.get(value.id).resolve(value);pending.delete(value.id);}});
  port.onDisconnect.addListener(()=>{const error=new Error(chrome.runtime.lastError?.message||'disconnected');for(const p of pending.values())p.reject(error);});
  const call=(id,method,payload)=>new Promise((resolve,reject)=>{pending.set(id,{resolve,reject});port.postMessage({id,method,payload});});
  try{const welcome=await call('hello','hello',${JSON.stringify(hello)});if(!welcome.ok)throw new Error(JSON.stringify(welcome));
   const status=await call('status','daemon.status',{}),write=await call('write','library.discovery',{action:'mark-seen'}),pause=await call('pause','daemon.pause',{});
   return {welcome,status,write,pause};
  }finally{port.disconnect();}
 })().then(result=>respond({ok:true,...result}),e=>respond({ok:false,error:e.message}));return true;
});`);
let browser;
try{
 execFileSync(service,['--command','register-native','--data-dir',data,'--scan-root',path.join(data,'pdfs'),'--app-executable',app,'--development-extension-id',profile.id,'--host-name',hostName],{windowsHide:true,stdio:'pipe'});
 const executablePath=process.env.LEAF_TEST_BROWSER;
 browser=await chromium.launchPersistentContext(path.join(root,'browser'),{...(executablePath?{executablePath}:{channel}),headless:true,args:[`--disable-extensions-except=${extension}`,`--load-extension=${extension}`]});
 const page=await browser.newPage();await page.goto(origin+'page.html',{timeout:15000});
 const first=await page.evaluate(()=>verify());assert(first.ok,first.error);assert(first.welcome.ok);assert.equal(first.welcome.value.libraryId,manifest.LibraryId);assert(first.status.ok);assert.equal(first.write.error.code,'Forbidden');assert.equal(first.pause.error.code,'Forbidden');
 const cdp=await browser.newCDPSession(page);await cdp.send('ServiceWorker.enable');await cdp.send('ServiceWorker.stopAllWorkers');
 const second=await page.evaluate(()=>verify());assert(second.ok,second.error);assert.equal(second.welcome.value.libraryId,manifest.LibraryId);assert.equal(second.write.error.code,'Forbidden');
 let forbidden=false;try{execFileSync(service,['chrome-extension://bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb/'],{windowsHide:true,input:Buffer.alloc(0),stdio:'pipe',timeout:10000});}catch(e){forbidden=e.status===1;}assert(forbidden);
 const browserVersion=browser.browser()?.version(),closing=Date.now();await browser.close();browser=null;
 const closeMs=Date.now()-closing;assert(closeMs<10000,'Browser close retained a Native Messaging handle');process.kill(first.welcome.value.processId,0);
 const result={passed:true,channel,browserVersion,executablePath:executablePath||'installed channel',hostName,developmentId:profile.id,storeId:null,first,second,forbiddenOrigin:true,workerRestart:true,closeMs,daemonSurvivedBrowserClose:true};
 await writeFile(path.join(root,'result.json'),JSON.stringify(result,null,2));console.log(JSON.stringify({passed:true,channel,evidence:path.join(root,'result.json')}));
}finally{
 await browser?.close();execFileSync(service,['--unregister-native'],{windowsHide:true,stdio:'pipe'});
 execFileSync(service,['--command','stop','--data-dir',data],{windowsHide:true,stdio:'pipe'});
}
