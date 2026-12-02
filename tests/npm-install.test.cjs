const { test, before, after } = require('node:test');
const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const { existsSync } = require('node:fs');
const { mkdtemp, mkdir, readFile, writeFile, copyFile, rm } = require('node:fs/promises');
const { tmpdir } = require('node:os');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { spawnSync } = require('node:child_process');
const root = path.resolve(__dirname, '..');
const metadata = require('../package.json');
const { development: profile } = require('../native/extension-profiles.json');
let workspace, repository, environment, nextEnvironment, firstCommit, secondCommit;

function succeeded(result) {
  assert.equal(result.status, 0, result.error?.message || `${result.stdout}\n${result.stderr}`);
  return result.stdout;
}
function npm(args, env = environment) {
  return spawnSync(process.execPath, [process.env.npm_execpath, ...args, '--no-audit', '--no-fund'], {
    cwd: root, env, encoding: 'utf8', windowsHide: true
  });
}
function git(args) {
  return succeeded(spawnSync('git', args, { cwd: repository, encoding: 'utf8', windowsHide: true })).trim();
}
function cli(prefix, args, env = environment) {
  return spawnSync(process.execPath, [path.join(prefix, 'node_modules/@vicancy/leaf/npm/cli.cjs'), ...args], {
    env, encoding: 'utf8', windowsHide: true
  });
}
async function fixture(version, old = false) {
  const directory = path.join(workspace, version);
  const app = path.join(directory, 'app'), extension = path.join(directory, 'extension');
  await mkdir(path.join(app, 'daemon'), { recursive: true });
  await mkdir(extension);
  await writeFile(path.join(app, 'Leaf.exe'), `app ${version}`);
  await writeFile(path.join(app, 'daemon/Leaf.Service.exe'), 'test service');
  await writeFile(path.join(extension, 'manifest.json'), JSON.stringify({ manifest_version: 3, name: 'Leaf', version, key: profile.key }));
  await writeFile(path.join(extension, 'index.html'), `extension ${version}`);
  if (old) await writeFile(path.join(extension, 'removed-in-next-version.js'), 'old code');
  const archives = {};
  for (const [name, source] of [['Leaf-win-x64.zip', app], ['Leaf-extension.zip', extension]]) {
    const archive = path.join(directory, name);
    succeeded(spawnSync('powershell.exe', ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command',
      "$ErrorActionPreference = 'Stop'; Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Archive') -Force; Compress-Archive -Path (Join-Path $env:FIXTURE '*') -DestinationPath $env:ARCHIVE"
    ], { env: { ...process.env, FIXTURE: source, ARCHIVE: archive }, encoding: 'utf8', windowsHide: true }));
    archives[name] = { path: archive, digest: `sha256:${createHash('sha256').update(await readFile(archive)).digest('hex')}` };
  }
  return { ...environment, TEST_VERSION: version, TEST_ARCHIVES: JSON.stringify(archives) };
}

before(async () => {
  workspace = await mkdtemp(path.join(path.resolve(tmpdir()), 'Leaf npm tests '));
  const preload = path.join(workspace, 'downloads.cjs');
  await writeFile(preload, `
    const { readFileSync } = require('node:fs');
    global.fetch = async url => {
      const archives = JSON.parse(process.env.TEST_ARCHIVES);
      if (url === 'https://api.github.com/repos/vicancy/leaf/releases/tags/v' + process.env.TEST_VERSION) {
        return Response.json({ assets: Object.entries(archives).filter(([name]) => name !== process.env.TEST_MISSING).map(([name, asset]) => ({
          name, browser_download_url: 'https://example.test/' + name,
          digest: name === process.env.TEST_CORRUPT ? 'sha256:' + '0'.repeat(64) : asset.digest
        })) });
      }
      for (const [name, asset] of Object.entries(archives)) if (url === 'https://example.test/' + name) return new Response(readFileSync(asset.path));
      throw new Error('Unexpected download: ' + url);
    };
  `);
  environment = { ...process.env,
    LOCALAPPDATA: path.join(workspace, 'local app data'),
    NODE_OPTIONS: `${process.env.NODE_OPTIONS || ''} --require "${preload.replaceAll('\\', '/')}"`,
    npm_config_cache: path.join(workspace, 'cache')
  };
  environment = await fixture(metadata.version, true);
  const nextVersion = metadata.version.replace(/\d+$/, value => Number(value) + 1);
  nextEnvironment = await fixture(nextVersion);
  const [packed] = JSON.parse(succeeded(npm(['pack', '--json', '--ignore-scripts', '--pack-destination', workspace])));
  assert(!packed.files.some(file => file.path.startsWith('src/') || file.path.includes('/bin/')), 'npm package contains only the launcher and installation metadata');
  repository = path.join(workspace, 'git repository');
  await mkdir(repository);
  for (const file of packed.files) {
    const destination = path.join(repository, file.path);
    await mkdir(path.dirname(destination), { recursive: true });
    await copyFile(path.join(root, file.path), destination);
  }
  git(['init', '--quiet']);
  function commit() {
    git(['add', '.']);
    git(['-c', 'user.name=Test', '-c', 'user.email=test@example.test', '-c', 'commit.gpgsign=false', 'commit', '--quiet', '-m', 'Test package']);
    return git(['rev-parse', 'HEAD']);
  }
  firstCommit = commit();
  await writeFile(path.join(repository, 'package.json'), JSON.stringify({ ...metadata, version: nextVersion }));
  secondCommit = commit();
});

after(async () => {
  if (workspace) {
    assert.equal(path.dirname(path.resolve(workspace)), path.resolve(tmpdir()));
    await rm(workspace, { recursive: true, force: true });
  }
});

test('Git install and upgrade keep one extension path and ID, replace obsolete files and preserve library data', async () => {
  const prefix = path.join(workspace, 'installed apps');
  const extension = path.join(environment.LOCALAPPDATA, 'Leaf/BrowserExtension');
  const library = path.join(environment.LOCALAPPDATA, 'Leaf/Native');
  await mkdir(library, { recursive: true });
  await writeFile(path.join(library, 'keep.db'), 'user library');
  for (const [commit, env] of [[firstCommit, environment], [secondCommit, nextEnvironment]]) {
    succeeded(npm(['install', '--global', '--install-links', '--prefix', prefix, '--offline', `git+${pathToFileURL(repository).href}#${commit}`], env));
    assert.equal(succeeded(cli(prefix, ['--version'], env)).trim(), env.TEST_VERSION);
    const manifest = JSON.parse(await readFile(path.join(extension, 'manifest.json'), 'utf8'));
    assert.equal(manifest.version, env.TEST_VERSION);
    assert.equal(manifest.key, profile.key);
    assert.equal(await readFile(path.join(extension, 'index.html'), 'utf8'), `extension ${env.TEST_VERSION}`);
    assert.equal(await readFile(path.join(prefix, 'node_modules/@vicancy/leaf/npm/app/Leaf.exe'), 'utf8'), `app ${env.TEST_VERSION}`);
    assert(succeeded(cli(prefix, ['extension'], env)).includes(extension));
    assert(succeeded(cli(prefix, ['extension'], env)).includes('Reload'));
    const missingLibrary = cli(prefix, ['extension', 'connect'], env);
    assert.notEqual(missingLibrary.status, 0);
    assert.match(missingLibrary.stderr, /Open Leaf once/);
  }
  assert.equal(existsSync(path.join(extension, 'removed-in-next-version.js')), false);
  assert.equal(await readFile(path.join(library, 'keep.db'), 'utf8'), 'user library');
  assert(existsSync(path.join(environment.LOCALAPPDATA, 'Leaf/Leaf-extension.zip')));
  assert(existsSync(path.join(environment.LOCALAPPDATA, 'Leaf/EXTENSION.txt')));
  const listed = JSON.parse(succeeded(npm(['list', '--global', '--prefix', prefix, '--depth=0', '--json'])));
  assert.equal(listed.dependencies[metadata.name].version, nextEnvironment.TEST_VERSION);
  assert(existsSync(path.join(prefix, 'leaf.cmd')));
  succeeded(npm(['uninstall', '--global', '--prefix', prefix, metadata.name]));
  assert.equal(existsSync(path.join(prefix, 'leaf.cmd')), false);
  assert.equal(await readFile(path.join(library, 'keep.db'), 'utf8'), 'user library');
  assert(existsSync(path.join(extension, 'manifest.json')), 'uninstall preserves the browser extension and its location');
});

test('a corrupt extension download or unfinished release preserves the existing extension', async () => {
  const extension = path.join(environment.LOCALAPPDATA, 'Leaf/BrowserExtension');
  const previous = await readFile(path.join(extension, 'manifest.json'), 'utf8');
  for (const env of [
    { ...environment, TEST_CORRUPT: 'Leaf-extension.zip' },
    { ...environment, TEST_MISSING: 'Leaf-extension.zip' }
  ]) {
    const prefix = path.join(workspace, env.TEST_CORRUPT ? 'bad hash' : 'missing asset');
    const result = npm(['install', '--global', '--install-links', '--prefix', prefix, '--offline', `git+${pathToFileURL(repository).href}#${firstCommit}`], env);
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, env.TEST_CORRUPT ? /SHA-256 verification/ : /not available yet/);
    assert.equal(await readFile(path.join(extension, 'manifest.json'), 'utf8'), previous);
    assert.equal(existsSync(path.join(prefix, 'node_modules/@vicancy/leaf/npm/app/Leaf.exe')), false);
  }
});
