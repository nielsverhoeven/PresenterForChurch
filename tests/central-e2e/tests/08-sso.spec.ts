// SPDX-License-Identifier: GPL-3.0-only
// Optional: signs in through the identity provider of the server. Runs only when PFC_E2E_SSO_USER, PFC_E2E_SSO_PASSWORD and
// PFC_E2E_SSO_KIND=authentik are set. The account the server makes for that person is kept: the suite did not create it itself.
import { expect, Locator, Page, test } from '@playwright/test';
import { baseURL } from '../support/env';
import { evidence, fillSecret } from '../support/ui';

test.use({ storageState: { cookies: [], origins: [] }, trace: 'off' }); // no trace: it would hold the provider password

const user = process.env.PFC_E2E_SSO_USER;
const password = process.env.PFC_E2E_SSO_PASSWORD;
const kind = process.env.PFC_E2E_SSO_KIND;

/**
 * authentik's default flow: a user name field with a submit button, then a password field with a submit button (some
 * set-ups show both at once), and maybe a consent page. Its web components use open shadow roots, which locators pass.
 */
async function authentik(page: Page): Promise<void> {
  const name: Locator = page
    .getByRole('textbox', { name: /user ?name|e-?mail/i })
    .or(page.locator('input[name="uidField"]'))
    .first();
  const secret = page.locator('input[type="password"][name="password"]').or(page.getByLabel(/^password/i)).first();
  const submit = page.getByRole('button', { name: /^(log ?in|sign ?in|continue|next)$/i }).first();

  await name.fill(user!);
  if (!(await secret.isVisible())) await submit.click();
  await fillSecret(secret, password!);
  await submit.click();

  const origin = new URL(baseURL).origin;
  const consent = page.getByRole('button', { name: /^continue$/i });
  await expect(async () => {
    if (new URL(page.url()).origin !== origin && (await consent.isVisible()) && (await secret.count()) === 0) await consent.click();
    expect(new URL(page.url()).origin).toBe(origin);
  }).toPass({ timeout: 45_000 });
}

test('sign in through the identity provider', async ({ page }) => {
  test.skip(!user || !password || !kind, 'PFC_E2E_SSO_USER, _PASSWORD and _KIND are not set');
  expect(kind, 'PFC_E2E_SSO_KIND').toBe('authentik');

  await page.goto('/login');
  const button = page.locator('main a[href^="/login/oidc"]');
  await expect(button).toBeVisible();
  await evidence(page, 'sso-button');
  await button.click();
  await page.waitForURL((url) => url.origin !== new URL(baseURL).origin);
  await authentik(page);

  await expect(page).not.toHaveURL(/\/login/);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
  await page.goto('/account');
  await expect(page.getByRole('heading', { name: 'My account' })).toBeVisible();
  await expect(page.getByText('your password is managed there').or(page.getByRole('heading', { name: 'Change password' }))).toBeVisible();
  await evidence(page, 'sso-my-account');
  // Signed out again, here and at the provider.
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('button', { name: 'Sign out' })).toHaveCount(0);
});
