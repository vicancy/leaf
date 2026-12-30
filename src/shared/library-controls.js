import { icon, escapeHtml as esc } from './icons.js';
import { createShelf } from './library-model.js';
import { tagKey, tagInk, setBookTag, createTag, renameTag, colorTag, deleteTag, setBookShelf, moveBook, toggleFilter } from './library-management.js';

const statuses=[{id:'reading',name:'In progress'},{id:'unread',name:'Unread'},{id:'finished',name:'Finished'}];
const action=(name,id='')=>`data-action="${name}" data-id="${esc(id)}"`;
const smallButton=(name,id,label,glyph)=>`<button class="icon-button" ${action(name,id)} aria-label="${esc(label)}" title="${esc(label)}" data-focus="${name}-${esc(id)}">${icon(glyph)}</button>`;
export const tagStyle=tag=>`--tag-color:${tag.color};--tag-ink:${tagInk(tag.color)}`;

export function popoverPosition(anchor,width,height,viewportWidth,viewportHeight) {
  const gap=6,edge=8;
  const left=Math.max(edge,Math.min(anchor.left,viewportWidth-width-edge));
  const below=anchor.bottom+gap;
  const top=below+height<=viewportHeight-edge?below:Math.max(edge,Math.min(anchor.top-height-gap,viewportHeight-height-edge));
  return {left,top};
}

// One anchored editor is shared by book rows, reader tools and filter chips.
// It stays outside the book list so immediate saves can safely refresh results.
export function createLibraryControls({getLibrary,commit,getFilters,setFilters,getSourceShelf,onShelfCreated,onDiscovery,onRecycle,onOpenSaved}) {
  let root=null,options=null,query='',panel='tag',shelfMode='add',editing='',confirmDelete=false,lastRect;
  const library=()=>getLibrary();
  const book=()=>library().books.find(book=>book.id===options?.bookId);
  const trigger=()=>options?.anchorKey
    ? [...document.querySelectorAll('[data-control]')].find(el=>el.dataset.control===options.anchorKey)
    : options?.anchor?.isConnected?options.anchor:null;
  function position() {
    if(!root)return;
    const anchor=trigger();
    if(anchor){lastRect=anchor.getBoundingClientRect();anchor.setAttribute('aria-expanded','true');anchor.setAttribute('aria-controls','library-popover');}
    if(!lastRect)return;
    const rect=root.getBoundingClientRect(),point=popoverPosition(lastRect,rect.width,rect.height,window.innerWidth,window.innerHeight);
    root.style.left=point.left+'px';root.style.top=point.top+'px';
  }
  function close(restoreFocus=false) {
    if(!root||saving)return;
    const anchor=trigger();
    anchor?.setAttribute('aria-expanded','false');options.anchor?.setAttribute('aria-expanded','false');
    root.remove();root=null;
    document.removeEventListener('pointerdown',outside,true);
    document.removeEventListener('focusin',leave);
    window.removeEventListener('resize',position);
    document.removeEventListener('scroll',position,true);
    if(restoreFocus)(anchor||document.getElementById('library-content'))?.focus({preventScroll:true});
  }
  function outside(event){if(!root.contains(event.target)&&!trigger()?.contains(event.target))close();}
  function leave(event){if(root&&!root.contains(event.target)&&!trigger()?.contains(event.target))close();}
  function fail(error){const target=root?.querySelector('[role=alert]');if(target){target.hidden=false;target.textContent=error.message||'Could not save this change.';position();}}
  let saving=false;
  async function apply(next,after) {
    if(saving)return false;
    const focusKey=document.activeElement?.dataset.focus;
    saving=true;root?.setAttribute('aria-busy','true');root?.querySelectorAll('button,input').forEach(el=>el.disabled=true);
    try{await commit(next,library());after?.();if(root)render();return true;}catch(error){fail(error);return false;}
    finally{saving=false;root?.removeAttribute('aria-busy');root?.querySelectorAll('button,input').forEach(el=>el.disabled=false);if(root&&(!root.contains(document.activeElement)||document.activeElement.disabled)){const focus=[...root.querySelectorAll('[data-focus]')].find(el=>el.dataset.focus===focusKey);(focus||root.querySelector('input:not([type=color])')||root.querySelector('button'))?.focus({preventScroll:true});}}
  }
  function selected(kind,id) {
    if(options.filter)return getFilters().some(filter=>filter.kind===kind&&filter.value===id);
    const current=book();
    return kind==='tag'?current?.tags.includes(id):current?.shelves.includes(id);
  }
  async function choose(id) {
    if(options.filter){setFilters(toggleFilter(getFilters(),panel,id));render();return;}
    if(panel==='tag')await apply(setBookTag(library(),options.bookId,id,!selected('tag',id)));
    else if(shelfMode==='add')await apply(setBookShelf(library(),options.bookId,id,!selected('shelf',id)));
    else if(await apply(moveBook(library(),options.bookId,id,options.fromShelf)))close(true);
  }
  async function create() {
    const name=query.trim();if(!name)return;
    const id=crypto.randomUUID();let next;
    try {
      if(panel==='tag') {
        next=createTag(library(),name,id);
        if(options.bookId)next=setBookTag(next,options.bookId,id,true);
      } else {
        next={...library(),shelves:createShelf(library().shelves,name,id)};
        if(options.bookId)next=shelfMode==='move'?moveBook(next,options.bookId,id,options.fromShelf):setBookShelf(next,options.bookId,id,true);
      }
      if(await apply(next,()=>{query='';if(options.filter)setFilters([...getFilters(),{kind:panel,value:id}]);})) {
        if(options.createShelf){close();onShelfCreated(id);}
        else if(panel==='shelf'&&shelfMode==='move'&&!options.filter)close(true);
        else root?.querySelector('[data-search]')?.focus();
      }
    }catch(error){fail(error);}
  }
  function choices() {
    let entries=panel==='tag'?library().tags:panel==='shelf'?library().shelves:statuses;
    if(options.filter&&panel!=='status')entries=[{id:'',name:panel==='tag'?'Untagged':'No shelf'},...entries];
    const matching=entries.filter(entry=>tagKey(entry.name).includes(tagKey(query)));
    const canCreate=panel!=='status'&&query.trim()&&!entries.some(entry=>tagKey(entry.name)===tagKey(query));
    return `<div class="picker-choices">${matching.map(entry=>{
      const checked=selected(panel,entry.id),isMove=panel==='shelf'&&!options.filter&&shelfMode==='move';
      return `<div class="picker-row"><button class="picker-choice" ${action('choose',entry.id)} ${isMove?'':`role="checkbox" aria-checked="${!!checked}"`} data-focus="choose-${esc(entry.id)}">${panel==='tag'&&entry.color?`<span class="tag-dot" style="background:${entry.color}"></span>`:icon(panel==='shelf'?'shelf':panel==='tag'?'tag':'book')}<span>${esc(entry.name)}</span><span class="picker-check" aria-hidden="true">${checked?icon('check'):isMove?icon('arrow'):''}</span></button>${panel==='tag'&&entry.id?smallButton('edit-tag',entry.id,'Edit '+entry.name,'more'):''}</div>`;
    }).join('')}${canCreate?`<button class="picker-create" ${action('create')} data-focus="create">${icon('plus')}<span>Create “${esc(query.trim())}”</span></button>`:''}${!matching.length&&!canCreate?'<span class="picker-empty">No matches</span>':''}</div>`;
  }
  function editTagContent() {
    const tag=library().tags.find(tag=>tag.id===editing);if(!tag){editing='';return '';}
    return `<div class="picker-heading">${smallButton('back','','Back to tags','back')}<strong>Edit tag</strong>${smallButton('close','','Close','close')}</div><form data-rename><label class="sr-only" for="tag-name">Tag name</label><div class="picker-input-row"><input id="tag-name" data-focus="rename" value="${esc(tag.name)}" maxlength="120" required autocomplete="off"><button class="quiet-button" type="submit">Rename</button></div></form><div class="tag-color-row"><label for="tag-color">Color</label><input id="tag-color" type="color" value="${tag.color}" aria-label="Tag color" data-focus="color"></div>${confirmDelete?`<div class="delete-tag-confirm"><p>Delete “${esc(tag.name)}” from all books?</p><div><button class="quiet-button" ${action('cancel-delete')}>Cancel</button><button class="quiet-button danger-text" ${action('delete-tag')}>Delete tag</button></div></div>`:`<button class="picker-create danger-text" ${action('confirm-delete')}>${icon('trash')}Delete tag</button>`}`;
  }
  function render() {
    if(!root)return;
    const focused=root.contains(document.activeElement)?document.activeElement:null;
    const focusKey=focused?.dataset.focus,selection=focused?.selectionStart,selectionEnd=focused?.selectionEnd;
    const pendingName=root.querySelector('#tag-name')?.value;
    const scroll=root.querySelector('.picker-choices')?.scrollTop||0;
    const tabs=options.createShelf?[]:options.filter?[['tag','Tags'],['shelf','Shelves'],['status','Status']]:[['tag','Tags'],['shelf','Shelves']];
    const content=options.folder?`<div class="picker-heading"><strong>Folder</strong>${smallButton('close','','Close','close')}</div><p class="folder-menu-path">${esc(options.folder)}</p><button class="picker-create" ${action('ignore-folder')}>${icon('minus')}Ignore folder</button><p class="folder-menu-hint">Ignore only the PDFs currently in this folder and its subfolders. Future PDFs will still appear. Restore ignored PDFs from Ignored.</p>`:editing?editTagContent():`<div class="picker-heading">${options.createShelf?'<strong>New shelf</strong>':`<div class="picker-tabs" role="group" aria-label="${options.filter?'Filter by':'Book details'}">${tabs.map(([id,label])=>`<button ${action('panel',id)} aria-pressed="${panel===id}" data-focus="panel-${id}">${label}</button>`).join('')}</div>`}${smallButton('close','','Close','close')}</div>${panel==='shelf'&&!options.filter&&!options.createShelf?`<div class="shelf-mode" role="group" aria-label="Shelf action"><button ${action('mode','move')} aria-pressed="${shelfMode==='move'}" data-focus="mode-move">${options.fromShelf?'Move from shelf':'Replace shelves'}</button><button ${action('mode','add')} aria-pressed="${shelfMode==='add'}" data-focus="mode-add">Add / remove</button></div>${shelfMode==='move'?`<p class="shelf-action-hint">${options.fromShelf?`Move out of “${esc(library().shelves.find(shelf=>shelf.id===options.fromShelf)?.name||'this shelf')}” into the selected shelf. Other shelves are kept.`:`Replace current shelves${book()?.shelves.length?': '+book().shelves.map(id=>esc(library().shelves.find(shelf=>shelf.id===id)?.name||id)).join(', '):''} with the selected shelf.`}</p>`:''}`:''}${panel==='status'?'':`<label class="picker-search">${icon('search')}<input data-search data-focus="search" aria-label="${options.createShelf?'Shelf name':'Find or create '+(panel==='tag'?'tag':'shelf')}" placeholder="${options.createShelf?'Shelf name':'Find or create…'}" value="${esc(query)}" autocomplete="off" maxlength="120"></label>`}${options.createShelf?`<button class="picker-create" ${action('create')} data-focus="create">${icon('plus')}Create shelf</button>`:choices()}${options.bookId?`<div class="picker-book-state"><button ${action('finished')} role="checkbox" aria-checked="${!!book()?.finished}" data-focus="finished"><span class="picker-check">${book()?.finished?icon('check'):''}</span>Finished reading</button>${onDiscovery?`<button ${action(book()?.ignored?'restore-book':'ignore-book')} data-focus="ignore-book">${icon(book()?.ignored?'plus':'minus')}${book()?.ignored?'Restore to library':'Ignore PDF'}</button>`:''}</div>`:''}`;
    const recycle=options.bookActions&&onRecycle&&book()?`<button class="picker-create danger-text" ${action('recycle-book')} data-focus="recycle-book" title="Move ${esc(book().filename||book().title)} to the Windows Recycle Bin">${icon('trash')}Move to Recycle Bin</button>`:'';
    const saved=options.bookActions&&onOpenSaved&&book()?.sourceUrl?`<button class="picker-create" ${action('open-saved')}>${icon('book')}Open saved copy</button>`:'';
    root.innerHTML=content+saved+recycle+'<p class="picker-error" role="alert" hidden></p>';
    if(editing&&pendingName!==undefined)root.querySelector('#tag-name').value=pendingName;
    const list=root.querySelector('.picker-choices');if(list)list.scrollTop=scroll;
    position();
    if(focused){const next=[...root.querySelectorAll('[data-focus]')].find(el=>el.dataset.focus===focusKey);(next||root.querySelector('input:not([type=color])')||root.querySelector('button'))?.focus({preventScroll:true});if(next?.matches('input:not([type=color])')&&selection!==null)next.setSelectionRange(selection,selectionEnd);}
  }
  async function click(event) {
    const target=event.target.closest('[data-action]');if(!target||saving)return;
    event.preventDefault();
    const {action:command,id}=target.dataset;
    try {
      if(command==='close')close(true);
      else if(command==='open-saved'){const saved=book();close();await onOpenSaved(saved);}
      else if(command==='panel'){panel=id;query='';render();root.querySelector('[data-search]')?.focus();}
      else if(command==='mode'){shelfMode=id;render();}
      else if(command==='choose')await choose(id);
      else if(command==='create')await create();
      else if(command==='edit-tag'){editing=id;confirmDelete=false;render();root.querySelector('#tag-name').focus();}
      else if(command==='back'){editing='';confirmDelete=false;render();root.querySelector('[data-search]')?.focus();}
      else if(command==='confirm-delete'){confirmDelete=true;render();}
      else if(command==='cancel-delete'){confirmDelete=false;render();}
      else if(command==='delete-tag')apply(deleteTag(library(),editing),()=>{editing='';confirmDelete=false;});
      else if((command==='recycle-book'&&onRecycle&&options.bookActions)||(['ignore-folder','ignore-book','restore-book'].includes(command)&&onDiscovery)) {
        saving=true;root.setAttribute('aria-busy','true');root.querySelectorAll('button,input').forEach(el=>el.disabled=true);
        try {if(command==='recycle-book')await onRecycle(options.bookId);else await onDiscovery(command,options.folder?{folder:options.folder}:{id:options.bookId});saving=false;close(true);}
        finally {saving=false;root?.removeAttribute('aria-busy');root?.querySelectorAll('button,input').forEach(el=>el.disabled=false);}
      }
      else if(command==='finished')apply({...library(),books:library().books.map(value=>value.id===options.bookId?{...value,finished:!value.finished}:value)});
    }catch(error){fail(error);}
  }
  async function keydown(event) {
    event.stopPropagation();
    if(event.isComposing||saving)return;
    if(event.key==='Escape'){event.preventDefault();if(editing){editing='';confirmDelete=false;render();root.querySelector('[data-search]')?.focus();}else close(true);return;}
    if(event.key==='Enter'&&event.target.matches('[data-search]')) {
      event.preventDefault();
      if(options.createShelf){await create();return;}
      const entries=panel==='tag'?library().tags:library().shelves;
      const exact=entries.find(entry=>tagKey(entry.name)===tagKey(query));
      if(exact)await choose(exact.id);else await create();return;
    }
    if(['ArrowDown','ArrowUp'].includes(event.key)&&!editing) {
      const choices=[...root.querySelectorAll('.picker-choice,.picker-create')];if(!choices.length)return;
      event.preventDefault();const index=choices.indexOf(document.activeElement),step=event.key==='ArrowDown'?1:-1;
      choices[index<0?(step>0?0:choices.length-1):(index+step+choices.length)%choices.length].focus();
    }
  }
  function open(next) {
    if(saving)return;
    if(root&&trigger()===next.anchor){close(true);return;}
    close();options={...next,anchorKey:next.anchor.dataset.control,fromShelf:getSourceShelf()};
    panel=next.panel||'tag';query='';shelfMode='add';editing='';confirmDelete=false;lastRect=next.anchor.getBoundingClientRect();
    root=document.createElement('section');root.id='library-popover';root.className='library-popover';root.setAttribute('aria-label',next.filter?'Library filters':next.createShelf?'Create shelf':next.folder?'Folder options':`Manage ${book()?.title||'book'}`);
    document.body.append(root);render();
    root.addEventListener('click',click);root.addEventListener('keydown',keydown);
    root.addEventListener('input',event=>{if(event.target.matches('[data-search]')){query=event.target.value;if(!event.isComposing)render();}});
    root.addEventListener('compositionend',event=>{if(event.target.matches('[data-search]')){query=event.target.value;render();}});
    root.addEventListener('change',event=>{if(event.target.id==='tag-color')apply(colorTag(library(),editing,event.target.value));});
    root.addEventListener('submit',async event=>{event.preventDefault();try{await apply(renameTag(library(),editing,root.querySelector('#tag-name').value),()=>{editing='';query='';});root?.querySelector('[data-search]')?.focus();}catch(error){fail(error);}});
    (root.querySelector('[data-search]')||root.querySelector('.picker-choice,button'))?.focus();
    document.addEventListener('pointerdown',outside,true);document.addEventListener('focusin',leave);
    window.addEventListener('resize',position);document.addEventListener('scroll',position,true);
  }
  return {open,close,position,get isOpen(){return !!root;}};
}
