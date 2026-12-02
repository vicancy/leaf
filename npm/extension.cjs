const path = require('node:path');
const { spawnSync } = require('node:child_process');
const { existsSync } = require('node:fs');
const { development: profile } = require('../native/extension-profiles.json');

function locations() {
  if (!process.env.LOCALAPPDATA) throw new Error('Windows LOCALAPPDATA is unavailable.');
  const home = path.resolve(process.env.LOCALAPPDATA, 'Leaf');
  return {
    home,
    directory: path.join(home, 'BrowserExtension'),
    archive: path.join(home, 'Leaf-extension.zip'),
    instructions: path.join(home, 'EXTENSION.txt'),
    library: path.join(home, 'Native')
  };
}

function instructions() {
  const files = locations();
  return `Leaf browser extension

ZIP: ${files.archive}
Unpacked folder: ${files.directory}

1. Open edge://extensions or chrome://extensions.
2. Turn on Developer mode.
3. Click Load unpacked and select the unpacked folder above (not the ZIP).
4. Pin Leaf to the browser toolbar if you like.

To share the desktop library, open the desktop app once with leaf, then run:
  leaf extension connect
In the extension, open Settings and choose Shared library. Allow the connection.
Standalone browser reading also works without connecting to the desktop library.

To update, save your work and close Leaf and its extension tabs, then run:
  npm install -g --install-links github:vicancy/leaf
The folder and extension ID stay the same. Click Reload on Leaf at the browser's
extensions page, then reopen Leaf. Do not remove and reinstall the extension.

Run leaf extension to show these instructions again.
For automatic opening of local PDFs, also enable Allow access to file URLs in
the extension's details. Managed browsers may restrict developer extensions.
`;
}

function connect(appDirectory, disconnect = false, scanRoot = null) {
  const files = locations();
  const service = path.join(appDirectory, 'daemon', 'Leaf.Service.exe');
  if (!disconnect && !existsSync(path.join(files.library, 'library.manifest.json'))) {
    throw new Error('Open Leaf once to create your library, then run leaf extension connect again.');
  }
  const args = disconnect ? ['--unregister-native'] : [
    '--command', 'register-native', '--data-dir', files.library,
    '--app-executable', path.join(appDirectory, 'Leaf.exe'),
    '--development-extension-id', profile.id
  ];
  if (!disconnect && scanRoot) args.push('--scan-root', scanRoot);
  const result = spawnSync(service, args, { encoding: 'utf8', windowsHide: true });
  if (result.error || result.status !== 0) {
    throw new Error(result.error?.message || result.stderr.trim() || 'The desktop connection could not be configured.');
  }
}

module.exports = { locations, instructions, connect, profile };
