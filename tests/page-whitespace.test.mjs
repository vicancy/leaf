import test from 'node:test';
import assert from 'node:assert/strict';
import {createCanvas} from '@napi-rs/canvas';
import {pageWhitespace} from '../src/page-whitespace.js';

function page(background='#fff'){
  const canvas=createCanvas(400,500),context=canvas.getContext('2d');
  context.fillStyle=background;context.fillRect(0,0,400,500);
  return {canvas,context};
}
test('only blank top and bottom margins are trimmed, with space around content',()=>{
  const {canvas,context}=page();context.fillStyle='#333';context.fillRect(30,100,340,300);
  assert.deepEqual(pageWhitespace(canvas,500),{top:.184,bottom:.184});
  // A single pixel in the margin is enough to protect a footer or fine line.
  context.fillRect(399,490,1,1);
  const margins=pageWhitespace(canvas,500);assert.equal(margins.top,.184);assert.ok(Math.abs(margins.bottom-.002)<1e-8);
});
test('empty pages, uncertain scans and colored page backgrounds keep their full size',()=>{
  for(const color of ['#fff','#e0e0e0','#fff0e0'])assert.deepEqual(pageWhitespace(page(color).canvas,500),{top:0,bottom:0});
});
test('large white areas are bounded and cropping is independent of render density',()=>{
  const {canvas,context}=page();context.fillStyle='#333';context.fillRect(20,240,360,20);
  assert.deepEqual(pageWhitespace(canvas,500),{top:.25,bottom:.25});
  const high=createCanvas(800,1000);high.getContext('2d').drawImage(canvas,0,0,800,1000);
  assert.deepEqual(pageWhitespace(high,500),pageWhitespace(canvas,500));
});
