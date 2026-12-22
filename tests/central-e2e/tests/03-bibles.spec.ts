// SPDX-License-Identifier: GPL-3.0-only
// The "Bible" is two invented verses.
import { expect, test } from '@playwright/test';
import { prefix, runId } from '../support/env';
import { bibleRow, saveBibleForm, searchBox, uploadBible } from '../support/library';
import { evidence, open, others, ready } from '../support/ui';

test.describe.configure({ mode: 'serial' });

let id: string;
let name: string;

test.beforeAll(({}, info) => {
  id = `E2E${runId}B${info.retry}`;
  name = `${prefix} Bible ${info.retry}`;
});

test('upload a Zefania XML file and save it', async ({ page }) => {
  await uploadBible(page, name);
  await expect(page.getByText('2 verses in the file.')).toBeVisible();
  await expect(page.locator('#bible-name')).toHaveValue(name);
  await saveBibleForm(page, id, name);
  await expect(page.getByText(`"${name}" is saved.`)).toBeVisible();
  await searchBox(page).fill(id);
  await expect(bibleRow(page, id)).toContainText(name);
  await expect(bibleRow(page, id).locator('td[data-label="Verses"]')).toHaveText('2');
  await expect(bibleRow(page, id).locator('td[data-label="Language"]')).toHaveText('en');
  await evidence(page, 'bible-uploaded', undefined, [others(page)]);
});

test('a second Bible with the same translation id is refused', async ({ page }) => {
  await uploadBible(page, `${name} again`);
  await saveBibleForm(page, id, `${name} again`);
  await expect(page.getByRole('alert')).toContainText(`There is already a Bible with the translation id ${id}.`);
  await evidence(page, 'bible-duplicate-id-refused', undefined, [others(page)]);
  await page.getByRole('button', { name: 'Cancel' }).click();
  await searchBox(page).fill(id);
  await expect(bibleRow(page, id)).toHaveCount(1);
});

test('edit the metadata', async ({ page }) => {
  await open(page, '/bibles');
  await searchBox(page).fill(id);
  await page.getByRole('button', { name: `Edit ${name}`, exact: true }).click();
  await expect(page.locator('#bible-id')).toHaveAttribute('readonly', '');
  await page.getByRole('textbox', { name: 'Licence note' }).fill('E2E licence note');
  await page.locator('#bible-name').fill(`${name} edited`);
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText(`"${name} edited" is saved.`)).toBeVisible();

  await page.reload();
  await ready(page);
  await searchBox(page).fill(id);
  await expect(bibleRow(page, id)).toContainText(`${name} edited`);
  await expect(bibleRow(page, id)).toContainText('E2E licence note');
  await evidence(page, 'bible-metadata-edited', undefined, [others(page)]);
});

test('delete the Bible', async ({ page }) => {
  await open(page, '/bibles');
  await searchBox(page).fill(id);
  await page.getByRole('button', { name: `Delete ${name} edited`, exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.getByText(`"${name} edited" is deleted.`)).toBeVisible();
  await expect(bibleRow(page, id)).toHaveCount(0);
});
