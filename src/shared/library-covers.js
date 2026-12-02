// Only request visible books, one at a time. A missing/failed cover adds no UI.
export function createLibraryCovers(root,load) {
  let generation=0,running=false;
  const pending=new Map();
  const observer=load ? new IntersectionObserver(entries=>{
    for(const entry of entries) {
      if(entry.isIntersecting)pending.set(entry.target,generation);
      else pending.delete(entry.target);
    }
    pump();
  },{root}) : null;
  async function pump() {
    if(running)return;running=true;
    try {
      while(pending.size) {
        const [row,version]=pending.entries().next().value;pending.delete(row);observer.unobserve(row);
        if(!row.isConnected||version!==generation)continue;
        try {
          const source=await load(row.dataset.book);
          if(!source||!row.isConnected||version!==generation)continue;
          const img=new Image();img.alt='';img.className='book-thumbnail';img.src=source;
          await img.decode();
          if(!row.isConnected||version!==generation)continue;
          row.querySelector('.book-open').prepend(img);row.classList.add('has-cover');
        } catch { /* Keep the title and controls usable without an image. */ }
      }
    } finally {running=false;}
  }
  return {
    clear(){generation++;pending.clear();observer?.disconnect();},
    observe(rows){if(observer)for(const row of rows)if(!row.querySelector('.book-thumbnail'))observer.observe(row);},
  };
}
