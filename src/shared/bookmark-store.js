import { normalizeBookmarks, upsertBookmark } from '../bookmarks.js';

export function localBookmarkStore(adapter){
  return {
    list:async id=>normalizeBookmarks(await adapter.bookmarks(id)),
    async save(id,{page,title,note,remove}){const items=normalizeBookmarks(await adapter.bookmarks(id));await adapter.saveBookmarks(id,remove?items.filter(x=>x.page!==page):upsertBookmark(items,{page,title,note}));},
  };
}
function text(value,max,required=false){if(typeof value!=='string'||!value.isWellFormed()||value.includes('\0')||[...value].length>max||required&&!value.trim())throw new Error(`Use valid text of at most ${max} characters.`);return value;}
export class SharedBookmarkStore {
  constructor({commands,revision}){
    Object.assign(this,{commands,bridge:commands.bridge,revision});this.listeners=new Set();
    const previous=this.bridge.onEvent;this.bridge.onEvent=message=>{previous?.(message);if(message.event==='shared-changed')for(const listener of this.listeners)Promise.resolve(listener()).catch(()=>{});if(message.event==='disconnected')for(const listener of this.listeners)listener(Object.assign(new Error('Disconnected'),{code:'Disconnected'}));};
  }
  async list(documentId){
    await this.commands.connect();let items=[],snapshotToken,afterPage;
    for(let attempt=0;attempt<3;attempt++){
      try{
        do{const page=await this.bridge.call('bookmark.list',{documentId,...(snapshotToken?{snapshotToken,afterPage}:{})});items.push(...page.items);snapshotToken=page.snapshotToken;afterPage=page.nextPage;this.cursor=page.eventCursor;}while(afterPage!==null);
        return items.map(item=>({...item,page:item.pageIndex+1}));
      }catch(error){if(error.code!=='ResyncRequired'||attempt===2){this.commands.online=false;throw error;}items=[];snapshotToken=undefined;afterPage=undefined;}
    }
  }
  async save(documentId,{existing,page,title,note,remove}){
    const target={documentId,bookmarkId:existing?.bookmarkId,expectedVersion:existing?.version};
    if(remove)return this.commands.command('bookmark.delete',target);
    title=text(title.trim()||`Page ${page}`,200,true);note=text(note,8000);
    if(existing){const changes={};if(title!==existing.title)changes.title=title;if(note!==existing.note)changes.note=note;if(!Object.keys(changes).length)return existing;return this.commands.command('bookmark.update',{...target,changes});}
    const revisionId=this.revision(documentId);if(!revisionId)throw new Error('Reopen the PDF before adding a bookmark.');
    return this.commands.command('bookmark.create',{documentId,revisionId,pageIndex:page-1,title,note});
  }
  reanchor(documentId,existing,page){return this.commands.command('bookmark.reanchor',{documentId,bookmarkId:existing.bookmarkId,expectedVersion:existing.version,revisionId:this.revision(documentId),pageIndex:page-1});}
  async review(documentId){const items=[];let rows;do{rows=await this.bridge.call('migration.review',{documentId,offset:items.length});items.push(...rows);}while(rows.length);return items;}
  subscribe(listener){
    this.listeners.add(listener);
    let stopped=false,busy=false;const poll=async()=>{if(stopped||busy||this.cursor===undefined)return;busy=true;try{const page=await this.bridge.call('events.read',{cursor:this.cursor});this.cursor=page.eventCursor;if(page.events.length)listener();}catch(error){this.commands.online=false;listener(error);}finally{busy=false;}};
    const timer=setInterval(poll,1500);return()=>{stopped=true;this.listeners.delete(listener);clearInterval(timer);};
  }
}
