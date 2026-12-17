import { DesktopBridge } from './bridge.js';
import { NativeReader } from './pdf-reader.js';
import { SharedBookmarkStore } from '../shared/bookmark-store.js';
import { SharedCommandClient } from '../shared/command-client.js';
import { SharedLibraryStore, SharedReadingState } from '../shared/library-store.js';
import { useSharedNameKeys } from '../shared/name-key.js';
import { SharedAnnotationStore } from '../shared/annotation-store.js';
export class Adapter {
  kind='desktop';Reader=NativeReader;
  constructor(){this.revisions=new Map();this.bridge=new DesktopBridge();this.bridge.onEvent=message=>{if(message.event==='changed')this.onChange?.();if(message.event==='status')this.onStatus?.(message.message);if(message.event==='cleanup-progress')this.duplicates?.onProgress?.(message.progress);if(message.event==='development-changed')this.developmentReload?.changed(message.paths);};}
  async init(){
    const bootstrap=await this.bridge.call('library.init');this.library=bootstrap.library;this.initialBook=bootstrap.initialBook;this.capabilities=bootstrap.capabilities??{};document.body.classList.add('desktop-host');
    this.commands=new SharedCommandClient({bridge:this.bridge,storage:localStorage,key:'leaf-shared-client:'+bootstrap.libraryId});
    await this.commands.connect();
    this.bookmarkStore=new SharedBookmarkStore({commands:this.commands,revision:id=>this.revisions.get(id)?.revisionId});
    this.notesStore=new SharedAnnotationStore(this.commands);
    useSharedNameKeys();
    this.getBook=id=>this.bridge.call('library.book',{documentId:id});
    this.libraryStore=new SharedLibraryStore(this.commands);this.reading=new SharedReadingState(this.bridge,{onError:error=>this.onStatus?.(error.message)});this.reading.bind();
    const previous=this.bridge.onEvent;this.bridge.onEvent=message=>{previous?.(message);if(message.event==='shared-library-changed')this.onChange?.();if(message.event==='disconnected')this.reading.disconnect();};
    if(bootstrap.development){
      // Development reload uses the same shared writer as ordinary edits.
      const {readDevelopmentState,createDevelopmentReload}=await import('./development-reload.js');
      this.developmentState=readDevelopmentState(sessionStorage);if(this.developmentState)this.initialBook=this.developmentState.book;
      this.developmentReload=createDevelopmentReload({prepare:()=>this.prepareDevelopmentReload(),isReady:()=>this.canDevelopmentReload?.()??false,status:message=>this.onStatus?.(message)});
    }
    if(this.capabilities.recycleBook)this.recycle=id=>this.bridge.call('library.recycle',{id},0);
    if(this.capabilities.fileIndex)this.fileIndex={
      read:()=>this.bridge.call('settings.read'),scope:scope=>this.bridge.call('settings.scope',{scope}),
      addFolder:excluded=>this.bridge.call('settings.add-folder',{excluded},0),removeFolder:path=>this.bridge.call('settings.remove-folder',{path}),
      enable:()=>this.bridge.call('index.enable',{},0),refresh:()=>this.bridge.call('index.refresh',{},0),
    };
    if(this.capabilities.duplicateCleanup)this.duplicates={
      pickFolder:()=>this.bridge.call('cleanup.pick-folder',{},0),
      scan:()=>this.bridge.call('cleanup.scan',{},0),setFolder:(scanId,groupId,folder)=>this.bridge.call('cleanup.folder',{scanId,groupId,folder}),
      review:(scanId,choices)=>this.bridge.call('cleanup.review',{scanId,choices}),recycle:reviewId=>this.bridge.call('cleanup.recycle',{reviewId},0),cancel:()=>this.bridge.call('cleanup.cancel'),
      sharedCopies:true,
      automaticPdf:!!this.capabilities.automaticPdf,
      scanCopies:includeAnnotated=>this.bridge.call('copies.scan',{includeAnnotated},0),
      reviewCopies:(scanId,choices)=>this.bridge.call('copies.review',{scanId,choices},0),
      linkCopies:(reviewId,conflicts)=>this.bridge.call('copies.apply',{reviewId,conflicts},0),
      copyHistory:()=>this.bridge.call('copies.history',{},0),cancelCopies:()=>this.bridge.call('copies.cancel'),
    };
  }
  query(state){return this.bridge.call('library.search',state);}
  cover(id){return this.bridge.call('library.cover',{id});}
  discovery(action,details={}){return this.commands.command('library.discovery',{action,...details});}
  async commit(next,old=this.library){this.library=await this.libraryStore.commit(old,next);}
  pick(){return this.bridge.call('file.pick',{},0);}
  open(book){return book;}
  progress(book){return this.reading.update(book);}
  beginReading(book,revisionId){return this.reading.open(book,revisionId);}
  endReading(){return this.reading.close();}
  async settings(){if(!this.fileIndex)throw new Error('File indexing is unavailable.');const {showIndexSettings}=await import('../shared/library-maintenance.js');return showIndexSettings(this.fileIndex);}
  async cleanup(){if(!this.duplicates)throw new Error('Duplicate cleanup is unavailable.');const {showDuplicateCleanup}=await import('../shared/library-maintenance.js');return showDuplicateCleanup(this.duplicates);}
  ready(){
    const update=()=>{const bar=document.querySelector('#reading-shell:not([hidden]) .reader-navigation')||document.querySelector('.library-topbar');if(!bar)return;const rects=[...bar.querySelectorAll('button,input,select,summary,a'),...document.querySelectorAll('.library-popover,dialog[open]')].filter(el=>el.getClientRects().length).map(el=>{const r=el.getBoundingClientRect();return {x:r.x,y:r.y,width:r.width,height:r.height};});this.bridge.call('window.regions',{height:bar.getBoundingClientRect().height,rects}).then(result=>{
      if(!Number.isFinite(result?.captionInset)||result.captionInset<0)return;
      const width=result.captionInset+'px';if(document.body.style.getPropertyValue('--caption-buttons-width')===width)return;
      document.body.style.setProperty('--caption-buttons-width',width);schedule();
    }).catch(()=>{});};
    let timer;const schedule=()=>{clearTimeout(timer);timer=setTimeout(update,100);};
    new ResizeObserver(schedule).observe(document.body);new MutationObserver(schedule).observe(document.body,{subtree:true,childList:true,attributes:true,attributeFilter:['hidden','class','open']});document.addEventListener('scroll',schedule,true);schedule();
  }
}
