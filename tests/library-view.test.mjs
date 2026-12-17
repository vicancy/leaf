import test from 'node:test';
import assert from 'node:assert/strict';
import { readViewPreferences, saveViewPreferences, clearLibraryFilters, emptyLibraryView, bookDetail } from '../src/shared/library-view.js';

test('library presentation and closed folders survive reloading without saving document state', () => {
  const entries=new Map(), storage={getItem:key=>entries.get(key),setItem:(key,value)=>entries.set(key,value)};
  const state={layout:'grid',sort:'title',collapsed:true,closedFolders:['Documents','中文书架'],expandedFolders:['C:/Books/中文'],libraryWidth:320,readerWidth:360,notesWidth:400,toolbarLayout:'vertical',toolbarVisible:false,hideWhitespace:true,book:{source:'private.pdf'},query:'temporary search'};
  saveViewPreferences(storage,state);
  assert.deepEqual(readViewPreferences(storage),{layout:'grid',sort:'title',collapsed:true,closedFolders:['Documents','中文书架'],expandedFolders:['C:/Books/中文'],libraryWidth:320,readerWidth:360,notesWidth:400,toolbarLayout:'vertical',toolbarVisible:false,hideWhitespace:true});
  assert.ok(![...entries.values()][0].includes('private.pdf'));
  assert.ok(![...entries.values()][0].includes('temporary search'));
});

test('narrow screens start with the sidebar closed; saved choices and corrupt storage are handled', () => {
  assert.equal(readViewPreferences({getItem:()=>null},true).collapsed,true);
  assert.equal(readViewPreferences({getItem:()=>'{broken'},false).collapsed,false);
  const restored=readViewPreferences({getItem:()=>JSON.stringify({collapsed:false,layout:'invalid',sort:'bad',closedFolders:['Books',23,'Books']})},true);
  assert.deepEqual(restored,{layout:'list',sort:'recent',collapsed:false,closedFolders:['Books'],expandedFolders:[],libraryWidth:248,readerWidth:300,notesWidth:320,toolbarLayout:'horizontal',toolbarVisible:true,hideWhitespace:false});
});

test('clearing search and status preserves the current folder, shelf and sort', () => {
  const state={query:'中文',status:'unread',scope:'all',folder:'Books/Research',shelf:'study',sort:'title'};
  assert.deepEqual(clearLibraryFilters(state),{...state,query:'',status:'all',filters:[]});
  assert.equal(state.query,'中文');
});

test('empty shelves, empty favorites and filtered-out books offer distinct recovery actions', () => {
  assert.equal(emptyLibraryView({shelf:'new'}).action,'browse');
  assert.equal(emptyLibraryView({shelf:'new',query:'missing'}).action,'clear');
  assert.equal(emptyLibraryView({scope:'favorites'}).action,'browse');
  assert.equal(emptyLibraryView({status:'finished'}).action,'clear');
  assert.equal(emptyLibraryView({}).action,'open');
});

test('book details keep sample status, actual page count and Chinese tags concise', () => {
  assert.equal(bookDetail({source:'sample',pages:2,tags:['read','essay','extra']},[{id:'read',name:'阅读'},{id:'essay',name:'Essays'}]),'Sample PDF · 2 pages · 阅读 · Essays');
  assert.equal(bookDetail({source:'local',pages:0,tags:[]}),'PDF');
});
