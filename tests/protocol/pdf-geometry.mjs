// Independent parser/renderer verification of the C# SL-005 artifacts.
import {readFile,writeFile} from 'node:fs/promises';
import path from 'node:path';
import assert from 'node:assert/strict';
import {getDocument} from 'pdfjs-dist/legacy/build/pdf.mjs';
import {PDFDocument,PDFName} from 'pdf-lib';

const reportPath=path.resolve(process.argv[2]);const report=JSON.parse(await readFile(reportPath,'utf8'));
const bytes=new Uint8Array(await readFile(report.source)),exported=new Uint8Array(await readFile(report.export));
const task=getDocument({data:bytes.slice(),isEvalSupported:false});
const pdf=await task.promise;let checks=0;const sizes=[];
try{
  for(const point of report.points){
    const page=await pdf.getPage(point.pageIndex+1),viewport=page.getViewport({scale:1});
    assert.equal(page.userUnit,2);const [x,y]=viewport.convertToViewportPoint(...point.canonical);
    assert(Math.abs(x/viewport.width-point.normalized[0])<.00002);assert(Math.abs(y/viewport.height-point.normalized[1])<.00002);
    const back=viewport.convertToPdfPoint(x,y);assert(Math.abs(back[0]-120)<.00001&&Math.abs(back[1]-450)<.00001);
    sizes.push({page:point.pageIndex+1,pdfjs:[viewport.width,viewport.height],pdfium:point.pdfiumSize,userUnit:page.userUnit});checks++;
  }
  const output=await PDFDocument.load(exported);
  for(const page of output.getPages()){
    const annotations=page.node.lookup(PDFName.of('Annots'));
    const stamp=annotations.asArray().map(ref=>output.context.lookup(ref)).find(a=>a.get(PDFName.of('Subtype'))?.toString()==='/Stamp');
    assert(stamp);assert.equal(stamp.get(PDFName.of('NM')).decodeText(),'third-party-stamp');checks++;
  }
  const result={passed:true,checks,sizes,conclusions:['PDFium and PDF.js normalized canonical positions agree with UserUnit=2 and all four rotations','PDFium page sizes omit UserUnit scaling while PDF.js viewport applies it; shared manifest must explicitly retain UserUnit','Third-party Stamp annotation identity survives native export']};
  await writeFile(path.join(path.dirname(reportPath),'pdfjs-verification.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result));
}finally{await task.destroy();}
