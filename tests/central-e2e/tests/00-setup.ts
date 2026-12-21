// SPDX-License-Identifier: GPL-3.0-only
// Signs the administrator in once (the other specs reuse the session) and empties the evidence of an earlier run.
import { expect, test as setup } from '@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { admin, adminState, evidenceDir, prefix } from '../support/env';
import { evidence, signIn } from '../support/ui';

setup('sign in as the administrator', async ({ page }) => {
  if (fs.existsSync(evidenceDir)) {
    for (const file of fs.readdirSync(evidenceDir)) {
      if (/^\d+-.*\.png$/.test(file)) fs.rmSync(path.join(evidenceDir, file));
    }
  }
  console.log(`Run "${prefix}": everything the suite creates starts with this.`);
  // Without this script no page becomes interactive and every later step would only time out.
  const script = await page.request.get('/_framework/blazor.web.js');
  expect(script.status(), '/_framework/blazor.web.js is not served: the published server lacks its Blazor script').toBe(200);
  const { email, password } = admin();
  await signIn(page, email, password);
  await page.context().storageState({ path: adminState });
  await evidence(page, 'signed-in-overview', undefined, [page.locator('main table')]);
});
