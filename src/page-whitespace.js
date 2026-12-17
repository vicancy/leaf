// Inspect the original bitmap, never the clarity-enhanced display. Only nearly
// white rows qualify; uncertain scans and colored backgrounds remain intact.
export function pageWhitespace(canvas, naturalHeight) {
  const {width,height}=canvas;
  if(!width||!height)return {top:0,bottom:0};
  const context=canvas.getContext('2d');
  function edge(reverse) {
    for(let offset=0;offset<height;offset+=64){
      const rows=Math.min(64,height-offset),start=reverse?height-offset-rows:offset;
      const {data}=context.getImageData(0,start,width,rows);
      for(let row=0;row<rows;row++){
        const y=reverse?rows-1-row:row;
        for(let x=0;x<width;x++){
          const i=(y*width+x)*4,alpha=data[i+3]/255;
          if((255-Math.min(data[i],data[i+1],data[i+2]))*alpha>5)return offset+row;
        }
      }
    }
    return height;
  }
  const top=edge(false);
  // An empty page is still a page, with its original size.
  if(top===height)return {top:0,bottom:0};
  const padding=8/Math.max(1,naturalHeight);
  const trim=pixels=>Math.max(0,Math.min(.25,pixels/height-padding));
  return {top:trim(top),bottom:trim(edge(true))};
}
