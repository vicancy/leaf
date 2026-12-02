import {test,expect} from '@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve,extname,sep} from 'node:path';

const root=resolve(import.meta.dirname,'../../src');
test.beforeEach(async({page})=>{
  await page.route('https://leaf.test/**',async route=>{
    const path=resolve(root,'.'+new URL(route.request().url()).pathname);
    if(!path.startsWith(root+sep)){await route.abort();return;}
    try{await route.fulfill({body:await readFile(path),contentType:({'.html':'text/html','.js':'text/javascript','.css':'text/css','.svg':'image/svg+xml','.ttf':'font/ttf'})[extname(path)]||'application/octet-stream'});}
    catch{await route.fulfill({status:404,body:''});}
  });
  await page.goto('https://leaf.test/index.html');
  await expect(page.locator('#open-pdf')).toBeVisible();
});

test('import review compares readable values and refreshes a conflicting decision',async({page})=>{
  await page.evaluate(async()=>{
    const {showLibraryImportReview}=await import('/shared/bookmark-import.js');
    const rawJson=JSON.stringify({title:'导入的标题',favorite:true,finished:true,tags:['研究'],shelves:['待读'],page:12,lastOpened:1000});
    const row={namespace:'metadata:browser',legacyId:'book',documentId:'doc',status:'conflict',rawJson,rawLength:rawJson.length};
    window.importVersion=3;window.importResolved=false;
    await showLibraryImportReview({bridge:{async call(method,p){
      if(method==='migration.review')return importResolved||p.offset?[]:[row];
      if(method==='document.metadata')return {title:'Current title',favorite:false,status:'reading',metadataVersion:importVersion};
      throw new Error(method);
    }},async command(method,p){
      if(p.expectedVersion!==importVersion)throw Object.assign(new Error('Changed elsewhere. Compare again.'),{code:'Conflict'});
      window.importDecision=p;window.importResolved=true;
    }});
  });
  const dialog=page.getByRole('dialog',{name:'Library imports'});
  await dialog.locator('.import-review-item>summary').click();
  await expect(dialog.locator('pre')).toBeHidden();
  await dialog.getByRole('button',{name:'Compare changes'}).click();
  await expect(dialog.getByRole('row',{name:'Title Current title 导入的标题'})).toBeVisible();
  await expect(dialog.locator('.import-preview')).toContainText('Tags to add: 研究');
  await expect(dialog.locator('.import-preview')).toContainText('Your saved reading position is kept.');
  await page.evaluate(()=>window.importVersion=4);
  await dialog.getByRole('button',{name:'Apply imported values'}).click();
  await expect(dialog.getByRole('button',{name:'Apply imported values'})).toHaveCount(0);
  await dialog.getByRole('button',{name:'Compare again'}).click();
  await page.setViewportSize({width:375,height:900});
  expect(await dialog.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  await dialog.getByRole('button',{name:'Apply imported values'}).click();
  await expect(dialog).toContainText('No more imports need review.');
  expect(await page.evaluate(()=>importDecision)).toMatchObject({action:'use-imported',expectedVersion:4});
});

test('import review names restored tags and does not offer unverified progress import',async({page})=>{
  await page.evaluate(async()=>{
    const {showLibraryImportReview}=await import('/shared/bookmark-import.js');
    const data=[['tag:old',{kind:'tag',id:'old',name:'研究',members:['doc','doc2'],color:'#e3b552'}],['progress:doc',{page:12,lastOpened:1000}]];
    window.decisions=[];
    await showLibraryImportReview({bridge:{async call(method,p){
      if(method!=='migration.review')throw new Error(method);
      return p.offset?[]:data.filter(([id])=>!decisions.some(d=>d.legacyId===id)).map(([legacyId,raw])=>({namespace:'library-metadata',legacyId,status:'unresolved',rawJson:JSON.stringify(raw),rawLength:JSON.stringify(raw).length}));
    }},async command(method,p){decisions.push(p);}});
  });
  const dialog=page.getByRole('dialog',{name:'Library imports'});
  let item=dialog.locator('.import-review-item').filter({has:page.locator('summary',{hasText:'Restore tag: 研究'})});
  await item.locator(':scope>summary').click();await item.getByRole('button',{name:'Compare changes'}).click();
  await expect(item).toContainText('Restore links to 2 documents.');
  await item.getByLabel('New tag name').fill('研究（导入）');await item.getByRole('button',{name:'Restore tag',exact:true}).click();
  expect(await page.evaluate(()=>decisions[0])).toMatchObject({action:'use-imported',name:'研究（导入）'});
  item=dialog.locator('.import-review-item');await item.locator(':scope>summary').click();await item.getByRole('button',{name:'Compare changes'}).click();
  await expect(item).toContainText('Imported position: page 12');
  await expect(item.getByRole('textbox')).toHaveCount(0);
  await expect(item.getByRole('button',{name:/Apply|Restore/})).toHaveCount(0);
  await item.getByRole('button',{name:'Keep current reading position'}).click();
  await expect(dialog).toContainText('No more imports need review.');
});

test('search ignores stale results and keeps searches separate for different documents',async({page})=>{
  await page.evaluate(async()=>{
    const {createReaderSearch}=await import('/shared/reader-search.js');
    window.searchDoc='a';window.pendingSearches=[];window.searchPages=[];
    const container=document.createElement('div');document.body.append(container);window.searchContainer=container;
    const reader={pdf:{},findText:query=>new Promise((resolve,reject)=>pendingSearches.push({query,resolve,reject})),reader:{async goTo(page){searchPages.push(page);}}};
    window.searchPanel=createReaderSearch({getReader:()=>reader,getDocumentId:()=>searchDoc,container});searchPanel.render();
  });
  await page.locator('#pdf-query').fill('first');await page.locator('#pdf-query').press('Enter');
  await page.locator('#pdf-query').fill('second');await page.locator('#pdf-query').press('Enter');
  await page.evaluate(()=>pendingSearches[1].resolve([2]));await expect(page.locator('[data-search-page="2"]')).toBeVisible();
  await page.evaluate(()=>pendingSearches[0].resolve([1]));await expect(page.locator('[data-search-page="1"]')).toHaveCount(0);
  await page.evaluate(()=>{searchDoc='b';searchPanel.render();});await expect(page.locator('#pdf-query')).toHaveValue('');
  await page.evaluate(()=>{searchDoc='a';searchPanel.render();});await expect(page.locator('#pdf-query')).toHaveValue('second');
  await expect(page.locator('[data-search-page="2"]')).toBeVisible();
  await page.locator('#pdf-query').press('Enter');await page.evaluate(()=>pendingSearches[2].reject(new Error('Search unavailable')));
  await expect(page.locator('#pdf-search-results')).toHaveText('Search unavailable');
  await expect(page.locator('[data-search-page]')).toHaveCount(0);
  await page.locator('#pdf-query').press('Enter');await page.evaluate(()=>pendingSearches[3].resolve([3]));
  await expect(page.locator('[data-search-page="3"]')).toBeVisible();
});

test('search retains the query but rejects results from a replaced PDF revision',async({page})=>{
  await page.evaluate(async()=>{
    const {createReaderSearch}=await import('/shared/reader-search.js');
    const container=document.createElement('div');document.body.append(container);
    window.searchReader={pdf:{revision:1},async findText(){return [12];},reader:{async goTo(){}}};
    window.searchPanel=createReaderSearch({getReader:()=>searchReader,getDocumentId:()=> 'same-document',container});searchPanel.render();
  });
  await page.locator('#pdf-query').fill('中文关键词');await page.locator('#pdf-query').press('Enter');
  await expect(page.locator('[data-search-page="12"]')).toBeVisible();
  await page.evaluate(()=>{searchReader.findText=()=>new Promise(resolve=>window.finishOldSearch=resolve);});
  await page.locator('#pdf-query').press('Enter');
  await page.evaluate(()=>{searchReader.pdf={revision:2,numPages:3};searchReader.findText=async()=>[2];searchPanel.render();});
  await expect(page.locator('#pdf-query')).toHaveValue('中文关键词');await expect(page.locator('[data-search-page]')).toHaveCount(0);
  await page.locator('#pdf-query').press('Enter');await expect(page.locator('[data-search-page="2"]')).toBeVisible();
  await page.evaluate(()=>finishOldSearch([12]));
  await expect(page.locator('[data-search-page="12"]')).toHaveCount(0);await expect(page.locator('[data-search-page="2"]')).toBeVisible();
});

test('active web and native readers enforce read-only, save and tool state',async({page})=>{
  const results=await page.evaluate(async()=>{
    const {WebReader}=await import('/shared/web-reader.js'),{NativeReader}=await import('/desktop/pdf-reader.js');
    const results=[];
    for(const Reader of [WebReader,NativeReader]){
      const container=document.createElement('div'),pages=document.createElement('div');container.append(pages);document.body.append(container);
      const errors=[],reader=new Reader({container,pages,onMarks(){},onError:e=>errors.push(e.message),canCompose:()=>true});
      const passed=[];
      passed.push(reader.setTool('ink')&&reader.tool==='ink');
      reader.add({page:1,type:'ink',points:[[10,10],[20,20]],width:2});
      passed.push(reader.tool==='ink'&&reader.marks.length===1);
      passed.push(!reader.setTool('unknown')&&reader.tool==='ink');
      reader.saving=true;passed.push(!reader.setTool('highlight')&&reader.tool==='ink');reader.saving=false;
      reader.encrypted=true;
      passed.push(!reader.setTool('note')&&reader.setTool('hand')&&reader.setTool('select'));
      const marks=reader.marks.length;reader.add({page:1,type:'note',point:[1,2]});passed.push(reader.marks.length===marks);
      reader.encrypted=false;reader.annotationsReadOnly=true;passed.push(!reader.setTool('highlight')&&reader.setTool('hand'));
      reader.annotationsReadOnly=false;reader.capturing=true;passed.push(!reader.setTool('ink')&&reader.tool==='hand');
      reader.capturing=false;passed.push(reader.setTool('highlight')&&errors.length===2);
      results.push({reader:Reader.name,passed});container.remove();
    }
    return results;
  });
  for(const result of results)expect(result.passed, result.reader).toEqual(Array(9).fill(true));
});

test('actual library rows preserve identity and focus across refresh, insertion and sorting',async({page})=>{
  const result=await page.evaluate(async()=>{
    const {updateBookRows}=await import('/shared/library-rows.js');const list=document.querySelector('#book-list');
    const markup=(ids,title='Book')=>ids.map(id=>`<article data-book="${id}" data-cover-version="1"><button class="book-open">${id==='b'?title:id}</button></article>`).join('');
    updateBookRows(list,markup(['a','b']));const [a,b]=list.children,button=a.querySelector('button');button.focus();
    updateBookRows(list,markup(['a','b']));const stable=list.children[0]===a&&list.children[1]===b&&document.activeElement===button;
    updateBookRows(list,markup(['c','a','b']));const inserted=list.children[1]===a&&list.children[2]===b;
    updateBookRows(list,markup(['b','a']));const sorted=list.children[0]===b&&list.children[1]===a;
    updateBookRows(list,markup(['b','a'],'中文更新'));const changed=list.children[1]===a&&list.children[0]!==b&&list.children[0].textContent==='中文更新';
    updateBookRows(list,'');return {stable,inserted,sorted,changed,empty:list.children.length===0};
  });
  expect(result).toEqual({stable:true,inserted:true,sorted:true,changed:true,empty:true});
});

test('cover refresh keeps metadata-only images and replaces changed PDFs, rejecting late images',async({page})=>{
  await page.evaluate(async()=>{
    const {updateBookRows}=await import('/shared/library-rows.js'),{createLibraryCovers}=await import('/shared/library-covers.js');
    const list=document.querySelector('#book-list'),root=document.querySelector('#library-content');
    window.coverLoads=[];window.coverResolvers=[];
    const covers=createLibraryCovers(root,()=>{coverLoads.push(true);return new Promise(resolve=>coverResolvers.push(resolve));});
    window.coverMarkup=(version,title='Book')=>`<article class="book-row" data-book="a" data-cover-version="${version}"><div class="book-main"><button class="book-open">${title}</button></div></article>`;
    window.refreshCover=(version,title)=>{covers.clear();updateBookRows(list,coverMarkup(version,title));covers.observe(list.children);};
    window.coverSource=color=>'data:image/svg+xml,'+encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" width="40" height="50"><rect width="40" height="50" fill="${color}"/></svg>`);
    refreshCover('one');
  });
  await expect.poll(()=>page.evaluate(()=>coverLoads.length)).toBe(1);
  await page.evaluate(()=>coverResolvers.shift()(coverSource('#315bdc')));
  await expect(page.locator('.book-thumbnail')).toHaveCount(1);
  expect(await page.evaluate(()=>{window.originalCover=document.querySelector('.book-thumbnail');refreshCover('one','Favorite');return document.querySelector('.book-thumbnail')===originalCover;})).toBe(true);
  await page.evaluate(()=>refreshCover('two'));
  await expect.poll(()=>page.evaluate(()=>coverLoads.length)).toBe(2);
  await page.evaluate(()=>{refreshCover('three');coverResolvers.shift()(coverSource('#aa4433'));});
  await expect.poll(()=>page.evaluate(()=>coverLoads.length)).toBe(3);
  await expect(page.locator('.book-thumbnail')).toHaveCount(0);
  await page.evaluate(()=>coverResolvers.shift()(coverSource('#806050')));
  await expect(page.locator('.book-thumbnail')).toHaveAttribute('src',await page.evaluate(()=>coverSource('#806050')));
  expect(await page.locator('.book-thumbnail').evaluate(img=>img.complete&&img.naturalWidth===40)).toBe(true);
});

test('grid cards keep title and actions within two columns at medium window widths',async({page})=>{
  await page.evaluate(async()=>{
    const key='leaf-web-preview-library-v1';
    localStorage.setItem(key,JSON.stringify({version:1,tags:[],shelves:[],books:[{id:'a',title:'A PDF title with enough words',filename:'a.pdf',folder:'C:/Books',tags:[],shelves:[],page:1,pages:20,lastOpened:0,added:1}]}));
    localStorage.setItem('leaf-preview-view-v1',JSON.stringify({layout:'grid'}));
  });
  await page.goto('https://leaf.test/preview.html');
  for(const width of [601,800,1000,1150]){
    await page.setViewportSize({width,height:900});await expect(page.locator('[data-book="a"]')).toBeVisible();
    const bounds=await page.locator('[data-book="a"]').evaluate(card=>{
      const rect=el=>{const r=el.getBoundingClientRect();return {left:r.left,right:r.right,top:r.top,bottom:r.bottom,width:r.width};};
      return {card:rect(card),title:rect(card.querySelector('.book-main')),actions:rect(card.querySelector('.row-actions')),shelf:rect(card.querySelector('.book-shelf'))};
    });
    expect(bounds.title.width,`title width at ${width}`).toBeGreaterThan(bounds.card.width*.8);
    expect(bounds.actions.right).toBeLessThanOrEqual(bounds.card.right-8);
    expect(bounds.actions.left).toBeGreaterThanOrEqual(bounds.shelf.right-1);
    expect(bounds.actions.top).toBeGreaterThanOrEqual(bounds.title.bottom);
  }
});
