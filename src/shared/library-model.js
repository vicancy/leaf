import { catalogNameKey } from './name-key.js';
import { searchText, searchTerms } from './library-search.js';
const normalize = value => String(value ?? '').normalize('NFKC').toLocaleLowerCase();
const folderKey = value => normalize(value).replaceAll('\\', '/').replace(/\/+$/, '');

export function readingStatus(book) {
  return book.finished ? 'finished' : book.lastOpened ? 'reading' : 'unread';
}

export function filterBooks(books, { query = '', scope = 'all', folder = '', shelf = '', status = 'all', sort = 'recent', filters = [] } = {}, tagCatalog = []) {
  const words = searchTerms(query);
  const parent = folderKey(folder);
  const tags=filters.filter(filter=>filter.kind==='tag').map(filter=>filter.value);
  const shelves=filters.filter(filter=>filter.kind==='shelf').map(filter=>filter.value);
  const states=filters.filter(filter=>filter.kind==='status').map(filter=>filter.value);
  // OR within each field; AND across tag, shelf, status and the navigation scope.
  const tagNames=new Map(tagCatalog.map(tag=>[tag.id,tag.name]));
  return books.filter(book => {
    if (scope === 'favorites' && !book.favorite) return false;
    if (scope === 'recent' && !book.lastOpened) return false;
    if (shelf && !book.shelves.includes(shelf)) return false;
    const path = folderKey(book.folder);
    if (parent && path !== parent && !path.startsWith(parent + '/')) return false;
    if (status !== 'all' && readingStatus(book) !== status) return false;
    if (states.length && !states.includes(readingStatus(book))) return false;
    if (shelves.length && !shelves.some(id=>id?book.shelves.includes(id):book.shelves.length===0)) return false;
    if (tags.length && !tags.some(id=>id?book.tags.includes(id):book.tags.length===0)) return false;
    const haystack = searchText([book.title, book.filename, book.folder, ...book.tags.map(id=>tagNames.get(id)||'')].join(' '));
    return words.every(word => haystack.includes(word));
  }).sort((a, b) => sort === 'title'
    ? a.title.localeCompare(b.title, undefined, { numeric:true })
    : sort === 'added' ? b.added - a.added
    : (b.lastOpened || 0) - (a.lastOpened || 0) || a.title.localeCompare(b.title));
}

export function createShelf(shelves, name, id) {
  const clean = name.trim();
  if (!clean) throw new Error('Give your shelf a name.');
  if ([...clean].length>60) throw new Error('Use 60 characters or fewer.');
  if (shelves.some(shelf => catalogNameKey(shelf.name) === catalogNameKey(clean))) throw new Error('A shelf with this name already exists.');
  return [...shelves, { id, name:clean }];
}

export function readLibrary(storage, key, fallback) {
  try {
    const value = JSON.parse(storage.getItem(key));
    if ([1,2].includes(value?.version) && Array.isArray(value.books) && Array.isArray(value.shelves)
      && value.books.every(book => typeof book.id === 'string' && typeof book.title === 'string' && Array.isArray(book.tags) && Array.isArray(book.shelves))) return value;
  } catch { /* A missing/corrupt preview must still open to a usable library. */ }
  return structuredClone(fallback);
}
