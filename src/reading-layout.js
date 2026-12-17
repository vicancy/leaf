export function fitScale(mode, page, available, custom = 1) {
  if (mode === 'custom') return custom;
  const width = Math.max(1, available.width) / page.width;
  return mode === 'page' ? Math.min(width, Math.max(1, available.height) / page.height) : width;
}

export function clampPage(value, total) {
  const page = Number(value);
  return Math.max(1, Math.min(total, Number.isFinite(page) ? Math.trunc(page) : 1));
}

export function readingPercent(page, total) {
  if(!Number.isFinite(total)||total<1)return 0;
  const current=clampPage(page,total);
  return current===total?100:Math.min(99,Math.round(current/total*100));
}

export function wheelPixels(event, height) {
  return event.deltaY * (event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? height : 1);
}

export function wheelZoomScale(scale, delta) {
  const factor = Math.exp(-Math.max(-250, Math.min(250, delta)) * .0015);
  return Math.max(.1, Math.min(Math.max(10, scale), scale * factor));
}

// Let the browser scroll within a page. Turn only at its edge, once per gesture,
// so a trackpad's momentum cannot race through several fitted pages.
export function createPageTurnGesture() {
  let lastTime = -Infinity, direction = 0, distance = 0, turned = false;
  return {
    reset() { lastTime = -Infinity; direction = 0; distance = 0; turned = false; },
    consume(delta, time, { top, height, viewport, page, total }) {
      const next = Math.sign(delta);
      if (!next) return 0;
      if (time - lastTime > 180 || next !== direction) { distance = 0; turned = false; }
      lastTime = time; direction = next;
      const atEdge = next > 0 ? top + viewport >= height - 2 : top <= 2;
      if (!atEdge) { distance = 0; return 0; }
      if (turned || (next < 0 ? page <= 1 : page >= total)) return 0;
      distance += Math.abs(delta);
      if (distance < 60) return 0;
      turned = true;
      return next;
    },
  };
}
