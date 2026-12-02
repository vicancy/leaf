// Shared controls retain the existing page-enhancement filter and preferences.
export const clarityMarkup = `  <div id="clarity-settings" class="clarity-settings" popover aria-label="Page clarity">
    <div class="clarity-heading"><strong>Page clarity</strong><label><input id="clarity-enabled" type="checkbox" checked> Enhance scans</label></div>
    <label class="clarity-slider" for="clarity-white-point"><span>White point <output id="clarity-white-point-value" for="clarity-white-point">245 / 255</output></span><input id="clarity-white-point" type="range" min="1" max="255" step="1" value="245" aria-describedby="clarity-white-point-hint"></label>
    <p id="clarity-white-point-hint" class="clarity-hint">Gray values at or above this become white. Lower it to brighten more gray.</p>
    <label class="clarity-mode" for="clarity-text-mode"><span>Enhance</span><select id="clarity-text-mode"><option value="auto">Auto · Dark &amp; light</option><option value="dark">Dark text</option><option value="light">Light text</option></select></label>
    <label class="clarity-slider" for="clarity-weight"><span>Stroke weight <output id="clarity-weight-value" for="clarity-weight">20%</output></span><input id="clarity-weight" type="range" min="0" max="60" step="5" value="20" aria-describedby="clarity-weight-hint"></label>
    <p id="clarity-weight-hint" class="clarity-hint">Enhance dark and light strokes using the nearby background.</p>
    <label class="clarity-slider" for="clarity-sharpness"><span>Sharpness <output id="clarity-sharpness-value" for="clarity-sharpness">30%</output></span><input id="clarity-sharpness" type="range" min="0" max="100" step="5" value="30"></label>
    <p>Remembered for this PDF. Display only.</p>
    <div class="clarity-actions"><button id="clarity-original" class="quiet-button">Original</button><button id="clarity-reset" class="quiet-button">Reset</button></div>
  </div>
  <svg class="page-filter-defs" aria-hidden="true" focusable="false" xmlns="http://www.w3.org/2000/svg">
    <defs><filter id="leaf-page-clarity" x="0" y="0" width="100%" height="100%" color-interpolation-filters="sRGB">
      <feComponentTransfer in="SourceGraphic" result="toned"><feFuncR id="clarity-r" type="linear" slope="1" intercept="0"/><feFuncG id="clarity-g" type="linear" slope="1" intercept="0"/><feFuncB id="clarity-b" type="linear" slope="1" intercept="0"/></feComponentTransfer>
      <feConvolveMatrix id="clarity-sharpen-filter" in="toned" order="3" kernelMatrix="0 -0.09 0 -0.09 1.36 -0.09 0 -0.09 0" preserveAlpha="true" edgeMode="duplicate" result="sharp"/>
      <feMorphology in="sharp" operator="erode" radius="1" result="dark-strokes"/>
      <feMorphology in="sharp" operator="dilate" radius="1" result="light-strokes"/>
      <!-- Estimate the nearby background without using the sharpened edges.
           The candidate farther from it is ink: compare background with the
           midpoint of local min/max. Two disjoint, soft alpha masks leave
           ambiguous regions alone instead of averaging opposite strokes. -->
      <feGaussianBlur in="toned" stdDeviation="4" edgeMode="duplicate" result="background"/>
      <feComposite in="dark-strokes" in2="light-strokes" operator="arithmetic" k1="0" k2="0.5" k3="0.5" k4="0" result="stroke-midpoint"/>
      <feColorMatrix in="background" type="luminanceToAlpha" result="background-luma"/>
      <feColorMatrix in="stroke-midpoint" type="luminanceToAlpha" result="midpoint-luma"/>
      <feComposite in="background-luma" in2="midpoint-luma" operator="arithmetic" k1="0" k2="8" k3="-8" k4="0" result="dark-mask"/>
      <feComposite in="midpoint-luma" in2="background-luma" operator="arithmetic" k1="0" k2="8" k3="-8" k4="0" result="light-mask"/>
      <feComposite in="dark-strokes" in2="dark-mask" operator="in" result="dark-ink"/>
      <feComposite in="light-strokes" in2="light-mask" operator="in" result="light-ink"/>
      <feComposite in="dark-ink" in2="sharp" operator="over" result="auto-dark"/>
      <feComposite in="light-ink" in2="auto-dark" operator="over" result="auto-strokes"/>
      <feComposite id="clarity-ink-filter" in="sharp" in2="auto-strokes" operator="arithmetic" k1="0" k2="0.8" k3="0.2" k4="0" result="ink"/>
    </filter></defs>
  </svg>
`;

