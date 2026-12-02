import test from 'node:test';
import assert from 'node:assert/strict';
import {SharedBookmarkStore} from '../src/shared/bookmark-store.js';
import {SharedCommandClient} from '../src/shared/command-client.js';
const bookmarkStore=({revision,...options})=>new SharedBookmarkStore({commands:new SharedCommandClient(options),revision});

const storage=()=>{const map=new Map();return{getItem:k=>map.get(k)??null,setItem:(k,v)=>map.set(k,v)};};
test('shared port sends only changed fields and preserves same-row conflict input',async()=>{
  const sent=[],bridge={call:async(method,p)=>{sent.push({method,p});if(method==='client.open')return{token:'token',writerEpoch:'epoch'};return{ok:false,error:{code:'Conflict',message:'Changed remotely',details:{version:3}}};}};
  const store=bookmarkStore({bridge,storage:storage(),key:'test',revision:()=> 'rev'}),existing={bookmarkId:'bookmark',version:2,title:'Title',note:'Old'};
  await assert.rejects(store.save('document',{existing,page:1,title:'Title',note:'My unsaved note'}),e=>e.code==='Conflict');
  assert.deepEqual(sent.at(-1).p.changes,{note:'My unsaved note'});assert.equal(sent.at(-1).p.expectedVersion,2);assert.equal(existing.note,'Old');
});
test('uncertain writes retain operation identity and explicit retry queries its receipt',async()=>{
  let first=true,writes=0,receipt;const bridge={call:async(method,p)=>{
    if(method==='client.open')return{token:'token',writerEpoch:'epoch'};
    if(method==='operation.receipt'){assert.equal(p.operationId,receipt);return{ok:true,value:{bookmarkId:'created'}};}
    writes++;receipt=p.operationId;if(first){first=false;throw Object.assign(new Error('Disconnected'),{code:'Disconnected'});}throw new Error('Must not blindly replay');
  }};const store=bookmarkStore({bridge,storage:storage(),key:'test',revision:()=> 'revision'}),input={page:1,title:'Name',note:'Keep'};
  await assert.rejects(store.save('doc',input),e=>e.code==='Disconnected');assert.equal((await store.save('doc',input)).bookmarkId,'created');assert.equal(writes,1);
});
test('an invalidated paged snapshot restarts rather than mixing pages',async()=>{
  let page=0;const bridge={call:async(method,p)=>{if(method==='client.open')return{token:'t',writerEpoch:'e'};page++;if(page===1)return{items:[{bookmarkId:'old',pageIndex:0}],snapshotToken:'s1',nextPage:0,eventCursor:'1'};if(page===2)throw Object.assign(new Error('Expired'),{code:'ResyncRequired'});return{items:[{bookmarkId:'new',pageIndex:1}],snapshotToken:'s2',nextPage:null,eventCursor:'2'};}};
  const store=bookmarkStore({bridge,storage:storage(),key:'test',revision:()=> 'r'});assert.deepEqual((await store.list('doc')).map(x=>x.bookmarkId),['new']);
});
test('shared Unicode validation accepts scalar limits and rejects invalid text',async()=>{
  const bridge={call:async(method,p)=>method==='client.open'?{token:'t',writerEpoch:'e'}:{ok:true,value:p}};const store=bookmarkStore({bridge,storage:storage(),key:'test',revision:()=> 'r'});
  assert.equal((await store.save('doc',{page:1,title:'😀'.repeat(200),note:''})).title.length,400);
  await assert.rejects(store.save('doc',{page:1,title:'😀'.repeat(201),note:''}));await assert.rejects(store.save('doc',{page:1,title:'x',note:'\ud800'}));
});

