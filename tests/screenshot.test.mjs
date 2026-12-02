import test from 'node:test';
import assert from 'node:assert/strict';
import { createCanvas, loadImage } from '@napi-rs/canvas';
import * as lib from 'pdf-lib';
import { getDocument } from 'pdfjs-dist/legacy/build/pdf.mjs';
import { exportAnnotatedPdf, readPdfIdeas } from '../src/pdf-annotations.js';
import { applyIdeaChange, collectIdeas, filterIdeas } from '../src/ideas.js';

const imageCanvas=()=>{const canvas=createCanvas(80,40),ctx=canvas.getContext('2d');ctx.fillStyle='#1248ca';ctx.fillRect(0,0,80,40);ctx.fillStyle='#f4c859';ctx.fillRect(40,0,40,40);return canvas;};
const image=imageCanvas().toDataURL('image/png');
const mark={id:'excerpt',type:'screenshot',page:1,color:'#315bdc',rect:[60,90,160,140],screenshot:image,comment:'图中的结论值得再研究。',tags:['研究','Follow up']};
const makeSource=async rotation=>{const pdf=await lib.PDFDocument.create(),page=pdf.addPage([400,600]);page.setCropBox(30,40,300,500);page.setRotation(lib.degrees(rotation));return pdf.save();};

test('legacy screenshot PNG, Unicode comments, tags and source bounds survive save, reopen and edits',async()=>{
  const source=await makeSource(90);
  const bytes=await exportAnnotatedPdf(source,[mark],lib);
  const opened=await lib.PDFDocument.load(bytes),ideas=readPdfIdeas(opened,lib);
  assert.equal(ideas.length,1);assert.equal(ideas[0].type,'screenshot');
  assert.deepEqual(ideas[0].rect,mark.rect);assert.equal(ideas[0].screenshot,image);
  assert.equal(ideas[0].comment,mark.comment);assert.deepEqual(ideas[0].tags,mark.tags);
  const decoded=await loadImage(ideas[0].screenshot);assert.equal(decoded.width,80);assert.equal(decoded.height,40);
  const task=getDocument({data:bytes.slice()}),pdf=await task.promise;
  try{
    const annotations=await(await pdf.getPage(1)).getAnnotations();
    assert.equal(annotations[0].subtype,'Square');assert.equal(annotations[0].hasAppearance,true);
    assert.equal(annotations[0].contentsObj.str,mark.comment);assert.deepEqual(annotations[0].rect,mark.rect);
  }finally{await task.destroy();}
  const patch={id:ideas[0].id,type:'existing',page:1,annotationIndex:ideas[0].annotationIndex,comment:'更新想法',tags:[]};
  const edited=readPdfIdeas(await lib.PDFDocument.load(await exportAnnotatedPdf(bytes,[patch],lib)),lib);
  assert.equal(edited.length,1);assert.equal(edited[0].screenshot,image);assert.equal(edited[0].comment,'更新想法');assert.deepEqual(edited[0].tags,[]);
  // Repeated saves serialize from the original source, without duplicate annotations.
  assert.equal(readPdfIdeas(await lib.PDFDocument.load(await exportAnnotatedPdf(source,[mark],lib)),lib).length,1);
  const changed=collectIdeas(ideas,[patch]);assert.equal(changed[0].screenshot,image);
  assert.equal(filterIdeas(changed,{type:'screenshot',query:'更新'}).length,1);
});

test('screenshot addition, edit and deletion retain the image through undo and redo',()=>{
  const addition={before:null,after:mark,index:0};
  let marks=applyIdeaChange([],addition);
  assert.deepEqual(applyIdeaChange(marks,addition,true),[]);
  const updated={...mark,comment:'Revised'},edit={before:mark,after:updated,index:0};
  marks=applyIdeaChange(marks,edit);assert.equal(marks[0].screenshot,image);
  assert.deepEqual(applyIdeaChange(marks,edit,true),[mark]);
  const removal={before:updated,after:null,index:0};marks=applyIdeaChange(marks,removal);
  assert.deepEqual(marks,[]);assert.deepEqual(applyIdeaChange(marks,removal,true),[updated]);
  assert.equal(filterIdeas([mark,{id:'note',type:'Text',page:1}],{type:'screenshot'}).length,1);
});
