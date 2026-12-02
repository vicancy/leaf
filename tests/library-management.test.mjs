import test from 'node:test';
import assert from 'node:assert/strict';
import { ensureTagCatalog, createTag, renameTag, colorTag, deleteTag, setBookTag, setBookShelf, moveBook, toggleFilter, commitLibraryUpdate, tagInk } from '../src/shared/library-management.js';
import { filterBooks, readLibrary, createShelf } from '../src/shared/library-model.js';
import names from './fixtures/library-names.json' with {type:'json'};
import { popoverPosition } from '../src/shared/library-controls.js';

function fixture() {
  let count=0;
  return ensureTagCatalog({version:1,shelves:[{id:'study',name:'Study'},{id:'later',name:'Later'},{id:'work',name:'Work'}],books:[
    {id:'a',title:'中文书',filename:'中文书.pdf',folder:'C:/Books',tags:[' 阅读 ','Type'],shelves:['study','work'],lastOpened:20,page:3,added:1},
    {id:'b',title:'Book B',filename:'B.pdf',folder:'C:/Books',tags:['阅读'],shelves:['study'],finished:true,lastOpened:10,added:2},
    {id:'c',title:'Book C',filename:'C.pdf',folder:'C:/Downloads',tags:[],shelves:[],lastOpened:0,added:3},
  ]},()=>`t${++count}`);
}
const ids=books=>books.map(book=>book.id);

test('tag creation and rename accept 60 Unicode code points and reject 61',()=>{
  for(const {character,count,valid} of names){
    const name=character.repeat(count);
    if(valid){
      const library=createTag(fixture(),name,'unicode');
      assert.equal(library.tags.at(-1).name,name);
      assert.equal(renameTag(library,'unicode',name+' ').tags.at(-1).name,name);
      assert.equal(createShelf([],name,'unicode')[0].name,name);
    }else{
      assert.throws(()=>createTag(fixture(),name,'invalid'));
      assert.throws(()=>renameTag(fixture(),'t1',name));
      assert.throws(()=>createShelf([],name,'invalid'));
    }
  }
});

test('existing named tags gain one shared catalog and keep their stable IDs after reload',()=>{
  const original=fixture();assert.equal(original.tags.length,2);
  const reloaded=ensureTagCatalog(readLibrary({getItem:()=>JSON.stringify(original)},'library',{}));
  assert.deepEqual(reloaded,original);
  assert.deepEqual(original.books[0].tags,['t1','t2']);
  assert.equal(original.version,2);
});

test('custom tags can be assigned, renamed, colored and removed without changing PDF identity',()=>{
  const original=fixture();
  let next=createTag(original,' 自定义标签 ','custom');
  next=setBookTag(next,'a','custom',true);next=setBookTag(next,'b','custom',true);
  const relationships=next.books;next=renameTag(next,'custom','写作');assert.equal(next.books,relationships);next=colorTag(next,'custom','#806050');
  assert.equal(next.tags.find(tag=>tag.id==='custom').name,'写作');
  assert.deepEqual(ids(filterBooks(next.books,{filters:[{kind:'tag',value:'custom'}]},next.tags)),['a','b']);
  next=setBookTag(next,'a','custom',false);
  assert.ok(!next.books[0].tags.includes('custom'));assert.ok(next.books[1].tags.includes('custom'));
  next=deleteTag(next,'custom');assert.ok(next.books.every(book=>!book.tags.includes('custom')));
  for(const field of ['filename','folder','id','page'])assert.equal(next.books[0][field],original.books[0][field]);
  assert.equal(original.tags.length,2);assert.equal(original.books[0].tags.length,2);
  assert.throws(()=>createTag(original,'ＴＹＰＥ','dup'),/already exists/);
  assert.throws(()=>renameTag(original,'t1',' type '),/already exists/);
  assert.throws(()=>createTag(original,'  ','empty'),/name/);
  assert.throws(()=>colorTag(original,'t1','url(bad)'),/color/);
});

test('moving from a shelf replaces that membership; adding/removing retains other memberships',()=>{
  const original=fixture();
  let next=moveBook(original,'a','later','study');
  assert.deepEqual(next.books[0].shelves,['work','later']);
  assert.deepEqual(ids(filterBooks(next.books,{shelf:'study'})),['b']);
  next=setBookShelf(next,'a','study',true);next=setBookShelf(next,'a','work',false);
  assert.deepEqual(next.books[0].shelves,['later','study']);
  assert.deepEqual(moveBook(next,'a','work').books[0].shelves,['work']);
  assert.deepEqual(original.books[0].shelves,['study','work']);
  assert.equal(next.books[0].folder,'C:/Books');assert.equal(next.books[0].page,3);
});

test('filters combine alternatives within a field and intersect fields, query and navigation',()=>{
  const library=fixture();
  let filters=toggleFilter([],'tag','t1');filters=toggleFilter(filters,'tag','');
  assert.deepEqual(ids(filterBooks(library.books,{filters},library.tags)),['a','b','c']);
  filters=toggleFilter(filters,'status','unread');
  assert.deepEqual(ids(filterBooks(library.books,{filters},library.tags)),['c']);
  filters=toggleFilter(filters,'status','finished');
  assert.deepEqual(ids(filterBooks(library.books,{filters},library.tags)),['b','c']);
  filters=toggleFilter(filters,'shelf','study');
  assert.deepEqual(ids(filterBooks(library.books,{filters},library.tags)),['b']);
  filters=toggleFilter(filters,'shelf','study');filters=toggleFilter(filters,'shelf','');
  assert.deepEqual(ids(filterBooks(library.books,{filters},library.tags)),['c']);
  assert.deepEqual(ids(filterBooks(library.books,{filters,folder:'C:/Books'},library.tags)),[]);
  assert.deepEqual(ids(filterBooks(library.books,{query:'中文',filters:[{kind:'tag',value:'t1'}]},library.tags)),['a']);
});

test('failed immediate saves roll back state; a retry survives serialization and reload',()=>{
  const original=fixture();let blocked=true,saved;
  const adapter={library:original,save(){if(blocked)throw new Error('quota');saved=JSON.stringify(this.library);}};
  const next=setBookTag(original,'c','t1',true);
  assert.throws(()=>commitLibraryUpdate(adapter,next),/quota/);assert.equal(adapter.library,original);
  blocked=false;commitLibraryUpdate(adapter,next);
  assert.deepEqual(readLibrary({getItem:()=>saved},'library',original).books[2].tags,['t1']);
});

test('tag text meets 4.5:1 contrast even for custom middle-tone colors',()=>{
  const luminance=hex=>{
    const rgb=[1,3,5].map(i=>parseInt(hex.slice(i,i+2),16)/255).map(value=>value<=.04045?value/12.92:((value+.055)/1.055)**2.4);
    return rgb[0]*.2126+rgb[1]*.7152+rgb[2]*.0722;
  };
  for(const color of ['#e9e1ce','#000000','#ffffff','#808080','#777777','#cc0000','#228855','#806050']) {
    const values=[luminance(color),luminance(tagInk(color))].sort((a,b)=>b-a);
    assert.ok((values[0]+.05)/(values[1]+.05)>=4.5,color);
  }
});

test('anchored menus stay within viewport edges and flip above low rows',()=>{
  assert.deepEqual(popoverPosition({left:980,top:670,bottom:700},320,300,1024,768),{left:696,top:364});
  assert.deepEqual(popoverPosition({left:5,top:2,bottom:30},320,180,400,600),{left:8,top:36});
});
