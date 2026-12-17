import { canvasResolution } from '../page-clarity.js';
import { noteAnchor } from '../notes.js';
import { drawPageMarks, svg } from './page-marks.js';

const labels={
  title:'Print PDF',pages:'Pages',all:'All pages',current:'Current page',custom:'Custom range',
  range:'Page range',invalid:'Enter valid page numbers or ranges, for example 1-3, 5.',
  next:'Print…',cancel:'Cancel',preparing:'Preparing pages',denied:'This PDF does not allow printing.',
};

export function parsePrintPages(input,total) {
  const pages=new Set();
  for(const part of input.split(/[,，]/)) {
    const match=/^\s*(\d+)\s*(?:-\s*(\d+)\s*)?$/.exec(part);
    if(!match)return null;
    const first=Number(match[1]),last=Number(match[2]??match[1]);
    if(first<1||last<first||last>total)return null;
    for(let page=first;page<=last;page++)pages.add(page);
  }
  return [...pages].sort((a,b)=>a-b);
}

// Select before rendering: printing a single page in a long book should cost one render.
function choosePages(dialog,total,current,controller) {
  dialog.id='print-dialog';
  dialog.setAttribute('aria-labelledby','print-title');
  dialog.innerHTML=`<form>
    <h2 id="print-title">${labels.title}</h2>
    <div class="print-options">
      <label for="print-pages">${labels.pages}</label>
      <select id="print-pages">
        <option value="all">${labels.all} (${total})</option>
        <option value="current">${labels.current} (${current})</option>
        <option value="custom">${labels.custom}</option>
      </select>
      <input id="print-range" aria-label="${labels.range}" placeholder="1-3, 5" autocomplete="off" hidden>
    </div>
    <div class="print-progress" hidden><span role="status"></span><progress value="0" aria-label="${labels.preparing}"></progress></div>
    <div class="dialog-actions"><button type="button" class="quiet-button">${labels.cancel}</button>
      <button type="submit" class="primary-button">${labels.next}</button></div>
  </form>`;
  const select=dialog.querySelector('select'),range=dialog.querySelector('input');
  const cancel=dialog.querySelector('[type=button]');
  select.onchange=()=>{
    range.disabled=range.hidden=select.value!=='custom';
    if(!range.hidden)range.focus();
  };
  range.oninput=()=>range.setCustomValidity('');
  return new Promise(resolve=>{
    cancel.onclick=()=>{controller.abort();resolve(null);};
    dialog.oncancel=event=>{event.preventDefault();cancel.click();};
    dialog.querySelector('form').onsubmit=event=>{
      event.preventDefault();
      const pages=select.value==='all'?Array.from({length:total},(_,i)=>i+1)
        :select.value==='current'?[current]:parsePrintPages(range.value,total);
      if(!pages){range.setCustomValidity(labels.invalid);range.reportValidity();return;}
      dialog.querySelector('.print-options').hidden=true;
      dialog.querySelector('[type=submit]').hidden=true;
      dialog.querySelector('.print-progress').hidden=false;
      cancel.focus();resolve(pages);
    };
    dialog.showModal();
  });
}

async function renderSheet(page,canvas,marks,signal) {
  const viewport=page.getViewport({scale:1});
  const {width,height,transform}=canvasResolution(viewport,150/72);
  canvas.width=width;canvas.height=height;
  const task=page.render({canvasContext:canvas.getContext('2d'),viewport,transform,intent:'print'});
  const cancel=()=>task.cancel();
  signal.addEventListener('abort',cancel);
  try{await task.promise;}
  finally{signal.removeEventListener('abort',cancel);}
  signal.throwIfAborted();
  const blob=await new Promise(resolve=>canvas.toBlob(resolve));
  if(!blob)throw new Error('Could not prepare the page image.');
  signal.throwIfAborted();

  const sheet=document.createElement('div'),image=new Image();
  sheet.style.setProperty('--sheet-height',viewport.height+'pt');
  image.src=URL.createObjectURL(blob);
  sheet.append(image);
  try {
    await image.decode();
    if(marks.length) {
      const layer=svg('svg',{viewBox:`0 0 ${viewport.width} ${viewport.height}`});
      drawPageMarks(layer,viewport,marks);
      // Print the position of point notes, not private comment text or editor controls.
      for(const mark of marks)if(mark.type==='note'&&!mark.needsReview) {
        const anchor=noteAnchor(mark,viewport);
        if(anchor)layer.append(svg('path',{transform:`translate(${anchor.join(' ')})`,fill:mark.color,stroke:'#555','stroke-width':1,
          d:'M1 1H19V13L13 19H1Z M13 19V13H19 M5 6H15 M5 10H13'}));
      }
      sheet.append(layer);
    }
    return {sheet,size:`${viewport.width}pt ${viewport.height}pt`};
  }catch(error){URL.revokeObjectURL(image.src);throw error;}
}

export async function printPdf({pdf,currentPage,marks=[]}) {
  const permissions=await pdf.getPermissions?.();
  // Bit 3 is the PDF print permission, independent of whether the file can be edited.
  if(pdf.canPrint===false||(permissions&&!permissions.has(0x04)))throw new Error(labels.denied);
  const controller=new AbortController(),{signal}=controller;
  const dialog=document.createElement('dialog'),output=document.createElement('div');
  const canvas=document.createElement('canvas'),style=document.createElement('style');
  output.id='leaf-print-pages';
  document.body.append(dialog);
  try {
    const pages=await choosePages(dialog,pdf.numPages,currentPage,controller);
    if(!pages)return;
    const progress=dialog.querySelector('progress'),status=dialog.querySelector('[role=status]');
    progress.max=pages.length;
    const formats=new Map();
    for(const number of pages) {
      signal.throwIfAborted();
      status.textContent=`${labels.preparing} · ${progress.value+1} / ${pages.length}`;
      const page=await pdf.getPage(number);
      signal.throwIfAborted();
      const {sheet,size}=await renderSheet(page,canvas,marks.filter(mark=>mark.page===number),signal);
      if(!formats.has(size))formats.set(size,'leaf'+formats.size);
      sheet.style.page=formats.get(size);
      output.append(sheet);
      progress.value++;
    }
    signal.throwIfAborted();
    // A named page per paper format preserves mixed orientation and page sizes.
    style.textContent=Array.from(formats,([size,name])=>`@page ${name}{size:${size};margin:0}`).join('\n');
    document.head.append(style);
    dialog.close();
    document.body.append(output);
    await window.print();
  }catch(error){
    if(!signal.aborted)throw error;
  }finally{
    dialog.close();dialog.remove();style.remove();output.remove();
    for(const image of output.querySelectorAll('img'))URL.revokeObjectURL(image.src);
    canvas.width=canvas.height=0;
  }
}
