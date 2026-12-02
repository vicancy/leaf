import { NativeBridge } from './native-bridge.js';
import { SharedBookmarkStore } from '../shared/bookmark-store.js';
import { SharedCommandClient } from '../shared/command-client.js';
import { SharedLibraryStore, SharedReadingState } from '../shared/library-store.js';
import { useSharedNameKeys } from '../shared/name-key.js';
import { WebReader } from '../shared/web-reader.js';
import { importBookmarkSnapshot, appendImportItems } from '../shared/bookmark-import.js';
import { storedFile } from '../shared/browser-library.js';
import { SharedAnnotationStore } from '../shared/annotation-store.js';

const hex=bytes=>Array.from(new Uint8Array(bytes),b=>b.toString(16).padStart(2,'0')).join('').toUpperCase();
class SharedReader extends WebReader {
  async open(bytes,marks,page){await super.open(bytes,[],page);if(this.sharedNotes)this.existing=[];else{this.encrypted=true;this.readOnlyReason='Bookmarks are shared. Edit PDF annotations in the desktop app.';}}
}
export class SharedLibraryAdapter {
  kind='extension';Reader=SharedReader;
  constructor(){this.bridge=new NativeBridge();this.revisions=new Map();}
  async init(){
    const welcome=await this.bridge.connect();this.commands=new SharedCommandClient({bridge:this.bridge,storage:localStorage,key:'leaf-client-'+welcome.libraryId});await this.commands.connect();this.bookmarkStore=new SharedBookmarkStore({commands:this.commands,revision:id=>this.revisions.get(id)?.revisionId});
    this.capabilities={sharedLibrary:['Library','NotesExport','NotesWriteback'].includes(welcome.profile),sharedNotes:['NotesExport','NotesWriteback'].includes(welcome.profile),automaticPdf:welcome.profile==='NotesWriteback'};
    if(this.capabilities.sharedNotes)this.notesStore=new SharedAnnotationStore(this.commands);
    if(this.capabilities.sharedLibrary){
      useSharedNameKeys();
      this.getBook=id=>this.bridge.call('library.book',{documentId:id});
      this.libraryStore=new SharedLibraryStore(this.commands);this.reading=new SharedReadingState(this.bridge,{onError:error=>this.onStatus?.(error.message)});this.reading.bind();
      const previous=this.bridge.onEvent;this.bridge.onEvent=message=>{previous?.(message);if(message.event==='shared-library-changed')this.onChange?.();if(message.event==='disconnected')this.reading.disconnect();};
    }
    this.library=await this.query({});document.body.classList.add('shared-bookmarks-host');
  }
  query({query='',scope='all',folder='',shelf='',sort='recent',limit=200,offset=0,filters=[]}){return this.bridge.call('library.list',{query,scope,folder,shelf,sort,limit,offset,filters});}
  async open(book){
    await this.endReading();
    const opened=await this.bridge.call('document.open',{documentId:book.id});this.notesReadOnlyReason=opened.notesReadOnlyReason;this.session=opened.sessionId;this.revisions.set(book.id,opened.revision);
    const transferStarted=performance.now(),revision=opened.revision,bytes=new Uint8Array(revision.byteLength),step=184320;
    try{
      let nextOffset=0;await Promise.all(Array.from({length:4},async()=>{while(nextOffset<bytes.length){
        const offset=nextOffset;nextOffset+=step;
        const chunk=await this.bridge.call('document.read',{sessionId:opened.sessionId,revisionId:revision.revisionId,offset,length:step});const binary=atob(chunk.data),data=new Uint8Array(binary.length);for(let i=0;i<binary.length;i++)data[i]=binary.charCodeAt(i);
        if(chunk.revisionId!==revision.revisionId||chunk.offset!==offset||data.length!==Math.min(step,bytes.length-offset)||hex(await crypto.subtle.digest('SHA-256',data))!==chunk.sha256)throw new Error('The PDF content failed verification.');bytes.set(data,offset);await this.bridge.call('stream.ack',{sessionId:opened.sessionId,revisionId:revision.revisionId,nextOffset:offset+data.length});
      }}));
      if(hex(await crypto.subtle.digest('SHA-256',bytes))!==revision.sha256)throw new Error('The complete PDF content failed verification.');this.lastTransfer={bytes:bytes.length,elapsedMs:performance.now()-transferStarted};await this.reading?.open(book,revision.revisionId);return bytes;
    }catch(error){await this.bridge.call('session.close',{sessionId:opened.sessionId}).catch(()=>{});throw error;}
  }
  draft(){return [];}
  saveDraft(){return Promise.resolve();}
  progress(book){return this.reading?.update(book)??Promise.resolve();}
  endReading(){
    if(this.ending)return this.ending;
    const sessionId=this.session;this.session=null;
    return this.ending=(async()=>{try{await this.reading?.close();}finally{if(sessionId)await this.bridge.call('session.close',{sessionId});}})().finally(()=>{this.ending=null;});
  }
  async commit(next,before=this.library){if(!this.libraryStore)throw new Error('Edit tags, shelves and reading progress in the desktop app.');this.library=await this.libraryStore.commit(before,next);}
  ready(){this.onStatus?.(this.libraryStore?'Shared library · Bookmarks, metadata and reading position sync between readers.':'Shared library · Bookmarks sync between readers.');}
  async settings(){
    document.getElementById('shared-library-settings')?.remove();const dialog=document.createElement('dialog');dialog.id='shared-library-settings';dialog.setAttribute('aria-label','Shared library');
    dialog.innerHTML='<h2>Shared library</h2><p>Shared bookmarks are available in both readers. Enable the shared library profile to sync metadata and reading position. Shared Notes automatically save to Leaf. Original PDF saving depends on the library profile.</p><label>Import<select id="import-entity"><option value="bookmarks">Bookmarks</option><option value="library">Metadata, tags, shelves and reading position</option><option value="notes">Notes and draft annotations</option></select></label><label>Browser book<select id="import-source"></select></label><label>Link to this shared book<select id="import-target"></select></label><p>Choose the matching book explicitly. Leaf verifies that both PDFs have identical content.</p><p id="import-status" role="status"></p><div id="import-review"></div><div class="dialog-actions"><button id="preview-bookmarks" class="quiet-button">Preview import</button><button id="import-bookmarks" class="quiet-button" disabled>Stage reviewed import</button><button id="review-imports" class="quiet-button">Review imports</button><button id="local-library" class="quiet-button">Local browser library</button><button id="shared-done" class="primary-button">Done</button></div>';
    const local=JSON.parse(localStorage.getItem('leaf-library-v1')??'{"books":[]}'),$=id=>dialog.querySelector('#'+id);
    for(const [id,books]of [['import-source',local.books??[]],['import-target',this.library.books]])for(const book of books){const option=document.createElement('option');option.value=book.id;option.textContent=book.title||book.filename;$(id).append(option);}
    if(!this.notesStore)$('import-entity').querySelector('option[value="notes"]').remove();if(!this.libraryStore)$('import-entity').disabled=true;let prepared=null;
    const showReview=async(offset=0)=>{const rows=await this.bridge.call('migration.review',{offset});if(offset===0)$('import-review').replaceChildren();appendImportItems($('import-review'),rows,this.bridge,()=>showReview(),this.commands);if(rows.length){const more=document.createElement('button');more.textContent='Load more import items';more.className='quiet-button';more.onclick=async()=>{more.remove();await showReview(offset+rows.length);};$('import-review').append(more);}else $('import-status').textContent=offset?'End of import report.':'No imports need review.';};
    $('review-imports').onclick=()=>showReview().catch(error=>$('import-status').textContent=error.message);
    for(const id of ['import-source','import-target','import-entity'])$(id).onchange=()=>{prepared=null;$('import-bookmarks').disabled=true;};
    $('preview-bookmarks').onclick=async()=>{
      const control=$('preview-bookmarks');control.disabled=true;$('import-bookmarks').disabled=true;prepared=null;
      try{
        const legacy=$('import-source').value,target=$('import-target').value;if(!legacy||!target)throw new Error('Choose a browser book and a shared book.');
        let baseNamespace=localStorage.getItem('leaf-browser-namespace');if(!baseNamespace){baseNamespace=crypto.randomUUID();localStorage.setItem('leaf-browser-namespace',baseNamespace);}
        const legacyId=hex(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(legacy))),rawJson=$('import-entity').value==='notes'?(localStorage.getItem('leaf-draft-'+legacy)??'[]'):$('import-entity').value==='library'?JSON.stringify((()=>{const b=local.books.find(x=>x.id===legacy);return {title:b.title,tags:local.version===2?(b.tags??[]).map(id=>local.tags?.find(t=>t.id===id)?.name).filter(Boolean):b.tags??[],shelves:(b.shelves??[]).map(id=>local.shelves?.find(s=>s.id===id)?.name).filter(Boolean),favorite:!!b.favorite,finished:!!b.finished,page:b.page||1,lastOpened:b.lastOpened||0};})()):localStorage.getItem('leaf-bookmarks-'+legacy)??'[]',namespace=baseNamespace+':'+hex(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(rawJson)));
        const file=await storedFile(legacy);if(file){const bytes=await file.arrayBuffer();await this.bridge.call('document.associate',{namespace,legacyId,documentId:target,sha256:hex(await crypto.subtle.digest('SHA-256',bytes)),byteLength:bytes.byteLength});}
        const result=await importBookmarkSnapshot(this.bridge,namespace,legacyId,rawJson,true,$('import-entity').value);prepared={namespace,legacyId,rawJson,legacy,entity:$('import-entity').value};
        $('import-status').textContent=`Preview: ${result.imported} importable; ${result.unresolved} need review. No shared values have changed.`;$('import-bookmarks').disabled=false;
      }catch(error){$('import-status').textContent=error.message;}finally{control.disabled=false;}
    };
    $('import-bookmarks').onclick=async()=>{
      const control=$('import-bookmarks');control.disabled=true;
      try{
        if(!prepared)throw new Error('Preview this source first.');const {namespace,legacyId,rawJson,legacy,entity}=prepared;
        if(entity==='library'&&JSON.stringify(JSON.parse(localStorage.getItem('leaf-library-v1')??'{}'))!==JSON.stringify(local))throw new Error('The browser library changed. Reopen Settings and preview it again.');
        if(entity==='notes'&&rawJson!==(localStorage.getItem('leaf-draft-'+legacy)??'[]'))throw new Error('The browser draft changed after preview. Preview the new source before importing.');
        if(entity==='bookmarks'&&rawJson!==(localStorage.getItem('leaf-bookmarks-'+legacy)??'[]'))throw new Error('The browser bookmarks changed after preview. Preview the new source before importing.');
        const result=await importBookmarkSnapshot(this.bridge,namespace,legacyId,rawJson,false,entity);if(result.documentId)localStorage.setItem((entity==='notes'?'leaf-shared-notes:':entity==='library'?'leaf-shared-metadata:':'leaf-shared-bookmarks:')+legacy,result.documentId);
        await showReview();$('import-status').textContent=`Imported ${result.imported}; ${result.unresolved} items need review. Original browser data is retained.`;
      }catch(error){$('import-status').textContent=error.message;control.disabled=false;}
    };
    $('local-library').onclick=()=>{localStorage.setItem('leaf-library-mode','local');location.href='index.html';};$('shared-done').onclick=()=>dialog.close();dialog.onclose=()=>dialog.remove();document.body.append(dialog);dialog.showModal();
  }
}
