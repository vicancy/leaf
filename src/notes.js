// Notes use the same PDF coordinates as highlights, including rotated/cropped pages.
export const noteColors=[['#e3b552','Gold'],['#e89594','Rose'],['#89b6e4','Blue'],['#b8a0d5','Lavender']];
export const noteCategories=[['highlight','Highlights'],['underline','Underlines'],['region','Area notes'],['note','Text notes'],['ink','Ink'],['other','Other annotations']];

export function regionNote(viewport,start,end,color,page) {
  const clamp=(p)=>[Math.max(0,Math.min(viewport.width,p[0])),Math.max(0,Math.min(viewport.height,p[1]))];
  const a=clamp(start),b=clamp(end),left=Math.min(a[0],b[0]),top=Math.min(a[1],b[1]),right=Math.max(a[0],b[0]),bottom=Math.max(a[1],b[1]);
  if(right-left<6||bottom-top<6)return null;
  return {type:'highlight',region:true,page,color,quads:[[[left,top],[right,top],[left,bottom],[right,bottom]].map(p=>viewport.convertToPdfPoint(...p))]};
}

export function noteAnchor(note,viewport) {
  const points=note.quads?.flat()||(note.point?[note.point]:note.rect?[[note.rect[0],note.rect[1]],[note.rect[2],note.rect[3]]]:[]);
  if(!points.length)return null;
  const screen=points.map(p=>viewport.convertToViewportPoint(...p));
  return [Math.max(0,Math.min(viewport.width-22,Math.min(...screen.map(p=>p[0])))),Math.max(0,Math.min(viewport.height-22,Math.min(...screen.map(p=>p[1]))))];
}

export function notePopupPosition(anchor,bounds,width,height) {
  const margin=12,minX=bounds.left+margin,minY=bounds.top+margin,maxX=Math.max(minX,bounds.right-width-margin),maxY=Math.max(minY,bounds.bottom-height-margin);
  let left=anchor.x+28;if(left+width>bounds.right-margin)left=anchor.x-width-8;
  return {left:Math.max(minX,Math.min(maxX,left)),top:Math.max(minY,Math.min(maxY,anchor.y+26))};
}

export function isNote(mark) {return !!mark.comment?.trim()||['note','Text','FreeText'].includes(mark.type);}
export function annotationCategory(mark) {
  const type=(mark.kind||mark.type||'').toLowerCase();
  if(mark.region||['region','square'].includes(type))return 'region';
  if(['text','freetext'].includes(type))return 'note';
  return noteCategories.some(([category])=>category===type)?type:'other';
}
export function noteLabel(mark) {
  return ({region:'Area',highlight:'Highlight',underline:'Underline',ink:'Ink',note:'Note',other:'PDF annotation'})[annotationCategory(mark)];
}
export function groupNotes(notes) {
  const groups=noteCategories.map(([type,label])=>({type,label,notes:[]}));
  for(const note of notes)groups.find(group=>group.type===annotationCategory(note)).notes.push(note);
  return groups.filter(group=>group.notes.length);
}
export function groupNotesByPage(notes) {
  const pages=new Map();
  for(const note of notes){if(!pages.has(note.page))pages.set(note.page,{page:note.page,notes:[]});pages.get(note.page).notes.push(note);}
  return [...pages.values()];
}
