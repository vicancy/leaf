import { readLibrary } from '../shared/library-model.js';
import { readStoredBookmarks, writeStoredBookmarks } from '../bookmarks.js';
import { ensureTagCatalog } from '../shared/library-management.js';

const key = 'leaf-web-preview-library-v1';
const entries = [
  ['quiet', 'The quiet art of reading', 'Leaf reading room', 'Documents/Essays', ['reading-list'], ['Reading', 'Essays'], 'sand', 1, 'sample.pdf'],
  ['attention', 'On paying attention', 'Notes on an ordinary day', 'Documents/Essays', ['reading-list'], ['Essays'], 'clay', 0, 'samples/attention.pdf'],
  ['margins', 'A life in the margins', 'A small collection of thoughts', 'Documents/Essays', ['inspiration'], ['Notes', 'Writing'], 'blue', 1, 'samples/margins.pdf'],
  ['walking', 'The shape of a walk', 'Field notes, no. 01', 'Documents/Field notes', ['inspiration'], ['Outdoors'], 'oat', 0, 'samples/walking.pdf'],
  ['systems', 'Small systems, better days', 'A working notebook', 'Documents/Research', ['reference'], ['Research', 'Habits'], 'plum', 0, 'samples/systems.pdf'],
  ['light', 'An afternoon of light', 'Observations from a window', 'Downloads', [], ['Photography'], 'ochre', 0, 'samples/light.pdf'],
  ['space', 'Making room', 'On keeping what matters', 'Downloads', ['reading-list'], ['Design'], 'stone', 0, 'samples/space.pdf'],
];
const tags=[...new Set(entries.flatMap(entry=>entry[5]))].map(name=>({id:name,name}));
const seed = { version:2, tags, shelves:[{id:'reading-list',name:'Reading list'},{id:'inspiration',name:'Inspiration'},{id:'reference',name:'Reference'}], books:entries.map(([id,title,subtitle,folder,shelves,tags,cover,page,url], i) => ({id,title,subtitle,folder,shelves,tags,cover,page,url,filename:`${title}.pdf`,pages:2,favorite:i===0||i===2,finished:false,added:100-i,lastOpened:page ? 100-i : 0,source:'sample'})) };

function database() {
  return new Promise((resolve,reject) => {
    const request = indexedDB.open('leaf-web-preview',1);
    request.onupgradeneeded = () => request.result.createObjectStore('files');
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  });
}
async function fileStore(mode, operation) {
  const db = await database();
  try {
    return await new Promise((resolve,reject) => {
      const transaction = db.transaction('files',mode);
      const request = operation(transaction.objectStore('files'));
      transaction.oncomplete = () => resolve(request.result);
      transaction.onerror = () => reject(transaction.error);
      transaction.onabort = () => reject(transaction.error || new Error('File storage was interrupted.'));
    });
  } finally { db.close(); }
}

// Preview-only adapter. The shared UI never scans the disk or opens SQLite.
// Desktop and extension adapters will supply these operations through their hosts.
export class PreviewAdapter {
  homeUrl='preview.html';previewLabel='Preview';
  kind='preview';
  constructor() { this.library = ensureTagCatalog(readLibrary(localStorage,key,seed)); }
  save() { localStorage.setItem(key,JSON.stringify(this.library)); }
  async open(book) {
    if (book.source === 'sample') {
      const response = await fetch(new URL('../'+book.url,import.meta.url));
      if (!response.ok) throw new Error('The sample document is unavailable. Rebuild the preview and try again.');
      return new Uint8Array(await response.arrayBuffer());
    }
    const file = await fileStore('readonly',store => store.get(book.id));
    if (!file) throw new Error('This browser no longer has the file. Open the PDF again.');
    return new Uint8Array(await file.arrayBuffer());
  }
  async import(file) {
    const id = `local-${file.name}-${file.size}-${file.lastModified}`;
    await fileStore('readwrite',store => store.put(file,id));
    let book = this.library.books.find(book => book.id === id);
    if (!book) {
      book = { id, title:file.name.replace(/\.pdf$/i,''),filename:file.name,subtitle:'Local PDF',folder:'Opened files',shelves:[],tags:[],cover:'sand',page:1,pages:0,favorite:false,finished:false,added:Date.now(),lastOpened:0,source:'local' };
      this.library.books.push(book);this.save();
    }
    return book;
  }
  draft(id) {
    try { const value=JSON.parse(localStorage.getItem('leaf-preview-draft-'+id));return Array.isArray(value)?value:[]; } catch { return []; }
  }
  saveDraft(id,marks) { localStorage.setItem('leaf-preview-draft-'+id,JSON.stringify(marks)); }
  bookmarks(id){return readStoredBookmarks(localStorage,'leaf-preview-bookmarks-'+id);}
  saveBookmarks(id,items){writeStoredBookmarks(localStorage,'leaf-preview-bookmarks-'+id,items);}
}
