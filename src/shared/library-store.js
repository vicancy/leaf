// Translate an explicit UI edit into atomic entity changes. Never send
// progress, notes, or an unedited relationship back with a metadata change.
export class SharedLibraryStore {
  constructor(commands){this.commands=commands;}
  async commit(before,next){
    const edits=[],command=(method,payload)=>edits.push({method,payload});
    for(const [kind,key] of [['tag','tags'],['shelf','shelves']]){
      for(const item of next[key]){
        const old=before[key].find(x=>x.id===item.id);
        if(!old)command(kind+'.create',{id:item.id,name:item.name,...(kind==='tag'?{color:item.color}:{})});
        else if(old.name!==item.name||old.color!==item.color)command(kind+'.rename',{id:item.id,expectedVersion:old.version,name:item.name,...(kind==='tag'?{color:item.color}:{})});
      }
    }
    for(const book of next.books){
      const old=before.books.find(x=>x.id===book.id);
      if(!old)throw new Error('The document is missing from the edit snapshot. Refresh and try again.');
      const changes={};for(const key of ['title','favorite','ignored'])if(book[key]!==old[key])changes[key]=book[key];
      if(book.finished!==old.finished)changes.status=book.finished?'finished':book.lastOpened?'reading':'unread';
      if(Object.keys(changes).length)command('document.patchMetadata',{documentId:book.id,expectedVersion:old.metadataVersion,changes});
      for(const [kind,key] of [['tag','tags'],['shelf','shelves']]){
        const a=new Set(old[key]),b=new Set(book[key]);
        const removeIds=[...a].filter(id=>!b.has(id)&&next[key].some(t=>t.id===id)),addIds=[...b].filter(id=>!a.has(id));
        if(kind==='shelf'&&removeIds.length&&addIds.length){command('membership.move',{documentId:book.id,removeIds,addIds});continue;}
        for(const targetId of new Set([...a,...b]))if(a.has(targetId)!==b.has(targetId)&&next[key].some(t=>t.id===targetId))command(b.has(targetId)?'membership.add':'membership.remove',{documentId:book.id,kind,targetId});
      }
    }
    for(const [kind,key] of [['tag','tags'],['shelf','shelves']])for(const old of before[key])if(!next[key].some(x=>x.id===old.id))command(kind+'.delete',{id:old.id,expectedVersion:old.version});
    const values=edits.length===1?[await this.commands.command(edits[0].method,edits[0].payload)]:edits.length?await this.commands.command('library.edit',{edits}):[];
    // A confirmed save remains usable if the following list query is offline.
    // Apply only acknowledged edits, including canonical names and versions.
    const saved=structuredClone(before);
    edits.forEach(({method,payload},index)=>{
      const value=values[index],[kind,action]=method.split('.');
      if(kind==='document'){
        const book=saved.books.find(book=>book.id===value.documentId);
        Object.assign(book,{title:value.title,favorite:value.favorite,ignored:value.ignored,finished:value.status==='finished',metadataVersion:value.metadataVersion});
      }else if(kind==='membership'){
        const book=saved.books.find(book=>book.id===value.documentId);
        if(action==='move')book.shelves=[...new Set([...book.shelves.filter(id=>!value.removeIds.includes(id)),...value.addIds])];
        else{
          const key=payload.kind==='tag'?'tags':'shelves';
          book[key]=book[key].filter(id=>id!==value.targetId);if(value.present)book[key].push(value.targetId);
        }
      }else{
        const key=kind==='tag'?'tags':'shelves',item=saved[key].find(item=>item.id===value.id);
        if(action==='delete'){
          saved[key]=saved[key].filter(item=>item.id!==value.id);
          for(const book of saved.books)book[key]=book[key].filter(id=>id!==value.id);
        }else{
          const fields={id:value.id,name:value.name,version:value.version,...(kind==='tag'?{color:value.color}:{})};
          if(item)Object.assign(item,fields);else saved[key].push(fields);
        }
      }
    });
    return saved;
  }
}

export class SharedReadingState {
  constructor(bridge,{focused=()=>document.visibilityState==='visible'&&document.hasFocus(),onError=()=>{},clock=globalThis}={}){
    Object.assign(this,{bridge,focused,onError,clock});this.generation=0;this.queue=Promise.resolve();
  }
  enqueue(work){const task=this.queue.catch(()=>{}).then(work);this.queue=task;return task;}
  async open(book,revisionId){
    await this.close();this.book=book;this.revisionId=revisionId;
    if(this.focused()){try{const state=await this.activate();if(state)book.page=state.pageIndex+1;}catch(error){if(error.code!=='ReadOnly')throw error;}}
  }
  activate(){
    if(this.closing||!this.book||!this.focused())return Promise.resolve();
    const generation=this.generation,documentId=this.book.id,revisionId=this.revisionId;
    return this.enqueue(async()=>{
      if(generation!==this.generation||!this.focused())return;
      const state=await this.bridge.call('reading.activate',{documentId,revisionId});
      if(generation!==this.generation){await this.bridge.call('reading.release',{documentId,leaseId:state.leaseId});return;}
      this.lease=state.leaseId;this.sequence=0;this.arm();return state;
    });
  }
  arm(){this.clock.clearTimeout(this.renew);this.renew=this.clock.setTimeout(()=>{if(this.book&&this.lease&&this.focused())this.flush().then(()=>this.lease&&this.arm()).catch(this.onError);},10000);}
  update(book){
    if(this.closing||!this.focused()||!this.lease||book?.id!==this.book?.id)return Promise.resolve();
    this.book=book;
    if(!this.timer)this.timer=this.clock.setTimeout(()=>{this.timer=null;this.flush().catch(this.onError);},250);
    return Promise.resolve();
  }
  flush(){
    this.clock.clearTimeout(this.timer);this.timer=null;
    if(!this.lease||!this.book)return Promise.resolve();
    const generation=this.generation,payload={documentId:this.book.id,leaseId:this.lease,sequence:++this.sequence,pageIndex:Math.max(0,(this.book.page||1)-1),pageOffset:0};
    const current=()=>generation===this.generation&&payload.leaseId===this.lease;
    return this.enqueue(async()=>{
      // Refocusing may acquire a new lease ahead of this queued position update.
      if(!current())return;
      try{const result=await this.bridge.call('reading.update',payload);if(!result.accepted&&current())this.lease=null;}
      catch(error){if(current())this.lease=null;throw error;}
    });
  }
  async blur(){await this.flush();await this.release();}
  async release(){
    this.clock.clearTimeout(this.renew);const documentId=this.book?.id,leaseId=this.lease;this.lease=null;
    if(leaseId)await this.enqueue(()=>this.bridge.call('reading.release',{documentId,leaseId}));
  }
  close(){return this.closing??=this.finishClose().finally(()=>{this.closing=null;});}
  async finishClose(){try{await this.blur();}finally{this.generation++;this.book=null;this.lease=null;this.clock.clearTimeout(this.timer);this.clock.clearTimeout(this.renew);}}
  disconnect(){this.generation++;this.lease=null;this.clock.clearTimeout(this.timer);this.clock.clearTimeout(this.renew);this.timer=null;}
  bind(target=window){
    target.addEventListener('focus',()=>this.activate().catch(this.onError));
    target.addEventListener('blur',()=>this.blur().catch(this.onError));
    target.document.addEventListener('visibilitychange',()=>{if(this.focused())this.activate().catch(this.onError);else this.blur().catch(this.onError);});
  }
}
