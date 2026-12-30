import { sourceFromReaderUrl } from '../auto-open.js';
const shared=localStorage.getItem('leaf-library-mode')==='shared'&&location.search!=='?stream'&&!location.hash.startsWith('#file=')&&!sourceFromReaderUrl(location.href);
export const Adapter=shared?(await import('./shared-library.js')).SharedLibraryAdapter:(await import('../shared/browser-library.js')).BrowserAdapter;
