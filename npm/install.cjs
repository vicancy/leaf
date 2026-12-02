const { createHash } = require('node:crypto');
const { createReadStream, createWriteStream } = require('node:fs');
const { mkdtemp, mkdir, readFile, writeFile, rm, rename, copyFile, access } = require('node:fs/promises');
const { tmpdir } = require('node:os');
const path = require('node:path');
const { Readable } = require('node:stream');
const { pipeline } = require('node:stream/promises');
const { execFileSync } = require('node:child_process');
const { version } = require('../package.json');
const { locations, instructions, connect, profile } = require('./extension.cjs');

async function removeOwned(directory, parent) {
  if (path.dirname(path.resolve(directory)) !== path.resolve(parent)) throw new Error('Invalid installation cleanup path.');
  await rm(directory, { recursive: true, force: true });
}

async function install() {
  // Source checkouts use npm install/ci for build dependencies, without downloading a release.
  if (process.env.npm_config_global !== 'true') return;
  if (process.platform !== 'win32' || process.arch !== 'x64') throw new Error('Leaf requires Windows x64.');
  const response = await fetch(`https://api.github.com/repos/vicancy/leaf/releases/tags/v${version}`, {
    headers: { 'User-Agent': 'Leaf npm installer', Accept: 'application/vnd.github+json' },
    signal: AbortSignal.timeout(30_000)
  });
  if (!response.ok) throw new Error(`Cannot find release v${version} (HTTP ${response.status}).`);
  const release = await response.json();
  const files = locations();
  const temporary = await mkdtemp(path.join(tmpdir(), 'leaf-install-'));
  const appDirectory = path.join(__dirname, 'app');
  try {
    // Verify both downloads before touching the installed extension.
    for (const name of ['Leaf-win-x64.zip', 'Leaf-extension.zip']) {
      const asset = release.assets.find(item => item.name === name);
      if (!asset) throw new Error(`${name} for v${version} is not available yet. Try again after the release finishes.`);
      const archive = path.join(temporary, name);
      console.log(`Downloading ${name} v${version}...`);
      const download = await fetch(asset.browser_download_url, { signal: AbortSignal.timeout(180_000) });
      if (!download.ok) throw new Error(`Download failed (HTTP ${download.status}).`);
      await pipeline(Readable.fromWeb(download.body), createWriteStream(archive));
      const hash = createHash('sha256');
      for await (const chunk of createReadStream(archive)) hash.update(chunk);
      if (asset.digest !== `sha256:${hash.digest('hex')}`) throw new Error(`${name} failed SHA-256 verification. No files were installed.`);
      const destination = path.join(temporary, name === 'Leaf-win-x64.zip' ? 'app' : 'extension');
      execFileSync('powershell.exe', ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command',
        "$ErrorActionPreference = 'Stop'; Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Archive') -Force; Expand-Archive -LiteralPath $env:LEAF_ARCHIVE -DestinationPath $env:LEAF_DESTINATION"
      ], { env: { ...process.env, LEAF_ARCHIVE: archive, LEAF_DESTINATION: destination }, windowsHide: true, stdio: 'inherit' });
    }
    await access(path.join(temporary, 'app', 'Leaf.exe'));
    await access(path.join(temporary, 'app', 'daemon', 'Leaf.Service.exe'));
    const manifest = JSON.parse(await readFile(path.join(temporary, 'extension', 'manifest.json'), 'utf8'));
    if (manifest.version !== version || manifest.key !== profile.key) throw new Error('The extension version or identity does not match this release.');

    await mkdir(files.home, { recursive: true });
    // Stage alongside the stable folder so the switch works even with TEMP on another drive.
    const { cp } = require('node:fs/promises');
    const staged = await mkdtemp(path.join(files.home, '.extension-'));
    const previous = `${staged}-previous`;
    let replaced = false;
    let activated = false;
    try {
      await cp(path.join(temporary, 'extension'), staged, { recursive: true });
      await mkdir(appDirectory, { recursive: true });
      await cp(path.join(temporary, 'app'), appDirectory, { recursive: true });
      try { await rename(files.directory, previous); replaced = true; }
      catch (error) { if (error.code !== 'ENOENT') throw error; }
      try { await rename(staged, files.directory); activated = true; }
      catch (error) { if (replaced) await rename(previous, files.directory); throw error; }
      await copyFile(path.join(temporary, 'Leaf-extension.zip'), files.archive);
      await writeFile(files.instructions, instructions());
    } finally {
      await removeOwned(staged, files.home);
      // Only our renamed extension directory is removed; the Native library is never touched.
      if (activated) await removeOwned(previous, files.home);
    }
    // Refresh an existing default-library connection after replacing the app files.
    const registration = path.join(files.library, 'native-host', 'registration.json');
    try {
      const saved = JSON.parse(await readFile(registration, 'utf8'));
      if (saved.binding.HostName === 'com.leaf.reader' && saved.developmentId === profile.id) connect(appDirectory, false, saved.binding.ScanRoot);
    } catch (error) {
      if (error.code !== 'ENOENT') console.warn(`Run leaf extension connect to refresh the desktop connection: ${error.message}`);
    }
    console.log(`Leaf v${version} is installed. Run leaf to open it.\n\n${instructions()}\nSaved instructions: ${files.instructions}`);
  } finally {
    await removeOwned(temporary, tmpdir());
  }
}

install().catch(error => { console.error(`Leaf installation failed: ${error.message}`); process.exitCode = 1; });
