#!/usr/bin/env node
const { spawn, spawnSync } = require('node:child_process');
const { existsSync } = require('node:fs');
const path = require('node:path');
const { version } = require('../package.json');
const { locations, instructions, connect } = require('./extension.cjs');
const args = process.argv.slice(2);
const appDirectory = path.join(__dirname, 'app');

try {
  if (args.length === 1 && args[0] === '--version') {
    console.log(version);
  } else if (args.length === 1 && ['--help', '-h'].includes(args[0])) {
    console.log(`Leaf PDF reader for Windows x64

leaf                         Open your library
leaf "C:\\Books\\book.pdf"     Open a PDF
leaf --version               Show the installed version
leaf extension               Show the extension ZIP, folder and installation steps
leaf extension connect       Connect the extension to your default desktop library
leaf extension disconnect    Remove this installation's browser connection
leaf --library <command> --data-dir <directory>
                             Run library maintenance

Update: npm install -g --install-links github:vicancy/leaf
Save your work and close Leaf and its extension tabs before updating.
After updating, click Reload on Leaf in your browser's extensions page.`);
  } else if (args[0] === 'extension') {
    if (args.length === 1) {
      console.log(instructions());
      if (!existsSync(path.join(locations().directory, 'manifest.json'))) {
        throw new Error('The extension is missing. Reinstall Leaf with npm and allow install scripts.');
      }
    } else if (args.length === 2 && ['connect', 'disconnect'].includes(args[1])) {
      connect(appDirectory, args[1] === 'disconnect');
      console.log(args[1] === 'connect' ? 'Desktop connection ready. Choose Shared library in the extension settings.' : 'Desktop connection removed. Your library is unchanged.');
    } else throw new Error('Use leaf extension, leaf extension connect, or leaf extension disconnect.');
  } else {
    const executable = path.join(appDirectory, 'Leaf.exe');
    if (!existsSync(executable)) throw new Error('Leaf is not installed. Run npm install -g --install-links github:vicancy/leaf and allow install scripts.');
    if (args[0] === '--library') {
      if (args.length < 2) throw new Error('Provide a library maintenance command.');
      const serviceArgs = args[1] === 'unregister-native' && args.length === 2
        ? ['--unregister-native']
        : ['--command', args[1], '--app-executable', executable, ...args.slice(2)];
      const result = spawnSync(path.join(appDirectory, 'daemon', 'Leaf.Service.exe'), serviceArgs, { stdio: 'inherit', windowsHide: true });
      if (result.error) throw result.error;
      process.exitCode = result.status ?? 1;
    } else {
      const app = spawn(executable, args, { detached: true, stdio: 'ignore', windowsHide: true });
      app.once('error', error => { console.error(`Cannot start Leaf: ${error.message}`); process.exitCode = 1; });
      app.once('spawn', () => app.unref());
    }
  }
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
