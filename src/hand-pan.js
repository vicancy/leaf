export class PanGesture {
  start({ pointerId, clientX, clientY }) {
    if(this.active) return false;
    this.pointer = { id:pointerId, x:clientX, y:clientY };
    return true;
  }
  get active() { return !!this.pointer; }
  move({ pointerId, clientX, clientY }) {
    if(this.pointer?.id !== pointerId) return null;
    const delta = { left:this.pointer.x-clientX, top:this.pointer.y-clientY };
    this.pointer.x=clientX;this.pointer.y=clientY;
    return delta;
  }
  end(pointerId) {
    if(!this.active || this.pointer.id !== pointerId) return false;
    this.pointer=null;return true;
  }
}

export function bindHandPan({ container, enabled, allowed, onEnd }) {
  const gesture = new PanGesture();
  function stop(pointerId = gesture.pointer?.id) {
    if(!gesture.end(pointerId)) return false;
    delete container.dataset.panning;
    if(container.hasPointerCapture(pointerId))container.releasePointerCapture(pointerId);
    onEnd();return true;
  }
  container.addEventListener('pointerdown',event=>{
    if(!enabled() || !allowed() || event.button!==0 || event.pointerType==='touch' || event.target.closest('button,input,textarea,select,a'))return;
    const rect=container.getBoundingClientRect();
    // Leave the actual scrollbars available for ordinary scrollbar dragging.
    if(event.clientX<rect.left+container.clientLeft || event.clientX>=rect.left+container.clientLeft+container.clientWidth ||
      event.clientY>=rect.top+container.clientTop+container.clientHeight)return;
    if(!gesture.start(event))return;
    event.preventDefault();event.stopPropagation();
    container.setPointerCapture(event.pointerId);
    container.dataset.panning='true';
    container.focus({preventScroll:true});
    window.getSelection()?.removeAllRanges();
  },true);
  container.addEventListener('pointermove',event=>{
    if(!gesture.active || gesture.pointer.id!==event.pointerId)return;
    if(!(event.buttons&1)){stop(event.pointerId);return;}
    event.preventDefault();event.stopPropagation();
    const delta=gesture.move(event);
    // Use the actual current scroll position, so reversing at an edge responds
    // immediately instead of requiring the mouse to retrace an overshoot.
    container.scrollLeft+=delta.left;container.scrollTop+=delta.top;
  },true);
  for(const type of ['pointerup','pointercancel','lostpointercapture'])container.addEventListener(type,event=>{
    if(stop(event.pointerId)){event.preventDefault();event.stopPropagation();}
  },true);
  window.addEventListener('blur',()=>stop());
  return { get active(){return gesture.active;}, cancel:()=>stop() };
}
