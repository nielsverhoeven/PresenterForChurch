// SPDX-License-Identifier: GPL-3.0-only
// Making and removing library items through the web pages. Every "ensure" is safe to repeat.
import { expect, Locator, Page } from '@playwright/test';
import { prefix, runId } from './env';
import { png, zefania } from './files';
import { open } from './ui';

export const fixtureSong = `${prefix} fixture song`;
export const fixtureTheme = `${prefix} fixture theme`;
export const fixtureMedia = `${prefix} fixture.png`;
export const fixtureBible = { id: `E2E${runId}F`, name: `${prefix} fixture Bible` };

export const searchBox = (page: Page): Locator => page.locator('label.search input');

export const songRow = (page: Page, title: string): Locator =>
  page.locator('table.rows tbody tr').filter({ has: page.getByRole('link', { name: title, exact: true }) });

export async function findSongs(page: Page, text: string): Promise<void> {
  await open(page, '/songs');
  await searchBox(page).fill(text);
}

export async function createSong(page: Page, title: string, lines: string): Promise<void> {
  await open(page, '/songs/new');
  await page.getByRole('textbox', { name: 'Title' }).fill(title);
  await page.getByRole('textbox', { name: 'Text of V1' }).fill(lines);
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page).toHaveURL(/\/songs\/[0-9a-f-]{36}$/);
}

export async function ensureSong(page: Page, title = fixtureSong): Promise<void> {
  await findSongs(page, title);
  await expect(page.locator('table.rows, main p', { hasText: /song/i }).first()).toBeVisible();
  if ((await songRow(page, title).count()) === 0) {
    await createSong(page, title, 'E2E placeholder line one\nE2E placeholder line two');
  }
}

export async function uploadBible(page: Page, fileTitle: string): Promise<void> {
  await open(page, '/bibles');
  await page.locator('#bible-file').setInputFiles({ name: `${fileTitle}.xml`, mimeType: 'text/xml', buffer: zefania(fileTitle) });
  await expect(page.locator('#bible-id')).toBeVisible();
}

export async function saveBibleForm(page: Page, id: string, name: string): Promise<void> {
  await page.locator('#bible-id').fill(id);
  await page.locator('#bible-name').fill(name);
  await page.getByRole('button', { name: 'Save', exact: true }).click();
}

export const bibleRow = (page: Page, id: string): Locator =>
  page.locator('table.rows tbody tr').filter({ has: page.getByRole('cell', { name: id, exact: true }) });

export async function ensureBible(page: Page, bible = fixtureBible): Promise<void> {
  await open(page, '/bibles');
  await searchBox(page).fill(bible.id);
  await expect(bibleRow(page, bible.id).or(page.getByText(/Bible matches the search|no Bibles yet/))).toBeVisible();
  if ((await bibleRow(page, bible.id).count()) === 0) {
    await uploadBible(page, bible.name);
    await saveBibleForm(page, bible.id, bible.name);
    await expect(page.getByText(`"${bible.name}" is saved.`)).toBeVisible();
  }
}

export const mediaTile = (page: Page, name: string): Locator =>
  page.locator('ul.tiles > li').filter({ has: page.getByText(name, { exact: true }) });

export async function uploadMedia(page: Page, name: string, seed: number): Promise<void> {
  await open(page, '/media');
  await page.locator('#media-files').setInputFiles({ name, mimeType: 'image/png', buffer: png(64, 36, seed) });
  await expect(page.getByText(`${name}: added.`)).toBeVisible();
}

export async function ensureMedia(page: Page, name = fixtureMedia): Promise<void> {
  await open(page, '/media');
  await searchBox(page).fill(name);
  await expect(mediaTile(page, name).or(page.getByText(/file matches the search|no media files yet/))).toBeVisible();
  if ((await mediaTile(page, name).count()) === 0) {
    await uploadMedia(page, name, parseInt(runId.slice(-2), 36));
  }
}

export const themeTile = (page: Page, name: string): Locator =>
  page.locator('ul.tiles > li').filter({ has: page.getByRole('link', { name, exact: true }) });

export async function ensureTheme(page: Page, name = fixtureTheme): Promise<void> {
  await open(page, '/themes');
  await searchBox(page).fill(name);
  await expect(themeTile(page, name).or(page.getByText(/theme matches the search|no themes yet/))).toBeVisible();
  if ((await themeTile(page, name).count()) === 0) {
    await open(page, '/themes/new?template=General');
    await page.locator('#theme-name').fill(name);
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page.getByText('Saved.')).toBeVisible();
  }
}
