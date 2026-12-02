import test from 'node:test';
import assert from 'node:assert/strict';
import {duplicateBatches,duplicatePlan,duplicateSummary,shortestName} from '../src/shared/duplicate-plans.js';
const file=(id,name,folder='D:\\Books',protectedData=false)=>({id,name,folder,path:folder+'\\'+name,size:1024,reading:{protected:protectedData}});
const group=(id,files)=>({id,files,folders:[...new Set(files.map(f=>f.folder))]});

test('sixty ordinary groups produce one bulk plan without individual selections',()=>{
  const groups=Array.from({length:60},(_,i)=>group(String(i),[file('a'+i,'Book (1).pdf'),file('b'+i,'Book.pdf','C:\\Downloads')]));
  const result=duplicateSummary(groups,{folder:'D:\\Books',names:'shorter'},new Map());
  assert.equal(result.count,60);assert.equal(result.aside,0);
  assert(result.ready.every(({plan})=>plan.finalName==='Book.pdf'&&plan.keepId.startsWith('a')));
});
test('shortest name is independent of location, keeps equal-length names, and never truncates Unicode',()=>{
  const a=file('a','深入理解计算机系统_扫描.pdf'),b=file('b','深入理解计算机系统.pdf','C:\\Downloads');
  assert.equal(duplicatePlan(group('0',[a,b]),{folder:a.folder,names:'shorter'}).finalName,b.name);
  assert.equal(shortestName([file('c','书甲.pdf'),file('d','书乙.pdf')],file('d','书乙.pdf')),'书乙.pdf');
});
test('reading data overrides folder preference; multiple protected copies are kept aside',()=>{
  const a=file('a','Book.pdf'),b=file('b','Copy.pdf','C:\\Downloads',true);
  assert.equal(duplicatePlan(group('0',[a,b]),{folder:a.folder,names:'keep'}).keepId,'b');
  assert.deepEqual(duplicatePlan(group('0',[{...a,reading:{protected:true}},b]),{}),{selected:[],reason:'reading'});
});
test('global rules preserve an off-page manual decision and a custom filename',()=>{
  const g=group('21',[file('a','Long.pdf'),file('b','Book.pdf','C:\\Downloads')]);
  const overrides=new Map([['21',{keepId:'a',selected:['b'],finalName:'My title.pdf'}]]);
  const result=duplicateSummary([g],{folder:'C:\\Downloads',names:'keep'},overrides);
  assert.deepEqual(result.ready[0].plan,{keepId:'a',selected:['b'],finalName:'My title.pdf',custom:true});
  overrides.set('21',{selected:[],reason:'manual'});
  assert.equal(duplicateSummary([g],{names:'shorter'},overrides).count,0);
});
test('same-folder shortest copy is retained; a protected long name never overwrites its sibling',()=>{
  const a=file('a','Long book.pdf'),b=file('b','Book.pdf');
  assert.equal(duplicatePlan(group('0',[a,b]),{batchFolder:a.folder,names:'shorter'}).keepId,'b');
  const p=duplicatePlan(group('0',[{...a,reading:{protected:true}},b]),{batchFolder:a.folder,names:'shorter'});
  assert.equal(p.reason,'name-conflict');assert.equal(p.selected.length,0);
});
test('manual naming only sets aside differing filenames and does not block ordinary groups',()=>{
  const groups=[group('0',[file('a','Book.pdf'),file('b','Copy.pdf','C:\\Downloads')]),group('1',[file('c','Same.pdf'),file('d','Same.pdf','C:\\Downloads')])];
  assert.equal(duplicateSummary(groups,{folder:'D:\\Books',names:'manual'},new Map()).count,1);
});

test('a library root covers nested folders but never matches a sibling prefix',()=>{
  const g=group('root',[file('outside','Book.pdf','D:\\Books-old'),file('inside','Book.pdf','D:\\Books\\中文\\Research')]);
  for(const folder of ['D:\\Books','d:/books/','D:\\'])assert.equal(duplicatePlan(g,{folder,names:'keep'}).keepId,folder==='D:\\'?'outside':'inside');
  assert.deepEqual(duplicatePlan(g,{folder:'E:\\Library',names:'keep'}),{selected:[],reason:'location'});
});

test('a chosen UNC root includes its descendants without matching another share',()=>{
  const g=group('unc',[file('outside','Book.pdf','\\\\Server\\Share-backup\\Library'),file('inside','Book.pdf','\\\\SERVER\\Share\\Library\\Papers')]);
  assert.equal(duplicatePlan(g,{folder:'//server/share/',names:'keep'}).keepId,'inside');
});

test('root preferences preserve reading data and manual overrides; legacy preferences do not silently select copies',()=>{
  const a=file('a','Book.pdf','D:\\Books\\Papers'),b=file('b','Book.pdf','C:\\Downloads',true),g=group('0',[a,b]);
  assert.equal(duplicatePlan(g,{folder:'D:\\Books',names:'keep'}).keepId,'b');
  assert.equal(duplicatePlan(g,{folder:'D:\\Books'},{selected:[],reason:'manual'}).selected.length,0);
  const saved=group('1',[file('child','Book.pdf','D:\\Books\\Child'),file('parent','Book.pdf','D:\\Books')]);saved.keepFolder='D:\\Books';
  assert.deepEqual(duplicatePlan(saved,{names:'keep'}),{selected:[],reason:'location'});
});

test('45 library groups and 12 work groups can be chosen independently, leaving three untouched',()=>{
  const groups=Array.from({length:60},(_,i)=>group(String(i),i<45?
    [file(`a${i}`,`Long title ${i}.pdf`,`D:\\Books\\Subject${i%3}`),file(`b${i}`,`Book ${i}.pdf`,'C:\\Downloads')]:i<57?
    [file(`a${i}`,`Long title ${i}.pdf`,'D:\\Work'),file(`b${i}`,`Book ${i}.pdf`,'E:\\Backup')]:
    [file(`a${i}`,'Long.pdf',`D:\\Other${i}`),file(`b${i}`,'Book.pdf',`E:\\Other${i}`)]));
  const rules={folder:'D:\\Books',names:'shorter'},overrides=new Map(),choices=new Map();
  let result=duplicateSummary(groups,rules,overrides,choices);
  assert.equal(result.ready.length,45);assert.equal(result.pending,15);assert.equal(result.library,45);
  assert.deepEqual(result.batches.map(batch=>batch.groups.length),[12,1,1,1]);
  choices.set(result.batches[0].id,'D:\\Work');
  result=duplicateSummary(groups,rules,overrides,choices);
  assert.equal(result.ready.length,57);assert.equal(result.count,57);assert.equal(result.pending,3);assert.equal(result.untouched,3);
  assert(result.ready.every(({plan})=>plan.keepId.startsWith('a')&&plan.finalName.startsWith('Book')));
  // Changing the root only changes its matching groups; chosen work locations survive.
  result=duplicateSummary(groups,{folder:'F:\\Missing',names:'shorter'},overrides,choices);
  assert.equal(result.ready.length,12);assert.equal(result.pending,48);assert.equal(result.matching,0);
  choices.clear();assert.equal(duplicateSummary(groups,rules,overrides,choices).ready.length,45);
});

test('batches match exact normalized location combinations without widening to ancestors',()=>{
  const groups=[
    group('a',[file('a1','A.pdf','D:\\Books'),file('a2','A.pdf','C:\\Downloads')]),
    group('b',[file('b1','B.pdf','c:/DOWNLOADS/'),file('b2','B.pdf','d:\\books'),file('b3','B copy.pdf','D:\\Books')]),
    group('c',[file('c1','C.pdf','D:\\Books\\Nested'),file('c2','C.pdf','C:\\Downloads')]),
    group('d',[file('d1','D.pdf','D:\\Books-old'),file('d2','D.pdf','C:\\Downloads')]),
    group('e',[file('e1','E.pdf','D:\\Books'),file('e2','E.pdf','C:\\Downloads'),file('e3','E.pdf','E:\\Backup')])];
  const batches=duplicateBatches(groups);
  assert.equal(batches.length,4);assert.deepEqual(batches[0].groups.map(group=>group.id),['a','b']);
  assert.equal(duplicateBatches(groups,'D:\\Books').length,1);
  const summary=duplicateSummary(groups,{names:'keep'},new Map(),new Map([[batches[0].id,'D:\\Books']]));
  assert.deepEqual(summary.ready.map(({group})=>group.id),['a','b']);assert.equal(summary.pending,3);
  assert.equal(summary.count,3);
});

test('location choices never discard protected data and manual groups leave batch scope',()=>{
  const groups=[
    group('a',[file('a1','Book.pdf'),file('a2','Book.pdf','C:\\Downloads',true)]),
    group('b',[file('b1','Book.pdf','D:\\Books',true),file('b2','Book.pdf','C:\\Downloads',true)]),
    group('c',[file('c1','Book.pdf'),file('c2','Book.pdf','C:\\Downloads')])];
  const overrides=new Map([['c',{keepId:'c2',selected:['c1'],finalName:'My name.pdf'}]]);
  const batches=duplicateBatches(groups,'',overrides);
  assert.deepEqual(batches[0].groups.map(group=>group.id),['a']);
  const choices=new Map([[batches[0].id,'D:\\Books']]);
  const result=duplicateSummary(groups,{names:'shorter'},overrides,choices);
  assert.equal(result.batches[0].readingPriority,1);
  assert.deepEqual(result.ready.map(({plan})=>plan.keepId),['a2','c2']);
  assert.deepEqual(result.ready.flatMap(({plan})=>plan.selected),['a1','c1']);
  assert.equal(result.aside,1);assert.equal(result.ready[1].plan.finalName,'My name.pdf');
});

test('same-folder batches require one explicit choice and keep the shortest-named copy',()=>{
  const groups=['a','b'].map(id=>group(id,[file(id+'1','Long name.pdf'),file(id+'2','Book.pdf')]));
  let result=duplicateSummary(groups,{names:'shorter'},new Map());
  assert.equal(result.pending,2);assert.equal(result.count,0);assert.equal(result.batches.length,1);
  result=duplicateSummary(groups,{names:'shorter'},new Map(),new Map([[result.batches[0].id,'D:\\Books']]));
  assert.deepEqual(result.ready.map(({plan})=>plan.keepId),['a2','b2']);assert.equal(result.count,2);
});
