import { SharedNotesController } from './annotation-store.js';
import { icon, escapeHtml as esc } from './icons.js';
import { filterBooks, readingStatus } from './library-model.js';
import { readViewPreferences, saveViewPreferences, clearLibraryFilters, emptyLibraryView, bookDetail } from './library-view.js';
import { createLibraryControls, tagStyle } from './library-controls.js';
import { setBookTag, toggleFilter, commitLibraryUpdate } from './library-management.js';
import { buildFolderTree, folderExpanded } from './library-folders.js';
import { createLibraryCovers } from './library-covers.js';
import { updateBookRows } from './library-rows.js';
import { createReaderNotes } from './reader-notes.js';
import { createReaderSearch } from './reader-search.js';
import { createReaderBookmarks } from './reader-bookmarks.js';
import { clarityMarkup } from './reader-clarity.js';
import { initializePageClarity } from '../page-clarity.js';
import { attachSidebarResize } from './sidebar-resize.js';
import { initializeReaderToolbar } from './reader-toolbar.js';
import { readingPercent } from '../reading-layout.js';
import { printPdf } from './pdf-print.js';
import { pdfTitle } from './pdf-title.js';

export async function mountWorkspace(adapter) {
if(await adapter.init?.()===false)return;
const $=id=>document.getElementById(id);
const state={...readViewPreferences(localStorage,matchMedia('(max-width:760px)').matches),view:'library',scope:'all',folder:'',shelf:'',status:'all',query:'',filters:[],book:null,busy:false,readerPanel:'pages',libraryScroll:0};
if(adapter.developmentState?.library)Object.assign(state,adapter.developmentState.library);
const button=(id,name,label,extra='')=>`<button id="${id}" class="icon-button" title="${label}" aria-label="${label}" ${extra}>${icon(name)}</button>`;
let reader;
let pickerPending=false;
const pendingFavorites=new Set();
let emptyAction='open';
const annotationTools=[['select','cursor','Select text (V)'],['hand','hand','Hand (G)'],['highlight','highlight','Highlight (H)'],['underline','underline','Underline (U)'],['ink','pen','Pen (P)'],['note','noteAdd','Add note (N)']];
function savePreferences(){try{saveViewPreferences(localStorage,state);}catch{toast('View preferences could not be saved in this browser.');}}
let toastTimer;
function toast(message) {$('toast').textContent=message;$('toast').hidden=false;clearTimeout(toastTimer);toastTimer=setTimeout(()=>$('toast').hidden=true,6500);}
function save() {Promise.resolve().then(()=>adapter.progress?adapter.progress(state.book):adapter.save()).catch(error=>toast(error.message||'Your latest changes could not be saved.'));}

$('app').innerHTML=`
<link rel="stylesheet" href="shared/reader-tools.css">
<link rel="stylesheet" href="shared/print.css">
<div id="library-shell" class="library-shell">
  <header class="library-topbar"><a class="brand" href="${adapter.homeUrl||'index.html'}" aria-label="Leaf library"><img src="shared/leaf.svg" alt="" width="30" height="30"><span>Leaf<span class="brand-period">.</span></span></a>${button('toggle-library-sidebar','sidebar','Toggle library sidebar','aria-controls="library-sidebar" aria-expanded="true"')}
    <div class="search-field">${icon('search')}<input id="library-search" type="search" aria-label="Search library" placeholder="Search books, folders, tags…" autocomplete="off"><kbd>Ctrl K</kbd></div>
    <button id="open-pdf" class="primary-button">${icon('plus')}<span>Open PDF</span></button></header>
  <aside id="library-sidebar" class="library-sidebar" aria-label="Library navigation">
    <nav id="main-nav" aria-label="Library"></nav>
    <div class="sidebar-scroll"><section><div class="section-caption">Folders</div><nav id="folder-nav" aria-label="Folders"></nav></section>
    <section><div class="section-caption"><span>Shelves</span>${button('add-shelf','plus','Create a shelf')}</div><nav id="shelf-nav" aria-label="Shelves"></nav></section></div>
    <div class="sidebar-foot">${adapter.capabilities?.duplicateCleanup?'<button id="find-duplicates" class="quiet-button">Find duplicates</button>':''}${adapter.previewLabel?'<span class="preview-label" tabindex="0" title="Sample books and opened PDFs. This preview stores your library in this browser.">Preview</span>':'<button id="host-settings" class="quiet-button">Settings</button><span id="host-status" role="status"></span>'}</div>
    <div id="library-sidebar-resizer" class="sidebar-resizer" role="separator" tabindex="0" aria-label="Resize library sidebar" aria-orientation="vertical" aria-controls="library-sidebar" title="Drag to resize · Double-click to reset · Arrow keys to adjust"></div>
  </aside>
  <main class="library-main">
    <div id="library-content" class="library-content" tabindex="-1">
      <div class="library-heading"><div><div id="library-eyebrow" class="eyebrow" hidden></div><div class="library-title-line"><h1 id="library-title">All documents</h1><span id="result-count" role="status"></span></div></div><button id="mark-all-seen" class="quiet-button" hidden>Mark all as seen</button><button id="reset-search" class="quiet-button" hidden>Clear filters</button></div>
      <div class="library-controls"><div class="filter-bar"><button id="add-filter" class="quiet-button" data-control="filter" aria-expanded="false">${icon('filter')}Filter ${icon('plus')}</button><div id="active-filters" class="active-filters" aria-label="Active filters"></div></div>
      <div class="list-options"><select id="sort-books" aria-label="Sort documents"><option value="recent">Last opened</option><option value="title">Title A–Z</option><option value="added">Date added</option></select><span class="divider"></span>${button('list-view','list','List view','aria-pressed="true"')}${button('grid-view','grid','Grid view','aria-pressed="false"')}</div></div>
      <section id="ignored-folders" aria-label="Ignored folders" hidden></section>
      <div id="list-header" class="list-header"><span>Document</span><span>Shelf</span><span>Reading</span><span></span></div>
      <div id="book-list" class="book-list"></div>
      <div class="library-pagination"><button id="previous-books" class="quiet-button" hidden>Previous</button><span id="page-range"></span><button id="load-more" class="quiet-button" hidden>Next</button></div><p id="library-error" role="alert" hidden></p><button id="retry-library" class="quiet-button" hidden>Retry refresh</button>
      <div id="empty-library" class="empty-state" hidden>${icon('search')}<h2 id="empty-heading"></h2><button id="clear-filters" class="quiet-button"></button></div>
    </div>
  </main>
</div>
<section id="reading-shell" class="reading-shell" aria-label="PDF reader" hidden>
  <header id="reader-toolbar" class="reader-toolbar">
    <div class="reader-navigation">
    ${button('back-library','back','Back to library')}${button('toggle-reader-sidebar','sidebar','Toggle reading sidebar','aria-controls="reader-sidebar" aria-expanded="false"')}
    <span class="reader-title" id="reader-title"></span><span class="divider"></span>
    <div class="page-controls">${button('previous-page','left','Previous page')}<input id="page-number" type="number" min="1" value="1" aria-label="Page number"><span id="page-total">/ 2</span>${button('next-page','right','Next page')}</div>
    <div id="reading-progress" class="reading-progress" role="progressbar" aria-label="Reading progress" aria-valuemin="0" aria-valuemax="100" aria-valuenow="0"><span class="reading-progress-track" aria-hidden="true"><span id="reading-progress-fill"></span></span><span id="reading-progress-label" aria-hidden="true">0%</span></div>
    ${button('bookmark-page','bookmark','Bookmark this page (Ctrl D)','aria-pressed="false" disabled')}
    <span class="divider"></span><div class="zoom-controls">${button('zoom-out','minus','Zoom out')}<select id="zoom-select" aria-label="Page size"><option value="page">Fit page</option><option value="width">Fit width</option><option value="1">100%</option><option value="1.25">125%</option><option value="1.5">150%</option><option value="2">200%</option></select>${button('zoom-in','plus','Zoom in')}</div>
    <div class="reader-end">
    <div class="toolbar-display-controls">${button('toggle-annotation-toolbar','toolbar','Hide annotation toolbar','aria-controls="annotation-toolbar" aria-pressed="true" aria-expanded="true"')}<details id="toolbar-layout-options" class="reader-menu"><summary class="icon-button" title="Toolbar layout" aria-label="Toolbar layout">${icon('down')}</summary><div class="menu-content" role="menu" aria-label="Toolbar layout">${[['horizontal','Horizontal'],['vertical','Vertical'],['compact','Compact · title bar']].map(([value,label])=>`<button data-toolbar-layout="${value}" role="menuitemradio" aria-checked="${value==='horizontal'}">${esc(label)}</button>`).join('')}</div></details></div>
    <details id="reading-options" class="reader-menu"><summary class="icon-button" title="More reading options" aria-label="More reading options">${icon('more')}</summary><div class="menu-content">
      <button id="menu-show-notes">${icon('notes')}Notes (I)</button>
      <button id="menu-show-bookmarks">${icon('bookmark')}Bookmarks</button>
      <button id="menu-print-pdf">${icon('print')}Print (Ctrl+P)</button>
      <button id="menu-undo-mark" disabled>${icon('undo')}Undo annotation</button>
      <div class="menu-zoom"><span>Zoom</span>${button('menu-zoom-out','minus','Zoom out')}${button('menu-zoom-in','plus','Zoom in')}</div>
      <button id="menu-fit-page">Fit page</button><button id="menu-fit-width">Fit width</button>
      <button id="toggle-page-whitespace" aria-pressed="${state.hideWhitespace}">Hide page whitespace</button>
      <button id="toggle-page-mode">${icon('book')}Single-page view</button><button id="focus-reader">${icon('focus')}Focus mode (F)</button><button id="reader-theme">${icon('moon')}Toggle theme</button><button id="reader-find">${icon('search')}Find in PDF</button><button id="reader-outline">${icon('list')}Contents</button><button id="reader-tags">${icon('tag')}Tags</button><button id="reader-shelves">${icon('shelf')}Manage shelves</button>${adapter.saveOriginal?'<button id="save-original">Save PDF (Ctrl S)</button>':''}</div></details>
    <button id="print-pdf" class="icon-button" title="Print (Ctrl+P)" aria-label="Print" aria-keyshortcuts="Control+p Meta+p">${icon('print')}</button>
    <button id="export-pdf" class="icon-button" title="Download PDF with your annotations" aria-label="Save copy">${icon('download')}</button></div>
    </div>
    <div id="annotation-toolbar" class="reader-actions" role="group" aria-label="Reading and annotation tools">
      <div class="annotation-tools" role="group" aria-label="Annotation tools">${annotationTools.map(([tool,name,label])=>`<button class="reader-tool" data-tool="${tool}" title="${label}" aria-label="${label}" aria-pressed="${tool==='select'}">${icon(name)}</button>${tool==='hand'?`<button id="clarity-button" class="reader-tool" title="Page clarity" aria-label="Page clarity" popovertarget="clarity-settings" aria-controls="clarity-settings" aria-expanded="false">${icon('sun')}</button><span class="divider"></span>`:''}`).join('')}</div>
      <span class="divider"></span>
      <div class="annotation-settings" role="group" aria-label="Color and pen width"><div class="annotation-colors" role="group" aria-label="Annotation color">${[['#e3b552','Gold'],['#e89594','Rose'],['#89b6e4','Blue'],['#b8a0d5','Lavender']].map(([color,name])=>`<button class="annotation-swatch" data-annotation-color="${color}" style="--swatch:${color}" aria-label="${name}" title="${name}" aria-pressed="${color==='#e3b552'}"></button>`).join('')}</div>${button('pen-width-button','filter','Pen width: Medium','hidden popovertarget="pen-width-settings" aria-controls="pen-width-settings" aria-expanded="false"')}</div>
      <span class="divider"></span>${adapter.notesStore?'<span id="shared-notes-status" class="annotation-save-status" role="status" title="Saved in Leaf">'+icon('check')+'<span class="sr-only">Saved in Leaf</span></span>'+button('retry-note-change','refresh','Retry note change','hidden')+button('discard-note-change','close','Discard note change','hidden')+button('retry-pdf-save','refresh','Retry PDF save','hidden'):''}<div class="annotation-history">${button('undo-mark','undo','Undo annotation (Ctrl Z)','disabled')}${button('redo-mark','redo','Redo annotation (Ctrl Shift Z)','disabled')}</div>
      <button id="show-notes" class="reader-tool" title="Show notes (I)" aria-label="Show notes" aria-controls="reader-sidebar" aria-pressed="false" aria-expanded="false">${icon('notes')}</button>
    </div>
  </header>
  <div class="reader-body"><aside id="reader-sidebar" class="reader-sidebar" hidden><div id="reader-sidebar-resizer" class="sidebar-resizer" role="separator" tabindex="0" aria-label="Resize reading sidebar" aria-orientation="vertical" aria-controls="reader-sidebar" title="Drag to resize · Double-click to reset · Arrow keys to adjust"></div><div id="reader-notes-resizer" class="sidebar-resizer" role="separator" tabindex="0" aria-label="Resize notes sidebar" aria-orientation="vertical" aria-controls="reader-sidebar" title="Drag to resize · Double-click to reset · Arrow keys to adjust" hidden></div><div class="reader-sidebar-top"><select id="reader-panel" aria-label="Reading sidebar"><option value="pages">Pages</option><option value="notes">Notes</option><option value="bookmarks">Bookmarks</option><option value="outline">Contents</option><option value="search">Find in PDF</option></select>${button('close-reader-sidebar','close','Close reading sidebar')}</div><div id="reader-sidebar-content"></div></aside>
  <div id="document-scroll" class="document-scroll" tabindex="0" aria-label="PDF pages"><div id="pages" class="pages"></div></div></div>
  <button id="leave-focus" class="quiet-button" hidden>${icon('focus')}Exit focus <kbd>Esc</kbd></button>
</section>
<div id="loading-overlay" class="loading-overlay" role="status" hidden><span class="loading-ring"></span><span id="loading-text">Opening PDF…</span></div><div id="pen-width-settings" class="pen-width-settings" popover><label for="pen-width">Pen width</label><select id="pen-width"><option value="1.5">Fine</option><option value="2.5" selected>Medium</option><option value="4">Broad</option></select></div>${clarityMarkup}`;

const toolbar=initializeReaderToolbar({state,save:savePreferences});
const ideas=createReaderNotes({getReader:()=>reader,container:$('reader-sidebar-content'),shell:$('reading-shell'),show:()=>showReaderSidebar(true,'notes'),toast});
const pdfSearch=createReaderSearch({getReader:()=>reader,getDocumentId:()=>state.book?.id,getRevision:()=>reader?.session?.revisionId??reader?.pdf,container:$('reader-sidebar-content')});
let sidebarRequest=0;
const bookmarks=createReaderBookmarks({adapter,container:$('reader-sidebar-content'),button:$('bookmark-page'),getPage:()=>reader?.reader?.page||1,getPageCount:()=>reader?.pdf?.numPages||0,goTo:page=>reader?.reader.goTo(page),show:()=>showReaderSidebar(true,'bookmarks'),prepare:async()=>!state.busy&&!reader?.drawing&&await ideas.leave(),toast});
let clarityEnabled=true,draftError=false;
const clarity=initializePageClarity((enabled,restoring)=>{clarityEnabled=enabled;if(reader){reader.clarityEnabled=enabled;if(!restoring)reader.reader?.setClarity(enabled);}},{perDocument:true,onError:()=>toast('Clarity settings could not be saved for this PDF.')});
try{document.body.classList.toggle('dark',localStorage.getItem('leaf-theme')==='dark');}catch{}
$('reader-theme').onclick=()=>{document.body.classList.toggle('dark');try{localStorage.setItem('leaf-theme',document.body.classList.contains('dark')?'dark':'light');}catch{}closeReaderMenu();};
for(const swatch of document.querySelectorAll('[data-annotation-color]'))swatch.onclick=()=>{if(reader)reader.color=swatch.dataset.annotationColor;for(const node of document.querySelectorAll('[data-annotation-color]'))node.setAttribute('aria-pressed',node===swatch);};
$('pen-width').onchange=()=>{if(reader)reader.penWidth=Number($('pen-width').value);const label='Pen width: '+$('pen-width').selectedOptions[0].textContent;$('pen-width-button').title=label;$('pen-width-button').setAttribute('aria-label',label);};
$('pen-width-settings').addEventListener('beforetoggle',event=>{if(event.newState==='open'){const bounds=$('pen-width-button').getBoundingClientRect();$('pen-width-settings').style.left=Math.max(12,Math.min(innerWidth-192,bounds.left))+'px';$('pen-width-settings').style.top=bounds.bottom+8+'px';}});
$('pen-width-settings').addEventListener('toggle',event=>$('pen-width-button').setAttribute('aria-expanded',event.newState==='open'));
window.addEventListener('beforeunload',event=>{if(reader?.sharedNotes?.dirty||ideas.dirty||bookmarks.dirty||draftError||reader?.drawing||reader?.saving){event.preventDefault();event.returnValue='';}});

const covers=createLibraryCovers($('library-content'),adapter.cover?.bind(adapter));
attachSidebarResize({sidebar:$('library-sidebar'),handle:$('library-sidebar-resizer'),width:state.libraryWidth,save:width=>{state.libraryWidth=width;savePreferences();}});
attachSidebarResize({sidebar:$('reader-sidebar'),handle:$('reader-sidebar-resizer'),width:state.readerWidth,defaultWidth:300,root:$('reading-shell'),property:'--reader-sidebar-width',save:width=>{state.readerWidth=width;savePreferences();}});
attachSidebarResize({sidebar:$('reader-sidebar'),handle:$('reader-notes-resizer'),width:state.notesWidth,side:'right',defaultWidth:320,root:$('reading-shell'),property:'--notes-sidebar-width',save:width=>{state.notesWidth=width;savePreferences();}});
function navItem(label,name,attributes,count,selected=false) {return `<button class="nav-item" ${attributes} ${selected?'aria-current="page"':''}>${icon(name)}<span>${esc(label)}</span>${count===undefined?'':`<small>${count}</small>`}</button>`;}
function renderNav() {
  const books=adapter.library.books;
  const counts=adapter.library.counts;
  $('main-nav').innerHTML=[['all','library','All documents',counts?.total??books.length],...(adapter.discovery?[['new','plus','New',counts?.newCount??0]]:[]),['recent','clock','Recently opened',counts?.recent??books.filter(b=>b.lastOpened).length],['favorites','star','Favorites',counts?.favorites??books.filter(b=>b.favorite).length],...(adapter.discovery?[['ignored','minus','Ignored',counts?.ignored??0]]:[])].map(([id,name,label,count])=>navItem(label,name,`data-scope="${id}"`,count,state.scope===id&&!state.folder&&!state.shelf)).join('');
  const tree=buildFolderTree(adapter.library.folders??books.map(book=>({path:book.folder,count:1})));
  function folderRows(nodes,depth=0) {
    return nodes.map(node=>{
      const selected=node.mergedPaths.includes(state.folder);
      const item=`<button class="nav-item" data-folder="${esc(node.path)}" title="${esc(node.path)}&#10;${node.count} documents" aria-label="${esc(node.name)}, level ${depth+1}, ${node.count} documents" ${selected?'aria-current="page"':''}><span>${esc(node.name)}</span></button>`;
      const row=`class="folder-parent" ${node.children.length?'data-branch="true"':''} ${selected?'data-current="true"':''}`;
      const menu=adapter.discovery?`<button class="icon-button folder-menu" data-folder-menu="${esc(node.path)}" data-control="folder-menu-${esc(node.path)}" aria-expanded="false" title="Folder options" aria-label="Options for ${esc(node.name)}">${icon('more')}</button>`:'';
      if(!node.children.length)return `<div ${row}><span class="folder-leaf-icon" aria-hidden="true"></span>${item}${menu}</div>`;
      const expanded=folderExpanded(node.path,depth,state),groupId='folder-'+encodeURIComponent(node.path);
      return `<div class="folder-group"><div ${row}><button class="icon-button folder-disclosure" data-toggle-folder="${esc(node.path)}" data-folder-depth="${depth}" title="${expanded?'Collapse':'Expand'} folder" aria-label="${expanded?'Collapse':'Expand'} ${esc(node.name)}" aria-expanded="${expanded}" aria-controls="${esc(groupId)}">${icon(expanded?'folderOpen':'folder')}<span class="folder-chevron">${icon('right')}</span></button>${item}${menu}</div><div id="${esc(groupId)}" class="folder-children" ${expanded?'':'hidden'}>${expanded?folderRows(node.children,depth+1):''}</div></div>`;
    }).join('');
  }
  $('folder-nav').innerHTML=folderRows(tree);
  $('shelf-nav').innerHTML=adapter.library.shelves.map(shelf=>navItem(shelf.name,'shelf',`data-shelf="${esc(shelf.id)}"`,shelf.count??books.filter(book=>book.shelves.includes(shelf.id)).length,state.shelf===shelf.id)).join('');
}
function readingLabel(book) {return book.finished?'Finished':book.lastOpened?`Page ${book.page || 1} of ${book.pages || '—'}`:'';}
function tagChips(book) {
  const tags=book.tags.map(id=>adapter.library.tags.find(tag=>tag.id===id)).filter(Boolean);
  return `<div class="book-tags">${tags.slice(0,2).map(tag=>`<span class="tag-chip" style="${tagStyle(tag)}"><button data-tags="${esc(book.id)}" data-control="tag-${esc(book.id)}-${esc(tag.id)}" aria-expanded="false" title="Edit tags">${esc(tag.name)}</button><button data-remove-tag="${esc(tag.id)}" data-tag-book="${esc(book.id)}" aria-label="Remove ${esc(tag.name)} from ${esc(book.title)}" title="Remove tag">${icon('close')}</button></span>`).join('')}<button class="tag-add" data-tags="${esc(book.id)}" data-control="tags-${esc(book.id)}" aria-expanded="false" aria-label="Add tags to ${esc(book.title)}" title="Add tags">${tags.length>2?`+${tags.length-2}`:icon('plus')}</button></div>`;
}
function renderFilters() {
  $('active-filters').innerHTML=state.filters.map(filter=>{
    const entry=filter.kind==='tag'?adapter.library.tags.find(tag=>tag.id===filter.value):filter.kind==='shelf'?adapter.library.shelves.find(shelf=>shelf.id===filter.value):null;
    const name=entry?.name||({reading:'In progress',unread:'Unread',finished:'Finished'}[filter.value])||(filter.kind==='tag'?'Untagged':'No shelf');
    return `<span class="filter-chip"><button data-filter-panel="${filter.kind}" data-control="filter-${filter.kind}-${esc(filter.value)}" aria-expanded="false" title="Edit ${filter.kind} filters">${icon(filter.kind==='tag'?'tag':filter.kind==='shelf'?'shelf':'book')}<span>${esc(name)}</span></button><button data-remove-filter="${esc(filter.value)}" data-filter-kind="${filter.kind}" aria-label="Remove ${esc(name)} filter" title="Remove filter">${icon('close')}</button></span>`;
  }).join('');
}
let queryGeneration=0,requestedRows=200,pageOffset=0;
async function renderBooks() {
  const generation=++queryGeneration;
  covers.clear();
  if(adapter.query){
    $('book-list').setAttribute('aria-busy','true');
    $('retry-library').hidden=true;
    try{const result=await adapter.query({...state,book:undefined,limit:requestedRows,offset:pageOffset});if(generation!==queryGeneration)return;adapter.library=result;renderNav();$('library-error').hidden=true;}
    catch(error){
      if(generation!==queryGeneration)return;
      $('library-error').textContent=error.message;$('library-error').hidden=false;$('retry-library').hidden=false;
      $('book-list').innerHTML='';$('result-count').textContent='—';$('result-count').removeAttribute('aria-label');$('page-range').textContent='';
      for(const id of ['load-more','previous-books','list-header','empty-library','ignored-folders','mark-all-seen'])$(id).hidden=true;
      $('book-list').setAttribute('aria-busy','false');return false;
    }
  }
  const books=adapter.query?adapter.library.books:filterBooks(adapter.library.books,state,adapter.library.tags);
  $('book-list').setAttribute('aria-busy','false');
  $('load-more').hidden=!adapter.query||pageOffset+books.length>=adapter.library.total;
  $('previous-books').hidden=!adapter.query||pageOffset===0;
  $('page-range').textContent=adapter.query&&adapter.library.total>200?`${pageOffset+1}–${pageOffset+books.length} / ${adapter.library.total}`:'';
  const shelf=adapter.library.shelves.find(shelf=>shelf.id===state.shelf);
  $('library-title').textContent=shelf?.name||state.folder.split('/').filter(Boolean).at(-1)||({all:'All documents',recent:'Recently opened',favorites:'Favorites',new:'New',ignored:'Ignored'}[state.scope]);
  const parent=state.folder.split('/').slice(0,-1).join(' / ');
  $('library-eyebrow').hidden=!parent;
  $('library-eyebrow').textContent=parent;
  $('reset-search').hidden=!state.query&&!state.filters.length;
  $('mark-all-seen').hidden=!adapter.discovery||state.scope!=='new'||!(adapter.library.counts?.newCount);
  const ignoredFolders=state.scope==='ignored'?adapter.library.ignoredFolders||[]:[];
  $('ignored-folders').hidden=!ignoredFolders.length;
  $('ignored-folders').innerHTML=ignoredFolders.length?`<h2>Ignored PDFs by folder</h2><p>Restore currently ignored PDFs in a folder, or restore individual PDFs below. New files are unaffected.</p>${ignoredFolders.map(folder=>`<div class="ignored-folder"><span>${esc(folder)}</span><button class="quiet-button" data-restore-folder="${esc(folder)}" aria-label="Restore folder ${esc(folder)}">Restore folder</button></div>`).join('')}`:'';
  renderFilters();
  $('book-list').className='book-list '+(state.layout==='grid'?'cover-grid':'');
  $('list-header').hidden=state.layout==='grid'||!books.length;
  updateBookRows($('book-list'),books.map(book=>{
    const shelves=adapter.library.shelves.filter(shelf=>book.shelves.includes(shelf.id));
    return `<article class="book-row" data-book="${esc(book.id)}" data-cover-version="${esc(book.coverVersion||'')}" ${state.book?.id===book.id?'data-current="true"':''}><div class="book-main"><button class="book-open" title="${esc(book.filename+' · '+book.folder+' · '+bookDetail(book,adapter.library.tags))}" data-open="${esc(book.id)}" aria-label="Read ${esc(book.title)}"><span class="book-copy"><strong>${esc(book.title)}</strong>${book.isNew?'<span class="new-badge">New</span>':''}</span></button>${tagChips(book)}</div>${book.ignored?`<button class="book-shelf" data-restore-book="${esc(book.id)}" aria-label="Restore ${esc(book.title)}">${icon('plus')}Restore</button>`:`<button class="book-shelf" data-book-shelf="${esc(book.id)}" data-control="shelf-${esc(book.id)}" aria-expanded="false" aria-label="Change shelves for ${esc(book.title)}" title="${esc(shelves.map(shelf=>shelf.name).join(', ')||'Move to shelf')}">${icon('shelf')}<span>${esc(shelves[0]?.name||'Add to shelf')}${shelves.length>1?` +${shelves.length-1}`:''}</span></button>`}<span class="book-progress ${readingStatus(book)}">${readingLabel(book)}</span><div class="row-actions"><button class="icon-button favorite-button" data-favorite="${esc(book.id)}" aria-label="${book.favorite?'Unfavorite':'Favorite'} ${esc(book.title)}" title="${book.favorite?'Unfavorite':'Favorite'}" aria-pressed="${book.favorite}">${icon('star')}</button><button class="icon-button" data-edit="${esc(book.id)}" data-control="edit-${esc(book.id)}" aria-expanded="false" aria-label="Manage ${esc(book.title)}" title="Book actions">${icon('more')}</button></div></article>`;
  }).join(''));
  $('empty-library').hidden=books.length>0||ignoredFolders.length>0;
  covers.observe($('book-list').querySelectorAll('[data-book]'));
  const empty=emptyLibraryView(state);emptyAction=empty.action;
  $('empty-heading').textContent=empty.title;$('clear-filters').textContent=empty.label;
  $('result-count').textContent=String(adapter.query?adapter.library.total:books.length);
  $('result-count').setAttribute('aria-label',`${adapter.query?adapter.library.total:books.length} documents`);
  controls.position();
  return true;
}
function changeScope(update) {controls.close();requestedRows=200;pageOffset=0;Object.assign(state,{scope:'all',folder:'',shelf:'',status:'all',filters:[]},update);renderNav();renderBooks();$('library-content').scrollTop=0;if(matchMedia('(max-width:760px)').matches)setLibrarySidebar(true);}
function refresh() {renderNav();return renderBooks();}
$('retry-library').onclick=refresh;
function find(id) {return adapter.library.books.find(book=>book.id===id);}
async function openPicker() {
  if(state.busy||pickerPending)return;
  if(adapter.pick){
    pickerPending=true;
    const button=$('open-pdf');button.setAttribute('aria-busy','true');button.setAttribute('aria-disabled','true');
    button.title='Opening file picker…';toast('Opening file picker…');
    try{const book=await adapter.pick();if(book){await openBook(book);refresh();}}
    catch(error){toast(error.message);}
    finally{
      pickerPending=false;button.removeAttribute('aria-busy');button.removeAttribute('aria-disabled');button.removeAttribute('title');
      if($('toast').textContent==='Opening file picker…'){$('toast').hidden=true;clearTimeout(toastTimer);}
    }
  }else if(adapter.import)$('file-picker').click();
  else toast('Add PDFs in the desktop app, or choose Local browser library in Settings.');
}
$('open-pdf').onclick=openPicker;
$('library-search').oninput=event=>{state.query=event.target.value;pageOffset=0;renderBooks();};
$('load-more').onclick=()=>{pageOffset+=200;renderBooks();$('library-content').scrollTop=0;};
$('previous-books').onclick=()=>{pageOffset=Math.max(0,pageOffset-200);renderBooks();$('library-content').scrollTop=0;};
$('sort-books').value=state.sort;
$('sort-books').onchange=event=>{state.sort=event.target.value;pageOffset=0;savePreferences();renderBooks();};
function setLibrarySidebar(collapsed,persist=true){state.collapsed=collapsed;$('library-shell').classList.toggle('sidebar-collapsed',collapsed);$('library-sidebar').hidden=collapsed;$('toggle-library-sidebar').setAttribute('aria-expanded',!collapsed);if(persist)savePreferences();}
setLibrarySidebar(state.collapsed,false);
$('toggle-library-sidebar').onclick=()=>setLibrarySidebar(!state.collapsed);
for(const layout of ['list','grid']){$(layout+'-view').setAttribute('aria-pressed',layout===state.layout);$(layout+'-view').onclick=()=>{state.layout=layout;savePreferences();for(const value of ['list','grid'])$(value+'-view').setAttribute('aria-pressed',value===layout);renderBooks();};}
function clearFilters(){pageOffset=0;Object.assign(state,clearLibraryFilters(state));$('library-search').value='';renderBooks();$('library-search').focus();}
$('reset-search').onclick=clearFilters;
async function discoveryAction(action,details={}) {
  await adapter.discovery(action,details);
  pageOffset=0;
  if(action==='ignore-folder'&&state.folder){state.folder='';state.scope='all';}
  await refresh();
}
$('mark-all-seen').onclick=async event=>{const target=event.currentTarget;target.disabled=true;try{await discoveryAction('mark-seen');}catch(error){toast(error.message);}finally{target.disabled=false;}};
$('folder-nav').addEventListener('contextmenu',event=>{
  const item=event.target.closest('[data-folder]');if(!item||!adapter.discovery)return;
  event.preventDefault();const anchor=item.parentElement.querySelector('[data-folder-menu]');if(anchor)controls.open({anchor,folder:item.dataset.folder});
});
$('clear-filters').onclick=()=>{if(emptyAction==='clear')clearFilters();else if(emptyAction==='browse')changeScope({});else openPicker();};
$('app').addEventListener('click',async event=>{
  const target=event.target.closest('button');
  if(!target){const row=event.target.closest('[data-book]');if(row)openBook(find(row.dataset.book),{fromLibrary:true});return;}
  if(target.closest('#book-list')?.getAttribute('aria-busy')==='true')return;
  if(target.dataset.toggleFolder){
    const folder=target.dataset.toggleFolder,depth=Number(target.dataset.folderDepth),expanded=folderExpanded(folder,depth,state);
    if(depth===0){const key=folder.replace(/\/$/,'');state.closedFolders=expanded?[...state.closedFolders,key]:state.closedFolders.filter(value=>value!==key);}
    else state.expandedFolders=expanded?state.expandedFolders.filter(value=>value!==folder):[...state.expandedFolders,folder];
    savePreferences();renderNav();[...document.querySelectorAll('[data-toggle-folder]')].find(button=>button.dataset.toggleFolder===folder)?.focus({preventScroll:true});return;
  }
  if(target.dataset.folderMenu){controls.open({anchor:target,folder:target.dataset.folderMenu});return;}
  if(target.dataset.restoreBook||target.dataset.restoreFolder){target.disabled=true;try{await discoveryAction(target.dataset.restoreBook?'restore-book':'restore-folder',target.dataset.restoreBook?{id:target.dataset.restoreBook}:{folder:target.dataset.restoreFolder});}catch(error){toast(error.message);target.disabled=false;}return;}
  if(target.dataset.open)openBook(find(target.dataset.open),{fromLibrary:true});
  else if(target.dataset.tags)controls.open({anchor:target,bookId:target.dataset.tags,panel:'tag'});
  else if(target.dataset.edit||target.dataset.bookShelf)controls.open({anchor:target,bookId:target.dataset.edit||target.dataset.bookShelf,panel:'shelf',bookActions:!!target.dataset.edit});
  else if(target.dataset.removeTag){try{await commit(setBookTag(adapter.library,target.dataset.tagBook,target.dataset.removeTag,false));const next=[...document.querySelectorAll('[data-tags]')].find(button=>button.dataset.tags===target.dataset.tagBook);(next||$('library-content')).focus({preventScroll:true});}catch(error){toast(error.message);}}
  else if(target.dataset.filterPanel)controls.open({anchor:target,filter:true,panel:target.dataset.filterPanel});
  else if(target.hasAttribute('data-remove-filter')){pageOffset=0;state.filters=toggleFilter(state.filters,target.dataset.filterKind,target.dataset.removeFilter);renderBooks();$('add-filter').focus();}
  else if(target.dataset.favorite){
    const book=find(target.dataset.favorite);if(!book||pendingFavorites.has(book.id))return;
    pendingFavorites.add(book.id);target.setAttribute('aria-busy','true');
    try{
      await commit({...adapter.library,books:adapter.library.books.map(value=>value.id===book.id?{...value,favorite:!value.favorite}:value)});
      toast(book.favorite?'Removed from favorites.':'Added to favorites.');
    }catch(error){toast(error.message);}
    finally{pendingFavorites.delete(book.id);target.removeAttribute('aria-busy');}
    const next=[...document.querySelectorAll('[data-favorite]')].find(button=>button.dataset.favorite===book.id);
    if(state.view==='library'&&(document.activeElement===target||document.activeElement===document.body))(next||$('library-content')).focus({preventScroll:true});
  }
  else if(target.dataset.folder)changeScope({folder:target.dataset.folder});
  else if(target.dataset.shelf)changeScope({shelf:target.dataset.shelf});
  else if(target.dataset.scope)changeScope({scope:target.dataset.scope});
  else if(target.dataset.status){state.status=target.dataset.status;renderBooks();}
  else if(target.dataset.tool){setTool(target.dataset.tool);if(target.closest('.reader-menu'))closeReaderMenu(true);}
  else if(target.dataset.panel){state.readerPanel=target.dataset.panel;renderReaderSidebar();}
  else if(target.dataset.page)reader?.reader.goTo(Number(target.dataset.page));
  else if(target.dataset.removeMark)reader.remove(target.dataset.removeMark);
});

function editableLibrary() {
  return state.view==='reader'&&state.book&&!find(state.book.id)?{...adapter.library,books:[...adapter.library.books,state.book]}:adapter.library;
}
async function commit(next,before=editableLibrary()) {
  const current=state.book;
  try{if(adapter.commit)await adapter.commit(next,before);else commitLibraryUpdate(adapter,next);}catch(error){throw new Error('Could not save. '+(error.name==='QuotaExceededError'?'Storage is full.':error.message||'Please try again.'));}
  if(current){
    let updated=find(current.id);
    if(!updated&&adapter.getBook){
      try{updated=await adapter.getBook(current.id);}
      catch(error){toast('Saved, but the current document could not be refreshed. '+error.message);}
    }else updated??=next.books.find(book=>book.id===current.id);
    // The active reading session survives filtering/pagination. Metadata refresh
    // must not replace its identity or roll back progress made while saving.
    if(updated&&state.book===current)Object.assign(current,updated,{page:current.page,pages:current.pages,lastOpened:current.lastOpened});
  }
  state.filters=state.filters.filter(filter=>filter.kind!=='tag'||!filter.value||adapter.library.tags.some(tag=>tag.id===filter.value));
  if(await refresh()===false){
    $('library-error').textContent='Saved, but the library could not be refreshed. '+$('library-error').textContent;
    toast('Saved. The library could not be refreshed; use Retry refresh in the library.');
  }
}
async function recycleBook(id){
  if(state.view!=='library'||state.busy)throw new Error('Return to the library before moving this PDF to the Recycle Bin.');
  state.busy=true;
  try{
    await adapter.recycle(id);
    if(state.book?.id===id){state.book=null;reader?.reader?.clear();if(reader)reader.pdf=null;}
    pageOffset=0;await refresh();toast('Moved to Recycle Bin.');
  }finally{state.busy=false;}
}
const controls=createLibraryControls({getLibrary:editableLibrary,commit,getFilters:()=>state.filters,setFilters:filters=>{pageOffset=0;state.filters=filters;renderBooks();},getSourceShelf:()=>state.shelf,onShelfCreated:id=>changeScope({shelf:id}),onDiscovery:adapter.discovery?discoveryAction:undefined,onRecycle:adapter.recycle?recycleBook:undefined,onOpenSaved:book=>openBook(book)});
$('add-shelf').onclick=event=>controls.open({anchor:event.currentTarget,createShelf:true,panel:'shelf'});
$('add-filter').onclick=event=>controls.open({anchor:event.currentTarget,filter:true});
async function runReaderAction(action){
  if(state.busy||reader?.drawing||reader?.saving)return false;
  state.busy=true;
  const saveButtons=[$('export-pdf'),$('save-original')].filter(Boolean);
  $('print-pdf').disabled=$('menu-print-pdf').disabled=true;
  for(const button of saveButtons)button.disabled=true;
  try{if(!await ideas.leave())return false;return await action();}
  finally{
    state.busy=false;
    $('print-pdf').disabled=$('menu-print-pdf').disabled=!reader?.pdf;
    for(const button of saveButtons)button.disabled=!!reader?.encrypted;
  }
}
function askPassword(incorrect) {
  return new Promise(resolve=>{
    const dialog=$('password-dialog');dialog.innerHTML='<form method="dialog"><h2 id="password-heading"></h2><label class="field-label" for="password-text">Password</label><input id="password-text" type="password" autocomplete="off"><div class="dialog-actions"><button class="quiet-button" value="cancel">Cancel</button><button class="primary-button" value="save">Open PDF</button></div></form>';
    $('password-heading').textContent=incorrect?'Try the password again':'Password protected PDF';dialog.returnValue='';
    dialog.onclose=()=>resolve(dialog.returnValue==='save'?$('password-text').value:null);dialog.showModal();$('password-text').focus();
  });
}
async function initReader() {
  if(reader)return;
  const { WebReader }=await import('./web-reader.js');
  const Reader=adapter.Reader||WebReader;
  reader=new Reader({adapter,container:$('document-scroll'),pages:$('pages'),hideWhitespace:state.hideWhitespace,onWhitespaceChange:hidden=>{state.hideWhitespace=hidden;updateWhitespaceControl();savePreferences();},onProgress:(view,total)=>{
    if(!view||!state.book||$('reading-shell').hidden)return;
    const pageChanged=state.book.page!==view.number||state.book.pages!==total;
    $('page-number').value=view.number;$('page-number').max=total;$('page-total').textContent='/ '+total;
    const percent=readingPercent(view.number,total),description=`Page ${view.number} of ${total} · ${percent}%`;
    $('reading-progress').setAttribute('aria-valuenow',percent);$('reading-progress').setAttribute('aria-valuetext',description);$('reading-progress').title=description;
    $('reading-progress').dataset.complete=String(view.number===total);$('reading-progress-fill').style.transform=`scaleX(${percent/100})`;$('reading-progress-label').textContent=percent+'%';
    updateWhitespaceControl();
    if(reader?.reader){const fit=reader.reader.fit;if(fit==='custom'){let option=$('zoom-select').querySelector('[data-custom]');if(!option){option=document.createElement('option');option.dataset.custom='true';option.value='custom';$('zoom-select').append(option);}option.textContent=Math.round(view.scale*100)+'%';$('zoom-select').value=option.value;}else $('zoom-select').value=fit;}
    $('previous-page').disabled=view.number===1;$('next-page').disabled=view.number===total;
    state.book.page=view.number;state.book.pages=total;
    if(pageChanged){
      save();bookmarks.update();
      if(!$('reader-sidebar').hidden&&['pages','notes'].includes(state.readerPanel))renderReaderSidebar();
    }
  },onMarks:marks=>{
    if(state.book&&!reader.encrypted&&!reader.annotationsReadOnly&&!reader.sharedNotes){const id=state.book.id;Promise.resolve().then(()=>adapter.saveDraft(id,marks)).then(()=>{draftError=false;}).catch(()=>{draftError=true;toast('Annotations could not be saved. Save a PDF copy to keep your changes.');});}
    $('undo-mark').disabled=$('menu-undo-mark').disabled=!reader.undoStack.length;$('redo-mark').disabled=!reader.redoStack.length;
    if(!$('reader-sidebar').hidden)renderReaderSidebar();
  },onError:error=>toast(error.message),onCompose:ideas.compose,onIdea:ideas.select,onSelection:ideas.showSelection,onDraw:ideas.position,canCompose:ideas.canCompose,requestPassword:askPassword});
  if(adapter.notesStore)reader.sharedNotes=new SharedNotesController(reader,adapter.notesStore,{onStatus:(message,saveState)=>{draftError=reader.sharedNotes?.dirty??false;const status=document.getElementById('shared-notes-status');if(status){status.title=message;status.querySelector('span').textContent=message;status.querySelector('svg').outerHTML=icon(saveState?.state==='blocked'||reader.sharedNotes?.errors.size?'alert':saveState?.state==='saved'||message==='Saved in Leaf'?'check':'clock');}const controller=reader.sharedNotes,failedId=controller?.errors.keys().next().value;for(const [id,retryChange] of [['retry-note-change',true],['discard-note-change',false]]){const control=document.getElementById(id);if(control){control.hidden=!failedId;const label=(retryChange?'Retry ':'Discard ')+(controller?.pending.get(failedId)?.type||'note')+' change';control.title=label;control.setAttribute('aria-label',label);control.onclick=()=>retryChange?controller.retry(failedId):controller.discard(failedId);}}const retry=document.getElementById('retry-pdf-save');if(retry){retry.hidden=saveState?.state!=='blocked';retry.onclick=async()=>{try{await adapter.notesStore.retry(state.book.id);await reader.sharedNotes.status();}catch(error){toast(error.message);}};}}});
  reader.clarityEnabled=clarityEnabled;
}
async function closeReaderSession(){
  state.book=null;sidebarRequest++;ideas.reset();bookmarks.reset();
  try{await reader?.close();}finally{await adapter.endReading?.();}
}
async function openBook(book,{fromLibrary=false}={}) {
  if(bookmarks.saving||$('bookmark-dialog').open||!book)return;
  if(adapter.openLibrary&&book!==adapter.initialBook)return adapter.openLibrary(book);
  return runReaderAction(async()=>{
    let switching=false;
    try {
      await reader?.sharedNotes?.flush();controls.close();
      if(fromLibrary&&await adapter.openSource?.(book))return;
      if(state.view==='library')state.libraryScroll=$('library-content').scrollTop;$('loading-text').textContent='Opening '+book.title+'…';$('loading-overlay').hidden=false;
      await initReader();switching=true;await closeReaderSession();
      const bytes=await adapter.open(book);
      state.book=book;$('library-shell').hidden=true;$('reading-shell').hidden=false;
      ideas.reset();bookmarks.reset();clarity.setDocument(book.id);await reader.open(bytes,await adapter.draft?.(book.id)??[],book.page||1);if(reader.sharedNotes){reader.notesReadOnlyReason=reader.session?.notesReadOnlyReason||adapter.notesReadOnlyReason;reader.annotationsReadOnly=!!reader.notesReadOnlyReason;await reader.sharedNotes.load(book.id,reader.session?.revisionId||adapter.revisions.get(book.id).revisionId);}await bookmarks.load(book.id);
      const title=await pdfTitle(book,reader.pdf);
      state.view='reader';book.lastOpened=Date.now();save();
      $('reader-title').textContent=document.title=title;$('reader-title').title=book.filename;
      adapter.setTabTitle?.(title);
      $('zoom-select').value=reader.reader.fit;$('export-pdf').disabled=reader.encrypted;if($('save-original'))$('save-original').disabled=reader.encrypted;setTool('select');$('document-scroll').focus({preventScroll:true});renderReaderSidebar();
      if(reader.encrypted)toast(reader.readOnlyReason||'Encrypted PDF · reading only in this preview.');
    } catch(error) {
      if(adapter.fallbackToBrowser){await adapter.fallbackToBrowser();return;}
      if(switching){
        try{await closeReaderSession();}catch(cleanupError){error=new Error(error.message+' '+cleanupError.message);}
        state.view='library';clarity.setDocument(null);$('library-shell').hidden=false;$('reading-shell').hidden=true;
        $('reader-title').textContent='';$('page-number').value='1';$('page-total').textContent='';
        setFocus(false);closeReaderMenu();document.title='Leaf · Your reading space';refresh();$('library-content').scrollTop=state.libraryScroll;$('library-content').focus({preventScroll:true});
      }
      toast('Could not open PDF: '+error.message);
    } finally {$('loading-overlay').hidden=true;}
  });
}
$('file-picker').onchange=async event=>{
  const file=event.target.files[0];event.target.value='';if(!file)return;
  try {await openBook(await adapter.import(file));refresh();}catch(error){toast('Could not add PDF: '+error.message);}
};
window.addEventListener('dragover',event=>{if(event.dataTransfer.types.includes('Files'))event.preventDefault();});
window.addEventListener('drop',async event=>{
  if(!event.dataTransfer.types.includes('Files')||!adapter.import)return;
  event.preventDefault();if(state.busy||reader?.drawing)return;
  const item=[...event.dataTransfer.items].find(item=>item.kind==='file'),file=item?.getAsFile();if(!file)return;
  if(!/\.pdf$/i.test(file.name)&&file.type!=='application/pdf'){toast('Choose a PDF document.');return;}
  try{const handle=await item.getAsFileSystemHandle?.();await openBook(await adapter.import(file,null,handle));refresh();}catch(error){toast('Could not open PDF: '+error.message);}
});
async function backToLibrary() {
  if(state.view!=='reader')return false;
  return runReaderAction(async()=>{
    if(adapter.openLibrary){await adapter.openLibrary();return false;}
    sidebarRequest++;try{await adapter.endReading?.();}catch(error){toast(error.message);}controls.close();state.view='library';$('library-shell').hidden=false;$('reading-shell').hidden=true;setFocus(false);closeReaderMenu();document.title='Leaf · Your reading space';refresh();$('library-content').scrollTop=state.libraryScroll;$('library-content').focus({preventScroll:true});return true;
  });
}
$('back-library').onclick=backToLibrary;
function setTool(tool) {if(!reader?.setTool(tool))return;document.querySelectorAll('button[data-tool]').forEach(button=>button.setAttribute('aria-pressed',button.dataset.tool===tool));$('pen-width-button').hidden=tool!=='ink';if(tool!=='ink'&&$('pen-width-settings').matches(':popover-open'))$('pen-width-settings').hidePopover();toolbar.toolSelected();}
async function showReaderSidebar(show=true,panel=state.readerPanel) {const request=++sidebarRequest;if((!show||panel!==state.readerPanel)&&!await ideas.leave()){$('reader-panel').value=state.readerPanel;return;}if(request!==sidebarRequest||state.view!=='reader')return;state.readerPanel=panel;$('reader-sidebar').hidden=!show;$('toggle-reader-sidebar').setAttribute('aria-expanded',show);$('reader-sidebar').classList.toggle('notes-sidebar',panel==='notes');const notesShown=show&&panel==='notes';$('show-notes').setAttribute('aria-pressed',notesShown);$('show-notes').setAttribute('aria-expanded',notesShown);$('show-notes').title=(notesShown?'Hide':'Show')+' notes (I)';$('show-notes').setAttribute('aria-label',(notesShown?'Hide':'Show')+' notes');if(show)renderReaderSidebar();}
$('toggle-reader-sidebar').onclick=()=>showReaderSidebar($('reader-sidebar').hidden);
$('close-reader-sidebar').onclick=()=>showReaderSidebar(false);
$('show-notes').onclick=()=>showReaderSidebar($('reader-sidebar').hidden||state.readerPanel!=='notes','notes');
$('bookmark-page').onclick=()=>bookmarks.edit();
$('menu-show-bookmarks').onclick=()=>{showReaderSidebar(true,'bookmarks');closeReaderMenu();};
$('reader-panel').onchange=event=>showReaderSidebar(true,event.target.value);
$('reader-find').onclick=()=>{closeReaderMenu();showReaderSidebar(true,'search');};
$('reader-outline').onclick=()=>{closeReaderMenu();showReaderSidebar(true,'outline');};
$('menu-show-notes').onclick=()=>{$('show-notes').click();closeReaderMenu(true);};
async function renderReaderSidebar() {
  if(!reader?.pdf)return;
  $('reader-panel').value=state.readerPanel;
  $('reader-sidebar').classList.toggle('notes-sidebar',state.readerPanel==='notes');
  $('reader-sidebar-resizer').hidden=state.readerPanel==='notes';
  $('reader-notes-resizer').hidden=state.readerPanel!=='notes';
  $('reader-sidebar').classList.toggle('bookmarks-sidebar',state.readerPanel==='bookmarks');
  if(state.readerPanel==='bookmarks'){bookmarks.render();return;}
  if(state.readerPanel==='notes'){ideas.render();return;}
  if(state.readerPanel==='outline'){
    const current=state.book?.id;$('reader-sidebar-content').textContent='Loading contents…';
    try{const entries=await reader.outline();if(state.readerPanel!=='outline'||state.book?.id!==current)return;$('reader-sidebar-content').innerHTML=entries.length?'<div class="page-index">'+entries.map(entry=>'<button data-page="'+entry.page+'" style="padding-left:'+Math.min(12+entry.depth*12,60)+'px">'+esc(entry.title)+'</button>').join('')+'</div>':'<p class="panel-caption">No contents</p>';}catch(error){toast(error.message);}return;
  }
  if(state.readerPanel==='search'){
    pdfSearch.render();return;
  }
  if(state.readerPanel==='pages')$('reader-sidebar-content').innerHTML=`<p class="panel-caption">${reader.pdf.numPages} pages</p><div class="page-index">${Array.from({length:Math.min(reader.pdf.numPages,200)},(_,index)=>`<button data-page="${index+1}" ${reader.reader.page===index+1?'aria-current="page"':''}><span class="page-glyph">${index+1}</span><span>Page ${index+1}</span></button>`).join('')}</div>${reader.pdf.numPages>200?'<p class="panel-caption">Use the page number above to jump beyond page 200.</p>':''}`;
  else $('reader-sidebar-content').innerHTML=`${reader.marks.length?reader.marks.map(mark=>`<article class="annotation-card"><div><button data-page="${mark.page}" class="annotation-page">Page ${mark.page} · ${esc(mark.type)}</button><button class="icon-button" data-remove-mark="${mark.id}" aria-label="Delete annotation">${icon('trash')}</button></div><p>${esc(mark.comment||mark.text||'Handwritten annotation')}</p></article>`).join(''):'<div class="notes-empty">'+icon('note')+'<h3>No annotations yet</h3></div>'}`;
}
$('previous-page').onclick=()=>reader?.reader.goTo(reader.reader.page-1);
$('next-page').onclick=()=>reader?.reader.goTo(reader.reader.page+1);
$('page-number').onchange=event=>reader?.reader.goTo(Number(event.target.value));
$('zoom-select').onchange=event=>{const value=event.target.value;reader?.reader.setFit(['page','width'].includes(value)?value:'custom',Number(value)||1);};
function zoom(delta) {
  if(!reader?.reader)return;const current=reader.reader.views[reader.reader.page-1].scale,value=Math.max(.25,Math.min(4,Math.round((current+delta)*100)/100));reader.reader.setFit('custom',value);
  let option=$('zoom-select').querySelector('[data-custom]');if(!option){option=document.createElement('option');option.dataset.custom='true';$('zoom-select').append(option);}option.value=String(value);option.textContent=Math.round(value*100)+'%';$('zoom-select').value=String(value);
}
$('zoom-out').onclick=()=>zoom(-.1);$('zoom-in').onclick=()=>zoom(.1);
$('undo-mark').onclick=$('menu-undo-mark').onclick=()=>runReaderAction(()=>reader?.undo());$('redo-mark').onclick=()=>runReaderAction(()=>reader?.redo());
$('menu-zoom-out').onclick=()=>zoom(-.1);$('menu-zoom-in').onclick=()=>zoom(.1);
for(const fit of ['page','width'])$('menu-fit-'+fit).onclick=()=>{reader?.reader.setFit(fit);$('zoom-select').value=fit;closeReaderMenu(true);};
function closeReaderMenu(restoreFocus=false){$('reading-options').open=false;if(restoreFocus)$('reading-options').querySelector('summary').focus();}
document.addEventListener('pointerdown',event=>{if(!event.target.closest('.reader-menu'))closeReaderMenu();if(state.view==='library'&&!state.collapsed&&matchMedia('(max-width:760px)').matches&&!event.target.closest('#library-sidebar,#toggle-library-sidebar,.library-popover'))setLibrarySidebar(true);});
$('toggle-page-mode').onclick=()=>{const mode=reader.reader.mode==='single'?'continuous':'single';reader.reader.setMode(mode);$('toggle-page-mode').innerHTML=icon('book')+(mode==='single'?'Continuous view':'Single-page view');closeReaderMenu();};
function updateWhitespaceControl(){
  const control=$('toggle-page-whitespace');control.setAttribute('aria-pressed',state.hideWhitespace);
  control.disabled=reader?.reader?.mode==='single';control.title=control.disabled?'Available in continuous view':'Hide blank page margins and the space between pages';
}
$('toggle-page-whitespace').onclick=()=>{reader?.reader.setHideWhitespace(!state.hideWhitespace);closeReaderMenu(true);};
async function setFocus(enabled) {if(enabled&&!await ideas.leave())return;toolbar.toolSelected();$('reading-shell').classList.toggle('focus-mode',enabled);$('leave-focus').hidden=!enabled;}
$('focus-reader').onclick=()=>{setFocus(true);closeReaderMenu();};$('leave-focus').onclick=()=>setFocus(false);
for(const [id,panel] of [['reader-tags','tag'],['reader-shelves','shelf']])$(id).onclick=()=>{closeReaderMenu();controls.open({anchor:$('reading-options').querySelector('summary'),bookId:state.book.id,panel});};
async function savePdf(copy){
  if(!reader||reader.encrypted)return;
  return runReaderAction(async()=>{
    reader.saving=true;closeReaderMenu();
    try{
      if(copy){
        const bytes=await reader.export(),url=URL.createObjectURL(new Blob([bytes],{type:'application/pdf'})),link=document.createElement('a');link.href=url;link.download=state.book.filename.replace(/\.pdf$/i,'')+'-annotated.pdf';link.click();setTimeout(()=>URL.revokeObjectURL(url),60000);toast('Annotated copy downloaded.');
      }else{await adapter.saveOriginal(state.book,reader);toast('PDF saved.');}
    }catch(error){if(error.name!=='AbortError')toast('Could not save PDF: '+error.message);}
    finally{reader.saving=false;}
  });
}
$('export-pdf').onclick=()=>savePdf(true);
$('print-pdf').onclick=$('menu-print-pdf').onclick=()=>runReaderAction(async()=>{
  closeReaderMenu();
  try {
    await printPdf({pdf:reader.pdf,currentPage:reader.reader.page,marks:reader.notesReadOnlyReason?[]:reader.marks});
  }catch(error){toast('Could not print PDF: '+error.message);}
});
document.addEventListener('keydown',async event=>{
  if(state.view==='reader'&&(event.ctrlKey||event.metaKey)&&!event.altKey&&!event.shiftKey&&event.key.toLowerCase()==='p'){
    event.preventDefault();
    if(!event.repeat&&!event.isComposing&&!controls.isOpen&&!document.querySelector('dialog[open]'))$('print-pdf').click();
    return;
  }
  if(event.defaultPrevented||controls.isOpen||document.querySelector('dialog[open]'))return;
  if(event.isComposing)return;
  if(event.key==='Escape'&&$('reading-options').open){event.preventDefault();closeReaderMenu(true);return;}
  if(event.key==='Escape'&&state.view==='library'&&!state.collapsed&&matchMedia('(max-width:760px)').matches){setLibrarySidebar(true);$('toggle-library-sidebar').focus();return;}
  if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='o'){event.preventDefault();openPicker();return;}
  if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='k'){event.preventDefault();if(state.view==='reader'&&!await backToLibrary())return;$('library-search').focus();return;}
  if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='f'&&state.view==='reader'){event.preventDefault();showReaderSidebar(true,'search');return;}
  if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='s'&&state.view==='reader'){event.preventDefault();if(!event.shiftKey&&$('save-original'))$('save-original').click();else $('export-pdf').click();return;}
  if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='d'&&state.view==='reader'){event.preventDefault();bookmarks.edit();return;}
  if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='b'&&state.view==='library'){event.preventDefault();setLibrarySidebar(!state.collapsed);return;}
  if(event.target.matches('input,textarea,select,[contenteditable=true]'))return;
  if(state.view!=='reader'||state.busy)return;
  ideas.handleKey(event);if(event.defaultPrevented)return;
  if(event.key==='Escape'){if(reader.cancelDrawing())return;setFocus(false);setTool('select');return;}
  if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='z'){event.preventDefault();runReaderAction(()=>event.shiftKey?reader.redo():reader.undo());return;}
  if(event.ctrlKey||event.metaKey||event.altKey)return;
  const tools={v:'select',g:'hand',h:'highlight',u:'underline',p:'ink',n:'note'};
  if(tools[event.key.toLowerCase()])setTool(tools[event.key.toLowerCase()]);
  if(event.key.toLowerCase()==='i')showReaderSidebar($('reader-sidebar').hidden||state.readerPanel!=='notes','notes');
  if(event.key.toLowerCase()==='f')setFocus(!$('reading-shell').classList.contains('focus-mode'));
  if(['Home','End'].includes(event.key)){event.preventDefault();reader.reader.goTo(event.key==='Home'?1:reader.pdf.numPages);}
  if(['PageUp','PageDown'].includes(event.key)){event.preventDefault();const direction=event.key==='PageDown'?1:-1;if(reader.reader.mode==='continuous')$('document-scroll').scrollBy(0,direction*$('document-scroll').clientHeight*.9);else reader.reader.goTo(reader.reader.page+direction);}
  if(['ArrowLeft','ArrowRight'].includes(event.key)){event.preventDefault();reader.reader.goTo(reader.reader.page+(event.key==='ArrowLeft'?-1:1));}
});
if($('host-settings'))$('host-settings').onclick=()=>adapter.settings?.().catch(error=>toast(error.message));
if($('find-duplicates'))$('find-duplicates').onclick=()=>adapter.cleanup().catch(error=>toast(error.message));
if(adapter.sourceUrl){
  const fallback=document.createElement('button');fallback.textContent='Open in browser';
  fallback.onclick=()=>{closeReaderMenu();adapter.openInBrowser().catch(error=>toast(error.message));};
  if(adapter.openLibrary)document.querySelector('#reading-options .menu-content').append(fallback);
  else{fallback.className='quiet-button';document.querySelector('.sidebar-foot').append(fallback);}
}
if($('save-original'))$('save-original').onclick=()=>savePdf(false);
adapter.onChange=()=>refresh();
adapter.onStatus=message=>{const status=$('host-status');if(status){status.textContent=message==='Fast indexing needs Windows permission. Existing books are available; directory scanning is disabled.'?'Index updates need permission.':message;status.title=message;}};
await refresh();
if(adapter.initialBook)await openBook(adapter.initialBook);
if(adapter.developmentReload){
  $('library-search').value=state.query;
  if(state.view==='library')$('library-content').scrollTop=state.libraryScroll;
  adapter.canDevelopmentReload=()=>!state.busy&&!pickerPending&&!reader?.drawing&&!reader?.selecting&&!reader?.saving&&!ideas.dirty&&!bookmarks.dirty;
  adapter.prepareDevelopmentReload=async()=>{
    if(state.view==='reader'&&!reader.encrypted)await reader.sharedNotes.flush();
    await adapter.progress(state.book);
    return {book:state.view==='reader'?state.book:null,library:{scope:state.scope,folder:state.folder,shelf:state.shelf,status:state.status,query:state.query,filters:state.filters,libraryScroll:state.view==='library'?$('library-content').scrollTop:state.libraryScroll}};
  };
}
adapter.ready?.();
return {refresh,openBook};
}
