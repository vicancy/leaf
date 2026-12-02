import test from 'node:test';
import assert from 'node:assert/strict';
import {SharedReadingState} from '../src/shared/library-store.js';
import {SharedLibraryAdapter} from '../src/extension/shared-library.js';

const deferred=()=>{let resolve;const promise=new Promise(r=>resolve=r);return {promise,resolve};};
const clock={setTimeout:()=>1,clearTimeout(){}};

test('refocusing while the blur save is pending keeps saving with the new lease',async()=>{
  const saving=deferred(),resume=deferred(),timers=new Map();
  let focused=true,serverLease,leaseNumber=0,hold=false,timerNumber=0,savedPage=0;
  const clock={setTimeout(fn,ms){timers.set(++timerNumber,{fn,ms});return timerNumber;},clearTimeout(id){timers.delete(id);}};
  const bridge={async call(method,p){
    if(method==='reading.activate'){serverLease='lease-'+(++leaseNumber);return {leaseId:serverLease,pageIndex:savedPage};}
    if(method==='reading.update'){
      if(hold){hold=false;saving.resolve();await resume.promise;}
      const accepted=p.leaseId===serverLease;if(accepted)savedPage=p.pageIndex;return {accepted};
    }
    if(method==='reading.release'&&p.leaseId===serverLease)serverLease=null;
  }};
  const reading=new SharedReadingState(bridge,{focused:()=>focused,clock}),book={id:'A',page:1};
  await reading.open(book,'revision-A');book.page=2;hold=true;focused=false;
  const blur=reading.blur();await saving.promise;
  focused=true;const focus=reading.activate();book.page=3;await reading.update(book);
  const pending=[...timers.values()].find(x=>x.ms===250);assert.ok(pending);pending.fn();
  resume.resolve();await Promise.all([blur,focus]);await reading.queue;
  await reading.flush();assert.equal(savedPage,2);
  book.page=7;await reading.update(book);await reading.flush();assert.equal(savedPage,6);
  await reading.close();assert.equal(serverLease,null);
});

test('overlapping closes finish before a new reading lease can be activated',async()=>{
  const releasing=deferred(),release=deferred(),positions=[];
  const bridge={async call(method,p){
    if(method==='reading.activate')return {leaseId:'lease-'+p.documentId,pageIndex:0};
    if(method==='reading.update'){positions.push([p.documentId,p.pageIndex]);return {accepted:true};}
    if(method==='reading.release'&&p.documentId==='A'){releasing.resolve();await release.promise;}
  }};
  const reading=new SharedReadingState(bridge,{focused:()=>true,clock});
  await reading.open({id:'A',page:2},'revision-A');
  const first=reading.close();await releasing.promise;
  const second=reading.close();assert.equal(first,second);
  const next=reading.open({id:'B',page:1},'revision-B');
  release.resolve();await Promise.all([first,second,next]);
  assert.equal(reading.book.id,'B');assert.equal(reading.lease,'lease-B');
  await reading.update({id:'B',page:4});await reading.flush();
  assert.deepEqual(positions.at(-1),['B',3]);await reading.close();
});

test('returning to the library while opening another PDF only closes the captured content session',async()=>{
  const releasing=deferred(),release=deferred(),closed=[],opened=[],positions=[];
  const bytes=new Uint8Array([1,2,3]),sha256=Buffer.from(await crypto.subtle.digest('SHA-256',bytes)).toString('hex').toUpperCase();
  const bridge={async call(method,p){
    if(method==='reading.activate')return {leaseId:'lease-'+p.documentId,pageIndex:0};
    if(method==='reading.update'){positions.push([p.documentId,p.pageIndex]);return {accepted:true};}
    if(method==='reading.release'&&p.documentId==='A'){releasing.resolve();await release.promise;return true;}
    if(method==='reading.release')return true;
    if(method==='session.close'){closed.push(p.sessionId);return true;}
    if(method==='document.open'){opened.push(p.documentId);return {sessionId:p.documentId,revision:{revisionId:'revision-'+p.documentId,byteLength:bytes.length,sha256}};}
    if(method==='document.read')return {revisionId:p.revisionId,offset:p.offset,data:Buffer.from(bytes).toString('base64'),sha256};
    if(method==='stream.ack')return true;
    throw new Error('Unexpected request: '+method);
  }};
  const reading=new SharedReadingState(bridge,{focused:()=>true,clock});
  const adapter=Object.assign(Object.create(SharedLibraryAdapter.prototype),{bridge,reading,revisions:new Map(),session:'A'});
  await reading.open({id:'A',page:1},'revision-A');
  const leaving=adapter.endReading();await releasing.promise;
  const cleanup=adapter.endReading(),next=adapter.open({id:'B',page:1});
  assert.equal(cleanup,leaving);assert.deepEqual(opened,[]);
  release.resolve();assert.deepEqual(await next,bytes);await Promise.all([leaving,cleanup]);
  assert.deepEqual(closed,['A']);assert.equal(adapter.session,'B');assert.equal(reading.book.id,'B');
  await adapter.progress({id:'B',page:7});await reading.flush();assert.deepEqual(positions.at(-1),['B',6]);
  await adapter.endReading();assert.deepEqual(closed,['A','B']);
});

test('a failed close releases its captured session and does not poison a later close',async()=>{
  let reject=true;const closed=[];
  const adapter=Object.assign(Object.create(SharedLibraryAdapter.prototype),{session:'A',reading:{async close(){if(reject)throw new Error('Connection lost');}},bridge:{async call(method,p){closed.push(p.sessionId);}}});
  await assert.rejects(adapter.endReading(),/Connection lost/);assert.deepEqual(closed,['A']);
  reject=false;adapter.session='B';await adapter.endReading();assert.deepEqual(closed,['A','B']);
});
