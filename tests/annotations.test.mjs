import test from 'node:test';
import assert from 'node:assert/strict';
import * as lib from 'pdf-lib';
import { exportAnnotatedPdf } from '../src/pdf-annotations.js';
import {getDocument} from 'pdfjs-dist/legacy/build/pdf.mjs';
const {PDFDocument,PDFName,degrees}=lib;
const mark=(type,extra={})=>({id:crypto.randomUUID(),page:1,color:'#edc74c',type,created:1795814400000,...extra});
async function source(rotated=false){const pdf=await PDFDocument.create();const page=pdf.addPage([595,842]);if(rotated){page.setRotation(degrees(90));page.setCropBox(30,40,500,700);}return pdf.save();}
test('all mark types round trip through an independent PDF parser, including Chinese comments',async()=>{
 const original=await source();
 const marks=[mark('highlight',{quads:[[[50,700],[200,700],[50,680],[200,680]]],text:'A passage'}),mark('underline',{quads:[[[50,650],[200,650],[50,630],[200,630]]],text:'Another passage'}),mark('ink',{points:[[60,500],[80,520],[110,480]],width:2.5}),mark('note',{point:[300,400],comment:'这个想法，值得再读一次。'})];
 const bytes=await exportAnnotatedPdf(original,marks,lib);
 const task=getDocument({data:bytes.slice(),isEvalSupported:false});const parsed=await task.promise;
 const page=await parsed.getPage(1),annotations=await page.getAnnotations();
 assert.deepEqual(annotations.map(a=>a.subtype),['Highlight','Underline','Ink','Text']);
 assert.equal(annotations[3].contentsObj.str,'这个想法，值得再读一次。');
 assert.ok(annotations.every(a=>a.hasAppearance));
 assert.equal(annotations[2].inkLists[0].length,6);
 assert.deepEqual(Array.from(annotations[0].quadPoints),[50,700,200,700,50,680,200,680]);
 await task.destroy();
});
test('saves preserve existing annotations, and repeating a save does not duplicate additions',async()=>{
 const original=await source();const first=await exportAnnotatedPdf(original,[mark('note',{point:[20,20],comment:'Existing'})],lib);
 const additions=[mark('ink',{points:[[100,100],[130,160]],width:2})];
 for(let i=0;i<2;i++){const result=await PDFDocument.load(await exportAnnotatedPdf(first,additions,lib));assert.equal(result.getPage(0).node.Annots().size(),2);}
 const noAdditions=await PDFDocument.load(await exportAnnotatedPdf(first,[],lib));assert.equal(noAdditions.getPage(0).node.Annots().size(),1);
});
test('rotated and cropped pages retain geometry and editable annotation metadata',async()=>{
 const bytes=await exportAnnotatedPdf(await source(true),[mark('ink',{points:[[70,100],[90,200]],width:4})],lib);
 const pdf=await PDFDocument.load(bytes),page=pdf.getPage(0);
 assert.equal(page.getRotation().angle,90);assert.deepEqual(page.getCropBox(),{x:30,y:40,width:500,height:700});
 const annotation=pdf.context.lookup(page.node.Annots().get(0));assert.equal(annotation.get(PDFName.of('Subtype')).toString(),'/Ink');assert.ok(annotation.get(PDFName.of('AP')));
});
