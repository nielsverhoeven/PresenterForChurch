// SPDX-License-Identifier: GPL-3.0-only
import { Browser, BrowserContext, expect, Page, test } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { emailPrefix, prefix } from '../support/env';
import { createSong, ensureSong, ensureTheme, findSongs, fixtureSong, fixtureTheme, searchBox, songRow, themeTile } from '../support/library';
import { createService, openService, saved } from '../support/services';
import { accountRow, createAccount, deleteAccount } from '../support/accounts';
import { evidence, expectStored, freshContext, open, others, signIn, submitSignIn } from '../support/ui';

test.describe.configure({ mode: 'serial' });

interface Account { email: string; name: string; password: string; roles: string[] }

let accounts: Record<'viewer' | 'library' | 'planner' | 'none', Account>;
let serviceUrl: string;
let serviceName: string;
const contexts: BrowserContext[] = [];
let viewerPage: Page;

test.beforeAll(({}, info) => {
  const account = (role: string, roles: string[]): Account => ({
    email: `${emailPrefix}${role}${info.retry}@e2e.example.org`,
    name: `${prefix} ${role} ${info.retry}`,
    password: randomBytes(18).toString('base64url'),
    roles,
  });
  accounts = {
    viewer: account('viewer', ['Viewer']),
    library: account('library', ['Library editor']),
    planner: account('planner', ['Service planner']),
    none: account('none', []),
  };
  serviceName = `${prefix} roles service ${info.retry}`;
});

test.afterAll(async () => {
  for (const context of contexts) await context.close();
});

async function as(browser: Browser, account: Account): Promise<Page> {
  const context = await freshContext(browser);
  contexts.push(context);
  const page = await context.newPage();
  await signIn(page, account.email, account.password);
  return page;
}

async function expectNoAccess(page: Page, url: string): Promise<void> {
  await page.goto(url);
  await expect(page, url).toHaveURL(/\/no-access/);
  await expect(page.getByRole('heading', { name: 'No access to this page' }), url).toBeVisible();
}

const mainNav = (page: Page) => page.getByRole('navigation', { name: 'Main' });

test('the administrator creates the accounts', async ({ page }) => {
  await ensureSong(page);
  serviceUrl = await createService(page, serviceName);
  for (const account of Object.values(accounts)) await createAccount(page, account);
  for (const account of Object.values(accounts)) await expect(accountRow(page, account.email)).toBeVisible();
  await expect(accountRow(page, accounts.none.email)).toContainText('No access');
  await evidence(page, 'accounts-created', undefined, [others(page)]);
});

test('a viewer reads but cannot change', async ({ browser }) => {
  viewerPage = await as(browser, accounts.viewer);
  const page = viewerPage;
  for (const link of ['Devices', 'Users', 'Activity']) await expect(mainNav(page).getByRole('link', { name: link })).toHaveCount(0);

  await findSongs(page, fixtureSong);
  await expect(songRow(page, fixtureSong)).toBeVisible();
  await expect(page.getByRole('link', { name: 'New song' })).toHaveCount(0);
  await songRow(page, fixtureSong).getByRole('link').click();
  await expect(page.getByRole('textbox', { name: 'Title' })).toHaveValue(fixtureSong);
  await expect(page.getByRole('textbox', { name: 'Title' })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Delete', exact: true })).toHaveCount(0);
  await evidence(page, 'viewer-song-read-only');

  await openService(page, serviceUrl);
  await expect(page.getByText('You can read this service but not change it.')).toBeVisible();
  await expect(page.getByRole('button', { name: '+ Song' })).toHaveCount(0);
  for (const [url, control] of [['/bibles', '#bible-file'], ['/media', '#media-files']]) {
    await open(page, url);
    await expect(page.locator(control)).toHaveCount(0);
  }
  await open(page, '/themes');
  await expect(page.getByRole('link', { name: 'New theme' })).toHaveCount(0);
  await searchBox(page).fill(fixtureTheme);
  await themeTile(page, fixtureTheme).getByRole('link', { name: fixtureTheme, exact: true }).click();
  await expect(page.locator('.theme-canvas .preview')).toBeVisible();
  await expect(page.locator('#theme-name')).toBeDisabled();
  await expect(page.locator('#add-block')).toHaveCount(0);
  const layout = await page.locator('.theme-canvas').getAttribute('data-state');
  await page.locator('.theme-blocks li .name').first().click();
  await expect(page.locator('#block-x')).toBeDisabled();
  await page.locator('.theme-canvas').focus();
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('Delete');
  await page.waitForTimeout(300);
  expect(JSON.parse((await page.locator('.theme-canvas').getAttribute('data-state'))!).blocks).toEqual(JSON.parse(layout!).blocks);

  for (const url of ['/users', '/devices', '/activity']) await expectNoAccess(page, url);
  await evidence(page, 'viewer-no-access-page');
});

test('a library editor changes songs, not services', async ({ browser }) => {
  const page = await as(browser, accounts.library);
  const title = `${prefix} role song ${test.info().retry}`;
  await createSong(page, title, 'E2E placeholder line of the library editor');
  await findSongs(page, title);
  await expect(songRow(page, title)).toBeVisible();
  await expect(songRow(page, title)).toContainText(accounts.library.email);
  await evidence(page, 'library-editor-saved-song', undefined, [others(page)]);

  await open(page, '/services');
  await page.getByLabel('Search by name').fill(serviceName);
  await expect(page.getByRole('link', { name: serviceName, exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'New service' })).toHaveCount(0);
  await openService(page, serviceUrl);
  await expect(page.getByText('You can read this service but not change it.')).toBeVisible();
  await expect(page.getByRole('button', { name: '+ Song' })).toHaveCount(0);
  await expect(page.getByLabel('Status')).toHaveCount(0);
  await evidence(page, 'library-editor-service-read-only');
  await expectNoAccess(page, '/users');
});

test('a service planner changes services, not songs', async ({ browser }) => {
  const page = await as(browser, accounts.planner);
  await openService(page, serviceUrl);
  await page.getByRole('button', { name: '+ Song' }).click();
  const picker = page.getByRole('dialog', { name: 'Add a song' });
  await picker.getByRole('searchbox').fill(fixtureSong);
  await picker.getByRole('button', { name: new RegExp(fixtureSong) }).click();
  await expect(saved(page)).toBeVisible();
  await expectStored(page, serviceUrl, async (fresh) => {
    await expect(fresh.locator('ol.svc-order .svc-what strong')).toHaveText([fixtureSong], { timeout: 2000 });
  });
  await evidence(page, 'planner-changed-service');

  await findSongs(page, fixtureSong);
  await expect(page.getByRole('link', { name: 'New song' })).toHaveCount(0);
  await songRow(page, fixtureSong).getByRole('link').click();
  await expect(page.getByRole('textbox', { name: 'Title' })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toHaveCount(0);
  await page.goto('/songs/new');
  await expect(page.getByText('This song does not exist (any more).')).toBeVisible();
  await expectNoAccess(page, '/devices');
});

test('an account without roles sees only the no-access page', async ({ browser }) => {
  const page = await as(browser, accounts.none);
  for (const url of ['/', '/songs', '/services', '/media', '/users']) {
    await page.goto(url);
    await expect(page.getByRole('heading', { name: 'No access yet' }), url).toBeVisible();
  }
  for (const link of ['Home', 'Services', 'Songs', 'Users']) await expect(mainNav(page).getByRole('link', { name: link })).toHaveCount(0);
  await expect(mainNav(page).getByRole('link', { name: 'My account' })).toBeVisible();
  await evidence(page, 'account-without-role');
});

test('disabling an account ends its session', async ({ page, browser }) => {
  const account = accounts.viewer;
  await open(viewerPage, '/songs');
  await expect(searchBox(viewerPage)).toBeVisible();

  await open(page, '/users');
  await page.getByRole('button', { name: `Edit ${account.email}`, exact: true }).click();
  await page.getByRole('checkbox', { name: 'Disabled' }).check();
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(accountRow(page, account.email)).toContainText('Disabled');

  await viewerPage.reload();
  await expect(viewerPage).toHaveURL(/\/login/);
  await evidence(viewerPage, 'disabled-account-session-ended');

  const context = await freshContext(browser);
  contexts.push(context);
  const again = await context.newPage();
  await again.goto('/login');
  await submitSignIn(again, account.email, account.password);
  await expect(again.getByRole('alert')).toContainText('Sign-in failed');
});

test('delete the accounts', async ({ page }) => {
  for (const account of Object.values(accounts)) await deleteAccount(page, account.email);
});
