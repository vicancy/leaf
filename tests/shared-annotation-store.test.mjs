import test from 'node:test';
import assert from 'node:assert/strict';
import {SharedNotesController,SharedAnnotationStore} from '../src/shared/annotation-store.js';
import {SharedCommandClient} from '../src/shared/command-client.js';

function setup(){
  const rows=new Map(),calls=[],reader={marks:[],color:'#315bdc',changed(){}};
  const store={subscribe(){},async list(){return [...rows.values()].map(n=>structuredClone(n));},async create(documentId,revisionId,mark){calls.push({kind:'create',id:mark.id});const n={id:mark.id,documentId,anchorRevisionId:revisionId,pageIndex:mark.page-1,kind:mark.type,comment:mark.comment,excerpt:'',color:mark.color,geometry:{point:mark.point},version:1,deleted:false};rows.set(n.id,n);return structuredClone(n);},async update(documentId,note,changes){calls.push({kind:'update',id:note.id,version:note.version,changes});const current=rows.get(note.id);if(current.version!==note.version)throw Object.assign(new Error('Conflict'),{code:'Conflict'});const n={...current,...changes,version:current.version+1};rows.set(n.id,n);return structuredClone(n);},async remove(documentId,note){return this.update(documentId,note,{deleted:true});}};
  return {rows,calls,reader,controller:new SharedNotesController(reader,store)};
}

test('closing a Notes session rejects unsaved changes and ignores late snapshots and status',async()=>{
  const {controller:c,reader}=setup();await c.load('doc','revision');
  let resolveList,resolveStatus;const status=[];c.onStatus=message=>status.push(message);
  c.store.list=()=>new Promise(resolve=>resolveList=resolve);
  c.store.status=()=>new Promise(resolve=>resolveStatus=resolve);
  const list=c.refresh(),saving=c.status();await c.close();
  resolveList([{id:'late',version:1,kind:'note',pageIndex:0}]);resolveStatus({message:'Old document saved'});
  await Promise.all([list,saving]);assert.equal(c.documentId,null);assert.equal(c.records.size,0);assert.deepEqual(status,[]);assert.deepEqual(reader.marks,[]);
  c.store.list=async()=>[];c.store.status=null;await c.load('next','revision-2');
  c.store.create=async()=>{throw new Error('Unsent comment');};c.add({id:'pending',page:1,type:'note',point:[1,2],comment:'Keep me'});
  await assert.rejects(c.close(),/Unsent comment/);assert.equal(c.documentId,'next');assert.equal(c.pending.get('pending').after.comment,'Keep me');
});

test('create, edit and delete across Notes can be undone and redone repeatedly',async()=>{
  const {rows,reader,controller:c}=setup();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'first'});await c.flush();
  await c.update('a',{comment:'edited'});
  c.add({id:'b',page:1,type:'note',point:[30,40],comment:'second'});await c.flush();
  await c.remove('a');
  for(let round=0;round<2;round++){
    await c.undo();assert.equal(rows.get('a').deleted,false);
    await c.undo();assert.equal(rows.get('b').deleted,true);
    await c.undo();assert.equal(rows.get('a').comment,'first');
    await c.undo();assert.equal(reader.marks.length,0);await c.flush();
    assert.equal(c.history.length,0);
    await c.redo();assert.equal(rows.get('a').comment,'first');assert.equal(rows.get('a').deleted,false);
    await c.redo();assert.equal(rows.get('a').comment,'edited');
    await c.redo();assert.equal(rows.get('b').deleted,false);
    await c.redo();assert.equal(rows.get('a').deleted,true);await c.flush();
    assert.equal(c.future.length,0);
  }
});

test('a failed Note does not block creating or deleting another Note, while document flush still protects unsent work',async()=>{
  const {rows,controller:c}=setup();await c.load('doc','revision');
  for(const id of ['failed','saved'])c.add({id,page:1,type:'note',point:[10,20],comment:id});
  await c.flush();rows.set('failed',{...rows.get('failed'),version:2,comment:'Remote edit'});
  await c.update('failed',{comment:'Keep my input'},1);const failedOperation=c.pending.get('failed');
  c.add({id:'new',page:1,type:'note',point:[10,20],comment:'New independent note'});
  assert.equal((await c.flushNote('new')).comment,'New independent note');
  assert.equal((await c.remove('saved')).deleted,true);
  await assert.rejects(c.remove('failed'),/Conflict/);
  assert.equal(c.pending.get('failed'),failedOperation);assert.equal(c.reader.marks.find(n=>n.id==='failed').comment,'Keep my input');
  await assert.rejects(c.flush(),/Conflict/);await assert.rejects(c.close(),/Conflict/);
});

test('delete waits for its pending save and document flush includes the resulting deletion',async()=>{
  const {rows,controller:c}=setup();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'Original'});await c.flush();
  let finish;const gate=new Promise(resolve=>finish=resolve),update=c.store.update;
  c.store.update=async(documentId,note,changes)=>{if(!changes.deleted)await gate;return update(documentId,note,changes);};
  const saving=c.update('a',{comment:'Accepted before deletion'}),deleting=c.remove('a'),flushing=c.flush();
  finish();await Promise.all([saving,deleting,flushing]);
  assert.equal(rows.get('a').version,3);assert.equal(rows.get('a').deleted,true);assert.equal(c.dirty,false);
  await c.undo();assert.equal(rows.get('a').comment,'Accepted before deletion');assert.equal(rows.get('a').deleted,false);
  c.add({id:'new',page:1,type:'note',point:[10,20],comment:'Pending creation'});
  await c.remove('new');assert.equal(rows.get('new').deleted,true);
});

test('new local edits after a remote edit do not grant undo permission over older history',async()=>{
  const {rows,controller:c}=setup();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'first'});await c.flush();
  rows.set('a',{...rows.get('a'),version:2,comment:'remote'});await c.refresh();
  await c.update('a',{comment:'local after remote'});await c.undo();
  assert.equal(rows.get('a').comment,'remote');await c.undo();
  assert.equal(rows.get('a').deleted,false);assert.equal(rows.get('a').comment,'remote');
  assert.equal(c.history.length,1);await assert.rejects(c.flush(),/Conflict/);
});

test('redo keeps a conflicting remote edit and retains the unsent inverse',async()=>{
  const {rows,controller:c}=setup();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'first'});await c.flush();
  await c.update('a',{comment:'edited'});await c.undo();
  rows.set('a',{...rows.get('a'),version:4,comment:'remote'});await c.refresh();await c.redo();
  assert.equal(rows.get('a').comment,'remote');assert.equal(c.future.length,1);assert(c.dirty);
  await assert.rejects(c.flush(),/Conflict/);
});
test('individual Notes persist and versioned undo refuses a concurrent edit',async()=>{
  const {rows,calls,reader,controller:c}=setup();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'一'});c.add({id:'b',page:2,type:'note',point:[40,60],comment:'二'});await c.flush();
  await c.update('a',{comment:'three'});assert.equal(rows.get('b').version,1);assert.equal(calls.at(-1).id,'a');
  await c.undo();assert.equal(rows.get('a').comment,'一');await c.redo();assert.equal(rows.get('a').comment,'three');
  rows.set('a',{...rows.get('a'),version:20,comment:'External'});await c.refresh();await c.undo();
  assert.equal(rows.get('a').comment,'External');assert.equal(reader.marks.find(n=>n.id==='a').comment,'External');assert(c.dirty);await assert.rejects(c.flush(),/Conflict/);
});
test('unconfirmed input remains visible and cannot be discarded by a remote refresh',async()=>{
  const {rows,reader,controller:c}=setup();await c.load('doc','revision');c.add({id:'a',page:1,type:'note',point:[10,20],comment:'accepted'});await c.flush();
  rows.set('a',{...rows.get('a'),version:2,comment:'other window'});await c.update('a',{comment:'keep my input'},1);await c.refresh();
  assert.equal(reader.marks[0].comment,'keep my input');assert.equal(rows.get('a').comment,'other window');await assert.rejects(c.load('other','new'),/Conflict/);
});
test('retry reports a disconnected refresh, keeps the pending comment and recovers with the latest version',async()=>{
  const {rows,reader,controller:c}=setup();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'accepted'});await c.flush();
  rows.set('a',{...rows.get('a'),version:2,comment:'other window'});await c.update('a',{comment:'保留我的输入'},1);
  const list=c.store.list;c.store.list=async()=>{throw new Error('Connection lost');};
  assert.equal(await c.retry('a',{comment:'保留我的输入'}),null);
  assert.equal(c.errors.get('a').message,'Connection lost');assert.equal(reader.marks[0].comment,'保留我的输入');
  c.store.list=list;const saved=await c.retry('a',{comment:'保留我的输入'});
  assert.equal(saved.version,3);assert.equal(rows.get('a').comment,'保留我的输入');assert.equal(c.errors.size,0);assert.equal(c.dirty,false);
});
test('retry can create a previously failed note without generating another identity',async()=>{
  const {rows,controller:c}=setup();await c.load('doc','revision');
  const create=c.store.create;c.store.create=async()=>{throw new Error('Connection lost');};
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'New note'});await assert.rejects(c.flush(),/Connection lost/);
  c.store.create=create;await c.retry('a',{comment:'Edited while offline'});
  assert.equal(rows.size,1);assert.equal(rows.get('a').comment,'Edited while offline');assert.equal(c.dirty,false);
});
test('large Note fragments rebuild valid Unicode JSON under the control frame limit',async()=>{
  const note={id:'a',documentId:'d',version:1,comment:'中文😀'.repeat(5000)},raw=JSON.stringify(note);const calls=[];
  const bridge={async call(method,p){calls.push(method);return method==='annotation.list'?{items:[{id:'a',documentId:'d',version:1,partial:true}],after:null,snapshotToken:'1'}:{data:raw.slice(p.offset,p.offset+16000),nextOffset:Math.min(raw.length,p.offset+16000),total:raw.length};}};
  const store=new SharedAnnotationStore({bridge});assert.deepEqual(await store.list('d'),[note]);assert(calls.filter(n=>n==='annotation.read').length>1);
});
test('late snapshots cannot roll a Note back after a newer response',async()=>{
  const {rows,reader,controller:c}=setup();await c.load('doc','revision');c.add({id:'a',page:1,type:'note',point:[10,20],comment:'first'});await c.flush();
  let finish;c.store.list=()=>new Promise(resolve=>finish=resolve);const loading=c.refresh();const old=structuredClone(rows.get('a'));
  await c.update('a',{comment:'newer'});finish([old]);await loading;assert.equal(reader.marks[0].comment,'newer');assert.equal(reader.marks[0].version,2);
});

test('failed creation undo shows confirmed remote content and can be discarded without blocking saves',async()=>{
  const {rows,reader,controller:c}=setup();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'created'});await c.flush();
  rows.set('a',{...rows.get('a'),version:2,comment:'remote'});await c.undo();
  assert.equal(reader.marks[0].comment,'remote');assert.equal(c.pending.get('a').type,'undo');
  assert.equal(c.history.length,1);assert.equal(c.future.length,0);
  c.discard('a');await c.update('a',{comment:'next edit'});await c.flush();
  assert.equal(rows.get('a').comment,'next edit');assert.equal(c.dirty,false);
});

test('explicit retry of a conflicted undo keeps its deletion intent and redo restores the confirmed remote edit',async()=>{
  const {rows,reader,controller:c}=setup();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'created'});await c.flush();
  rows.set('a',{...rows.get('a'),version:2,comment:'remote'});await c.undo();
  await c.retry('a');await c.flush();assert.equal(rows.get('a').deleted,true);assert.equal(reader.marks.length,0);
  assert.equal(c.history.length,0);assert.equal(c.future.length,1);
  await c.redo();assert.equal(rows.get('a').comment,'remote');assert.equal(rows.get('a').deleted,false);
});

function receiptHarness(){
  const harness=setup(),backing=harness.controller.store,receipts=new Map();let lose=null,writes=0,reads=0;
  const bridge={async call(method,p){
    if(method==='client.open')return {token:'client',writerEpoch:'epoch'};
    if(method==='pdf.writeback-status')return {state:'saved',message:'Saved in Leaf'};
    if(method==='annotation.list')return {items:await backing.list(),after:null};
    if(method==='operation.receipt'){reads++;return receipts.get(p.operationId)??null;}
    writes++;let value;
    if(method==='annotation.create')value=await backing.create(p.documentId,p.revisionId,{...p,type:p.kind,page:p.pageIndex+1,point:p.geometry.point});
    else value=await backing.update(p.documentId,{id:p.id,version:p.expectedVersion},p.changes??{deleted:true});
    const result={ok:true,value};receipts.set(p.operationId,result);
    if(lose===method){lose=null;throw Object.assign(new Error('Response lost'),{code:'Disconnected'});}
    return result;
  }};
  const commands=new SharedCommandClient({bridge,storage:{getItem(){},setItem(){}},key:'test'});
  harness.controller.store=new SharedAnnotationStore(commands);
  return {...harness,lose:method=>lose=method,stats:()=>({writes,reads})};
}

test('lost creation receipt recovers creation undo without creating a duplicate or losing later input',async()=>{
  const {controller:c,rows,lose,stats}=receiptHarness();await c.load('doc','revision');lose('annotation.create');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'created'});await assert.rejects(c.flush(),/Response lost/);
  await c.retry('a',{comment:'created'});assert.deepEqual(stats(),{writes:1,reads:1});
  assert.equal(c.history.length,1);assert.equal(c.history[0].before,null);
  await c.undo();assert.equal(rows.get('a').deleted,true);await c.redo();assert.equal(rows.get('a').deleted,false);
  lose('annotation.update');await c.update('a',{comment:'accepted edit'});
  await c.retry('a',{comment:'typed while offline'});await c.flush();
  assert.equal(rows.size,1);assert.equal(rows.get('a').comment,'typed while offline');
  await c.undo();assert.equal(rows.get('a').comment,'accepted edit');await c.undo();assert.equal(rows.get('a').comment,'created');
});

test('lost undo response moves history exactly once after receipt recovery',async()=>{
  const {controller:c,rows,lose,stats}=receiptHarness();await c.load('doc','revision');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'created'});await c.flush();
  lose('annotation.update');await c.undo();assert.equal(c.future.length,0);
  await c.retry('a');await c.flush();assert.deepEqual(stats(),{writes:2,reads:1});
  assert.equal(c.history.length,0);assert.equal(c.future.length,1);
  await c.redo();assert.equal(rows.get('a').deleted,false);assert.equal(c.history.length,1);
});

test('repeated retry shares receipt recovery and preserves remote fields outside the failed edit',async()=>{
  const {controller:c,rows,lose,stats}=receiptHarness();await c.load('doc','revision');lose('annotation.create');
  c.add({id:'a',page:1,type:'note',point:[10,20],comment:'created'});await assert.rejects(c.flush());
  await Promise.all([c.retry('a'),c.retry('a')]);assert.equal(c.history.length,1);assert.deepEqual(stats(),{writes:1,reads:1});
  const originalColor=rows.get('a').color;
  rows.set('a',{...rows.get('a'),version:2,color:'#abcdef'});await c.update('a',{comment:'my edit'},1);
  await c.retry('a',{comment:'my edit',color:originalColor});await c.flush();
  assert.equal(rows.get('a').comment,'my edit');assert.equal(rows.get('a').color,'#abcdef');
});

test('discarding while recovery refresh is pending does not resubmit the abandoned inverse',async()=>{
  for(const disconnected of [false,true]){
    const {controller:c,rows}=setup();await c.load('doc','revision');
    c.add({id:'a',page:1,type:'note',point:[10,20],comment:'created'});await c.flush();
    rows.set('a',{...rows.get('a'),version:2,comment:'remote'});await c.undo();
    let finish;c.store.list=()=>new Promise((resolve,reject)=>finish=()=>disconnected?reject(new Error('Connection lost')):resolve([...rows.values()]));
    const retry=c.retry('a');c.discard('a');finish();await retry;await c.flush();
    assert.equal(rows.get('a').deleted,false);assert.equal(c.dirty,false);
  }
});

test('accepted mutation retains its receipt if reading a large result disconnects',async()=>{
  const note={id:'a',documentId:'doc',version:2,comment:'中文'},operation={};let writes=0,fail=true;
  const store=new SharedAnnotationStore({async command(){writes++;return {...note,partial:true};},bridge:{async call(){if(fail)throw new Error('Connection lost');const data=JSON.stringify(note);return {data,nextOffset:data.length,total:data.length};}}});
  await assert.rejects(store.update('doc',{id:'a',version:1},{comment:'中文'},operation),/Connection lost/);
  fail=false;assert.deepEqual(await store.update('doc',{id:'a',version:1},{comment:'中文'},operation),note);assert.equal(writes,1);
});
