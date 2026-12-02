export const SCAN_CLARITY = { version:2, enabled:true, whitePoint:245, textMode:'auto', strokeWeight:20, sharpness:30 };

export function normalizeClarity(value) {
  const settings = value && typeof value === 'object' ? {...value} : {};
  // Keep existing stroke/sharpness preferences. The old contrast darkened gray;
  // it has no equivalent white point and must not be reused as a threshold.
  if (!Object.hasOwn(settings,'strokeWeight')) settings.strokeWeight = settings.blackWeight;
  const number = (key, min, max) => typeof settings[key] === 'number' && Number.isFinite(settings[key])
    ? Math.max(min, Math.min(max, settings[key])) : SCAN_CLARITY[key];
  // Upgrade the former whole-page choice to Auto once. Later manual overrides
  // remain explicit preferences, including when enhancement is turned off.
  const textMode = settings.version === 2 && ['dark','light'].includes(settings.textMode) ? settings.textMode : 'auto';
  return { version:2, enabled:typeof settings.enabled === 'boolean' ? settings.enabled : SCAN_CLARITY.enabled,
    whitePoint:Math.round(number('whitePoint',1,255)), textMode,
    strokeWeight:number('strokeWeight',0,60), sharpness:number('sharpness',0,100) };
}

export function canvasResolution(viewport, pixelRatio = 1) {
  // Supersample ordinary displays, respect sharper displays, and bound each
  // canvas so a tall scan or extreme zoom cannot exhaust browser memory.
  const density = Math.min(Math.max(2,pixelRatio || 1), Math.sqrt(16000000/(viewport.width*viewport.height)),
    16384/viewport.width, 16384/viewport.height);
  const width = Math.max(1,Math.floor(viewport.width*density));
  const height = Math.max(1,Math.floor(viewport.height*density));
  return { width, height, transform:[width/viewport.width,0,0,height/viewport.height,0,0] };
}

export function clarityFilter(settings) {
  const weight = settings.strokeWeight/100, sharpen = settings.sharpness/100*.3;
  // Continuous below the white point; clipping only turns brighter values white.
  // Auto chooses locally between dark/light strokes in the SVG filter. The
  // original sharp image is retained wherever neither direction is confident.
  return { slope:255/settings.whitePoint, intercept:0, weight,
    strokeSource:settings.textMode === 'auto' ? 'auto-strokes' : settings.textMode === 'light' ? 'light-strokes' : 'dark-strokes',
    kernel:[0,-sharpen,0,-sharpen,1+4*sharpen,-sharpen,0,-sharpen,0].join(' ') };
}

export function paintPageClarity(canvas, source, viewport, enabled) {
  const context = canvas.getContext('2d');
  context.clearRect(0, 0, canvas.width, canvas.height);
  context.save();
  if (enabled) {
    // Canvas filters use backing pixels, unlike CSS filters. Keep stroke/blur
    // distances in page CSS pixels even on supersampled or high-DPI canvases.
    const x = canvas.width / viewport.width, y = canvas.height / viewport.height;
    const filter = document.getElementById('leaf-page-clarity');
    for (const node of filter.querySelectorAll('feMorphology')) node.setAttribute('radius', `${x} ${y}`);
    filter.querySelector('feGaussianBlur').setAttribute('stdDeviation', `${4*x} ${4*y}`);
    context.filter = 'url(#leaf-page-clarity)';
  }
  context.drawImage(source, 0, 0);
  context.restore();
}

export function initializePageClarity(onChange = () => {}, { perDocument = false, onError = () => {} } = {}) {
  const $ = id => document.getElementById(id);
  let storageKey = perDocument ? null : 'leaf-page-clarity';
  function readSettings() {
    try { return normalizeClarity(storageKey ? JSON.parse(localStorage.getItem(storageKey)) : null); }
    catch { return normalizeClarity(); }
  }
  let settings = readSettings();
  const fields = [['clarity-white-point','whitePoint'],['clarity-weight','strokeWeight'],['clarity-sharpness','sharpness']];
  function apply(save = true) {
    const filter = clarityFilter(settings);
    for (const channel of ['r','g','b']) {
      $(`clarity-${channel}`).setAttribute('slope',filter.slope);
      $(`clarity-${channel}`).setAttribute('intercept',filter.intercept);
    }
    $('clarity-sharpen-filter').setAttribute('kernelMatrix',filter.kernel);
    $('clarity-ink-filter').setAttribute('in2',filter.strokeSource);
    $('clarity-ink-filter').setAttribute('k2',1-filter.weight);
    $('clarity-ink-filter').setAttribute('k3',filter.weight);
    onChange(settings.enabled, !save);
    $('clarity-enabled').checked=settings.enabled;
    $('clarity-button').classList.toggle('enabled',settings.enabled);
    $('clarity-button').title=settings.enabled?'Page clarity · Enhanced':'Page clarity · Original';
    $('clarity-text-mode').value=settings.textMode;
    $('clarity-text-mode').disabled=!settings.enabled;
    $('clarity-weight-hint').textContent=settings.textMode === 'auto'
      ? 'Enhance dark and light strokes using the nearby background.'
      : settings.textMode === 'light' ? 'Thicken light strokes on a dark background.' : 'Thicken dark strokes on a light background.';
    for (const [id,key] of fields) {
      $(id).value=settings[key];$(id).disabled=!settings.enabled;
      $(`${id}-value`).textContent=key === 'whitePoint' ? `${settings[key]} / 255` : `${settings[key]}%`;
    }
    $('clarity-white-point').setAttribute('aria-valuetext',`${settings.whitePoint} out of 255; gray values at or above this become white`);
    if(save && storageKey)try{localStorage.setItem(storageKey,JSON.stringify(settings));}catch(error){onError(error);}
  }
  for(const [id,key] of fields)$(id).oninput=()=>{settings=normalizeClarity({...settings,[key]:Number($(id).value)});apply();};
  $('clarity-text-mode').onchange=()=>{settings=normalizeClarity({...settings,textMode:$('clarity-text-mode').value});apply();};
  $('clarity-enabled').onchange=()=>{settings.enabled=$('clarity-enabled').checked;apply();};
  $('clarity-original').onclick=()=>{settings.enabled=false;apply();};
  $('clarity-reset').onclick=()=>{settings={...SCAN_CLARITY};apply();};
  function position(){
    const button=$('clarity-button').getBoundingClientRect(), panel=$('clarity-settings');
    panel.style.right=`${Math.max(8,Math.min(innerWidth-button.right,innerWidth-panel.getBoundingClientRect().width-8))}px`;
    panel.style.top=`${Math.min(button.bottom+8,Math.max(8,innerHeight-panel.getBoundingClientRect().height-8))}px`;
  }
  $('clarity-settings').addEventListener('beforetoggle',event=>{if(event.newState==='open')position();});
  $('clarity-settings').addEventListener('toggle',event=>{
    $('clarity-button').setAttribute('aria-expanded',event.newState==='open');
    if(event.newState==='open')position();
  });
  window.addEventListener('resize',()=>{if($('clarity-settings').matches(':popover-open'))position();});
  apply(false);
  return {
    setDocument(id) {
      // The former global preference has no document identity. Unseen PDFs
      // start from the defaults instead of inheriting another scan's tuning.
      storageKey = id == null ? null : `leaf-page-clarity:${id}`;
      settings = readSettings();
      apply(false);
    }
  };
}
