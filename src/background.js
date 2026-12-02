import { createAutoOpenController } from './auto-open.js';
import { installSharedLibraryBridge } from './extension/native-background.js';
installSharedLibraryBridge(chrome);
const autoOpen = createAutoOpenController(chrome);
chrome.action.onClicked.addListener(() => {
  chrome.tabs.create({ url: chrome.runtime.getURL('index.html') });
});
chrome.runtime.onInstalled.addListener(() => autoOpen.configure().catch(console.error));
chrome.runtime.onStartup.addListener(() => autoOpen.configure().catch(console.error));
chrome.permissions.onRemoved.addListener(() => autoOpen.configure().catch(console.error));
chrome.tabs.onRemoved.addListener(tabId => autoOpen.tabClosed(tabId).catch(console.error));
chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (sender.id !== chrome.runtime.id || !sender.url?.startsWith(chrome.runtime.getURL(''))) return false;
  let result;
  if (message.type === 'auto-status') result = autoOpen.status();
  else if (message.type === 'auto-configure') result = autoOpen.configure({
    autoOpenWeb: !!message.autoOpenWeb, autoOpenLocal: !!message.autoOpenLocal,
  });
  else if (message.type === 'open-native') result = autoOpen.openNative(message.source);
  else if (message.type === 'extension-details') result = chrome.tabs.create({
    url: `${/Edg\//.test(navigator.userAgent) ? 'edge' : 'chrome'}://extensions/?id=${chrome.runtime.id}`,
  });
  else return false;
  result.then(value => respond({ ok: true, value }), error => respond({ ok: false, error: error.message }));
  return true;
});
