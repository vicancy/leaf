// Actual App WebView + two extension pages, isolated data and native registration.
// Protocol automation only: no mouse, keyboard, screenshots or visual assertions.
import {chromium} from 'playwright';
import {spawn,execFileSync} from 'node:child_process';
import {createServer} from 'node:net';
import {readFile,writeFile,mkdir,cp} from 'node:fs/promises';
import {randomUUID} from 'node:crypto';
import path from 'node:path';
import assert from 'node:assert/strict';

const data=path.resolve(process.argv[2]),app=path.resolve(process.argv[3]),service=path.join(path.dirname(app),'daemon','Leaf.Service.exe'),release=process.env.LEAF_TEST_RELEASE==='1';
const channel=process.argv[4]??'msedge',profile=JSON.parse(await readFile('native/extension-profiles.json','utf8')).development;
const root=path.join(data,'shared-native-'+channel+'-'+randomUUID()),extension=path.join(root,'extension');await mkdir(extension,{recursive:true});await cp(release?path.join(path.dirname(app),'web'):'dist',extension,{recursive:true});
const manifest=JSON.parse(await readFile(path.join(extension,'manifest.json'),'utf8'));manifest.key=profile.key;manifest.permissions.push('nativeMessaging');manifest.optional_permissions=[];await writeFile(path.join(extension,'manifest.json'),JSON.stringify(manifest));
const host='com.leaf.reader.g1_'+randomUUID().replaceAll('-','');
const listener=createServer();await new Promise(r=>listener.listen(0,'127.0.0.1',r));const port=listener.address().port;await new Promise(r=>listener.close(r));
const pause=ms=>new Promise(r=>setTimeout(r,ms));let desktop,browser,webview,appExited=false,checks=0;const check=(value,label)=>{assert(value,label);checks++;};
const results={channel,host,configuration:release?'Release package':'Debug source',developmentId:profile.id,scope:'Actual App WebView bridge, production extension modules and Native Messaging; isolated PDFs/library; no visual or input automation'};
function closeApp(){execFileSync('powershell.exe',['-NoProfile','-Command',`$p=Get-Process -Id ${desktop.pid}; if(-not $p.CloseMainWindow()){throw 'App did not accept normal close'}`],{windowsHide:true,stdio:'pipe'});}
try{
 execFileSync(service,['--command','register-native','--data-dir',data,'--scan-root',path.join(data,'pdfs'),'--app-executable',app,'--development-extension-id',profile.id,'--host-name',host],{windowsHide:true,stdio:'pipe'});
 desktop=spawn(app,[...(release?[]:['--dev']),'--data-dir',data,'--scan-root',path.join(data,'pdfs'),path.join(data,'pdfs','long-document.pdf')],{windowsHide:true,stdio:'ignore',env:{...process.env,LEAF_PERFORMANCE_PROBE:release?'0':'1',WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:`--remote-debugging-port=${port}`}});desktop.once('exit',()=>appExited=true);
 for(let i=0;i<100;i++){if(appExited)throw new Error('App exited during startup');try{webview=await chromium.connectOverCDP(`http://127.0.0.1:${port}`,{timeout:300});break;}catch{await pause(150);}}
 assert(webview,'WebView2 endpoint missing');let appPage;for(let i=0;i<100;i++){appPage=webview.contexts().flatMap(c=>c.pages()).find(p=>p.url().startsWith('https://leaf.local/'));if(appPage)break;await pause(100);}
 await appPage.waitForFunction(()=>document.querySelector('.pdf-page[data-ready="true"]'),{},{timeout:35000});
 const appInfo=await appPage.evaluate(async()=>{
  let id=-10000;globalThis.qaCall=(method,params={})=>new Promise((resolve,reject)=>{const current=id--,handler=e=>{if(e.data.id!==current)return;chrome.webview.removeEventListener('message',handler);e.data.ok?resolve(e.data.value):reject(Object.assign(new Error(e.data.error),{code:e.data.code}));};chrome.webview.addEventListener('message',handler);chrome.webview.postMessage({id:current,method,params});});
  const library=await qaCall('library.search',{}),book=library.books.find(b=>b.filename==='long-document.pdf'),status=await qaCall('daemon.status');const client=await qaCall('client.open',{token:localStorage.getItem('leaf-shared-client:'+status.libraryId)});const session=await qaCall('document.open',{documentId:book.id});return{book,client,revision:session.revision,status};
 });check(appInfo.revision.pageCount===160,'App opens a fixed shared revision');
 const executablePath=process.env.LEAF_TEST_BROWSER;
 browser=await chromium.launchPersistentContext(path.join(root,'browser'),{...(executablePath?{executablePath}:{channel}),headless:true,args:[`--disable-extensions-except=${extension}`,`--load-extension=${extension}`]});
 const pages=[];
 for(let i=0;i<2;i++){
  const page=await browser.newPage();await page.goto(`chrome-extension://${profile.id}/index.html`);
  await page.evaluate(async host=>{await chrome.storage.local.set({leafNativeHost:host});localStorage.setItem('leaf-library-mode','shared');},host);await page.reload();
  try{await page.waitForFunction(()=>document.body.classList.contains('shared-bookmarks-host'),{},{timeout:20000});}
  catch(error){throw new Error(error.message+'; extension startup: '+await page.evaluate(()=>document.body.textContent));}
  const opened=await page.evaluate(async book=>{const {SharedLibraryAdapter}=await import('./extension/shared-library.js');globalThis.qaAdapter=new SharedLibraryAdapter();await qaAdapter.init();const bytes=await qaAdapter.open(book);const {getDocument,GlobalWorkerOptions}=await import('./vendor/pdf.mjs');GlobalWorkerOptions.workerSrc=new URL('./vendor/pdf.worker.mjs',location.href).href;const loading=getDocument({data:bytes.slice(),useWasm:false,isEvalSupported:false});const pdf=await loading.promise;const count=pdf.numPages;await loading.destroy();return{revision:qaAdapter.revisions.get(book.id),pageCount:count,bytes:bytes.length};},appInfo.book);
  check(opened.pageCount===160&&opened.revision.revisionId===appInfo.revision.revisionId,'Extension reads the same verified PDF revision as App');pages.push(page);
 }
 const documentId=appInfo.book.id;
 if(appInfo.status.profile==='Library'){
  const library=await pages[0].evaluate(()=>qaAdapter.query({})),book=library.books.find(x=>x.id===documentId);
  const patched=await appPage.evaluate(async({client,id,version})=>qaCall('document.patchMetadata',{operationId:crypto.randomUUID(),writerEpoch:client.writerEpoch,documentId:id,expectedVersion:version,changes:{favorite:true}}),{client:appInfo.client,id:documentId,version:book.metadataVersion});
  check(patched.ok,'App commits metadata using the final document identity');
  const tag=await pages[0].evaluate(async id=>{const item=await qaAdapter.commands.command('tag.create',{name:'Browser '+crypto.randomUUID(),color:'#315bdc'});await qaAdapter.commands.command('membership.add',{documentId:id,kind:'tag',targetId:item.id});return item;},documentId);
  const renamed=await pages[1].evaluate(async item=>qaAdapter.commands.command('tag.rename',{id:item.id,expectedVersion:item.version,name:item.name+' renamed',color:item.color}),tag);
  const observed=await appPage.evaluate(id=>qaCall('library.search',{}).then(x=>x.books.find(b=>b.id===id)),documentId);check(observed.tags.includes(renamed.name)&&observed.favorite,'App observes independent metadata, membership and taxonomy changes from both browsers');
  const leaseA=await pages[0].evaluate(({id,revision})=>qaAdapter.bridge.call('reading.activate',{documentId:id,revisionId:revision}),{id:documentId,revision:appInfo.revision.revisionId});
  const leaseB=await pages[1].evaluate(({id,revision})=>qaAdapter.bridge.call('reading.activate',{documentId:id,revisionId:revision}),{id:documentId,revision:appInfo.revision.revisionId});
  const late=await pages[0].evaluate(({id,leaseId})=>qaAdapter.bridge.call('reading.update',{documentId:id,leaseId,sequence:999,pageIndex:4,pageOffset:0}),{id:documentId,leaseId:leaseA.leaseId});
  const active=await pages[1].evaluate(({id,leaseId})=>qaAdapter.bridge.call('reading.update',{documentId:id,leaseId,sequence:1,pageIndex:0,pageOffset:.2}),{id:documentId,leaseId:leaseB.leaseId});
  check(!late.accepted&&active.accepted,'Actual separate browser connections reject old focus leases and accept an earlier page');
  const restored=await appPage.evaluate(({id,revision})=>qaCall('reading.activate',{documentId:id,revisionId:revision}),{id:documentId,revision:appInfo.revision.revisionId});check(restored.pageIndex===0&&restored.pageOffset===.2,'App restores the shared browser reading position');
 }
 // Select four unused pages so separate browser/runtime checks can share a fixture.
 const initialRows=await pages[0].evaluate(id=>qaAdapter.bookmarkStore.list(id),documentId);
 let base=20;while(initialRows.some(x=>x.page>=base&&x.page<base+4))base+=4;assert(base+3<=160);
 const largeBook=await pages[0].evaluate(async()=>{const list=await qaAdapter.query({limit:200});return list.books.find(b=>b.filename==='image-heavy.pdf');});
 assert(largeBook,'Create the large isolated PDF before running throughput acceptance');
 results.content=await pages[0].evaluate(async book=>{const start=performance.now();const bytes=await qaAdapter.open(book);const elapsedMs=performance.now()-start;return{bytes:bytes.length,elapsedMs,transferMs:qaAdapter.lastTransfer.elapsedMs,mibPerSecond:bytes.length/1048576/(qaAdapter.lastTransfer.elapsedMs/1000)};},largeBook);
 check(results.content.mibPerSecond>=6,'Production Native Messaging fixed PDF throughput meets the 6 MiB/s gate');
 await pages[0].evaluate(book=>qaAdapter.open(book),appInfo.book);
 const importResult=await pages[0].evaluate(async()=>{const {importBookmarkSnapshot,readImportRaw}=await import('./shared/bookmark-import.js');const raw='[{browser-invalid '+ '中文😀'.repeat(30000),namespace='browser-large-'+crypto.randomUUID();const preview=await importBookmarkSnapshot(qaAdapter.bridge,namespace,'missing',raw,true);const result=await importBookmarkSnapshot(qaAdapter.bridge,namespace,'missing',raw);let offset=0,item;while(!item){const rows=await qaAdapter.bridge.call('migration.review',{offset});if(!rows.length)throw new Error('Missing large import review');item=rows.find(x=>x.namespace.startsWith(namespace));offset+=rows.length;}return{preview:preview.unresolved,unresolved:result.unresolved,identical:await readImportRaw(qaAdapter.bridge,item)===raw};});
 check(importResult.preview===1&&importResult.unresolved===1&&importResult.identical,'Real browser imports and retrieves a large unresolved Unicode snapshot');
 const create=(page,number,title)=>page.evaluate(({id,number,title})=>qaAdapter.bookmarkStore.save(id,{page:number,title,note:'initial'}),{id:documentId,number,title});
 const a=await appPage.evaluate(({documentId,client,revisionId,base})=>qaCall('bookmark.create',{operationId:crypto.randomUUID(),writerEpoch:client.writerEpoch,documentId,revisionId,pageIndex:base-1,title:'App bookmark',note:'initial'}),{documentId,client:appInfo.client,revisionId:appInfo.revision.revisionId,base});check(a.ok,'App creates a shared bookmark');
 const [b,c]=await Promise.all([create(pages[0],base+1,'Browser one'),create(pages[1],base+2,'Browser two')]);
 await Promise.all([
  appPage.evaluate(({client,item})=>qaCall('bookmark.update',{operationId:crypto.randomUUID(),writerEpoch:client.writerEpoch,documentId:item.documentId,bookmarkId:item.bookmarkId,expectedVersion:item.version,changes:{note:'App changed'}}),{client:appInfo.client,item:a.value}),
  pages[0].evaluate(({id,item})=>qaAdapter.bookmarkStore.save(id,{existing:item,page:item.pageIndex+1,title:item.title,note:'Browser one changed'}),{id:documentId,item:b}),
  pages[1].evaluate(({id,item})=>qaAdapter.bookmarkStore.save(id,{existing:item,page:item.pageIndex+1,title:item.title,note:'Browser two changed'}),{id:documentId,item:c})
 ]);
 const rows=await pages[0].evaluate(id=>qaAdapter.bookmarkStore.list(id),documentId);check(['App changed','Browser one changed','Browser two changed'].every(note=>rows.some(x=>x.note===note)),'Three simultaneous independent edits survive across App and extension');
 const conflict=await pages[1].evaluate(async({id,item})=>{try{await qaAdapter.bookmarkStore.save(id,{existing:item,page:item.pageIndex+1,title:item.title,note:'stale input'});return null;}catch(error){return{code:error.code,version:item.version,note:item.note};}},{id:documentId,item:b});check(conflict.code==='Conflict'&&conflict.note==='initial','Conflicting browser input is retained without automatic overwrite');
 const denied=await pages[0].evaluate(async()=>{try{await qaAdapter.bridge.call('library.commit',{revision:0,books:[]});return false;}catch(e){return e.code==='Forbidden';}});check(denied,'Shared extension cannot invoke legacy metadata writer');
 const cdp=await browser.newCDPSession(pages[0]);await cdp.send('ServiceWorker.enable');await cdp.send('ServiceWorker.stopAllWorkers');await pause(200);
 const afterRestart=await pages[0].evaluate(async id=>{await qaAdapter.commands.connect();return qaAdapter.bookmarkStore.list(id);},documentId);check(afterRestart.length===rows.length,'Actual background worker restart reconnects and reloads the shared snapshot');
 closeApp();for(let i=0;i<100&&!appExited;i++)await pause(100);check(appExited,'The test App closes normally');
 const afterClose=await create(pages[0],base+3,'After App closed');check(!!afterClose.bookmarkId,'Extension commits after App has closed');
 results.checks=checks;results.passed=true;results.libraryId=appInfo.status.libraryId;results.daemonPid=appInfo.status.pid;results.appPid=desktop.pid;results.browserVersion=browser.browser()?.version();results.book=documentId;
 await writeFile(path.join(root,'result.json'),JSON.stringify(results,null,2));console.log(JSON.stringify({passed:true,checks,evidence:path.join(root,'result.json'),content:results.content}));
}catch(error){results.passed=false;results.checks=checks;results.error=error.stack;await writeFile(path.join(root,'result.json'),JSON.stringify(results,null,2));throw error;}
finally{
 if(desktop&&!appExited){closeApp();for(let i=0;i<100&&!appExited;i++)await pause(100);}
 await webview?.close().catch(()=>{});await browser?.close();execFileSync(service,['--unregister-native'],{windowsHide:true,stdio:'pipe'});execFileSync(service,['--command','stop','--data-dir',data],{windowsHide:true,stdio:'pipe'});
}
