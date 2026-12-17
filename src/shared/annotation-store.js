import {readSharedContent} from './content-reader.js';

export function annotationMark(note){
  const g=note.geometry||{};return {...note,page:note.pageIndex+1,type:note.kind==='region'?'highlight':note.kind,region:note.kind==='region',text:note.excerpt,quads:g.quads||(g.quad?[g.quad]:undefined),point:g.point,points:g.paths?.[0],paths:g.paths,width:g.width,tags:[],shared:true};
}
function geometry(mark){return mark.region?{quad:mark.quads[0]}:['highlight','underline'].includes(mark.type)?{quads:mark.quads}:mark.type==='ink'?{paths:mark.paths||[mark.points],width:mark.width}:{point:mark.point};}
export class SharedAnnotationStore {
  constructor(commands){this.commands=commands;this.bridge=commands.bridge;this.listeners=new Set();const previous=this.bridge.onEvent;this.bridge.onEvent=message=>{previous?.(message);if(['shared-notes-changed','disconnected'].includes(message.event))for(const listener of this.listeners)listener(message);};}
  async list(documentId){
    for(let attempt=0;attempt<3;attempt++){
      const items=[];let after,snapshotToken;
      try{do{const page=await this.bridge.call('annotation.list',{documentId,...(snapshotToken?{snapshotToken,after}:{})});for(const item of page.items)items.push(await this.complete(item));after=page.after;snapshotToken=page.snapshotToken;}while(after!==null);return items;}
      catch(error){if(error.code!=='ResyncRequired'||attempt===2)throw error;}
    }
  }
  async complete(note){if(!note.partial)return note;let raw='',offset=0;do{const part=await this.bridge.call('annotation.read',{documentId:note.documentId,id:note.id,version:note.version,offset});raw+=part.data;offset=part.nextOffset;if(offset===part.total)break;if(raw.length>1000000)throw new Error('Note exceeds the supported size.');}while(true);return JSON.parse(raw);}
  async mutate(method,payload,operation={}){operation.receipt??=await this.commands.command(method,payload);return this.complete(operation.receipt);}
  create(documentId,revisionId,mark,operation){return this.mutate('annotation.create',{documentId,revisionId,id:mark.id,pageIndex:mark.page-1,kind:mark.region?'region':mark.type,comment:mark.comment||'',excerpt:mark.text||'',color:mark.color,geometry:geometry(mark)},operation);}
  update(documentId,note,changes,operation){return this.mutate('annotation.update',{documentId,id:note.id,expectedVersion:note.version,changes},operation);}
  remove(documentId,note,operation){return this.mutate('annotation.delete',{documentId,id:note.id,expectedVersion:note.version},operation);}
  reanchor(documentId,note,revisionId,pageIndex,operation){return this.mutate('annotation.reanchor',{documentId,id:note.id,expectedVersion:note.version,changes:{revisionId,pageIndex,geometry:note.geometry}},operation);}
  async export(documentId){return readSharedContent(this.bridge,await this.bridge.call('pdf.export-copy',{documentId}));}
  status(documentId){return this.bridge.call('pdf.writeback-status',{documentId});}
  retry(documentId){return this.bridge.call('pdf.retry',{documentId});}
  subscribe(listener){this.listeners.add(listener);return()=>this.listeners.delete(listener);}
}

// This controller retains only individual changed Notes and their inverse commands.
// Failed intents remain visible until explicitly retried or discarded by the user.
export class SharedNotesController {
  constructor(reader,store,{onStatus=()=>{}}={}){
    Object.assign(this,{reader,store,onStatus});this.records=new Map();this.pending=new Map();this.errors=new Map();this.tasks=new Map();this.history=[];this.future=[];this.queue=Promise.resolve();this.generation=0;
    store.subscribe(message=>{if(message.event==='disconnected'){this.onStatus('Disconnected · unsent input is kept');return;}if(message.documentId===this.documentId)this.refresh().catch(error=>this.onStatus(error.message));});
    this.statusTimer=setInterval(()=>{if(this.documentId&&!this.pending.size)this.status().catch(()=>{});},1500);this.statusTimer.unref?.();
  }
  async close(){await this.flush();this.generation++;this.documentId=null;this.revisionId=null;this.records.clear();this.history=[];this.future=[];this.saveState=null;}
  async load(documentId,revisionId){await this.close();this.documentId=documentId;this.revisionId=revisionId;await this.refresh();}
  async refresh(){const generation=this.generation,rows=await this.store.list(this.documentId);if(generation!==this.generation)return;for(const note of rows)if((this.records.get(note.id)?.version??0)<=note.version)this.records.set(note.id,note);this.draw();await this.status();}
  async status(){if(!this.documentId||!this.store.status||this.pending.size)return;if(this.reader.notesReadOnlyReason){this.onStatus(this.reader.notesReadOnlyReason);return;}const generation=this.generation,state=await this.store.status(this.documentId);if(generation!==this.generation||this.pending.size)return;this.saveState=state;this.onStatus(state.message,state);}
  draw(){this.reader.marks=[...this.records.values()].filter(n=>!n.deleted).map(annotationMark);for(const [id,operation]of this.pending){if(this.errors.has(id)&&!['create','update'].includes(operation.type))continue;const mark=operation.after;this.reader.marks=this.reader.marks.filter(n=>n.id!==id);if(!mark.deleted)this.reader.marks.push(mark);}this.reader.undoStack=this.history;this.reader.redoStack=this.future;this.reader.changed();}
  enqueue(id,after,work,{type='update',history=true,before=null,expectedVersion,inverse,changes}={}){
    if(this.errors.has(id))return Promise.resolve(null);
    return this.run({id,type,before,after,work,history,expectedVersion,inverse,changes,receipt:null});
  }
  run(operation){
    const {id}=operation;
    this.pending.set(id,operation);this.errors.delete(id);this.onStatus('Saving…');this.draw();
    const task=this.queue.then(async()=>{
      try{
        const result=await operation.work(operation);
        operation.receipt??=result;
        if((this.records.get(id)?.version??0)<=result.version)this.records.set(id,result);
        if(this.pending.get(id)===operation)this.pending.delete(id);
        // Advance only the local chain that used this accepted version. A remote
        // edit leaves older history stale, so undo cannot overwrite that edit.
        for(const entry of [...this.history,...this.future])
          if(entry.after.id===id&&entry.expectedVersion===operation.expectedVersion)entry.expectedVersion=result.version;
        if(operation.inverse){const {from,to,entry}=operation.inverse;const index=from.indexOf(entry);if(index>=0){from.splice(index,1);to.push({before:operation.before,after:result,expectedVersion:result.version});}}
        else if(operation.history){this.history.push({before:operation.before,after:result,expectedVersion:result.version});this.future.length=0;}
        this.onStatus(this.pending.size?'Saving…':'Saved in Leaf');this.draw();void this.status().catch(()=>{});return result;
      }
      catch(error){
        operation.error=error;
        this.errors.set(id,error);
        // A failed inverse/delete must show the last confirmed content, even if
        // its optimistic state was a tombstone. Keep its intent for explicit recovery.
        if(!['create','update'].includes(operation.type))try{await this.refresh();}catch{}
        this.onStatus(error.code==='Conflict'?'Conflict · retry or discard the note change':error.message);this.draw();return null;
      }
    });
    const completion=task.finally(()=>{if(this.tasks.get(id)===completion)this.tasks.delete(id);});
    this.tasks.set(id,completion);this.queue=completion.then(()=>{});return completion;
  }
  add(mark){const added={id:crypto.randomUUID(),color:this.reader.color,...mark};const documentId=this.documentId,revisionId=this.revisionId;this.enqueue(added.id,added,operation=>this.store.create(documentId,revisionId,added,operation),{type:'create'});return added;}
  update(id,values,version){
    if(this.errors.has(id))return Promise.resolve(null);
    const before=this.records.get(id);if(!before)return Promise.resolve(null);const changes={};for(const key of ['comment','color'])if(values[key]!==undefined&&values[key]!==before[key])changes[key]=values[key];
    if(!Object.keys(changes).length){this.discard(id);return Promise.resolve(before);}
    const expectedVersion=version??before.version;
    const documentId=this.documentId;
    return this.enqueue(id,{...annotationMark(before),...values},operation=>this.store.update(documentId,{...before,version:expectedVersion},changes,operation),{before,expectedVersion,changes});
  }
  retry(id,values){
    const operation=this.pending.get(id);
    if(!operation?.error)return Promise.resolve(null);
    return operation.retrying??=this.retryOperation(operation,values).finally(()=>{operation.retrying=null;});
  }
  async retryOperation(operation,values){
    const {id,error:failure}=operation,generation=this.generation;
    const followup=Object.fromEntries(['comment','color'].filter(key=>values?.[key]!==undefined&&values[key]!==operation.after[key]).map(key=>[key,values[key]]));
    let rebased=false;
    try{
      await this.refresh();
      if(generation!==this.generation||this.pending.get(id)!==operation)return null;
      const current=this.records.get(id);
      if(failure.code==='Conflict'&&!operation.receipt){
        if(!current)throw new Error('This note is unavailable. Your input is kept.');
        if(current.deleted&&['create','update','reanchor'].includes(operation.type))throw new Error('This note was deleted elsewhere. Your input is kept.');
        const documentId=this.documentId,revisionId=this.revisionId;
        rebased=true;
        operation.before=current;operation.expectedVersion=current.version;
        if(operation.type==='remove')operation.work=op=>this.store.remove(documentId,current,op);
        else if(operation.type==='reanchor')operation.work=op=>this.store.reanchor(documentId,current,revisionId,operation.after.page-1,op);
        else{
          const target=operation.after,changes={...operation.changes};
          if(!operation.inverse)for(const key of ['comment','color'])if(values?.[key]!==undefined&&values[key]!==target[key])changes[key]=values[key];
          operation.changes=changes;
          operation.after={...target,...(!operation.inverse?values:{})};
          operation.work=op=>this.store.update(documentId,current,changes,op);
        }
      }
      // Replay the original command to resolve its receipt before applying any
      // newer input. A confirmed creation still contributes its creation undo.
      const result=await this.run(operation);
      if(result&&!rebased&&Object.keys(followup).length&&['create','update'].includes(operation.type))return this.update(id,followup,result.version);
      return result;
    }catch(error){
      if(generation===this.generation&&this.pending.get(id)===operation){this.errors.set(id,error);this.onStatus(error.message);this.draw();}
      return null;
    }
  }
  remove(id){
    // The accepted version must include any save already in flight for this Note.
    if(this.tasks.has(id))return this.flushNote(id).then(()=>this.remove(id));
    if(this.errors.has(id))return Promise.reject(this.errors.get(id));
    const before=this.records.get(id);if(!before)return;const documentId=this.documentId;
    return this.enqueue(id,{...annotationMark(before),deleted:true},operation=>this.store.remove(documentId,before,operation),{type:'remove',before,expectedVersion:before.version});
  }
  reanchor(id,pageIndex){const before=this.records.get(id);if(!before)return;const documentId=this.documentId,revisionId=this.revisionId;return this.enqueue(id,{...annotationMark(before),page:pageIndex+1},operation=>this.store.reanchor(documentId,before,revisionId,pageIndex,operation),{type:'reanchor',before,expectedVersion:before.version,history:false});}
  async inverse(from,to){
    if(this.pending.size||!from.length)return;const entry=from.at(-1),current=this.records.get(entry.after.id);if(!current)return;
    const target=entry.before,changes=target?{comment:target.comment,excerpt:target.excerpt,color:target.color,geometry:target.geometry,deleted:target.deleted}:{deleted:true};
    const expectedVersion=entry.expectedVersion;
    const documentId=this.documentId;
    return this.enqueue(current.id,{...annotationMark(target||current),deleted:target?target.deleted:true},operation=>this.store.update(documentId,{...current,version:expectedVersion},changes,operation),{type:from===this.history?'undo':'redo',before:current,history:false,expectedVersion,changes,inverse:{from,to,entry}});
  }
  undo(){return this.inverse(this.history,this.future);}
  redo(){return this.inverse(this.future,this.history);}
  async flushNote(id){while(this.tasks.has(id))await this.tasks.get(id);if(this.errors.has(id))throw this.errors.get(id);return this.records.get(id);}
  async flush(){let queue;do{queue=this.queue;await queue;}while(queue!==this.queue);if(this.errors.size)throw this.errors.values().next().value;}
  get dirty(){return this.pending.size>0;}
  discard(id){this.pending.delete(id);this.errors.delete(id);this.onStatus(this.pending.size?'Unsent note changes':'Saved in Leaf');this.draw();void this.status().catch(()=>{});}
  async export(){await this.flush();return this.store.export(this.documentId);}
}
