import { readLibrary } from './library-model.js';
import { ensureTagCatalog } from './library-management.js';
import { acceptsPdfStream, openLibrarySource, sourceFromReaderUrl, pdfFilename, validateSource } from '../auto-open.js';
import { showBrowserSettings } from './host-settings.js';
import { readStoredBookmarks, writeStoredBookmarks } from '../bookmarks.js';

export const libraryKey='leaf-library-v1';
const empty={version:2,revision:0,tags:[],shelves:[],books:[]};
export async function storedFile(id,value) {
  const db=await new Promise((resolve,reject)=>{const request=indexedDB.open('leaf-library-files',1);request.onupgradeneeded=()=>request.result.createObjectStore('files');request.onsuccess=()=>resolve(request.result);request.onerror=()=>reject(request.error);});
  try{return await new Promise((resolve,reject)=>{const tx=db.transaction('files',value===undefined?'readonly':'readwrite'),request=value===undefined?tx.objectStore('files').get(id):tx.objectStore('files').put(value,id);tx.oncomplete=()=>resolve(request.result);tx.onerror=()=>reject(tx.error);tx.onabort=()=>reject(tx.error||new Error('File storage was interrupted.'));});}finally{db.close();}
}
const digest=async file=>Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',await file.arrayBuffer())),b=>b.toString(16).padStart(2,'0')).join('');
export class BrowserAdapter {
  kind='extension';
  constructor(){
    this.library=ensureTagCatalog(readLibrary(localStorage,libraryKey,empty));
    if('showOpenFilePicker'in window)this.pick=async()=>{
      try{const [handle]=await showOpenFilePicker({types:[{description:'PDF documents',accept:{'application/pdf':['.pdf']}}],multiple:false});return this.import(await handle.getFile(),null,handle);}
      catch(error){if(error.name!=='AbortError')throw error;return null;}
    };
  }
  async init(){
    window.addEventListener('storage',event=>{if(event.key===libraryKey){this.library=ensureTagCatalog(readLibrary(localStorage,libraryKey,empty));this.onChange?.();}});
    if(location.search==='?stream'){
      const stream=await chrome.mimeHandler.getStreamInfo();
      this.fallbackToBrowser=()=>chrome.mimeHandler.abortAndFallbackToNativeHandler();
      if(!await acceptsPdfStream(chrome,stream)){await this.fallbackToBrowser();return false;}
      this.stream=stream;
      // Never show a library or a different file under the PDF's original URL.
      this.openLibrary=book=>chrome.tabs.create({url:chrome.runtime.getURL('index.html')+(book?'#file='+encodeURIComponent(book.id):'')});
    }
    const source=this.sourceUrl=this.stream?.originalUrl??sourceFromReaderUrl(location.href);
    if(!source){
      if(location.hash.startsWith('#file=')){
        const id=decodeURIComponent(location.hash.slice(6));
        this.initialBook=this.library.books.find(book=>book.id===id&&!book.sourceUrl);
        history.replaceState(null,'',location.pathname);
      }
      return;
    }
    try{
      // A handler stream is one-shot. Never replay the original request.
      const response=this.stream?await fetch(this.stream.streamUrl):await fetch(validateSource(source),{credentials:'include'});
      if(!response.ok&&!(source.startsWith('file:')&&response.status===0))throw new Error(`PDF request failed (${response.status}).`);
      const bytes=new Uint8Array(await response.arrayBuffer());
      if(!new TextDecoder('latin1').decode(bytes.subarray(0,1024)).includes('%PDF-'))throw new Error('This address did not return a PDF.');
      const headers=this.stream?new Headers(this.stream.responseHeaders):response.headers;
      const name=pdfFilename(source,headers.get('Content-Disposition'));
      this.initialBook=await this.import(new File([bytes],name,{type:'application/pdf'}),source);
    }catch(error){
      if(this.stream){await this.fallbackToBrowser();return false;}
      this.initialError=error.message+' Download the PDF or check site/file access in Settings.';
    }
  }
  async setTabTitle(title){
    if(!this.stream)return;
    // The browser owns the outer PDF document. Only update its title while
    // the tab still shows this exact PDF, never after navigating elsewhere.
    try{
      await chrome.scripting.executeScript({target:{tabId:this.stream.tabId},args:[this.sourceUrl,title],
        func:(url,title)=>{if(location.href.split('#')[0]===url.split('#')[0])document.title=title;}});
    }catch{ /* A revoked site permission must not prevent reading or printing. */ }
  }
  ready(){if(this.initialError)this.onStatus?.(this.initialError);}
  openSource(book){return openLibrarySource(globalThis.chrome,book.sourceUrl);}
  async commit(next){
    const revision=this.library.revision||0;
    const perform=()=>{const current=ensureTagCatalog(readLibrary(localStorage,libraryKey,empty));if((current.revision||0)!==revision){this.library=ensureTagCatalog(current);this.onChange?.();throw new Error('The library changed in another tab. Please try again.');}next={...next,books:next.books.map(book=>{const saved=current.books.find(value=>value.id===book.id);return saved?{...book,page:saved.page,pages:saved.pages,lastOpened:saved.lastOpened}:book;}),revision:(current.revision||0)+1};localStorage.setItem(libraryKey,JSON.stringify(next));this.library=next;};
    if(navigator.locks)await navigator.locks.request('leaf-library-write',perform);else perform();
  }
  async import(file,sourceUrl=null,handle=null){
    const hash=await digest(file),sourceId=sourceUrl?'url-'+sourceUrl:`file-${file.name}-${file.size}-${file.lastModified}`;
    const id=sourceId+':sha256:'+hash;
    let book=this.library.books.find(book=>book.id===id);
    // Reopening the same source revision retains its locally saved PDF Notes.
    if(!book||!await storedFile(id))await storedFile(id,file);
    if(handle)await storedFile('handle-'+id,{handle,size:file.size,lastModified:file.lastModified});
    const title=file.name.replace(/\.pdf$/i,'');
    if(!book){book={id,title,filename:file.name,folder:sourceUrl?new URL(sourceUrl).host||'Local files':'Opened files',source:'local',sourceUrl,tags:[],shelves:[],cover:'sand',page:1,pages:0,favorite:false,finished:false,added:Date.now(),lastOpened:0};await this.commit({...this.library,books:[...this.library.books,book]});}
    else if(sourceUrl&&book.filename===pdfFilename(sourceUrl)&&file.name!==book.filename){
      // Existing URL imports may predate server-provided filenames.
      if(book.title===book.filename.replace(/\.pdf$/i,''))book.title=title;
      book.filename=file.name;
      await this.commit(this.library);
    }
    return book;
  }
  async open(book){const file=await storedFile(book.id);if(!file)throw new Error('This PDF is no longer stored here. Open the file again.');return new Uint8Array(await file.arrayBuffer());}
  draft(id){try{const value=JSON.parse(localStorage.getItem('leaf-draft-'+id));return Array.isArray(value)?value:[];}catch{return [];}}
  saveDraft(id,marks){localStorage.setItem('leaf-draft-'+id,JSON.stringify(marks));}
  bookmarks(id){return readStoredBookmarks(localStorage,'leaf-bookmarks-'+id);}
  saveBookmarks(id,items){writeStoredBookmarks(localStorage,'leaf-bookmarks-'+id,items);}
  async progress(book){if(!book)return;const position={page:book.page,pages:book.pages,lastOpened:book.lastOpened};const perform=()=>{const current=ensureTagCatalog(readLibrary(localStorage,libraryKey,empty)),next={...current,books:current.books.map(value=>value.id===book.id?{...value,...position}:value)};localStorage.setItem(libraryKey,JSON.stringify(next));this.library=next;};if(navigator.locks)await navigator.locks.request('leaf-library-write',perform);else perform();}
  settings(){return showBrowserSettings();}
  async openInBrowser(){if(!this.sourceUrl)return;const result=await chrome.runtime.sendMessage({type:'open-native',source:this.sourceUrl});if(!result?.ok)throw new Error(result?.error||'Could not open the browser reader.');}
  async saveOriginal(book,reader){
    if(!('showSaveFilePicker'in window))throw new Error('Use Save copy to download this PDF in your browser.');
    const saved=await storedFile('handle-'+book.id);
    let handle=saved?.handle;
    if(handle&&(await handle.queryPermission({mode:'readwrite'}))!=='granted'&&(await handle.requestPermission({mode:'readwrite'}))!=='granted')throw new Error('Write access was not granted. Use Save copy instead.');
    if(!handle)handle=await showSaveFilePicker({suggestedName:book.filename,types:[{description:'PDF documents',accept:{'application/pdf':['.pdf']}}]});
    if(saved){const current=await handle.getFile();if(current.size!==saved.size||current.lastModified!==saved.lastModified)throw new Error('This file changed outside Leaf. Save a copy to keep both versions.');}
    const bytes=await reader.export(),stream=await handle.createWritable();
    try{await stream.write(bytes);await stream.close();}catch(error){await stream.abort().catch(()=>{});throw error;}
    const file=await handle.getFile();
    await storedFile(book.id,file);await storedFile('handle-'+book.id,{handle,size:file.size,lastModified:file.lastModified});
    const page=reader.reader.page,fit=reader.reader.fit,scale=reader.reader.scale;
    await reader.open(bytes,[],page);reader.reader.setFit(fit,scale);await this.saveDraft(book.id,[]);
  }
}
