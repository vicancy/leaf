import { openDuplicateCleanup } from './duplicate-cleanup.js';
import { openSharedCopies } from './shared-copies.js';
import { escapeHtml as esc } from './icons.js';

function panel(title){
  if(document.querySelector('#library-maintenance'))return null;
  if(!document.querySelector('[data-maintenance-style]')){const style=document.createElement('link');style.rel='stylesheet';style.href=new URL('./library-maintenance.css',import.meta.url).href;style.dataset.maintenanceStyle='';document.head.append(style);}
  const dialog=document.createElement('dialog');dialog.id='library-maintenance';dialog.className='maintenance-dialog';dialog.setAttribute('aria-label',title);
  const opener=document.activeElement;
  dialog.innerHTML=`<div class="dialog-header"><h2>${esc(title)}</h2><button type="button" class="quiet-button" data-close>Close</button></div><div data-content></div><p class="form-error" role="alert" data-error hidden></p>`;
  document.body.append(dialog);dialog.showModal();dialog.onclose=()=>{dialog.remove();if(opener?.isConnected)opener.focus();};
  dialog.querySelector('[data-close]').onclick=()=>dialog.close();
  return {dialog,content:dialog.querySelector('[data-content]'),error:dialog.querySelector('[data-error]')};
}

export async function showIndexSettings(service){
  const view=panel('Library settings');if(!view)return;
  const {dialog,content,error}=view;let busy=false,state;
  function render(){
    const folders=(paths,excluded)=>`<div class="maintenance-section"><div class="maintenance-heading"><h3>${excluded?'Excluded folders':'Included folders'}</h3><button class="quiet-button" data-add="${excluded}">${excluded?'Exclude folder':'Add folder'}</button></div><ul class="maintenance-folders">${paths.map(path=>`<li><span>${esc(path)}</span><button class="quiet-button" data-remove="${esc(path)}" aria-label="Remove ${esc(path)}">Remove</button></li>`).join('')}</ul></div>`;
    content.innerHTML=`<label class="maintenance-toggle"><input type="checkbox" data-scope ${state.scope==='computer'?'checked':''}>All local drives</label>${folders(state.roots,false)}${folders(state.excluded,true)}<div class="maintenance-section"><h3>Fast file indexing</h3><p>Uses NTFS metadata. Your PDFs stay in place. Windows permission is needed once per app session.</p><p role="status">${state.running?'Updating file index…':state.connected?'Enabled for this session. Changes are picked up automatically.':'Not enabled for this session. Existing books remain available.'}</p>${state.error?`<p class="form-error">${esc(state.error)}</p>`:''}<button class="primary-button" data-index ${state.running?'disabled':''}>${state.connected?'Refresh index':'Enable fast indexing'}</button></div>`;
    if(service.reviewImports){
      const section=document.createElement('section');section.className='maintenance-section';
      section.innerHTML='<h3>Imported library data</h3><p class="maintenance-hint">Review saved information from earlier libraries and resolve any items that need attention.</p><div class="maintenance-actions"></div>';
      const review=document.createElement('button');review.textContent='Review library imports';review.className='quiet-button';review.onclick=()=>service.reviewImports();section.querySelector('.maintenance-actions').append(review);content.append(section);
    }
  }
  async function run(work){
    if(busy)return;busy=true;error.hidden=true;
    content.querySelectorAll('button,input').forEach(el=>el.disabled=true);
    try{state=await work();if(dialog.open)render();}
    catch(cause){error.textContent=cause.message;error.hidden=false;if(state&&dialog.open)render();else content.innerHTML='<button class="quiet-button" data-retry>Retry loading settings</button>';}
    finally{busy=false;}
  }
  content.onclick=event=>{
    const target=event.target.closest('button');if(!target)return;
    if(target.hasAttribute('data-retry'))run(()=>service.read());
    if(target.hasAttribute('data-add'))run(()=>service.addFolder(target.dataset.add==='true'));
    if(target.hasAttribute('data-remove'))run(()=>service.removeFolder(target.dataset.remove));
    if(target.hasAttribute('data-index')){target.textContent=state.connected?'Updating index…':'Waiting for Windows permission…';run(()=>state.connected?service.refresh():service.enable());}
  };
  content.onchange=event=>{if(event.target.matches('[data-scope]'))run(()=>service.scope(event.target.checked?'computer':'folders'));};
  content.textContent='Loading settings…';await run(()=>service.read());
}

export async function showDuplicateCleanup(service){return openDuplicateCleanup(service,panel,()=>openSharedCopies(service,panel));}
