import { test,expect } from '@playwright/test';
import { readFile } from 'node:fs/promises';
import { resolve,extname,sep } from 'node:path';
import { PDFDocument } from 'pdf-lib';

const root=resolve(import.meta.dirname,'../../src'),dist=resolve(root,'../dist');
let source,other;
test.beforeAll(async()=>{const pdf=await PDFDocument.create();for(let i=0;i<3;i++)pdf.addPage([400,500]);source=Buffer.from(await pdf.save());pdf.addPage([400,500]);other=Buffer.from(await pdf.save());});
test.beforeEach(async({page})=>{
  await page.route('https://leaf.test/**',async route=>{
    const path=new URL(route.request().url()).pathname,base=path.startsWith('/vendor/')?dist:root,file=resolve(base,'.'+path);
    if(!file.startsWith(base+sep)){await route.abort();return;}
    try{await route.fulfill({body:await readFile(file),contentType:({'.html':'text/html','.js':'text/javascript','.mjs':'text/javascript','.css':'text/css','.svg':'image/svg+xml'})[extname(file)]||'application/octet-stream'});}catch{await route.fulfill({status:404,body:''});}
  });
  await page.goto('https://leaf.test/index.html');
  await expect(page.locator('#open-pdf')).toBeVisible();
  await page.locator('#file-picker').setInputFiles({name:'bookmarks.pdf',mimeType:'application/pdf',buffer:source});
  await expect(page.locator('#bookmark-page')).toBeEnabled();
});
async function saveBookmark(page,title,note=''){
  await page.locator('#bookmark-page').click();await page.locator('#bookmark-title').fill(title);await page.locator('#bookmark-note').fill(note);await page.locator('#bookmark-save').click();await expect(page.locator('#bookmark-dialog')).not.toBeVisible();
}
test('bookmarks persist, sort by page, jump, edit and delete independently of PDF notes',async({page})=>{
  const errors=[];page.on('pageerror',error=>errors.push(error.message));
  await page.keyboard.press('Control+d');await page.locator('#bookmark-title').fill('第一章');await page.locator('#bookmark-note').fill('中文备注\n再次阅读');await page.locator('#bookmark-save').click();
  await expect(page.locator('#bookmark-page')).toHaveAttribute('aria-pressed','true');
  await page.locator('#page-number').fill('3');await page.locator('#page-number').press('Tab');await expect(page.locator('#bookmark-page')).toHaveAttribute('aria-pressed','false');
  await saveBookmark(page,'Conclusion');await expect(page.locator('.bookmark-card')).toHaveCount(2);
  await expect(page.locator('.bookmark-page')).toHaveText(['Page 1','Page 3']);
  await page.locator('[data-bookmark-page="1"]').click();await expect(page.locator('#page-number')).toHaveValue('1');
  await page.locator('#bookmark-page').click();await page.locator('#bookmark-note').fill('编辑后的备注');await page.locator('#bookmark-save').click();
  await expect(page.locator('.bookmark-card')).toHaveCount(2);
  await page.reload();await page.locator('[data-open]').first().click();await expect(page.locator('#bookmark-page')).toBeEnabled();
  await page.locator('#toggle-reader-sidebar').click();await page.locator('#reader-panel').selectOption('bookmarks');
  await expect(page.locator('.bookmark-card')).toHaveCount(2);await expect(page.locator('.bookmark-card').first()).toContainText('编辑后的备注');
  await page.locator('#bookmarks-search').fill('编辑');await expect(page.locator('.bookmark-card')).toHaveCount(1);
  await page.locator('[data-bookmark-edit="1"]').click();await page.locator('#bookmark-delete').click();await expect(page.locator('#bookmarks-list')).toContainText('No matching bookmarks');
  await page.locator('#bookmarks-search').fill('');await expect(page.locator('.bookmark-card')).toHaveCount(1);
  await page.locator('#file-picker').setInputFiles({name:'other.pdf',mimeType:'application/pdf',buffer:other});await expect(page.locator('#bookmark-page')).toBeEnabled();
  await expect(page.locator('.bookmark-card')).toHaveCount(0);await expect(page.locator('#bookmarks-list')).toContainText('No bookmarks yet');
  expect(errors).toEqual([]);
});
test('cancel and failed saves leave existing bookmarks intact and allow retry without losing text',async({page})=>{
  await page.locator('#bookmark-page').click();await page.locator('#bookmark-title').fill('Cancelled');await page.keyboard.press('Escape');
  await expect(page.locator('#bookmark-page')).toHaveAttribute('aria-pressed','false');
  await saveBookmark(page,'Original','Keep this');
  await page.evaluate(async()=>{const {BrowserAdapter}=await import('./shared/browser-library.js');const original=BrowserAdapter.prototype.saveBookmarks;let fail=true;BrowserAdapter.prototype.saveBookmarks=function(...args){if(fail){fail=false;throw new Error('Storage unavailable');}return original.apply(this,args);};});
  await page.locator('#bookmark-page').click();await page.locator('#bookmark-title').fill('Retry title');await page.locator('#bookmark-note').fill('保留输入');await page.locator('#bookmark-save').click();
  await expect(page.locator('#bookmark-error')).toContainText('Storage unavailable');await expect(page.locator('#bookmark-title')).toHaveValue('Retry title');await expect(page.locator('.bookmark-card')).toContainText('Original');
  await page.locator('#bookmark-save').click();await expect(page.locator('#bookmark-dialog')).not.toBeVisible();await expect(page.locator('.bookmark-card')).toHaveCount(1);await expect(page.locator('.bookmark-card')).toContainText('保留输入');
});
