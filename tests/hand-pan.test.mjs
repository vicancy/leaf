import test from 'node:test';
import assert from 'node:assert/strict';
import { PanGesture } from '../src/hand-pan.js';
const point=(clientX,clientY,pointerId=1)=>({clientX,clientY,pointerId});

test('dragging moves the page with the pointer on both axes',()=>{
  const pan=new PanGesture();pan.start(point(500,400));
  assert.deepEqual(pan.move(point(420,350)),{left:80,top:50});
  assert.deepEqual(pan.move(point(450,390)),{left:-30,top:-40});
});

test('reversing a drag at a scroll edge responds immediately',()=>{
  const pan=new PanGesture();pan.start(point(100,100));let scroll=0;
  scroll=Math.max(0,scroll+pan.move(point(200,100)).left);assert.equal(scroll,0);
  scroll=Math.max(0,scroll+pan.move(point(190,100)).left);assert.equal(scroll,10);
});

test('other pointers cannot take over and release or cancellation ends the drag',()=>{
  const pan=new PanGesture();pan.start(point(100,100));
  assert.equal(pan.start(point(50,50,2)),false);
  assert.equal(pan.move(point(200,200,2)),null);assert.equal(pan.end(2),false);
  assert.ok(pan.active);assert.equal(pan.end(1),true);assert.equal(pan.active,false);
  assert.equal(pan.move(point(300,300)),null);
  assert.equal(pan.start(point(400,400,3)),true);
  assert.deepEqual(pan.move(point(380,380,3)),{left:20,top:20});
});
