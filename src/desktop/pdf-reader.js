import { WebReader } from '../shared/web-reader.js';
import { DocumentReader } from '../document-reader.js';

export function nativeViewport(size,scale){
  const width=size.width*scale,height=size.height*scale,m=size.normalizedToPdf;
  if(!m)return {width,height,scale,rotation:0,convertToPdfPoint:(x,y)=>[x/width,y/height],convertToViewportPoint:(x,y)=>[x*width,y*height]};
  const det=m[0]*m[3]-m[1]*m[2];
  if(!Number.isFinite(det)||Math.abs(det)<1e-8||width<=0||height<=0)throw new Error('Invalid PDF page transform.');
  return {width,height,scale,rotation:size.rotate,userUnit:size.userUnit,
    convertToPdfPoint:(x,y)=>[m[0]*x/width+m[2]*y/height+m[4],m[1]*x/width+m[3]*y/height+m[5]],
    convertToViewportPoint:(x,y)=>[(m[3]*(x-m[4])-m[2]*(y-m[5]))/det*width,(-m[1]*(x-m[4])+m[0]*(y-m[5]))/det*height]};
}
export class NativeTextLayer {
  constructor(options){Object.assign(this,options);}
  async render(){
    const fragment=document.createDocumentFragment(),v=this.viewport;
    for(const glyph of this.textContentSource){
      const span=document.createElement('span'),box=glyph.box;span.textContent=glyph.text;
      Object.assign(span.style,{left:box.x*v.width+'px',top:box.y*v.height+'px',width:Math.max(box.width*v.width,1)+'px',height:box.height*v.height+'px',fontSize:Math.max(1,box.height*v.height)+'px',lineHeight:'1',position:'absolute',color:'transparent',whiteSpace:'pre',fontFamily:'sans-serif'});fragment.append(span);
    }
    if(!this.cancelled)this.container.replaceChildren(fragment);
  }
  cancel(){this.cancelled=true;}
}
export class NativeReader extends WebReader {
  constructor(options){super(options);this.adapter=options.adapter;this.supportsScreenshot=false;}
  async close(){try{await super.close();}finally{this.session=null;this.book=null;}}
  async open(book,marks=[],page=1){
    let session;
    try{session=await this.adapter.bridge.call('pdf.open',{id:book.id});}
    catch(error){if(!/password/i.test(error.message))throw error;const password=await this.requestPassword(false);if(password===null)throw new Error('Opening cancelled.');session=await this.adapter.bridge.call('pdf.open',{id:book.id,password});}
    this.session=session;this.book=book;this.encrypted=session.readOnly;this.notesReadOnlyReason=session.notesReadOnlyReason;this.annotationsReadOnly=!!session.notesReadOnlyReason;this.existing=[];this.marks=this.encrypted?[]:marks;this.undoStack=[];this.redoStack=[];this.textCache=new Map();
    this.adapter.documentVersions.set(book.id,{version:session.fileVersion,size:session.fileSize,revisionId:session.revisionId});
    await this.adapter.beginReading?.(book,session.revisionId);if(this.adapter.reading)page=book.page||1;
    const bridge=this.adapter.bridge,texts=new Map();
    const pageText=number=>{
      let text=texts.get(number);
      if(!text){
        text=bridge.call('pdf.text',{session:session.session,page:number}).catch(error=>{if(texts.get(number)===text)texts.delete(number);throw error;});
        texts.set(number,text);
        if(texts.size>32)texts.delete(texts.keys().next().value);
      }
      return text;
    };
    const pdf={numPages:session.numPages,outline:session.outline,getPage:async number=>({
      userUnit:session.pages?.[number-1].userUnit||1,getViewport:({scale})=>nativeViewport(session.pages?.[number-1]||session.sizes[number-1],scale),
      getTextContent:()=>pageText(number),getAnnotations:async()=>[],
      render:({canvasContext})=>{
        const controller=new AbortController(),reservation=bridge.call('pdf.prepare-render');
        let finished=false,cancellation;
        const cancelHost=()=>cancellation||=reservation.then(request=>bridge.call('pdf.cancel-render',{request})).catch(()=>{});
        const promise=(async()=>{
          try{
            const request=await reservation;controller.signal.throwIfAborted();
            const response=await fetch(`/render/${session.session}/${number}/${canvasContext.canvas.width}/${request}`,{signal:controller.signal});
            if(!response.ok)throw new Error('Page could not be rendered.');
            const bitmap=await createImageBitmap(await response.blob());
            try{controller.signal.throwIfAborted();canvasContext.drawImage(bitmap,0,0,canvasContext.canvas.width,canvasContext.canvas.height);}finally{bitmap.close();}
          }catch(error){void cancelHost();throw error;}
          finally{finished=true;}
        })();
        return {promise,cancel:()=>{if(!finished){controller.abort();void cancelHost();}}};
      }
    })};
    this.pdf=pdf;
    if(!this.reader)this.reader=new DocumentReader({container:this.container,pages:this.pages,pdfjs:{TextLayer:NativeTextLayer},onCreate:view=>this.bindPage(view),onActive:view=>this.onProgress(view,this.pdf.numPages),onRender:view=>this.draw(view),onError:this.onError,isLocked:()=>this.isInteractionLocked()});
    this.reader.clarityEnabled=this.clarityEnabled;this.setTool('select');await this.reader.open(pdf,page);
    this.existing=this.sharedNotes?[]:await bridge.call('pdf.notes',{session:session.session});this.changed();
  }
  async export(){if(this.sharedNotes)return this.sharedNotes.export();const value=await this.adapter.bridge.call('pdf.export',{session:this.session.session,marks:this.marks});return Uint8Array.from(atob(value),c=>c.charCodeAt(0));}
}
