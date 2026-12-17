import {test,expect} from '@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve,extname,sep} from 'node:path';
import {createCanvas} from '@napi-rs/canvas';

const root=resolve(import.meta.dirname,'../../src'),dist=resolve(root,'../dist');
const canvas=createCanvas(400,500),context=canvas.getContext('2d');
context.fillStyle='#fff';context.fillRect(0,0,400,500);context.fillStyle='#333';context.fillText('Native reader',30,30);
const image=canvas.toBuffer('image/png');

async function host(page){
  const book={id:'render-test',title:'Reading',filename:'reading.pdf',folder:'C:/Books',tags:[],shelves:[],page:1,pages:200,lastOpened:0,favorite:false,finished:false,source:'desktop'};
  const library={version:2,revision:0,total:1,counts:{total:1,recent:0,favorites:0},folders:[],tags:[],shelves:[],books:[book]};
  const state={renders:[],cancelled:[],texts:[],progress:0,session:0,request:0,held:[],hold:false,failText:false};
  await page.route('https://leaf.test/**',async route=>{
    const pathname=new URL(route.request().url()).pathname;
    if(pathname.startsWith('/render/')){
      const [, ,session,number,width,request]=pathname.split('/');
      state.renders.push({session,page:Number(number),width:Number(width),request});
      if(state.hold)await new Promise(resolve=>state.held.push(resolve));
      try{await route.fulfill({body:image,contentType:'image/png'});}catch{}
      return;
    }
    const base=pathname.startsWith('/vendor/')?dist:root,path=resolve(base,'.'+pathname);
    if(!path.startsWith(base+sep)){await route.abort();return;}
    try{
      let body=await readFile(path);
      if(pathname==='/main.js')body=Buffer.concat([Buffer.from("import {NativeReader} from './desktop/pdf-reader.js';const open=NativeReader.prototype.open;NativeReader.prototype.open=async function(...args){window.testReader=this;return open.apply(this,args);};\n"),body]);
      await route.fulfill({body,contentType:({'.html':'text/html','.js':'text/javascript','.mjs':'text/javascript','.css':'text/css','.svg':'image/svg+xml','.ttf':'font/ttf'})[extname(path)]||'application/octet-stream'});
    }catch{await route.fulfill({status:404,body:''});}
  });
  await page.exposeBinding('nativeRequest',(_,message)=>{
    switch(message.method){
      case 'library.init':return {library,capabilities:{}};
      case 'library.search':return library;
      case 'library.cover':return null;
      case 'client.open':return {token:'render',writerEpoch:'epoch'};
      case 'reading.activate':return {leaseId:'render',pageIndex:0};
      case 'reading.update':state.progress++;return {accepted:true};
      case 'annotation.list':return {items:[],after:null};
      case 'pdf.writeback-status':return {state:'saved',message:'Saved'};
      case 'bookmark.list':return {items:[],nextPage:null};
      case 'window.regions':return {captionInset:144};
      case 'pdf.open':return {session:'session-'+(++state.session),revisionId:'revision-'+state.session,numPages:200,sizes:Array.from({length:200},()=>({width:400,height:500})),outline:[],fileVersion:'1',fileSize:100,readOnly:false};
      case 'pdf.prepare-render':return 'request-'+(++state.request);
      case 'pdf.cancel-render':state.cancelled.push(message.params.request);return true;
      case 'pdf.text':{
        state.texts.push(message.params);
        if(state.failText){state.failText=false;throw new Error('Text unavailable');}
        return [{text:'中文 reading',box:{x:.1,y:.1,width:.2,height:.03}}];
      }
      default:return true;
    }
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(_,fn)=>receive=fn,postMessage:message=>window.nativeRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}),error=>receive({data:{id:message.id,ok:false,error:error.message}}))}};});
  await page.goto('https://leaf.test/index.html');await page.locator('[data-open]').click();
  await page.waitForFunction(()=>window.testReader?.reader?.views[0].ready);
  return state;
}
async function settled(page){
  // Allow the initial resize notification and its one-shot debounce to complete.
  await expect.poll(()=>page.evaluate(()=>{
    const r=testReader.reader;return r.views[0].ready&&!r.zoomTimer&&!r.views.some(v=>v.promise);
  })).toBe(true);
}

test('native printing renders only requested pages, cancels pending work and retries',async({page})=>{
  const state=await host(page);await settled(page);
  await page.evaluate(()=>{window.prints=[];window.print=()=>prints.push(document.querySelectorAll('#leaf-print-pages img').length);});
  state.renders=[];state.hold=true;
  await page.keyboard.press('Control+p');await page.selectOption('#print-pages','custom');
  await page.fill('#print-range','87-88, 200');await page.locator('#print-dialog [type=submit]').click();
  await expect.poll(()=>state.held.length).toBe(1);
  await page.locator('#print-dialog [type=button]').click();
  await expect.poll(()=>state.cancelled).toContain(state.renders[0].request);
  state.hold=false;state.held.splice(0).forEach(resolve=>resolve());
  await expect(page.locator('#print-pdf')).toBeEnabled();
  expect(await page.evaluate(()=>prints)).toEqual([]);
  await page.locator('#print-pdf').click();await page.selectOption('#print-pages','custom');
  await page.fill('#print-range','87-88, 200');await page.locator('#print-dialog [type=submit]').click();
  await expect.poll(()=>page.evaluate(()=>prints)).toEqual([3]);
  expect(state.renders.map(r=>r.page)).toEqual([87,87,88,200]);
  await expect(page.locator('#page-number')).toHaveValue('1');
  await expect(page.locator('#leaf-print-pages,#print-dialog')).toHaveCount(0);
});

test('native compact reading preserves page navigation while neighboring margins resolve',async({page})=>{
  await host(page);await settled(page);
  await page.locator('#reading-options summary').click();await page.locator('#toggle-page-whitespace').click();
  await expect(page.locator('#document-scroll')).toHaveAttribute('data-hide-whitespace','true');
  await page.locator('#page-number').fill('20');await page.locator('#page-number').press('Enter');
  await expect.poll(()=>page.evaluate(()=>{const r=testReader.reader;return r.page===20&&r.views[19].ready&&!r.views.some(v=>v.promise);})).toBe(true);
  await expect(page.locator('#page-number')).toHaveValue('20');await expect(page.getByRole('progressbar',{name:'Reading progress'})).toHaveAttribute('aria-valuenow','10');
  const crop=await page.evaluate(()=>{const v=testReader.reader.views[19];return {top:v.cropTop,bottom:v.cropBottom,height:v.element.offsetHeight};});
  expect(crop.bottom).toBeGreaterThan(0);expect(crop.bottom).toBeLessThanOrEqual(crop.height*.25);
  expect(await page.evaluate(()=>{testReader.selecting=true;const changed=testReader.reader.setHideWhitespace(false);testReader.selecting=false;return changed;})).toBe(false);
  await page.locator('#page-number').fill('200');await page.locator('#page-number').press('Enter');
  await expect(page.locator('#page-number')).toHaveValue('200');await expect(page.getByRole('progressbar',{name:'Reading progress'})).toHaveAttribute('aria-valuenow','100');
  for(const width of [1280,900]){
    await page.setViewportSize({width,height:900});await expect(page.locator('#export-pdf')).toBeInViewport();
    const right=await page.locator('#export-pdf').evaluate(el=>el.getBoundingClientRect().right);expect(right).toBeLessThanOrEqual(width-144);
  }
});

test('native zoom reuses text, leaves page navigation intact, and locks during Hand dragging',async({page})=>{
  const state=await host(page);
  await page.locator('#toggle-reader-sidebar').click();await page.locator('#reader-panel').selectOption('pages');
  await settled(page);
  // The initial reading lease queues its first progress update independently of rendering.
  await expect.poll(()=>state.progress).toBeGreaterThan(0);
  const before=state.progress;
  const changes=await page.evaluate(async()=>{
    const r=testReader.reader,content=document.getElementById('reader-sidebar-content'),original=content.querySelector('[data-page]');
    for(let i=0;i<8;i++){
      const v=r.views[0],box=v.element.getBoundingClientRect();
      v.element.dispatchEvent(new WheelEvent('wheel',{bubbles:true,cancelable:true,ctrlKey:true,deltaY:-10,clientX:box.left+200,clientY:box.top+200}));
      await new Promise(requestAnimationFrame);await new Promise(resolve=>setTimeout(resolve,30));
    }
    return {same:original===content.querySelector('[data-page]'),page:r.page};
  });
  expect(changes).toEqual({same:true,page:1});expect(state.progress).toBe(before);
  await settled(page);
  expect(state.texts.filter(item=>item.page===1)).toHaveLength(1);
  await expect(page.locator('.pdf-page[data-page="1"] .textLayer')).toContainText('中文 reading');
  await page.locator('#close-reader-sidebar').click();await settled(page);
  await page.evaluate(()=>testReader.setTool('hand'));
  const area=await page.locator('#document-scroll').boundingBox();await page.mouse.move(area.x+200,area.y+200);await page.mouse.down();
  const hand=await page.evaluate(async()=>{
    const r=testReader.reader,v=r.views[r.page-1],before=v.scale,box=v.element.getBoundingClientRect();
    v.element.dispatchEvent(new WheelEvent('wheel',{bubbles:true,cancelable:true,ctrlKey:true,deltaY:-120,clientX:box.left+200,clientY:box.top+200}));
    await new Promise(requestAnimationFrame);return {active:testReader.pan.active,locked:r.isLocked(),unchanged:before===v.scale};
  });
  await page.mouse.up();expect(hand).toEqual({active:true,locked:true,unchanged:true});
});

test('native text cache retries failures and expires with the document session',async({page})=>{
  const state=await host(page);await settled(page);state.failText=true;
  expect(await page.evaluate(async()=>{try{await(await testReader.pdf.getPage(50)).getTextContent();return 'unexpected';}catch(error){return error.message;}})).toBe('Text unavailable');
  expect(await page.evaluate(async()=>(await(await testReader.pdf.getPage(50)).getTextContent())[0].text)).toBe('中文 reading');
  expect(state.texts.filter(item=>item.page===50)).toHaveLength(2);
  await page.locator('#back-library').click();
  await page.locator('[data-open]').click();
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','true');
  await settled(page);
  expect(state.texts.filter(item=>item.page===1).map(item=>item.session)).toEqual(['session-1','session-2']);
});

test('native cancellations release reservations before fetch and during an image request',async({page})=>{
  const state=await host(page);await settled(page);
  const early=await page.evaluate(async()=>{
    const native=await testReader.pdf.getPage(50),canvas=document.createElement('canvas');canvas.width=400;canvas.height=500;
    const task=native.render({canvasContext:canvas.getContext('2d')});task.cancel();
    try{await task.promise;return 'unexpected';}catch(error){return error.name;}
  });
  expect(early).toBe('AbortError');await expect.poll(()=>state.cancelled.length).toBe(1);
  expect(state.renders.some(request=>request.page===50)).toBe(false);
  state.hold=true;
  await page.evaluate(async()=>{
    const native=await testReader.pdf.getPage(51),canvas=document.createElement('canvas');canvas.width=400;canvas.height=500;
    window.pendingRender=native.render({canvasContext:canvas.getContext('2d')});window.renderResult=pendingRender.promise.catch(error=>error.name);
  });
  await expect.poll(()=>state.renders.some(request=>request.page===51)).toBe(true);
  const request=state.renders.find(request=>request.page===51).request;
  expect(await page.evaluate(async()=>{pendingRender.cancel();return await renderResult;})).toBe('AbortError');
  await expect.poll(()=>state.cancelled.includes(request)).toBe(true);
  state.hold=false;state.held.splice(0).forEach(release=>release());
});

test('native render scheduling gives visible pages priority and bounds prefetch work',async({page})=>{
  const state=await host(page);
  await page.evaluate(async()=>{const r=testReader.reader;r.setFit('custom',1);await r.goTo(1);});await settled(page);
  state.renders.length=0;state.hold=true;
  await page.evaluate(()=>{const r=testReader.reader;r.container.scrollTop=r.views[49].element.offsetTop;r.updateWindow();});
  await expect.poll(()=>state.renders.map(request=>request.page)).toEqual([50]);
  state.held.shift()();
  await expect.poll(()=>state.renders.map(request=>request.page)).toEqual([50,51]);
  state.hold=false;state.held.splice(0).forEach(release=>release());
});
