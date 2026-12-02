import test from 'node:test';
import assert from 'node:assert/strict';
import * as lib from 'pdf-lib';
import { getDocument } from 'pdfjs-dist/legacy/build/pdf.mjs';
import { parseTags, collectIdeas, filterIdeas, applyIdeaChange } from '../src/ideas.js';
import { exportAnnotatedPdf, readPdfIdeas } from '../src/pdf-annotations.js';

test('tags are optional, Unicode-friendly and deduplicated without forcing single-word labels', () => {
  assert.deepEqual(parseTags(), []);
  assert.deepEqual(parseTags(' #Research, research, 中文，Follow up; 中文 '), ['Research','中文','Follow up']);
});

test('search combines content, tags, type and page filters without changing original order', () => {
  const ideas = [
    { id:'a', page:2, type:'note', comment:'中文想法', tags:['Research'], created:2 },
    { id:'b', page:1, type:'Highlight', text:'A useful quote', tags:['Research'], created:1 },
    { id:'c', page:2, type:'Text', comment:'Next step', tags:[], created:3 },
  ];
  assert.deepEqual(filterIdeas(ideas, { query:'中文 research', tag:'research', page:2, type:'note' }).map(x=>x.id), ['a']);
  assert.deepEqual(filterIdeas(ideas, { type:'note', sort:'newest' }).map(x=>x.id), ['c','a']);
  assert.deepEqual(filterIdeas(ideas, { query:'missing' }), []);
  assert.deepEqual(ideas.map(x=>x.id), ['a','b','c']);
});

test('add, edit, delete and tag changes undo and redo with their original positions', () => {
  const a = { id:'a', comment:'First' }, b = { id:'b', comment:'Second' };
  const edited = { ...a, comment:'Edited', tags:['Review'] };
  const change = { before:a, after:edited, index:0 };
  let marks = applyIdeaChange([a,b], change);
  assert.deepEqual(marks, [edited,b]);
  assert.deepEqual(applyIdeaChange(marks, change, true), [a,b]);
  const removal = { before:edited, after:null, index:0 };
  marks = applyIdeaChange(marks, removal);
  assert.deepEqual(marks, [b]);
  assert.deepEqual(applyIdeaChange(marks, removal, true), [edited,b]);
  const addition = { before:null, after:a, index:1 };
  assert.deepEqual(applyIdeaChange(applyIdeaChange([b], addition), addition, true), [b]);
});

test('optional tags and edited existing notes survive actual PDF save and reopen without duplicates', async () => {
  const document = await lib.PDFDocument.create();
  document.addPage([600,800]);document.addPage([800,600]);
  const source = await document.save();
  const note = { id:'note', type:'note', page:2, point:[80,100], comment:'原始想法', tags:['研究','Follow up'], color:'#edc74c' };
  const first = await exportAnnotatedPdf(source, [note], lib);
  const baseline = readPdfIdeas(await lib.PDFDocument.load(first), lib);
  assert.equal(baseline.length,1);
  assert.deepEqual(baseline[0].tags,['研究','Follow up']);
  const patch = { id:baseline[0].id, type:'existing', page:2, annotationIndex:baseline[0].annotationIndex, comment:'修改后的想法', tags:['已读'] };
  assert.equal(collectIdeas(baseline,[patch])[0].type,'Text');
  const edited = await exportAnnotatedPdf(first,[patch],lib);
  const reopened = readPdfIdeas(await lib.PDFDocument.load(edited),lib);
  assert.equal(reopened.length,1);assert.equal(reopened[0].comment,'修改后的想法');assert.deepEqual(reopened[0].tags,['已读']);
  const task = getDocument({data:edited.slice()});const parsed = await task.promise;
  const annotations = await (await parsed.getPage(2)).getAnnotations();
  assert.equal(annotations.length,1);assert.equal(annotations[0].contentsObj.str,'修改后的想法');assert.ok(annotations[0].hasAppearance);
  await task.destroy();
  const cleared = await exportAnnotatedPdf(first,[{...patch,tags:[]}],lib);
  assert.deepEqual(readPdfIdeas(await lib.PDFDocument.load(cleared),lib)[0].tags,[]);
  const undone = await exportAnnotatedPdf(first,[],lib);
  assert.deepEqual(readPdfIdeas(await lib.PDFDocument.load(undone),lib)[0].tags,['研究','Follow up']);
});

test('review keeps Chinese excerpts separate from thoughts through PDF saves, edits and clearing', async () => {
  const pdf=await lib.PDFDocument.create();pdf.addPage([400,500]);
  const marks=[
    {id:'a',type:'highlight',page:1,color:'#edc74c',quads:[[[40,400],[200,400],[40,380],[200,380]]],text:'值得重读的原文',comment:'我的理解',tags:['复习']},
    {id:'b',type:'underline',page:1,color:'#315bdc',quads:[[[40,300],[200,300],[40,280],[200,280]]],text:'只有摘录，没有评论'},
  ];
  const first=await exportAnnotatedPdf(await pdf.save(),marks,lib);
  const ideas=readPdfIdeas(await lib.PDFDocument.load(first),lib);
  assert.equal(ideas[0].text,marks[0].text);assert.equal(ideas[0].comment,'我的理解');
  assert.equal(ideas[1].text,marks[1].text);assert.equal(ideas[1].comment,'');
  for(const comment of ['新的理解','']){
    const edited=await exportAnnotatedPdf(first,[{id:ideas[0].id,type:'existing',page:1,annotationIndex:0,comment,tags:['回顾']}],lib);
    const reopened=readPdfIdeas(await lib.PDFDocument.load(edited),lib);
    assert.equal(reopened.length,2);assert.equal(reopened[0].text,marks[0].text);assert.equal(reopened[0].comment,comment);
    assert.deepEqual(reopened[0].tags,['回顾']);
    assert.equal(filterIdeas(reopened,{query:'值得重读 回顾'}).length,1);
  }
});
