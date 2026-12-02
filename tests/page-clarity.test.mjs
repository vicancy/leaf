import test from 'node:test';
import assert from 'node:assert/strict';
import { canvasResolution, normalizeClarity, clarityFilter } from '../src/page-clarity.js';

test('ordinary displays use supersampling and high-DPI displays keep their native detail', () => {
  const page = {width:600,height:800};
  assert.equal(canvasResolution(page,1).width,1200);
  assert.equal(canvasResolution(page,1.25).width,1200);
  assert.equal(canvasResolution(page,3).width,1800);
  const fractional = {width:601.3,height:849.7};
  const result = canvasResolution(fractional,1.5);
  assert.ok(Math.abs(result.transform[0]*fractional.width-result.width)<.0001);
  assert.ok(Math.abs(result.transform[3]*fractional.height-result.height)<.0001);
});

test('large zooms and extreme scans stay within canvas area and dimension limits', () => {
  for(const page of [{width:4000,height:6000},{width:600,height:100000},{width:100000,height:200}]){
    const result = canvasResolution(page,4);
    assert.ok(result.width*result.height<=16000000);
    assert.ok(result.width<=16384&&result.height<=16384);
    assert.ok(result.width>0&&result.height>0);
  }
});

function transferGray(gray,settings) {
  const filter = clarityFilter(normalizeClarity(settings));
  return Math.max(0,Math.min(255,gray*filter.slope+255*filter.intercept));
}

test('white point clips brighter gray to white and preserves continuous shades below it', () => {
  const settings = {whitePoint:170};
  assert.equal(transferGray(0,settings),0);
  for(const gray of [170,190,255])assert.equal(transferGray(gray,settings),255);
  assert.equal(transferGray(85,settings),127.5);
  let previous = 0;
  for(let gray=1;gray<170;gray++){
    const value = transferGray(gray,settings);
    assert.ok(value>previous && value<255);
    previous=value;
  }
});

test('lowering the white point brightens gray without crushing faint light strokes', () => {
  for(const gray of [40,85,110,150,200]){
    assert.ok(transferGray(gray,{whitePoint:170})>transferGray(gray,{whitePoint:245}));
    assert.ok(transferGray(gray,{whitePoint:170})>=gray);
  }
  for(let gray=0;gray<=255;gray++)assert.equal(transferGray(gray,{whitePoint:255}),gray);
});

test('sharpening leaves uniform paper and uniform dark backgrounds unchanged', () => {
  const filter = clarityFilter(normalizeClarity({sharpness:100}));
  assert.ok(Math.abs(filter.kernel.split(' ').reduce((sum,n)=>sum+Number(n),0)-1)<.0001);
});

test('saved preferences are bounded and turning enhancement off preserves tuning', () => {
  const saved={version:2,enabled:false,whitePoint:170,textMode:'light',strokeWeight:35,sharpness:45};
  assert.deepEqual(normalizeClarity(JSON.parse(JSON.stringify(saved))),saved);
  assert.equal(normalizeClarity({whitePoint:1000}).whitePoint,255);
  assert.equal(normalizeClarity({whitePoint:0}).whitePoint,1);
  assert.equal(normalizeClarity({whitePoint:170.4}).whitePoint,170);
  assert.equal(transferGray(1,{whitePoint:0}),255);
  assert.equal(normalizeClarity({strokeWeight:-2}).strokeWeight,0);
  assert.equal(normalizeClarity({strokeWeight:100}).strokeWeight,60);
  assert.deepEqual(normalizeClarity({whitePoint:NaN,sharpness:Infinity,textMode:'invalid'}),normalizeClarity());
  assert.deepEqual(normalizeClarity(null),normalizeClarity('invalid'));
});

test('legacy preferences retain Original and stroke tuning without treating contrast as a white point', () => {
  const old={enabled:false,contrast:180,blackWeight:45,sharpness:10};
  const migrated=normalizeClarity(old);
  assert.equal(migrated.enabled,false);
  assert.equal(migrated.strokeWeight,45);
  assert.equal(migrated.sharpness,10);
  assert.equal(migrated.whitePoint,normalizeClarity().whitePoint);
  assert.equal(migrated.textMode,'auto');
  assert.equal(normalizeClarity({...old,whitePoint:170,strokeWeight:0,textMode:'light'}).strokeWeight,0);
  assert.equal(Object.hasOwn(old,'strokeWeight'),false);
});

test('Auto is the default and upgrades either old whole-page mode without losing tuning', () => {
  assert.equal(normalizeClarity().textMode,'auto');
  for(const textMode of ['dark','light']){
    const old={enabled:false,whitePoint:170,textMode,strokeWeight:35,sharpness:10};
    const migrated=normalizeClarity(old);
    assert.equal(migrated.textMode,'auto');
    assert.equal(migrated.enabled,false);
    assert.equal(migrated.whitePoint,170);
    assert.equal(migrated.strokeWeight,35);
    assert.equal(migrated.sharpness,10);
    assert.deepEqual(normalizeClarity(JSON.parse(JSON.stringify(migrated))),migrated);
    const override={...migrated,enabled:true,textMode};
    assert.deepEqual(normalizeClarity(JSON.parse(JSON.stringify(override))),override);
  }
});
