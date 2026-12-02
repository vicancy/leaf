import { catalogNameKey } from './name-key.js';
export const tagKey = catalogNameKey;
const palette=['#e9e1ce','#e5dde9','#dfe5ec','#eddfda','#e7e5db'];
export const validTagColor = color => /^#[\da-f]{6}$/i.test(color);

export function ensureTagCatalog(library, makeId = name => 'legacy-tag:'+encodeURIComponent(tagKey(name))) {
  const tags=(library.tags || []).filter(tag => tag?.id && tagKey(tag.name)).map(tag => ({...tag,color:validTagColor(tag.color)?tag.color:palette[0]}));
  if(library.version===2)return {...library,tags};
  // v1 browser/preview storage used tag names. Convert at this boundary only.
  const books=library.books.map(book=>({...book,tags:book.tags.map(name=>{
    let tag=tags.find(tag=>tagKey(tag.name)===tagKey(name));
    if(!tag){tag={id:makeId(name),name:name.trim(),color:palette[tags.length%palette.length]};tags.push(tag);}
    return tag.id;
  })}));
  return {...library,version:2,tags,books};
}

function replaceBook(library,id,change) {
  if(!library.books.some(book=>book.id===id))throw new Error('Book not found.');
  return {...library,books:library.books.map(book=>book.id===id?change(book):book)};
}

export function setBookTag(library,bookId,tagId,selected) {
  const tag=library.tags.find(tag=>tag.id===tagId);
  if(!tag)throw new Error('Tag not found.');
  return replaceBook(library,bookId,book=>({...book,tags:[...book.tags.filter(id=>id!==tagId),...(selected?[tagId]:[])]}));
}

export function createTag(library,name,id) {
  name=name.trim();
  if(!name)throw new Error('Enter a tag name.');
  if([...name].length>60)throw new Error('Use 60 characters or fewer.');
  if(library.tags.some(tag=>tagKey(tag.name)===tagKey(name)))throw new Error('Tag already exists.');
  return {...library,tags:[...library.tags,{id,name,color:palette[library.tags.length%palette.length]}]};
}

export function renameTag(library,id,name) {
  const current=library.tags.find(tag=>tag.id===id);
  if(!current)throw new Error('Tag not found.');
  name=name.trim();
  if(!name||[...name].length>60)throw new Error('Use a name of 1–60 characters.');
  if(library.tags.some(tag=>tag.id!==id&&tagKey(tag.name)===tagKey(name)))throw new Error('Tag already exists.');
  return {...library,tags:library.tags.map(tag=>tag.id===id?{...tag,name}:tag)};
}

export function colorTag(library,id,color) {
  if(!validTagColor(color))throw new Error('Choose a valid color.');
  return {...library,tags:library.tags.map(tag=>tag.id===id?{...tag,color}:tag)};
}

export function deleteTag(library,id) {
  const tag=library.tags.find(tag=>tag.id===id);
  if(!tag)throw new Error('Tag not found.');
  return {...library,tags:library.tags.filter(tag=>tag.id!==id),books:library.books.map(book=>({...book,tags:book.tags.filter(tagId=>tagId!==id)}))};
}

export function setBookShelf(library,bookId,shelfId,selected) {
  if(!library.shelves.some(shelf=>shelf.id===shelfId))throw new Error('Shelf not found.');
  return replaceBook(library,bookId,book=>({...book,shelves:[...book.shelves.filter(id=>id!==shelfId),...(selected?[shelfId]:[])]}));
}

export function moveBook(library,bookId,targetShelf,fromShelf='') {
  if(!library.shelves.some(shelf=>shelf.id===targetShelf))throw new Error('Shelf not found.');
  return replaceBook(library,bookId,book=>({...book,shelves:[...new Set([...(fromShelf?book.shelves.filter(id=>id!==fromShelf):[]),targetShelf])]}));
}

export function toggleFilter(filters,kind,value) {
  const exists=filters.some(filter=>filter.kind===kind&&filter.value===value);
  return exists?filters.filter(filter=>filter.kind!==kind||filter.value!==value):[...filters,{kind,value}];
}

// Every inline edit is atomic with respect to localStorage; a failed save cannot
// leave the UI displaying a change that will disappear after reloading.
export function commitLibraryUpdate(adapter,next) {
  const previous=adapter.library;
  adapter.library=next;
  try{adapter.save();}catch(error){adapter.library=previous;throw error;}
  return next;
}

export function tagInk(color) {
  if(!validTagColor(color))return '#242424';
  const c=[1,3,5].map(i=>parseInt(color.slice(i,i+2),16)/255).map(v=>v<=.04045?v/12.92:((v+.055)/1.055)**2.4);
  const luminance=c[0]*.2126+c[1]*.7152+c[2]*.0722;
  if((luminance+.05)/(.01764+.05)>=4.5)return '#242424';
  return luminance>.179?'#000000':'#ffffff';
}
