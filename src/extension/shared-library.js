import { NativeBridge } from './native-bridge.js';
import { SharedBookmarkStore } from '../shared/bookmark-store.js';
import { SharedCommandClient } from '../shared/command-client.js';
import { SharedLibraryStore, SharedReadingState } from '../shared/library-store.js';
import { useSharedNameKeys } from '../shared/name-key.js';
import { SharedAnnotationStore } from '../shared/annotation-store.js';

const hex=bytes=>Array.from(new Uint8Array(bytes),b=>b.toString(16).padStart(2,'0')).join('').toUpperCase();
export class SharedLibraryAdapter {
  kind='extension';
  constructor(){this.bridge=new NativeBridge();this.revisions=new Map();}
  async init(){
    const welcome=await this.bridge.connect();this.commands=new SharedCommandClient({bridge:this.bridge,storage:localStorage,key:'leaf-client-'+welcome.libraryId});await this.commands.connect();this.bookmarkStore=new SharedBookmarkStore({commands:this.commands,revision:id=>this.revisions.get(id)?.revisionId});
    this.notesStore=new SharedAnnotationStore(this.commands);
    useSharedNameKeys();
    this.getBook=id=>this.bridge.call('library.book',{documentId:id});
    this.libraryStore=new SharedLibraryStore(this.commands);this.reading=new SharedReadingState(this.bridge,{onError:error=>this.onStatus?.(error.message)});this.reading.bind();
    const previous=this.bridge.onEvent;this.bridge.onEvent=message=>{previous?.(message);if(message.event==='shared-library-changed')this.onChange?.();if(message.event==='disconnected')this.reading.disconnect();};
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
  progress(book){return this.reading.update(book);}
  endReading(){
    if(this.ending)return this.ending;
    const sessionId=this.session;this.session=null;
    return this.ending=(async()=>{try{await this.reading.close();}finally{if(sessionId)await this.bridge.call('session.close',{sessionId});}})().finally(()=>{this.ending=null;});
  }
  async commit(next,before=this.library){this.library=await this.libraryStore.commit(before,next);}
  ready(){this.onStatus?.('Shared library · Bookmarks, notes, metadata and reading position sync between readers.');}
  async settings(){
    document.getElementById('shared-library-settings')?.remove();const dialog=document.createElement('dialog');dialog.id='shared-library-settings';dialog.setAttribute('aria-label','Shared library');
    dialog.innerHTML='<h2>Shared library</h2><p>Bookmarks, notes, metadata and reading positions are shared with the desktop app. Your local browser library is separate.</p><div class="dialog-actions"><button id="local-library" class="quiet-button">Local browser library</button><button id="shared-done" class="primary-button">Done</button></div>';
    const $=id=>dialog.querySelector('#'+id);
    $('local-library').onclick=()=>{localStorage.setItem('leaf-library-mode','local');location.href='index.html';};$('shared-done').onclick=()=>dialog.close();dialog.onclose=()=>dialog.remove();document.body.append(dialog);dialog.showModal();
  }
}
