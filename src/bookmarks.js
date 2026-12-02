export function normalizeBookmarks(values) {
  if(!Array.isArray(values)||values.length>10000)throw new Error('The bookmark list is invalid.');
  const seen=new Set();
  return values.map(value=>{
    if(!value||!Number.isInteger(value.page)||value.page<1||seen.has(value.page))throw new Error('Each bookmark needs a unique page number.');
    if(typeof value.title!=='string'||typeof value.note!=='string'||value.title.length>200||value.note.length>8000)throw new Error('The bookmark name or note is too long.');
    seen.add(value.page);return {page:value.page,title:value.title.trim()||`Page ${value.page}`,note:value.note.trim()};
  }).sort((a,b)=>a.page-b.page);
}
export function upsertBookmark(items,value){return normalizeBookmarks([...items.filter(item=>item.page!==value.page),value]);}
export function findBookmarks(items,query=''){
  const words=query.normalize('NFKC').toLocaleLowerCase().trim().split(/\s+/).filter(Boolean);
  return items.filter(item=>{const text=`${item.page} ${item.title} ${item.note}`.normalize('NFKC').toLocaleLowerCase();return words.every(word=>text.includes(word));});
}
export function readStoredBookmarks(storage,key){return normalizeBookmarks(JSON.parse(storage.getItem(key)??'[]'));}
export function writeStoredBookmarks(storage,key,items){storage.setItem(key,JSON.stringify(normalizeBookmarks(items)));}
