// SPDX-License-Identifier: GPL-3.0-only
// The page that downloads free translations. The download itself needs the internet and puts real translations in the
// library, so that part runs only with PFC_E2E_DOWNLOADS=1.
import { expect, Locator, Page, test } from '@playwright/test';
import { bibleRow, searchBox } from '../support/library';
import { evidence, open } from '../support/ui';

test.describe.configure({ mode: 'serial' });

const translations = ['SV', 'BLT'];

const row = (page: Page, id: string): Locator =>
  page.locator('#bibles-catalogue tbody tr').filter({ hasText: `(${id})` });

async function remove(page: Page, ids: string[]): Promise<void> {
  await open(page, '/bibles');
  for (const id of ids) {
    await searchBox(page).fill(id);
    const own = bibleRow(page, id);
    await page.waitForTimeout(500);
    if ((await own.count()) === 1) {
      await own.getByRole('button', { name: /^Delete / }).click();
      await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
      await expect(own).toHaveCount(0);
    }
  }
}

test('the catalogue is reached from the Bibles page and can be searched', async ({ page }) => {
  await open(page, '/bibles');
  await page.getByRole('link', { name: 'Download free Bibles' }).click();
  await expect(page.getByRole('heading', { name: 'Download free Bibles' })).toBeVisible();
  await expect(row(page, 'SV')).toContainText('Public domain');
  await expect(page.locator('#bibles-download')).toBeDisabled();

  await searchBox(page).fill('dutch');
  await expect(row(page, 'SV')).toHaveCount(1);
  await expect(row(page, 'KJV')).toHaveCount(0);
  await searchBox(page).fill('biblia livre');
  await expect(row(page, 'BLIVRE')).toContainText('Bíblia Livre');
  await searchBox(page).fill('no such translation');
  await expect(page.getByText('No translation matches the search.')).toBeVisible();
  await searchBox(page).fill('');
  await expect(row(page, 'KJV')).toHaveCount(1);
  await evidence(page, 'bible-download-catalogue');
});

test('a translation of the live list of eBible.org is found and downloaded', async ({ page }) => {
  test.skip(process.env.PFC_E2E_DOWNLOADS !== '1', 'Set PFC_E2E_DOWNLOADS=1 to download real files.');
  test.setTimeout(120_000);
  const id = 'NLDGBV';
  await open(page, '/bibles/download');
  await page.locator('#bibles-source').selectOption('ebible');
  await expect(row(page, 'KJV')).toHaveCount(0);
  await expect(row(page, id)).toContainText('CC BY-SA 4.0', { timeout: 60_000 });
  await evidence(page, 'bible-download-live-list');
  await searchBox(page).fill('dutch');
  await expect(row(page, id)).toHaveCount(1);
  await expect(row(page, 'FRALSG')).toHaveCount(0);
  await expect(row(page, id), 'only on a server without this translation').not.toContainText('In the library');
  try {
    await row(page, id).getByRole('checkbox').check();
    await page.getByRole('button', { name: 'Download 1 translation' }).click();
    await expect(page.getByText('1 translation added to the library.')).toBeVisible({ timeout: 60_000 });
    await expect(row(page, id)).toContainText('In the library');
    await evidence(page, 'bible-downloaded-live-list');
    await open(page, '/bibles');
    await searchBox(page).fill(id);
    await expect(bibleRow(page, id).locator('td[data-label="Language"]')).toHaveText('nl');
  } finally {
    await remove(page, [id]);
  }
});

test('chosen translations are downloaded into the library', async ({ page }) => {
  test.skip(process.env.PFC_E2E_DOWNLOADS !== '1', 'Set PFC_E2E_DOWNLOADS=1 to download real files.');
  test.setTimeout(180_000);
  await open(page, '/bibles/download');
  for (const id of translations) {
    await expect(row(page, id), 'only on a server without these translations').not.toContainText('In the library');
  }

  try {
    for (const id of translations) {
      await row(page, id).getByRole('checkbox').check();
    }
    await page.getByRole('button', { name: 'Download 2 translations' }).click();
    await expect(page.locator('#bibles-cancel')).toBeVisible();
    await expect(page.getByText('2 translations added to the library.')).toBeVisible({ timeout: 150_000 });
    for (const id of translations) {
      await expect(row(page, id)).toContainText('In the library');
      await expect(row(page, id).getByRole('checkbox')).toHaveCount(0);
    }
    await evidence(page, 'bible-downloaded');

    await open(page, '/bibles');
    await searchBox(page).fill('SV');
    await expect(bibleRow(page, 'SV').locator('td[data-label="Verses"]')).toHaveText('31080');
    await expect(bibleRow(page, 'SV').locator('td[data-label="Language"]')).toHaveText('nl');
    await evidence(page, 'bible-downloaded-in-the-library');
  } finally {
    await remove(page, translations);
  }
});
