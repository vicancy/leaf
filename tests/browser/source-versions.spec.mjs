import {test,expect} from '@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve,sep} from 'node:path';
import * as PDFLib from 'pdf-lib';
import {exportAnnotatedPdf,readPdfIdeas} from '../../src/pdf-annotations.js';

const root=resolve(import.meta.dirname,'../../src');
test.beforeEach(async({page})=>{
  await page.route('https://leaf.test/**',async route=>{
    const url=new URL(route.request().url());
    if(url.pathname==='/fixture.html'){await route.fulfill({contentType:'text/html',body:'<!doctype html><title>Storage fixture</title><body></body>'});return;}
    const path=resolve(root,'.'+url.pathname);
    if(!path.startsWith(root+sep)){await route.abort();return;}
    try{await route.fulfill({contentType:'text/javascript',body:await readFile(path)});}catch{await route.fulfill({status:404,body:''});}
  });
});
async function pdf(pages,label){const document=await PDFLib.PDFDocument.create();for(let i=0;i<pages;i++)document.addPage([300,400]).drawText(label+' '+i,{x:20,y:300});return Array.from(await document.save());}

for(const source of ['URL','local file']){
test(`source versions retain original PDF bytes, drafts and bookmarks when a ${source} changes`,async({page})=>{
  const original=await pdf(2,'Original'),changed=await pdf(1,'Replacement');
  const length=Math.max(original.length,changed.length);for(const bytes of [original,changed])while(bytes.length<length)bytes.push(32);
  await page.goto('https://leaf.test/fixture.html');
  const result=await page.evaluate(async({original,changed,source})=>{
    const {BrowserAdapter}=await import('/shared/browser-library.js');
    const url=source==='URL'?'https://source.test/latest.pdf':null,adapter=new BrowserAdapter();
    const file=bytes=>new File([new Uint8Array(bytes)],'latest.pdf',{type:'application/pdf',lastModified:12345});
    const {id:originalId}=await adapter.import(file(original),url);
    adapter.saveDraft(originalId,[{id:'old-note',type:'note',page:2,point:[30,200],color:'#e3b552',comment:'旧版第二页的评论'}]);
    adapter.saveBookmarks(originalId,[{page:2,title:'Old page',note:''}]);
    const same=await adapter.import(file(original),url),replacement=await adapter.import(file(changed),url),again=await adapter.import(file(changed),url);
    return {originalId,same:same.id,replacement:replacement.id,again:again.id,count:adapter.library.books.length,oldBytes:Array.from(await adapter.open(same)),newBytes:Array.from(await adapter.open(replacement)),oldDraft:adapter.draft(originalId),newDraft:adapter.draft(replacement.id),oldBookmarks:adapter.bookmarks(originalId),newBookmarks:adapter.bookmarks(replacement.id)};
  },{original,changed,source});
  expect(result.same).toBe(result.originalId);expect(result.replacement).not.toBe(result.originalId);expect(result.again).toBe(result.replacement);expect(result.count).toBe(2);
  expect(result.oldBytes).toEqual(original);expect(result.newBytes).toEqual(changed);expect(result.oldBookmarks[0].page).toBe(2);expect(result.newBookmarks).toEqual([]);expect(result.newDraft).toEqual([]);
  const oldExport=await exportAnnotatedPdf(new Uint8Array(result.oldBytes),result.oldDraft,PDFLib),newExport=await exportAnnotatedPdf(new Uint8Array(result.newBytes),result.newDraft,PDFLib);
  expect(readPdfIdeas(await PDFLib.PDFDocument.load(oldExport),PDFLib)[0].comment).toBe('旧版第二页的评论');expect(readPdfIdeas(await PDFLib.PDFDocument.load(newExport),PDFLib)).toEqual([]);
});

test(`reopening an unchanged ${source} retains saved Notes and reading state`,async({page})=>{
  const original=await pdf(2,'Original'),changed=await pdf(1,'Replacement'),marks=[{id:'saved-note',type:'note',page:2,point:[30,200],color:'#e3b552',comment:'保留已保存的批注'}];
  const length=Math.max(original.length,changed.length);for(const bytes of [original,changed])while(bytes.length<length)bytes.push(32);
  const saved=Array.from(await exportAnnotatedPdf(new Uint8Array(original),marks,PDFLib));await page.goto('https://leaf.test/fixture.html');
  const result=await page.evaluate(async({original,changed,saved,marks,source})=>{
    const {BrowserAdapter}=await import('/shared/browser-library.js'),adapter=new BrowserAdapter(),url=source==='URL'?'https://source.test/saved.pdf':null;
    const file=bytes=>new File([new Uint8Array(bytes)],'saved.pdf',{type:'application/pdf',lastModified:12345});
    const book=await adapter.import(file(original),url);
    const directory=await navigator.storage.getDirectory(),handle=await directory.getFileHandle('saved.pdf',{create:true});
    window.showSaveFilePicker=async()=>handle;
    adapter.saveDraft(book.id,marks);adapter.saveBookmarks(book.id,[{page:2,title:'Keep bookmark',note:'中文'}]);
    await adapter.saveOriginal(book,{async export(){return new Uint8Array(saved);},async open(){},reader:{page:2,fit:'width',scale:1,setFit(){}}});
    await adapter.progress({...book,page:2,pages:2,lastOpened:200});
    await adapter.commit({...adapter.library,books:adapter.library.books.map(book=>({...book,favorite:true}))});
    const next=new BrowserAdapter(),reopened=await next.import(file(original),url);
    const count=next.library.books.length,replacement=await next.import(file(changed),url);
    return {same:book.id===reopened.id,count,bytes:Array.from(await next.open(reopened)),draft:next.draft(reopened.id),page:reopened.page,favorite:reopened.favorite,bookmarks:next.bookmarks(reopened.id),replacement:{same:replacement.id===reopened.id,page:replacement.page,bookmarks:next.bookmarks(replacement.id),bytes:Array.from(await next.open(replacement))}};
  },{original,changed,saved,marks,source});
  expect(result.same).toBe(true);expect(result.count).toBe(1);expect(result.bytes).toEqual(saved);expect(result.draft).toEqual([]);expect(result.page).toBe(2);expect(result.favorite).toBe(true);
  expect(result.bookmarks).toEqual([{page:2,title:'Keep bookmark',note:'中文'}]);expect(result.replacement).toEqual({same:false,page:1,bookmarks:[],bytes:changed});
  expect(readPdfIdeas(await PDFLib.PDFDocument.load(new Uint8Array(result.bytes)),PDFLib)[0].comment).toBe(marks[0].comment);
});
}

test('source links open the requested PDF while the shared-library preference remains selected',async({page})=>{
  const bytes=await pdf(1,'Requested PDF'),source='https://source.test/report.pdf?token=a%2Bb';
  await page.route('https://source.test/**',route=>route.fulfill({contentType:'application/pdf',headers:{'Access-Control-Allow-Origin':'https://leaf.test','Access-Control-Allow-Credentials':'true'},body:Buffer.from(bytes)}));
  await page.goto('https://leaf.test/fixture.html');await page.evaluate(()=>localStorage.setItem('leaf-library-mode','shared'));
  await page.goto('https://leaf.test/fixture.html?source='+source);
  const result=await page.evaluate(async()=>{
    const {Adapter}=await import('/extension/adapter.js'),adapter=new Adapter();await adapter.init();
    return {kind:Adapter.name,error:adapter.initialError,source:adapter.sourceUrl,book:adapter.initialBook?.filename,bytes:Array.from(await adapter.open(adapter.initialBook)),mode:localStorage.getItem('leaf-library-mode')};
  });
  expect(result).toMatchObject({kind:'BrowserAdapter',source,book:'report.pdf',bytes,mode:'shared'});expect(result.error).toBeUndefined();
});

test('a stream reuses a previously redirected PDF and its notes without refetching the URL',async({page})=>{
  const bytes=await pdf(1,'Original');
  await page.goto('https://leaf.test/fixture.html?stream');
  const result=await page.evaluate(async bytes=>{
    const {BrowserAdapter}=await import('/shared/browser-library.js');
    const old=new BrowserAdapter(),source='https://source.test/uuid.pdf?signature=a%2Bb';
    const file=new File([new Uint8Array(bytes)],'uuid.pdf',{type:'application/pdf'});
    const book=await old.import(file,source);
    old.saveDraft(book.id,[{id:'note'}]);
    localStorage.setItem('leaf-library-mode','shared');
    const streamUrl=URL.createObjectURL(file);
    window.chrome={
      storage:{local:{get:async()=>({autoOpenWeb:true})}},permissions:{contains:async()=>true},
      declarativeNetRequest:{getSessionRules:async()=>[]},
      mimeHandler:{getStreamInfo:async()=>({tabId:4,originalUrl:source,streamUrl,responseHeaders:{'content-disposition':'inline; filename="Report.pdf"'}})},
    };
    const requests=[],fetchStream=window.fetch;
    window.fetch=(url,...args)=>{requests.push(url);return fetchStream(url,...args);};
    const {Adapter}=await import('/extension/adapter.js'),adapter=new Adapter();await adapter.init();
    URL.revokeObjectURL(streamUrl);
    return {oneRequest:requests.length===1&&requests[0]===streamUrl,book:adapter.initialBook.title,count:adapter.library.books.length,draft:adapter.draft(adapter.initialBook.id)};
  },bytes);
  expect(result).toEqual({oneRequest:true,book:'Report',count:1,draft:[{id:'note'}]});
});

test('desktop and extension identities survive a new page session and stay scoped to the library',async({page})=>{
  await page.goto('https://leaf.test/fixture.html');
  const result=await page.evaluate(async()=>{
    const library={version:2,revision:0,books:[],shelves:[],tags:[]};let libraryId='one',registrations=0,receive;
    const register=token=>({token:token||'client-'+(++registrations),writerEpoch:'epoch'});
    globalThis.chrome={webview:{addEventListener:(event,fn)=>receive=fn,postMessage:message=>queueMicrotask(()=>receive({data:{id:message.id,ok:true,value:message.method==='library.init'?{libraryId,library,capabilities:{}}:register(message.params.token)}}))}};
    const {Adapter}=await import('/desktop/adapter.js');const first=new Adapter();await first.init();sessionStorage.clear();const second=new Adapter();await second.init();libraryId='two';const other=new Adapter();await other.init();
    const {SharedLibraryAdapter}=await import('/extension/shared-library.js');
    const extension=async()=>{const value=new SharedLibraryAdapter();value.bridge={async connect(){return {libraryId:'extension-library',profile:'NotesWriteback'};},async call(method,p){return method==='client.open'?register(p.token):library;}};await value.init();return value.commands.client.token;};
    const a=await extension();sessionStorage.clear();const b=await extension();
    return {desktop:[first.commands.client.token,second.commands.client.token,other.commands.client.token],extension:[a,b],registrations};
  });
  expect(result.desktop[0]).toBe(result.desktop[1]);expect(result.desktop[2]).not.toBe(result.desktop[0]);expect(result.extension[0]).toBe(result.extension[1]);expect(result.registrations).toBe(3);
});
