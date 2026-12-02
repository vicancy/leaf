import test from 'node:test';
import assert from 'node:assert/strict';
import {chromium} from '@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve,sep} from 'node:path';

test('bookmark refresh and reload preserve the active search and failed editor draft',async t=>{
  const root=resolve('src'),browser=await chromium.launch({headless:true,channel:process.platform==='win32'?'msedge':undefined});
  t.after(()=>browser.close());const page=await browser.newPage(),errors=[];page.on('pageerror',error=>errors.push(error.message));
  await page.route('https://leaf.test/**',async route=>{
    const path=new URL(route.request().url()).pathname;
    if(path==='/')return route.fulfill({contentType:'text/html',body:'<button id="bookmark">Bookmark</button><div id="container"></div>'});
    const file=resolve(root,'.'+path);if(!file.startsWith(root+sep))return route.abort();
    return route.fulfill({contentType:'text/javascript',body:await readFile(file)});
  });
  await page.goto('https://leaf.test/');
  await page.evaluate(async()=>{
    const {createReaderBookmarks}=await import('/shared/reader-bookmarks.js');
    window.rows=[{bookmarkId:'a',page:1,title:'Alpha',note:'saved',version:1},{bookmarkId:'b',page:2,title:'Beta',note:'',version:1}];
    const store={async list(){if(window.failList)throw new Error('Connection lost');return structuredClone(rows);},async save(){throw Object.assign(new Error('Changed elsewhere'),{code:'Conflict'});},subscribe(listener){window.refreshBookmarks=listener;}};
    window.bookmarks=createReaderBookmarks({adapter:{bookmarkStore:store},container:document.getElementById('container'),button:document.getElementById('bookmark'),getPage:()=>1,getPageCount:()=>3,goTo(){},show(){bookmarks.render();},prepare:()=>true,toast(){}});
    await bookmarks.load('doc');bookmarks.render();
  });
  await t.test('background success and failure recovery keep search text and results consistent',async()=>{
    await page.locator('#bookmarks-search').fill('Alpha');await page.evaluate(()=>refreshBookmarks());
    assert.equal(await page.locator('#bookmarks-search').inputValue(),'Alpha');assert.equal(await page.locator('.bookmark-card').count(),1);
    await page.evaluate(async()=>{window.failList=true;await refreshBookmarks();});
    assert.match(await page.locator('#bookmarks-list').textContent(),/Connection lost/);
    await page.evaluate(async()=>{window.failList=false;await refreshBookmarks();});
    assert.equal(await page.locator('#bookmarks-search').inputValue(),'Alpha');assert.equal(await page.locator('.bookmark-card').count(),1);
  });
  await t.test('failed explicit reload keeps the modal, draft and original version; success replaces them in place',async()=>{
    await page.evaluate(()=>bookmarks.edit(1));await page.locator('#bookmark-note').fill('保留我的草稿');await page.locator('#bookmark-save').click();
    const reload=page.getByRole('button',{name:'Reload saved value'});await reload.waitFor();
    await page.evaluate(()=>window.failList=true);await reload.click();
    await page.waitForFunction(()=>document.getElementById('bookmark-error').textContent.includes('Connection lost'));
    assert.equal(await page.locator('#bookmark-dialog').evaluate(x=>x.open),true);
    assert.equal(await page.locator('#bookmark-note').inputValue(),'保留我的草稿');assert.equal(await page.evaluate(()=>bookmarks.dirty),true);
    assert.equal(await reload.isEnabled(),true);
    await page.evaluate(()=>{window.failList=false;rows[0]={...rows[0],title:'Alpha latest',note:'remote saved',version:2};});
    await reload.click();await page.waitForFunction(()=>document.getElementById('bookmark-note').value==='remote saved');
    assert.equal(await page.locator('#bookmark-dialog').evaluate(x=>x.open),true);
    assert.equal(await page.locator('#bookmark-title').inputValue(),'Alpha latest');assert.equal(await page.evaluate(()=>bookmarks.dirty),false);
    assert.equal(await page.locator('#bookmarks-search').inputValue(),'Alpha');assert.equal(await page.locator('.bookmark-card').count(),1);
    await page.locator('#bookmark-cancel').click();
  });
  await t.test('opening a different document resets the old filter',async()=>{
    await page.evaluate(async()=>{await bookmarks.load('other');bookmarks.render();});
    assert.equal(await page.locator('#bookmarks-search').inputValue(),'');assert.equal(await page.locator('.bookmark-card').count(),2);
  });
  assert.deepEqual(errors,[]);
});
