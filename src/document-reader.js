import { fitScale, clampPage, wheelPixels, wheelZoomScale, createPageTurnGesture } from './reading-layout.js';
import { canvasResolution, paintPageClarity } from './page-clarity.js';
import { pageWhitespace } from './page-whitespace.js';

export class DocumentReader {
  constructor({ container, pages, pdfjs, onCreate, onActive, onRender, onError, isLocked, hideWhitespace=false, onWhitespaceChange }) {
    Object.assign(this, { container, pages, pdfjs, onCreate, onActive, onRender, onError, isLocked, hideWhitespace, onWhitespaceChange });
    this.views = [];
    this.page = 1;
    this.fit = 'width';
    this.mode = 'continuous';
    this.scale = 1;
    this.clarityEnabled = true;
    this.gesture = createPageTurnGesture();
    container.addEventListener('scroll', () => this.schedule(), { passive: true });
    container.addEventListener('wheel', event => this.wheel(event), { passive: false });
    pages.addEventListener('dblclick', event => {
      if(event.target.closest('.page-gap')&&this.mode==='continuous'){
        event.preventDefault();this.setHideWhitespace(!this.hideWhitespace);
      }
    });
    this.resizeObserver = new ResizeObserver(() => {
      clearTimeout(this.resizeTimer);
      this.resizeTimer = setTimeout(() => this.layout(), 100);
    });
    this.resizeObserver.observe(container);
    const watchDensity = () => window.matchMedia(`(resolution: ${window.devicePixelRatio}dppx)`).addEventListener('change', () => {
      this.layout();watchDensity();
    }, { once:true });
    watchDensity();
  }

  clear() {
    cancelAnimationFrame(this.frame);
    this.cancelZoom();
    for (const view of this.views) this.release(view);
    this.views = [];
    this.pages.replaceChildren();
    this.pdf = null;
    this.gesture.reset();
  }

  async open(pdf, page = 1) {
    this.clear();
    this.pdf = pdf;
    this.fit = 'width';
    this.page = clampPage(page, pdf.numPages);
    const first = await pdf.getPage(1);
    if (this.pdf !== pdf) return;
    const natural = first.getViewport({ scale: 1 });
    const fragment = document.createDocumentFragment();
    for (let number = 1; number <= pdf.numPages; number++) {
      const element = document.createElement('div');
      element.className = 'pdf-page';
      element.dataset.page = number;
      element.setAttribute('aria-label', `Page ${number}`);
      element.innerHTML = '<canvas></canvas><div class="textLayer"></div><svg class="marks-layer" xmlns="http://www.w3.org/2000/svg"></svg><div class="note-pins"></div>';
      const view = { number, element, natural, token: 0, ready: false,
        canvas: element.querySelector('canvas'), displayCanvas: element.querySelector('canvas'), text: element.querySelector('.textLayer'),
        marks: element.querySelector('.marks-layer'), pins: element.querySelector('.note-pins') };
      this.views.push(view);
      this.onCreate(view);
      fragment.append(element);
      if(number<pdf.numPages){
        const gap=document.createElement('div');gap.className='page-gap';gap.setAttribute('role','separator');
        view.gap=gap;fragment.append(gap);
      }
    }
    this.pages.append(fragment);
    this.layout(false);
    await this.goTo(this.page);
  }

  available() {
    const style = getComputedStyle(this.container);
    this.paddingTop = parseFloat(style.paddingTop);
    return {
      width: this.container.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight),
      height: this.container.clientHeight - this.paddingTop - parseFloat(style.paddingBottom),
    };
  }

  size(view, available) {
    view.scale = fitScale(this.fit, view.natural, available, this.scale);
    view.element.style.width = `${view.natural.width * view.scale}px`;
    view.element.style.height = `${view.natural.height * view.scale}px`;
    view.element.style.setProperty('--scale-factor', view.scale);
    view.element.style.setProperty('--total-scale-factor', view.scale);
    this.sizeWhitespace(view);
    this.sizePreview(view);
    this.refreshWhitespace(view,false);
  }

  sizeWhitespace(view) {
    const crop=this.hideWhitespace&&this.mode==='continuous'?(view.visibleWhitespace||view.whitespace):null;
    const height=view.natural.height*view.scale;
    view.cropTop=(crop?.top||0)*height;view.cropBottom=(crop?.bottom||0)*height;
    view.element.style.marginTop=-view.cropTop+'px';view.element.style.marginBottom=-view.cropBottom+'px';
    view.element.style.clipPath=crop?`inset(${view.cropTop}px 0 ${view.cropBottom}px 0)`:'';
    if(view.gap){
      view.gap.style.width=view.element.style.width;view.gap.hidden=this.mode==='single';
      view.gap.title=this.hideWhitespace?'Double-click to show page whitespace':'Double-click to hide page whitespace';
      view.gap.setAttribute('aria-label',view.gap.title);
    }
  }

  refreshWhitespace(view, preserve=true) {
    if(!this.hideWhitespace||this.mode==='single'||!view.ready)return;
    if(this.isLocked()){this.pendingWhitespace=true;return;}
    view.whitespace ||= pageWhitespace(view.canvas,view.natural.height);
    let {top,bottom}=view.whitespace;
    // Include live annotations and note pins, which are separate from the PDF
    // bitmap. Their coordinates stay in the full, untrimmed page.
    if(view.marks.childElementCount){
      const bounds=view.marks.getBBox(),padding=8+Math.max(0,...Array.from(view.marks.children,node=>Number(node.getAttribute('stroke-width'))||0))/2;
      top=Math.min(top,Math.max(0,(bounds.y-padding)/view.viewport.height));
      bottom=Math.min(bottom,Math.max(0,1-(bounds.y+bounds.height+padding)/view.viewport.height));
    }
    if(view.pins.childElementCount){
      const page=view.element.getBoundingClientRect();
      for(const pin of view.pins.children){
        const bounds=pin.getBoundingClientRect();
        top=Math.min(top,Math.max(0,(bounds.top-page.top-8)/page.height));
        bottom=Math.min(bottom,Math.max(0,(page.bottom-bounds.bottom-8)/page.height));
      }
    }
    if(view.visibleWhitespace?.top===top&&view.visibleWhitespace?.bottom===bottom)return;
    const anchor=preserve?this.anchor():null;
    view.visibleWhitespace={top,bottom};this.sizeWhitespace(view);this.restore(anchor);this.schedule();
  }

  setHideWhitespace(hidden) {
    if(!this.pdf||this.isLocked())return false;
    this.cancelZoom();
    const anchor=this.anchor();this.hideWhitespace=!!hidden;
    this.container.dataset.hideWhitespace=String(this.hideWhitespace);
    for(const view of this.views){this.refreshWhitespace(view,false);this.sizeWhitespace(view);}
    this.restore(anchor);this.schedule();this.onWhitespaceChange?.(this.hideWhitespace);return true;
  }

  sizePreview(view) {
    // Keep the finished bitmap and note coordinates at their original size.
    // Scaling the preview avoids raster work during the gesture. The SVG's
    // existing viewBox scales highlights and ink with the same page bounds.
    const preview = view.element.dataset.preview === 'true' ? view.viewport : null;
    const width = view.natural.width * view.scale, height = view.natural.height * view.scale;
    for (const layer of [view.displayCanvas, view.pins]) {
      layer.style.width = `${preview?.width ?? width}px`;
      layer.style.height = `${preview?.height ?? height}px`;
      layer.style.transformOrigin = '0 0';
      layer.style.transform = preview && (width !== preview.width || height !== preview.height)
        ? `scale(${width / preview.width}, ${height / preview.height})` : '';
    }
  }

  anchor() {
    const view = this.views[this.page - 1];
    if (!view) return null;
    return { view, fraction: (this.container.scrollTop - view.element.offsetTop) / view.element.offsetHeight };
  }

  restore(anchor) {
    if (anchor) {
      const {view,fraction}=anchor,height=view.element.offsetHeight;
      const offset=this.hideWhitespace&&this.mode==='continuous'?Math.max(view.cropTop,Math.min(height-view.cropBottom,fraction*height)):fraction*height;
      this.container.scrollTop=view.element.offsetTop+offset;
    }
  }

  layout(preserve = true) {
    if (!this.pdf || !this.views.length || this.isLocked() || !this.container.clientHeight || !this.container.clientWidth) return;
    const anchor = preserve ? this.anchor() : null;
    const available = this.available();
    for (const view of this.views) {
      const scale = fitScale(this.fit, view.natural, available, this.scale);
      if (view.scale !== scale || ((view.ready || view.promise) && view.pixelRatio !== window.devicePixelRatio)) this.release(view, true);
      view.element.hidden = this.mode === 'single' && view.number !== this.page;
      this.size(view, available);
    }
    this.container.dataset.mode = this.mode;
    this.container.dataset.hideWhitespace = String(this.hideWhitespace);
    this.restore(anchor);
    this.onActive(this.views[this.page - 1]);
    this.schedule();
  }

  setFit(fit, scale = this.scale) {
    if (this.isLocked()) return;
    this.cancelZoom();
    this.deferRendering();
    this.fit = fit;
    this.scale = scale;
    this.layout();
  }

  setClarity(enabled) {
    this.clarityEnabled = enabled;
    for (const view of this.views) {
      if (view.ready) paintPageClarity(view.displayCanvas, view.canvas, view.viewport, enabled);
    }
  }

  async setMode(mode) {
    if (this.isLocked()) return;
    this.mode = mode;
    this.gesture.reset();
    this.layout(false);
    await this.goTo(this.page);
  }

  async goTo(value, edge = 'top') {
    if (!this.pdf || this.isLocked()) return;
    this.cancelZoom();
    this.page = clampPage(value, this.pdf.numPages);
    if (this.mode === 'single') this.layout(false);
    const view = this.views[this.page - 1];
    this.onActive(view);
    this.container.scrollTop = view.element.offsetTop + view.cropTop;
    await this.render(view);
    if (this.views[this.page - 1] !== view) return;
    if (edge === 'bottom') this.container.scrollTop = view.element.offsetTop + view.element.offsetHeight - view.cropBottom - this.available().height;
    this.schedule();
  }

  findAt(offset) {
    let low = 0, high = this.views.length - 1;
    while (low < high) {
      const mid = (low + high) >> 1;
      const view = this.views[mid],element=view.element;
      if (element.offsetTop + element.offsetHeight - view.cropBottom <= offset) low = mid + 1;
      else high = mid;
    }
    return low;
  }

  schedule() {
    cancelAnimationFrame(this.frame);
    this.frame = requestAnimationFrame(() => this.updateWindow());
  }

  deferRendering() {
    clearTimeout(this.zoomTimer);
    this.zoomTimer = setTimeout(() => {
      this.zoomTimer = null;
      this.schedule();
    }, 150);
  }

  cancelZoom() {
    cancelAnimationFrame(this.zoomFrame);
    clearTimeout(this.zoomTimer);
    this.zoomFrame = this.zoomTimer = this.pendingZoom = null;
  }

  applyZoom() {
    this.zoomFrame = null;
    const zoom = this.pendingZoom;
    this.pendingZoom = null;
    if (!zoom || !this.pdf || this.isLocked()) return;
    const { view, scale, clientX, clientY } = zoom;
    const before = view.element.getBoundingClientRect();
    const x = (clientX - before.left) / before.width;
    const y = (clientY - before.top) / before.height;
    this.page = view.number;
    this.fit = 'custom';
    this.scale = scale;
    this.layout(false);
    // Keep the point under the mouse fixed, once per animation frame.
    const after = view.element.getBoundingClientRect();
    this.container.scrollLeft += after.left + x * after.width - clientX;
    this.container.scrollTop += after.top + y * after.height - clientY;
  }

  updateWindow() {
    if (!this.views.length || !this.container.clientHeight || !this.container.clientWidth) return;
    if (this.zoomTimer || this.pendingZoom) return;
    if(this.pendingWhitespace&&!this.isLocked()){
      this.pendingWhitespace=false;for(const view of this.views)this.refreshWhitespace(view);
    }
    if(!this.isLocked() && this.views.some(view=>view.ready&&view.pixelRatio!==window.devicePixelRatio)){this.layout();return;}
    const top = this.container.scrollTop - this.paddingTop;
    const height = this.container.clientHeight;
    let start = this.page - 1, end = start;
    if (this.mode === 'continuous') {
      start = this.findAt(top - height);
      end = this.findAt(top + height * 2);
      if (!this.isLocked()) {
        // A trimmed final page can fit below the reading line. Reaching the
        // bottom still means reaching that page; if all pages fit, keep the
        // page explicitly chosen with navigation instead of resetting it.
        const allFit=this.container.scrollHeight<=height+1;
        const atEnd=this.container.scrollTop+height>=this.container.scrollHeight-2;
        const current = allFit?this.page-1:atEnd?this.views.length-1:this.findAt(top + Math.min(100, height * .2));
        if (this.page !== current + 1) {
          this.page = current + 1;
          this.onActive(this.views[current]);
        }
      }
    }
    // Keep one already-rendered page beyond each prefetch edge so reversing a
    // scroll does not immediately discard and redraw it. Extra bitmaps share a
    // 64 MiB budget (original + display); distant pages are still released.
    const retained = new Set();
    let retainedPixels = 0;
    const nearby = this.views.filter(view => view.ready &&
      (view.number === start || view.number === end + 2))
      .sort((a, b) => Math.abs(a.number - this.page) - Math.abs(b.number - this.page));
    for (const view of nearby) {
      const pixels = view.canvas.width * view.canvas.height + view.displayCanvas.width * view.displayCanvas.height;
      if (retainedPixels + pixels <= 16 * 1024 * 1024) {
        retained.add(view);
        retainedPixels += pixels;
      }
    }
    const needed = [];
    for (const view of this.views) {
      if (view.number >= start + 1 && view.number <= end + 1) {
        if (!view.ready && !view.promise && view.element.dataset.ready !== 'error') needed.push(view);
      }
      else if ((view.ready || view.promise || view.element.dataset.preview === 'true') &&
        !retained.has(view) && !this.isLocked(view)) this.release(view);
    }
    // Do not fill the native engine's serial queue with speculative pages.
    // Finish visible pages first, then prefetch one neighbor at a time.
    if (!this.views.some(view => view.promise)) {
      const visible = new Map(needed.map(view => [view, this.mode === 'single' ? Number(view.number === this.page) :
        Math.max(0,Math.min(view.element.offsetTop+view.element.offsetHeight-view.cropBottom,top+height)-Math.max(view.element.offsetTop+view.cropTop,top))]));
      needed.sort((a,b) => visible.get(b) - visible.get(a) || Math.abs(a.number-this.page) - Math.abs(b.number-this.page));
      if (needed.length) this.render(needed[0]);
    }
  }

  release(view, keepPreview = false) {
    view.token++;
    view.renderTask?.cancel();
    view.textTask?.cancel();
    view.promise = null;
    view.ready = false;
    view.element.dataset.ready = 'false';
    view.element.setAttribute('aria-busy', 'false');
    if (!keepPreview || view.canvas !== view.displayCanvas) view.canvas.width = view.canvas.height = 0;
    if (!keepPreview) {
      view.displayCanvas.width = view.displayCanvas.height = 0;
      view.element.dataset.preview = 'false';
      view.marks.replaceChildren();
      view.pins.replaceChildren();
    }
    view.text.replaceChildren();
  }

  render(view) {
    if (view.ready || view.promise) return view.promise;
    const pdf = this.pdf, token = ++view.token;
    const current = () => this.pdf === pdf && view.token === token;
    view.element.setAttribute('aria-busy', 'true');
    view.promise = (async () => {
      try {
        const page = await pdf.getPage(view.number);
        if (!current()) return;
        const natural = page.getViewport({ scale: 1 });
        if (natural.width !== view.natural.width || natural.height !== view.natural.height) {
          const anchor = this.anchor();
          view.natural = natural;
          this.size(view, this.available());
          this.restore(anchor);
          this.schedule();
        }
        const viewport = page.getViewport({ scale: view.scale });
        view.pixelRatio = window.devicePixelRatio;
        const resolution = canvasResolution(viewport,view.pixelRatio);
        const canvas = document.createElement('canvas');
        canvas.width = resolution.width;
        canvas.height = resolution.height;
        const displayCanvas = document.createElement('canvas');
        displayCanvas.width = resolution.width;
        displayCanvas.height = resolution.height;
        displayCanvas.style.width = `${viewport.width}px`;
        displayCanvas.style.height = `${viewport.height}px`;
        // Retain the unmodified PDF render for Original and tuning.
        // The visible canvas is enhanced once, never filtered while scrolling.
        view.element.style.setProperty('--user-unit', page.userUnit);
        view.renderTask = page.render({ canvasContext: canvas.getContext('2d'), viewport, transform: resolution.transform });
        await view.renderTask.promise;
        if (!current()) return;
        const text = await page.getTextContent();
        if (!current()) return;
        view.textTask = new this.pdfjs.TextLayer({ textContentSource: text, container: view.text, viewport });
        await view.textTask.render();
        if (!current()) return;
        const annotations = await page.getAnnotations();
        if (!current()) return;
        paintPageClarity(displayCanvas, canvas, viewport, this.clarityEnabled);
        // Keep the previous image visible during fit/zoom changes; swap only a finished frame.
        view.displayCanvas.replaceWith(displayCanvas);
        view.displayCanvas = displayCanvas;
        view.canvas = canvas;
        view.viewport = viewport;
        view.element.dataset.preview = 'true';
        view.marks.setAttribute('viewBox', `0 0 ${viewport.width} ${viewport.height}`);
        this.sizePreview(view);
        view.ready = true;
        view.element.dataset.ready = 'true';
        view.element.setAttribute('aria-busy', 'false');
        this.onRender(view, annotations);
        if (this.page === view.number) this.onActive(view);
      } catch (error) {
        if (current() && !/cancel/i.test(error.name)) {
          view.element.dataset.ready = 'error';
          view.element.setAttribute('aria-busy', 'false');
          this.onError(error);
        }
      } finally {
        if (current()) {view.promise = null;this.schedule();}
      }
    })();
    return view.promise;
  }

  wheel(event) {
    if (event.ctrlKey && this.pdf && event.deltaY) {
      // Ctrl+wheel and trackpad pinch should zoom the PDF, not the browser UI.
      // Consume the gesture even during a pen stroke to avoid browser zoom.
      event.preventDefault();
      if (this.isLocked()) return;
      const element = event.target.closest?.('.pdf-page');
      const view = this.views[Number(element?.dataset.page) - 1] || this.views[this.page - 1];
      const scale = this.pendingZoom?.view === view ? this.pendingZoom.scale : view.scale;
      this.pendingZoom = { view, scale: wheelZoomScale(scale, wheelPixels(event, this.container.clientHeight)),
        clientX: event.clientX, clientY: event.clientY };
      this.deferRendering();
      this.zoomFrame ||= requestAnimationFrame(() => this.applyZoom());
      return;
    }
    if (this.mode !== 'single' || !this.pdf || this.isLocked() || event.ctrlKey || event.metaKey || event.shiftKey || Math.abs(event.deltaX) > Math.abs(event.deltaY)) return;
    const direction = this.gesture.consume(wheelPixels(event, this.container.clientHeight), performance.now(), {
      top: this.container.scrollTop, height: this.container.scrollHeight, viewport: this.container.clientHeight,
      page: this.page, total: this.pdf.numPages,
    });
    if (direction) {
      event.preventDefault();
      this.goTo(this.page + direction, direction < 0 ? 'bottom' : 'top');
    }
  }
}
