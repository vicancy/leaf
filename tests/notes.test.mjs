import test from 'node:test';
import assert from 'node:assert/strict';
import * as lib from 'pdf-lib';
import { getDocument } from 'pdfjs-dist/legacy/build/pdf.mjs';
import { regionNote, noteAnchor, notePopupPosition, isNote, groupNotes, groupNotesByPage } from '../src/notes.js';
import { nativeViewport } from '../src/desktop/pdf-reader.js';
import { exportAnnotatedPdf, readPdfIdeas } from '../src/pdf-annotations.js';
import { filterIdeas } from '../src/ideas.js';

test('area notes clamp reverse drags and ignore accidental clicks in native coordinates',()=>{
  const viewport=nativeViewport({width:400,height:600},2);
  const note=regionNote(viewport,[600,800],[-20,-10],'#89b6e4',2);
  assert.deepEqual(note.quads,[[[0,0],[.75,0],[0,2/3],[.75,2/3]]]);
  assert.equal(note.region,true);assert.equal(note.page,2);assert.equal(note.screenshot,undefined);
  assert.equal(regionNote(viewport,[10,10],[13,15],'#e3b552',1),null);
});

test('area and popup anchors follow crop, zoom and all page rotations',async()=>{
  const source=await lib.PDFDocument.create();const sourcePage=source.addPage([440,680]);sourcePage.setCropBox(20,30,400,600);
  const task=getDocument({data:await source.save()});const pdf=await task.promise;const page=await pdf.getPage(1);
  for(const rotation of [0,90,180,270]){
    const viewport=page.getViewport({scale:1.5,rotation});
    const note=regionNote(viewport,[20,50],[200,150],'#b8a0d5',1);
    assert.deepEqual(noteAnchor(note,viewport),[20,50]);
  }
  const bounds={left:20,top:100,right:620,bottom:800};
  const result=notePopupPosition({x:610,y:790},bounds,350,250);
  assert.ok(result.left>=32&&result.left+350<=608);assert.ok(result.top>=112&&result.top+250<=788);
  await task.destroy();
});

test('notes overview includes comments and PDF notes without collecting bare highlights',()=>{
  const items=[{id:'bare',type:'highlight',page:1,text:'Only highlighted'},
    {id:'area',type:'highlight',region:true,page:2,comment:'中文区域'},
    {id:'text',type:'Highlight',page:1,text:'Selected text',comment:'中文评论'},
    {id:'sticky',type:'Text',page:2}];
  assert.deepEqual(filterIdeas(items.filter(isNote),{query:'中文'}).map(n=>n.id),['text','area']);
  assert.equal(items.filter(isNote).length,3);
});

test('annotation groups preserve sorted marks, distinguish regions from highlights and retain unknown types',()=>{
  const marks=[
    {id:'highlight-2',type:'Highlight',page:2},{id:'highlight-1',kind:'highlight',page:1},
    {id:'region',type:'highlight',region:true,page:1},
    {id:'underline',type:'Underline',page:1},{id:'text-note',type:'Text',page:1},
    {id:'free-text',type:'FreeText',page:2},{id:'ink',kind:'ink',page:1},
    {id:'unsupported',kind:'unsupported',page:1},{id:'unknown',type:'Stamp',page:2},
  ];
  const grouped=groupNotes(filterIdeas(marks));
  assert.deepEqual(grouped.map(group=>[group.type,group.notes.map(note=>note.id)]),[
    ['highlight',['highlight-1','highlight-2']],['underline',['underline']],
    ['region',['region']],['note',['text-note','free-text']],
    ['ink',['ink']],['other',['unsupported','unknown']],
  ]);
  for(const group of grouped)assert.deepEqual(filterIdeas(marks,{type:group.type}),group.notes);
  assert.deepEqual(groupNotes([]),[]);
});

test('page groups retain each annotation and follow the first matching page in the selected sort order',()=>{
  const notes=[{id:'older',page:1,created:10},{id:'other-page',page:2,created:20},{id:'newer',page:1,created:30}];
  assert.deepEqual(groupNotesByPage(filterIdeas(notes)).map(group=>[group.page,group.notes.map(note=>note.id)]),[[1,['older','newer']],[2,['other-page']]]);
  const newest=groupNotesByPage(filterIdeas(notes,{sort:'newest'}));
  assert.deepEqual(newest.map(group=>[group.page,group.notes.map(note=>note.id)]),[[1,['newer','older']],[2,['other-page']]]);
  assert.equal(newest[0].notes[0],notes[2]);
  assert.deepEqual(groupNotesByPage([]),[]);
});

test('colored area and selected-text comments survive save, reopen and editing as PDF annotations',async()=>{
  const pdf=await lib.PDFDocument.create();pdf.addPage([400,600]);
  const task=getDocument({data:await pdf.save()});const parsed=await task.promise;
  const viewport=(await parsed.getPage(1)).getViewport({scale:1});
  const area={...regionNote(viewport,[20,100],[220,180],'#89b6e4',1),id:'area',comment:'图表的备注'};
  const text={...regionNote(viewport,[20,200],[220,220],'#e89594',1),region:false,id:'text',text:'选中的中文',comment:'多行评论\n第二行'};
  const bytes=await exportAnnotatedPdf(await pdf.save(),[area,text],lib);
  const reopened=readPdfIdeas(await lib.PDFDocument.load(bytes),lib);
  assert.equal(reopened[0].region,true);assert.equal(reopened[0].color,area.color);assert.equal(reopened[0].comment,area.comment);assert.equal(reopened[0].screenshot,undefined);
  assert.equal(reopened[1].text,text.text);assert.equal(reopened[1].comment,text.comment);
  const changed=await exportAnnotatedPdf(bytes,[{...reopened[1],type:'existing',comment:'修改后的评论'}],lib);
  const final=readPdfIdeas(await lib.PDFDocument.load(changed),lib);
  assert.equal(final.length,2);assert.equal(final[1].text,text.text);assert.equal(final[1].comment,'修改后的评论');
  await task.destroy();
});
