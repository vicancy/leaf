import { DocumentReader } from '../document-reader.js';
import { exportAnnotatedPdf, readPdfIdeas } from '../pdf-annotations.js';
import { collectIdeas, parseTags } from '../ideas.js';
import { bindHandPan } from '../hand-pan.js';
import { regionNote, noteAnchor, isNote } from '../notes.js';
import { icon } from './icons.js';

const svg = (tag,attributes) => {
  const node=document.createElementNS('http://www.w3.org/2000/svg',tag);
  for(const [key,value] of Object.entries(attributes)) node.setAttribute(key,value);
  return node;
};
let engine;
async function pdfEngine() {
  engine ||= import('../vendor/pdf.mjs').then(pdfjs => {
    pdfjs.GlobalWorkerOptions.workerSrc=new URL('../vendor/pdf.worker.mjs',import.meta.url).href;
    return pdfjs;
  }).catch(error => { engine=null;throw error; });
  return engine;
}
let pdfLib;
async function exportEngine() {
  if(globalThis.PDFLib) return globalThis.PDFLib;
  pdfLib ||= new Promise((resolve,reject) => {
    const script=document.createElement('script');script.src=new URL('../vendor/pdf-lib.min.js',import.meta.url).href;
    script.onload=()=>resolve(globalThis.PDFLib);script.onerror=()=>{script.remove();pdfLib=null;reject(new Error('The export engine could not be loaded.'));};document.head.append(script);
  });
  return pdfLib;
}

export class WebReader {
  constructor({container,pages,onProgress,onMarks,onError,onCompose,onIdea,onSelection,onDraw,canCompose,requestPassword}) {
    Object.assign(this,{container,pages,onProgress,onMarks,onError,onCompose,onIdea,onSelection,onDraw,canCompose,requestPassword});
    this.tool='select';this.color='#e3b552';this.penWidth=2.5;this.marks=[];this.existing=[];this.undoStack=[];this.redoStack=[];
    this.clarityEnabled=!!document.getElementById('leaf-page-clarity');
    this.pan=bindHandPan({container,enabled:()=>this.tool==='hand',allowed:()=>!!this.pdf&&!this.drawing&&!this.capturing,onEnd:()=>this.reader?.schedule()});
    window.addEventListener('pointerup',()=>setTimeout(()=>{this.selecting=false;this.reader?.schedule();},0));
    window.addEventListener('pointercancel',()=>{this.selecting=false;this.reader?.schedule();});
    document.addEventListener('selectionchange',()=>{
      const selection=window.getSelection();if(!selection?.rangeCount||selection.isCollapsed)this.onSelection?.(null);
    });
  }
  async close(){
    await this.sharedNotes?.close();
    this.reader?.clear();const task=this.task;
    this.task=null;this.pdf=null;this.source=null;this.existing=[];this.marks=[];this.undoStack=[];this.redoStack=[];this.textCache=new Map();
    this.encrypted=false;this.annotationsReadOnly=false;this.notesReadOnlyReason=null;
    await task?.destroy();
  }
  async open(bytes,marks=[],page=1) {
    const pdfjs=await pdfEngine();
    this.encrypted=false;
    const task=pdfjs.getDocument({data:bytes.slice(),isEvalSupported:false,useWasm:false,cMapUrl:new URL('../vendor/cmaps/',import.meta.url).href,cMapPacked:true,standardFontDataUrl:new URL('../vendor/standard_fonts/',import.meta.url).href});
    task.onPassword=async(update,reason)=>{
      this.encrypted=true;
      const password=await this.requestPassword(reason===pdfjs.PasswordResponses.INCORRECT_PASSWORD);
      if(password===null) await task.destroy();else update(password);
    };
    let pdf,existing=[];
    try {
      pdf=await task.promise;await pdf.getPage(1);
      if(!this.encrypted){
        const lib=await exportEngine();
        try{existing=readPdfIdeas(await lib.PDFDocument.load(bytes),lib);}
        catch(error){if(/encrypt/i.test(error.message))this.encrypted=true;else throw error;}
      }
    }
    catch(error) {await task.destroy();throw error;}
    this.reader?.clear();await this.task?.destroy();this.task=task;this.pdf=pdf;this.source=bytes;
    this.existing=existing;this.marks=this.encrypted?[]:marks;this.undoStack=[];this.redoStack=[];this.textCache=new Map();
    if(!this.reader) this.reader=new DocumentReader({container:this.container,pages:this.pages,pdfjs,onCreate:view=>this.bindPage(view),onActive:view=>this.onProgress(view,pdf.numPages),onRender:view=>this.draw(view),onError:this.onError,isLocked:()=>this.isInteractionLocked()});
    this.reader.clarityEnabled=this.clarityEnabled;
    // The callback must refer to the current document after switching books.
    this.reader.onActive=view=>this.onProgress(view,this.pdf.numPages);
    this.setTool('select');await this.reader.open(pdf,page);this.onMarks(this.marks);
  }
  isInteractionLocked() {return !!(this.drawing||this.selecting||this.capturing||this.pan.active);}
  setTool(tool) {
    if(this.capturing||(this.saving&&tool!=='select'))return false;
    if((this.encrypted||this.annotationsReadOnly) && !['select','hand'].includes(tool)) {this.onError(new Error('This PDF is read-only.'));return false;}
    if(!['select','hand','highlight','underline','ink','note'].includes(tool))return false;
    const selection=tool==='note'?this.selectedNote():null;
    if(selection&&!this.canCompose())return false;
    this.cancelDrawing();this.pan.cancel();
    this.tool=tool;
    this.container.dataset.tool=tool;
    this.reader?.views.forEach(view=>view.element.dataset.tool=tool);
    window.getSelection()?.removeAllRanges();this.onSelection?.(null);
    if(selection)this.onCompose(selection);return true;
  }
  changed() {this.draw();this.onMarks(this.marks);}
  get ideas() {return collectIdeas(this.existing,this.marks);}
  updateIdea(id,values) {
    if(this.sharedNotes)return this.sharedNotes.update(id,values);
    if(this.encrypted||this.annotationsReadOnly||this.saving)return;
    const idea=this.ideas.find(value=>value.id===id);if(!idea)return;
    const tags=parseTags(values.tags??idea.tags??[]),comment=idea.type==='FreeText'?idea.comment:values.comment;
    if(comment===idea.comment&&JSON.stringify(tags)===JSON.stringify(idea.tags||[]))return;
    const updated=idea.existing?{id,type:'existing',page:idea.page,annotationIndex:idea.annotationIndex,tags,updated:Date.now(),...(idea.type==='FreeText'?{}:{comment})}:{...idea,comment,tags,updated:Date.now()};
    this.undoStack.push(this.marks);this.redoStack=[];
    const index=this.marks.findIndex(mark=>mark.id===id);
    this.marks=index<0?[...this.marks,updated]:this.marks.map(mark=>mark.id===id?updated:mark);this.changed();
  }
  add(mark) {
    if(this.sharedNotes)return this.sharedNotes.add(mark);
    if(this.encrypted||this.annotationsReadOnly||this.saving)return;
    this.undoStack.push(this.marks);this.redoStack=[];
    const now=Date.now(),added={id:crypto.randomUUID(),created:now,updated:now,tags:[],color:this.color,...mark};
    this.marks=[...this.marks,added];this.changed();return added;
  }
  remove(id) {if(this.sharedNotes)return this.sharedNotes.remove(id);if(this.encrypted||this.annotationsReadOnly||!this.marks.some(mark=>mark.id===id&&mark.type!=='existing'))return;this.undoStack.push(this.marks);this.redoStack=[];this.marks=this.marks.filter(mark=>mark.id!==id);this.changed();}
  undo() {if(this.sharedNotes)return this.sharedNotes.undo();if(this.saving||this.drawing||this.capturing||!this.undoStack.length)return;this.redoStack.push(this.marks);this.marks=this.undoStack.pop();this.changed();}
  redo() {if(this.sharedNotes)return this.sharedNotes.redo();if(this.saving||this.drawing||this.capturing||!this.redoStack.length)return;this.undoStack.push(this.marks);this.marks=this.redoStack.pop();this.changed();}
  draw(view) {
    if(!view){this.reader?.views.filter(view=>view.ready).forEach(view=>this.draw(view));return;}
    if(!view.ready||!view.viewport)return;
    const screen=point=>view.viewport.convertToViewportPoint(...point);
    view.marks.replaceChildren();view.pins.replaceChildren();
    for(const mark of [...this.marks,...(this.notePreview?[this.notePreview]:[])].filter(mark=>mark.page===view.number&&!mark.needsReview&&!this.notesReadOnlyReason)) {
      if(mark.type==='highlight'||mark.type==='underline') for(const quad of mark.quads) {
        const [tl,tr,bl,br]=quad.map(screen);
        view.marks.append(mark.type==='highlight'?svg('polygon',{points:[tl,tr,br,bl].map(p=>p.join(',')).join(' '),fill:mark.color,opacity:mark.opacity??.35}):svg('line',{x1:bl[0],y1:bl[1],x2:br[0],y2:br[1],stroke:mark.color,'stroke-width':1.3*view.scale}));
      }
      else if(mark.type==='ink')for(const path of mark.paths||[mark.points])view.marks.append(svg('polyline',{points:path.map(screen).map(p=>p.join(',')).join(' '),fill:'none',stroke:mark.color,'stroke-width':mark.width*view.scale*(view.viewport.userUnit||1),'stroke-linecap':'round','stroke-linejoin':'round'}));
      else if(mark.type==='screenshot') {
        const [x,y]=screen([mark.rect[0],mark.rect[1]]),[right,bottom]=screen([mark.rect[2],mark.rect[3]]);
        view.marks.append(svg('rect',{x:Math.min(x,right),y:Math.min(y,bottom),width:Math.abs(right-x),height:Math.abs(bottom-y),fill:'none',stroke:mark.color,'stroke-width':view.scale}));
      }
    }
    for(const idea of this.ideas.filter(idea=>idea.page===view.number&&isNote(idea)&&!idea.needsReview&&!this.notesReadOnlyReason)) {
      const anchor=noteAnchor(idea,view.viewport);if(!anchor)continue;
      const [x,y]=anchor,pin=document.createElement('button');pin.className='note-pin';pin.innerHTML=icon('note');pin.title=idea.comment||'Open note';pin.setAttribute('aria-label',`Note: ${idea.comment||'Open note'}`);pin.setAttribute('aria-expanded',String(this.activeNoteId===idea.id));pin.style.left=x+'px';pin.style.top=y+'px';pin.style.setProperty('--note-color',idea.color);pin.dataset.noteId=idea.id;
      pin.onclick=()=>this.onIdea(idea.id);view.pins.append(pin);
    }
    this.onDraw?.();
  }
  cancelDrawing(){const drawing=this.drawing;if(!drawing)return false;this.drawing=null;this.draw(drawing.view);for(const layer of [drawing.view.marks,drawing.view.element])if(layer.hasPointerCapture(drawing.pointerId))layer.releasePointerCapture(drawing.pointerId);this.reader?.schedule();return true;}
  previewNote(note){this.notePreview=note;this.draw();}
  point(event,view) {const rect=view.element.getBoundingClientRect();return [Math.max(0,Math.min(rect.width,event.clientX-rect.left)),Math.max(0,Math.min(rect.height,event.clientY-rect.top))];}
  selectedNote(view) {
    const selection=window.getSelection();if(!selection?.rangeCount||selection.isCollapsed)return null;
    const range=selection.getRangeAt(0);
    view||=this.reader?.views.find(value=>value.ready&&value.text.contains(range.commonAncestorContainer));
    if(!view?.ready||!view.text.contains(range.commonAncestorContainer))return null;
    const text=selection.toString().trim();if(!text)return null;
    const rect=view.element.getBoundingClientRect(),convert=(x,y)=>view.viewport.convertToPdfPoint(x-rect.left,y-rect.top);
    const rects=Array.from(range.getClientRects()).filter(r=>r.width>1&&r.height>2).map(r=>({left:Math.max(r.left,rect.left),right:Math.min(r.right,rect.right),top:Math.max(r.top,rect.top),bottom:Math.min(r.bottom,rect.bottom)})).filter(r=>r.right>r.left&&r.bottom>r.top);
    const unique=rects.filter((r,i)=>!rects.slice(0,i).some(a=>Math.abs(a.left-r.left)<1&&Math.abs(a.right-r.right)<1&&Math.abs(a.top-r.top)<1&&Math.abs(a.bottom-r.bottom)<1));
    return unique.length?{type:'highlight',text,color:this.color,page:view.number,quads:unique.map(r=>[convert(r.left,r.top),convert(r.right,r.top),convert(r.left,r.bottom),convert(r.right,r.bottom)])}:null;
  }
  capture(view) {
    if(!['select','note','highlight','underline'].includes(this.tool)||this.encrypted||this.annotationsReadOnly||this.saving)return;
    const note=this.selectedNote(view);if(!note){this.onSelection?.(null);return;}
    if(this.tool==='select'){this.onSelection?.(note);return;}
    if(this.tool==='note'){if(!this.canCompose())return;this.onCompose(note);}
    else this.add({...note,type:this.tool});
    const selection=window.getSelection();
    selection.removeAllRanges();
  }
  bindPage(view) {
    view.element.dataset.tool=this.tool;
    view.element.addEventListener('pointerdown',event=>{
      if(event.button!==0||!view.ready)return;
      if(event.target.closest('.note-pin'))return;
      if(this.tool==='note'&&!event.target.closest('.textLayer span')){
        event.preventDefault();if(!this.canCompose()||this.encrypted||this.annotationsReadOnly||this.saving||this.drawing)return;
        const start=this.point(event,view),element=svg('rect',{class:'note-selection',x:start[0],y:start[1],width:0,height:0,fill:this.color,'fill-opacity':.3,stroke:this.color,'stroke-width':1});
        view.element.setPointerCapture(event.pointerId);view.marks.append(element);this.drawing={kind:'region',view,pointerId:event.pointerId,start,end:start,element,color:this.color};return;
      }
      if(['select','highlight','underline','note'].includes(this.tool))this.selecting=true;
    });
    view.text.addEventListener('pointerup',()=>setTimeout(()=>this.capture(view),0));
    view.marks.addEventListener('pointerdown',async event=>{
      if(event.button!==0||!view.ready||this.drawing||this.capturing||this.encrypted||this.annotationsReadOnly||this.saving)return;
      if(this.tool!=='ink')return;
      event.preventDefault();view.marks.setPointerCapture(event.pointerId);
      const point=this.point(event,view),color='#'+[1,3,5].map(i=>Math.round(parseInt(this.color.slice(i,i+2),16)*.65).toString(16).padStart(2,'0')).join(''),width=this.penWidth,element=svg('polyline',{points:point.join(','),fill:'none',stroke:color,'stroke-width':width*view.scale,'stroke-linecap':'round','stroke-linejoin':'round'});
      view.marks.append(element);this.drawing={view,pointerId:event.pointerId,points:[point],element,color,width};
    });
    view.element.addEventListener('pointermove',event=>{
      const drawing=this.drawing;if(!drawing||event.pointerId!==drawing.pointerId)return;
      if(drawing.kind==='region'){
        drawing.end=this.point(event,view);const [x,y]=drawing.start,[right,bottom]=drawing.end;
        for(const [key,value]of Object.entries({x:Math.min(x,right),y:Math.min(y,bottom),width:Math.abs(right-x),height:Math.abs(bottom-y)}))drawing.element.setAttribute(key,value);return;
      }
      for(const item of event.getCoalescedEvents?.()||[event]) {
        const point=this.point(item,view),last=drawing.points.at(-1);
        if(Math.hypot(point[0]-last[0],point[1]-last[1])>.65)drawing.points.push(point);
      }
      drawing.element.setAttribute('points',drawing.points.map(point=>point.join(',')).join(' '));
    });
    const finish=(event,cancel=false)=>{
      const drawing=this.drawing;if(!drawing||event.pointerId!==drawing.pointerId)return;this.drawing=null;
      if(cancel){this.draw(view);this.reader.schedule();return;}
      if(drawing.kind==='region'){
        drawing.element.remove();const note=regionNote(view.viewport,drawing.start,this.point(event,view),drawing.color,view.number);
        if(note)this.onCompose(note);this.reader.schedule();return;
      }
      if(drawing.points.length===1)drawing.points.push([drawing.points[0][0]+.1,drawing.points[0][1]+.1]);
      this.add({type:'ink',page:view.number,color:drawing.color,width:drawing.width,points:drawing.points.map(point=>view.viewport.convertToPdfPoint(...point))});this.reader.schedule();
    };
    view.element.addEventListener('pointerup',event=>finish(event));
    view.element.addEventListener('pointercancel',event=>finish(event,true));
    view.element.addEventListener('lostpointercapture',event=>finish(event,true));
  }
  async findText(query) {
    const pdf=this.pdf,needle=query.normalize('NFKC').toLocaleLowerCase().trim(),matches=[];this.textCache||=new Map();
    if(!needle)return matches;
    for(let page=1;page<=pdf.numPages;page++) {
      if(pdf!==this.pdf)throw new Error('The document changed.');
      let text=this.textCache.get(page);
      if(text===undefined){const content=await(await pdf.getPage(page)).getTextContent();text=(Array.isArray(content)?content.map(g=>g.text):content.items.map(item=>item.str)).join('').normalize('NFKC').toLocaleLowerCase();this.textCache.set(page,text);}
      if(text.includes(needle))matches.push(page);
    }
    return matches;
  }
  async outline() {
    if(Array.isArray(this.pdf.outline))return this.pdf.outline;
    const entries=[],pdf=this.pdf;
    async function visit(nodes,depth=0){for(const node of nodes||[]){try{const dest=typeof node.dest==='string'?await pdf.getDestination(node.dest):node.dest;if(dest){const page=typeof dest[0]==='number'?dest[0]+1:await pdf.getPageIndex(dest[0])+1;entries.push({title:node.title,page,depth});}}catch{}await visit(node.items,depth+1);}}
    await visit(await pdf.getOutline());return entries;
  }
  async export() {if(this.sharedNotes)return this.sharedNotes.export();return exportAnnotatedPdf(this.source,this.marks,await exportEngine());}
}
