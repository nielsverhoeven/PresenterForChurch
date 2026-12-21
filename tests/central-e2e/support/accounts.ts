// SPDX-License-Identifier: GPL-3.0-only
import { expect, Locator, Page } from '@playwright/test';
import { emailPrefix } from './env';
import { fillSecret, open } from './ui';

export const accountRow = (page: Page, email: string): Locator =>
  page.locator('table tbody tr').filter({ has: page.getByRole('button', { name: `Delete ${email}`, exact: true }) });

export async function createAccount(
  page: Page, account: { email: string; name: string; password: string; roles: string[] },
): Promise<void> {
  await open(page, '/users');
  await page.getByRole('button', { name: 'New local account' }).click();
  await page.getByRole('textbox', { name: 'E-mail' }).fill(account.email);
  await page.getByRole('textbox', { name: 'Name' }).fill(account.name);
  for (const role of ['Viewer', 'Library editor', 'Service planner', 'Administrator']) {
    await page.getByRole('checkbox', { name: role, exact: true }).setChecked(account.roles.includes(role));
  }
  await fillSecret(page.getByLabel(/^Password, at least/), account.password);
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('The account is made.')).toBeVisible();
}

export async function deleteAccount(page: Page, email: string): Promise<void> {
  if (!email.startsWith(emailPrefix)) throw new Error(`Not an account of this run: ${email}`);
  await open(page, '/users');
  await page.getByRole('button', { name: `Delete ${email}`, exact: true }).click();
  await page.getByRole('button', { name: 'Yes, delete' }).click();
  await expect(page.getByText('The account is deleted.')).toBeVisible();
  await expect(accountRow(page, email)).toHaveCount(0);
}
