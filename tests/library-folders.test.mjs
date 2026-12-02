import test from 'node:test';
import assert from 'node:assert/strict';
import { buildFolderTree, folderExpanded } from '../src/shared/library-folders.js';
import { filterBooks } from '../src/shared/library-model.js';

test('folders start near PDFs and merge overlapping groups without losing counts or filter paths',()=>{
  const roots=buildFolderTree([
    {path:'C:/Program Files/Adobe/Acrobat',count:53},
    {path:'C:/Program Files/Adobe/Reader',count:5},
    {path:'C:/Program Files',count:2},
    {path:'C:\\书库\\中文阅读与批注',count:4},
    {path:'c:/program files/Adobe/Reader/',count:1},
  ]);
  assert.equal(roots.some(node=>node.path==='C:/'),false);
  assert.equal(roots.reduce((sum,node)=>sum+node.count,0),65);
  const program=roots.find(node=>node.name==='Program Files');
  assert.equal(program.count,61);
  const adobe=program.children[0];assert.equal(adobe.name,'Adobe');assert.equal(adobe.count,59);
  assert.deepEqual(adobe.children.map(({name,count})=>({name,count})),[{name:'Acrobat',count:53},{name:'Reader',count:6}]);
  assert.equal(roots.find(node=>node.name==='书库/中文阅读与批注').path,'C:/书库/中文阅读与批注');
  const books=['C:/Program Files','C:/Program Files/Adobe/Reader','C:/Program Files Extra'].map((folder,i)=>({id:String(i),title:folder,folder,tags:[],shelves:[]}));
  assert.equal(filterBooks(books,{folder:program.path}).length,2);
});

test('filesystem roots are omitted unless they contain PDFs directly; relative and UNC paths remain usable',()=>{
  const tree=buildFolderTree([{path:'C:/',count:2},{path:'//server/share/中文',count:3},{path:'/Books/Notes',count:1},{path:'Documents/Essays',count:4}]);
  assert.equal(tree.find(n=>n.name==='C:').count,2);
  assert.equal(tree.find(n=>n.name==='中文').path,'//server/share/中文');
  assert.equal(tree.find(n=>n.name==='Books/Notes').path,'/Books/Notes');
  assert.equal(tree.find(n=>n.name==='Documents/Essays').path,'Documents/Essays');
});

test('single-child chains share a row but direct PDFs and branching points keep their own level',()=>{
  const [root]=buildFolderTree([{path:'C:/Users/Me/Documents/Library/Research/Essays',count:2}]);
  assert.equal(root.name,'Library/Research/Essays');assert.equal(root.path,'C:/Users/Me/Documents/Library/Research/Essays');assert.equal(root.count,2);
  assert.equal(root.children.length,0);
  const [direct]=buildFolderTree([{path:'C:/Books',count:1},{path:'C:/Books/Only/Deep',count:2}]);
  assert.equal(direct.path,'C:/Books');assert.equal(direct.children[0].name,'Only/Deep');assert.equal(direct.count,3);assert.equal(direct.children[0].count,2);
  const merged=buildFolderTree([{path:'C:/Books/Study/A',count:2},{path:'C:/Books/Study/B/C',count:3}]);
  assert.equal(merged.length,1);assert.equal(merged[0].path,'C:/Books/Study');assert.equal(merged[0].count,5);
  assert.deepEqual(merged[0].children.map(node=>node.name),['A','B/C']);
});

test('AppData/Local preserves selection aliases, descendants and the exact folder filter',()=>{
  const folders=[{path:'C:/Users/me/AppData/Local/Cache',count:2},{path:'C:/Users/me/AppData/Local/State',count:3}];
  const [root]=buildFolderTree(folders);
  assert.equal(root.name,'AppData/Local');assert.equal(root.path,'C:/Users/me/AppData/Local');
  assert.deepEqual(root.mergedPaths,['C:/Users/me/AppData','C:/Users/me/AppData/Local']);
  assert.deepEqual(root.children.map(node=>[node.name,node.count]),[['Cache',2],['State',3]]);
  const books=[...folders.map(({path},i)=>({id:String(i),title:'PDF',folder:path,tags:[],shelves:[]})),{id:'outside',title:'PDF',folder:'C:/Users/me/AppData/LocalOther',tags:[],shelves:[]}];
  assert.deepEqual(filterBooks(books,{folder:root.path}).map(book=>book.id),['0','1']);
});

test('roots start open, nested folders open on demand, and saved choices are respected',()=>{
  const state={closedFolders:['C:'],expandedFolders:['D:/Books']};
  assert.equal(folderExpanded('C:/',0,state),false);
  assert.equal(folderExpanded('D:/',0,state),true);
  assert.equal(folderExpanded('D:/Books',1,state),true);
  assert.equal(folderExpanded('D:/Books/中文',2,state),false);
});
