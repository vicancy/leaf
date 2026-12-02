// Actual shared Notes over App WebView + two extension Native Messaging clients.
// Protocol automation only: no mouse, keyboard, screenshots or visual assertions.
import {chromium} from 'playwright';
import {spawn,execFileSync} from 'node:child_process';
import {createServer} from 'node:net';
import {readFile,writeFile,mkdir,cp} from 'node:fs/promises';
import {existsSync} from 'node:fs';
import {randomUUID,createHash} from 'node:crypto';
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
 desktop=spawn(app,[...(release?[]:['--dev']),'--data-dir',data,'--scan-root',path.join(data,'pdfs'),path.join(data,'pdfs','long-document.pdf')],{windowsHide:true,stdio:'ignore',env:{...process.env,LEAF_PERFORMANCE_PROBE:release?'0':'1',WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:`--remote-debugging-port=${port}`}});desktop.once('exit',()=>appExited=true);
 for(let i=0;i<100;i++){if(appExited)throw new Error('App exited during startup');try{webview=await chromium.connectOverCDP(`http://127.0.0.1:${port}`,{timeout:300});break;}catch{await pause(150);}}
 assert(webview,'WebView2 endpoint missing');let appPage;for(let i=0;i<100;i++){appPage=webview.contexts().flatMap(c=>c.pages()).find(p=>p.url().startsWith('https://leaf.local/'));if(appPage)break;await pause(100);}
 await appPage.waitForFunction(()=>document.querySelector('.pdf-page[data-ready="true"]'),{},{timeout:35000});
 const appInfo=await appPage.evaluate(async()=>{
  let id=-10000;globalThis.qaCall=(method,params={})=>new Promise((resolve,reject)=>{const current=id--,handler=e=>{if(e.data.id!==current)return;chrome.webview.removeEventListener('message',handler);e.data.ok?resolve(e.data.value):reject(Object.assign(new Error(e.data.error),{code:e.data.code}));};chrome.webview.addEventListener('message',handler);chrome.webview.postMessage({id:current,method,params});});
  const library=await qaCall('library.search',{}),book=library.books.find(b=>b.filename==='long-document.pdf'),status=await qaCall('daemon.status');const client=await qaCall('client.open',{token:localStorage.getItem('leaf-shared-client:'+status.libraryId)});const session=await qaCall('document.open',{documentId:book.id});return{book,client,revision:session.revision,status};
 });check(appInfo.revision.pageCount===160,'App opens a fixed shared revision');
 execFileSync(service,['--command','register-native','--data-dir',data,'--scan-root',path.join(data,'pdfs'),'--app-executable',app,'--development-extension-id',profile.id,'--host-name',host],{windowsHide:true,stdio:'pipe'});
 const automatic=appInfo.status.profile==='NotesWriteback';
 const readingState=await appPage.evaluate(()=>({page:document.getElementById('page-number').value,zoom:document.getElementById('zoom-select').value}));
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
 const documentId=appInfo.book.id,revisionId=appInfo.revision.revisionId;
 const importSource=await readFile(path.join(data,'pdfs','long-document.pdf'));
 const imported=await pages[0].evaluate(async({documentId,sha256,byteLength})=>{
   const {importBookmarkSnapshot}=await import('./shared/bookmark-import.js'),namespace='qa-notes-'+crypto.randomUUID(),legacyId='verified-browser-pdf';
   await qaAdapter.bridge.call('document.associate',{namespace,legacyId,documentId,sha256,byteLength});
   const raw=JSON.stringify(Array.from({length:3},(_,i)=>({id:crypto.randomUUID(),page:1,type:'note',point:[40+i*30,400],comment:'中'.repeat(8000)})));
   const preview=await importBookmarkSnapshot(qaAdapter.bridge,namespace,legacyId,raw,true,'notes'),first=await importBookmarkSnapshot(qaAdapter.bridge,namespace,legacyId,raw,false,'notes'),again=await importBookmarkSnapshot(qaAdapter.bridge,namespace,legacyId,raw,false,'notes');
   return{bytes:new TextEncoder().encode(raw).length,preview,first,again,status:await qaAdapter.notesStore.status(documentId)};
 },{documentId,sha256:createHash('sha256').update(importSource).digest('hex').toUpperCase(),byteLength:importSource.length});
 check(imported.bytes>65536&&imported.preview.imported===3&&imported.first.imported===3,'Notes preview and import cross multiple real Native Messaging upload chunks');
 check(imported.again.imported===3,'Repeated production Notes import remains idempotent');
 if(automatic)check(imported.status.state==='library_only','An imported draft is reported as saved in Leaf without claiming original PDF completion');
 const created=await pages[0].evaluate(async({documentId,revisionId})=>qaAdapter.notesStore.create(documentId,revisionId,{id:crypto.randomUUID(),page:1,type:'highlight',quads:[[[20,600],[240,590],[25,580],[245,570]]],comment:'浏览器共享批注 😀',text:'中文跨行选区',color:'#89b6e4'}),{documentId,revisionId});
 check(created.version===1,'Browser creates a canonical Note through production Native Messaging');
 const appNotes=await appPage.evaluate(documentId=>qaCall('annotation.list',{documentId}),documentId);check(appNotes.items.some(n=>n.id===created.id),'App sees the Note created in the browser');
 const changed=await appPage.evaluate(({documentId,note,client})=>qaCall('annotation.update',{operationId:crypto.randomUUID(),writerEpoch:client.writerEpoch,documentId,id:note.id,expectedVersion:note.version,changes:{comment:'App 更新中文'}}),{documentId,note:created,client:appInfo.client});check(changed.ok,'App edits the same shared Note');
 const conflict=await pages[1].evaluate(async({documentId,note})=>{try{await qaAdapter.notesStore.update(documentId,note,{comment:'keep conflicting input'});return false;}catch(error){return error.code==='Conflict';}},{documentId,note:created});check(conflict,'A stale browser edit cannot overwrite the App update');
 const exported=await pages[0].evaluate(async documentId=>{
   const bytes=await qaAdapter.notesStore.export(documentId),{getDocument,GlobalWorkerOptions}=await import('./vendor/pdf.mjs');GlobalWorkerOptions.workerSrc=new URL('./vendor/pdf.worker.mjs',location.href).href;
   const loading=getDocument({data:bytes.slice(),useWasm:false,isEvalSupported:false}),pdf=await loading.promise;try{const annotations=await (await pdf.getPage(1)).getAnnotations();return{length:bytes.length,notes:annotations.map(n=>({id:n.id,contents:n.contentsObj?.str,subtype:n.subtype}))};}finally{await loading.destroy();}
 },documentId);check(exported.notes.some(n=>n.contents==='App 更新中文'),'Export copy downloads and independently reads back the accepted Unicode Note');
 const display=await pages[0].evaluate(async book=>{
   const bytes=await qaAdapter.open(book),{getDocument,GlobalWorkerOptions}=await import('./vendor/pdf.mjs');GlobalWorkerOptions.workerSrc=new URL('./vendor/pdf.worker.mjs',location.href).href;const task=getDocument({data:bytes.slice(),useWasm:false,isEvalSupported:false});const pdf=await task.promise;try{return (await (await pdf.getPage(1)).getAnnotations()).length;}finally{await task.destroy();}
 },appInfo.book);check(display===0,'New library Notes are rendered as overlays, without duplicating PDF objects');
 // Use the real shared composer module with the real service; DOM events exercise
 // debounce and IME boundaries without Computer Use or simulated pointer input.
 await pages[0].evaluate(async({documentId,revisionId})=>{
   const {SharedNotesController}=await import('./shared/annotation-store.js'),{createReaderNotes}=await import('./shared/reader-notes.js');
   const shell=document.createElement('section');shell.innerHTML='<div id="qa-note-list"></div>';document.body.append(shell);
   const reader={marks:[],color:'#315bdc',encrypted:false,changed(){},draw(){},previewNote(){},container:document.getElementById('document-scroll'),reader:{page:1,views:[{viewport:{width:600,height:800,convertToViewportPoint:(x,y)=>[x,y]},element:document.getElementById('document-scroll')}],async goTo(){}},get ideas(){return this.marks;}};
   const controller=new SharedNotesController(reader,qaAdapter.notesStore);reader.sharedNotes=controller;await controller.load(documentId,revisionId);globalThis.qaNotes=controller;
   // Existing workspace composer IDs must not shadow this focused fixture.
   document.getElementById('note-composer')?.remove();document.getElementById('selection-note')?.remove();
   globalThis.qaComposer=createReaderNotes({getReader:()=>reader,container:document.getElementById('qa-note-list'),shell,toast:message=>{globalThis.qaNoteError=message;}});
   qaComposer.compose({type:'note',point:[100,200],page:1,color:'#315bdc'});
   const input=document.getElementById('note-text');input.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));input.value='输入法尚未确认';input.dispatchEvent(new InputEvent('input',{bubbles:true,isComposing:true}));
 },{documentId,revisionId});
 await pause(500);check(await pages[0].evaluate(()=>[...qaNotes.records.values()].every(n=>n.comment!=='输入法尚未确认')),'Unconfirmed IME input does not enter the library');
 await pages[0].evaluate(()=>{const input=document.getElementById('note-text');input.value='自动保存中文 😀';input.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true}));});
 await pages[0].waitForFunction(()=>[...qaNotes.records.values()].some(n=>n.comment==='自动保存中文 😀'),{},{timeout:10000});check(true,'Confirmed Chinese comment automatically commits without Save');
 const same=await pages[1].evaluate(async documentId=>(await qaAdapter.notesStore.list(documentId)).some(n=>n.comment==='自动保存中文 😀'),documentId);check(same,'The second browser receives the automatically saved comment');
 async function waitSaved(){for(let i=0;i<150;i++){const status=await pages[1].evaluate(id=>qaAdapter.notesStore.status(id),documentId);if(status.state==='saved')return status;if(status.state==='blocked')throw new Error(JSON.stringify(status));await pause(100);}throw new Error('Automatic PDF save did not complete');}
 async function originalNotes(){const bytes=await readFile(path.join(data,'pdfs','long-document.pdf'));return pages[1].evaluate(async values=>{const {getDocument}=await import('./vendor/pdf.mjs');const task=getDocument({data:Uint8Array.from(values),useWasm:false,isEvalSupported:false}),pdf=await task.promise;try{const notes=[];for(let page=1;page<=2;page++)notes.push(...(await (await pdf.getPage(page)).getAnnotations()).map(n=>n.contentsObj?.str));return notes;}finally{await task.destroy();}},Array.from(bytes));}
 if(automatic){await waitSaved();check((await originalNotes()).includes('自动保存中文 😀'),'Automatic writeback persists confirmed IME text in the actual original PDF');check(JSON.stringify(await appPage.evaluate(()=>({page:document.getElementById('page-number').value,zoom:document.getElementById('zoom-select').value})))===JSON.stringify(readingState),'Background PDF completion preserves App page and zoom');check(await pages[0].evaluate(()=>document.getElementById('note-text').value==='自动保存中文 😀'),'Background save preserves the active comment input');}
 const cdp=await browser.newCDPSession(pages[0]);await cdp.send('ServiceWorker.enable');await cdp.send('ServiceWorker.stopAllWorkers');await pause(200);
 const reloaded=await pages[1].evaluate(async documentId=>{await qaAdapter.commands.connect();return qaAdapter.notesStore.list(documentId);},documentId);check(reloaded.some(n=>n.id===created.id),'Notes survive an actual extension worker restart');
 closeApp();for(let i=0;i<100&&!appExited;i++)await pause(100);check(appExited,'The test App closes normally');
 const afterClose=await pages[1].evaluate(async({documentId,revisionId})=>qaAdapter.notesStore.create(documentId,revisionId,{id:crypto.randomUUID(),page:2,type:'note',point:[40,50],comment:'App closed',color:'#315bdc'}),{documentId,revisionId});check(afterClose.version===1,'Browser continues to save Notes after the App closes');
 if(automatic){const status=await waitSaved();check((await originalNotes()).includes('App closed'),'Daemon writes the original after the App has closed');results.writeback=status;}
 results.checks=checks;results.passed=true;results.libraryId=appInfo.status.libraryId;results.exported=exported;await writeFile(path.join(root,'notes-result.json'),JSON.stringify(results,null,2));console.log(JSON.stringify({passed:true,checks,evidence:path.join(root,'notes-result.json')}));
}catch(error){results.passed=false;results.checks=checks;results.error=error.stack;await writeFile(path.join(root,'notes-result.json'),JSON.stringify(results,null,2));throw error;}
finally{
 if(desktop&&!appExited){closeApp();for(let i=0;i<100&&!appExited;i++)await pause(100);}
 await webview?.close().catch(()=>{});await browser?.close();execFileSync(service,['--unregister-native'],{windowsHide:true,stdio:'pipe'});if(existsSync(path.join(data,'library.manifest.json')))execFileSync(service,['--command','stop','--data-dir',data],{windowsHide:true,stdio:'pipe'});
}
