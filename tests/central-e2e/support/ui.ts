// SPDX-License-Identifier: GPL-3.0-only
import { Browser, BrowserContext, expect, Locator, Page, Response, test } from '@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { baseURL, evidenceDir, prefix } from './env';

/** Pages render on the server first; a click only does something once the Blazor circuit has attached its handlers. */
export async function ready(page: Page): Promise<void> {
  await page.waitForFunction(() =>
    Array.from(document.querySelectorAll('main *')).some((element) =>
      Object.keys(element).some((key) => key.startsWith('_blazorEvents')),
    ),
  );
}

export async function open(page: Page, url: string): Promise<void> {
  await page.goto(url);
  await ready(page);
}

/** Types a secret without it becoming a step title in the report (a trace of a failed test still records it). */
export async function fillSecret(field: Locator, value: string): Promise<void> {
  await expect(field).toBeEditable();
  await field.evaluate((element, secret) => {
    const input = element as HTMLInputElement;
    input.value = secret;
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  }, value);
}

/**
 * Posts one of the sign-in forms. The server takes 10 of those a minute per client address: on "429" this waits for the
 * next minute and tries again.
 */
async function postAccountForm(page: Page, path_: string, submit: () => Promise<void>): Promise<void> {
  for (let attempt = 0; ; attempt++) {
    const [response] = await Promise.all([
      page.waitForResponse(
        (r: Response) => r.request().method() === 'POST' && new URL(r.url()).pathname === path_,
      ),
      submit(),
    ]);
    if (response.status() !== 429) {
      await page.waitForLoadState('load');
      return;
    }
    if (attempt >= 2) {
      throw new Error(`The server keeps refusing ${path_} with "429 Too Many Requests".`);
    }
    console.log(`Rate limit on ${path_}: waiting a minute.`);
    test.setTimeout(test.info().timeout + 75_000);
    await page.waitForTimeout(61_000);
    await page.goBack();
  }
}

/** Fills and posts the password form of the sign-in page that is already open. */
export async function submitSignIn(page: Page, email: string, password: string): Promise<void> {
  await postAccountForm(page, '/account/login', async () => {
    await page.getByLabel('E-mail').fill(email);
    await fillSecret(page.getByLabel('Password'), password);
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  });
}

export async function signIn(page: Page, email: string, password: string): Promise<void> {
  await page.goto('/login');
  await submitSignIn(page, email, password);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

export async function signOut(page: Page): Promise<void> {
  await postAccountForm(page, '/logout', () => page.getByRole('button', { name: 'Sign out' }).click());
  await expect(page).toHaveURL(/\/login$/);
}

/** A browser that is signed in as nobody. */
export async function freshContext(browser: Browser): Promise<BrowserContext> {
  return browser.newContext({ baseURL, storageState: { cookies: [], origins: [] }, viewport: { width: 1280, height: 800 } });
}

/**
 * A numbered screenshot in the evidence folder, also attached to the report. It takes the viewport, or one element (a full
 * page capture would show the sticky bars in the middle). Rows of others on the server are blacked out by <c>hideOthers</c>.
 */
export async function evidence(page: Page, name: string, target?: Locator, mask: Locator[] = []): Promise<void> {
  fs.mkdirSync(evidenceDir, { recursive: true });
  const taken = fs.readdirSync(evidenceDir).map((file) => Number(/^(\d+)-.*\.png$/.exec(file)?.[1] ?? 0));
  const number = String(Math.max(0, ...taken) + 1).padStart(2, '0');
  const file = path.join(evidenceDir, `${number}-${name}.png`);
  if (target) {
    await target.screenshot({ path: file, mask, animations: 'disabled' });
  } else {
    await page.screenshot({ path: file, mask, animations: 'disabled' });
  }
  await test.info().attach(`${number}-${name}`, { path: file, contentType: 'image/png' });
}

/** Table rows and tiles that this run did not make: masked in screenshots, so that evidence holds no data of others. */
export function others(page: Page): Locator {
  return page.locator('main tbody tr, main ul.tiles > li, main ul.svc-services > li').filter({ hasNotText: prefix.slice(4) });
}

/**
 * Checks what the server has stored, in a second tab that loads the page anew. The editor saves by itself (typed text after a
 * pause), so this repeats until the assertions hold.
 */
export async function expectStored(page: Page, url: string, assertions: (fresh: Page) => Promise<void>): Promise<void> {
  const fresh = await page.context().newPage();
  try {
    await expect(async () => {
      await open(fresh, url);
      await assertions(fresh);
    }).toPass({ timeout: 40_000 });
  } finally {
    await fresh.close();
  }
}
