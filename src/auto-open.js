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

export function pdfFilename(source) {
  let name = new URL(source).pathname.split('/').pop() || 'document.pdf';
  try { name = decodeURIComponent(name); } catch {}
  name = name.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_');
  return /\.pdf$/i.test(name) ? name : `${name}.pdf`;
}

export function buildRedirectRules(viewerUrl, settings) {
  const action = { type: 'redirect', redirect: { regexSubstitution: `${viewerUrl}?source=\\0` } };
  const rules = [];
  if (settings.autoOpenLocal) rules.push({ id: 1, priority: 1, action, condition: {
    regexFilter: '^file:///.*\\.pdf([?].*)?$', isUrlFilterCaseSensitive: false, resourceTypes: ['main_frame'],
  } });
  if (settings.autoOpenWeb) {
    const condition = {
      resourceTypes: ['main_frame'], requestMethods: ['get'],
      excludedResponseHeaders: [{ header: 'content-disposition', values: ['attachment*'] }],
    };
    rules.push({ id: 2, priority: 1, action, condition: { ...condition, regexFilter: '^https?://.*$',
      responseHeaders: [{ header: 'content-type', values: ['application/pdf', 'application/pdf;*'] }],
    } });
    rules.push({ id: 3, priority: 1, action, condition: { ...condition,
      regexFilter: '^https?://[^/?]+/[^?]*\\.pdf([?].*)?$', isUrlFilterCaseSensitive: false,
      responseHeaders: [{ header: 'content-type', values: ['application/octet-stream', 'application/octet-stream;*'] }],
    } });
  }
  return rules;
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
      // Commit the UI setting only after Chrome accepts the complete ruleset.
      await api.declarativeNetRequest.updateDynamicRules({ removeRuleIds: RULE_IDS,
        addRules: buildRedirectRules(api.runtime.getURL('index.html'), settings) });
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
