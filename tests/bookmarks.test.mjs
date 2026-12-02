import test from 'node:test';
import assert from 'node:assert/strict';
import { normalizeBookmarks,upsertBookmark,findBookmarks,readStoredBookmarks,writeStoredBookmarks } from '../src/bookmarks.js';

test('bookmarks add and edit one entry per page, keep notes and sort by page',()=>{
  const original=[{page:7,title:'Conclusion',note:'Read again'}];
  const first=upsertBookmark(original,{page:2,title:'  中文章节  ',note:' 第一行\n第二行 '});
  const edited=upsertBookmark(first,{page:2,title:'',note:'修改后的备注'});
  assert.deepEqual(first.map(item=>item.page),[2,7]);assert.equal(edited.length,2);
  assert.deepEqual(edited[0],{page:2,title:'Page 2',note:'修改后的备注'});
  assert.equal(first[0].title,'中文章节');assert.equal(original.length,1);
  assert.deepEqual(findBookmarks(first,'中文 第二行'),[first[0]]);assert.deepEqual(findBookmarks(first,'conclusion AGAIN'),[first[1]]);
});
test('stored bookmarks remain separate per document and corrupt data cannot silently overwrite a list',()=>{
  const map=new Map(),storage={getItem:key=>map.get(key)??null,setItem:(key,value)=>map.set(key,value)};
  writeStoredBookmarks(storage,'book-a',[{page:2,title:'中文',note:'备注'}]);
  writeStoredBookmarks(storage,'book-b',[{page:1,title:'Start',note:''}]);
  assert.equal(readStoredBookmarks(storage,'book-a')[0].note,'备注');
  writeStoredBookmarks(storage,'book-a',[]);assert.deepEqual(readStoredBookmarks(storage,'book-a'),[]);
  assert.equal(readStoredBookmarks(storage,'book-b').length,1);
  storage.setItem('book-a','broken json');assert.throws(()=>readStoredBookmarks(storage,'book-a'));
  assert.equal(storage.getItem('book-a'),'broken json');
  assert.throws(()=>normalizeBookmarks([{page:0,title:'Invalid',note:''}]));
  assert.throws(()=>normalizeBookmarks([{page:1,title:'First',note:''},{page:1,title:'Duplicate',note:''}]));
});
