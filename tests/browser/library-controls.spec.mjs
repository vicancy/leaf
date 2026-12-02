import { test, expect } from '@playwright/test';
import { readFile } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';

// Serve the source shell in isolation. These tests never load a PDF, scan files,
// touch the user's library or build/install the desktop application.
const root=resolve(import.meta.dirname,'../../src');
const key='leaf-web-preview-library-v1';
test.beforeEach(async({page})=>{
  await page.route('https://leaf.test/**',async route=>{
    const path=resolve(root,'.'+new URL(route.request().url()).pathname);
    if(!path.startsWith(root+sep)){await route.abort();return;}
    try{const body=await readFile(path);await route.fulfill({body,contentType:({'.html':'text/html','.js':'text/javascript','.css':'text/css','.svg':'image/svg+xml','.ttf':'font/ttf'})[extname(path)]||'application/octet-stream'});}catch{await route.fulfill({status:404,body:''});}
  });
  await page.goto('https://leaf.test/preview.html');
  await expect(page.locator('[data-book]')).toHaveCount(7);
});
const stored=page=>page.evaluate(key=>JSON.parse(localStorage.getItem(key)),key);
const popup=page=>page.locator('#library-popover');

test('Unicode tags accept 60 supplementary characters and reject longer names',async({page})=>{
  await page.locator('[data-control="tags-quiet"]').click();
  const search=popup(page).getByRole('textbox'),name='😀'.repeat(60);
  await search.fill(name);expect(await search.inputValue()).toBe(name);await search.press('Enter');
  await expect(popup(page).getByRole('checkbox',{name,exact:true})).toHaveAttribute('aria-checked','true');
  expect((await stored(page)).tags.some(tag=>tag.name===name)).toBe(true);
  await search.fill('𠀀'.repeat(61));await search.press('Enter');
  expect((await stored(page)).tags.some(tag=>tag.name==='𠀀'.repeat(61))).toBe(false);
});

test('library sidebar resizes by dragging and keyboard, remembers width and stays usable on narrow screens',async({page})=>{
  const sidebar=page.locator('#library-sidebar'),handle=page.getByRole('separator',{name:'Resize library sidebar'});
  const width=async()=>Math.round((await sidebar.boundingBox()).width);
  const initial=await width(),box=await handle.boundingBox();
  await page.mouse.move(box.x+4,box.y+100);await page.mouse.down();
  await page.mouse.move(box.x+124,box.y+100,{steps:4});await page.mouse.up();
  expect(await width()).toBe(initial+120);
  await expect(handle).toHaveAttribute('aria-valuenow',String(initial+120));
  await expect(page.locator('body')).not.toHaveClass(/resizing-sidebar/);
  await page.reload();await expect(handle).toBeVisible();expect(await width()).toBe(initial+120);
  await handle.focus();await page.keyboard.press('ArrowLeft');expect(await width()).toBe(initial+104);
  await page.getByRole('button',{name:'Toggle library sidebar',exact:true}).click();await expect(sidebar).toBeHidden();
  await expect(page.getByRole('link',{name:'Leaf library'})).toBeVisible();
  expect(await page.locator('.brand').evaluate(el=>el.closest('.library-topbar')!==null)).toBe(true);
  await page.locator('.library-topbar').screenshot({path:'.qa/layout-library-titlebar.png'});
  await page.getByRole('button',{name:'Toggle library sidebar',exact:true}).click();expect(await width()).toBe(initial+104);
  await page.setViewportSize({width:375,height:900});await expect.poll(width).toBeLessThanOrEqual(327);
  await expect(page.getByRole('link',{name:'Leaf library'})).toBeVisible();
  expect(await page.locator('.library-topbar').evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  expect(await sidebar.evaluate(el=>el.scrollWidth<=el.clientWidth)).toBe(true);
  await page.setViewportSize({width:1280,height:900});await expect.poll(width).toBe(initial+104);
  await handle.dblclick();expect(await width()).toBe(248);
  await page.reload();await expect(handle).toBeVisible();expect(await width()).toBe(248);
});

test('Chinese tags are created and removed inline, with keyboard focus and persistence',async({page})=>{
  await page.locator('[data-control="tags-quiet"]').click();
  const search=popup(page).getByRole('textbox');
  await search.fill('夜间阅读');await search.press('Enter');
  await expect(popup(page)).toBeVisible();
  await expect(popup(page).getByRole('checkbox',{name:'夜间阅读',exact:true})).toHaveAttribute('aria-checked','true');
  const library=await stored(page),tagId=library.tags.find(tag=>tag.name==='夜间阅读').id;expect(library.books.find(book=>book.id==='quiet').tags).toContain(tagId);
  await search.press('Escape');
  await expect(popup(page)).toHaveCount(0);
  await expect(page.locator('[data-control="tags-quiet"]')).toBeFocused();
  await page.reload();await page.locator('[data-control="tags-quiet"]').click();
  await popup(page).getByRole('checkbox',{name:'夜间阅读',exact:true}).click();
  expect((await stored(page)).books.find(book=>book.id==='quiet').tags).not.toContain(tagId);
  await expect(page.locator('dialog[open]')).toHaveCount(0);
});

test('moving a book removes it from the current shelf while preserving its other memberships',async({page})=>{
  await page.locator('[data-control="shelf-quiet"]').click();
  await popup(page).getByRole('button',{name:'Add / remove',exact:true}).click();
  await popup(page).getByRole('checkbox',{name:'Reference',exact:true}).click();
  await popup(page).getByRole('button',{name:'Close',exact:true}).click();
  await page.locator('#shelf-nav [data-shelf="reading-list"]').click();
  await page.locator('[data-control="shelf-quiet"]').click();
  await popup(page).getByRole('button',{name:'Move from shelf',exact:true}).click();
  await expect(popup(page).locator('.shelf-action-hint')).toContainText('Reading list');
  await popup(page).getByRole('button',{name:'Inspiration',exact:true}).click();
  await expect(page.locator('[data-book="quiet"]')).toHaveCount(0);
  await expect(popup(page)).toHaveCount(0);
  const book=(await stored(page)).books.find(book=>book.id==='quiet');
  expect(book.shelves).toEqual(['reference','inspiration']);expect(book.folder).toBe('Documents/Essays');
});

test('shelf editing adds memberships by default and makes replacement explicit',async({page})=>{
  await page.locator('[data-control="shelf-quiet"]').click();
  await popup(page).getByRole('checkbox',{name:'Reference',exact:true}).click();
  await popup(page).getByRole('checkbox',{name:'Inspiration',exact:true}).click();
  expect((await stored(page)).books.find(book=>book.id==='quiet').shelves).toEqual(['reading-list','reference','inspiration']);
  await popup(page).getByRole('button',{name:'Close',exact:true}).click();
  await page.locator('[data-control="shelf-quiet"]').click();
  await expect(popup(page).getByRole('checkbox',{name:'Reference',exact:true})).toBeChecked();
  await popup(page).getByRole('button',{name:'Replace shelves',exact:true}).click();
  await expect(popup(page).locator('.shelf-action-hint')).toContainText('Reading list, Reference, Inspiration');
  await popup(page).getByRole('button',{name:'Reference',exact:true}).click();
  expect((await stored(page)).books.find(book=>book.id==='quiet').shelves).toEqual(['reference']);
});

test('filter chips combine fields, survive tag rename and can be removed one at a time',async({page})=>{
  await page.locator('#add-filter').click();
  await popup(page).getByRole('checkbox',{name:'Essays',exact:true}).click();
  await expect(page.locator('[data-book]')).toHaveCount(2);
  await popup(page).getByRole('button',{name:'Status',exact:true}).click();
  await popup(page).getByRole('checkbox',{name:'Unread',exact:true}).click();
  await expect(page.locator('[data-book]')).toHaveCount(1);
  await popup(page).getByRole('button',{name:'Tags',exact:true}).click();
  await popup(page).getByRole('button',{name:'Edit Essays',exact:true}).click();
  await popup(page).getByRole('textbox',{name:'Tag name',exact:true}).fill('随笔');
  await popup(page).getByRole('button',{name:'Rename',exact:true}).click();
  await expect(page.locator('#active-filters')).toContainText('随笔');
  await expect(page.locator('[data-book]')).toHaveCount(1);
  await popup(page).getByRole('button',{name:'Close',exact:true}).click();
  await page.getByRole('button',{name:'Remove Unread filter',exact:true}).click();
  await expect(page.locator('[data-book]')).toHaveCount(2);
  await page.getByRole('button',{name:'Remove 随笔 filter',exact:true}).click();
  await expect(page.locator('[data-book]')).toHaveCount(7);
});

test('failed save leaves assignment unchanged and the same menu can retry',async({page})=>{
  await page.evaluate(()=>{window.originalSetItem=Storage.prototype.setItem;Storage.prototype.setItem=function(){throw new DOMException('full','QuotaExceededError');};});
  await page.locator('[data-control="tags-quiet"]').click();
  await popup(page).getByRole('checkbox',{name:'Photography',exact:true}).click();
  await expect(popup(page).getByRole('alert')).toContainText('Could not save');
  await expect(popup(page).getByRole('checkbox',{name:'Photography',exact:true})).toHaveAttribute('aria-checked','false');
  await page.evaluate(()=>{Storage.prototype.setItem=window.originalSetItem;});
  await popup(page).getByRole('checkbox',{name:'Photography',exact:true}).click();
  await expect(popup(page).getByRole('checkbox',{name:'Photography',exact:true})).toHaveAttribute('aria-checked','true');
  const library=await stored(page);expect(library.books.find(book=>book.id==='quiet').tags).toContain(library.tags.find(tag=>tag.name==='Photography').id);
});

test('new shelves, direct tag removal and narrow-screen menus stay usable without a dialog',async({page})=>{
  await page.locator('#add-shelf').click();
  await popup(page).getByRole('textbox',{name:'Shelf name'}).fill('睡前读');
  await popup(page).getByRole('button',{name:'Create shelf',exact:true}).click();
  await expect(page.locator('#library-title')).toHaveText('睡前读');
  await page.locator('#main-nav [data-scope="all"]').click();
  await page.locator('[data-book="quiet"]').getByRole('button',{name:'Remove Reading from The quiet art of reading',exact:true}).click();
  const library=await stored(page);expect(library.books.find(book=>book.id==='quiet').tags).toEqual([library.tags.find(tag=>tag.name==='Essays').id]);
  await page.setViewportSize({width:390,height:700});
  await page.locator('#toggle-library-sidebar').click();
  await page.locator('[data-control="tags-space"]').click();
  const bounds=await popup(page).boundingBox();
  expect(bounds.x).toBeGreaterThanOrEqual(8);expect(bounds.x+bounds.width).toBeLessThanOrEqual(382);
  expect(bounds.y).toBeGreaterThanOrEqual(8);expect(bounds.y+bounds.height).toBeLessThanOrEqual(692);
  await page.keyboard.press('Escape');await expect(popup(page)).toHaveCount(0);
  await expect(page.locator('dialog[open]')).toHaveCount(0);
});

test('keyboard navigation, custom colors and global deletion keep the editor coherent',async({page})=>{
  await page.locator('[data-control="tags-quiet"]').click();
  await expect(popup(page).getByRole('textbox')).toBeFocused();
  await popup(page).getByRole('textbox').press('ArrowUp');
  await expect(popup(page).getByRole('checkbox',{name:'Design',exact:true})).toBeFocused();
  await popup(page).getByRole('button',{name:'Edit Reading',exact:true}).click();
  await popup(page).getByRole('textbox',{name:'Tag name',exact:true}).fill('待阅读');
  await popup(page).getByLabel('Tag color').fill('#805040');
  await expect(popup(page).getByRole('textbox',{name:'Tag name',exact:true})).toHaveValue('待阅读');
  await popup(page).getByRole('button',{name:'Rename',exact:true}).click();
  await expect(popup(page).getByRole('textbox')).toBeFocused();
  const tag=(await stored(page)).tags.find(tag=>tag.name==='待阅读');expect(tag.color).toBe('#805040');
  expect((await stored(page)).books.some(book=>book.tags.includes(tag.id))).toBe(true);
  await popup(page).getByRole('button',{name:'Edit 待阅读',exact:true}).click();
  await popup(page).getByRole('button',{name:'Delete tag',exact:true}).click();
  await popup(page).getByRole('button',{name:'Delete tag',exact:true}).click();
  await expect(popup(page).getByRole('textbox')).toBeFocused();
  const library=await stored(page);expect(library.tags.some(value=>value.id===tag.id)).toBe(false);expect(library.books.every(book=>!book.tags.includes(tag.id))).toBe(true);
  await page.locator('#library-title').click();
  await expect(popup(page)).toHaveCount(0);
});
