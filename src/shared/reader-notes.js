import { icon, escapeHtml as esc } from './icons.js';
import { filterIdeas } from '../ideas.js';
import { isNote, noteLabel, noteAnchor, notePopupPosition, noteColors } from '../notes.js';
import { annotationMark } from './annotation-store.js';

export function createReaderNotes({getReader,container,shell,toast}) {
  const $=id=>document.getElementById(id);
  let active=null,selection=null,query='',scope='all',sort='page',opening=0,saveTimer,maxTimer,savePromise,leavePromise,composing=false,submitting=false,deleting=false;
  const composer=document.createElement('section');
  composer.id='note-composer';composer.className='reader-composer';composer.hidden=true;
  composer.setAttribute('role','dialog');composer.setAttribute('aria-label','Note');
  composer.innerHTML='<div class="composer-heading"><span id="note-source"></span><details id="note-menu"><summary class="icon-button" aria-label="Note options">'+icon('more')+'</summary><div class="note-menu-actions"><button id="note-discard">Cancel changes</button><button id="note-delete">Delete note</button></div></details><button id="note-close" class="icon-button" aria-label="Save and close note">'+icon('close')+'</button></div>'
    +'<blockquote id="note-excerpt" hidden></blockquote><img id="note-legacy-image" alt="Previously saved region" hidden>'
    +'<textarea id="note-text" rows="5" aria-label="Comment" placeholder="Enter your comment here…"></textarea>'
    +'<div id="note-colors" class="annotation-colors" role="group" aria-label="Note color">'+noteColors.map(([color,name])=>'<button class="annotation-swatch" style="--swatch:'+color+'" data-note-color="'+color+'" aria-label="'+name+'" title="'+name+'"></button>').join('')+'</div>'
    +'<dl class="note-properties"><dt>Created time</dt><dd><time id="note-created"></time></dd><dt>Updated time</dt><dd><time id="note-updated"></time></dd></dl>'
    +'<div class="composer-actions"><span id="note-feedback" role="status"></span><button id="note-add" class="icon-button" aria-label="Save note" title="Save note (Ctrl Enter)">'+icon('check')+'</button></div>';
  shell.append(composer);
  const reanchor=document.createElement('button');reanchor.textContent='Confirm position on current page';reanchor.hidden=true;composer.querySelector('.composer-actions').append(reanchor);
  reanchor.onclick=async()=>{if(!active)return;reanchor.disabled=true;try{const result=await getReader().sharedNotes.reanchor(active.id,getReader().reader.page-1);if(result)fill(annotationMark(result));else throw getReader().sharedNotes.errors.get(active.id);}catch(error){toast(error.message);}finally{reanchor.disabled=false;}};
  const action=document.createElement('button');action.id='selection-note';action.className='selection-note';action.hidden=true;action.innerHTML=icon('noteAdd')+'Add note';shell.append(action);
  action.onpointerdown=event=>event.preventDefault();
  action.onclick=()=>{const value=selection;if(value){compose(value);window.getSelection()?.removeAllRanges();}};
  function textChanged(){return !!active&&(getReader()?.sharedNotes?$('note-text').value:$('note-text').value.trim())!==(active.comment||'');}
  function showTimes(value){
    for(const field of ['created','updated']){
      const element=$('note-'+field),date=new Date(value[field]||NaN);
      const known=Number.isFinite(date.getTime());element.textContent=known?new Intl.DateTimeFormat('en',{dateStyle:'medium',timeStyle:'short'}).format(date):'Not available';
      if(known)element.dateTime=date.toISOString();else element.removeAttribute('datetime');
    }
  }
  function scheduleSave(){
    if(!getReader()?.sharedNotes||!active||active.error||composing||deleting||$('note-text').readOnly)return;
    clearTimeout(saveTimer);saveTimer=setTimeout(saveShared,250);maxTimer??=setTimeout(saveShared,300);
    $('note-feedback').textContent='Saving…';
  }
  function saveShared(retry=false){
    return savePromise??=performSave(retry).finally(()=>{savePromise=null;});
  }
  async function performSave(retry){
    clearTimeout(saveTimer);clearTimeout(maxTimer);maxTimer=null;
    const controller=getReader()?.sharedNotes,value=active;if(!controller||!value||composing||submitting||deleting||value.error&&!retry)return false;
    if(value.id&&!value.error&&!textChanged()&&value.color===value.savedColor)return true;
    const comment=$('note-text').value,color=value.color;submitting=true;$('note-feedback').textContent='Saving…';
    try{
      let result;
      if(retry&&value.error)result=await controller.retry(value.id,{comment,color});
      else if(!value.id){const added=controller.add({...value,comment});value.id=added.id;await controller.flush();result=controller.records.get(value.id);}
      else result=await controller.update(value.id,{comment,color},value.version);
      if(!result)throw controller.errors.get(value.id)||new Error('The Note was not saved.');
      if(active===value){value.error=null;value.version=result.version;value.comment=comment;value.savedColor=color;value.created=result.created;value.updated=result.updated;showTimes(value);if(!deleting)$('note-feedback').textContent='Saved in Leaf';getReader().previewNote(null);}
      return true;
    }catch(error){if(active===value){value.error=error;$('note-feedback').textContent=error.code==='Conflict'?'Changed elsewhere. Your input is kept.':error.message;$('note-add').hidden=false;$('note-add').title='Retry with current version';}return false;}
    finally{submitting=false;if(active===value&&!value.error&&(textChanged()||value.color!==value.savedColor))scheduleSave();}
  }
  function close(){
    clearTimeout(saveTimer);clearTimeout(maxTimer);maxTimer=null;
    active=null;opening++;composer.hidden=true;$('note-menu').open=false;
    const reader=getReader();if(reader){reader.activeNoteId=null;reader.previewNote(null);}
    renderIfMounted();
  }
  function commitPending(){
    if(deleting)return false;
    if(!active)return true;
    if(getReader()?.sharedNotes){if(composing||submitting||active.error)return false;if(!active.id||textChanged()||active.color!==active.savedColor){void saveShared();return false;}close();return true;}
    const reader=getReader(),comment=$('note-text').value.trim(),value=active;
    if(reader.saving&&(textChanged()||!value.id)){toast('Wait for the PDF to finish saving.');return false;}
    if(!value.id){close();if(comment)reader.add({...value,comment});}
    else {close();if(comment!==(value.comment||''))reader.updateIdea(value.id,{comment});}
    return true;
  }
  function leave(){
    return leavePromise??=saveAndClose().finally(()=>{leavePromise=null;});
  }
  async function saveAndClose(){
    if(!getReader()?.sharedNotes)return commitPending();
    const value=active;
    if(!value)return true;
    if(composing||deleting)return false;
    // A close request includes edits made while an earlier autosave is in flight.
    while(active===value){
      if(!await saveShared()){
        if(active===value)$('note-text').focus({preventScroll:true});
        return false;
      }
      if(active!==value)return false;
      if(!textChanged()&&value.color===value.savedColor){close();return true;}
    }
    return false;
  }
  function position(){
    const reader=getReader(),note=active||selection;if(!note||!reader?.reader)return;
    const view=reader.reader.views[note.page-1];if(!view?.viewport)return;
    const point=noteAnchor(note,view.viewport);if(!point)return;
    const page=view.element.getBoundingClientRect(),bounds=reader.container.getBoundingClientRect(),element=active?composer:action;
    const width=Math.min(active?350:132,Math.max(120,bounds.width-24));element.style.width=width+'px';
    element.style.maxHeight=Math.max(100,bounds.height-24)+'px';
    const coordinates=notePopupPosition({x:page.left+point[0],y:page.top+point[1]},bounds,width,element.offsetHeight);
    element.style.left=coordinates.left+'px';element.style.top=coordinates.top+'px';
  }
  function fill(value){
    active={...value,savedColor:value.color};composer.hidden=false;action.hidden=true;selection=null;
    reanchor.hidden=!getReader().sharedNotes||!value.needsReview||value.kind==='unsupported'||getReader().annotationsReadOnly;
    $('note-source').textContent=noteLabel(value)+' · Page '+value.page;
    showTimes(value);
    $('note-text').value=value.comment||'';$('note-text').readOnly=getReader().encrypted||getReader().annotationsReadOnly||value.type==='FreeText'||value.kind==='unsupported'||value.needsReview;
    $('note-excerpt').hidden=!value.text;$('note-excerpt').textContent=value.text||'';
    $('note-legacy-image').hidden=!value.screenshot;if(value.screenshot)$('note-legacy-image').src=value.screenshot;else $('note-legacy-image').removeAttribute('src');
    $('note-colors').hidden=$('note-text').readOnly||!!value.id&&!getReader().sharedNotes;$('note-delete').hidden=!value.id||value.existing||getReader().encrypted||getReader().annotationsReadOnly||value.kind==='unsupported';
    $('note-add').disabled=$('note-text').readOnly;$('note-feedback').textContent=$('note-text').readOnly?'Read-only note':'Ctrl Enter to save · Esc to cancel';
    composer.style.setProperty('--note-color',value.color||noteColors[0][0]);
    for(const swatch of composer.querySelectorAll('[data-note-color]'))swatch.setAttribute('aria-pressed',String(swatch.dataset.noteColor===value.color));
    const reader=getReader();reader.activeNoteId=value.id;reader.previewNote(value.id?null:value);
    position();$('note-text').focus({preventScroll:true});renderIfMounted();
    $('note-delete').disabled=false;
    if(getReader().sharedNotes){$('note-add').hidden=true;$('note-discard').textContent='Discard unsaved input';$('note-feedback').textContent=value.needsReview?'Needs review · earlier PDF version':value.kind==='unsupported'?'Read-only PDF object':'Saved in Leaf';if(!value.id)scheduleSave();}
  }
  async function compose(value){if(await leave())fill(value);}
  async function select(id){
    if(!await leave())return;
    const reader=getReader(),value=reader.ideas.find(note=>note.id===id);if(!value)return;
    const request=++opening;
    try{await reader.reader.goTo(value.page);if(request===opening)fill(value);}catch(error){toast(error.message);}
  }
  function showSelection(value){selection=value;if(active)value=null;action.hidden=!value;if(value)position();}
  function renderIfMounted(){if(container.querySelector('#notes-root'))render();}
  function render(){
    const reader=getReader();if(!reader)return;
    if(!container.querySelector('#notes-root')){
      container.innerHTML='<div id="notes-root"><div class="notes-heading"><span id="notes-count" role="status"></span></div>'
        +'<input id="notes-search" type="search" aria-label="Search notes" placeholder="Search notes…">'
        +'<div class="notes-filters"><select id="notes-scope" aria-label="Notes on page"><option value="all">All pages</option><option value="current">Current page</option></select><select id="notes-sort" aria-label="Sort notes"><option value="page">Page order</option><option value="newest">Newest first</option></select></div><div id="notes-list"></div></div>';
      $('notes-search').value=query;$('notes-scope').value=scope;$('notes-sort').value=sort;
      $('notes-search').oninput=()=>{query=$('notes-search').value;render();};
      $('notes-scope').onchange=()=>{scope=$('notes-scope').value;render();};$('notes-sort').onchange=()=>{sort=$('notes-sort').value;render();};
      $('notes-list').onclick=event=>{const button=event.target.closest('[data-note-id]');if(button)void select(button.dataset.noteId);};
    }
    const all=reader.sharedNotes?reader.ideas:reader.ideas.filter(isNote),list=filterIdeas(all,{query,page:scope==='current'?reader.reader.page:null,sort});
    $('notes-count').textContent=(list.length===all.length?all.length:list.length+' of '+all.length)+(all.length===1?' note':' notes');
    $('notes-list').innerHTML=list.length?list.map(note=>'<button class="note-card" data-note-id="'+esc(note.id)+'" aria-pressed="'+(active?.id===note.id)+'" style="--note-color:'+(/^#[0-9a-f]{6}$/i.test(note.color)?note.color:noteColors[0][0])+'"><span class="note-meta">Page '+note.page+' · '+noteLabel(note)+'</span>'+(note.text?'<blockquote>'+esc(note.text)+'</blockquote>':'')+'<p>'+esc(note.comment||'No comment')+'</p>'+(note.tags?.length?'<span class="note-tags">'+note.tags.map(esc).join(' · ')+'</span>':'')+'</button>').join(''):
      '<div class="notes-empty"><h3>'+(all.length?'No matching notes':'No notes yet')+'</h3><p>'+(all.length?'Try another search or page filter.':'Select text and choose Add note, or use Note to drag an area on the page.')+'</p></div>';
  }
  $('note-close').onclick=$('note-add').onclick=async event=>{
    if(getReader()?.sharedNotes){
      if(active?.error&&event.currentTarget.id==='note-add'&&!await saveShared(true))return;
      if(await leave())$('document-scroll').focus({preventScroll:true});return;
    }
    if(commitPending())$('document-scroll').focus({preventScroll:true});
  };
  $('note-discard').onclick=()=>{if(submitting||deleting)return;if(getReader()?.sharedNotes&&active?.id)getReader().sharedNotes.discard(active.id);close();$('document-scroll').focus({preventScroll:true});};
  $('note-delete').onclick=async()=>{
    const value=active,id=value?.id,reader=getReader(),controller=reader?.sharedNotes;
    if(!id||deleting)return;
    if(!controller){close();reader.remove(id);$('document-scroll').focus({preventScroll:true});return;}
    deleting=true;clearTimeout(saveTimer);clearTimeout(maxTimer);maxTimer=null;
    const readOnly=$('note-text').readOnly;$('note-text').readOnly=true;
    $('note-delete').disabled=true;$('note-menu').open=false;$('note-feedback').textContent='Deleting…';
    try{
      // Blur can already have started an autosave. Delete its accepted version.
      await controller.flush();
      const result=await reader.remove(id);
      if(!result){const error=controller.errors.get(id)||new Error('The note could not be deleted.');controller.discard(id);throw error;}
      if(active===value){close();$('document-scroll').focus({preventScroll:true});}
    }catch(error){if(active===value)$('note-feedback').textContent='Could not delete note. '+error.message;toast(error.message);}
    finally{deleting=false;$('note-delete').disabled=false;if(active===value)$('note-text').readOnly=readOnly;}
  };
  for(const swatch of composer.querySelectorAll('[data-note-color]'))swatch.onclick=()=>{
    if(!active||deleting||active.id&&!getReader().sharedNotes)return;active.color=swatch.dataset.noteColor;composer.style.setProperty('--note-color',active.color);
    for(const item of composer.querySelectorAll('[data-note-color]'))item.setAttribute('aria-pressed',String(item===swatch));getReader().previewNote(active);scheduleSave();
  };
  $('note-text').addEventListener('input',scheduleSave);
  $('note-text').addEventListener('compositionstart',()=>{composing=true;clearTimeout(saveTimer);clearTimeout(maxTimer);maxTimer=null;});
  $('note-text').addEventListener('compositionend',()=>{composing=false;scheduleSave();});
  $('note-text').addEventListener('blur',()=>{if(!composing)void saveShared();});
  composer.addEventListener('keydown',event=>{
    if(event.isComposing)return;
    if(event.key==='Escape'){event.preventDefault();event.stopPropagation();$('note-discard').click();}
    else if(event.key==='Enter'&&(event.ctrlKey||event.metaKey)){event.preventDefault();event.stopPropagation();$('note-add').click();}
  });
  document.addEventListener('pointerdown',event=>{
    if(!active||composer.contains(event.target)||event.target.closest('.note-pin,.note-card,#selection-note'))return;
    if(event.target.closest('#document-scroll'))void leave();
  });
  $('document-scroll').addEventListener('scroll',()=>{action.hidden=true;selection=null;position();},{passive:true});
  window.addEventListener('resize',position);new ResizeObserver(position).observe($('document-scroll'));
  return {render,select,compose,position,showSelection,canCompose:commitPending,commitPending,
    handleKey(event){if(event.key==='Escape'&&active){event.preventDefault();if(!deleting)close();}},
    get dirty(){return textChanged();},
    reset(){close();showSelection(null);query='';scope='all';sort='page';container.replaceChildren();},
    leave,
  };
}
