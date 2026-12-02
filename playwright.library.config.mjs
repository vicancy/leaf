import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir:'./tests/browser',testMatch:['library-controls.spec.mjs','workspace-hosts.spec.mjs','reader-tools.spec.mjs','native-rendering.spec.mjs','bookmarks.spec.mjs','review-regressions.spec.mjs','source-versions.spec.mjs'],workers:1,retries:0,
  outputDir:'.qa/library-controls',reporter:'list',
  use:{headless:true,channel:process.platform==='win32'?'msedge':'chromium',viewport:{width:1280,height:900},trace:'retain-on-failure'},
});
