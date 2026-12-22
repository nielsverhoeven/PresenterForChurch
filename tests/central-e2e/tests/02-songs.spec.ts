// SPDX-License-Identifier: GPL-3.0-only
// Only invented placeholder lines: never real lyrics.
import { expect, test } from '@playwright/test';
import { prefix } from '../support/env';
import { findSongs, searchBox, songRow } from '../support/library';
import { evidence, open, others, ready } from '../support/ui';

test.describe.configure({ mode: 'serial' });

let title: string;
let url: string;

test.beforeAll(({}, info) => {
  title = `${prefix} song ${info.retry}`;
});

test('create a song with two verses, a chorus and an arrangement', async ({ page }) => {
  await open(page, '/songs/new');
  await page.getByRole('textbox', { name: 'Title' }).fill(title);
  await page.getByRole('textbox', { name: 'Text of V1' }).fill('E2E placeholder line one\nE2E placeholder line two');
  await page.getByRole('button', { name: '+ Verse' }).click();
  await page.getByRole('textbox', { name: 'Text of V2' }).fill('E2E placeholder line three');
  await page.getByRole('button', { name: '+ Chorus' }).click();
  await page.getByRole('textbox', { name: 'Text of R' }).fill('E2E placeholder chorus line');

  await page.getByRole('button', { name: '+ Arrangement' }).click();
  const arrangement = page.getByRole('group', { name: 'Arrangement Arrangement 1' });
  await arrangement.getByRole('textbox', { name: 'Name' }).fill('E2E order');
  await arrangement.getByRole('textbox', { name: 'Name' }).press('Tab'); // taken over on leaving the field
  const named = page.getByRole('group', { name: 'Arrangement E2E order' });
  await named.getByRole('button', { name: 'Add R to E2E order' }).click(); // V1 V2 R R
  await named.getByRole('button', { name: 'Move R at position 3 earlier' }).click(); // V1 R V2 R
  await expect(named.locator('ol.chips .badge')).toHaveText(['V1', 'R', 'V2', 'R']);

  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page).toHaveURL(/\/songs\/[0-9a-f-]{36}$/);
  url = new URL(page.url()).pathname;
  await evidence(page, 'song-saved');
});

test('the song is found by title and by first line', async ({ page }) => {
  await findSongs(page, title);
  await expect(songRow(page, title)).toHaveCount(1);
  await expect(songRow(page, title)).toContainText('E2E placeholder line one');
  await evidence(page, 'song-found-by-title', undefined, [others(page)]);

  await searchBox(page).fill('E2E placeholder line one');
  await expect(songRow(page, title)).toHaveCount(1);
  await searchBox(page).fill(`${title} that does not exist`);
  await expect(page.getByText('No song matches the search.')).toBeVisible();
});

test('an edit is still there after a reload', async ({ page }) => {
  await open(page, url);
  await page.getByRole('textbox', { name: 'Text of V2' }).fill('E2E placeholder line three, edited');
  await page.getByRole('textbox', { name: 'Authors (one per line)' }).fill('E2E Author');
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Saved.')).toBeVisible();

  await page.reload();
  await ready(page);
  await expect(page.getByRole('textbox', { name: 'Title' })).toHaveValue(title);
  await expect(page.getByRole('textbox', { name: 'Text of V1' })).toHaveValue('E2E placeholder line one\nE2E placeholder line two');
  await expect(page.getByRole('textbox', { name: 'Text of V2' })).toHaveValue('E2E placeholder line three, edited');
  await expect(page.getByRole('textbox', { name: 'Text of R' })).toHaveValue('E2E placeholder chorus line');
  await expect(page.getByRole('textbox', { name: 'Authors (one per line)' })).toHaveValue('E2E Author');
  await expect(page.getByRole('group', { name: 'Arrangement E2E order' }).locator('ol.chips .badge')).toHaveText(['V1', 'R', 'V2', 'R']);
  await evidence(page, 'song-after-reload');
});

test('delete the song after confirming', async ({ page }) => {
  await open(page, url);
  await page.getByRole('button', { name: 'Delete', exact: true }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Delete this song?' });
  await expect(dialog).toContainText(title);
  await evidence(page, 'song-delete-confirmation');
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).toHaveCount(0);

  await page.getByRole('button', { name: 'Delete', exact: true }).click();
  await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.getByText('The song is deleted.')).toBeVisible();
  await searchBox(page).fill(title);
  await expect(page.getByText('No song matches the search.')).toBeVisible();
  await page.goto(url);
  await expect(page.getByText('This song does not exist (any more).')).toBeVisible();
});
