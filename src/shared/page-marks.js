export function svg(tag,attributes) {
  const node=document.createElementNS('http://www.w3.org/2000/svg',tag);
  for(const [key,value] of Object.entries(attributes))node.setAttribute(key,value);
  return node;
}

// Both screen and print use the full page transform, never the scrolled or cropped bounds.
export function drawPageMarks(layer,viewport,marks) {
  const screen=point=>viewport.convertToViewportPoint(...point),scale=viewport.scale;
  for(const mark of marks) {
    if(mark.needsReview)continue;
    if(mark.type==='highlight'||mark.type==='underline')for(const quad of mark.quads) {
      const [tl,tr,bl,br]=quad.map(screen);
      layer.append(mark.type==='highlight'
        ?svg('polygon',{points:[tl,tr,br,bl].map(p=>p.join(',')).join(' '),fill:mark.color,opacity:mark.opacity??.35})
        :svg('line',{x1:bl[0],y1:bl[1],x2:br[0],y2:br[1],stroke:mark.color,'stroke-width':1.3*scale}));
    }
    else if(mark.type==='ink')for(const path of mark.paths||[mark.points]) {
      layer.append(svg('polyline',{points:path.map(screen).map(p=>p.join(',')).join(' '),fill:'none',stroke:mark.color,
        'stroke-width':mark.width*scale*(viewport.userUnit||1),'stroke-linecap':'round','stroke-linejoin':'round'}));
    }
  }
}
