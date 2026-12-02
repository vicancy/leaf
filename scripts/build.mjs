import { mkdir, rm, cp, readdir, stat, writeFile, readFile } from 'node:fs/promises';
import { resolve, join, dirname } from 'node:path';
import { PDFDocument, StandardFonts, rgb } from 'pdf-lib';
import { createCanvas } from '@napi-rs/canvas';
import { buildPreviewSamples } from './preview-samples.mjs';
const root=resolve(import.meta.dirname,'..'),dist=join(root,'dist');
await mkdir(dist,{recursive:true});
// dist is generated. Preserve sample PDFs only during source-only development builds.
for(const entry of await readdir(dist)) {
  if(process.argv.includes('--assets-only')&&['sample.pdf','samples'].includes(entry))continue;
  const target=resolve(dist,entry);
  if(dirname(target)!==dist)throw new Error('Build output escaped dist.');
  await rm(target,{recursive:true,force:true});
}
await cp(join(root,'src'),dist,{recursive:true});
await mkdir(join(dist,'vendor'),{recursive:true});
const copies=[
 ['pdfjs-dist/build/pdf.mjs','pdf.mjs'],['pdfjs-dist/build/pdf.worker.mjs','pdf.worker.mjs'],
 ['pdfjs-dist/build/pdf.renderer.mjs','pdf.renderer.mjs'],
 ['pdfjs-dist/web/pdf_viewer.css','pdf_viewer.css'],['pdfjs-dist/cmaps','cmaps'],
 ['pdfjs-dist/standard_fonts','standard_fonts'],['pdf-lib/dist/pdf-lib.min.js','pdf-lib.min.js'],
 ['pdfjs-dist/LICENSE','PDFJS-LICENSE.txt'],['pdf-lib/LICENSE.md','PDFLIB-LICENSE.txt'],
];
for(const [from,to]of copies)await cp(join(root,'node_modules',from),join(dist,'vendor',to),{recursive:true});
const icon=createCanvas(128,128),g=icon.getContext('2d');
g.fillStyle='#315bdc';g.beginPath();g.roundRect(0,0,128,128,36);g.fill();g.fillStyle='#ffffff';g.beginPath();g.moveTo(33,82);g.bezierCurveTo(23,39,67,29,100,34);g.bezierCurveTo(97,75,73,102,44,88);g.fill();g.strokeStyle='#315bdc';g.lineWidth=6;g.lineCap='round';g.beginPath();g.moveTo(34,99);g.lineTo(80,52);g.stroke();
await writeFile(join(dist,'icon-128.png'),icon.toBuffer('image/png'));
if(!process.argv.includes('--assets-only')) {
const pdf=await PDFDocument.create(),serif=await pdf.embedFont(StandardFonts.TimesRoman),italic=await pdf.embedFont(StandardFonts.TimesRomanItalic),sans=await pdf.embedFont(StandardFonts.Helvetica);
const ink=rgb(.13,.14,.16),muted=rgb(.46,.47,.51),rule=rgb(.87,.88,.91);
const pages=[
 {title:['The quiet art','of reading.'],subtitle:'A little space between the lines.',sections:[['A PAGE OF YOUR OWN',[
  'Some books ask you to move quickly. Others invite you to stay.',
  'To pause at a sentence, follow a thought, and leave a small trace',
  'of what it meant to you in that particular moment.',
  '',
  'Reading is not simply taking in words. It is a conversation',
  'between the page in front of you and the life you bring to it.',
  'The best notes make that conversation visible.',
 ]],['MAKE ROOM FOR A THOUGHT',[
  'Highlight a sentence that deserves a second reading.',
  'Draw a circle around a word. Write something in the margin.',
  'A good reading tool gets out of the way and lets you continue.',
  '',
  'Keep the thought. Turn the page. Come back when you are ready.',
 ]]]},
 {title:['Follow the thought,','not the toolbar.'],subtitle:'One tool. As many ideas as you need.',sections:[['STAY IN THE FLOW',[
  'Choose the highlighter once, then select one passage after another.',
  'Each selection leaves a mark. Your tool stays exactly where it is.',
  'Switch to the pen and let your hand find its own rhythm.',
  '',
  'A small note can hold a question, a connection, or a disagreement.',
  'You do not have to finish a thought before writing it down.',
 ]],['TAKE YOUR NOTES WITH YOU',[
  'Save your annotated PDF before moving to another device.',
  'The highlights and handwriting live inside the document itself.',
  'A shared folder can carry that document from desk to evening.',
  '',
  'Leave yourself something worth returning to.',
 ]]]},
];
for(const [index,data]of pages.entries()){
 const page=pdf.addPage([595,842]);
 page.drawText('LEAF  /  THE READING ROOM',{x:62,y:786,size:8,font:sans,color:muted});
 page.drawLine({start:{x:62,y:769},end:{x:533,y:769},color:rule,thickness:.6});
 data.title.forEach((text,i)=>page.drawText(text,{x:62,y:696-i*48,size:42,font:serif,color:ink}));
 page.drawText(data.subtitle,{x:64,y:609,size:13,font:italic,color:muted});
 let y=545;
 for(const [heading,lines]of data.sections){page.drawText(heading,{x:64,y,size:8,font:sans,color:muted});y-=31;for(const line of lines){if(line)page.drawText(line,{x:64,y,size:13,font:serif,color:ink});y-=23;}y-=23;}
 page.drawLine({start:{x:62,y:62},end:{x:533,y:62},color:rule,thickness:.6});
 page.drawText('A little space to think.',{x:64,y:43,size:9,font:italic,color:muted});
 page.drawText(`0${index+1}`,{x:519,y:43,size:9,font:sans,color:muted});
}
await writeFile(join(dist,'sample.pdf'),await pdf.save());
await buildPreviewSamples(dist);
}
// Website/file access remains optional, requested from the reader's settings.
const manifest=JSON.parse(await readFile(join(dist,'manifest.json'),'utf8'));
if(manifest.host_permissions?.length)throw new Error('Host access must remain optional');
// Release installs keep their browser identity when npm replaces the files.
if(process.argv.includes('--release-extension')) {
  const profile=JSON.parse(await readFile(join(root,'native','extension-profiles.json'),'utf8')).development;
  manifest.key=profile.key;
  await writeFile(join(dist,'manifest.json'),JSON.stringify(manifest,null,2)+'\n');
}
async function size(dir){let bytes=0;for(const entry of await readdir(dir,{withFileTypes:true})){const path=join(dir,entry.name);bytes+=entry.isDirectory()?await size(path):(await stat(path)).size;}return bytes;}
console.log(`Built ${dist}\nUnpacked extension: ${((await size(dist))/1024/1024).toFixed(1)} MB. Host access is opt-in.`);
