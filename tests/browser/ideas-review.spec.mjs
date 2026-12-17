import { test, expect } from '@playwright/test';
import * as lib from 'pdf-lib';
import { readFile } from 'node:fs/promises';
import { exportAnnotatedPdf, readPdfIdeas } from '../../src/pdf-annotations.js';

let source;
test.beforeAll(async()=>{
  const pdf=await lib.PDFDocument.create();pdf.addPage([400,500]);pdf.addPage([400,500]);
  source=Buffer.from(await exportAnnotatedPdf(await pdf.save(),[
    {id:'text',type:'highlight',page:1,quads:[[[40,400],[200,400],[40,380],[200,380]]],color:'#e89594',text:'原文：学习需要主动回忆。',comment:'联系到自己的学习习惯。'},
    {id:'area',type:'highlight',region:true,page:2,quads:[[[40,400],[200,400],[40,280],[200,280]]],color:'#89b6e4',comment:'图表中的结论'},
  ],lib));
});
test.beforeEach(async({page})=>{
  await page.addInitScript(()=>{delete window.showSaveFilePicker;});
  await page.goto('/');
  await expect(page.locator('#open-pdf')).toBeVisible();
  await page.locator('#file-picker').setInputFiles({name:'notes.pdf',mimeType:'application/pdf',buffer:source});
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready','true');
  await page.locator('#show-notes').click();
});
test('Notes overview keeps the PDF visible, edits anchored comments and saves Chinese excerpts',async({page})=>{
  await expect(page.locator('.note-card')).toHaveCount(2);
  await page.locator('.note-card').first().click();
  await expect(page.locator('#note-excerpt')).toHaveText('原文：学习需要主动回忆。');
  await page.locator('#note-text').fill('修改后的评论');
  await page.locator('#note-add').click();
  await page.locator('#undo-mark').click();
  await expect(page.locator('.note-card').first()).toContainText('联系到自己的学习习惯。');
  await page.locator('#redo-mark').click();
  const pending=page.waitForEvent('download');await page.locator('#export-pdf').click();
  const bytes=await readFile(await(await pending).path()),notes=readPdfIdeas(await lib.PDFDocument.load(bytes),lib);
  expect(notes).toHaveLength(2);expect(notes[0]).toMatchObject({text:'原文：学习需要主动回忆。',comment:'修改后的评论'});expect(notes[1]).toMatchObject({region:true,color:'#89b6e4'});
  await expect(page.locator('#document-scroll')).toBeVisible();
});
test('search and page filters keep the overview while comments open near their source',async({page})=>{
  await page.locator('#notes-search').fill('图表');await expect(page.locator('.note-card')).toHaveCount(1);
  await page.locator('.note-card').click();await expect(page.locator('#page-number')).toHaveValue('2');
  await expect(page.locator('#note-source')).toHaveText('Area · Page 2');
  await page.locator('#note-text').fill('取消修改');await page.keyboard.press('Escape');
  await expect(page.locator('.note-card')).toContainText('图表中的结论');
  await page.locator('#notes-search').fill('');await page.locator('#notes-scope').selectOption('current');await expect(page.locator('.note-card')).toHaveCount(1);
  await page.locator('#page-number').fill('1');await page.locator('#page-number').press('Enter');await page.locator('#document-scroll').click({position:{x:10,y:10}});
  await expect(page.locator('.note-card')).toContainText('联系到自己的学习习惯。');
});
