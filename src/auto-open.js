export const WEB_ORIGINS = ['http://*/*', 'https://*/*'];
export const FILE_ORIGINS = ['file:///*'];
export const DEFAULT_SETTINGS = { autoOpenWeb: false, autoOpenLocal: false };
export const RULE_IDS = [1, 2, 3];

export function validateSource(value) {
  const url = new URL(value);
  if (!['http:', 'https:', 'file:'].includes(url.protocol) || url.username || url.password) {
    throw new Error('Only web and local PDF URLs without embedded credentials are supported.');
  }
  return url.href;
}

// DNR substitutes the URL verbatim. Decoding it as a query parameter would
// corrupt signed queries and encoded characters in filenames.
export function sourceFromReaderUrl(readerUrl) {
  const url = new URL(readerUrl);
  return url.search.startsWith('?source=') ? validateSource(url.search.slice(8) + url.hash) : null;
}

// Prefer the server's UTF-8 name over its ASCII fallback. Never treat a
// response filename as a path or use it as the document's storage identity.
export function pdfFilename(source, disposition = '') {
  let name = new URL(source).pathname.split('/').pop() || 'document.pdf';
  try { name = decodeURIComponent(name); } catch {}
  const extended = /;\s*filename\*\s*=\s*utf-8'[^']*'([^;]*)/i.exec(disposition);
  const plain = /;\s*filename\s*=\s*(?:"([^"]*)"|([^;]*))/i.exec(disposition);
  let suggested;
  if (extended) try { suggested = decodeURIComponent(extended[1].trim()); } catch {}
  const basename = (suggested || plain?.[1] || plain?.[2] || '').split(/[\\/]/).pop().trim();
  if (basename && !/^\.+$/.test(basename)) name = basename;
  name = name.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_');
  return /\.pdf$/i.test(name) ? name : `${name}.pdf`;
}

export function buildRedirectRules(viewerUrl, settings, streams = false) {
  const action = { type: 'redirect', redirect: { regexSubstitution: `${viewerUrl}?source=\\0` } };
  const rules = [];
  if (settings.autoOpenLocal && !streams) rules.push({ id: 1, priority: 1, action, condition: {
    regexFilter: '^file:///.*\\.pdf([?].*)?$', isUrlFilterCaseSensitive: false, resourceTypes: ['main_frame'],
  } });
  if (settings.autoOpenWeb) {
    const condition = {
      resourceTypes: ['main_frame'], requestMethods: ['get'],
      excludedResponseHeaders: [{ header: 'content-disposition', values: ['attachment*'] }],
    };
    if (!streams) rules.push({ id: 2, priority: 1, action, condition: { ...condition, regexFilter: '^https?://.*$',
      responseHeaders: [{ header: 'content-type', values: ['application/pdf', 'application/pdf;*'] }],
    } });
    rules.push({ id: 3, priority: 1, action, condition: { ...condition,
      regexFilter: '^https?://[^/?]+/[^?]*\\.pdf([?].*)?$', isUrlFilterCaseSensitive: false,
      responseHeaders: [{ header: 'content-type', values: ['application/octet-stream', 'application/octet-stream;*'] }],
    } });
  }
  return rules;
}

// Both dashboard navigation and the MIME handler must respect the two
// independent opt-ins, even though the browser exposes a single PDF handler.
async function sourceEnabled(api, source) {
  const local = source.startsWith('file:');
  const settings = await api.storage.local.get(DEFAULT_SETTINGS);
  if (!(local ? settings.autoOpenLocal : settings.autoOpenWeb)) return false;
  if (!await api.permissions.contains({origins: local ? FILE_ORIGINS : WEB_ORIGINS})) return false;
  return !local || await api.extension.isAllowedFileSchemeAccess();
}

export async function acceptsPdfStream(api, {originalUrl, tabId, embedded}) {
  if (embedded) return false;
  let source;
  try { source = validateSource(originalUrl); } catch { return false; }
  if (!await sourceEnabled(api, source)) return false;
  // The DNR allow rule for "Open in browser" also applies here.
  const bypass = nativeBypassRule(1000000 + tabId, tabId, source);
  const rules = await api.declarativeNetRequest.getSessionRules({ruleIds: [bypass.id]});
  return !rules.some(rule => rule.condition.regexFilter === bypass.condition.regexFilter);
}

export async function openLibrarySource(api, sourceUrl) {
  if (!sourceUrl || !api?.mimeHandler?.getMimeHandlerOptions) return false;
  try {
    const source = validateSource(sourceUrl);
    if (!source.startsWith('file:') && navigator.onLine === false) return false;
    if (!await sourceEnabled(api, source)) return false;
    const options = await api.mimeHandler.getMimeHandlerOptions('application/pdf');
    if (!options.enabled) return false;
    // Keep the dashboard and its saved copy available if the link expired.
    await api.tabs.create({url: source});
    return true;
  } catch {
    // Unsupported source, revoked permissions or failed navigation: read locally.
    return false;
  }
}

export function nativeBypassRule(id, tabId, source) {
  const url = new URL(validateSource(source));
  url.hash = '';
  return { id, priority: 100, action: { type: 'allow' }, condition: {
    regexFilter: `^${url.href.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`,
    isUrlFilterCaseSensitive: true, resourceTypes: ['main_frame'], tabIds: [tabId],
  } };
}

export function createAutoOpenController(api) {
  let queue = Promise.resolve();
  async function status() {
    const [settings, webGranted, fileGranted, fileAccess] = await Promise.all([
      api.storage.local.get(DEFAULT_SETTINGS), api.permissions.contains({ origins: WEB_ORIGINS }),
      api.permissions.contains({ origins: FILE_ORIGINS }), api.extension.isAllowedFileSchemeAccess(),
    ]);
    return { ...settings, webGranted, fileGranted, fileAccess };
  }
  function configure(patch = {}) {
    const job = queue.catch(() => {}).then(async () => {
      const current = await status(), requested = { ...current, ...patch };
      const settings = {
        autoOpenWeb: !!requested.autoOpenWeb && current.webGranted,
        autoOpenLocal: !!requested.autoOpenLocal && current.fileGranted,
      };
      // Older browsers still redirect. Generic binary downloads with a .pdf
      // path are not PDF streams and need the legacy rule on both paths.
      const streams = !!api.mimeHandler?.setMimeHandlerOptions;
      const enable = value => api.mimeHandler.setMimeHandlerOptions('application/pdf',
        { enabled: value.autoOpenWeb || value.autoOpenLocal });
      if (streams) await enable(settings);
      try {
        await api.declarativeNetRequest.updateDynamicRules({ removeRuleIds: RULE_IDS,
          addRules: buildRedirectRules(api.runtime.getURL('index.html'), settings, streams) });
      } catch (error) {
        if (streams) await enable(current);
        throw error;
      }
      await api.storage.local.set(settings);
      return status();
    });
    queue = job;
    return job;
  }
  async function openNative(source) {
    source = validateSource(source);
    // Keep unsaved Leaf notes in their tab; bypass only this URL in the new tab.
    const tab = await api.tabs.create({ url: 'about:blank' });
    const id = 1000000 + tab.id;
    try {
      await api.declarativeNetRequest.updateSessionRules({ removeRuleIds: [id], addRules: [nativeBypassRule(id, tab.id, source)] });
      await api.tabs.update(tab.id, { url: source });
    } catch (error) {
      await api.declarativeNetRequest.updateSessionRules({ removeRuleIds: [id] }).catch(() => {});
      await api.tabs.remove(tab.id).catch(() => {});
      throw error;
    }
  }
  async function tabClosed(tabId) {
    await api.declarativeNetRequest.updateSessionRules({ removeRuleIds: [1000000 + tabId] });
  }
  return { status, configure, openNative, tabClosed };
}
