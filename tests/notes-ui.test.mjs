import test, {describe,before,after,beforeEach,afterEach} from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from '@playwright/test';
import { readFile } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';

const root=resolve(import.meta.dirname,'../src');
const fixture=`<!doctype html><link rel="stylesheet" href="/shared/leaf.css"><link rel="stylesheet" href="/shared/reader-tools.css">
<style>.textLayer{position:absolute;inset:0}.textLayer span{user-select:text}.reader-body{height:calc(100vh - 50px)}.reading-shell{height:100vh}</style>
<section id="reading-shell" class="reading-shell"><header style="height:50px"><button id="select">Select</button><button id="note">Note</button><button id="show-notes">Notes</button><span id="page-number"></span></header>
<div class="reader-body"><aside id="reader-sidebar" class="reader-sidebar notes-sidebar" hidden><div id="reader-sidebar-content"></div></aside><div id="document-scroll" class="document-scroll" tabindex="0"><div id="pages" class="pages"></div></div></div></section>
<script type="module">
import {WebReader} from '/shared/web-reader.js';import {DocumentReader} from '/document-reader.js';import {NativeTextLayer,nativeViewport} from '/desktop/pdf-reader.js';import {createReaderNotes} from '/shared/reader-notes.js';
const $=id=>document.getElementById(id),notes=createReaderNotes({getReader:()=>reader,container:$('reader-sidebar-content'),shell:$('reading-shell'),toast:message=>{window.lastMessage=message;}});
const reader=new WebReader({container:$('document-scroll'),pages:$('pages'),onProgress:view=>{$('page-number').textContent=view.number;},onMarks:()=>{if(!$('reader-sidebar').hidden)notes.render();},onError:e=>{throw e;},onCompose:notes.compose,onIdea:notes.select,onSelection:notes.showSelection,onDraw:notes.position,canCompose:notes.canCompose});
const pdf={numPages:2,getPage:async number=>({userUnit:1,getAnnotations:async()=>[],getViewport:({scale})=>nativeViewport({width:600,height:700},scale),getTextContent:async()=>number===1?[{text:'Selected words for a comment',box:{x:.1,y:.15,width:.75,height:.04}}]:[],render:({canvasContext})=>{canvasContext.fillStyle='white';canvasContext.fillRect(0,0,canvasContext.canvas.width,canvasContext.canvas.height);return {promise:Promise.resolve(),cancel(){}};}})};
reader.pdf=pdf;reader.reader=new DocumentReader({container:reader.container,pages:reader.pages,pdfjs:{TextLayer:NativeTextLayer},onCreate:view=>reader.bindPage(view),onActive:view=>reader.onProgress(view,2),onRender:view=>reader.draw(view),onError:e=>{throw e;},isLocked:()=>!!(reader.drawing||reader.selecting)});
reader.reader.clarityEnabled=false;await reader.reader.open(pdf,1);reader.setTool('select');
$('note').onclick=()=>reader.setTool('note');$('select').onclick=()=>reader.setTool('select');$('show-notes').onclick=()=>{$('reader-sidebar').hidden=false;notes.render();};
document.addEventListener('keydown',e=>{if(e.key==='Escape')reader.cancelDrawing();});
window.reader=reader;window.notes=notes;window.ready=true;
</script>`;

describe('Reader notes',{concurrency:false},()=>{
  let browser,page,errors;
  before(async()=>{browser=await chromium.launch({headless:true,channel:process.platform==='win32'?'msedge':undefined});});
  after(()=>browser.close());
  beforeEach(async()=>{
    page=await browser.newPage({viewport:{width:1200,height:850}});errors=[];
    page.on('pageerror',error=>errors.push(error.message));
    await page.route('https://leaf.test/**',async route=>{
      const path=new URL(route.request().url()).pathname;
      if(path==='/'){await route.fulfill({contentType:'text/html',body:fixture});return;}
      const file=resolve(root,'.'+path);if(!file.startsWith(root+sep)){await route.abort();return;}
      try{await route.fulfill({contentType:extname(file)==='.css'?'text/css':'text/javascript',body:await readFile(file)});}catch{await route.abort();}
    });
    await page.goto('https://leaf.test/');
    try{await page.waitForFunction(()=>window.ready,{},{timeout:5000});}catch(error){throw new Error(errors.join('\n')||error.message);}
    await page.locator('#show-notes').click();
    await page.evaluate(async()=>{
      const {SharedNotesController}=await import('/shared/annotation-store.js');
      const rows=new Map();window.noteRows=rows;
      const store={subscribe(){},async list(){return structuredClone([...rows.values()]);},
        async create(documentId,revisionId,mark){
          const result={id:mark.id,documentId,anchorRevisionId:revisionId,pageIndex:mark.page-1,kind:mark.region?'region':mark.type,comment:mark.comment,excerpt:mark.text||'',color:mark.color,geometry:mark.quads?{quads:mark.quads}:{point:mark.point},version:1,deleted:false,created:1730000000000,updated:1730000000000};
          rows.set(mark.id,result);return structuredClone(result);
        },
        async update(documentId,note,changes){
          if(window.noteWriteGate)await window.noteWriteGate;
          const current=rows.get(note.id);
          if(current.version!==note.version)throw Object.assign(new Error('This Note changed.'),{code:'Conflict'});
          const result={...current,...changes,version:current.version+1,updated:current.updated+60000};rows.set(note.id,result);return structuredClone(result);
        },
        async remove(documentId,note){if(window.failNoteDelete)throw new Error('Connection lost.');return this.update(documentId,note,{deleted:true});}
      };
      window.prepareSharedNote=async()=>{
        notes.reset();window.noteWriteGate=null;window.failNoteDelete=false;
        reader.sharedNotes??=new SharedNotesController(reader,store);
        await reader.reader.goTo(1);reader.setTool('select');
        rows.clear();rows.set('shared',{id:'shared',documentId:'doc',anchorRevisionId:'revision',pageIndex:0,kind:'note',comment:'已保存的笔记',excerpt:'',color:'#89b6e4',geometry:{point:[.2,.3]},version:1,deleted:false,created:1730000000000,updated:1730000000000});
        await reader.sharedNotes.load('doc','revision');notes.render();
      };
    });
  });
  afterEach(async()=>{try{assert.deepEqual(errors,[]);}finally{await page.close();}});
  test('selected text offers Add note and preserves the quote while typing multiple lines',async()=>{
    // Opening the sidebar resizes the page and replaces its text layer.
    await page.waitForFunction(()=>{
      const view=reader.reader.views[0];
      return view.ready&&!view.promise&&Math.abs(view.element.offsetWidth-reader.reader.available().width)<2;
    });
    const text=page.locator('.pdf-page[data-page="1"] .textLayer span');
    await text.evaluate(element=>{const range=document.createRange();range.selectNodeContents(element);const selection=window.getSelection();selection.removeAllRanges();selection.addRange(range);element.dispatchEvent(new PointerEvent('pointerup',{bubbles:true}));});
    await page.locator('#selection-note').waitFor({state:'visible'});await page.locator('#selection-note').click();
    assert.equal(await page.locator('#note-excerpt').textContent(),'Selected words for a comment');
    await page.locator('#note-text').fill('中文评论');await page.keyboard.press('Enter');await page.keyboard.type('Second line');
    assert.equal(await page.locator('#note-composer').isVisible(),true);
    await page.keyboard.press('Control+Enter');
    const mark=await page.evaluate(()=>reader.marks[0]);assert.equal(mark.comment,'中文评论\nSecond line');assert.equal(mark.text,'Selected words for a comment');assert.equal(mark.type,'highlight');
    assert.equal(await page.locator('.note-pin').count(),1);
  });
  test('blank page drag creates a colored region with no screenshot and can cancel cleanly',async()=>{
    await page.evaluate(()=>reader.add({id:'existing',type:'note',page:1,point:[.2,.3],comment:'Keep this note'}));
    await page.evaluate(()=>reader.reader.goTo(2));await page.locator('#note').click();
    const area=await page.locator('.pdf-page[data-page="2"]').boundingBox();
    const drag=async()=>{await page.mouse.move(area.x+70,area.y+90);await page.mouse.down();await page.mouse.move(area.x+260,area.y+200,{steps:8});await page.mouse.up();};
    await drag();await page.locator('#note-text').fill('取消的区域');await page.keyboard.press('Escape');
    assert.equal(await page.evaluate(()=>reader.marks.length),1);assert.equal(await page.locator('.note-selection').count(),0);
    await drag();await page.locator('[data-note-color="#89b6e4"]').click();await page.locator('#note-text').fill('蓝色图表评论');await page.locator('#note-add').click();
    const mark=await page.evaluate(()=>reader.marks[1]);assert.equal(mark.region,true);assert.equal(mark.color,'#89b6e4');assert.equal(mark.screenshot,undefined);assert.equal(mark.page,2);
  });
  test('overview remains visible while opening and editing a note, and filters follow pages',async()=>{
    await page.evaluate(()=>{
      const quad=[[.1,.2],[.4,.2],[.1,.23],[.4,.23]];
      reader.add({type:'highlight',page:1,quads:[quad],text:'Selected words for a comment',comment:'中文评论\nSecond line'});
      reader.add({type:'highlight',region:true,page:2,quads:[quad],color:'#89b6e4',comment:'蓝色图表评论'});
    });
    await page.locator('#show-notes').click();assert.equal(await page.locator('.note-card').count(),2);
    await page.locator('.note-card').first().click();await page.locator('#note-composer').waitFor({state:'visible'});
    assert.equal(await page.locator('#page-number').textContent(),'1');assert.equal(await page.locator('.note-card').count(),2);
    await page.locator('#note-text').fill('编辑中文评论');await page.locator('#note-close').click();
    assert.match(await page.locator('.note-card').first().textContent(),/编辑中文评论/);
    await page.evaluate(()=>reader.undo());assert.match(await page.locator('.note-card').first().textContent(),/Second line/);
    await page.evaluate(()=>reader.redo());assert.match(await page.locator('.note-card').first().textContent(),/编辑中文评论/);
    await page.locator('#notes-search').fill('蓝色');assert.equal(await page.locator('.note-card').count(),1);
    await page.locator('.note-card').click();await page.locator('#note-composer').waitFor({state:'visible'});
    assert.equal(await page.locator('#page-number').textContent(),'2');
    await page.setViewportSize({width:700,height:680});
    await page.waitForFunction(()=>{const p=document.getElementById('note-composer').getBoundingClientRect();return p.left>=0&&p.right<=innerWidth&&p.top>=0&&p.bottom<=innerHeight;});
    const popup=await page.locator('#note-composer').boundingBox();assert.ok(popup.x>=0&&popup.x+popup.width<=700);assert.ok(popup.y>=0&&popup.y+popup.height<=680);
    await page.locator('#note-close').click();await page.locator('#notes-scope').selectOption('current');assert.equal(await page.locator('.note-card').count(),1);
  });
  test('annotation categories combine with search, page scope and sorting, and counts follow deletion and undo',async()=>{
    await page.evaluate(async()=>{
      await prepareSharedNote();await reader.reader.goTo(1);
      const base=noteRows.get('shared'),quad=[[.1,.2],[.4,.2],[.1,.23],[.4,.23]];
      for(const [id,kind,pageIndex,comment,created,geometry] of [
        ['underline-1','underline',0,'',1000,{quads:[quad]}],
        ['underline-2','underline',1,'Second page',3000,{quads:[quad]}],
        ['underline-3','underline',0,'中文标注',2000,{quads:[quad]}],
        ['highlight','highlight',1,'',1000,{quads:[quad]}],
        ['area','region',0,'区域批注',1000,{quad}],
        ['ink','ink',0,'',1000,{paths:[[[.1,.2],[.4,.3]]],width:2}],
      ])noteRows.set(id,{...base,id,kind,pageIndex,comment,created,geometry});
      await reader.sharedNotes.refresh();notes.render();
    });
    const underlineIds=()=>page.locator('[data-note-type="underline"] .note-card').evaluateAll(cards=>cards.map(card=>card.dataset.noteId));
    assert.deepEqual(await page.locator('.note-group').evaluateAll(groups=>groups.map(group=>group.dataset.noteType)),['highlight','underline','region','note','ink']);
    assert.deepEqual(await page.locator('.note-group-count').allTextContents(),['1','3','1','1','1']);
    assert.deepEqual(await underlineIds(),['underline-1','underline-3','underline-2']);
    await page.locator('#notes-type').selectOption('underline');
    assert.equal(await page.locator('.note-group').count(),1);
    assert.equal(await page.locator('#notes-count').textContent(),'3 of 7 annotations');
    await page.locator('#notes-sort').selectOption('newest');
    assert.deepEqual(await underlineIds(),['underline-2','underline-3','underline-1']);
    await page.locator('#notes-scope').selectOption('current');
    assert.deepEqual(await underlineIds(),['underline-3','underline-1']);
    await page.locator('#notes-search').fill('中文');
    assert.deepEqual(await underlineIds(),['underline-3']);
    assert.equal(await page.locator('.note-group-count').textContent(),'1');
    await page.locator('#notes-search').fill('missing text');
    assert.equal(await page.locator('.note-card').count(),0);
    assert.equal(await page.locator('.notes-empty h3').textContent(),'No matching annotations');
    await page.locator('#notes-search').fill('');await page.locator('#notes-scope').selectOption('all');
    await page.locator('[data-note-page="underline:1"]>summary').click();
    await page.locator('[data-note-id="underline-1"]').click();
    await page.locator('#note-delete').click();await page.locator('#note-composer').waitFor({state:'hidden'});
    assert.equal(await page.locator('.note-group-count').textContent(),'2');
    assert.equal(await page.locator('#notes-count').textContent(),'2 of 6 annotations');
    await page.evaluate(()=>reader.undo());
    assert.equal(await page.locator('.note-group-count').textContent(),'3');
    await page.locator('#notes-type').selectOption('region');
    assert.deepEqual(await page.locator('.note-card').evaluateAll(cards=>cards.map(card=>card.dataset.noteId)),['area']);
    await page.evaluate(()=>prepareSharedNote());
    assert.equal(await page.locator('#notes-type').inputValue(),'all');
    assert.equal(await page.locator('#notes-count').textContent(),'1 annotation');
  });
  test('same-page annotations share an expandable card while individual deletion, undo and search remain available',async()=>{
    await page.evaluate(async()=>{
      await prepareSharedNote();
      const base=noteRows.get('shared'),geometry={quads:[[[.1,.2],[.4,.2],[.1,.23],[.4,.23]]]};noteRows.clear();
      for(let i=1;i<=6;i++)noteRows.set('underline-'+i,{...base,id:'underline-'+i,kind:'underline',geometry,comment:i===3?'需要复习':'',created:base.created+i});
      noteRows.set('next-page',{...base,id:'next-page',kind:'underline',pageIndex:1,geometry,comment:''});
      noteRows.set('highlight',{...base,id:'highlight',kind:'highlight',geometry,comment:''});
      await reader.sharedNotes.refresh();notes.render();
    });
    const group=page.locator('[data-note-page="underline:1"]'),summary=group.locator('summary');
    assert.equal(await summary.textContent(),'Page 1 · 6 underlines');
    assert.equal(await group.locator('.note-card:visible').count(),0);
    assert.equal(await page.locator('[data-note-id="next-page"]').isVisible(),true);
    assert.equal(await page.locator('[data-note-id="highlight"]').isVisible(),true);
    assert.equal(await page.evaluate(()=>noteRows.size),8);
    await summary.focus();await summary.press('Enter');
    await group.locator('.note-card').first().waitFor({state:'visible'});
    const remountSidebar=()=>page.evaluate(async()=>{await notes.leave();document.getElementById('reader-sidebar-content').innerHTML='<p>Outline panel</p>';notes.render();});
    await remountSidebar();assert.equal(await group.evaluate(element=>element.open),true);
    assert.equal(await group.locator('.note-meta').first().textContent(),'Underline 1');
    await group.locator('[data-note-id="underline-3"]').click();
    assert.equal(await page.locator('#note-text').inputValue(),'需要复习');
    await page.locator('#note-delete').click();await page.locator('#note-composer').waitFor({state:'hidden'});
    assert.equal(await summary.textContent(),'Page 1 · 5 underlines');
    assert.equal(await group.evaluate(element=>element.open),true);
    await page.evaluate(()=>reader.undo());
    assert.equal(await summary.textContent(),'Page 1 · 6 underlines');
    assert.equal(await group.locator('.note-card:visible').count(),6);
    await summary.click();await page.evaluate(()=>reader.sharedNotes.refresh());
    await remountSidebar();
    assert.equal(await group.evaluate(element=>element.open),false);
    await page.locator('#notes-search').fill('需要复习');
    assert.equal(await page.locator('.note-page').count(),0);
    assert.equal(await page.locator('.note-card:visible').count(),1);
    assert.equal(await page.locator('.note-card').getAttribute('data-note-id'),'underline-3');
    await page.locator('#notes-search').fill('');
    assert.equal(await summary.textContent(),'Page 1 · 6 underlines');
    assert.equal(await group.evaluate(element=>element.open),false);
    await page.evaluate(()=>notes.select('underline-3'));
    assert.equal(await group.evaluate(element=>element.open),true);
    await page.locator('#note-close').click();
  });
  test('imported underlines without comments can be deleted directly and stay deleted after reopening',async()=>{
    await page.evaluate(async()=>{
      await prepareSharedNote();
      noteRows.set('shared',{...noteRows.get('shared'),kind:'underline',comment:'',geometry:{quads:[[[.1,.2],[.4,.2],[.1,.23],[.4,.23]]]}});
      await reader.sharedNotes.refresh();await notes.select('shared');
    });
    assert.equal(await page.locator('.note-card').textContent(),'Page 1 · Underline');
    assert.equal(await page.locator('#note-source').textContent(),'Underline · Page 1');
    assert.equal(await page.locator('#note-delete').isVisible(),true);
    await page.locator('#note-delete').click();await page.locator('#note-composer').waitFor({state:'hidden'});
    await page.evaluate(()=>reader.sharedNotes.load('doc','revision'));
    assert.equal(await page.locator('.note-card').count(),0);
    assert.equal(await page.evaluate(()=>noteRows.get('shared').deleted),true);
  });
  test('highlights show their excerpt without an empty comment row and display comments when added',async()=>{
    await page.evaluate(async()=>{
      await prepareSharedNote();
      noteRows.set('shared',{...noteRows.get('shared'),kind:'highlight',comment:' \n',excerpt:'选中的中文',geometry:{quads:[[[.1,.2],[.4,.2],[.1,.23],[.4,.23]]]}});
      await reader.sharedNotes.refresh();await notes.select('shared');
    });
    assert.equal(await page.locator('.note-meta').textContent(),'Page 1 · Highlight');
    assert.equal(await page.locator('.note-card blockquote').textContent(),'选中的中文');
    assert.equal(await page.locator('.note-card p').count(),0);
    assert.equal(await page.locator('#note-source').textContent(),'Highlight · Page 1');
    await page.locator('#note-text').fill('新增评论');await page.locator('#note-close').click();
    await page.locator('#note-composer').waitFor({state:'hidden'});
    assert.equal(await page.locator('.note-card p').textContent(),'新增评论');
    assert.equal(await page.locator('.note-card blockquote').textContent(),'选中的中文');
  });
  test('empty comment drafts do not autosave when opened, recolored, closed or replaced',async()=>{
    await page.evaluate(async()=>{
      await prepareSharedNote();await notes.compose({type:'highlight',region:true,page:1,color:'#e3b552',quads:[[[.1,.2],[.4,.2],[.1,.3],[.4,.3]]]});
    });
    await page.locator('[data-note-color="#89b6e4"]').click();
    await page.waitForTimeout(400);
    assert.equal(await page.evaluate(()=>noteRows.size),1);
    assert.equal(await page.locator('#note-delete').isVisible(),false);
    assert.equal(await page.evaluate(()=>notes.dirty),false);
    await page.locator('#note-text').fill('   \n');await page.locator('#note-close').click();
    await page.locator('#note-composer').waitFor({state:'hidden'});
    await page.evaluate(async()=>{
      await notes.compose({type:'note',page:1,color:'#e3b552',point:[.2,.3]});
      window.emptyDraftCanLeave=notes.canCompose();
      await notes.select('shared');
    });
    assert.equal(await page.evaluate(()=>emptyDraftCanLeave),true);
    assert.equal(await page.locator('#note-text').inputValue(),'已保存的笔记');
    assert.equal(await page.evaluate(()=>noteRows.size),1);
    await page.locator('#note-close').click();
  });
  test('color-only drafts stay dirty through debounce, saving and failure until accepted or discarded',async()=>{
    await page.evaluate(async()=>{await prepareSharedNote();await notes.select('shared');window.noteWriteGate=new Promise(resolve=>window.finishNoteWrite=resolve);});
    const immediate=await page.evaluate(()=>{document.querySelector('[data-note-color="#e3b552"]').click();return {dirty:notes.dirty,pending:reader.sharedNotes.dirty};});
    assert.deepEqual(immediate,{dirty:true,pending:false});
    await page.waitForFunction(()=>reader.sharedNotes.pending.has('shared'));
    assert.equal(await page.evaluate(()=>notes.dirty),true);
    await page.evaluate(()=>{window.noteWriteGate=null;finishNoteWrite();});
    await page.waitForFunction(()=>noteRows.get('shared').color==='#e3b552'&&!notes.dirty);
    await page.evaluate(()=>noteRows.set('shared',{...noteRows.get('shared'),version:3}));
    await page.locator('[data-note-color="#e89594"]').click();
    await page.waitForFunction(()=>reader.sharedNotes.errors.has('shared'));
    assert.equal(await page.evaluate(()=>notes.dirty),true);
    assert.equal(await page.locator('#note-text').inputValue(),'已保存的笔记');
    await page.locator('#note-menu summary').click();await page.locator('#note-discard').click();
    assert.equal(await page.evaluate(()=>notes.dirty),false);
    assert.equal(await page.evaluate(()=>reader.sharedNotes.dirty),false);
    assert.equal(await page.evaluate(()=>noteRows.get('shared').color),'#e3b552');
  });
  test('an unrelated failed save does not prevent deleting a saved note or accepting a new note',async()=>{
    await page.evaluate(async()=>{
      await prepareSharedNote();noteRows.set('failed',{...noteRows.get('shared'),id:'failed',comment:'Original'});
      await reader.sharedNotes.refresh();noteRows.set('failed',{...noteRows.get('failed'),version:2,comment:'Remote edit'});
      await reader.sharedNotes.update('failed',{comment:'Keep my input'},1);await notes.select('shared');
    });
    await page.locator('#note-delete').click();await page.locator('#note-composer').waitFor({state:'hidden'});
    assert.equal(await page.evaluate(()=>noteRows.get('shared').deleted),true);
    await page.evaluate(()=>notes.compose({type:'note',page:1,color:'#e3b552',point:[.4,.5]}));
    await page.locator('#note-text').fill('Independent note');
    await page.waitForFunction(()=>[...noteRows.values()].some(note=>note.comment==='Independent note')&&!notes.dirty);
    assert.equal(await page.locator('#note-feedback').textContent(),'Saved in Leaf');
    assert.equal(await page.locator('#note-delete').isVisible(),true);
    assert.equal(await page.evaluate(()=>reader.sharedNotes.pending.get('failed').after.comment),'Keep my input');
    assert.equal(await page.evaluate(()=>reader.sharedNotes.errors.has('failed')),true);
  });
  test('a newly autosaved note exposes Delete immediately without closing and reopening it',async()=>{
    await page.evaluate(async()=>{await prepareSharedNote();await notes.compose({type:'note',page:1,color:'#e3b552',point:[.2,.3]});});
    await page.locator('#note-text').fill('新增的中文批注');
    await page.waitForFunction(()=>noteRows.size===2);
    await page.locator('#note-delete').waitFor({state:'visible'});
    await page.locator('#note-delete').click();await page.locator('#note-composer').waitFor({state:'hidden'});
    assert.equal(await page.locator('.note-card').count(),1);
    await page.evaluate(()=>reader.undo());
    assert.equal(await page.locator('.note-card').count(),2);
    assert.equal(await page.evaluate(()=>[...noteRows.values()].find(note=>note.id!=='shared').comment),'新增的中文批注');
  });
  test('Delete note works after opening during a pending save, and undo restores it',async()=>{
    await page.evaluate(async()=>{
      await prepareSharedNote();window.noteWriteGate=new Promise(resolve=>window.finishNoteWrite=resolve);
      void reader.sharedNotes.update('shared',{comment:'保存中的笔记'});await notes.select('shared');
      finishNoteWrite();await reader.sharedNotes.flush();window.noteWriteGate=null;
    });
    assert.equal(await page.locator('#note-delete').isEnabled(),true);
    await page.locator('#note-delete').click();await page.locator('#note-composer').waitFor({state:'hidden'});
    await page.evaluate(()=>reader.sharedNotes.flush());
    assert.equal(await page.evaluate(()=>noteRows.get('shared').deleted),true);
    assert.equal(await page.locator('.note-card').count(),0);assert.equal(await page.locator('.note-pin').count(),0);
    await page.evaluate(async()=>{await reader.undo();await reader.sharedNotes.refresh();});
    await page.locator('.note-pin').waitFor({state:'visible'});
    assert.equal(await page.locator('.note-card').count(),1);assert.equal(await page.locator('.note-pin').count(),1);
    assert.equal(await page.evaluate(()=>noteRows.get('shared').comment),'保存中的笔记');
    await page.evaluate(()=>reader.redo());assert.equal(await page.locator('.note-card').count(),0);
  });
  test('Delete note waits for an in-flight autosave and uses its accepted version',async()=>{
    await page.evaluate(async()=>{await prepareSharedNote();await notes.select('shared');window.noteWriteGate=new Promise(resolve=>window.finishNoteWrite=resolve);});
    await page.locator('#note-text').fill('刚编辑的中文');
    await page.waitForFunction(()=>reader.sharedNotes.pending.has('shared'));
    await page.locator('#note-delete').click();
    await page.evaluate(()=>{finishNoteWrite();window.noteWriteGate=null;});
    await page.waitForFunction(()=>noteRows.get('shared').deleted,{},{timeout:2000});
    await page.locator('#note-composer').waitFor({state:'hidden'});
    await page.evaluate(()=>reader.sharedNotes.flush());
    assert.equal(await page.locator('.note-card').count(),0);assert.equal(await page.locator('.note-pin').count(),0);
    await page.evaluate(()=>reader.sharedNotes.load('doc','revision'));
    assert.equal(await page.locator('.note-card').count(),0);
  });
  test('note properties retain creation time and show the accepted update time after autosave',async()=>{
    await page.evaluate(async()=>{await prepareSharedNote();await notes.select('shared');});
    const created=await page.locator('#note-created').getAttribute('datetime');
    assert.equal(created,new Date(1730000000000).toISOString());
    await page.locator('#note-text').fill('更新时间');
    await page.waitForFunction(()=>noteRows.get('shared').version===2);
    assert.equal(await page.locator('#note-created').getAttribute('datetime'),created);
    assert.equal(await page.locator('#note-updated').getAttribute('datetime'),new Date(1730000060000).toISOString());
    await page.locator('#note-close').click();
  });
  test('one close waits for autosave and includes text typed during that save',async()=>{
    await page.evaluate(async()=>{await prepareSharedNote();await notes.select('shared');window.noteWriteGate=new Promise(resolve=>window.finishNoteWrite=resolve);});
    await page.locator('#note-text').fill('第一段');
    await page.waitForFunction(()=>reader.sharedNotes.pending.has('shared'));
    await page.locator('#note-text').fill('第一段，后续输入');
    await page.locator('#note-close').click();
    assert.equal(await page.locator('#note-composer').isVisible(),true);
    await page.evaluate(()=>{window.noteWriteGate=null;finishNoteWrite();});
    await page.locator('#note-composer').waitFor({state:'hidden'});
    assert.equal(await page.evaluate(()=>noteRows.get('shared').comment),'第一段，后续输入');
  });
  test('failed save and disconnected retry keep input until a successful retry closes the note',async()=>{
    await page.evaluate(async()=>{
      await prepareSharedNote();await notes.select('shared');
      noteRows.set('shared',{...noteRows.get('shared'),version:2,comment:'Changed elsewhere'});
    });
    await page.locator('#note-text').fill('保留我的输入');await page.locator('#note-close').click();
    await page.waitForFunction(()=>document.getElementById('note-feedback').textContent.includes('Changed elsewhere'));
    assert.equal(await page.locator('#note-composer').isVisible(),true);
    assert.equal(await page.locator('#note-text').inputValue(),'保留我的输入');
    await page.evaluate(()=>{window.originalNoteList=reader.sharedNotes.store.list;reader.sharedNotes.store.list=async()=>{throw new Error('Connection lost during retry.');};});
    await page.locator('#note-add').click();
    await page.waitForFunction(()=>document.getElementById('note-feedback').textContent.includes('Connection lost during retry.'));
    assert.equal(await page.locator('#note-text').inputValue(),'保留我的输入');
    assert.equal(await page.locator('#note-composer').isVisible(),true);
    await page.evaluate(()=>reader.sharedNotes.store.list=originalNoteList);
    await page.locator('#note-add').click();await page.locator('#note-composer').waitFor({state:'hidden'});
    assert.equal(await page.evaluate(()=>noteRows.get('shared').comment),'保留我的输入');
  });
  test('a failed delete keeps the note open with feedback and can be retried',async()=>{
    await page.evaluate(async()=>{await prepareSharedNote();await notes.select('shared');window.failNoteDelete=true;});
    await page.locator('#note-delete').click();
    await page.waitForFunction(()=>document.getElementById('note-feedback').textContent.includes('Connection lost.'),{},{timeout:2000});
    assert.equal(await page.locator('#note-composer').isVisible(),true);
    assert.equal(await page.locator('.note-card').count(),1);assert.equal(await page.locator('.note-pin').count(),1);
    assert.equal(await page.locator('#note-text').inputValue(),'已保存的笔记');
    await page.evaluate(()=>window.failNoteDelete=false);
    await page.locator('#note-delete').click();
    await page.waitForFunction(()=>noteRows.get('shared').deleted,{},{timeout:2000});
    await page.locator('#note-composer').waitFor({state:'hidden'});
  });
  test('resizing keeps the last page image until its replacement has finished rendering',async()=>{
    await page.evaluate(async()=>{
      reader.sharedNotes=null;reader.marks=[];reader.changed();await reader.reader.goTo(1);
      const document=reader.reader,original=document.pdf.getPage;
      window.finishPageRender=null;window.oldPageCanvas=document.views[0].displayCanvas;
      document.pdf.getPage=async number=>{
        const page=await original(number);
        if(number===1){const render=page.render;page.render=options=>{const task=render(options);return {...task,promise:task.promise.then(()=>new Promise(resolve=>window.finishPageRender=resolve))};};}
        return page;
      };
      document.setFit('custom',.8);
    });
    await page.waitForFunction(()=>!!window.finishPageRender);
    assert.equal(await page.evaluate(()=>oldPageCanvas.isConnected&&oldPageCanvas.width>0&&oldPageCanvas.height>0),true);
    await page.evaluate(()=>finishPageRender());
    await page.waitForFunction(()=>reader.reader.views[0].ready);
    assert.equal(await page.evaluate(()=>oldPageCanvas.isConnected),false);
    assert.equal(await page.evaluate(()=>reader.reader.views[0].displayCanvas.width>0),true);
  });
});
