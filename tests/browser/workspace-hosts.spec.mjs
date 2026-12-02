import { test, expect } from '@playwright/test';
import { readFile } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { PDFDocument, StandardFonts } from 'pdf-lib';

const root=resolve(import.meta.dirname,'../../src'),dist=resolve(root,'../dist');

async function maintenanceHost(page,handle,capabilities={fileIndex:true,duplicateCleanup:true}){
  const library={version:2,revision:0,total:0,counts:{total:0,recent:0,favorites:0},folders:[],tags:[],shelves:[],books:[]};
  await page.exposeBinding('desktopRequest',(_,message)=>{
    if(message.method==='library.init')return {library,capabilities};
    if(message.method==='library.search')return library;
    if(message.method==='window.regions')return {captionInset:144};
    return handle(message.method,message.params);
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(name,fn)=>{receive=fn;},postMessage:message=>window.desktopRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}),error=>receive({data:{id:message.id,ok:false,error:error.message}}))}};});
  await page.goto('https://leaf.test/index.html');
}

for(const failRefresh of [false,true])test(`reader metadata remains editable after leaving its filter and default query page${failRefresh?' when saved edits cannot refresh':''}`,async({page})=>{
  const book={id:'open',title:'Reading',filename:'reading.pdf',folder:'C:/Books',tags:[],shelves:['s'],page:1,pages:2,lastOpened:0,favorite:false,finished:false,metadataVersion:1};
  const library={version:2,revision:0,total:1,counts:{total:1,recent:0,favorites:0},folders:[],tags:[{id:'t',name:'Research',color:'#123456',version:1}],shelves:[{id:'s',name:'Study',count:1,version:1}],books:[book]};
  const errors=[];page.on('pageerror',error=>errors.push(error.message));
  let latestPage=1,queryOffline=false;const mutations=[];
  const mutate=(method,p)=>{
    if(method==='membership.remove'){book.shelves=book.shelves.filter(id=>id!==p.targetId);return {documentId:book.id,targetId:p.targetId,present:false};}
    if(method==='membership.add'){book.tags.push(p.targetId);return {documentId:book.id,targetId:p.targetId,present:true};}
    if(method==='tag.create'){
      if(library.tags.some(tag=>tag.name===p.name))throw new Error('Duplicate tag');
      const tag={id:p.id,name:p.name.trim(),color:p.color,version:1};library.tags.push(tag);return tag;
    }
    if(method==='tag.rename'){
      const tag=library.tags.find(tag=>tag.id===p.id);if(tag.version!==p.expectedVersion)throw new Error('Stale tag version');
      Object.assign(tag,{name:p.name.trim(),color:p.color,version:tag.version+1});return tag;
    }
    if(method==='document.patchMetadata'){
      if(p.expectedVersion!==book.metadataVersion)throw new Error('Stale document version');
      book.finished=p.changes.status==='finished';book.metadataVersion++;
      return {documentId:book.id,title:book.title,status:book.finished?'finished':'reading',favorite:book.favorite,ignored:false,metadataVersion:book.metadataVersion};
    }
    throw new Error('Unexpected mutation: '+method);
  };
  const {createCanvas}=await import('@napi-rs/canvas');
  await page.route('https://leaf.test/render/**',route=>route.fulfill({contentType:'image/png',body:createCanvas(400,500).toBuffer('image/png')}));
  // Exercise metadata edits using the supported Original view. SVG scan enhancement
  // is a separate rendering concern and is very expensive on CPU-only CI machines.
  await page.addInitScript(()=>localStorage.setItem('leaf-page-clarity:open',JSON.stringify({enabled:false})));
  await page.exposeBinding('metadataRequest',(_,message)=>{
    const {method,params:p}=message;
    if(method==='library.init')return {library,libraryId:'filtered-reader',capabilities:{sharedBookmarks:true,sharedLibrary:true}};
    // Once removed from Study, this document is absent both from that filter
    // and from the default page (other readers can have more recent documents).
    if(method==='library.search'){
      if(queryOffline)throw new Error('Query disconnected');
      return {...library,books:p.scope==='favorites'||book.shelves.length?[book]:[],total:p.scope==='favorites'||book.shelves.length?1:0};
    }
    if(method==='library.book')return {...book,page:1};
    if(method==='client.open')return {token:'test',writerEpoch:'test'};
    if(method==='bookmark.list')return {items:[],nextPage:null};
    if(['migration.review','pdf.text','pdf.notes','draft.read'].includes(method))return [];
    if(method==='pdf.open')return {session:'open',revisionId:'revision',numPages:2,sizes:[{width:400,height:500},{width:400,height:500}],outline:[],fileVersion:'1',fileSize:100,readOnly:false};
    if(method==='reading.activate')return {leaseId:'lease',pageIndex:0};
    if(method==='reading.update'){latestPage=p.pageIndex+1;return {accepted:true};}
    if(method==='pdf.prepare-render')return crypto.randomUUID();
    if(method==='window.regions')return {captionInset:144};
    if(method==='library.edit'){
      mutations.push(method);const values=p.edits.map(edit=>mutate(edit.method,edit.payload));queryOffline=failRefresh;return {ok:true,value:values};
    }
    if(['membership.remove','membership.add','document.patchMetadata','tag.rename'].includes(method)){mutations.push(method);return {ok:true,value:mutate(method,p)};}
    return null;
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(_,fn)=>receive=fn,postMessage:message=>window.metadataRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}),error=>receive({data:{id:message.id,ok:false,error:error.message}}))}};});
  await page.goto('https://leaf.test/index.html');await page.locator('#shelf-nav [data-shelf="s"]').click();
  await page.locator('[data-open="open"]').click();
  try { await expect(page.locator('#reader-title')).toHaveText('Reading'); }
  catch(error) {
    console.error('Reader startup:',await page.locator('#toast').textContent(),'Page errors:',errors);
    throw error;
  }
  await page.locator('#next-page').click();await expect(page.locator('#page-number')).toHaveValue('2');
  await page.locator('#reading-options summary').click();await page.locator('#reader-shelves').click();
  const popup=page.locator('#library-popover');
  await popup.getByRole('checkbox',{name:'Study',exact:true}).click();
  await expect(popup.getByRole('checkbox',{name:'Study',exact:true})).not.toBeChecked();
  await popup.getByRole('button',{name:'Tags',exact:true}).click();
  await popup.getByRole('checkbox',{name:'Research',exact:true}).click();
  await expect(popup.getByRole('checkbox',{name:'Research',exact:true})).toBeChecked();
  await popup.getByRole('textbox',{name:'Find or create tag'}).fill('Saved tag');await popup.getByRole('button',{name:'Create “Saved tag”',exact:true}).click();
  await expect(popup.getByRole('checkbox',{name:'Saved tag',exact:true})).toBeChecked();
  if(failRefresh){await expect(page.locator('#toast')).toContainText('Saved.');await expect(page.locator('#library-error')).toContainText('Saved, but');await expect(popup.locator('[role=alert]')).toBeHidden();}
  await popup.getByRole('button',{name:'Edit Saved tag',exact:true}).click();await popup.getByRole('textbox',{name:'Tag name'}).fill('Renamed tag');await popup.getByRole('button',{name:'Rename',exact:true}).click();
  await expect(popup.getByRole('checkbox',{name:'Renamed tag',exact:true})).toBeChecked();expect(library.tags.at(-1).version).toBe(2);
  const finished=popup.getByRole('checkbox',{name:'Finished reading'});
  await finished.click();await expect(finished).toBeChecked();await finished.click();await expect(finished).not.toBeChecked();
  expect(book.tags).toEqual(['t',library.tags.at(-1).id]);expect(book.shelves).toEqual([]);expect(book.metadataVersion).toBe(3);
  await expect(page.locator('#page-number')).toHaveValue('2');
  await popup.getByRole('button',{name:'Close',exact:true}).click();await page.locator('#back-library').click();
  if(failRefresh){
    await page.locator('[data-scope="favorites"]').click();
    const retry=page.getByRole('button',{name:'Retry refresh',exact:true});await expect(retry).toBeVisible();
    await expect(page.locator('[data-book]')).toHaveCount(0);await expect(page.locator('#result-count')).toHaveText('—');await expect(page.locator('#empty-library')).toBeHidden();await expect(page.locator('#load-more')).toBeHidden();await expect(page.locator('#previous-books')).toBeHidden();
    const count=mutations.length;queryOffline=false;await retry.click();await expect(retry).toBeHidden();await expect(page.locator('#library-error')).toBeHidden();await expect(page.locator('[data-book]')).toHaveCount(1);await expect(page.locator('#result-count')).toHaveText('1');expect(mutations.length).toBe(count);
    await expect(page.locator('[data-book]')).toContainText('Renamed tag');
  }
  await expect.poll(()=>latestPage).toBe(2);expect(errors).toEqual([]);
});

for(const failure of ['pdf.open','annotation.list'])test(`reader session: ${failure} failure clears the whole session and permits reopening`,async({page})=>{
  const books=['A','B'].map(id=>({id,title:'Document '+id,filename:id+'.pdf',folder:'C:/Books',tags:[],shelves:[],page:1,pages:id==='A'?1:2,lastOpened:0,favorite:false,finished:false}));
  const library={version:2,revision:0,total:2,counts:{total:2,recent:0,favorites:0},folders:[],tags:[],shelves:[],books};
  const released=[],{createCanvas}=await import('@napi-rs/canvas');let reject=true;
  await page.route('https://leaf.test/render/**',route=>route.fulfill({contentType:'image/png',body:createCanvas(400,500).toBuffer('image/png')}));
  await page.exposeBinding('sessionRequest',async(_,message)=>{
    const {method,params:p}=message;
    if(method==='library.init')return {library,libraryId:'session-test',capabilities:{sharedBookmarks:true,sharedLibrary:true,sharedNotes:true}};
    if(method==='library.search')return library;
    if(method==='library.cover')return null;
    if(method==='client.open')return {token:'test',writerEpoch:'test'};
    if(method==='bookmark.list')return {items:[],nextPage:null};
    if(method==='migration.review'||method==='pdf.text'||method==='pdf.notes')return [];
    if(method===failure&&(p.id==='B'||p.documentId==='B')&&reject)throw new Error('Injected document switch failure');
    if(method==='annotation.list')return {items:[],after:null};
    if(method==='pdf.writeback-status')return {state:'saved',message:'Saved in Leaf'};
    if(method==='file.pick')return books[1];
    if(method==='pdf.open'){const count=p.id==='A'?1:2;return {session:p.id,revisionId:'revision-'+p.id,numPages:count,sizes:Array.from({length:count},()=>({width:400,height:500})),outline:[],fileVersion:'1',fileSize:100,readOnly:false};}
    if(method==='reading.activate')return {leaseId:'lease-'+p.documentId,pageIndex:0};
    if(method==='reading.update')return {accepted:true};
    if(method==='reading.release')released.push(p.documentId);
    if(method==='pdf.prepare-render')return crypto.randomUUID();
    if(method==='window.regions')return {captionInset:144};
    return true;
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(_,fn)=>receive=fn,postMessage:message=>window.sessionRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}),error=>receive({data:{id:message.id,ok:false,error:error.message}}))}};});
  await page.goto('https://leaf.test/index.html');await page.locator('[data-open="A"]').click();
  await expect(page.locator('#reader-title')).toHaveText('Document A');await expect(page.locator('#page-total')).toHaveText('/ 1');
  await page.keyboard.press('Control+o');await expect(page.locator('#toast')).toContainText('Injected document switch failure');
  await expect(page.locator('#library-shell')).toBeVisible();await expect(page.locator('#reading-shell')).toBeHidden();
  await expect(page.locator('#reader-title')).toHaveText('');await expect(page.locator('.pdf-page')).toHaveCount(0);
  expect(released).toContain('A');if(failure==='annotation.list')expect(released).toContain('B');
  reject=false;await page.locator('[data-open="B"]').click();
  await expect(page.locator('#reader-title')).toHaveText('Document B');await expect(page.locator('#page-total')).toHaveText('/ 2');
  await expect(page.locator('#reading-shell')).toBeVisible();await expect(page.locator('.pdf-page')).toHaveCount(2);
});

test('Open PDF gives immediate feedback, coalesces repeated requests and recovers after cancel or failure',async({page})=>{
  let release,calls=0;
  await maintenanceHost(page,method=>{
    if(method==='file.pick'){calls++;return new Promise((resolve,reject)=>{release={resolve,reject};});}
    throw new Error('Unexpected request: '+method);
  });
  await page.clock.install();
  const open=page.locator('#open-pdf');
  await open.click();await expect(open).toHaveAttribute('aria-busy','true');
  await expect(page.getByRole('status').filter({hasText:'Opening file picker…'})).toBeVisible();
  expect(await open.evaluate(el=>el.matches(':focus-visible'))).toBe(false);
  await page.keyboard.press('Control+o');await page.keyboard.press('Control+o');expect(calls).toBe(1);
  // User time in the native dialog is not a request timeout.
  await page.clock.fastForward(125000);await expect(open).toHaveAttribute('aria-busy','true');
  release.resolve(null);await expect(open).not.toHaveAttribute('aria-busy');await expect(page.locator('#toast')).toBeHidden();
  await open.click();await expect.poll(()=>calls).toBe(2);release.reject(new Error('File picker is temporarily unavailable.'));
  await expect(open).not.toHaveAttribute('aria-busy');await expect(page.locator('#toast')).toHaveText('File picker is temporarily unavailable.');
  await open.click();await expect.poll(()=>calls).toBe(3);release.resolve(null);await expect(open).not.toHaveAttribute('aria-disabled');
});

test('Titlebar keeps space for native captions and shows compact keyboard focus without mouse selection borders',async({page})=>{
  await maintenanceHost(page,()=>null);
  const open=page.locator('#open-pdf');
  await expect(page.locator('body')).toHaveCSS('--caption-buttons-width','144px');
  const gap=()=>open.evaluate(el=>innerWidth-el.getBoundingClientRect().right);
  expect(await gap()).toBe(160);
  await open.click();await expect(open).not.toHaveAttribute('aria-busy');await expect(open).toHaveCSS('outline-style','none');
  await page.getByRole('searchbox',{name:'Search library'}).focus();await page.keyboard.press('Tab');await expect(open).toBeFocused();
  await expect(open).toHaveCSS('outline-style','solid');await expect(open).toHaveCSS('outline-offset','-4px');
  await page.locator('.library-topbar').screenshot({path:'.qa/open-pdf-keyboard-focus.png'});
  await page.setViewportSize({width:900,height:700});await expect.poll(gap).toBe(160);
  expect(await page.locator('.library-topbar').evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
});

test('maintenance: desktop capabilities expose cleanup and index actions without a legacy window',async({page})=>{
  const calls=[];let settings={connected:false,running:false,error:null,scope:'computer',roots:[],excluded:[]};let failRefresh=true;
  await maintenanceHost(page,(method,params)=>{
    calls.push({method,params});
    if(method==='settings.scope')settings={...settings,scope:params.scope};
    if(method==='index.enable')settings={...settings,connected:true};
    if(method==='index.refresh'&&failRefresh){failRefresh=false;throw new Error('The index is temporarily unavailable.');}
    return settings;
  });
  await expect(page.getByRole('button',{name:'Find duplicates',exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Settings',exact:true}).click();
  const dialog=page.getByRole('dialog',{name:'Library settings'});
  await expect(dialog.getByRole('button',{name:'Enable fast indexing',exact:true})).toBeVisible();
  await expect(dialog.getByRole('button',{name:'Refresh index',exact:true})).toHaveCount(0);
  await expect(page.getByRole('button',{name:'Original desktop tools'})).toHaveCount(0);
  await dialog.getByRole('checkbox',{name:'All local drives'}).uncheck();
  await expect.poll(()=>settings.scope).toBe('folders');
  await dialog.getByRole('button',{name:'Enable fast indexing'}).click();
  await expect(dialog.getByRole('button',{name:'Refresh index',exact:true})).toBeEnabled();
  await dialog.getByRole('button',{name:'Enable fast indexing'}).count().then(count=>expect(count).toBe(0));
  await dialog.getByRole('button',{name:'Refresh index'}).click();
  await expect(dialog.getByRole('alert')).toContainText('temporarily unavailable');
  await dialog.getByRole('button',{name:'Refresh index'}).click();await expect(dialog.getByRole('alert')).toBeHidden();
  await dialog.getByRole('button',{name:'Close',exact:true}).click();
  await expect(page.getByRole('button',{name:'Settings',exact:true})).toBeFocused();
  expect(calls.some(call=>call.method==='settings.open')).toBe(false);
});

test('layout: settings and import actions stay separated, and long dialog actions wrap',async({page})=>{
  await page.goto('https://leaf.test/index.html');
  await page.evaluate(async()=>{
    const {showIndexSettings}=await import('/shared/library-maintenance.js');
    const {showLibraryImportReview}=await import('/shared/bookmark-import.js');
    await showIndexSettings({read:async()=>({scope:'computer',connected:false,running:false,roots:['C:/Books/中文阅读与研究/Research papers and collected documents'],excluded:[],error:'Fast indexing needs Windows permission. Existing books remain available.'}),reviewImports:()=>showLibraryImportReview({bridge:{call:async(method,p)=>method==='migration.review'?(p.offset?[]:[{namespace:'library-metadata',legacyId:'reading',status:'unresolved',reason:'The prior reading position has no verified source page.',rawJson:'{"page":2}',rawLength:10}]):{}},command:async()=>({})})});
  });
  const settings=page.getByRole('dialog',{name:'Library settings'});
  for(const width of [1000,700,375]){
    await page.setViewportSize({width,height:900});
    const indexing=await settings.getByRole('button',{name:'Enable fast indexing'}).boundingBox(),imports=await settings.getByRole('button',{name:'Review library imports'}).boundingBox();
    expect(imports.y-indexing.y-indexing.height).toBeGreaterThanOrEqual(24);
    expect(await settings.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  }
  await page.setViewportSize({width:700,height:960});
  await settings.screenshot({path:'.qa/layout-settings.png'});
  await settings.getByRole('button',{name:'Review library imports'}).click();
  const imports=page.getByRole('dialog',{name:'Library imports'});
  await imports.locator('.import-review-item>summary').click();await imports.getByRole('button',{name:'Compare changes'}).click();
  for(const width of [700,375]){
    await page.setViewportSize({width,height:960});
    expect(await imports.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
    const buttons=await imports.locator('.import-review-actions button').evaluateAll(elements=>elements.map(el=>{const r=el.getBoundingClientRect();return {left:r.left,right:r.right,top:r.top,bottom:r.bottom};}));
    for(let i=0;i<buttons.length;i++)for(let j=i+1;j<buttons.length;j++){
      const a=buttons[i],b=buttons[j];expect(Math.max(b.left-a.right,a.left-b.right,b.top-a.bottom,a.top-b.bottom)).toBeGreaterThanOrEqual(8);
    }
  }
  await imports.screenshot({path:'.qa/layout-imports-narrow.png'});
  await imports.getByRole('button',{name:'Done',exact:true}).click();await expect(settings.getByRole('button',{name:'Review library imports'})).toBeFocused();
  await settings.getByRole('button',{name:'Close',exact:true}).click();
  await page.evaluate(async()=>{
    window.chrome={runtime:{id:'layout-test',sendMessage:async()=>({ok:true,value:{autoOpenWeb:false,autoOpenLocal:false,webGranted:false,fileGranted:false,fileAccess:false}})}};
    const {showBrowserSettings}=await import('/shared/host-settings.js');await showBrowserSettings();
  });
  const opening=page.getByRole('dialog',{name:'PDF opening settings'});
  expect(await opening.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  const footer=opening.locator('.dialog-actions');
  expect(await footer.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  await opening.screenshot({path:'.qa/layout-opening-narrow.png'});
  await opening.getByRole('button',{name:'Done',exact:true}).click();
});

test('maintenance: cleanup preserves choices through review errors and requires explicit recycling',async({page})=>{
  const copies=[{id:'a',name:'中文.pdf',path:'C:\\原本\\中文.pdf',folder:'C:\\原本',size:2048,description:'中文.pdf\nC:\\原本\\中文.pdf\nFavorite · Tags: 阅读',reading:{protected:true,metadata:true}},
    {id:'b',name:'Copy.pdf',path:'D:\\备份\\Copy.pdf',folder:'D:\\备份',size:2048,description:'Copy.pdf\nD:\\备份\\Copy.pdf\nUnread',reading:{protected:false}}];
  const scan={id:'scan-1',groups:[{id:'0',files:copies,folders:['C:\\原本','D:\\备份'],keepFolder:null,selected:[]}],skipped:[{path:'D:\\Cloud.pdf',reason:'Cloud placeholder'}]};
  const calls=[];let failReview=true;
  await maintenanceHost(page,(method,params)=>{
    calls.push({method,params});
    if(method==='cleanup.scan')return scan;
    if(method==='cleanup.pick-folder')return 'D:\\备份';
    if(method==='cleanup.review'){if(failReview){failReview=false;throw new Error('Review could not be loaded. Try again.');}return {id:'review-1',plans:[{keep:copies[0],selected:[copies[1]],retained:[copies[0]],finalPath:copies[0].path}],count:1,bytes:2048};}
    if(method==='cleanup.recycle')return {recycled:['b'],failed:[],cancelled:false};
    return true;
  });
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();
  const dialog=page.getByRole('dialog',{name:'Find duplicates'});
  await expect(dialog).toContainText('1 need a location');await expect(dialog.getByRole('button',{name:'Compare files',exact:true})).toHaveCount(0);
  await dialog.getByRole('button',{name:'Choose library folder…',exact:true}).click();
  await expect(dialog).toContainText('1 groups ready');
  await dialog.getByRole('button',{name:'View suggestions'}).click();await dialog.getByRole('button',{name:'Adjust group'}).click();
  await expect(dialog.locator('[data-recycle-copy][value="a"]')).toBeDisabled();
  await expect(dialog.locator('[data-recycle-copy][value="b"]')).toBeChecked();
  await dialog.getByRole('button',{name:'Use this plan'}).click();await dialog.getByRole('button',{name:'Back to summary'}).click();
  await dialog.getByRole('button',{name:'Review 1 copies'}).click();
  await expect(dialog.getByRole('alert')).toContainText('Review could not be loaded');
  await dialog.getByRole('button',{name:'Review 1 copies'}).click();
  await expect(dialog).toContainText('Deletion in a synced folder');await expect(dialog).toContainText('C:\\原本\\中文.pdf');
  expect(calls.filter(call=>call.method==='cleanup.recycle')).toHaveLength(0);
  expect(calls.find(call=>call.method==='cleanup.review').params).toEqual({scanId:'scan-1',choices:[{groupId:'0',selected:['b'],keepId:'a',finalName:'中文.pdf'}]});
  await dialog.getByRole('button',{name:'Back',exact:true}).click();await expect(dialog.getByRole('button',{name:'Review 1 copies'})).toBeEnabled();
  await dialog.getByRole('button',{name:'Review 1 copies'}).click();await dialog.getByRole('button',{name:'Move to Recycle Bin',exact:true}).click();
  await expect(dialog.getByRole('status')).toContainText('1 files moved');
  expect(calls.find(call=>call.method==='cleanup.recycle').params).toEqual({reviewId:'review-1'});
});

test('maintenance: comparison can be cancelled and restarted without stale results',async({page})=>{
  let rejectScan,attempts=0;
  await maintenanceHost(page,(method)=>{
    if(method==='cleanup.scan'){if(++attempts===1)return new Promise((_,reject)=>rejectScan=reject);return {id:'fresh',groups:[],skipped:[]};}
    if(method==='cleanup.cancel'){rejectScan(new Error('Operation cancelled'));return true;}
    return true;
  });
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();
  const dialog=page.getByRole('dialog',{name:'Find duplicates'});
  await expect.poll(()=>!!rejectScan).toBe(true);await page.keyboard.press('Escape');
  await expect(dialog.getByRole('button',{name:'Compare files'})).toBeVisible();await expect(dialog.getByRole('alert')).toBeHidden();
  await dialog.getByRole('button',{name:'Compare files'}).click();await expect(dialog).toContainText('No identical copies found');
});

test('maintenance: sixty groups are suggested in bulk and off-page custom names survive rule changes',async({page})=>{
  const group=(id,folders)=>({id,folders,keepFolder:null,selected:[],files:folders.map((folder,i)=>({id:id+'-'+i,name:'Book '+id+(i?'':' (copy)')+'.pdf',path:folder+'\\Book '+id+(i?'':' (copy)')+'.pdf',folder,size:100,description:'PDF',reading:{protected:false}}))});
  const scan={id:'folders',groups:Array.from({length:60},(_,i)=>group(String(i),['C:\\Books','D:\\Copies'])),skipped:[]};
  let choices;const pickedFolders=['C:\\Books','D:\\Copies'];
  await maintenanceHost(page,(method,params)=>{
    if(method==='cleanup.scan')return scan;
    if(method==='cleanup.pick-folder')return pickedFolders.shift();
    if(method==='cleanup.review'){choices=params.choices;return {id:'review',count:choices.length,bytes:choices.length*100,plans:choices.map(c=>{const g=scan.groups.find(g=>g.id===c.groupId),keep=g.files.find(f=>f.id===c.keepId);return {keep,retained:[keep],selected:g.files.filter(f=>c.selected.includes(f.id)),finalPath:keep.folder+'\\'+c.finalName};})};}
    return true;
  });
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();const dialog=page.getByRole('dialog',{name:'Find duplicates'});
  await expect(dialog.getByRole('status')).toContainText('0 copies selected for recycling');
  await dialog.getByRole('button',{name:'Choose library folder…',exact:true}).click();
  await expect(dialog.getByRole('status')).toContainText('60 copies selected for recycling');
  await dialog.getByRole('button',{name:'Review names',exact:true}).click();await dialog.getByRole('button',{name:'Next',exact:true}).click();
  await dialog.locator('[data-edit="21"]').click();await dialog.locator('[data-final-name]').fill('My short title.pdf');await dialog.getByRole('button',{name:'Use this plan'}).click();
  await dialog.getByRole('button',{name:'Back to summary'}).click();await dialog.getByRole('button',{name:'Change folder…',exact:true}).click();
  await dialog.getByRole('button',{name:'Review 60 copies'}).click();
  await expect.poll(()=>choices?.length).toBe(60);
  expect(choices.find(c=>c.groupId==='21')).toEqual({groupId:'21',selected:['21-1'],keepId:'21-0',finalName:'My short title.pdf'});
  expect(choices.find(c=>c.groupId==='0').keepId).toBe('0-1');
  await expect(dialog).toContainText('C:\\Books\\My short title.pdf');
});

test('maintenance: a library root selects existing copies across nested folders',async({page})=>{
  const groups=['中文\\Research','Science'].map((child,i)=>({id:String(i),folders:['D:\\Library-old','D:\\Library\\'+child],files:['D:\\Library-old','D:\\Library\\'+child].map((folder,j)=>({id:`${i}-${j}`,name:`Book ${i}.pdf`,path:folder+`\\Book ${i}.pdf`,folder,size:100,description:'PDF',reading:{protected:false}}))}));
  let choices;const pickedFolders=[null,'D:\\Library',null,new Error('Folder picker is unavailable. Try again.'),'E:\\Elsewhere','D:\\Library'];const calls=[];
  await maintenanceHost(page,(method,params)=>{
    calls.push(method);
    if(method==='cleanup.scan')return {id:'root-scan',groups,skipped:[]};
    if(method==='cleanup.pick-folder'){const value=pickedFolders.shift();if(value instanceof Error)throw value;return value;}
    if(method==='cleanup.review'){choices=params.choices;return {id:'root-review',count:2,bytes:200,plans:choices.map(c=>{const group=groups.find(g=>g.id===c.groupId),keep=group.files.find(f=>f.id===c.keepId);return {keep,retained:[keep],selected:group.files.filter(f=>c.selected.includes(f.id)),finalPath:keep.path};})};}
    return true;
  });
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();const dialog=page.getByRole('dialog',{name:'Find duplicates'});
  await expect(dialog.getByRole('combobox',{name:'Preferred folder'})).toHaveCount(0);
  await dialog.getByRole('button',{name:'Choose library folder…',exact:true}).click();await expect(dialog.locator('[data-preferred-root]')).toHaveText('No library folder chosen');
  await dialog.getByRole('button',{name:'Choose library folder…',exact:true}).click();await expect(dialog.locator('[data-preferred-root]')).toHaveText('D:\\Library');
  await dialog.getByRole('button',{name:'Change folder…',exact:true}).click();await expect(dialog.locator('[data-preferred-root]')).toHaveText('D:\\Library');
  await dialog.getByRole('button',{name:'Change folder…',exact:true}).click();await expect(dialog.getByRole('alert')).toContainText('Folder picker is unavailable');await expect(dialog.locator('[data-preferred-root]')).toHaveText('D:\\Library');
  await dialog.getByRole('button',{name:'Change folder…',exact:true}).click();await expect(dialog).toContainText('No duplicate copies found here');
  await expect(dialog.getByRole('button',{name:'Review 0 copies'})).toBeDisabled();
  await dialog.getByRole('button',{name:'Clear library shortcut',exact:true}).click();await expect(dialog.locator('[data-preferred-root]')).toHaveText('No library folder chosen');
  await dialog.getByRole('button',{name:'Choose library folder…',exact:true}).click();await expect(dialog.locator('[data-preferred-root]')).toHaveText('D:\\Library');
  await expect(dialog).toContainText('this folder and all its subfolders');
  await dialog.getByRole('button',{name:'Review 2 copies'}).click();await expect.poll(()=>choices?.length).toBe(2);
  expect(choices.map(c=>c.keepId)).toEqual(['0-1','1-1']);
  await expect(dialog).toContainText('D:\\Library\\中文\\Research\\Book 0.pdf');
  await expect(dialog).toContainText('D:\\Library\\Science\\Book 1.pdf');
  expect(calls).not.toContain('settings.add-folder');
});

test('maintenance: library and batch choices handle 57 groups together and leave three pending',async({page})=>{
  const groups=Array.from({length:60},(_,i)=>{
    const folders=i<45?[`D:\\Library\\中文资料\\Subject${i%3}`,'C:\\Downloads']:i<57?['D:\\Work','E:\\Backup']:[`D:\\Other${i}`,`E:\\Other${i}`];
    return {id:String(i),folders,files:folders.map((folder,j)=>({id:`${i}-${j}`,name:`Book ${i}${j?'':' long title'}.pdf`,path:folder+`\\Book ${i}${j?'':' long title'}.pdf`,folder,size:100,description:'PDF',reading:{protected:false}}))};
  });
  const picked=['D:\\Library','F:\\Missing','D:\\Library'];let choices,recycled=false;
  await maintenanceHost(page,(method,params)=>{
    if(method==='cleanup.scan')return {id:'batches',groups,skipped:[]};
    if(method==='cleanup.pick-folder')return picked.shift();
    if(method==='cleanup.recycle'){recycled=true;return true;}
    if(method==='cleanup.review'){choices=params.choices;return {id:'review-batches',count:choices.length,bytes:choices.length*100,plans:choices.map(c=>{const group=groups.find(g=>g.id===c.groupId),keep=group.files.find(f=>f.id===c.keepId);return {keep,retained:[keep],selected:group.files.filter(f=>c.selected.includes(f.id)),finalPath:keep.folder+'\\'+c.finalName};})};}
    return true;
  });
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();const dialog=page.getByRole('dialog',{name:'Find duplicates'});
  await expect(dialog.getByRole('button',{name:'Review 0 copies'})).toBeDisabled();
  await expect(dialog.locator('[data-batch]')).toHaveCount(5);
  await dialog.getByRole('button',{name:'Next batches'}).click();await expect(dialog.locator('[data-batch]')).toHaveCount(2);
  await expect(dialog.getByRole('heading',{name:'Choose by location'})).toBeFocused();
  await dialog.getByRole('button',{name:'Previous batches'}).click();
  await page.setViewportSize({width:375,height:800});
  expect(await dialog.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  expect(await dialog.locator('.cleanup-location').evaluateAll(elements=>elements.every(el=>el.scrollWidth<=el.clientWidth))).toBe(true);
  await dialog.getByRole('button',{name:'Choose library folder…',exact:true}).click();
  await expect(dialog).toContainText('45 groups ready. 15 need a location');await expect(dialog.locator('[data-batch]')).toHaveCount(4);
  const work=dialog.locator('[data-batch]').filter({hasText:'D:\\Work'});
  await expect(work).toContainText('12 groups');
  await work.getByRole('button',{name:'Keep in D:\\Work',exact:true}).click();
  await expect(dialog).toContainText('57 groups ready. 3 need a location');
  await expect(work.getByRole('button',{name:'Selected location D:\\Work',exact:true})).toHaveAttribute('aria-pressed','true');
  await work.getByRole('button',{name:'View groups',exact:true}).click();await expect(dialog.locator('[data-edit]')).toHaveCount(12);
  await dialog.locator('[data-edit="45"]').click();await dialog.locator('[data-final-name]').fill('Report.pdf');await dialog.getByRole('button',{name:'Use this plan'}).click();
  await expect(dialog.locator('[data-edit]')).toHaveCount(12); // The edited group stays in this view.
  await dialog.getByRole('button',{name:'Back to summary'}).click();await expect(work).toContainText('11 groups');
  await dialog.getByRole('button',{name:'Change folder…',exact:true}).click();
  await expect(dialog).toContainText('12 groups ready. 48 need a location');
  await dialog.getByRole('button',{name:'Change folder…',exact:true}).click();
  await work.getByRole('button',{name:'Clear choice',exact:true}).click();await expect(dialog).toContainText('46 groups ready. 14 need a location');
  await work.getByRole('button',{name:'Keep in E:\\Backup',exact:true}).click();
  await dialog.getByRole('button',{name:'Review 57 copies'}).click();
  await expect.poll(()=>choices?.length).toBe(57);expect(recycled).toBe(false);
  expect(choices.some(choice=>Number(choice.groupId)>=57)).toBe(false);
  expect(choices.find(choice=>choice.groupId==='45')).toEqual({groupId:'45',keepId:'45-0',selected:['45-1'],finalName:'Report.pdf'});
  expect(choices.find(choice=>choice.groupId==='46').keepId).toBe('46-1');
  expect(choices.find(choice=>choice.groupId==='0').finalName).toBe('Book 0.pdf');
  await expect(dialog).toContainText('3 groups stay untouched');
});

test('maintenance: a same-folder batch chooses all groups once and rescan clears its decision',async({page})=>{
  const groups=Array.from({length:6},(_,i)=>({id:String(i),files:[false,true].map(short=>({id:`${i}-${short}`,name:short?`Book ${i}.pdf`:`Book ${i} copy.pdf`,path:`D:\\Books\\Book ${i}${short?'':' copy'}.pdf`,folder:'D:\\Books',size:100,description:'PDF',reading:{protected:false}}))}));
  let choices;
  await maintenanceHost(page,(method,params)=>{
    if(method==='cleanup.scan')return {id:'same-folder',groups,skipped:[]};
    if(method==='cleanup.review'){choices=params.choices;return {id:'review',count:6,bytes:600,plans:choices.map(choice=>{const group=groups.find(g=>g.id===choice.groupId),keep=group.files.find(f=>f.id===choice.keepId);return {keep,retained:[keep],selected:group.files.filter(f=>choice.selected.includes(f.id)),finalPath:keep.path};})};}
    return true;
  });
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();const dialog=page.getByRole('dialog',{name:'Find duplicates'});
  await expect(dialog.locator('[data-batch]')).toHaveCount(1);
  await dialog.getByRole('button',{name:'Keep in D:\\Books',exact:true}).click();await dialog.getByRole('button',{name:'Review 6 copies'}).click();
  await expect.poll(()=>choices?.length).toBe(6);expect(choices.every(choice=>choice.keepId.endsWith('-true'))).toBe(true);
  await dialog.getByRole('button',{name:'Back',exact:true}).click();await dialog.getByRole('button',{name:'Compare again',exact:true}).click();
  await expect(dialog.getByRole('button',{name:'Review 0 copies'})).toBeDisabled();await expect(dialog).toContainText('6 need a location');
});

test('maintenance: protected copies remain visible in the complete review and narrow layouts fit',async({page})=>{
  const copies=['a','b','c'].map((id,i)=>({id,name:'Book.pdf',path:`C:\\Folder${i}\\Book.pdf`,folder:`C:\\Folder${i}`,size:100,description:'Book.pdf\nPath\nUnread',reading:{protected:i<2,notes:i<2?1:0}}));
  await maintenanceHost(page,(method,params)=>{
    if(method==='cleanup.scan')return {id:'protected',groups:[{id:'0',files:copies,folders:copies.map(f=>f.folder),selected:[]}],skipped:[]};
    if(method==='cleanup.review')return {id:'review',count:1,bytes:100,plans:[{keep:copies[0],retained:copies.slice(0,2),selected:[copies[2]],finalPath:copies[0].path}]};
    return true;
  });
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();const dialog=page.getByRole('dialog',{name:'Find duplicates'});
  await expect(dialog.getByRole('button',{name:'Review 0 copies'})).toBeDisabled();
  await page.setViewportSize({width:375,height:800});expect(await dialog.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  await dialog.getByRole('button',{name:'View kept-aside groups'}).click();await dialog.getByRole('button',{name:'Adjust group'}).click();
  await expect(dialog.locator('[data-recycle-copy][value="a"]')).toBeDisabled();await expect(dialog.locator('[data-recycle-copy][value="b"]')).toBeDisabled();
  expect(await dialog.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  await dialog.locator('[data-recycle-copy][value="c"]').check();await dialog.getByRole('button',{name:'Use this plan'}).click();
  await dialog.getByRole('button',{name:'Back to summary'}).click();await dialog.getByRole('button',{name:'Review 1 copies'}).click();
  for(const copy of copies)await expect(dialog).toContainText(copy.path);
  expect(await dialog.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
});

test('maintenance: an older host cannot silently skip reading-data protection',async({page})=>{
  await maintenanceHost(page,method=>method==='cleanup.scan'?{id:'old',groups:[{id:'0',files:[{id:'a'},{id:'b'}]}],skipped:[]}:true);
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();const dialog=page.getByRole('dialog',{name:'Find duplicates'});
  await expect(dialog.getByRole('alert')).toContainText('Restart Leaf');
  await expect(dialog.locator('[data-review]')).toHaveCount(0);
});

test('maintenance: shared records link sixty groups once and require explicit conflict choices',async({page})=>{
  const groups=Array.from({length:60},(_,i)=>({id:String(i),match:'exact',files:['C:\\Books','D:\\Backup'].map((folder,j)=>({id:`${i}-${j}`,name:`Book ${i}.pdf`,path:folder+`\\Book ${i}.pdf`,folder,size:100,reading:{protected:true,notes:1}}))}));
  let reviewChoices,linkRequest,recycled=false,failReview=true;
  const conflicts=[{id:'note-conflict',kind:'annotation',versions:[{id:'n-main',path:'C:\\Books\\Book 0.pdf',page:1,text:'Deleted note',deleted:true},{id:'n-copy',path:'D:\\Backup\\Book 0.pdf',page:1,text:'Revised annotation',deleted:false}]},{id:'bookmark-conflict',kind:'bookmark',versions:[{id:'b-main',path:'C:\\Books\\Book 0.pdf',page:1,text:'Main bookmark',deleted:false},{id:'b-copy',path:'D:\\Backup\\Book 0.pdf',page:1,text:'Backup bookmark',deleted:false}]}];
  await maintenanceHost(page,(method,params)=>{
    if(method==='client.open')return {clientId:'client',writerEpoch:'epoch',token:'token'};
    if(method==='cleanup.scan')return {id:'cleanup',groups:[],skipped:[]};
    if(method==='cleanup.recycle'){recycled=true;return true;}
    if(method==='copies.scan')return {id:'share',groups,skipped:[]};
    if(method==='copies.review'){
      reviewChoices=params.choices;if(failReview){failReview=false;throw new Error('Review temporarily unavailable');}
      return {id:'share-review',plans:params.choices.map((choice,i)=>({primaryId:choice.primaryId,title:`Book ${i}`,paths:groups[i].files.map(file=>file.path),notes:2,bookmarks:1,conflicts:i===0?conflicts:[]})),skipped:[]};
    }
    if(method==='copies.apply'){linkRequest=params;return {linked:groups.map(g=>g.files[0].id),failed:[],cancelled:false};}
    if(method==='copies.history')return [{preview:{title:'Book 0'},states:[{book:{path:'D:\\Backup\\Book 0.pdf',page:2,status:'reading',favorite:true,tags:['Research'],shelves:[]},notes:[{pageIndex:0,kind:'note',comment:'Original <version>',deleted:true}],bookmarks:[]}]}];
    return true;
  },{fileIndex:true,duplicateCleanup:true,sharedNotes:true,sharedBookmarks:true});
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();await page.getByRole('button',{name:'Share reading records…'}).click();
  const dialog=page.getByRole('dialog',{name:'Share reading records'});
  await expect(dialog.getByRole('button',{name:'Review 0 books'})).toBeDisabled();
  await dialog.getByRole('button',{name:'Use main copies in C:\\Books',exact:true}).click();
  await expect(dialog.getByRole('status')).toContainText('60 shared records planned');
  await dialog.getByRole('button',{name:'Review 60 books'}).click();await expect(dialog.getByRole('alert')).toContainText('Review temporarily unavailable');
  await dialog.getByRole('button',{name:'Review 60 books'}).click();
  await expect.poll(()=>reviewChoices?.length).toBe(60);expect(reviewChoices.every(choice=>choice.primaryId.endsWith('-0'))).toBe(true);
  await expect(dialog.getByRole('button',{name:'Share records · keep all files'})).toBeDisabled();
  await page.setViewportSize({width:375,height:800});expect(await dialog.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  await dialog.getByRole('radio',{name:'Keep all distinct versions (deleted versions stay deleted)'}).check();
  await expect(dialog.getByRole('button',{name:'Share records · keep all files'})).toBeDisabled();
  await dialog.locator('[data-conflict="bookmark-conflict"][value="b-copy"]').check();
  expect(linkRequest).toBeUndefined();await dialog.getByRole('button',{name:'Share records · keep all files'}).click();
  await expect(dialog.getByRole('status')).toContainText('60 books now share');
  expect(linkRequest).toEqual({reviewId:'share-review',conflicts:{'note-conflict':'all','bookmark-conflict':'b-copy'}});expect(recycled).toBe(false);
  await dialog.getByRole('button',{name:'Preserved records'}).click();await dialog.getByText('Book 0',{exact:true}).click();await dialog.getByText('D:\\Backup\\Book 0.pdf',{exact:true}).click();
  await expect(dialog).toContainText('Original <version>');await expect(dialog).toContainText('Deleted');
});

test('maintenance: annotated-copy comparison is opt-in and blocked groups remain separate',async({page})=>{
  const calls=[];
  const group={id:'0',match:'pages',files:['C:\\Books','D:\\Annotated'].map((folder,i)=>({id:String(i),name:'Book.pdf',path:folder+'\\Book.pdf',folder,size:100,reading:{protected:true,notes:1}}))};
  await maintenanceHost(page,(method,params)=>{
    if(method==='client.open')return {clientId:'client',writerEpoch:'epoch',token:'token'};
    if(method==='cleanup.scan')return {id:'cleanup',groups:[],skipped:[]};
    if(method==='copies.scan'){calls.push(params.includeAnnotated);return {id:'pages',groups:params.includeAnnotated?[group]:[],skipped:[]};}
    if(method==='copies.review')return {id:'blocked',plans:[],skipped:[{path:'C:\\Books\\Book.pdf',reason:'Review this book’s imported data before sharing its record.'}]};
    return true;
  },{fileIndex:true,duplicateCleanup:true,sharedNotes:true,sharedBookmarks:true});
  await page.getByRole('button',{name:'Find duplicates',exact:true}).click();await page.getByRole('button',{name:'Share reading records…'}).click();
  const dialog=page.getByRole('dialog',{name:'Share reading records'});
  await expect(dialog.getByRole('button',{name:'Review 0 books'})).toBeDisabled();
  await dialog.getByRole('checkbox',{name:'Also compare copies with annotations written into the PDF (slower)'}).check();
  await dialog.getByRole('button',{name:'Use main copies in C:\\Books',exact:true}).click();
  await dialog.locator('summary').filter({hasText:'Adjust individual groups'}).click();await expect(dialog).toContainText('Matching page appearance; file contents differ');
  await dialog.getByRole('button',{name:'Review 1 books'}).click();
  await expect(dialog).toContainText('Review this book’s imported data');await expect(dialog.getByRole('button',{name:'Share records · keep all files'})).toBeDisabled();
  expect(calls).toEqual([false,true]);
});

test('maintenance: extensions and hosts without cleanup capability have no filesystem cleanup entry',async({page})=>{
  await page.goto('https://leaf.test/index.html');await expect(page.locator('#empty-heading')).toHaveText('No books yet');
  await expect(page.locator('#find-duplicates')).toHaveCount(0);await expect(page.getByRole('button',{name:'Enable fast indexing'})).toHaveCount(0);
  await maintenanceHost(page,()=>{throw new Error('Unsupported operation');},{});
  await expect(page.locator('#empty-heading')).toHaveText('No books yet');await expect(page.locator('#find-duplicates')).toHaveCount(0);
});
test.beforeEach(async({page})=>{
  await page.route('https://leaf.test/**',async route=>{
    const pathname=new URL(route.request().url()).pathname,base=pathname.startsWith('/vendor/')?dist:root,path=resolve(base,'.'+pathname);
    if(!path.startsWith(base+sep)){await route.abort();return;}
    try{await route.fulfill({body:await readFile(path),contentType:({'.html':'text/html','.js':'text/javascript','.mjs':'text/javascript','.css':'text/css','.svg':'image/svg+xml','.ttf':'font/ttf'})[extname(path)]||'application/octet-stream'});}catch{await route.fulfill({status:404,body:''});}
  });
});
async function pdfBytes(){const pdf=await PDFDocument.create(),font=await pdf.embedFont(StandardFonts.Helvetica);for(let i=0;i<2;i++)pdf.addPage([400,500]).drawText('Shared reader page '+(i+1),{x:30,y:420,size:18,font});return Buffer.from(await pdf.save());}

test('development: styles update in place and code reload waits for edits and successful draft saving',async({page})=>{
  let color='rgb(30, 40, 50)';
  await page.route('https://leaf.test/shared/live-test.css*',route=>route.fulfill({contentType:'text/css',body:`body{--live-test-color:${color}}`}));
  await page.goto('https://leaf.test/index.html');await expect(page.locator('#empty-heading')).toHaveText('No books yet');
  await page.evaluate(async()=>{
    const {createDevelopmentReload}=await import('/desktop/development-reload.js');
    const link=document.createElement('link');link.rel='stylesheet';link.href='/shared/live-test.css';document.head.append(link);
    const dialog=document.createElement('dialog');dialog.id='unsaved-edit';dialog.innerHTML='<textarea>Unfinished thought</textarea>';document.body.append(dialog);dialog.showModal();
    window.devTest={prepared:0,reloaded:0,status:''};
    window.live=createDevelopmentReload({isReady:()=>true,status:message=>devTest.status=message,prepare:()=>{devTest.prepared++;return new Promise(resolve=>window.finishDraft=()=>resolve({book:{id:'b'},library:{query:'keep'}}));},reload:()=>{devTest.reloaded++;}});
  });
  await expect.poll(()=>page.evaluate(()=>getComputedStyle(document.body).getPropertyValue('--live-test-color'))).toBe('rgb(30, 40, 50)');
  color='rgb(90, 80, 70)';await page.evaluate(()=>live.changed(['shared/live-test.css']));
  await expect.poll(()=>page.evaluate(()=>getComputedStyle(document.body).getPropertyValue('--live-test-color'))).toBe(color);
  await expect(page.locator('#unsaved-edit textarea')).toHaveValue('Unfinished thought');
  await page.evaluate(()=>live.changed(['shared/workspace.js']));
  await expect.poll(()=>page.evaluate(()=>devTest.status)).toContain('Finish the current edit');
  expect(await page.evaluate(()=>devTest.prepared)).toBe(0);
  await page.evaluate(()=>document.querySelector('#unsaved-edit').close());
  await expect.poll(()=>page.evaluate(()=>devTest.prepared)).toBe(1);expect(await page.evaluate(()=>devTest.reloaded)).toBe(0);
  await page.evaluate(()=>finishDraft());await expect.poll(()=>page.evaluate(()=>devTest.reloaded)).toBe(1);
  expect(await page.evaluate(()=>JSON.parse(sessionStorage.getItem('leaf-development-view')))).toEqual({book:{id:'b'},library:{query:'keep'}});
  await page.evaluate(async()=>{
    const {createDevelopmentReload}=await import('/desktop/development-reload.js');
    window.failedReload=createDevelopmentReload({isReady:()=>true,status:message=>devTest.status=message,prepare:async()=>{throw new Error('Draft write failed');},reload:()=>devTest.reloaded++});failedReload.changed(['main.js']);
  });
  await expect.poll(()=>page.evaluate(()=>devTest.status)).toContain('Draft write failed');expect(await page.evaluate(()=>devTest.reloaded)).toBe(1);
});

for(const sharedNotes of [false,true])test(`development: desktop code reload restores the PDF, page, ${sharedNotes?'shared note':'draft'} and library query`,async({page})=>{
  const book={id:'dev-book',title:'Reading',filename:'reading.pdf',folder:'C:/Books',tags:[],shelves:[],page:1,pages:2,lastOpened:0,favorite:false,finished:false,source:'desktop'};
  const library={version:2,revision:0,total:1,counts:{total:1,recent:0,favorites:0},folders:[],tags:[],shelves:[],books:[book]};
  const marks=[{id:'note',page:2,type:'note',point:[.3,.3],comment:'Keep this thought',color:'#e3b552'}];let saved=structuredClone(marks),starts=0,holdDraft=false,releaseDraft,caption;
  const {createCanvas}=await import('@napi-rs/canvas'),pageImage=createCanvas(400,500).toBuffer('image/png');
  await page.route('https://leaf.test/render/**',route=>route.fulfill({contentType:'image/png',body:pageImage}));
  await page.exposeBinding('developmentRequest',async(_,message)=>{
    if(message.method==='library.init'){starts++;return {library,development:true,initialBook:null,capabilities:sharedNotes?{sharedBookmarks:true,sharedNotes:true}:{}};}
    if(message.method==='client.open')return {token:'development',writerEpoch:'development'};
    if(message.method==='bookmark.list')return {items:[],nextPage:null};
    if(message.method==='migration.review')return message.params.offset?[]:[{namespace:'library-metadata',legacyId:'dev-book',status:'unresolved',reason:'The prior reading position has no verified source page.',rawJson:'{"page":2}',rawLength:10}];
    if(message.method==='annotation.list')return {items:saved.map(mark=>({...mark,version:1,pageIndex:mark.page-1,kind:mark.type,geometry:{point:mark.point}})),after:null};
    if(message.method==='annotation.update'){
      if(holdDraft){holdDraft=false;await new Promise(resolve=>releaseDraft=resolve);}
      saved=saved.map(mark=>mark.id===message.params.id?{...mark,...message.params.changes}:mark);
      const mark=saved.find(mark=>mark.id===message.params.id);return {ok:true,value:{...mark,version:2,pageIndex:mark.page-1,kind:mark.type,geometry:{point:mark.point}}};
    }
    if(message.method==='pdf.writeback-status')return {state:'saved',message:'Saved in Leaf'};
    if(message.method==='library.search')return library;
    if(message.method==='library.cover')return null;
    if(message.method==='pdf.open')return {session:'reading-session',revisionId:'revision',numPages:2,sizes:[{width:400,height:500},{width:400,height:500}],outline:[],fileVersion:'1',fileSize:100,readOnly:false};
    if(message.method==='pdf.text')return [];
    if(message.method==='pdf.notes')return [];
    if(message.method==='window.regions'){caption=message.params;return true;}
    if(message.method==='draft.read')return saved;
    if(message.method==='draft.write'){expect(sharedNotes).toBe(false);if(holdDraft){holdDraft=false;await new Promise(resolve=>releaseDraft=resolve);}saved=message.params.marks;return true;}
    return true;
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(name,fn)=>receive=fn,postMessage:message=>window.developmentRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}))}};window.emitDevelopmentChange=paths=>receive({data:{event:'development-changed',paths}});});
  await page.goto('https://leaf.test/index.html');await page.locator('#library-search').fill('Reading');await page.locator('[data-open]').click();
  await expect(page.locator('#page-number')).toHaveValue('1');await page.locator('#next-page').click();await expect(page.locator('#page-number')).toHaveValue('2');
  await expect.poll(()=>caption?.height).toBe(52);
  const saveButton=await page.locator('#export-pdf').boundingBox();expect(saveButton.x+saveButton.width).toBeLessThanOrEqual(1280-150);
  holdDraft=true;
  if(sharedNotes){await page.locator('.note-pin').click();await page.locator('#note-text').fill('Keep the latest 中文 thought');}
  await page.evaluate(()=>emitDevelopmentChange(['shared/workspace.js']));
  await expect.poll(()=>!!releaseDraft).toBe(true);expect(starts).toBe(1);releaseDraft();
  await expect(page).toHaveURL(/leaf-dev=/);await expect.poll(()=>starts).toBe(2);
  await expect(page.locator('#reader-title')).toHaveText('Reading');await expect(page.locator('#page-number')).toHaveValue('2');
  await expect(page.locator('#library-search')).toHaveValue('Reading');expect(saved).toEqual(sharedNotes?[{...marks[0],comment:'Keep the latest 中文 thought'}]:marks);
  if(sharedNotes){
    await page.locator('#toggle-reader-sidebar').click();await page.locator('#reader-panel').selectOption('bookmarks');
    await expect(page.locator('#bookmarks-list pre')).toHaveCount(0);await expect(page.locator('#bookmarks-import-review')).toBeVisible();
    await page.locator('#bookmarks-list .notes-empty').evaluate(el=>window.bookmarkEmpty=el);
    await page.locator('#close-reader-sidebar').click();await page.locator('#toggle-reader-sidebar').click();
    expect(await page.locator('#bookmarks-list .notes-empty').evaluate(el=>el===window.bookmarkEmpty)).toBe(true);
    await page.locator('#bookmarks-import-review').click();await expect(page.locator('.import-review-dialog')).toBeVisible();
    await page.locator('.import-review-item>summary').click();await page.locator('.import-original>summary').click();await expect(page.locator('.import-review-dialog pre')).toContainText('"page":2');
    expect(await page.locator('.import-review-dialog').evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
    await page.locator('.import-review-dialog').getByRole('button',{name:'Done',exact:true}).click();
    await page.locator('#close-reader-sidebar').click();await page.locator('.note-pin').click();await expect(page.locator('#note-text')).toHaveValue('Keep the latest 中文 thought');
  }
});

test('production entry starts empty, imports a PDF and restores it in the shared reader',async({page})=>{
  const errors=[];page.on('pageerror',error=>errors.push(error.message));
  await page.goto('https://leaf.test/index.html');
  await expect(page.locator('#empty-heading')).toHaveText('No books yet');
  await expect(page.locator('.preview-label')).toHaveCount(0);
  await page.locator('#file-picker').setInputFiles({name:'中文书名.pdf',mimeType:'application/pdf',buffer:await pdfBytes()});
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','true');
  await page.locator('#next-page').click();await expect(page.locator('#page-number')).toHaveValue('2');
  await page.keyboard.press('Control+f');await page.getByRole('searchbox',{name:'Find text in PDF'}).fill('Shared reader page 2');
  await page.locator('#pdf-search-form').getByRole('button',{name:'Find',exact:true}).click();
  await expect(page.locator('#pdf-search-results')).toHaveText('Page 2');
  await page.locator('#reader-panel').selectOption('outline');await expect(page.locator('#reader-sidebar-content')).toContainText('No contents');
  await page.locator('#back-library').click();await expect(page.locator('[data-book]')).toHaveCount(1);
  await page.reload();await page.locator('[data-open]').click();await expect(page.locator('#page-number')).toHaveValue('2');
  await expect(page).toHaveURL(/index.html/);
  await expect(page.locator('#page-number')).toHaveValue('2');
  await expect(page.locator('.annotation-tools [data-tool="note"]')).toBeVisible();
  expect(errors).toEqual([]);
});

test('desktop bridge ignores stale search responses and sends metadata changes without file paths',async({page})=>{
  const calls=[];
  const makeLibrary=(title='A book')=>({version:2,revision:0,total:1,counts:{total:812,recent:1,favorites:0},folders:[{path:'C:/Books',count:812}],tags:[{id:'t',name:'阅读',color:'#e9e1ce'}],shelves:[{id:'s',name:'Reading list',count:1}],books:[{id:'b',title,filename:'book.pdf',folder:'C:/Books',tags:[],shelves:['s'],page:1,pages:2,lastOpened:0,favorite:false,finished:false,cover:'sand',source:'desktop'}]});
  await page.exposeBinding('desktopRequest',async(_,message)=>{
    calls.push(message);
    if(message.method==='library.init')return {library:makeLibrary()};
    if(message.method==='library.search'){if(message.params.query==='slow')await new Promise(resolve=>setTimeout(resolve,250));return makeLibrary(message.params.query||'A book');}
    return true;
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(name,fn)=>{receive=fn;},postMessage:message=>window.desktopRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}))}};});
  await page.goto('https://leaf.test/index.html');await expect(page.locator('[data-book]')).toHaveCount(1);
  await expect(page.locator('#main-nav')).toContainText('812');
  await page.locator('#library-search').fill('slow');await page.locator('#library-search').fill('latest');
  await expect(page.locator('[data-open]')).toContainText('latest');
  await page.locator('[data-control="tags-b"]').click();await page.getByRole('checkbox',{name:'阅读',exact:true}).click();
  await expect.poll(()=>calls.filter(call=>call.method==='library.commit').length).toBe(1);
  const patch=calls.find(call=>call.method==='library.commit').params;
  expect(patch.books).toEqual([{id:'b',tags:['t'],shelves:['s'],favorite:false,finished:false}]);expect(JSON.stringify(patch)).not.toContain('C:/Books');
});

test('desktop folders keep single-line labels, quiet actions and saved navigation',async({page})=>{
  const queries=[];
  const library={version:2,revision:0,total:0,counts:{total:63,recent:0,favorites:0},tags:[],shelves:[],books:[],folders:[
    {path:'C:/Program Files/Adobe/Acrobat/中文阅读与批注使用说明文档',count:53},
    {path:'C:/Program Files/Adobe/Reader',count:5},
    {path:'C:/Program Files/Mozilla Firefox/browser',count:2},
    {path:'C:/书库/Reading notes',count:3},
  ]};
  await page.exposeBinding('desktopRequest',(_,message)=>{
    if(message.method==='library.init')return {library,capabilities:{fileIndex:true,duplicateCleanup:true}};
    if(message.method==='library.search'){queries.push(message.params);return library;}
    return null;
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(name,fn)=>{receive=fn;},postMessage:message=>window.desktopRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}))}};});
  await page.goto('https://leaf.test/index.html');
  await expect(page.locator('[data-folder="C:/"]')).toHaveCount(0);
  await expect(page.locator('[data-folder="C:/Program Files"]>span')).toHaveText('Program Files');
  await expect(page.locator('[data-folder="C:/Program Files/Adobe"]>span')).toHaveText('Adobe');
  await page.getByRole('button',{name:'Expand Adobe',exact:true}).click();
  await expect(page.locator('[data-folder="C:/Program Files/Adobe/Acrobat"]')).toHaveCount(0);
  const path='C:/Program Files/Adobe/Acrobat/中文阅读与批注使用说明文档';
  const folder=page.locator(`[data-folder="${path}"]`),label=folder.locator('span');
  await expect(label).toHaveText('Acrobat/中文阅读与批注使用说明文档');await expect(folder).toHaveAttribute('title',path+'\n53 documents');
  expect(await label.evaluate(el=>({singleLine:el.offsetHeight<=24,ellipsis:getComputedStyle(el).textOverflow,clipped:el.scrollWidth>el.clientWidth}))).toEqual({singleLine:true,ellipsis:'ellipsis',clipped:true});
  const parentLabel=page.locator('[data-folder="C:/Program Files/Adobe"]>span');
  expect((await label.boundingBox()).x-(await parentLabel.boundingBox()).x).toBe(10);
  await expect(parentLabel.locator('..')).toHaveCSS('font-weight','400');
  await expect(page.locator('[data-folder="C:/Program Files"]')).toHaveCSS('font-weight','600');
  const row=folder.locator('..'),menu=row.locator('.folder-menu');
  await page.mouse.move(1000,700);await page.locator('#library-title').click();
  await expect(menu).toHaveCSS('opacity','0');
  const restingWidth=await label.evaluate(el=>el.clientWidth);
  await row.hover();await expect(menu).toHaveCSS('opacity','1');
  expect(await label.evaluate(el=>el.clientWidth)).toBeLessThan(restingWidth);
  expect((await label.boundingBox()).x+(await label.boundingBox()).width).toBeLessThanOrEqual((await menu.boundingBox()).x);
  await page.mouse.move(1000,700);await menu.focus();await expect(menu).toHaveCSS('opacity','1');
  await folder.click();await expect.poll(()=>queries.at(-1)?.folder).toBe(path);
  await expect(folder.locator('..')).toHaveAttribute('data-current','true');
  await expect(page.locator('[data-folder="C:/Program Files/Adobe"]')).toHaveAttribute('title','C:/Program Files/Adobe\n58 documents');
  await page.reload();await expect(folder).toBeVisible();
  await page.getByRole('button',{name:'Collapse Adobe',exact:true}).click();await expect(folder).toHaveCount(0);
  await page.reload();await expect(page.getByRole('button',{name:'Expand Adobe',exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Expand Adobe',exact:true}).click();await expect(folder).toBeVisible();
  await page.setViewportSize({width:850,height:900});
  expect(await page.locator('.sidebar-scroll').evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  await page.mouse.move(700,700);await page.locator('#library-title').click();
  await page.locator('#library-sidebar').screenshot({path:'.qa/folders-redesign.png'});
});

test('desktop covers load only visible books and unavailable images leave no blank space',async({page})=>{
  const requests=[];
  const source='data:image/svg+xml,'+encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="120" height="160"><rect width="120" height="160" fill="white"/><text x="10" y="40">PDF page</text></svg>');
  const books=Array.from({length:40},(_,i)=>({id:'b'+i,title:'中文阅读 Book '+i,filename:'book.pdf',folder:'C:/Books',tags:[],shelves:[],page:1,pages:2,lastOpened:0,favorite:false,finished:false,cover:'sand',source:'desktop'}));
  const library={version:2,revision:0,total:40,counts:{total:40,recent:0,favorites:0},folders:[{path:'C:/Books',count:40}],tags:[],shelves:[],books};
  await page.exposeBinding('desktopRequest',async(_,message)=>{
    if(message.method==='library.init')return {library};
    if(message.method==='library.search')return library;
    if(message.method==='library.cover'){requests.push(message.params.id);return message.params.id==='b1'?null:message.params.id==='b2'?'data:image/bmp;base64,broken':source;}
    return null;
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(name,fn)=>{receive=fn;},postMessage:message=>window.desktopRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}))}};});
  await page.goto('https://leaf.test/index.html');
  await expect(page.locator('[data-book="b3"] .book-thumbnail')).toBeVisible();
  await expect(page.locator('.book-cover')).toHaveCount(0);
  for(const id of ['b1','b2']){
    await expect(page.locator(`[data-book="${id}"] .book-thumbnail`)).toHaveCount(0);
    expect(await page.locator(`[data-book="${id}"] .book-open`).evaluate(el=>getComputedStyle(el).paddingLeft)).toBe('0px');
  }
  expect(requests).not.toContain('b39');
  await page.locator('[data-book="b39"]').scrollIntoViewIfNeeded();
  await expect(page.locator('[data-book="b39"] .book-thumbnail')).toBeVisible();
  await page.locator('#grid-view').click();
  await page.locator('[data-book="b0"]').scrollIntoViewIfNeeded();
  await expect(page.locator('[data-book="b0"] .book-thumbnail')).toBeVisible();
  expect(await page.locator('[data-book="b0"] .book-open').evaluate(el=>getComputedStyle(el).paddingLeft)).toBe('0px');
  const cover=await page.locator('[data-book="b0"] .book-thumbnail').boundingBox(),card=await page.locator('[data-book="b0"]').boundingBox();
  expect(Math.abs(cover.x+cover.width/2-card.x-card.width/2)).toBeLessThan(2);
  expect(await page.locator('[data-book="b0"] .book-thumbnail').evaluate(el=>getComputedStyle(el).objectPosition)).toBe('50% 50%');
  await expect(page.locator('[data-book="b1"] .book-thumbnail')).toHaveCount(0);
});

test('Grid favorites keep covers and scroll, persist visibly and align shelf actions at the card bottom',async({page})=>{
  const cover='data:image/svg+xml,'+encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="120" height="160"><rect width="120" height="160" fill="white"/><text x="10" y="40">PDF page</text></svg>');
  const books=Array.from({length:40},(_,i)=>({id:'b'+i,title:i===39?'A much longer book title to check aligned card actions':'Reading '+i,filename:'book.pdf',folder:'C:/Books',tags:[],shelves:[],page:1,pages:2,lastOpened:0,favorite:false,finished:false,source:'desktop'}));
  let commits=0,release,fail=false;const covers=[];
  const snapshot=query=>{const selected=query?.scope==='favorites'?books.filter(b=>b.favorite):books;return {version:2,revision:0,total:selected.length,counts:{total:books.length,recent:0,favorites:books.filter(b=>b.favorite).length},folders:[],tags:[],shelves:[],books:structuredClone(selected)};};
  await page.exposeBinding('desktopRequest',async(_,message)=>{
    if(message.method==='library.init')return {library:snapshot()};
    if(message.method==='library.search')return snapshot(message.params);
    if(message.method==='window.regions')return {captionInset:144};
    if(message.method==='library.cover'){covers.push(message.params.id);return cover;}
    if(message.method==='library.commit'){
      commits++;await new Promise(resolve=>release=resolve);if(fail)throw new Error('Storage unavailable.');
      for(const value of message.params.books)Object.assign(books.find(book=>book.id===value.id),value);
      return {revision:commits};
    }
    return null;
  });
  await page.addInitScript(()=>{let receive;window.chrome={webview:{addEventListener:(name,fn)=>{receive=fn;},postMessage:message=>window.desktopRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}),error=>receive({data:{id:message.id,ok:false,error:error.message}}))}};});
  await page.goto('https://leaf.test/index.html');await page.locator('#grid-view').click();
  await expect(page.locator('#book-list')).toHaveClass(/cover-grid/);
  const card=page.locator('[data-book="b39"]'),star=card.locator('[data-favorite]'),scroll=page.locator('#library-content');
  await expect.poll(async()=>{await card.scrollIntoViewIfNeeded();return card.locator('.book-thumbnail').count();}).toBe(1);
  await page.evaluate(()=>{window.savedCover=document.querySelector('[data-book="b39"] .book-thumbnail');window.savedCard=document.querySelector('[data-book="b38"]');});
  const before=await scroll.evaluate(el=>el.scrollTop),requests=covers.filter(id=>id==='b39').length;
  expect(before).toBeGreaterThan(500);
  await star.click();await expect.poll(()=>commits).toBe(1);await star.click();expect(commits).toBe(1);release();
  await expect(star).toHaveAttribute('aria-pressed','true');await expect(page.locator('#toast')).toHaveText('Added to favorites.');
  expect(Math.abs(await scroll.evaluate(el=>el.scrollTop)-before)).toBeLessThan(2);
  expect(await page.evaluate(()=>window.savedCover===document.querySelector('[data-book="b39"] .book-thumbnail')&&window.savedCard===document.querySelector('[data-book="b38"]'))).toBe(true);
  expect(covers.filter(id=>id==='b39').length).toBe(requests);
  expect(await star.locator('svg').evaluate(el=>getComputedStyle(el).fill===getComputedStyle(el).color)).toBe(true);
  const footer=await card.locator('.book-shelf').boundingBox(),actions=await card.locator('.row-actions').boundingBox(),bounds=await card.boundingBox();
  expect(Math.abs(footer.y+footer.height-actions.y-actions.height)).toBeLessThan(2);
  expect(bounds.y+bounds.height-footer.y-footer.height).toBe(12);
  await card.screenshot({path:'.qa/library-card-footer.png'});
  fail=true;await star.click();await expect.poll(()=>commits).toBe(2);release();await expect(page.locator('#toast')).toContainText('Storage unavailable');await expect(star).toHaveAttribute('aria-pressed','true');
  await page.reload();await page.locator('[data-scope="favorites"]').click();await expect(page.locator('[data-book]')).toHaveCount(1);await expect(page.locator('[data-favorite="b39"]')).toHaveAttribute('aria-pressed','true');
  fail=false;await page.locator('[data-favorite="b39"]').click();await expect.poll(()=>commits).toBe(3);release();await expect(page.locator('[data-book]')).toHaveCount(0);
});

async function discoveryHost(page,{recycle=false}={}){
  const calls=[];
  let failNext=false;
  const books=[['a','中文阅读','C:/Books'],['b','Another PDF','C:/Books'],['c','New outside','C:/Other']].map(([id,title,folder])=>({id,title,filename:title+'.pdf',folder,tags:[],shelves:[],page:1,pages:2,lastOpened:0,favorite:false,finished:false,source:'desktop',isNew:id==='c',ignored:false,restored:false}));
  const hidden=book=>book.ignored;
  const snapshot=(query={})=>{
    const visible=books.filter(b=>!b.recycled&&!hidden(b)),ignored=books.filter(b=>!b.recycled&&hidden(b));
    const selected=query.scope==='ignored'?ignored:query.scope==='new'?visible.filter(b=>b.isNew):visible;
    return {version:2,revision:0,total:selected.length,tags:[],shelves:[],books:selected.map(b=>({...b,ignored:hidden(b),isNew:b.isNew&&!hidden(b)})),counts:{total:visible.length,newCount:visible.filter(b=>b.isNew).length,ignored:ignored.length,recent:0,favorites:0},folders:[...new Set(visible.map(b=>b.folder))].map(path=>({path,count:visible.filter(b=>b.folder===path).length})),ignoredFolders:[...new Set(ignored.map(b=>b.folder))]};
  };
  await page.exposeBinding('discoveryRequest',(_,message)=>{
    calls.push(message);
    if(message.method==='library.init')return {library:snapshot(),capabilities:{recycleBook:recycle}};
    if(message.method==='library.search')return snapshot(message.params);
    if(message.method==='library.recycle'){
      if(failNext){failNext=false;throw new Error('Windows could not recycle this PDF.');}
      books.find(book=>book.id===message.params.id).recycled=true;return true;
    }
    if(message.method==='library.discovery'){
      if(failNext){failNext=false;throw new Error('Could not save ignore rule. Try again.');}
      const {action,id,folder}=message.params;
      if(action==='ignore-folder')books.filter(b=>b.folder===folder).forEach(b=>{b.isNew=false;b.ignored=true;});
      if(action==='restore-folder')books.filter(b=>b.folder===folder&&b.ignored).forEach(b=>{b.isNew=false;b.ignored=false;});
      if(action==='ignore-book'){const b=books.find(b=>b.id===id);b.ignored=true;b.restored=false;b.isNew=false;}
      if(action==='restore-book'){const b=books.find(b=>b.id===id);b.ignored=false;b.restored=true;b.isNew=false;}
      if(action==='mark-seen')books.filter(b=>!hidden(b)).forEach(b=>b.isNew=false);
      return true;
    }
    return null;
  });
  await page.addInitScript(()=>{let receive;window.discoveryEvent=data=>receive({data});window.chrome={webview:{addEventListener:(name,fn)=>{receive=fn;},postMessage:message=>window.discoveryRequest(message).then(value=>receive({data:{id:message.id,ok:true,value}}),error=>receive({data:{id:message.id,ok:false,error:error.message}}))}};});
  await page.goto('https://leaf.test/index.html');await expect(page.locator('[data-book]')).toHaveCount(3);
  return {calls,books,fail:()=>{failNext=true;}};
}

test('recycle book: errors preserve the row, retry removes it, and list and grid counts stay current',async({page})=>{
  const host=await discoveryHost(page,{recycle:true});host.fail();
  await page.locator('[data-edit="a"]').click();
  const recycle=page.getByRole('button',{name:'Move to Recycle Bin',exact:true});
  await expect(recycle).toHaveAttribute('title','Move 中文阅读.pdf to the Windows Recycle Bin');
  await recycle.click();await expect(page.locator('#library-popover [role=alert]')).toContainText('Windows could not recycle');
  await expect(page.locator('[data-book]')).toHaveCount(3);await expect(recycle).toBeEnabled();
  await recycle.click();await expect(page.locator('#library-popover')).toHaveCount(0);
  await expect(page.locator('[data-book="a"]')).toHaveCount(0);await expect(page.locator('[data-book]')).toHaveCount(2);
  await expect(page.locator('[data-scope="all"] small')).toHaveText('2');
  await expect(page.locator('#toast')).toHaveText('Moved to Recycle Bin.');
  await page.reload();await expect(page.locator('[data-book]')).toHaveCount(2);
  await page.locator('#grid-view').click();await page.locator('[data-edit="b"]').click();await recycle.click();
  await expect(page.locator('[data-book]')).toHaveCount(1);await expect(page.locator('[data-folder="C:/Books"]')).toHaveCount(0);
  expect(host.calls.filter(call=>call.method==='library.recycle').map(call=>call.params.id)).toEqual(['a','a','b']);
});

test('discovery: folder Ignore affects current PDFs, allows future PDFs, and supports restore',async({page})=>{
  const host=await discoveryHost(page);host.fail();
  await page.locator('[data-folder="C:/Books"]').click({button:'right'});
  await page.getByRole('button',{name:'Ignore folder',exact:true}).click();
  await expect(page.locator('#library-popover [role=alert]')).toContainText('Could not save');
  await expect(page.locator('[data-book]')).toHaveCount(3);
  await page.getByRole('button',{name:'Ignore folder',exact:true}).click();
  await expect(page.locator('#library-popover')).toHaveCount(0);await expect(page.locator('[data-book]')).toHaveCount(1);
  await expect(page.locator('[data-folder="C:/Books"]')).toHaveCount(0);
  host.books.push({...host.books[0],id:'future',title:'Future PDF',ignored:false,isNew:true});
  await page.evaluate(()=>window.discoveryEvent({event:'changed'}));
  await expect(page.locator('[data-book="future"] .new-badge')).toHaveText('New');
  await expect(page.locator('[data-folder="C:/Books"]')).toBeVisible();
  await page.locator('[data-scope="ignored"]').click();await expect(page.locator('[data-book]')).toHaveCount(2);
  await expect(page.locator('#ignored-folders')).toContainText('C:/Books');
  await page.getByRole('button',{name:'Restore 中文阅读',exact:true}).click();await expect(page.locator('[data-book]')).toHaveCount(1);
  await page.getByRole('button',{name:'Restore folder C:/Books',exact:true}).click();
  await expect(page.locator('#ignored-folders')).toBeHidden();await expect(page.locator('#empty-heading')).toHaveText('Nothing ignored');
  await page.locator('[data-scope="all"]').click();await expect(page.locator('[data-book]')).toHaveCount(4);
  await expect(page.locator('[data-book="future"] .new-badge')).toHaveText('New');
  expect(host.calls.filter(c=>c.method==='library.discovery').map(c=>c.params.action)).toEqual(['ignore-folder','ignore-folder','restore-book','restore-folder']);
  expect(host.books.find(b=>b.id==='a').page).toBe(1);
});

test('discovery: individual Ignore persists across refresh and New updates can be marked seen',async({page})=>{
  const host=await discoveryHost(page);
  await page.locator('[data-edit="a"]').click();await page.getByRole('button',{name:'Ignore PDF',exact:true}).click();
  await expect(page.locator('[data-book="a"]')).toHaveCount(0);
  await page.reload();await page.locator('[data-scope="ignored"]').click();
  await expect(page.locator('[data-book="a"]')).toBeVisible();await page.getByRole('button',{name:'Restore 中文阅读',exact:true}).click();
  await page.locator('[data-scope="new"]').click();await expect(page.locator('[data-book]')).toHaveCount(1);
  await expect(page.locator('[data-book="c"] .new-badge')).toHaveText('New');
  host.books.push({...host.books[0],id:'d',title:'后来发现的 PDF',isNew:true,ignored:false,restored:false,folder:'C:/Other'});
  await page.evaluate(()=>window.discoveryEvent({event:'changed'}));
  await expect(page.locator('[data-book]')).toHaveCount(2);
  await page.getByRole('button',{name:'Mark all as seen',exact:true}).click();
  await expect(page.locator('#empty-heading')).toHaveText('No new PDFs');await expect(page.locator('[data-scope="new"] small')).toHaveText('0');
  await page.locator('[data-scope="all"]').click();await expect(page.locator('[data-book]')).toHaveCount(4);
  await expect(page.locator('.new-badge')).toHaveCount(0);expect(host.books.every(b=>b.lastOpened===0)).toBe(true);
});
