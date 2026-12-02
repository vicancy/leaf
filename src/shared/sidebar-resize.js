export const defaultSidebarWidth = 248;

export function sidebarWidth(value, fallback, viewport = Infinity) {
  const maximum = Math.min(480, viewport <= 760 ? viewport - 48 : viewport - 360);
  const minimum = Math.min(200, maximum);
  return Math.round(Math.max(minimum, Math.min(maximum, Number.isFinite(value) ? value : fallback)));
}

export function attachSidebarResize({ sidebar, handle, width, save, side='left', defaultWidth=defaultSidebarWidth, root=sidebar.closest('.library-shell'), property='--library-sidebar-width' }) {
  let preferred = sidebarWidth(width, defaultWidth), drag;
  const direction = side === 'right' ? -1 : 1;
  function apply(value = preferred) {
    const actual = sidebarWidth(value, defaultWidth, window.innerWidth);
    root.style.setProperty(property, actual + 'px');
    handle.setAttribute('aria-valuemin', sidebarWidth(0, 0, window.innerWidth));
    handle.setAttribute('aria-valuemax', sidebarWidth(Infinity, 480, window.innerWidth));
    handle.setAttribute('aria-valuenow', actual);
    handle.setAttribute('aria-valuetext', actual + ' pixels');
    return actual;
  }
  function commit(value) { preferred = apply(value); save(preferred); }
  handle.addEventListener('pointerdown', event => {
    if (event.button !== 0 || !event.isPrimary) return;
    event.preventDefault();
    drag = { id:event.pointerId, x:event.clientX, width:sidebar.getBoundingClientRect().width };
    handle.setPointerCapture(event.pointerId);
    handle.focus({ preventScroll:true });
    document.body.classList.add('resizing-sidebar');
  });
  handle.addEventListener('pointermove', event => {
    if (drag?.id === event.pointerId) apply(drag.width + direction * (event.clientX - drag.x));
  });
  function finish(event) {
    if (drag?.id !== event.pointerId) return;
    const value = event.type === 'pointercancel' ? drag.width : Number(handle.getAttribute('aria-valuenow'));
    drag = null;
    document.body.classList.remove('resizing-sidebar');
    commit(value);
    if (handle.hasPointerCapture(event.pointerId)) handle.releasePointerCapture(event.pointerId);
  }
  for (const type of ['pointerup','pointercancel','lostpointercapture']) handle.addEventListener(type, finish);
  handle.addEventListener('dblclick', () => commit(defaultWidth));
  handle.addEventListener('keydown', event => {
    let value = Number(handle.getAttribute('aria-valuenow'));
    if (event.key === 'ArrowLeft') value -= direction * (event.shiftKey ? 40 : 16);
    else if (event.key === 'ArrowRight') value += direction * (event.shiftKey ? 40 : 16);
    else if (event.key === 'Home' || event.key === 'Enter') value = defaultWidth;
    else return;
    event.preventDefault();event.stopPropagation();commit(value);
  });
  window.addEventListener('resize', () => apply());
  apply();
}
