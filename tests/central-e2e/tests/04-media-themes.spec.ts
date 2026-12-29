// SPDX-License-Identifier: GPL-3.0-only
import { expect, Page, test } from '@playwright/test';
import { prefix } from '../support/env';
import { mediaTile, searchBox, themeTile, uploadMedia } from '../support/library';
import { evidence, open, others, ready } from '../support/ui';

test.describe.configure({ mode: 'serial' });

let fileName: string;
let renamed: string;
let theme: string;
let themeUrl: string;
let hash: string;

test.beforeAll(({}, info) => {
  fileName = `${prefix} picture ${info.retry}.png`;
  renamed = `${prefix} picture ${info.retry} renamed.png`;
  theme = `${prefix} theme ${info.retry}`;
});

async function find(page: Page, url: string, text: string): Promise<void> {
  await open(page, url);
  await searchBox(page).fill(text);
}

test('upload a picture: the thumbnail is served', async ({ page }) => {
  await uploadMedia(page, fileName, 40 + test.info().retry);
  await searchBox(page).fill(fileName);
  const tile = mediaTile(page, fileName);
  await expect(tile).toContainText('64 × 36');
  const image = tile.locator('img');
  const source = await image.getAttribute('src');
  expect(source).toMatch(/^\/files\/[0-9a-f]{64}$/);
  hash = source!.split('/')[2];
  const response = await page.request.get(source!);
  expect(response.status()).toBe(200);
  expect(response.headers()['content-type']).toBe('image/png');
  await expect.poll(() => image.evaluate((element) => (element as HTMLImageElement).naturalWidth)).toBe(64);
  await evidence(page, 'media-uploaded-thumbnail', undefined, [others(page)]);
});

test('rename and tag the picture', async ({ page }) => {
  await find(page, '/media', fileName);
  await page.getByRole('button', { name: `Edit ${fileName}`, exact: true }).click();
  await page.locator('#media-name').fill(renamed);
  await page.locator('#media-tags').fill('e2e-tag, e2e-second');
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText(`"${renamed}" is saved.`)).toBeVisible();

  await page.reload();
  await ready(page);
  await searchBox(page).fill(renamed);
  await expect(mediaTile(page, renamed)).toContainText('Tags: e2e-tag, e2e-second');
  await evidence(page, 'media-renamed-and-tagged', undefined, [others(page)]);
});

test('a theme with the picture as background shows it in the preview', async ({ page }) => {
  await open(page, '/themes/new?template=General');
  await page.locator('#theme-name').fill(theme);
  await page.locator('#inspect-theme').click();
  await page.locator('#theme-image').selectOption({ label: renamed });
  const preview = page.locator('.theme-canvas .preview');
  await expect(preview).toHaveAttribute('style', new RegExp(hash));
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page).toHaveURL(/\/themes\/[0-9a-f-]{36}$/);
  themeUrl = new URL(page.url()).pathname;

  await page.reload();
  await ready(page);
  await page.locator('#inspect-theme').click();
  await expect(page.locator('#theme-image option:checked')).toHaveText(renamed);
  await expect(preview).toHaveAttribute('style', new RegExp(hash));
  await page.waitForLoadState('networkidle'); // the background picture
  await evidence(page, 'theme-with-background-preview');
});

test('duplicate the theme', async ({ page }) => {
  await open(page, themeUrl);
  await page.locator('a.button', { hasText: 'Duplicate' }).click();
  await expect(page.locator('#theme-name')).toHaveValue(`${theme} (copy)`);
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Saved.')).toBeVisible();

  await find(page, '/themes', theme);
  await expect(themeTile(page, theme)).toHaveCount(1);
  await expect(themeTile(page, `${theme} (copy)`)).toHaveCount(1);
  await evidence(page, 'theme-duplicated', undefined, [others(page)]);
});

test('deleting a picture that is in use warns', async ({ page }) => {
  await find(page, '/media', renamed);
  await page.getByRole('button', { name: `Delete ${renamed}`, exact: true }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Delete this file?' });
  await expect(dialog).toContainText('it is still used by');
  await expect(dialog).toContainText(`the theme "${theme}" as its background`);
  await evidence(page, 'media-delete-warns-in-use', undefined, [others(page)]);
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(mediaTile(page, renamed)).toHaveCount(1);
});

test('delete the themes, then the picture', async ({ page }) => {
  for (const name of [`${theme} (copy)`, theme]) {
    await find(page, '/themes', name);
    await themeTile(page, name).getByRole('link', { name, exact: true }).click();
    await expect(page.locator('#theme-name')).toHaveValue(name);
    await page.getByRole('button', { name: 'Delete', exact: true }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(page.getByText('The theme is deleted.')).toBeVisible();
  }

  await find(page, '/media', renamed);
  await page.getByRole('button', { name: `Delete ${renamed}`, exact: true }).click();
  const dialog = page.getByRole('alertdialog');
  await expect(dialog).not.toContainText('still used by');
  await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.getByText(`"${renamed}" is deleted.`)).toBeVisible();
  await expect(mediaTile(page, renamed)).toHaveCount(0);
  expect((await page.request.get(`/files/${hash}`)).status()).toBe(404);
});
