import test from 'node:test';
import assert from 'node:assert/strict';
import searchContract from './fixtures/library-search.json' with {type:'json'};
import { filterBooks, createShelf, readLibrary } from '../src/shared/library-model.js';

const books=[
  {id:'a',title:'设计笔记',filename:'设计笔记.pdf',folder:'C:/Books/Research',tags:['cn','type'],shelves:['study'],favorite:true,page:2,pages:10,lastOpened:30,added:10},
  {id:'b',title:'Paper & Light',filename:'Paper.pdf',folder:'C:/Books/Research notes',tags:['design'],shelves:[],favorite:false,page:1,pages:20,lastOpened:0,added:20},
  {id:'c',title:'Attention',filename:'Attention.pdf',folder:'C:/Books/Research/Essays',tags:['cn'],shelves:['study'],favorite:true,finished:true,lastOpened:10,added:30},
];
const tags=[{id:'cn',name:'中文'},{id:'type',name:'Typography'},{id:'design',name:'Design'}];
test('library search satisfies the shared native/browser contract',()=>{
  const rows=searchContract.documents.map((item,id)=>({...item,id,title:item.filename.slice(0,-4),folder:'',shelves:[]}));
  const catalog=[...new Set(rows.flatMap(book=>book.tags))].map(name=>({id:name,name}));
  for(const {query,expected} of searchContract.cases)assert.deepEqual(filterBooks(rows,{query},catalog).map(book=>book.filename).sort(),[...expected].sort(),query);
});
test('search matches Chinese and multiple terms across filename, folder and tags',()=>{
  assert.deepEqual(filterBooks(books,{query:'中文 typography'},tags).map(b=>b.id),['a']);
  assert.deepEqual(filterBooks(books,{query:'ＰＡＰＥＲ design'},tags).map(b=>b.id),['b']);
  assert.equal(filterBooks(books,{query:'no such book'}).length,0);
});
test('folder selection includes descendants, respects boundaries and Windows separators',()=>{
  assert.deepEqual(filterBooks(books,{folder:'c:\\books\\research\\'}).map(b=>b.id),['a','c']);
  assert.deepEqual(filterBooks(books,{folder:'C:/Books/Research',shelf:'study',status:'finished'}).map(b=>b.id),['c']);
});
test('filters compose and sorting never mutates the source library',()=>{
  assert.deepEqual(filterBooks(books,{scope:'favorites',status:'reading'}).map(b=>b.id),['a']);
  assert.deepEqual(filterBooks(books,{status:'unread',sort:'added'}).map(b=>b.id),['b']);
  assert.deepEqual(filterBooks(books,{sort:'added'}).map(b=>b.id),['c','b','a']);
  assert.deepEqual(books.map(b=>b.id),['a','b','c']);
});
test('shelves reject empty and duplicate names without changing the existing set',()=>{
  const shelves=[{id:'study',name:'Reading'}];
  assert.throws(()=>createShelf(shelves,' reading ','other'),/already exists/);
  assert.throws(()=>createShelf(shelves,'  ','other'),/name/);
  assert.equal(createShelf(shelves,' 中文阅读 ','cn')[1].name,'中文阅读');assert.equal(shelves.length,1);
});
test('preview library survives reload; unavailable or corrupt storage restores independent seed data',()=>{
  const fallback={version:1,books,shelves:[]},memory=new Map(),storage={getItem:key=>memory.get(key)};
  memory.set('library',JSON.stringify({...fallback,books:[{...books[0],shelves:['later'],tags:['cn'],favorite:true,finished:false}]}));
  assert.deepEqual(readLibrary(storage,'library',fallback).books[0].tags,['cn']);
  memory.set('library','{broken');const recovered=readLibrary(storage,'library',fallback);recovered.books.pop();assert.equal(fallback.books.length,3);
  assert.equal(readLibrary({getItem(){throw Error('blocked');}},'library',fallback).books.length,3);
});
