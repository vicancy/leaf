import test from 'node:test';
import assert from 'node:assert/strict';
import {SharedCommandClient} from '../src/shared/command-client.js';
const storage=()=>{const map=new Map();return{getItem:k=>map.get(k)??null,setItem:(k,v)=>map.set(k,v)};};
test('a recreated store resumes the saved identity and renews an expired identity only without uncertain writes',async()=>{
  const saved=storage();let registrations=0;
  const bridge={async call(method,p){
    if(method==='client.open'){
      if(p.token==='expired')throw Object.assign(new Error('Client expired'),{code:'Forbidden'});
      return {token:p.token||'client-'+(++registrations),writerEpoch:'epoch'};
    }
    throw Object.assign(new Error('Disconnected'),{code:'Disconnected'});
  }};
  const make=()=>new SharedCommandClient({bridge,storage:saved,key:'library',revision:()=> 'r'});
  const first=await make().connect();assert.equal((await make().connect()).token,first.token);assert.equal(registrations,1);
  saved.setItem('library','expired');assert.equal((await make().connect()).token,'client-2');
  const pending=make();await assert.rejects(pending.command('tag.create',{id:'tag',name:'Keep intent'}),e=>e.code==='Disconnected');
  saved.setItem('library','expired');await assert.rejects(pending.connect(),e=>e.code==='Forbidden');
  assert.equal(pending.pending.size,1);assert.equal(registrations,2);
});
