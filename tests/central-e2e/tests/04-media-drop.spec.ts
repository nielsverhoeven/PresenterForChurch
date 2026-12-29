// SPDX-License-Identifier: GPL-3.0-only
import { expect, Page, test } from '@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { prefix } from '../support/env';
import { FileDrag } from '../support/drop';
import { png } from '../support/files';
import { mediaTile, searchBox } from '../support/library';
import { createService, deleteOpenService, openService, saved, tab } from '../support/services';
import { evidence, expectStored, open, others } from '../support/ui';

let folder: string;

test.beforeEach(({}, info) => {
  folder = info.outputPath('files');
  fs.mkdirSync(folder, { recursive: true });
});

function file(name: string, seed: number): string {
  const full = path.join(folder, name);
  fs.writeFileSync(full, png(64, 36, seed));
  return full;
}

async function deleteMedia(page: Page, name: string): Promise<void> {
  await open(page, '/media');
  await searchBox(page).fill(name);
  await page.getByRole('button', { name: `Delete ${name}`, exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.getByText(`"${name}" is deleted.`)).toBeVisible();
}

test('files dropped anywhere on the media page are uploaded', async ({ page }) => {
  const names = [1, 2].map((n) => `${prefix} dropped ${test.info().retry} ${n}.png`);
  await open(page, '/media');
  const area = page.locator('main');
  // On the heading: not on the file field, which takes a drop without our help.
  const drag = await FileDrag.over(page, page.getByRole('heading', { name: 'Media', level: 1 }), names.map((name, i) => file(name, 100 + i)));
  await expect(area).toHaveClass(/filedrop-over/);
  await evidence(page, 'media-files-above-the-page', undefined, [others(page)]);
  await drag.drop();
  for (const name of names) await expect(page.getByText(`${name}: added.`)).toBeVisible();
  await expect(area).not.toHaveClass(/filedrop-over/);
  await expect(page).toHaveURL(/\/media$/);
  for (const name of names) await expect(mediaTile(page, name)).toContainText('64 × 36');
  await evidence(page, 'media-files-dropped', undefined, [others(page)]);

  // The field works again afterwards, by dropping on the field itself, and each file is added once.
  const again = `${prefix} dropped ${test.info().retry} 3.png`;
  await (await FileDrag.over(page, page.locator('#media-files'), [file(again, 103)])).drop();
  await expect(page.getByText(`${again}: added.`)).toBeVisible();
  await searchBox(page).fill(again);
  await expect(mediaTile(page, again)).toHaveCount(1);
  for (const name of [...names, again]) await deleteMedia(page, name);
});

test('a folder is refused, and a drop beside the page does not leave it', async ({ page }) => {
  await open(page, '/media');
  await (await FileDrag.over(page, page.locator('main h1'), [folder])).drop();
  await expect(page.getByText('A folder cannot be added.')).toBeVisible();
  await (await FileDrag.over(page, page.getByRole('link', { name: 'Songs', exact: true }), [file('beside.png', 7)])).drop();
  await page.waitForTimeout(500);
  await expect(page).toHaveURL(/\/media$/);
  await expect(page.getByText('beside.png')).toHaveCount(0);
});

test('pictures dropped on a service go to the library and to the order', async ({ page }) => {
  const names = ['a', 'b', 'c', 'd'].map((n) => `${prefix} service drop ${test.info().retry} ${n}.png`);
  const url = await createService(page, `${prefix} drop service ${test.info().retry}`);
  await openService(page, url);
  const titles = page.locator('ol.svc-order .svc-what strong');
  await (await FileDrag.over(page, page.locator('main h1'), [file(names[0], 110), file(names[1], 111)])).drop();
  await expect(titles).toHaveText([names[0], names[1]]);
  await expect(page.getByText(`${names[1]}: added.`)).toBeVisible();
  await expect(saved(page)).toBeVisible();

  // Moving an item by its handle still works next to it.
  const rows = page.locator('ol.svc-order > li');
  await rows.nth(1).locator('.svc-handle').dragTo(rows.nth(0));
  await expect(titles).toHaveText([names[1], names[0]]);

  await tab(page, 'Media');
  await (await FileDrag.over(page, page.locator('.filedrop-box'), [file(names[2], 112)])).drop();
  await expect(page.locator('ul.svc-list > li')).toHaveCount(3);
  await evidence(page, 'service-pictures-dropped');
  // On another tab the box is hidden and dropping still works; an upload goes on when the tab changes.
  await tab(page, 'Songs');
  await expect(page.locator('.filedrop-box')).toBeHidden();
  const films = [path.join(folder, `${prefix} film ${test.info().retry}.mp4`), file(names[3], 113)];
  fs.writeFileSync(films[0], Buffer.alloc(3_000_000, 1));
  await (await FileDrag.over(page, page.locator('main h1'), films)).drop();
  await tab(page, 'Order');
  await expect(page.getByText(`${path.basename(films[0])}: added, but the application shows only`)).toBeVisible();
  await expect(titles).toHaveCount(5);
  await expectStored(page, url, async (fresh) => {
    await expect(fresh.locator('ol.svc-order .svc-what strong')).toHaveText([names[1], names[0], names[2], path.basename(films[0]), names[3]], { timeout: 2000 });
  });
  await openService(page, url);
  await deleteOpenService(page);
  await deleteMedia(page, path.basename(films[0]));
  for (const name of names) await deleteMedia(page, name);
});
