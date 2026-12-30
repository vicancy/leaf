// Focused real-browser Native Messaging test. No UI interactions, daily profile, or PDF access.
// Run after `dotnet build native/Leaf.Tests`: node tests/protocol/native-messaging.mjs msedge
import { chromium } from 'playwright';
import { generateKeyPairSync, createHash, randomUUID } from 'node:crypto';
import { mkdir, writeFile, cp } from 'node:fs/promises';
import { spawn, execFileSync } from 'node:child_process';
import path from 'node:path';
import assert from 'node:assert/strict';

const channel=process.argv[2]||'msedge';
assert(['msedge','chrome'].includes(channel));
const root=path.resolve('.qa/shared-library/browser-'+channel+'-'+randomUUID());
const extension=path.join(root,'extension'),host=path.join(root,'host');
await mkdir(extension,{recursive:true});
await cp(path.resolve('native/Leaf.Tests/bin/Debug/net10.0'),host,{recursive:true});
const {publicKey}=generateKeyPairSync('rsa',{modulusLength:2048});
const key=publicKey.export({type:'spki',format:'der'});
const id=[...createHash('sha256').update(key).digest().subarray(0,16)].map(byte=>String.fromCharCode(97+(byte>>4),97+(byte&15))).join('');
const origin=`chrome-extension://${id}/`,pipeName='leaf-browser-probe-'+randomUUID();
const hostName='com.leaf.protocol_probe.'+randomUUID().replaceAll('-','');
await writeFile(path.join(host,'probe-relay.json'),JSON.stringify({pipeName,origin}));
await writeFile(path.join(extension,'manifest.json'),JSON.stringify({manifest_version:3,name:'Leaf isolated protocol probe',version:'1.0',key:key.toString('base64'),permissions:['nativeMessaging'],background:{service_worker:'worker.js'}}));
await writeFile(path.join(extension,'page.html'),'<!doctype html><title>Leaf protocol test</title><script src="page.js"></script>');
await writeFile(path.join(extension,'page.js'),'globalThis.probe=()=>chrome.runtime.sendMessage({run:true});');
await writeFile(path.join(extension,'worker.js'),`
chrome.runtime.onMessage.addListener((message,sender,respond)=>{
  if(message.hold){
    globalThis.heldPort=chrome.runtime.connectNative(${JSON.stringify(hostName)});
    heldPort.onMessage.addListener(value=>{if(value.id==='held'){heldPort.postMessage({id:'held-stream',method:'probe.stream',payload:{}});}if(value.id==='held-stream')respond({held:true});});
    heldPort.postMessage({id:'held',method:'hello',payload:{protocolMajor:1,protocolMinor:0,schemaGeneration:8,libraryId:'probe-library',clientId:'held-worker',binaryVersion:'0.3.10'}});return true;
  }
  if(!message.run)return;
  (async()=>{
    const port=chrome.runtime.connectNative(${JSON.stringify(hostName)});
    const queue=[],waiting=[];let failure;
    port.onMessage.addListener(value=>waiting.length?waiting.shift().resolve(value):queue.push(value));
    port.onDisconnect.addListener(()=>{failure=chrome.runtime.lastError?.message||'disconnected';while(waiting.length)waiting.shift().reject(new Error(failure));});
    const read=()=>queue.length?Promise.resolve(queue.shift()):failure?Promise.reject(new Error(failure)):new Promise((resolve,reject)=>waiting.push({resolve,reject}));
    const send=(id,method,payload)=>port.postMessage({id,method,payload});
    try{
      send('h','hello',{protocolMajor:1,protocolMinor:0,schemaGeneration:8,libraryId:'probe-library',clientId:'real-worker',binaryVersion:'0.3.10'});
      const hello=await read();if(hello.payload.libraryId!=='probe-library')throw new Error(JSON.stringify(hello));
      send('denied','library.discovery',{});const denied=await read();if(denied.payload.code!=='Forbidden')throw new Error('Legacy write accepted');
      send('start','probe.stream',{});await read();
      let bytes=0;for(let i=0;i<4;i++){const value=await read();if(value.method!=='stream.chunk')throw new Error('Missing chunk');bytes+=value.payload.length;}
      const started=performance.now();send('ping','probe.ping',{});const pong=await read();const pingMs=performance.now()-started;
      if(pong.id!=='ping')throw new Error('Control starved by data');
      send('cancel','stream.cancel',{streamId:'s1'});const cancel=await read();if(!cancel.payload.cancelled)throw new Error('Cancellation failed');
      send('transfer','probe.stream',{});await read();let offset=0;const transferStart=performance.now();
      while(offset<8*1024*1024){
        const value=await read(),chunk=value.payload,data=Uint8Array.from(atob(chunk.data),c=>c.charCodeAt(0));
        const hash=[...new Uint8Array(await crypto.subtle.digest('SHA-256',data))].map(v=>v.toString(16).padStart(2,'0')).join('').toUpperCase();
        if(chunk.offset!==offset||chunk.revisionId!=='fixed-revision'||hash!==chunk.sha256)throw new Error('Chunk integrity failure');
        offset+=data.length;send('ack','stream.ack',{streamId:chunk.streamId,nextOffset:offset});
      }
      const done=await read();if(done.method!=='stream.done')throw new Error('Missing stream completion');const transferMs=performance.now()-transferStart;
      port.disconnect();return {libraryId:hello.payload.libraryId,bytes,pingMs,denied:denied.payload.code,cancelled:true,verifiedTransferBytes:offset,transferMs,throughputMiBPerSecond:8/(transferMs/1000)};
    }finally{port.disconnect();}
  })().then(result=>respond({ok:true,...result}),error=>respond({ok:false,error:error.message}));
  return true;
});
`);
const manifest=path.join(root,'native-host.json');
await writeFile(manifest,JSON.stringify({name:hostName,description:'Isolated Leaf protocol test',path:path.join(host,'Leaf.Tests.exe'),type:'stdio',allowed_origins:[origin]}));
const registry=`HKCU\\Software\\${channel==='msedge'?'Microsoft\\Edge':'Google\\Chrome'}\\NativeMessagingHosts\\${hostName}`;
const server=spawn(path.join(host,'Leaf.Tests.exe'),['--protocol-server',pipeName],{windowsHide:true,stdio:['ignore','pipe','pipe']});
let serverErrors='';server.stderr.on('data',data=>serverErrors+=data);
let context;let registered=false;
try{
  await new Promise((resolve,reject)=>{server.stdout.once('data',resolve);server.once('error',reject);server.once('exit',code=>reject(new Error('Server exited: '+code)));});
  execFileSync('reg.exe',['add',registry,'/ve','/t','REG_SZ','/d',manifest,'/f'],{windowsHide:true,stdio:'pipe'});registered=true;
  const executablePath=process.env.LEAF_TEST_BROWSER;
  context=await chromium.launchPersistentContext(path.join(root,'profile'),{...(executablePath?{executablePath}:{channel}),headless:true,args:channel==='chrome'&&!executablePath?['--enable-unsafe-extension-debugging']:[`--disable-extensions-except=${extension}`,`--load-extension=${extension}`]});
  const page=await context.newPage();
  if(channel==='chrome'&&!executablePath){const extensions=await context.newCDPSession(page);await extensions.send('Extensions.loadUnpacked',{path:extension});}
  await page.goto(origin+'page.html',{timeout:15000});
  const first=await page.evaluate(()=>Promise.race([probe(),new Promise((_,reject)=>setTimeout(()=>reject(new Error('Probe timeout')),15000))]));assert.equal(first.ok,true,first.error);
  const held=await page.evaluate(()=>chrome.runtime.sendMessage({hold:true}));assert.equal(held.held,true);
  // Stop the actual MV3 worker, then wake it by sending from the extension page.
  const cdp=await context.newCDPSession(page);await cdp.send('ServiceWorker.enable');
  const versions=[];cdp.on('ServiceWorker.workerVersionUpdated',event=>versions.push(...event.versions));
  await cdp.send('ServiceWorker.startWorker',{scopeURL:origin});
  await new Promise(resolve=>setTimeout(resolve,200));
  const version=versions.findLast(v=>v.scriptURL===origin+'worker.js'&&v.runningStatus==='running');
  assert(version,'No real extension worker version observed');await cdp.send('ServiceWorker.stopWorker',{versionId:version.versionId});
  const second=await page.evaluate(()=>Promise.race([probe(),new Promise((_,reject)=>setTimeout(()=>reject(new Error('Worker restart timeout')),15000))]));assert.equal(second.ok,true,second.error);
  await writeFile(manifest,JSON.stringify({name:hostName,description:'Isolated Leaf protocol test',path:path.join(host,'Leaf.Tests.exe'),type:'stdio',allowed_origins:['chrome-extension://bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb/']}));
  const forbidden=await page.evaluate(()=>probe());assert.equal(forbidden.ok,false);assert.match(forbidden.error,/forbidden|not allowed/i);
  await writeFile(path.join(root,'result.json'),JSON.stringify({passed:true,channel,executablePath:executablePath||'installed channel',version:context.browser()?.version(),extensionId:id,first,second,forbidden,workerRestartWithActiveStream:true},null,2));
  console.log(JSON.stringify({passed:true,channel,first,second,forbidden,evidence:root}));
}catch(error){await writeFile(path.join(root,'result.json'),JSON.stringify({passed:false,channel,error:error.stack,serverErrors},null,2));throw error;}
finally{
  await context?.close();server.kill();
  if(registered)execFileSync('reg.exe',['delete',registry,'/f'],{windowsHide:true,stdio:'pipe'});
}
