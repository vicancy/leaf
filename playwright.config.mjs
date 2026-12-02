import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './tests/browser',
  testMatch: ['clarity.spec.mjs', 'ideas-review.spec.mjs'],
  workers: 1,
  retries: 0,
  outputDir: '.qa/reader-tests',
  reporter: 'list',
  use: {
    headless: true,
    channel: process.platform==='win32' ? 'msedge' : 'chromium',
    baseURL: 'http://127.0.0.1:4175',
    viewport: {width:1280,height:900},
    deviceScaleFactor: 2,
  },
  webServer: {
    command: 'node scripts/serve.mjs',
    env: {LEAF_PORT:'4175'},
    url: 'http://127.0.0.1:4175',
    reuseExistingServer: false,
  },
});
