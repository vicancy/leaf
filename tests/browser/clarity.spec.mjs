import { test, expect } from '@playwright/test';
import { PDFDocument } from 'pdf-lib';
import { createCanvas } from '@napi-rs/canvas';

let source;
test.beforeAll(async () => {
  const canvas = createCanvas(600, 800), context = canvas.getContext('2d');
  context.fillStyle = '#b4b4b4'; context.fillRect(0, 0, 600, 800);
  context.fillStyle = '#fff'; context.fillRect(40, 60, 220, 100);
  context.fillStyle = '#646464'; context.fillRect(120, 75, 2, 70);
  context.fillStyle = '#000'; context.fillRect(340, 60, 220, 100);
  context.fillStyle = '#969696'; context.fillRect(420, 75, 2, 70);
  const pdf = await PDFDocument.create(), image = await pdf.embedPng(canvas.toBuffer('image/png'));
  for (let i = 0; i < 6; i++) pdf.addPage([600, 800]).drawImage(image, {x:0, y:0, width:600, height:800});
  source = Buffer.from(await pdf.save());
});

test.beforeEach(async ({page}) => {
  await page.goto('/');
  await expect(page.locator('#open-pdf')).toBeVisible();
  await page.locator('#file-picker').setInputFiles({name:'clarity-fixture.pdf', mimeType:'application/pdf', buffer:source});
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready', 'true');
});

const canvas = (page, number=1) => page.locator(`[data-page="${number}"]>canvas`);
const gray = (page, x, y, number=1) => canvas(page, number).evaluate((element, {x,y}) =>
  element.getContext('2d').getImageData(Math.floor(x*element.width/600), Math.floor(y*element.height/800), 1, 1).data[0], {x,y});
async function slider(page, id, value) {
  await page.locator(id).evaluate((element, value) => {
    element.value = value; element.dispatchEvent(new Event('input', {bubbles:true}));
  }, String(value));
}
// Compare neighboring pixels at the actual canvas density. A fixed half-PDF-
// pixel sample can miss the expanded edge when the reading width changes.
const strokeBand=(page,x)=>canvas(page).evaluate((element,x)=>{
  const scale=element.width/600,left=Math.floor((x-3)*scale),width=Math.ceil(8*scale);
  const data=element.getContext('2d').getImageData(left,Math.floor(100*element.height/800),width,1).data;
  return Array.from({length:width},(_,i)=>data[i*4]);
},x);

test('enhancement is baked into pixels, supports both stroke colors, and Original is lossless', async ({page}) => {
  expect(await gray(page, 20, 20)).toBeCloseTo(187, 0);
  // Scrolling must display an ordinary bitmap, without a live whole-page filter.
  expect(await canvas(page).evaluate(element => getComputedStyle(element).filter)).toBe('none');
  await page.locator('#reading-options > summary').click();await page.locator('#clarity-button').click();
  await slider(page, '#clarity-white-point', 255);
  await slider(page, '#clarity-sharpness', 0);
  await slider(page, '#clarity-weight', 0);
  const darkBefore=await strokeBand(page,120),lightBefore=await strokeBand(page,420);
  await slider(page, '#clarity-weight', 60);
  expect((await strokeBand(page,120)).some((value,i)=>value<darkBefore[i]-5)).toBe(true);
  expect((await strokeBand(page,420)).some((value,i)=>value>lightBefore[i]+5)).toBe(true);
  expect(await gray(page, 120.5, 100)).toBeLessThanOrEqual(101);
  expect(await gray(page, 420.5, 100)).toBeGreaterThanOrEqual(149);
  await slider(page, '#clarity-white-point', 170);
  expect(await gray(page, 20, 20)).toBe(255);
  await page.locator('#clarity-original').click();
  expect(await gray(page, 20, 20)).toBe(180);
  expect(await gray(page, 80, 100)).toBe(255);
  expect(await gray(page, 380, 100)).toBe(0);
  await page.locator('#clarity-reset').click();
  expect(await gray(page, 20, 20)).toBeCloseTo(187, 0);
});

test('enhanced pages scroll, zoom, pan, release and render again with current settings', async ({page}) => {
  const area = page.locator('#document-scroll'), box = await area.boundingBox();
  await page.mouse.move(box.x+400, box.y+300);
  await page.mouse.wheel(0, 300);
  await expect.poll(() => area.evaluate(e => e.scrollTop)).toBeGreaterThan(100);
  const width = await canvas(page).evaluate(e => e.width);
  await page.keyboard.down('Control'); await page.mouse.wheel(0, -240); await page.keyboard.up('Control');
  await expect(page.locator('#zoom-select option:checked')).toContainText('%');
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready', 'true');
  expect(await canvas(page).evaluate(e => e.width)).toBeGreaterThan(width);
  expect(await gray(page, 20, 20)).toBeCloseTo(187, 0);
  await page.keyboard.press('g');
  const start = await area.evaluate(e => ({left:e.scrollLeft, top:e.scrollTop}));
  await page.mouse.move(box.x+650, box.y+400); await page.mouse.down();
  await page.mouse.move(box.x+500, box.y+300, {steps:5}); await page.mouse.up();
  const end = await area.evaluate(e => ({left:e.scrollLeft, top:e.scrollTop}));
  expect(end.left-start.left).toBeGreaterThan(100); expect(end.top-start.top).toBeGreaterThan(80);
  await page.keyboard.press('Escape');
  await expect(area).toHaveAttribute('data-tool', 'select');
  await area.evaluate(e => e.scrollTop = e.scrollHeight);
  await expect(page.locator('.pdf-page[data-page="6"]')).toHaveAttribute('data-ready', 'true');
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready', 'false');
  expect(await canvas(page).evaluate(e => e.width)).toBe(0);
  await page.locator('#reading-options > summary').click();await page.locator('#clarity-button').click();
  await page.locator('#clarity-original').click();
  expect(await gray(page, 20, 20, 6)).toBe(180);
  await page.keyboard.press('Escape');
  await area.evaluate(e => {e.scrollTop = 0; e.scrollLeft = 0;});
  await expect(page.locator('.pdf-page[data-page="1"]')).toHaveAttribute('data-ready', 'true');
  expect(await gray(page, 20, 20)).toBe(180);
});
