import {readFile,writeFile} from 'node:fs/promises';
import path from 'node:path';
import assert from 'node:assert/strict';
import {getDocument} from 'pdfjs-dist/legacy/build/pdf.mjs';
import {PDFDocument,PDFName} from 'pdf-lib';
import {nativeViewport} from '../../src/desktop/pdf-reader.js';

const reportPath=path.resolve(process.argv[2]),report=JSON.parse(await readFile(reportPath,'utf8'));
let checks=0;
for(const file of report.files){
  const task=getDocument({data:new Uint8Array(await readFile(file.source)),isEvalSupported:false});
  try{
    const pdf=await task.promise;
    for(const manifest of file.manifest){
      const page=await pdf.getPage(manifest.pageIndex+1);
      assert.equal(page.userUnit,manifest.userUnit);assert.equal(page.rotate,manifest.rotate);
      for(const scale of [.5,1,1.75,3]){
        const js=page.getViewport({scale}),native=nativeViewport(manifest,scale);
        assert(Math.abs(js.width-native.width)<.005);assert(Math.abs(js.height-native.height)<.005);
        for(const point of [[.1,.2],[.4,.6],[.9,.8]]){
          const at=[point[0]*js.width,point[1]*js.height],expected=js.convertToPdfPoint(...at),actual=native.convertToPdfPoint(...at);
          assert(actual.every((v,i)=>Math.abs(v-expected[i])<.002));
          const back=native.convertToViewportPoint(...expected);assert(back.every((v,i)=>Math.abs(v-at[i])<.005));checks++;
        }
      }
    }
  }finally{await task.destroy();}
  const output=await PDFDocument.load(await readFile(file.output));
  for(const note of file.notes){
    const annots=output.getPage(note.pageIndex).node.lookup(PDFName.of('Annots')).asArray().map(ref=>output.context.lookup(ref));
    const annot=annots.find(a=>a.get(PDFName.of('NM'))?.decodeText()===note.id);assert(annot);
    assert.equal(annot.get(PDFName.of('Contents')).decodeText(),note.comment);
    assert.equal(annot.get(PDFName.of('LeafExcerpt')).decodeText(),note.excerpt);
    const quads=note.geometry.quads||(note.geometry.quad?[note.geometry.quad]:null);
    if(quads){const actual=annot.lookup(PDFName.of('QuadPoints')).asArray().map(n=>n.asNumber()),expected=quads.flat(2);assert.equal(actual.length,expected.length);assert(actual.every((v,i)=>Math.abs(v-expected[i])<.001));}
    checks++;
  }
}
const result={passed:true,checks,source:reportPath,verified:['PDF.js and production native viewport match at four scales','Default user-space quads and Unicode content verified by independent PDF parser']};
await writeFile(path.join(path.dirname(reportPath),'canonical-pdfjs.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result));
