import test from 'node:test';
import assert from 'node:assert/strict';
import {BrowserAdapter,libraryKey} from '../src/shared/browser-library.js';
import {renameTag} from '../src/shared/library-management.js';
import {filterBooks} from '../src/shared/library-model.js';

function storage(t,library){
  const saved={window:globalThis.window,localStorage:globalThis.localStorage};
  const values=new Map([[libraryKey,JSON.stringify(library)]]);
  globalThis.window={};globalThis.localStorage={getItem:key=>values.get(key)??null,setItem:(key,value)=>values.set(key,value)};
  t.after(()=>{for(const [key,value]of Object.entries(saved)){if(value===undefined)delete globalThis[key];else globalThis[key]=value;}});
  return values;
}
const legacy=()=>({version:1,revision:0,shelves:[],books:[{id:'a',title:'Book',filename:'a.pdf',folder:'Local',tags:[' 中文 ','Reading'],shelves:[],page:1,pages:3,lastOpened:0}]});

test('legacy tag identities stay stable through progress, metadata save and reload',async t=>{
  const values=storage(t,legacy()),adapter=new BrowserAdapter(),ids=adapter.library.books[0].tags;
  assert.equal(adapter.library.version,2);assert.equal(JSON.parse(values.get(libraryKey)).version,1);
  const fresh=new BrowserAdapter();assert.deepEqual(fresh.library.books[0].tags,ids);
  await adapter.progress({...adapter.library.books[0],page:2,lastOpened:123});
  assert.deepEqual(adapter.library.books[0].tags,ids);
  const renamed=renameTag(adapter.library,ids[0],'中文研究');await adapter.commit(renamed);
  const reopened=new BrowserAdapter();assert.equal(reopened.library.version,2);
  assert.deepEqual(reopened.library.books[0].tags,ids);assert.equal(reopened.library.books[0].page,2);
  assert.equal(filterBooks(reopened.library.books,{query:'中文研究 reading'},reopened.library.tags)[0].id,'a');
});

test('renaming a local tag cannot change metadata already managed by the shared library',async t=>{
  const values=storage(t,legacy());values.set('leaf-shared-metadata:a','shared-a');
  const adapter=new BrowserAdapter(),before=values.get(libraryKey),id=adapter.library.books[0].tags[0];
  await assert.rejects(adapter.commit(renameTag(adapter.library,id,'Changed')),/managed by the shared library/);
  assert.equal(values.get(libraryKey),before);
});
