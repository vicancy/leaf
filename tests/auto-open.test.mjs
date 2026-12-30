import test from 'node:test';
import assert from 'node:assert/strict';
import {acceptsPdfStream,buildRedirectRules,sourceFromReaderUrl,validateSource,pdfFilename,nativeBypassRule,createAutoOpenController} from '../src/auto-open.js';
const viewer='chrome-extension://test-extension/index.html';

test('redirected sources preserve signed query strings, Unicode filenames and page fragments',()=>{
  for(const original of [
    'https://example.com/document?id=123&signature=a%2Fb%2Bc%3D&title=one+two#page=8',
    'file:///C:/Books/%E6%96%99%E7%90%86%20%231%25.pdf',
    'https://example.com/a.pdf?source=https%3A%2F%2Fother.test%2Fa%26b&x=%2523',
  ])assert.equal(sourceFromReaderUrl(`${viewer}?source=${original}`),original);
  assert.equal(sourceFromReaderUrl(viewer),null);
  assert.equal(pdfFilename('file:///C:/Books/%E6%96%99%E7%90%86%20%231%25.pdf'),'料理 #1%.pdf');
});

test('server filenames prefer UTF-8 and never supply a path',()=>{
  const source='https://example.com/abc.pdf';
  assert.equal(pdfFilename(source,`inline; filename="fallback.pdf"; filename*=UTF-8''%E6%8A%A5%E5%91%8A%201.pdf`),'报告 1.pdf');
  assert.equal(pdfFilename(source,'inline; filename="../Math; Lab.pdf"'),'Math; Lab.pdf');
  assert.equal(pdfFilename(source,"inline; filename*=UTF-8''%ZZ"),'abc.pdf');
});

test('unsupported schemes and credentials cannot be used as reader or fallback sources',()=>{
  for(const source of ['javascript:alert(1)','data:application/pdf,test','chrome://settings','https://user:password@example.com/a.pdf','blob:https://example.com/123']){
    assert.throws(()=>validateSource(source));
    assert.throws(()=>sourceFromReaderUrl(`${viewer}?source=${source}`));
  }
});

test('filename fallback matches PDF paths, not a .pdf mentioned in a normal query',()=>{
  const rules=buildRedirectRules(viewer,{autoOpenWeb:true,autoOpenLocal:true});
  const binary=rules.find(r=>r.condition.responseHeaders?.[0].values[0]==='application/octet-stream');
  const matches=url=>new RegExp(binary.condition.regexFilter,'i').test(url);
  assert.ok(matches('https://example.com/Book.PDF?token=abc'));
  assert.ok(!matches('https://example.com/view?file=book.pdf'));
  assert.ok(!matches('https://example.com/a.pdf.html'));
  assert.ok(!matches('https://example.com/a.pdf/more'));
  const local=rules.find(r=>r.id===1);
  assert.ok(new RegExp(local.condition.regexFilter,'i').test('file:///C:/Books/Book.PDF'));
  for(const rule of rules){assert.deepEqual(rule.condition.resourceTypes,['main_frame']);assert.ok(!new RegExp(rule.condition.regexFilter).test(`${viewer}?source=https://example.com/a.pdf`));}
});

test('native bypass matches only the exact source, including special URL characters',()=>{
  const rule=nativeBypassRule(10,7,'https://example.com/a+(1).pdf?sig=a.b%2B&x=1#page=2');
  const regex=new RegExp(rule.condition.regexFilter);
  assert.ok(regex.test('https://example.com/a+(1).pdf?sig=a.b%2B&x=1'));
  assert.ok(!regex.test('https://example.com/a+(1).pdf?sig=aXb%2B&x=1'));
  assert.ok(!regex.test('https://example.com/other.pdf'));
  assert.deepEqual(rule.condition.tabIds,[7]);
});

function browser(){
  const state={settings:{},web:false,file:false,dynamic:[],session:[],tabs:new Map(),failRules:false,failNavigate:false};
  const update=(which,{removeRuleIds=[],addRules=[]})=>{state[which]=state[which].filter(r=>!removeRuleIds.includes(r.id)).concat(addRules);};
  const api={runtime:{getURL:path=>`${viewer.slice(0,viewer.lastIndexOf('/')+1)}${path}`},
    storage:{local:{get:async defaults=>({...defaults,...state.settings}),set:async values=>Object.assign(state.settings,values)}},
    permissions:{contains:async({origins})=>origins[0].startsWith('file:')?state.file:state.web},
    extension:{isAllowedFileSchemeAccess:async()=>state.file},
    declarativeNetRequest:{updateDynamicRules:async change=>{if(state.failRules)throw new Error('rule rejected');update('dynamic',change);},updateSessionRules:async change=>update('session',change),getSessionRules:async({ruleIds})=>state.session.filter(r=>ruleIds.includes(r.id))},
    tabs:{create:async({url})=>{state.tabs.set(7,url);return {id:7};},update:async(id,{url})=>{if(state.failNavigate)throw new Error('navigation failed');assert.ok(state.session.some(r=>r.condition.tabIds.includes(id)));state.tabs.set(id,url);},remove:async id=>state.tabs.delete(id)},
  };
  return {state,api,controller:createAutoOpenController(api)};
}

test('stream handlers replace PDF redirects, respect opt-in per source, and honor native tabs',async()=>{
  const {state,api,controller}=browser();
  api.mimeHandler={async setMimeHandlerOptions(type,options){state.enabled=options.enabled;}};
  state.web=state.file=true;
  const web={originalUrl:'https://example.com/one.pdf',tabId:7};
  const local={originalUrl:'file:///C:/Books/one.pdf',tabId:7};
  await controller.configure();assert.equal(state.enabled,false);
  await controller.configure({autoOpenWeb:true});
  assert.equal(state.enabled,true);assert.deepEqual(state.dynamic.map(r=>r.id),[3]);
  assert.equal(await acceptsPdfStream(api,web),true);
  assert.equal(await acceptsPdfStream(api,local),false);
  assert.equal(await acceptsPdfStream(api,{...web,embedded:true}),false);
  await controller.openNative(web.originalUrl);
  assert.equal(await acceptsPdfStream(api,web),false);
  assert.equal(await acceptsPdfStream(api,{...web,tabId:8}),true);
  assert.equal(await acceptsPdfStream(api,{...web,originalUrl:'https://example.com/two.pdf'}),true);
  await controller.configure({autoOpenWeb:false,autoOpenLocal:true});
  assert.equal(state.enabled,true);assert.deepEqual(state.dynamic,[]);
  assert.equal(await acceptsPdfStream(api,local),true);
  assert.equal(await acceptsPdfStream(api,{...web,tabId:8}),false);
  state.file=false;
  assert.equal(await acceptsPdfStream(api,local),false);
  await controller.configure();assert.equal(state.enabled,false);
  state.failRules=true;
  await assert.rejects(controller.configure({autoOpenWeb:true}),/rule rejected/);
  assert.equal(state.enabled,false);
});

test('automatic opening stays opt-in, survives restart, and clears rules on disable or revocation',async()=>{
  const {state,controller}=browser();
  await controller.configure({autoOpenWeb:true});assert.equal(state.dynamic.length,0);
  state.web=true;await controller.configure({autoOpenWeb:true});assert.equal(state.dynamic.length,2);
  await controller.configure();assert.equal(state.dynamic.length,2);
  state.web=false;await controller.configure();assert.equal(state.dynamic.length,0);assert.equal(state.settings.autoOpenWeb,false);
  state.file=true;await controller.configure({autoOpenLocal:true});assert.equal(state.dynamic.length,1);
  await controller.configure({autoOpenLocal:false});assert.equal(state.dynamic.length,0);
});

test('rejected rules do not show the feature as enabled; subsequent changes recover',async()=>{
  const {state,controller}=browser();state.web=true;state.failRules=true;
  await assert.rejects(controller.configure({autoOpenWeb:true}),/rule rejected/);
  assert.equal((await controller.status()).autoOpenWeb,false);
  state.failRules=false;await controller.configure({autoOpenWeb:true});assert.equal(state.settings.autoOpenWeb,true);
});

test('native fallback installs a bypass before navigation, cleans up on close and on failure',async()=>{
  const {state,controller}=browser();
  await controller.openNative('https://example.com/a.pdf');assert.equal(state.tabs.get(7),'https://example.com/a.pdf');assert.equal(state.session.length,1);
  await controller.tabClosed(7);assert.equal(state.session.length,0);
  state.failNavigate=true;await assert.rejects(controller.openNative('https://example.com/b.pdf'),/navigation failed/);
  assert.equal(state.tabs.size,0);assert.equal(state.session.length,0);
});
