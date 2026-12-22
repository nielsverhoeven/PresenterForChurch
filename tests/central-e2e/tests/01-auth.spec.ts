// SPDX-License-Identifier: GPL-3.0-only
import { expect, test } from '@playwright/test';
import { admin, baseURL } from '../support/env';
import { evidence, signIn, signOut, submitSignIn } from '../support/ui';

// Sessions of its own: signing out must not end the shared administrator session.
test.use({ storageState: { cookies: [], origins: [] } });
test.describe.configure({ mode: 'serial' });

test('an anonymous visitor is sent to the sign-in page', async ({ page }) => {
  for (const url of ['/', '/songs', '/services', '/users', '/account']) {
    await page.goto(url);
    await expect(page).toHaveURL(/\/login\?ReturnUrl=/i);
    await expect(page.getByRole('heading', { name: 'Sign in', level: 1 })).toBeVisible();
  }
  await evidence(page, 'anonymous-redirected-to-sign-in');
});

test('a wrong password is refused with a message', async ({ page }) => {
  await page.goto('/login');
  await submitSignIn(page, admin().email, 'not-the-password-of-anyone');
  await expect(page.getByRole('alert')).toContainText('Sign-in failed. Check the address and password');
  await expect(page.getByRole('button', { name: 'Sign out' })).toHaveCount(0);
  await evidence(page, 'wrong-password-message');
});

test('sign in, My account, sign out', async ({ page }) => {
  const { email, password } = admin();
  await signIn(page, email, password);
  await page.goto('/account');
  await expect(page.getByRole('heading', { name: 'My account' })).toBeVisible();
  const value = (term: string) => page.locator('dt', { hasText: term }).locator('xpath=following-sibling::dd[1]');
  await expect(value('Name')).not.toBeEmpty();
  await expect(value('E-mail')).toHaveText(email, { ignoreCase: true });
  await expect(value('Roles')).toContainText('Administrator');
  await evidence(page, 'my-account');

  await signOut(page);
  await page.goto('/account');
  await expect(page).toHaveURL(/\/login\?ReturnUrl=/i);
});

test('a return address to another site is not followed', async ({ page }) => {
  const elsewhere: string[] = [];
  await page.route((url) => url.hostname === 'example.org', (route) => {
    elsewhere.push(route.request().url());
    return route.abort();
  });
  const { email, password } = admin();
  await page.goto('/login?returnUrl=https://example.org');
  await submitSignIn(page, email, password);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
  expect(new URL(page.url()).origin).toBe(new URL(baseURL).origin);
  expect(new URL(page.url()).pathname).toBe('/');
  expect(elsewhere).toEqual([]);
  await evidence(page, 'open-redirect-stays-local', undefined, [page.locator('main table')]);
  await signOut(page);
});

test('pages carry the security headers', async ({ request }) => {
  const response = await request.get('/login');
  expect(response.status()).toBe(200);
  const headers = response.headers();
  expect(headers['content-security-policy']).toContain("default-src 'self'");
  expect(headers['content-security-policy']).toContain("frame-ancestors 'none'");
  expect(headers['x-content-type-options']).toBe('nosniff');
  expect(headers['x-frame-options']).toBe('DENY');
});

test('/healthz answers without a sign-in', async ({ request }) => {
  const response = await request.get('/healthz', { maxRedirects: 0 });
  expect(response.status()).toBe(200);
  expect(await response.json()).toEqual({ status: 'ok' });
});

test('the sync API answers 401 as JSON without a token', async ({ request }) => {
  for (const url of ['/api/sync/v1/info', '/api/sync/v1/changes?since=0']) {
    const response = await request.get(url, { maxRedirects: 0 });
    expect(response.status(), url).toBe(401);
    expect(response.headers()['content-type'], url).toContain('application/json');
    expect((await response.json()).code, url).toBe('unauthorized');
  }
});
