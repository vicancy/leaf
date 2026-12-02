import {test} from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import {SharedLibraryStore,SharedReadingState} from '../src/shared/library-store.js';
import {nameKey} from '../src/shared/name-key.js';
import data from '../src/shared/unicode-name-data.js';

test('browser and daemon use exactly the same frozen Unicode table',()=>{
  assert.deepEqual(data,JSON.parse(fs.readFileSync(new URL('../native/Leaf.Core/Unicode15.1.json',import.meta.url))));
  for(const [a,b] of [[' Straße ','STRASSE'],['E\u0301','É'],['\u1100\u1161','가'],['中文','中文'],['\u0085Name\u0085','name']])assert.equal(nameKey(a),nameKey(b));
  assert.notEqual(nameKey('I'),nameKey('ı'));assert.notEqual(nameKey('İ'),nameKey('I'));assert.notEqual(nameKey('Ａ'),nameKey('A'));
});
const initial=()=>({tags:[{id:'t',name:'Original',color:'#123456',version:4}],shelves:[{id:'s',name:'Shelf',version:2}],books:[{id:'doc',title:'Book',favorite:false,finished:false,ignored:false,metadataVersion:8,tags:['t'],shelves:['s'],page:9,lastOpened:123}]});
test('renaming a tag leaves memberships and document metadata untouched',async()=>{
  const calls=[],store=new SharedLibraryStore({command:async(...args)=>{calls.push(args);return {id:'t',name:'Renamed',color:'#123456',version:5};}}),before=initial(),next=structuredClone(before);next.tags[0].name=' Renamed ';
  const saved=await store.commit(before,next);assert.deepEqual(calls,[['tag.rename',{id:'t',expectedVersion:4,name:' Renamed ',color:'#123456'}]]);
  assert.deepEqual(saved.tags,[{id:'t',name:'Renamed',color:'#123456',version:5}]);assert.deepEqual(saved.books,before.books);assert.equal(before.tags[0].name,'Original');
});
test('one membership change and one metadata patch exclude unrelated stale fields',async()=>{
  const calls=[],before=initial(),next=structuredClone(before);next.books[0].favorite=true;next.books[0].shelves=[];next.books[0].page=1;
  const store=new SharedLibraryStore({command:async(...args)=>{calls.push(args);before.books[0].page=10;return [{documentId:'doc',title:'Book',favorite:true,ignored:false,status:'reading',metadataVersion:9},{documentId:'doc',targetId:'s',present:false}];}});
  const saved=await store.commit(before,next);assert.deepEqual(calls,[['library.edit',{edits:[{method:'document.patchMetadata',payload:{documentId:'doc',expectedVersion:8,changes:{favorite:true}}},{method:'membership.remove',payload:{documentId:'doc',kind:'shelf',targetId:'s'}}]}]]);
  assert.deepEqual(saved.books,[{...before.books[0],favorite:true,shelves:[],metadataVersion:9}]);assert.equal(before.books[0].favorite,false);
});
test('a rejected compound edit retains the original model',async()=>{
  const before=initial(),next=structuredClone(before);next.books[0].favorite=true;next.books[0].tags=[];let count=0;
  const store=new SharedLibraryStore({command:async()=>{count++;throw new Error('Conflict');}});await assert.rejects(store.commit(before,next),/Conflict/);assert.equal(count,1);assert.equal(before.books[0].favorite,false);
});
test('a document absent from the edit snapshot is rejected before any changes are sent',async()=>{
  const before=initial(),next=structuredClone(before),calls=[];before.books=[];
  next.tags.push({id:'new',name:'New',color:'#abcdef'});next.books[0].tags.push('new');
  await assert.rejects(new SharedLibraryStore({command:async(...args)=>calls.push(args)}).commit(before,next),/edit snapshot/);
  assert.deepEqual(calls,[]);
});
test('creating a tag and assigning it is one edit with no progress or unrelated fields',async()=>{
  const before=initial(),next=structuredClone(before),calls=[];
  next.tags.push({id:'new',name:'New tag',color:'#abcdef'});next.books[0].tags.push('new');
  const saved=await new SharedLibraryStore({command:async(...args)=>{calls.push(args);return [{id:'new',name:'New tag',color:'#abcdef',version:1},{documentId:'doc',targetId:'new',present:true}];}}).commit(before,next);
  assert.deepEqual(calls,[['library.edit',{edits:[{method:'tag.create',payload:{id:'new',name:'New tag',color:'#abcdef'}},{method:'membership.add',payload:{documentId:'doc',kind:'tag',targetId:'new'}}]}]]);
  assert.deepEqual(saved.tags.at(-1),{id:'new',name:'New tag',color:'#abcdef',version:1});assert.deepEqual(saved.books[0],{...before.books[0],tags:['t','new']});
});
test('accepted shelf creation and move retain other shelves, and taxonomy deletion clears memberships',async()=>{
  const before=initial();before.shelves.push({id:'keep',name:'Keep',version:1});before.books[0].shelves.push('keep');
  const next=structuredClone(before);next.shelves.push({id:'destination',name:'Destination'});next.books[0].shelves=['keep','destination'];next.tags=[];next.books[0].tags=[];
  const store=new SharedLibraryStore({command:async()=>[{id:'destination',name:'Destination',color:'#e9e1ce',version:1},{documentId:'doc',removeIds:['s'],addIds:['destination']},{id:'t',deleted:true}]});
  const saved=await store.commit(before,next);
  assert.deepEqual(saved.shelves.at(-1),{id:'destination',name:'Destination',version:1});assert.deepEqual(saved.books[0].shelves,['keep','destination']);assert.deepEqual(saved.tags,[]);assert.deepEqual(saved.books[0].tags,[]);
  assert.deepEqual(before.books[0].shelves,['s','keep']);assert.deepEqual(before.books[0].tags,['t']);
});
test('a no-op retains the confirmed state instead of unsent progress edits',async()=>{
  const before=initial(),next=structuredClone(before);next.books[0].page=1;
  const saved=await new SharedLibraryStore({command:async()=>assert.fail('No command expected')}).commit(before,next);
  assert.deepEqual(saved,before);
});
test('moving shelves submits one atomic intent and a rejected move leaves the client model intact',async()=>{
  const before=initial();before.shelves.push({id:'destination',name:'Destination',version:1},{id:'keep',name:'Keep',version:1});before.books[0].shelves.push('keep');
  const next=structuredClone(before);next.books[0].shelves=['keep','destination'];const calls=[];
  const store=new SharedLibraryStore({async command(method,payload){calls.push([method,payload]);throw new Error('Destination write failed');}});
  await assert.rejects(store.commit(before,next),/Destination write failed/);
  assert.deepEqual(calls,[['membership.move',{documentId:'doc',removeIds:['s'],addIds:['destination']}]]);
  assert.deepEqual(before.books[0].shelves,['s','keep']);
});
function readingHarness(){
  let focused=true,id=0;const jobs=new Map(),calls=[];const clock={setTimeout:f=>{jobs.set(++id,f);return id;},clearTimeout:key=>jobs.delete(key)};
  const bridge={call:async(method,payload)=>{calls.push([method,payload]);return method==='reading.activate'?{leaseId:'lease',pageIndex:1}:{accepted:true};}};
  return {state:new SharedReadingState(bridge,{focused:()=>focused,clock}),calls,jobs,setFocus:value=>focused=value};
}
test('foreground position is restored, scrolling coalesces and background does not activate',async()=>{
  const {state,calls,jobs,setFocus}=readingHarness(),book={id:'d',page:10};await state.open(book,'revision');assert.equal(book.page,2);
  for(let page=3;page<=20;page++){book.page=page;await state.update(book);}assert.equal(jobs.size,2);await state.flush();assert.equal(calls.at(-1)[1].pageIndex,19);
  setFocus(false);await state.blur();const count=calls.length;book.page=1;await state.update(book);await state.activate();assert.equal(calls.length,count);await state.close();
});
test('disconnect discards queued progress instead of replaying after reconnection',async()=>{
  const {state,calls}=readingHarness(),book={id:'d',page:1};await state.open(book,'r');book.page=4;await state.update(book);state.disconnect();await state.flush();assert.equal(calls.filter(x=>x[0]==='reading.update').length,0);await state.close();
});
test('losing the lease never automatically steals focus back',async()=>{
  const {state,calls}=readingHarness();await state.open({id:'d',page:1},'r');state.bridge.call=async(method,p)=>{calls.push([method,p]);return {accepted:false};};await state.flush();await state.update({id:'d',page:9});assert.equal(state.lease,null);assert.equal(calls.filter(x=>x[0]==='reading.activate').length,1);await state.close();
});
test('paused recovery opens the saved position without acquiring a writer lease',async()=>{
  const {state}=readingHarness();state.bridge.call=async()=>{throw Object.assign(new Error('Paused'),{code:'ReadOnly'});};const book={id:'d',page:3};await state.open(book,'r');assert.equal(book.page,3);assert.equal(state.lease,null);await state.close();
});
