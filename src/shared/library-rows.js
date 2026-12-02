// Keep unchanged cards and decoded covers when metadata refreshes the library.
// Recreating every cover collapses the grid and clamps its scroll position.
const markupByRow=new WeakMap();

export function updateBookRows(list,markup){
  const template=document.createElement('template');template.innerHTML=markup;
  const existing=new Map([...list.children].map(row=>[row.dataset.book,row]));
  const scroll=list.closest('.library-content'),scrollTop=scroll?.scrollTop;
  let cursor=list.firstElementChild;
  for(let row of [...template.content.children]){
    const previous=existing.get(row.dataset.book),html=row.outerHTML;
    existing.delete(row.dataset.book);
    if(previous&&markupByRow.get(previous)===html)row=previous;
    else{
      markupByRow.set(row,html);
      const cover=previous?.dataset.coverVersion===row.dataset.coverVersion?previous?.querySelector('.book-thumbnail'):null;
      if(cover){row.querySelector('.book-open').prepend(cover);row.classList.add('has-cover');}
      if(previous){if(cursor===previous)cursor=row;previous.replaceWith(row);}
    }
    if(row!==cursor)list.insertBefore(row,cursor);
    cursor=row.nextElementSibling;
  }
  for(const row of existing.values())row.remove();
  if(scroll)scroll.scrollTop=scrollTop;
}
