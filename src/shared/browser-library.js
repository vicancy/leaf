import { readLibrary } from './library-model.js';
import { ensureTagCatalog } from './library-management.js';
import { sourceFromReaderUrl, pdfFilename, validateSource } from '../auto-open.js';
import { showBrowserSettings } from './host-settings.js';
import { readStoredBookmarks, writeStoredBookmarks } from '../bookmarks.js';

export const libraryKey='leaf-library-v1';
const empty={version:2,revision:0,tags:[],shelves:[],books:[]};
export async function storedFile(id,value) {
  const db=await new Promise((resolve,reject)=>{const request=indexedDB.open('leaf-library-files',1);request.onupgradeneeded=()=>request.result.createObjectStore('files');request.onsuccess=()=>resolve(request.result);request.onerror=()=>reject(request.error);});
  try{return await new Promise((resolve,reject)=>{const tx=db.transaction('files',value===undefined?'readonly':'readwrite'),request=value===undefined?tx.objectStore('files').get(id):tx.objectStore('files').put(value,id);tx.oncomplete=()=>resolve(request.result);tx.onerror=()=>reject(tx.error);tx.onabort=()=>reject(tx.error||new Error('File storage was interrupted.'));});}finally{db.close();}
}
const digest=async file=>Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',await file.arrayBuffer())),b=>b.toString(16).padStart(2,'0')).join('');
async function originalDigest(id){
  const saved=await storedFile('source-'+id);if(saved)return saved.sha256;
  const file=await storedFile(id);if(!file)return;
  const sha256=await digest(file);
  // Keep source identity separate from cached PDF bytes, which Notes can change.
  await storedFile('source-'+id,{sha256});return sha256;
}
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
    const source=sourceFromReaderUrl(location.href);this.sourceUrl=source;
    if(source){
      try{const response=await fetch(validateSource(source),{credentials:'include'});if(!response.ok&&!(source.startsWith('file:')&&response.status===0))throw new Error(`PDF request failed (${response.status}).`);const bytes=new Uint8Array(await response.arrayBuffer());if(!new TextDecoder('latin1').decode(bytes.subarray(0,1024)).includes('%PDF-'))throw new Error('This address did not return a PDF.');this.initialBook=await this.import(new File([bytes],pdfFilename(source),{type:'application/pdf'}),source);}
      catch(error){this.initialError=error.message+' Download the PDF or check site/file access in Settings.';}
    }
  }
  ready(){if(this.initialError)this.onStatus?.(this.initialError);}
  async commit(next){
    for(const old of this.library.books)if(localStorage.getItem('leaf-shared-metadata:'+old.id)){
      const current=next.books.find(b=>b.id===old.id);const fields=(b,library)=>b&&[b.title,b.tags.map(id=>library.tags.find(tag=>tag.id===id)?.name),b.shelves,b.favorite,b.finished];
      if(JSON.stringify(fields(old,this.library))!==JSON.stringify(fields(current,next)))throw new Error('This metadata is managed by the shared library. Open Shared library to edit it.');
    }
    const revision=this.library.revision||0;
    const perform=()=>{const current=ensureTagCatalog(readLibrary(localStorage,libraryKey,empty));if((current.revision||0)!==revision){this.library=ensureTagCatalog(current);this.onChange?.();throw new Error('The library changed in another tab. Please try again.');}next={...next,books:next.books.map(book=>{const saved=current.books.find(value=>value.id===book.id);return saved?{...book,page:saved.page,pages:saved.pages,lastOpened:saved.lastOpened}:book;}),revision:(current.revision||0)+1};localStorage.setItem(libraryKey,JSON.stringify(next));this.library=next;};
    if(navigator.locks)await navigator.locks.request('leaf-library-write',perform);else perform();
  }
  async import(file,sourceUrl=null,handle=null){
    const hash=await digest(file),legacyId=sourceUrl?'url-'+sourceUrl:`file-${file.name}-${file.size}-${file.lastModified}`;
    let id=legacyId+':sha256:'+hash;
    // Legacy identities use the original source fingerprint even after saving
    // annotations. Other source revisions retain their own drafts and bookmarks.
    if(this.library.books.some(book=>book.id===legacyId)){
      if(await originalDigest(legacyId)===hash)id=legacyId;
    }
    let book=this.library.books.find(book=>book.id===id);
    // Reopening the same source revision retains its locally saved PDF Notes.
    if(!book||!await storedFile(id))await storedFile(id,file);
    if(handle)await storedFile('handle-'+id,{handle,size:file.size,lastModified:file.lastModified});
    if(!book){book={id,title:file.name.replace(/\.pdf$/i,''),filename:file.name,folder:sourceUrl?new URL(sourceUrl).host||'Local files':'Opened files',source:'local',sourceUrl,tags:[],shelves:[],cover:'sand',page:1,pages:0,favorite:false,finished:false,added:Date.now(),lastOpened:0};await this.commit({...this.library,books:[...this.library.books,book]});}
    return book;
  }
  async open(book){const file=await storedFile(book.id);if(!file)throw new Error('This PDF is no longer stored here. Open the file again.');return new Uint8Array(await file.arrayBuffer());}
  draft(id){try{const value=JSON.parse(localStorage.getItem('leaf-draft-'+id));return Array.isArray(value)?value:[];}catch{return [];}}
  saveDraft(id,marks){if(localStorage.getItem('leaf-shared-notes:'+id))throw new Error('These Notes are managed by the shared library. Open Shared library to edit them.');localStorage.setItem('leaf-draft-'+id,JSON.stringify(marks));}
  notesManaged(id){return !!localStorage.getItem('leaf-shared-notes:'+id);}
  bookmarks(id){return readStoredBookmarks(localStorage,'leaf-bookmarks-'+id);}
  saveBookmarks(id,items){if(localStorage.getItem('leaf-shared-bookmarks:'+id))throw new Error('These bookmarks are managed by the shared library. Open Shared library to edit them.');writeStoredBookmarks(localStorage,'leaf-bookmarks-'+id,items);}
  async progress(book){if(!book||localStorage.getItem('leaf-shared-metadata:'+book.id))return;const position={page:book.page,pages:book.pages,lastOpened:book.lastOpened};const perform=()=>{const current=ensureTagCatalog(readLibrary(localStorage,libraryKey,empty)),next={...current,books:current.books.map(value=>value.id===book.id?{...value,...position}:value)};localStorage.setItem(libraryKey,JSON.stringify(next));this.library=next;};if(navigator.locks)await navigator.locks.request('leaf-library-write',perform);else perform();}
  settings(){return showBrowserSettings();}
  async openInBrowser(){if(!this.sourceUrl)return;const result=await chrome.runtime.sendMessage({type:'open-native',source:this.sourceUrl});if(!result?.ok)throw new Error(result?.error||'Could not open the browser reader.');}
  async saveOriginal(book,reader){
    if(this.notesManaged(book.id))throw new Error('This PDF uses shared Notes. Open Shared library to save its original.');
    if(!('showSaveFilePicker'in window))throw new Error('Use Save copy to download this PDF in your browser.');
    const saved=await storedFile('handle-'+book.id);
    let handle=saved?.handle;
    if(handle&&(await handle.queryPermission({mode:'readwrite'}))!=='granted'&&(await handle.requestPermission({mode:'readwrite'}))!=='granted')throw new Error('Write access was not granted. Use Save copy instead.');
    if(!handle)handle=await showSaveFilePicker({suggestedName:book.filename,types:[{description:'PDF documents',accept:{'application/pdf':['.pdf']}}]});
    if(saved){const current=await handle.getFile();if(current.size!==saved.size||current.lastModified!==saved.lastModified)throw new Error('This file changed outside Leaf. Save a copy to keep both versions.');}
    // A legacy book may be opened from the library and saved before reimporting.
    await originalDigest(book.id);
    const bytes=await reader.export(),stream=await handle.createWritable();
    try{await stream.write(bytes);await stream.close();}catch(error){await stream.abort().catch(()=>{});throw error;}
    const file=await handle.getFile();
    await storedFile(book.id,file);await storedFile('handle-'+book.id,{handle,size:file.size,lastModified:file.lastModified});
    const page=reader.reader.page,fit=reader.reader.fit,scale=reader.reader.scale;
    await reader.open(bytes,[],page);reader.reader.setFit(fit,scale);await this.saveDraft(book.id,[]);
  }
}
