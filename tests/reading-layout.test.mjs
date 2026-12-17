import test from 'node:test';
import assert from 'node:assert/strict';
import { fitScale, clampPage, readingPercent, wheelPixels, wheelZoomScale, createPageTurnGesture } from '../src/reading-layout.js';

test('reading progress follows the current page and reaches 100 only on the last page',()=>{
  for(const [page,total,expected] of [[1,3,33],[2,3,67],[3,3,100],[1,1,100],[998,999,99],[999,999,100],[20,3,100],[-2,4,25],['bad',4,25],[1,0,0],[1,Infinity,0]]){
    assert.equal(readingPercent(page,total),expected);
  }
});

test('fit width fills wide and narrow viewports without the old zoom caps', () => {
  const page = { width: 600, height: 900 };
  assert.equal(fitScale('width', page, { width: 2400, height: 1000 }), 4);
  assert.equal(fitScale('width', page, { width: 120, height: 500 }), .2);
});

test('fit page keeps portrait, landscape and rotated pages inside both bounds', () => {
  for (const page of [{ width: 600, height: 900 }, { width: 900, height: 600 }]) {
    for (const available of [{ width: 1100, height: 650 }, { width: 320, height: 800 }]) {
      const scale = fitScale('page', page, available);
      assert.ok(page.width * scale <= available.width + .001);
      assert.ok(page.height * scale <= available.height + .001);
      assert.ok(Math.abs(page.width * scale - available.width) < .001 || Math.abs(page.height * scale - available.height) < .001);
    }
  }
  assert.equal(fitScale('custom', { width: 600, height: 900 }, { width: 400, height: 300 }, 2), 2);
});

test('page input and restored page numbers are finite whole pages within the document', () => {
  for (const [value, expected] of [[2.8, 2], ['3', 3], [0, 1], [-5, 1], [99, 4], [Infinity, 1], ['bad', 1]]) {
    assert.equal(clampPage(value, 4), expected);
  }
});

test('wheel zoom leaves fit width and retains its manual scale across viewport changes', () => {
  const page = { width:600, height:900 };
  const fit = fitScale('width', page, { width:1200, height:800 });
  const zoomed = wheelZoomScale(fit, -120);
  assert.ok(zoomed > fit);
  assert.ok(Math.abs(wheelZoomScale(zoomed,120)-fit)<.000001);
  for(const available of [{width:1200,height:800},{width:800,height:650},{width:1600,height:900}]){
    assert.equal(fitScale('custom',page,available,zoomed),zoomed);
  }
  assert.equal(wheelZoomScale(10,-120),10);
  assert.equal(wheelZoomScale(.1,120),.1);
  assert.ok(wheelZoomScale(15,120)<15);
  assert.equal(wheelZoomScale(15,-120),15);
});

test('single-page wheel scrolls tall pages first, then turns once per gesture', () => {
  const gesture = createPageTurnGesture();
  const position = { top: 0, height: 1800, viewport: 800, page: 2, total: 5 };
  assert.equal(gesture.consume(120, 0, position), 0);
  position.top = 1000;
  assert.equal(gesture.consume(120, 40, position), 1);
  for (const time of [70, 100, 200, 300]) assert.equal(gesture.consume(80, time, { ...position, height: 800, top: 0 }), 0);
  assert.equal(gesture.consume(120, 600, { ...position, height: 800, top: 0 }), 1);
  assert.equal(gesture.consume(-120, 640, { ...position, height: 800, top: 0 }), -1);
});

test('small trackpad deltas accumulate; first and last pages never turn out of bounds', () => {
  const gesture = createPageTurnGesture();
  const position = { top: 0, height: 700, viewport: 700, page: 1, total: 2 };
  assert.equal(gesture.consume(-120, 0, position), 0);
  assert.equal(gesture.consume(20, 20, position), 0);
  assert.equal(gesture.consume(20, 40, position), 0);
  assert.equal(gesture.consume(20, 60, position), 1);
  assert.equal(gesture.consume(120, 500, { ...position, page: 2 }), 0);
  assert.equal(wheelPixels({ deltaY: 3, deltaMode: 1 }, 700), 48);
  assert.equal(wheelPixels({ deltaY: 1, deltaMode: 2 }, 700), 700);
});
