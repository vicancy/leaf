import { test, expect } from '@playwright/test';
import { readFile } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import * as lib from 'pdf-lib';
import { exportAnnotatedPdf, readPdfIdeas } from '../../src/pdf-annotations.js';

const root=resolve(import.meta.dirname,'../../src'),dist=resolve(root,'../dist');
let source,annotated;
test.beforeAll(async()=>{
  const pdf=await lib.PDFDocument.create(),font=await pdf.embedFont(lib.StandardFonts.Helvetica);
  for(let i=0;i<2;i++){const p=pdf.addPage([400,500]);p.drawRectangle({x:0,y:0,width:400,height:500,color:lib.rgb(.88,.88,.88)});p.drawText('Read, capture, and keep a thought',{x:30,y:450,size:16,font});}
  source=await pdf.save();
  annotated=await exportAnnotatedPdf(source,[
    {id:'note',type:'note',page:1,point:[40,300],color:'#e3b552',comment:'已保存的中文笔记',tags:['复习']},
    {id:'quote',type:'highlight',page:1,color:'#e3b552',quads:[[[30,460],[240,460],[30,445],[240,445]]],text:'原文摘录',comment:'我对原文的想法',tags:['阅读']},
  ],lib);
});
test.beforeEach(async({page})=>{
  await page.route('https://leaf.test/**',async route=>{
    const pathname=new URL(route.request().url()).pathname,base=pathname.startsWith('/vendor/')?dist:root,path=resolve(base,'.'+pathname);
    if(!path.startsWith(base+sep)){await route.abort();return;}
    try{
      let body=await readFile(path);
      if(pathname==='/main.js')body=Buffer.concat([Buffer.from("import {WebReader as ObservedReader} from './shared/web-reader.js'; const originalOpen=ObservedReader.prototype.open; ObservedReader.prototype.open=async function(...args){globalThis.testReader=this;return originalOpen.apply(this,args);};\n"),body]);
      await route.fulfill({body,contentType:({'.html':'text/html','.js':'text/javascript','.mjs':'text/javascript','.css':'text/css','.svg':'image/svg+xml','.ttf':'font/ttf'})[extname(path)]||'application/octet-stream'});
    }catch{await route.fulfill({status:404,body:''});}
  });
  await page.goto('https://leaf.test/index.html');
  await expect(page.locator('#open-pdf')).toBeVisible();
});
async function open(page,bytes=source,name='阅读.pdf'){
  await page.locator('#file-picker').setInputFiles({name,mimeType:'application/pdf',buffer:Buffer.from(bytes)});
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','true');
}
async function downloadedIdeas(page){
  const download=page.waitForEvent('download');await page.locator('#export-pdf').click();
  const path=await(await download).path(),bytes=await readFile(path);
  return {bytes,ideas:readPdfIdeas(await lib.PDFDocument.load(bytes),lib)};
}
async function capture(page){
  await page.locator('.annotation-tools [data-tool="note"]').click();
  const box=await page.locator('.pdf-page[data-page="1"]').boundingBox();
  await page.mouse.move(box.x+100,box.y+180);await page.mouse.down();await page.mouse.move(box.x+230,box.y+260,{steps:6});await page.mouse.up();
  await expect(page.locator('#note-composer')).toBeVisible();
}

async function openWhitespacePages(page){
  const pdf=await lib.PDFDocument.create(),font=await pdf.embedFont(lib.StandardFonts.Helvetica);
  for(let i=0;i<3;i++){
    const sheet=pdf.addPage([400,500]);sheet.drawRectangle({x:40,y:110,width:320,height:280,color:lib.rgb(.8,.85,.95)});
    sheet.drawText('Keep this content',{x:50,y:350,size:16,font});
  }
  await open(page,await pdf.save(),'Margins.pdf');
}

test('double-clicking page gaps trims blank margins, preserves position and restores full pages',async({page})=>{
  await openWhitespacePages(page);
  await page.locator('#zoom-select').selectOption('1');
  await expect.poll(()=>page.evaluate(()=>testReader.reader.views[0].ready&&testReader.reader.views[1].ready)).toBe(true);
  const gap=page.locator('.page-gap').first();
  await gap.dblclick();
  await expect(page.locator('#document-scroll')).toHaveAttribute('data-hide-whitespace','true');
  const measure=()=>page.evaluate(()=>{
    const r=testReader.reader,a=r.views[0],b=r.views[1];
    return {top:a.cropTop,bottom:a.cropBottom,gap:b.element.offsetTop+b.cropTop-(a.element.offsetTop+a.element.offsetHeight-a.cropBottom),height:a.element.offsetHeight};
  });
  const compact=await measure();expect(compact.top).toBeGreaterThan(95);expect(compact.bottom).toBeGreaterThan(95);expect(compact.gap).toBeCloseTo(6,0);expect(compact.height).toBe(500);
  // Restoring while partway through a page must keep the same PDF point on screen.
  const anchor=await page.evaluate(()=>{
    const r=testReader.reader,v=r.views[0];r.container.scrollTop=v.element.offsetTop+240;r.page=1;
    const before=v.element.getBoundingClientRect().top+260;r.setHideWhitespace(false);
    return {before,after:v.element.getBoundingClientRect().top+260};
  });
  expect(anchor.after).toBeCloseTo(anchor.before,0);
  await gap.dblclick();await gap.dblclick();
  const full=await measure();expect(full.top).toBe(0);expect(full.bottom).toBe(0);expect(full.gap).toBe(22);
  // Double-clicks inside PDF content do not switch the reading layout.
  await page.locator('.pdf-page').first().dblclick({position:{x:200,y:200}});
  await expect(page.locator('#document-scroll')).toHaveAttribute('data-hide-whitespace','false');
});

test('compact pages keep margin notes and pen coordinates intact through zoom and single-page mode',async({page})=>{
  await openWhitespacePages(page);await page.locator('#zoom-select').selectOption('1');
  await page.locator('.page-gap').first().dblclick();
  await expect(page.locator('.pdf-page').first()).toHaveAttribute('data-ready','true');
  await page.evaluate(()=>{
    testReader.add({type:'note',page:1,point:[40,30],color:'#e3b552',comment:'Keep the margin note'});
    testReader.add({type:'ink',page:1,points:[[30,480],[90,480]],width:4,color:'#597694'});
  });
  const bounds=await page.evaluate(()=>{
    const v=testReader.reader.views[0],pin=v.pins.firstElementChild.getBoundingClientRect(),paper=v.element.getBoundingClientRect();
    return {top:v.cropTop,bottom:v.cropBottom,pinBottom:pin.bottom-paper.top,height:paper.height,
      point:testReader.point({clientX:paper.left+120,clientY:paper.top+240},v)};
  });
  expect(bounds.top).toBeLessThan(20);expect(bounds.pinBottom).toBeLessThanOrEqual(bounds.height-bounds.bottom);expect(bounds.point).toEqual([120,240]);
  await page.locator('#zoom-select').selectOption('1.5');
  await expect.poll(()=>page.evaluate(()=>testReader.reader.views[0].ready)).toBe(true);
  expect(await page.evaluate(()=>testReader.reader.views[0].cropTop)).toBeLessThan(30);
  await page.locator('#reading-options summary').click();await page.locator('#toggle-page-mode').click();
  await expect(page.locator('.page-gap').first()).toBeHidden();expect(await page.evaluate(()=>testReader.reader.views[0].cropTop)).toBe(0);
  await page.locator('#reading-options summary').click();await expect(page.locator('#toggle-page-whitespace')).toBeDisabled();await page.locator('#toggle-page-mode').click();
  await expect(page.locator('.page-gap').first()).toBeVisible();
  expect(await page.evaluate(()=>testReader.reader.hideWhitespace)).toBe(true);
  expect(await page.evaluate(()=>testReader.reader.views[0].cropTop)).toBeGreaterThan(0);
});

test('reading progress and whitespace preference survive reopening and fit narrow navigation',async({page})=>{
  await openWhitespacePages(page);
  const progress=page.getByRole('progressbar',{name:'Reading progress'});
  await expect(progress).toHaveAttribute('aria-valuenow','33');
  await page.locator('#reading-options summary').click();await page.locator('#toggle-page-whitespace').click();
  await page.locator('#page-number').fill('2');await page.locator('#page-number').press('Enter');
  await expect(progress).toHaveAttribute('aria-valuenow','67');await expect(progress).toHaveAttribute('aria-valuetext','Page 2 of 3 · 67%');
  await page.locator('#back-library').click();await page.reload();await page.locator('[data-open]').filter({hasText:'Margins'}).click();
  await expect(progress).toHaveAttribute('aria-valuenow','67');await expect(page.locator('#document-scroll')).toHaveAttribute('data-hide-whitespace','true');
  await page.locator('#page-number').fill('3');await page.locator('#page-number').press('Enter');await expect(progress).toHaveAttribute('aria-valuenow','100');
  await page.locator('#page-number').fill('1');await page.locator('#page-number').press('Enter');await expect(progress).toHaveAttribute('aria-valuenow','33');
  for(const width of [1280,900,430]){
    await page.setViewportSize({width,height:900});await expect(progress).toBeInViewport();await expect(page.locator('#export-pdf')).toBeInViewport();
    const layout=await page.evaluate(()=>({width:innerWidth,scroll:document.documentElement.scrollWidth,controls:[...document.querySelector('.reader-navigation').children].map(el=>({name:el.id||el.className,x:el.getBoundingClientRect().x,width:el.getBoundingClientRect().width}))}));
    expect(layout.scroll,JSON.stringify(layout)).toBeLessThanOrEqual(width);
  }
  await page.emulateMedia({reducedMotion:'reduce'});
  expect(await page.locator('#reading-progress-fill').evaluate(el=>getComputedStyle(el).transitionDuration)).toBe('0s');
});

test('compact fitted pages reach full progress at the end and keep navigation when every page fits',async({page})=>{
  await openWhitespacePages(page);await page.locator('#zoom-select').selectOption('page');
  await page.locator('#reading-options summary').click();await page.locator('#toggle-page-whitespace').click();
  await expect.poll(()=>page.evaluate(()=>testReader.reader.views.every(v=>v.ready))).toBe(true);
  await page.locator('#document-scroll').evaluate(el=>el.scrollTop=el.scrollHeight);
  await expect(page.getByRole('progressbar',{name:'Reading progress'})).toHaveAttribute('aria-valuenow','100');
  await page.evaluate(()=>testReader.reader.setFit('custom',.25));
  await page.waitForFunction(()=>{
    const r=testReader.reader;
    return !r.zoomTimer&&r.container.scrollHeight<=r.container.clientHeight+1&&r.views.every(view=>view.ready);
  });
  await page.locator('#page-number').fill('2');await page.locator('#page-number').press('Enter');
  await expect.poll(()=>page.evaluate(()=>{const r=testReader.reader;r.updateWindow();return r.page;})).toBe(2);
});

test('PDF search keeps its query, results and selected page across sidebar changes',async({page})=>{
  await open(page);await page.keyboard.press('Control+f');
  await page.locator('#pdf-query').fill('Read');await page.locator('#pdf-query').press('Enter');
  await expect(page.locator('[data-search-page]')).toHaveCount(2);
  await page.locator('[data-search-page="2"]').click();
  await page.locator('#reader-panel').selectOption('notes');
  await page.locator('#reader-panel').selectOption('search');
  await expect(page.locator('#pdf-query')).toHaveValue('Read');
  await expect(page.locator('[data-search-page="2"]')).toHaveAttribute('aria-current','true');
  await page.locator('#close-reader-sidebar').click();await page.keyboard.press('Control+f');
  await expect(page.locator('[data-search-page]')).toHaveCount(2);
  await expect(page.locator('#page-number')).toHaveValue('2');
  await page.keyboard.press('Control+f');await expect(page.locator('#pdf-query')).toHaveValue('Read');
  await page.locator('#pdf-query').fill('不存在');await page.locator('#pdf-query').press('Enter');
  await expect(page.locator('#pdf-search-results')).toHaveText('No matches');
  await page.locator('#reader-panel').selectOption('notes');await page.locator('#reader-panel').selectOption('search');
  await expect(page.locator('#pdf-query')).toHaveValue('不存在');await expect(page.locator('#pdf-search-results')).toHaveText('No matches');
});

async function openPendingNote(page){
  await page.evaluate(async()=>{
    const {SharedNotesController}=await import('/shared/annotation-store.js');
    window.savedNote={id:'shared',documentId:'doc',anchorRevisionId:'revision',pageIndex:0,kind:'note',comment:'Saved',excerpt:'',color:'#89b6e4',geometry:{point:[.2,.3]},version:1,deleted:false,created:1730000000000,updated:1730000000000};
    const store={subscribe(){},async list(){return [structuredClone(savedNote)];},async update(id,note,changes){await new Promise(resolve=>window.finishNoteWrite=resolve);window.savedNote={...savedNote,...changes,version:savedNote.version+1};return structuredClone(savedNote);}};
    testReader.sharedNotes=new SharedNotesController(testReader,store);await testReader.sharedNotes.load('doc','revision');
  });
  await page.locator('#show-notes').click();await page.locator('.note-card').click();
}

test('returning to the library waits for a pending note save without another click',async({page})=>{
  await open(page);await openPendingNote(page);
  await page.locator('#note-text').fill('保存后返回书库');await page.locator('#back-library').click();
  await expect(page.locator('#reading-shell')).toBeVisible();
  await page.waitForFunction(()=>!!window.finishNoteWrite);await page.evaluate(()=>finishNoteWrite());
  await expect(page.locator('#library-shell')).toBeVisible();
  expect(await page.evaluate(()=>savedNote.comment)).toBe('保存后返回书库');
});

test('export locks before note saving and releases the action after success or failure',async({page})=>{
  await open(page);await openPendingNote(page);
  await page.evaluate(()=>{window.exportCalls=0;testReader.export=async()=>{exportCalls++;if(window.failExport){window.failExport=false;throw new Error('Export unavailable');}return testReader.source;};});
  const downloads=[];page.on('download',download=>downloads.push(download));
  await page.locator('#note-text').fill('Save before export');await page.locator('#export-pdf').click();
  await page.waitForFunction(()=>!!window.finishNoteWrite);
  await expect(page.locator('#export-pdf')).toBeDisabled();await expect(page.locator('#save-original')).toBeDisabled();
  await page.keyboard.press('Control+Shift+S');await page.locator('#export-pdf').dispatchEvent('click');
  await page.evaluate(()=>finishNoteWrite());await expect(page.locator('#export-pdf')).toBeEnabled();
  await expect.poll(()=>downloads.length).toBe(1);expect(await page.evaluate(()=>exportCalls)).toBe(1);
  const bytes=await readFile(await downloads[0].path());expect((await lib.PDFDocument.load(bytes)).getPageCount()).toBe(2);
  await page.evaluate(()=>window.failExport=true);await page.locator('#export-pdf').click();
  await expect(page.locator('#toast')).toContainText('Export unavailable');await expect(page.locator('#export-pdf')).toBeEnabled();
  await page.locator('#export-pdf').click();await expect.poll(()=>downloads.length).toBe(2);
});

test('dashboard title and row open the original PDF address; saved copy and opt-out stay local',async({page})=>{
  const url='https://reports.test/lesson.pdf?key=a%2Bb%3D&lang=zh#page=1';
  await page.evaluate(async({bytes,url})=>{
    const {BrowserAdapter}=await import('/shared/browser-library.js');
    const adapter=new BrowserAdapter();
    const book=await adapter.import(new File([new Uint8Array(bytes)],'lesson.pdf'),url);
    await adapter.progress({...book,page:2,pages:2,lastOpened:Date.now()});
  },{bytes:Array.from(source),url});
  await page.reload();
  await page.evaluate(()=>{
    window.opened=[];window.websitePDFs=true;
    window.chrome={
      mimeHandler:{getMimeHandlerOptions:async()=>({enabled:true})},
      storage:{local:{get:async()=>({autoOpenWeb:window.websitePDFs})}},
      permissions:{contains:async()=>true},
      tabs:{create:async({url})=>window.opened.push(url)},
    };
  });
  await page.locator('[data-open]').click();
  await expect.poll(()=>page.evaluate(()=>window.opened)).toEqual([url]);
  await page.locator('.book-progress').click();
  await expect.poll(()=>page.evaluate(()=>window.opened)).toEqual([url,url]);
  await expect(page.locator('#library-shell')).toBeVisible();
  await page.locator('[data-edit]').click();
  await page.getByRole('button',{name:'Open saved copy'}).click();
  await expect(page.locator('#reader-title')).toHaveText('lesson');
  await expect(page.locator('#page-number')).toHaveValue('2');
  await page.locator('#back-library').click();
  await page.evaluate(()=>{window.websitePDFs=false;});
  await page.locator('[data-open]').click();
  await expect(page.locator('#reading-shell')).toBeVisible();
  expect(await page.evaluate(()=>window.opened)).toEqual([url,url]);
});

test('an opaque filename falls back to a heading, not a placeholder or the previous title',async({page})=>{
  const pdf=await lib.PDFDocument.create();pdf.setTitle('Untitled');
  pdf.addPage([400,500]).drawText('Math report',{x:25,y:438,size:22});
  await open(page,await pdf.save(),'3cad1124-6f19-4e39-a196-0c5188b95652.pdf');
  await expect(page).toHaveTitle('Math report');
  await expect(page.locator('#reader-title')).toHaveText('Math report');
  await page.locator('#back-library').click();await expect(page).toHaveTitle('Leaf · Your reading space');
  await open(page,source,'学习笔记.pdf');await expect(page).toHaveTitle('学习笔记');
});

test('print outputs full mixed-size PDF pages and draft marks without the reading interface',async({page},testInfo)=>{
  const pdf=await lib.PDFDocument.create();
  pdf.setTitle('数学课后报告');
  const sizes=[[400,500],[500,400],[595.28,841.89]];
  for(const [i,[width,height]] of sizes.entries()){
    const sheet=pdf.addPage(i===1?[height,width]:[width,height]);
    if(i===1)sheet.setRotation(lib.degrees(90));
    sheet.drawText('Page '+(i+1),{x:36,y:60,size:20});
  }
  await open(page,await pdf.save());
  await expect(page.locator('#reader-title')).toHaveText('数学课后报告');
  await page.locator('#reading-options summary').click();await page.locator('#toggle-page-mode').click();
  await page.evaluate(()=>{
    testReader.add({type:'ink',page:2,points:[[20,50],[100,50]],color:'#da1622',width:5});
    testReader.add({type:'highlight',page:3,quads:[[[40,80],[160,80],[40,50],[160,50]]]});
    window.print=()=>new Promise(resolve=>{window.finishPrint=resolve;});
  });
  await page.locator('#print-pdf').click();
  await expect(page.locator('#print-pages')).toHaveValue('all');
  await page.locator('#print-dialog [type=submit]').click();
  await page.waitForFunction(()=>!!window.finishPrint);
  await expect(page).toHaveTitle('数学课后报告');
  await expect(page.locator('#leaf-print-pages img')).toHaveCount(3);
  await expect(page.locator('#leaf-print-pages polyline')).toHaveAttribute('points','50,20 50,100');
  await expect(page.locator('#leaf-print-pages polygon')).toHaveCount(1);
  await expect(page.locator('#leaf-print-pages')).toBeHidden();
  await page.emulateMedia({media:'print'});
  await expect(page.locator('#app')).toBeHidden();
  await expect(page.locator('#leaf-print-pages')).toBeVisible();
  const printed=await lib.PDFDocument.load(await page.pdf({preferCSSPageSize:true,path:testInfo.outputPath('printed.pdf')}));
  expect(printed.getPageCount()).toBe(sizes.length);
  for(const [i,sheet] of printed.getPages().entries()){
    const {width,height}=sheet.getSize();
    expect(Math.abs(width-sizes[i][0])).toBeLessThan(1);
    expect(Math.abs(height-sizes[i][1])).toBeLessThan(1);
  }
  await page.emulateMedia({media:'screen'});await page.evaluate(()=>finishPrint());
  await expect(page.locator('#leaf-print-pages,#print-dialog')).toHaveCount(0);
  await expect(page.locator('#page-number')).toHaveValue('1');
  await expect(page.locator('#print-pdf')).toBeEnabled();
  expect(await page.evaluate(()=>[testReader.reader.mode,testReader.marks.length])).toEqual(['single',2]);
});

test('print shortcuts, narrow menu, invalid ranges and failed rendering keep the reader usable',async({page})=>{
  await open(page);
  await page.evaluate(()=>{window.calls=0;window.print=()=>calls++;});
  await page.keyboard.press('Control+p');await page.keyboard.press('Control+p');
  await expect(page.locator('#print-dialog')).toHaveCount(1);
  await page.keyboard.press('Escape');await expect(page.locator('#print-dialog')).toHaveCount(0);
  await page.setViewportSize({width:430,height:850});await page.locator('#reading-options summary').click();
  await page.locator('#menu-print-pdf').click();await page.selectOption('#print-pages','custom');
  await page.fill('#print-range','3-5');await page.locator('#print-dialog [type=submit]').click();
  await expect(page.locator('#print-range:invalid')).toBeVisible();
  await page.evaluate(()=>{
    const get=testReader.pdf.getPage.bind(testReader.pdf);
    testReader.pdf.getPage=number=>{testReader.pdf.getPage=get;throw new Error('Page unavailable');};
  });
  await page.fill('#print-range','2');await page.locator('#print-dialog [type=submit]').click();
  await expect(page.locator('#toast')).toContainText('Page unavailable');
  expect(await page.evaluate(()=>calls)).toBe(0);
  await page.keyboard.press('Control+p');await page.selectOption('#print-pages','current');
  await page.locator('#print-dialog [type=submit]').click();
  await expect.poll(()=>page.evaluate(()=>calls)).toBe(1);
  await expect(page.locator('#leaf-print-pages,#print-dialog')).toHaveCount(0);
});

test('password entry preserves whitespace and cancelling after an accepted password returns no value',async({page})=>{
  await open(page);
  await page.evaluate(()=>{window.passwordResult=testReader.requestPassword(false);});
  await page.locator('#password-text').fill('  secret\t ');await page.locator('#password-dialog button[value="save"]').click();
  expect(await page.evaluate(()=>passwordResult)).toBe('  secret\t ');
  await page.evaluate(()=>{window.passwordResult=testReader.requestPassword(true);});
  await expect(page.locator('#password-heading')).toHaveText('Try the password again');await page.keyboard.press('Escape');
  expect(await page.evaluate(()=>passwordResult)).toBe(null);
});

test('PDF comments remain in Notes and retain their metadata when edited',async({page})=>{
  await open(page,annotated);await page.locator('#show-notes').click();
  await expect(page.locator('.note-card')).toHaveCount(2);
  await page.locator('.note-card').filter({hasText:'已保存的中文笔记'}).click();
  await page.locator('#note-text').fill('更新后的中文笔记');await page.locator('#note-add').click();
  const saved=await downloadedIdeas(page);expect(saved.ideas).toHaveLength(2);
  expect(saved.ideas.find(idea=>idea.comment==='更新后的中文笔记').tags).toEqual(['复习']);
  expect(saved.ideas.find(idea=>idea.text==='原文摘录').comment).toBe('我对原文的想法');
});
test('area notes cancel without a mark and pending comments persist through save and reopen',async({page})=>{
  await open(page);await capture(page);await page.locator('#note-text').fill('取消的区域');await page.keyboard.press('Escape');
  expect(await page.evaluate(()=>testReader.marks.length)).toBe(0);
  await capture(page);await page.locator('#note-text').fill('图表中的新评论');
  const saved=await downloadedIdeas(page);expect(saved.ideas).toHaveLength(1);expect(saved.ideas[0]).toMatchObject({region:true,comment:'图表中的新评论',type:'Highlight'});
  expect(saved.ideas[0].screenshot).toBeUndefined();
  await page.locator('#undo-mark').click();expect(await page.evaluate(()=>testReader.ideas.length)).toBe(0);
  await page.locator('#redo-mark').click();expect(await page.evaluate(()=>testReader.ideas.length)).toBe(1);
  await open(page,saved.bytes,'区域保存.pdf');await page.locator('#show-notes').click();await expect(page.locator('.note-card')).toContainText('图表中的新评论');
});

test('Clarity enhances display pixels, preserves Original pixels, and remembers tuning',async({page})=>{
  await open(page);
  // Pixel checks need one small page, not multiple full-width supersampled renders.
  await page.locator('#zoom-select').selectOption('1');
  await page.waitForFunction(()=>testReader.reader.views[0].ready&&testReader.reader.views[0].scale===1);
  const pixels=()=>page.evaluate(()=>{const view=testReader.reader.views[0],pixel=canvas=>Array.from(canvas.getContext('2d').getImageData(250,250,1,1).data);return {original:pixel(view.canvas),display:pixel(view.displayCanvas)};});
  const enhanced=await pixels();expect(enhanced.display[0]).toBeGreaterThan(enhanced.original[0]);
  await page.locator('#clarity-button').click();
  await page.locator('#clarity-original').click();expect((await pixels()).display).toEqual(enhanced.original);
  await page.locator('#clarity-reset').click();await page.locator('#clarity-white-point').fill('220');await page.locator('#clarity-text-mode').selectOption('light');
  await page.keyboard.press('Escape');await page.locator('#document-scroll').click({position:{x:10,y:10}});
  expect((await pixels()).original).toEqual(enhanced.original);await page.reload();await page.locator('[data-open]').click();
  await page.locator('#clarity-button').click();await expect(page.locator('#clarity-white-point')).toHaveValue('220');await expect(page.locator('#clarity-text-mode')).toHaveValue('light');
});

test('zoom keeps finished pixels without a loading label until the latest render is ready',async({page})=>{
  await open(page,annotated);
  const pending=await page.evaluate(()=>{
    const reader=testReader.reader,view=reader.views[0];
    window.previousCanvas=view.displayCanvas;
    window.previousPixel=Array.from(previousCanvas.getContext('2d').getImageData(10,10,1,1).data);
    const notes=view.pins.childElementCount;
    const getPage=reader.pdf.getPage.bind(reader.pdf);
    const gate=new Promise(resolve=>window.finishZoom=resolve);
    reader.pdf.getPage=async number=>{await gate;return getPage(number);};
    reader.setFit('custom',1.2);reader.render(view);
    reader.setFit('custom',1.4);reader.render(view);
    return {sameCanvas:view.displayCanvas===previousCanvas,pixel:Array.from(view.displayCanvas.getContext('2d').getImageData(10,10,1,1).data),
      previousPixel,notes,ready:view.ready,busy:view.element.getAttribute('aria-busy'),label:getComputedStyle(view.element,'::after').content,
      width:view.displayCanvas.getBoundingClientRect().width};
  });
  expect(pending.sameCanvas).toBe(true);expect(pending.pixel).toEqual(pending.previousPixel);
  expect(pending.ready).toBe(false);expect(pending.busy).toBe('true');expect(pending.label).toBe('none');expect(pending.width).toBeCloseTo(560);
  await page.evaluate(()=>finishZoom());
  await expect.poll(()=>page.evaluate(()=>testReader.reader.views[0].ready)).toBe(true);
  expect(await page.evaluate(()=>{
    const view=testReader.reader.views[0];return {changed:view.displayCanvas!==previousCanvas,scale:view.viewport.scale,
      text:view.text.textContent,notes:view.pins.childElementCount,label:getComputedStyle(view.element,'::after').content};
  })).toEqual({changed:true,scale:1.4,text:expect.stringContaining('Read, capture'),notes:pending.notes,label:'none'});
});

test('continuous zoom scales highlights and notes immediately and redraws only after the gesture',async({page})=>{
  await open(page,annotated);
  await page.evaluate(async()=>{
    const reader=testReader.reader;reader.setFit('custom',1);await reader.goTo(1);
    await Promise.all(reader.views.map(view=>reader.render(view)));
    testReader.add({type:'highlight',page:1,color:'#e3b552',quads:[[[30,460],[240,460],[30,445],[240,445]]]});
  });
  const samples=await page.evaluate(async()=>{
    const reader=testReader.reader,view=reader.views[0],pdfPage=await reader.pdf.getPage(1);
    window.zoomRenders=[];
    const render=pdfPage.render.bind(pdfPage);
    pdfPage.render=options=>{zoomRenders.push(options.viewport.scale);return render(options);};
    const annotations=pdfPage.getAnnotations.bind(pdfPage);
    const annotationGate=new Promise(resolve=>window.finishZoomAnnotations=resolve);
    pdfPage.getAnnotations=async(...args)=>{window.zoomAnnotationsPending=true;await annotationGate;return annotations(...args);};
    const canvas=view.displayCanvas,highlight=view.marks.querySelector('polygon'),pin=view.pins.firstElementChild;
    const position=element=>{
      const bounds=element.getBoundingClientRect(),paper=view.element.getBoundingClientRect();
      return [(bounds.left-paper.left)/paper.width,(bounds.top-paper.top)/paper.height];
    };
    const initial={highlight:position(highlight),pin:position(pin)};
    window.zoomPreview=()=>({highlight:position(highlight),pin:position(pin),color:highlight.getAttribute('fill'),
      sameHighlight:highlight===view.marks.querySelector('polygon'),samePin:pin===view.pins.firstElementChild,sameCanvas:canvas===view.displayCanvas,ready:view.ready});
    const result=[];
    for(let frame=0;frame<8;frame++){
      const bounds=view.element.getBoundingClientRect(),area=reader.container.getBoundingClientRect();
      const clientX=area.left+area.width/2,clientY=area.top+200;
      const anchor=[(clientX-bounds.left)/bounds.width,(clientY-bounds.top)/bounds.height];
      for(let event=0;event<3;event++)view.element.dispatchEvent(new WheelEvent('wheel',{bubbles:true,cancelable:true,ctrlKey:true,deltaY:-10,clientX,clientY}));
      await new Promise(requestAnimationFrame);
      const after=view.element.getBoundingClientRect();
      result.push({initial,...zoomPreview(),scale:view.scale,renders:zoomRenders.length,interaction:getComputedStyle(view.marks).pointerEvents,
        anchorError:[after.left+anchor[0]*after.width-clientX,after.top+anchor[1]*after.height-clientY]});
      // Keep emitting events longer than the idle delay: no redraw may begin in between.
      await new Promise(resolve=>setTimeout(resolve,40));
    }
    window.zoomCanvas=canvas;
    return result;
  });
  for(const sample of samples){
    expect(sample.sameHighlight&&sample.samePin&&sample.sameCanvas).toBe(true);
    expect(sample.renders).toBe(0);expect(sample.ready).toBe(false);expect(sample.interaction).toBe('none');
    expect(sample.color).toBe('#e3b552');
    for(let axis=0;axis<2;axis++){
      expect(sample.highlight[axis]).toBeCloseTo(sample.initial.highlight[axis],3);
      expect(sample.pin[axis]).toBeCloseTo(sample.initial.pin[axis],3);
      expect(Math.abs(sample.anchorError[axis])).toBeLessThan(1.1);
    }
  }
  expect(samples.at(-1).scale).toBeCloseTo(Math.exp(24*.015),6);
  await expect.poll(()=>page.evaluate(()=>!!window.zoomAnnotationsPending)).toBe(true);
  const pending=await page.evaluate(()=>zoomPreview());
  expect(pending).toEqual({highlight:samples.at(-1).highlight,pin:samples.at(-1).pin,color:'#e3b552',sameHighlight:true,samePin:true,sameCanvas:true,ready:false});
  await page.evaluate(()=>finishZoomAnnotations());
  await expect.poll(()=>page.evaluate(()=>testReader.reader.views[0].ready)).toBe(true);
  const finished=await page.evaluate(()=>{
    const view=testReader.reader.views[0];return {renders:zoomRenders,scale:view.viewport.scale,changed:view.displayCanvas!==zoomCanvas,
      transform:view.displayCanvas.style.transform,highlight:view.marks.querySelector('polygon')?.getAttribute('fill'),text:view.text.textContent};
  });
  expect(finished.renders).toEqual([samples.at(-1).scale]);expect(finished.scale).toBe(samples.at(-1).scale);
  expect(finished.changed).toBe(true);expect(finished.transform).toBe('');expect(finished.highlight).toBe('#e3b552');
  expect(finished.text).toContain('Read, capture');
});

test('page navigation and an explicit zoom choice cancel a queued wheel zoom',async({page})=>{
  await open(page);
  const navigation=await page.evaluate(async()=>{
    const reader=testReader.reader;
    window.queueWheel=()=>{const view=reader.views[reader.page-1],bounds=view.element.getBoundingClientRect();
      view.element.dispatchEvent(new WheelEvent('wheel',{bubbles:true,cancelable:true,ctrlKey:true,deltaY:-120,clientX:bounds.left+100,clientY:bounds.top+100}));};
    queueWheel();await reader.goTo(2);await new Promise(requestAnimationFrame);
    return {page:reader.page,fit:reader.fit,ready:reader.views[1].ready};
  });
  expect(navigation).toEqual({page:2,fit:'width',ready:true});
  await page.evaluate(()=>{queueWheel();testReader.reader.setFit('custom',.8);});
  await expect.poll(()=>page.evaluate(()=>testReader.reader.views[testReader.reader.page-1].ready)).toBe(true);
  expect(await page.evaluate(()=>({fit:testReader.reader.fit,scale:testReader.reader.scale}))).toEqual({fit:'custom',scale:.8});
});

test('scrolling back reuses nearby pages and releases distant bitmaps including zoom previews',async({page})=>{
  const pdf=await lib.PDFDocument.create();
  for(let i=0;i<10;i++)pdf.addPage([400,500]).drawText(`Page ${i+1}`,{x:30,y:450,size:16});
  await open(page,await pdf.save(),'scroll-cache.pdf');
  await page.evaluate(async()=>{
    const reader=testReader.reader;reader.setFit('custom',1);
    await reader.goTo(1);reader.updateWindow();
    window.firstCanvas=reader.views[0].displayCanvas;
    // Put page 1 just outside the prefetch window, then reverse direction.
    reader.container.scrollTop=reader.views[0].element.offsetTop+reader.views[0].element.offsetHeight+reader.container.clientHeight+1;
    reader.updateWindow();
  });
  expect(await page.evaluate(()=>({ready:testReader.reader.views[0].ready,same:testReader.reader.views[0].displayCanvas===firstCanvas}))).toEqual({ready:true,same:true});
  await page.evaluate(async()=>{const reader=testReader.reader;await reader.goTo(1);reader.updateWindow();});
  expect(await page.evaluate(()=>testReader.reader.views[0].displayCanvas===firstCanvas)).toBe(true);
  const released=await page.evaluate(async()=>{
    const reader=testReader.reader;
    reader.setFit('custom',1.2); // Page 1 has an unfinished zoom preview.
    await reader.goTo(10);reader.updateWindow();
    const first=reader.views[0];
    return {original:first.canvas.width,display:first.displayCanvas.width,preview:first.element.dataset.preview,busy:first.element.getAttribute('aria-busy')};
  });
  expect(released).toEqual({original:0,display:0,preview:'false',busy:'false'});
  await page.evaluate(async()=>{await testReader.reader.goTo(1);});
  expect(await page.evaluate(()=>({ready:testReader.reader.views[0].ready,changed:testReader.reader.views[0].displayCanvas!==firstCanvas,text:testReader.reader.views[0].text.textContent}))).toEqual({ready:true,changed:true,text:'Page 1'});
});

test('an uncached page still reports loading and a failed render can recover',async({page})=>{
  await open(page);
  const loading=await page.evaluate(()=>{
    const reader=testReader.reader,view=reader.views[0],getPage=reader.pdf.getPage.bind(reader.pdf);
    window.originalGetPage=getPage;
    reader.release(view);
    const failure=new Promise((resolve,reject)=>window.failPage=()=>reject(new Error('Delayed page failed')));
    reader.pdf.getPage=()=>failure;
    reader.render(view);
    return {label:getComputedStyle(view.element,'::after').content,width:view.displayCanvas.width};
  });
  expect(loading.label).toContain('Loading page');expect(loading.width).toBe(0);
  await page.evaluate(()=>failPage());
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','error');
  expect(await page.locator('.pdf-page[data-page="1"]').evaluate(el=>getComputedStyle(el,'::after').content)).toContain('could not be displayed');
  await page.evaluate(async()=>{const reader=testReader.reader;reader.pdf.getPage=originalGetPage;await reader.render(reader.views[0]);});
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','true');
});

test('Clarity remembers each PDF independently through switches, Original, Reset and reload',async({page})=>{
  test.setTimeout(60000);
  // Keep repeated page rendering small while exercising the real storage and reader.
  await page.setViewportSize({width:900,height:700});
  await page.evaluate(()=>localStorage.setItem('leaf-page-clarity',JSON.stringify({version:2,enabled:false,whitePoint:100,textMode:'dark',strokeWeight:60,sharpness:100})));
  const readSettings=()=>page.evaluate(()=>({
    enabled:document.getElementById('clarity-enabled').checked,
    whitePoint:Number(document.getElementById('clarity-white-point').value),
    textMode:document.getElementById('clarity-text-mode').value,
    strokeWeight:Number(document.getElementById('clarity-weight').value),
    sharpness:Number(document.getElementById('clarity-sharpness').value),
    readerEnabled:testReader.reader.clarityEnabled
  }));
  const defaults={enabled:true,whitePoint:245,textMode:'auto',strokeWeight:20,sharpness:30,readerEnabled:true};
  const first={enabled:true,whitePoint:220,textMode:'light',strokeWeight:35,sharpness:45,readerEnabled:true};
  const second={enabled:false,whitePoint:180,textMode:'dark',strokeWeight:10,sharpness:15,readerEnabled:false};
  const reopen=async title=>{
    await page.locator('[data-open]').filter({hasText:title}).click();
    await expect(page.locator('#reader-title')).toHaveText(title);
    await expect(page.locator('#loading-overlay')).toBeHidden();
    await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','true');
  };
  await open(page,source,'扫描 A.pdf');expect(await readSettings()).toEqual(defaults);
  await page.locator('#clarity-button').click();
  await page.locator('#clarity-white-point').fill('220');await page.locator('#clarity-text-mode').selectOption('light');
  await page.locator('#clarity-weight').fill('35');await page.locator('#clarity-sharpness').fill('45');
  await page.keyboard.press('Escape');await page.locator('#back-library').click();
  await open(page,source,'扫描 B.pdf');await expect(page.locator('#reader-title')).toHaveText('扫描 B');await expect(page.locator('#loading-overlay')).toBeHidden();expect(await readSettings()).toEqual(defaults);
  await page.locator('#clarity-button').click();
  await page.locator('#clarity-white-point').fill('180');await page.locator('#clarity-text-mode').selectOption('dark');
  await page.locator('#clarity-weight').fill('10');await page.locator('#clarity-sharpness').fill('15');
  await expect(page.locator('#clarity-original')).toBeInViewport();await page.locator('#clarity-original').click();
  await page.keyboard.press('Escape');await page.locator('#back-library').click();
  await reopen('扫描 A');expect(await readSettings()).toEqual(first);
  await page.locator('#back-library').click();await page.reload();
  await reopen('扫描 B');expect(await readSettings()).toEqual(second);
  const pixels=await page.evaluate(()=>{
    const view=testReader.reader.views[0],pixel=canvas=>Array.from(canvas.getContext('2d').getImageData(250,250,1,1).data);
    return {original:pixel(view.canvas),display:pixel(view.displayCanvas)};
  });
  expect(pixels.display).toEqual(pixels.original);
  await page.locator('#clarity-button').click();await page.locator('#clarity-reset').click();expect(await readSettings()).toEqual(defaults);
  await page.keyboard.press('Escape');await page.locator('#back-library').click();await page.reload();
  await reopen('扫描 A');expect(await readSettings()).toEqual(first);
  await page.locator('#back-library').click();await reopen('扫描 B');expect(await readSettings()).toEqual(defaults);
});

test('notes stay editable without a modal; hand, pen settings and reading shortcuts stay in the new layout',async({page})=>{
  await open(page);await capture(page);await page.locator('#note-text').fill('新的便笺');await page.keyboard.press('Control+Enter');await page.locator('.note-pin').click();await page.locator('#note-text').fill('可以继续编辑');await page.locator('#note-add').click();await expect(page.locator('dialog[open]')).toHaveCount(0);
  await page.getByRole('button',{name:'Blue',exact:true}).click();await page.keyboard.press('p');
  await page.keyboard.press('Control+p');await expect(page.locator('#print-dialog')).toBeVisible();
  await page.keyboard.press('Escape');await expect(page.locator('#document-scroll')).toHaveAttribute('data-tool','ink');
  await page.locator('#pen-width-button').click();await page.locator('#pen-width').selectOption('4');
  await page.locator('#pen-width-button').click();
  const box=await page.locator('.pdf-page[data-page="1"]').boundingBox();await page.mouse.move(box.x+80,box.y+160);await page.mouse.down();await page.mouse.move(box.x+160,box.y+180,{steps:4});await page.mouse.up();
  const ink=await page.evaluate(()=>testReader.marks.find(mark=>mark.type==='ink'));expect(ink.width).toBe(4);expect(ink.color).toBe('#597694');
  await page.keyboard.press('g');const before=await page.locator('#document-scroll').evaluate(el=>el.scrollTop);
  await page.mouse.move(box.x+180,box.y+380);await page.mouse.down();await page.mouse.move(box.x+180,box.y+210,{steps:4});await page.mouse.up();
  expect(await page.locator('#document-scroll').evaluate(el=>el.scrollTop)).toBeGreaterThan(before);
  await page.keyboard.press('f');await expect(page.locator('#reader-toolbar')).toBeHidden();await page.keyboard.press('Escape');await expect(page.locator('#reader-toolbar')).toBeVisible();
  await page.keyboard.press('i');await expect(page.locator('#notes-root')).toBeVisible();
  await page.setViewportSize({width:430,height:850});await expect(page.locator('#reader-sidebar')).toBeVisible();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
  await page.locator('#close-reader-sidebar').click();await page.locator('.annotation-tools [data-tool="note"]').click();await expect(page.locator('#document-scroll')).toHaveAttribute('data-tool','note');
});

test('Hand, Clarity and annotation settings stay directly accessible below navigation at wide and narrow widths',async({page})=>{
  await open(page);
  const actions=page.locator('.reader-actions'),hand=actions.locator('[data-tool="hand"]'),clarity=actions.locator('#clarity-button');
  for(const width of [1280,900,430]){
    await page.setViewportSize({width,height:900});await actions.evaluate(el=>el.scrollLeft=0);
    for(const control of [hand,clarity]){
      await expect(control).toBeVisible();const box=await control.boundingBox();expect(box.x).toBeGreaterThanOrEqual(0);expect(box.x+box.width).toBeLessThanOrEqual(width);
    }
    const navigation=await page.locator('.reader-navigation').boundingBox(),row=await actions.boundingBox();
    expect(row.y).toBeGreaterThanOrEqual(navigation.y+navigation.height);
    expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
    await hand.click();await expect(page.locator('#document-scroll')).toHaveAttribute('data-tool','hand');
    await clarity.click();await expect(page.locator('#clarity-settings')).toBeVisible();await page.keyboard.press('Escape');
    expect(await page.locator('#reading-options').evaluate(el=>el.open)).toBe(false);
  }
  await actions.locator('[data-tool="note"]').click();await expect(page.locator('#document-scroll')).toHaveAttribute('data-tool','note');
  await expect(page.locator('#pen-width-button')).toBeHidden();
  await page.getByRole('button',{name:'Rose',exact:true}).click();await actions.locator('[data-tool="ink"]').click();await page.locator('#pen-width-button').click();await page.locator('#pen-width').selectOption('4');await page.keyboard.press('Escape');
  expect(await page.evaluate(()=>({color:testReader.color,width:testReader.penWidth}))).toEqual({color:'#e89594',width:4});
  await page.locator('#show-notes').click();const sidebar=await page.locator('#reader-sidebar').boundingBox(),toolbar=await page.locator('#reader-toolbar').boundingBox();
  expect(sidebar.y).toBeGreaterThanOrEqual(toolbar.y+toolbar.height);
  expect(await page.locator('#reading-options').evaluate(el=>el.open)).toBe(false);
});

test('reading sidebar resizes in every navigation panel and remembers its width independently of Notes',async({page})=>{
  await open(page);await page.locator('#toggle-reader-sidebar').click();
  const sidebar=page.locator('#reader-sidebar'),handle=page.getByRole('separator',{name:'Resize reading sidebar',exact:true});
  const width=async()=>Math.round((await sidebar.boundingBox()).width);
  let expected=await width();
  for(const panel of ['pages','bookmarks','outline','search']){
    await page.locator('#reader-panel').selectOption(panel);await expect(handle).toBeVisible();
    const bounds=await sidebar.boundingBox(),grip=await handle.boundingBox();
    expect(bounds.x).toBe(0);expect(Math.abs(grip.x+grip.width-bounds.x-bounds.width)).toBeLessThanOrEqual(1);
    await page.mouse.move(grip.x+4,grip.y+100);await page.mouse.down();
    await page.mouse.move(grip.x+28,grip.y+100);await page.mouse.up();expected+=24;
    expect(await width()).toBe(expected);await expect(handle).toHaveAttribute('aria-valuenow',String(expected));
  }
  await handle.focus();await page.keyboard.press('ArrowLeft');expected-=16;expect(await width()).toBe(expected);
  await expect(page.locator('#page-number')).toHaveValue('1');
  await page.locator('#close-reader-sidebar').click();await page.locator('#toggle-reader-sidebar').click();expect(await width()).toBe(expected);
  await page.locator('#show-notes').click();await expect(handle).toBeHidden();expect(await width()).toBe(320);
  await page.locator('#reader-panel').selectOption('pages');expect(await width()).toBe(expected);
  await page.reload();await page.locator('[data-open]').first().click();await page.locator('#toggle-reader-sidebar').click();
  expect(await width()).toBe(expected);
  await page.setViewportSize({width:375,height:850});expect(await width()).toBe(327);
  const narrow=await handle.boundingBox();await page.mouse.move(narrow.x+4,narrow.y+100);await page.mouse.down();
  await page.mouse.move(narrow.x-36,narrow.y+100);await page.mouse.up();expect(await width()).toBe(287);
  await expect(page.locator('body')).not.toHaveClass(/resizing-sidebar/);
  await page.setViewportSize({width:1280,height:900});expect(await width()).toBe(287);
  await handle.dblclick();expect(await width()).toBe(300);
});

test('reading sidebar resize handle stays on its edge across the overlay breakpoint',async({page})=>{
  await open(page);await page.locator('#toggle-reader-sidebar').click();
  const sidebar=page.locator('#reader-sidebar'),handle=page.getByRole('separator',{name:'Resize reading sidebar',exact:true});
  for(const viewportWidth of [650,651,700,760,761]){
    await page.setViewportSize({width:viewportWidth,height:900});await handle.dblclick();
    const bounds=await sidebar.boundingBox(),grip=await handle.boundingBox();
    expect(Math.abs(grip.x+grip.width-bounds.x-bounds.width)).toBeLessThanOrEqual(1);
    const documentBounds=await page.locator('#document-scroll').boundingBox();
    expect(documentBounds.x).toBe(viewportWidth<=650?0:bounds.x+bounds.width);
    await page.mouse.move(grip.x+4,grip.y+100);await page.mouse.down();
    await page.mouse.move(grip.x+28,grip.y+100);await page.mouse.up();
    expect((await sidebar.boundingBox()).width).toBe(bounds.width+24);
  }
});

test('Notes open on the right, resize from the left edge and remember their width',async({page})=>{
  await open(page);await page.locator('#show-notes').click();
  const sidebar=page.locator('#reader-sidebar'),handle=page.locator('#reader-notes-resizer');
  const bounds=await sidebar.boundingBox();expect(bounds.x+bounds.width).toBe(1280);expect(bounds.width).toBe(320);
  const grip=await handle.boundingBox();await page.mouse.move(grip.x+4,grip.y+100);await page.mouse.down();await page.mouse.move(grip.x-116,grip.y+100);await page.mouse.up();
  expect((await sidebar.boundingBox()).width).toBe(440);
  await handle.focus();await page.keyboard.press('ArrowRight');expect((await sidebar.boundingBox()).width).toBe(424);
  await page.locator('#close-reader-sidebar').click();await page.locator('#show-notes').click();expect((await sidebar.boundingBox()).width).toBe(424);
  await page.reload();await page.locator('[data-open]').first().click();await page.locator('#show-notes').click();expect((await sidebar.boundingBox()).width).toBe(424);
  await page.setViewportSize({width:700,height:700});const narrow=await sidebar.boundingBox();expect(narrow.x+narrow.width).toBe(700);
  await handle.dblclick();expect((await sidebar.boundingBox()).width).toBe(320);
  await page.locator('#reader-panel').selectOption('pages');await expect(handle).toBeHidden();expect((await sidebar.boundingBox()).x).toBe(0);
});

for(const tool of ['highlight','underline'])test(`Clicking ${tool} applies it to the current text selection`,async({page})=>{
  await open(page);
  const text=page.locator('.pdf-page[data-page="1"] .textLayer span').first();
  const select=()=>text.evaluate(el=>{const range=document.createRange();range.selectNodeContents(el);getSelection().removeAllRanges();getSelection().addRange(range);el.dispatchEvent(new PointerEvent('pointerup',{bubbles:true}));});
  await select();await expect(page.locator('#selection-note')).toBeVisible();expect(await page.evaluate(()=>testReader.marks.length)).toBe(0);
  const selected=await page.evaluate(()=>testReader.selectedNote());
  await expect(page.locator('.reader-actions .reader-tool span')).toHaveCount(0);
  await expect(page.locator('[data-tool="highlight"]').first()).toHaveAttribute('title','Highlight (H)');
  const button=page.locator(`.annotation-tools [data-tool="${tool}"]`);
  await button.click();await expect(page.locator('#pen-width-button')).toBeHidden();
  await expect.poll(()=>page.evaluate(()=>testReader.marks.length)).toBe(1);
  const mark=await page.evaluate(()=>testReader.marks[0]);expect(mark).toMatchObject({...selected,type:tool});
  await expect(button).toHaveAttribute('aria-pressed','true');await expect(page.locator('#selection-note')).toBeHidden();
  expect(await page.evaluate(()=>getSelection().isCollapsed)).toBe(true);
  await page.locator('#undo-mark').click();expect(await page.evaluate(()=>testReader.marks)).toEqual([]);
  await page.locator('#redo-mark').click();expect(await page.evaluate(()=>testReader.marks)).toEqual([mark]);
  await button.click();expect(await page.evaluate(()=>testReader.marks.length)).toBe(1);
  await select();await expect.poll(()=>page.evaluate(()=>testReader.marks.length)).toBe(2);
  expect(await page.evaluate(()=>testReader.marks[1])).toMatchObject({...selected,type:tool});
});

for(const [tool,key] of [['highlight','h'],['underline','u']])test(`${key} applies ${tool} to the current text selection`,async({page})=>{
  await open(page);
  await page.locator('.pdf-page[data-page="1"] .textLayer span').first().evaluate(el=>{
    const range=document.createRange();range.selectNodeContents(el);getSelection().removeAllRanges();getSelection().addRange(range);
    el.dispatchEvent(new PointerEvent('pointerup',{bubbles:true}));
  });
  await expect(page.locator('#selection-note')).toBeVisible();
  const selected=await page.evaluate(()=>testReader.selectedNote());
  await page.keyboard.press(key);
  expect(await page.evaluate(()=>testReader.marks)).toEqual([expect.objectContaining({...selected,type:tool})]);
});

test('Notes toggle state follows showing, hiding and switching the sidebar',async({page})=>{
  await open(page);const notes=page.locator('#show-notes'),sidebar=page.locator('#reader-sidebar');
  await expect(notes).toHaveAttribute('aria-pressed','false');
  await notes.click();await expect(sidebar).toBeVisible();await expect(notes).toHaveAttribute('aria-pressed','true');await expect(notes).toHaveAttribute('aria-label','Hide notes');
  await notes.click();await expect(sidebar).toBeHidden();await expect(notes).toHaveAttribute('aria-pressed','false');
  await page.locator('#toggle-reader-sidebar').click();await page.locator('#reader-panel').selectOption('pages');await expect(notes).toHaveAttribute('aria-pressed','false');
  await notes.click();await expect(page.locator('#reader-panel')).toHaveValue('notes');await expect(notes).toHaveAttribute('aria-pressed','true');
  await page.locator('#close-reader-sidebar').click();await expect(notes).toHaveAttribute('aria-pressed','false');
});

test('Toolbar layouts preserve tools and visibility while keeping controls in the title bar',async({page})=>{
  await open(page);
  const toolbar=page.locator('#annotation-toolbar'),toggle=page.locator('#toggle-annotation-toolbar');
  const choose=async mode=>{await page.locator('#toolbar-layout-options summary').click();await page.locator(`[data-toolbar-layout="${mode}"]`).click();};
  expect(await page.locator('#export-pdf').evaluate(el=>getComputedStyle(el).borderTopWidth)).toBe('0px');
  expect(await page.locator('.annotation-tools [data-tool="select"]').evaluate(el=>getComputedStyle(el).boxShadow)).toBe('none');
  await page.locator('#reader-toolbar').screenshot({path:'.qa/layout-reader-horizontal.png'});
  await choose('vertical');await expect(toolbar).toHaveAttribute('data-layout','vertical');
  const rail=await toolbar.boundingBox(),navigation=await page.locator('.reader-navigation').boundingBox();expect(rail.x).toBe(0);expect(rail.width).toBe(52);expect(rail.y).toBeGreaterThanOrEqual(navigation.y+navigation.height);
  await toolbar.locator('[data-tool="note"]').click();await expect(page.locator('#document-scroll')).toHaveAttribute('data-tool','note');
  await toggle.click();await expect(toolbar).toBeHidden();await expect(toggle).toHaveAttribute('aria-pressed','false');
  await page.reload();await page.locator('[data-open]').first().click();await expect(toolbar).toBeHidden();
  await toggle.click();await expect(toolbar).toBeVisible();await expect(toolbar).toHaveAttribute('data-layout','vertical');
  await page.keyboard.press('f');await expect(toolbar).toBeHidden();await page.keyboard.press('Escape');await expect(toolbar).toBeVisible();
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','true');
  await page.locator('#reading-shell').screenshot({path:'.qa/layout-reader-vertical.png'});
  await choose('compact');await expect(page.locator('#compact-reader-tools')).toBeVisible();
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','true');
  await page.locator('#reading-shell').screenshot({path:'.qa/layout-reader-compact.png'});
  expect((await page.locator('#reader-toolbar').boundingBox()).height).toBeLessThan(60);
  await toolbar.locator('[data-tool="ink"]').click();await expect(page.locator('#compact-reader-tools')).toBeHidden();await expect(page.locator('#document-scroll')).toHaveAttribute('data-tool','ink');
  await toggle.click();await page.locator('#pen-width-button').click();await page.locator('#pen-width').selectOption('4');
  expect(await page.evaluate(()=>testReader.penWidth)).toBe(4);await page.keyboard.press('Escape');
  await choose('horizontal');await expect(toolbar).toHaveAttribute('data-layout','horizontal');
  for(const width of [700,430]){await page.setViewportSize({width,height:700});await expect(toggle).toBeInViewport();await expect(page.locator('#export-pdf')).toBeInViewport();expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);}
});

test('original-file saves retain metadata and detect external changes without overwriting',async({page})=>{
  await open(page,annotated);
  await page.evaluate(async()=>{
    const {storedFile,libraryKey}=await import('./shared/browser-library.js'),book=JSON.parse(localStorage.getItem(libraryKey)).books[0];
    const root=await navigator.storage.getDirectory(),handle=await root.getFileHandle('original.pdf',{create:true}),stream=await handle.createWritable();await stream.write(testReader.source);await stream.close();
    const file=await handle.getFile();await storedFile('handle-'+book.id,{handle,size:file.size,lastModified:file.lastModified});globalThis.savedHandle=handle;
  });
  await page.locator('#show-notes').click();await page.locator('.note-card').filter({hasText:'已保存的中文笔记'}).click();await page.locator('#note-text').fill('写回原文件');
  await page.keyboard.press('Control+s');await expect(page.locator('#toast')).toHaveText('PDF saved.');
  const bytes=await page.evaluate(async()=>Array.from(new Uint8Array(await(await savedHandle.getFile()).arrayBuffer())));
  const ideas=readPdfIdeas(await lib.PDFDocument.load(Uint8Array.from(bytes)),lib);expect(ideas).toHaveLength(2);expect(ideas.some(idea=>idea.comment==='写回原文件')).toBe(true);
  await page.evaluate(async()=>{const stream=await savedHandle.createWritable();await stream.write('Changed elsewhere');await stream.close();});
  await page.keyboard.press('Control+s');await expect(page.locator('#toast')).toContainText('changed outside Leaf');
  expect(await page.evaluate(async()=>(await savedHandle.getFile()).text())).toBe('Changed elsewhere');
});
