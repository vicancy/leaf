import { icon, escapeHtml as esc } from './icons.js';
import { findBookmarks } from '../bookmarks.js';
import { showLibraryImportReview } from './bookmark-import.js';
import { localBookmarkStore } from './bookmark-store.js';

export function createReaderBookmarks({adapter,container,button,getPage,getPageCount,goTo,show,prepare,toast}) {
  let bookId=null,items=[],ready=false,error='',query='',request=0,editing=null,saving=false;
  const store=adapter.bookmarkStore??localBookmarkStore(adapter);let unresolved=[],rendered=null;
  const dialog=document.createElement('dialog');dialog.id='bookmark-dialog';dialog.setAttribute('aria-labelledby','bookmark-heading');
  dialog.innerHTML=`<form id="bookmark-form"><h2 id="bookmark-heading">Bookmark</h2><p id="bookmark-page-label"></p><fieldset><label for="bookmark-title">Name</label><input id="bookmark-title" maxlength="200" autocomplete="off"><label for="bookmark-note">Note <span>(optional)</span></label><textarea id="bookmark-note" rows="4" maxlength="8000"></textarea></fieldset><p id="bookmark-error" role="alert"></p><div class="dialog-actions"><button id="bookmark-delete" type="button" class="quiet-button">Delete</button><button id="bookmark-cancel" type="button" class="quiet-button">Cancel</button><button id="bookmark-save" type="submit" class="primary-button">Save</button></div></form>`;
  document.body.append(dialog);const $=id=>dialog.querySelector('#'+id);
  const reload=document.createElement('button');reload.type='button';reload.className='quiet-button';reload.textContent='Reload saved value';reload.hidden=true;dialog.querySelector('.dialog-actions').prepend(reload);
  const reanchor=document.createElement('button');reanchor.type='button';reanchor.className='quiet-button';reanchor.textContent='Use current page';reanchor.hidden=true;dialog.querySelector('.dialog-actions').prepend(reanchor);
  // Shared text limits count Unicode scalar values in both clients and daemon.
  if(adapter.bookmarkStore){$('bookmark-title').removeAttribute('maxlength');$('bookmark-note').removeAttribute('maxlength');}
  function update(){
    const current=items.some(item=>item.page===getPage());
    button.disabled=!ready;button.setAttribute('aria-pressed',String(ready&&current));
    button.setAttribute('aria-label',current?'Edit page bookmark (Ctrl D)':'Bookmark this page (Ctrl D)');button.title=button.getAttribute('aria-label');
    if(container.querySelector('#bookmarks-root'))render();
  }
  function reset(){bookId=null;items=[];unresolved=[];ready=false;error='';query='';request++;container.querySelector('#bookmarks-root')?.remove();update();}
  async function load(id){
    if(id!==bookId){reset();bookId=id;}
    return refresh();
  }
  async function refresh(){
    const version=++request,id=bookId;error='';update();
    try{
      const values=await store.list(id),review=await store.review?.(id)??[];
      if(version!==request)return false;
      items=values;unresolved=review;ready=true;update();return true;
    }catch(failure){
      if(version!==request)return false;
      ready=false;error='Bookmarks could not be loaded. '+failure.message;update();return false;
    }
  }
  function fillEditor(page){
    const existing=items.find(item=>item.page===page);
    editing={page,title:existing?.title||`Page ${page}`,note:existing?.note||'',original:existing};
    reload.hidden=true;reanchor.hidden=!existing?.needsReview||!store.reanchor;
    $('bookmark-heading').textContent=existing?'Edit bookmark':'Add bookmark';$('bookmark-page-label').textContent=`Page ${page}`;
    $('bookmark-title').value=editing.title;$('bookmark-note').value=editing.note;$('bookmark-error').textContent='';$('bookmark-delete').hidden=!existing;
  }
  async function edit(page=getPage()){
    const document=bookId;
    const existing=items.find(item=>item.page===page);
    if(!ready||saving||page<1||(!existing&&page>getPageCount())||!await prepare()||document!==bookId||dialog.open)return;
    await show();fillEditor(page);
    dialog.showModal();$('bookmark-title').focus();$('bookmark-title').select();
  }
  async function persist(remove=false){
    if(!editing||saving)return;
    const id=bookId,page=editing.page;
    saving=true;$('bookmark-error').textContent='';dialog.querySelector('fieldset').disabled=true;
    for(const control of dialog.querySelectorAll('button'))control.disabled=true;
    try{
      await store.save(id,{existing:editing.original,page,title:$('bookmark-title').value,note:$('bookmark-note').value,remove});
      const next=await store.list(id);if(id===bookId){items=next;update();dialog.close();toast(remove?'Bookmark deleted.':'Bookmark saved.');}
    }catch(failure){$('bookmark-error').textContent='Could not save the bookmark. '+failure.message;reload.hidden=!['Conflict','NotFound','AlreadyExists'].includes(failure.code);}
    finally{saving=false;dialog.querySelector('fieldset').disabled=false;for(const control of dialog.querySelectorAll('button'))control.disabled=false;}
  }
  $('bookmark-form').onsubmit=event=>{event.preventDefault();void persist();};$('bookmark-delete').onclick=()=>void persist(true);
  $('bookmark-cancel').onclick=()=>dialog.close();dialog.oncancel=event=>{if(saving)event.preventDefault();};dialog.onclose=()=>{editing=null;button.focus({preventScroll:true});};
  reload.onclick=async()=>{
    if(!editing||saving)return;
    const draft=editing;saving=true;dialog.querySelector('fieldset').disabled=true;
    for(const control of dialog.querySelectorAll('button'))control.disabled=true;
    try{
      const loaded=await refresh();
      if(editing!==draft)return;
      if(loaded)fillEditor(draft.page);
      else $('bookmark-error').textContent=error||'Reload was interrupted. Your input is kept.';
    }finally{saving=false;dialog.querySelector('fieldset').disabled=false;for(const control of dialog.querySelectorAll('button'))control.disabled=false;}
  };
  reanchor.onclick=async()=>{if(!editing||saving)return;saving=true;try{const updated=await store.reanchor(bookId,editing.original,getPage());editing.original=updated;editing.page=updated.pageIndex+1;reanchor.hidden=true;$('bookmark-page-label').textContent=`Page ${editing.page}`;await load(bookId);toast('Bookmark moved. Your name and note input is kept.');}catch(failure){$('bookmark-error').textContent=failure.message;}finally{saving=false;}};
  store.subscribe?.(async failure=>{
    if(!bookId||saving)return;
    if(failure){ready=false;error='Bookmarks disconnected. Your input is kept. Use Retry to reconnect.';update();return;}
    const current=editing?.original;if(!await refresh())return;
    if(current&&items.find(x=>x.bookmarkId===current.bookmarkId)?.version!==current.version){$('bookmark-error').textContent='This bookmark changed in another reader. Your input has been kept.';reload.hidden=false;}
  });
  function render(){
    const root=container.querySelector('#bookmarks-root'),total=getPageCount();
    if(root&&rendered?.items===items&&rendered.unresolved===unresolved&&rendered.query===query&&rendered.ready===ready&&rendered.error===error&&rendered.total===total){
      for(const card of root.querySelectorAll('.bookmark-card')){if(Number(card.querySelector('[data-bookmark-page]').dataset.bookmarkPage)===getPage())card.setAttribute('aria-current','page');else card.removeAttribute('aria-current');}
      return;
    }
    if(!container.querySelector('#bookmarks-root')){
      container.innerHTML=`<div id="bookmarks-root"><div class="bookmarks-heading"><span id="bookmarks-count" role="status"></span><button id="add-bookmark" class="icon-button" aria-label="Bookmark current page" title="Bookmark current page">${icon('plus')}</button></div><input id="bookmarks-search" type="search" aria-label="Search bookmarks" placeholder="Search bookmarks…"><div id="bookmarks-list"></div><button id="bookmarks-import-review" class="quiet-button" hidden>Review imported data</button><p class="bookmarks-hint">Saved in your Leaf library.</p></div>`;
      container.querySelector('#bookmarks-import-review').onclick=()=>showLibraryImportReview(adapter.commands);
      container.querySelector('#bookmarks-search').value=query;
      container.querySelector('#bookmarks-search').oninput=event=>{query=event.target.value;render();};
      container.querySelector('#add-bookmark').onclick=()=>edit();
      container.querySelector('#bookmarks-list').onclick=event=>{
        const target=event.target.closest('button');if(!target)return;
        if(target.dataset.bookmarkEdit)edit(Number(target.dataset.bookmarkEdit));
        else if(target.dataset.bookmarkPage)void goTo(Number(target.dataset.bookmarkPage));
        else if(target.id==='bookmarks-retry')void refresh();
      };
    }
    const list=findBookmarks(items,query);
    container.querySelector('#add-bookmark').disabled=!ready;
    container.querySelector('#bookmarks-search').disabled=!ready;
    container.querySelector('#bookmarks-count').textContent=ready?`${list.length} ${list.length===1?'bookmark':'bookmarks'}`:'';
    container.querySelector('#bookmarks-list').innerHTML=(error?`<p class="bookmarks-error" role="alert">${esc(error)}</p><button id="bookmarks-retry" class="quiet-button">Retry</button>`:!ready?'<p class="bookmarks-hint">Loading bookmarks…</p>':list.length?list.map(item=>`<article class="bookmark-card" ${item.page===getPage()?'aria-current="page"':''}><button class="bookmark-jump" data-bookmark-page="${item.page}" ${item.page>total||item.needsReview?'disabled':''}><span class="bookmark-page">Page ${item.page}${item.needsReview?' · Needs review':item.page>total?' · unavailable':''}</span><strong>${esc(item.title)}</strong>${item.note?`<p>${esc(item.note)}</p>`:''}</button><button class="icon-button bookmark-edit" data-bookmark-edit="${item.page}" aria-label="Edit bookmark on page ${item.page}">${icon('more')}</button></article>`).join(''):`<div class="notes-empty"><h3>${items.length?'No matching bookmarks':'No bookmarks yet'}</h3><p>${items.length?'Try another search.':'Use the bookmark next to the page number, or press Ctrl D.'}</p></div>`);
    container.querySelector('#bookmarks-import-review').hidden=!store.bridge||!unresolved.length;
    rendered={items,unresolved,query,ready,error,total};
  }
  return {load,reset,render,update,edit,get dirty(){return saving||!!editing&&($('bookmark-title').value!==editing.title||$('bookmark-note').value!==editing.note);},get saving(){return saving;}};
}
