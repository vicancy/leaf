import test from 'node:test';
import assert from 'node:assert/strict';
import {parsePrintPages,printPdf} from '../src/shared/pdf-print.js';

test('print ranges select unique pages in document order',()=>{
  assert.deepEqual(parsePrintPages(' 7, 2-4，1, 4 - 5 ',7),[1,2,3,4,5,7]);
  assert.deepEqual(parsePrintPages('1',1),[1]);
  for(const input of ['', '0', '1,', '2.5', '1-8', '-1', '2-1', '3-', '1, text', '1-999999999']){
    assert.equal(parsePrintPages(input,7),null,input);
  }
});

test('a PDF print restriction stops before preparing pages on either host',async()=>{
  for(const pdf of [{canPrint:false},{getPermissions:async()=>new Set([16])}]){
    await assert.rejects(printPdf({pdf,currentPage:1}),/does not allow printing/);
  }
});
