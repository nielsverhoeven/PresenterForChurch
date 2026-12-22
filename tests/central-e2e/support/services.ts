// SPDX-License-Identifier: GPL-3.0-only
import { expect, Locator, Page } from '@playwright/test';
import { open } from './ui';

export const serviceRow = (page: Page, name: string): Locator =>
  page.locator('ul.svc-services > li').filter({ has: page.getByRole('link', { name, exact: true }) });

/** Creates a service and returns its address; the editor is open afterwards. */
export async function createService(page: Page, name: string): Promise<string> {
  await open(page, '/services');
  await page.getByRole('textbox', { name: 'Name of the new service' }).fill(name);
  await page.getByRole('button', { name: 'New service' }).click();
  await expect(page).toHaveURL(/\/services\/[0-9a-f-]{36}$/);
  await expect(page.locator('div.svc[data-interactive="true"]')).toBeVisible();
  return new URL(page.url()).pathname;
}

export async function openService(page: Page, url: string): Promise<void> {
  await open(page, url);
  await expect(page.locator('div.svc[data-interactive="true"]')).toBeVisible();
}

export async function tab(page: Page, name: string): Promise<void> {
  const button = page.getByRole('tab', { name: new RegExp(`^${name}( \\(\\d+\\))?$`) });
  await button.click();
  await expect(button).toHaveAttribute('aria-selected', 'true');
}

export const saved = (page: Page): Locator => page.locator('.svc-save').getByText('Saved');

export async function deleteOpenService(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Delete', exact: true }).click();
  await page.getByRole('button', { name: 'Delete the service' }).click();
  await expect(page).toHaveURL(/\/services$/);
}
