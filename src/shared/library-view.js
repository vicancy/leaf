import { defaultSidebarWidth, sidebarWidth } from './sidebar-resize.js';
const preferenceKey = 'leaf-preview-view-v1';

export function readViewPreferences(storage, compact = false) {
  const defaults = { layout:'list', sort:'recent', collapsed:compact, closedFolders:[], expandedFolders:[], libraryWidth:defaultSidebarWidth, readerWidth:300, notesWidth:320, toolbarLayout:'horizontal', toolbarVisible:true, hideWhitespace:false };
  try {
    const saved = JSON.parse(storage.getItem(preferenceKey));
    if (!saved || typeof saved !== 'object') return defaults;
    return {
      layout:['list','grid'].includes(saved.layout) ? saved.layout : defaults.layout,
      sort:['recent','title','added'].includes(saved.sort) ? saved.sort : defaults.sort,
      collapsed:typeof saved.collapsed === 'boolean' ? saved.collapsed : defaults.collapsed,
      libraryWidth:sidebarWidth(saved.libraryWidth, defaults.libraryWidth),
      readerWidth:sidebarWidth(saved.readerWidth, defaults.readerWidth),
      notesWidth:sidebarWidth(saved.notesWidth, defaults.notesWidth),
      toolbarLayout:['horizontal','vertical','compact'].includes(saved.toolbarLayout)?saved.toolbarLayout:defaults.toolbarLayout,
      toolbarVisible:typeof saved.toolbarVisible==='boolean'?saved.toolbarVisible:defaults.toolbarVisible,
      hideWhitespace:typeof saved.hideWhitespace==='boolean'?saved.hideWhitespace:defaults.hideWhitespace,
      closedFolders:Array.isArray(saved.closedFolders) ? [...new Set(saved.closedFolders.filter(folder => typeof folder === 'string'))] : [],
      expandedFolders:Array.isArray(saved.expandedFolders) ? [...new Set(saved.expandedFolders.filter(folder => typeof folder === 'string'))] : [],
    };
  } catch { return defaults; }
}

export function saveViewPreferences(storage, state) {
  storage.setItem(preferenceKey, JSON.stringify({
    layout:state.layout, sort:state.sort, collapsed:state.collapsed, closedFolders:state.closedFolders, expandedFolders:state.expandedFolders,
    libraryWidth:state.libraryWidth, readerWidth:state.readerWidth, notesWidth:state.notesWidth,
    toolbarLayout:state.toolbarLayout, toolbarVisible:state.toolbarVisible,
    hideWhitespace:state.hideWhitespace,
  }));
}

// Clearing a search must not silently take the reader out of a selected shelf.
export function clearLibraryFilters(state) {
  return { ...state, query:'', status:'all', filters:[] };
}

export function emptyLibraryView({ query='', status='all', scope='all', shelf='', folder='', filters=[] }) {
  if (query.trim() || status !== 'all' || filters.length) return {
    title:'No matches', description:'', action:'clear', label:'Clear filters',
  };
  if (shelf) return {
    title:'Empty shelf', description:'', action:'browse', label:'Browse library',
  };
  if (scope === 'favorites') return {
    title:'No favorites', description:'', action:'browse', label:'Browse library',
  };
  if (scope === 'recent') return {
    title:'Nothing opened yet', description:'', action:'browse', label:'Browse library',
  };
  if (scope === 'new') return {title:'No new PDFs',description:'',action:'browse',label:'Browse library'};
  if (scope === 'ignored') return {title:'Nothing ignored',description:'',action:'browse',label:'Browse library'};
  return { title:folder?'Empty folder':'No books yet', description:'', action:'open', label:'Open PDF' };
}

export function bookDetail(book,tags=[]) {
  return [book.source === 'sample' ? 'Sample PDF' : 'PDF', book.pages ? `${book.pages} pages` : '', ...book.tags.slice(0,2).map(id=>tags.find(tag=>tag.id===id)?.name)].filter(Boolean).join(' · ');
}
