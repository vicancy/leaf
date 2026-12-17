// Narrow WebView2 resource/bridge measurements; no mouse, keyboard or visual assertions.
import {chromium} from 'playwright';
import {spawn,execFileSync} from 'node:child_process';
import {createServer} from 'node:net';
import {readFile,writeFile} from 'node:fs/promises';
import path from 'node:path';
import assert from 'node:assert/strict';

const data=path.resolve(process.argv[2]),exe=path.resolve(process.argv[3]);
const output=path.join(data,'app-render-baseline.json');
const results=[];
const pause=ms=>new Promise(r=>setTimeout(r,ms));
{
 const listener=createServer();await new Promise(r=>listener.listen(0,'127.0.0.1',r));const port=listener.address().port;await new Promise(r=>listener.close(r));
 const app=spawn(exe,['--dev','--data-dir',data,'--scan-root',path.join(data,'pdfs'),path.join(data,'pdfs','long-document.pdf')],{windowsHide:true,stdio:'ignore',env:{...process.env,LEAF_PERFORMANCE_PROBE:'1',WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:`--remote-debugging-port=${port}`}});
 let exited=false;const exit=new Promise(r=>app.once('exit',code=>{exited=true;r(code);}));
 let browser;
 try{
  for(let i=0;i<100;i++){
   if(exited)throw new Error('App exited before its WebView2 endpoint became available');
   try{browser=await chromium.connectOverCDP(`http://127.0.0.1:${port}`,{timeout:300});break;}catch{await pause(100);}
  }
  assert(browser,'WebView2 endpoint missing');let page;
  for(let i=0;i<100;i++){page=browser.contexts().flatMap(c=>c.pages()).find(p=>p.url().startsWith('https://leaf.local/'));if(page)break;await pause(100);}
  assert(page,'Leaf document missing');await page.waitForFunction(()=>document.querySelector('.pdf-page[data-ready="true"]'),{},{timeout:35000});
  await pause(500);
  const measurements=await page.evaluate(async()=>{
   let id=-10000;
   const call=(method,params={})=>new Promise((resolve,reject)=>{
    const current=id--,handler=e=>{if(e.data.id!==current)return;chrome.webview.removeEventListener('message',handler);e.data.ok?resolve(e.data.value):reject(new Error(e.data.error));};
    chrome.webview.addEventListener('message',handler);chrome.webview.postMessage({id:current,method,params});
   });
   const metrics={};
   const measure=async(name,action,count=40)=>{await action();const samples=[];for(let i=0;i<count;i++){const start=performance.now();await action();samples.push(performance.now()-start);}const sorted=[...samples].sort((a,b)=>a-b);metrics[name]={samplesMs:samples,medianMs:sorted[Math.floor(count/2)],p95Ms:sorted[Math.ceil(count*.95)-1]};};
   const entry=performance.getEntriesByType('resource').find(e=>e.name.includes('/render/'));if(!entry)throw new Error('No rendered page URL');const session=new URL(entry.name).pathname.split('/')[2];let number=0;
   await measure('pageFetchAndDecode800',async()=>{const response=await fetch(`/render/${session}/${number++%160+1}/800`);if(!response.ok)throw new Error('Render failed');const bitmap=await createImageBitmap(await response.blob());if(bitmap.width!==800)throw new Error('Wrong render width');bitmap.close();});
   await measure('libraryPage200',()=>call('library.search',{}));
   return metrics;
  });
  results.push({exe,pid:app.pid,measurements});
 }finally{
  if(!exited){execFileSync('powershell.exe',['-NoProfile','-Command',`$p=Get-Process -Id ${app.pid}; if(-not $p.CloseMainWindow()){throw 'App did not accept normal close'}`],{windowsHide:true,stdio:'pipe'});await Promise.race([exit,pause(15000).then(()=>{throw new Error('App did not close normally');})]);}
  await browser?.close().catch(()=>{});
  execFileSync(path.join(path.dirname(exe),'daemon','Leaf.Service.exe'),['--command','stop','--data-dir',data],{windowsHide:true,stdio:'pipe'});
 }
}
await writeFile(output,JSON.stringify({scope:'Isolated current library and PDF, WebView2 resource fetch/decode and message bridge.',results},null,2));
console.log(output);
