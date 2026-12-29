// SPDX-License-Identifier: GPL-3.0-only
// The preferred language of the church, and that everyone can choose their own.
import { randomBytes } from 'node:crypto';
import { BrowserContext, expect, Page, test } from '@playwright/test';
import { createAccount, deleteAccount } from '../support/accounts';
import { emailPrefix, prefix } from '../support/env';
import { evidence, freshContext, signIn } from '../support/ui';

test.describe.configure({ mode: 'serial' });

const heading = (page: Page, name: string) => page.getByRole('heading', { level: 1, name, exact: true });

/** Chooses on /settings, whatever the language of the page is now. */
async function preferred(page: Page, code: string): Promise<void> {
  await page.goto('/settings');
  await page.locator('form[action="/settings/language"] select').selectOption(code);
  await page.locator('form[action="/settings/language"] button[type=submit]').click();
  await expect(page).toHaveURL(/changed=1/);
}

let member: BrowserContext | undefined;
let before = 'en';

test.beforeAll(async ({ browser }) => {
  // The own choice of the administrator is not touched, so this reads what the church has now.
  const page = await (await browser.newContext()).newPage();
  await page.goto('/settings');
  before = await page.locator('form[action="/settings/language"] select').inputValue();
  await page.context().close();
});

test.afterAll(async ({ browser }) => {
  await member?.close();
  const page = await (await browser.newContext()).newPage();
  await preferred(page, before);
  await page.context().close();
});

test('the church language is the start for everyone, and a person can choose another', async ({ page, browser }, info) => {
  const account = {
    email: `${emailPrefix}language${info.retry}@e2e.example.org`,
    name: `${prefix} language ${info.retry}`,
    password: randomBytes(18).toString('base64url'),
    roles: ['Viewer'],
  };
  await createAccount(page, account);

  member = await freshContext(browser);
  const own = await member.newPage();
  await signIn(own, account.email, account.password);

  await preferred(page, 'nl');
  await expect(heading(page, 'Instellingen')).toBeVisible();
  await expect(page.locator('html')).toHaveAttribute('lang', 'nl');
  await evidence(page, 'language-settings-nl');
  for (const [url, name] of [['/songs', 'Liederen'], ['/songs/new', 'Nieuw lied'], ['/songs/import', 'Importeren uit SongSelect'], ['/services', 'Diensten'],
    ['/bibles', 'Bijbels'], ['/bibles/download', 'Gratis bijbels downloaden'], ['/media', 'Media']]) {
    await page.goto(url);
    await expect(heading(page, name)).toBeVisible();
    await evidence(page, `language${url.replaceAll('/', '-')}-nl`);
  }

  await own.goto('/account');
  await expect(heading(own, 'Mijn account')).toBeVisible();
  await evidence(own, 'language-account-nl');

  await own.locator('form[action="/account/language"] select').selectOption('de');
  await own.locator('form[action="/account/language"] button[type=submit]').click();
  await expect(heading(own, 'Mein Konto')).toBeVisible();
  await expect(own.locator('html')).toHaveAttribute('lang', 'de');

  // The choice of one person does not change the church, and the other way round.
  await preferred(page, 'fr');
  await expect(page.locator('html')).toHaveAttribute('lang', 'fr');
  await own.goto('/');
  await expect(own.locator('html')).toHaveAttribute('lang', 'de');
  await evidence(own, 'language-home-de');

  // Back to following the church.
  await own.goto('/account');
  await own.locator('form[action="/account/language"] select').selectOption('');
  await own.locator('form[action="/account/language"] button[type=submit]').click();
  await expect(own.locator('html')).toHaveAttribute('lang', 'fr');

  await preferred(page, 'en');
  await deleteAccount(page, account.email);
});

test('someone who is not signed in can choose a language on the sign-in page', async ({ browser }) => {
  const context = await freshContext(browser);
  const page = await context.newPage();
  await page.goto('/login');
  await page.getByRole('button', { name: 'Nederlands' }).click();
  await expect(page.locator('html')).toHaveAttribute('lang', 'nl');
  await expect(page).toHaveURL(/\/login/);
  await evidence(page, 'language-login-nl');
  await context.close();
});
