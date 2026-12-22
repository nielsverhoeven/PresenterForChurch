// SPDX-License-Identifier: GPL-3.0-only
import { defineConfig, devices } from '@playwright/test';
import * as path from 'node:path';
import { adminState, baseURL, evidenceDir } from './support/env';

export default defineConfig({
  testDir: './tests',
  // One worker, one file after the other: the specs share one server and the sign-in rate limit.
  workers: 1,
  fullyParallel: false,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  timeout: 120_000,
  expect: { timeout: 15_000 },
  reporter: [
    ['list'],
    ['html', { open: 'never', outputFolder: 'playwright-report' }],
    ['junit', { outputFile: path.join(evidenceDir, 'junit.xml') }],
  ],
  use: {
    ...devices['Desktop Chrome'],
    viewport: { width: 1280, height: 800 },
    baseURL,
    actionTimeout: 20_000,
    trace: 'retain-on-failure',
  },
  projects: [
    // Signs the administrator in once; "cleanup" runs after everything else, also when tests failed.
    { name: 'setup', testMatch: /00-setup\.ts/, teardown: 'cleanup' },
    { name: 'e2e', testMatch: /0[1-8]-.*\.spec\.ts/, dependencies: ['setup'], use: { storageState: adminState } },
    { name: 'cleanup', testMatch: /09-cleanup\.spec\.ts/, use: { storageState: adminState } },
  ],
});
