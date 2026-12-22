// SPDX-License-Identifier: GPL-3.0-only
// Import of a SongSelect download. Only invented placeholder lines and numbers: never real lyrics.
import { expect, test } from '@playwright/test';
import { prefix } from '../support/env';
import { evidence, open } from '../support/ui';

test.describe.configure({ mode: 'serial' });

let title: string;
let number: string;

function download(firstLine: string): string {
  return [
    title, '', 'Verse 1', firstLine, 'E2E import line two', '', 'Chorus', 'E2E import chorus line', '',
    'E. Example | T. Tester', `CCLI Song # ${number}`, '© 2001 Example Publishing',
    'For use solely with the SongSelect® Terms of Use. All rights reserved. www.ccli.com', 'CCLI License # 123456', '',
  ].join('\n');
}

test.beforeAll(({}, info) => {
  title = `${prefix} imported song ${info.retry}`;
  number = `99${String(Date.now() % 100000).padStart(5, '0')}${info.retry}`;
});

test('the songs page leads to the import, which shows the suite logo', async ({ page }) => {
  await open(page, '/songs');
  await page.getByRole('link', { name: 'Import from SongSelect' }).click();
  await expect(page.getByRole('heading', { name: 'Import from SongSelect', level: 1 })).toBeVisible();
  // The window with SongSelect itself is not opened here: the tests stay away from other people's sites.
  await expect(page.getByRole('button', { name: 'Open SongSelect beside this page' })).toBeEnabled();
  await expect(page.getByRole('link', { name: 'or in a new tab' })).toHaveAttribute('target', '_blank');
  const logo = page.locator('.nav a.brand img');
  await expect(logo).toBeVisible();
  expect(await logo.evaluate((img: HTMLImageElement) => img.complete && img.naturalWidth > 0)).toBe(true);
  const icon = await page.locator('link[rel="icon"]').getAttribute('href');
  expect((await page.request.get(icon!)).status()).toBe(200);
});

test('an uploaded download is shown first and then added', async ({ page }) => {
  await open(page, '/songs/import');
  await expect(page.getByRole('button', { name: 'Open SongSelect beside this page' })).toBeEnabled(); // the page's script is loaded
  await page.locator('#songselect-files').setInputFiles([
    { name: 'placeholder-lyrics.txt', mimeType: 'text/plain', buffer: Buffer.from(download('E2E import line one'), 'utf8') },
    { name: 'not-a-song.txt', mimeType: 'text/plain', buffer: Buffer.from('nothing', 'utf8') },
  ]);
  const row = page.locator('#songselect-preview tbody tr').filter({ hasText: title });
  await expect(row).toContainText('E. Example, T. Tester');
  await expect(row).toContainText(number);
  await expect(row).toContainText('2 sections');
  await expect(row).toContainText('New song');
  await expect(page.getByText('not-a-song.txt: no song could be read from this.')).toBeVisible();
  await evidence(page, 'songselect-preview', page.locator('main'));

  await page.getByRole('button', { name: 'Import 1 song' }).click();
  await expect(page.getByText('1 added, 0 replaced, 0 already up to date.')).toBeVisible();
  await expect(row).toContainText('Added');
  await row.getByRole('link', { name: title }).click();
  await expect(page.getByRole('textbox', { name: 'Title' })).toHaveValue(title);
  await expect(page.getByRole('textbox', { name: 'Text of V1' })).toHaveValue('E2E import line one\nE2E import line two');
});

test('pasted text with the same song number replaces the text of that song', async ({ page }) => {
  await open(page, '/songs/import');
  await expect(page.getByRole('button', { name: 'Open SongSelect beside this page' })).toBeEnabled(); // the page's script is loaded
  await page.getByText('Add a download or copied text yourself').click();
  await page.getByRole('textbox', { name: 'Or paste the copied lyrics here' }).fill(download('E2E import line changed'));
  await page.getByRole('button', { name: 'Read this text' }).click();
  const row = page.locator('#songselect-preview tbody tr').filter({ hasText: title });
  await expect(row).toContainText('Replaces the text of');
  await page.getByRole('button', { name: 'Import 1 song' }).click();
  await expect(page.getByText('0 added, 1 replaced, 0 already up to date.')).toBeVisible();
  await evidence(page, 'songselect-replaced', page.locator('main'));
  await row.getByRole('link', { name: title }).click();
  await expect(page.getByRole('textbox', { name: 'Text of V1' })).toHaveValue('E2E import line changed\nE2E import line two');
});

test('a download in the watched folder is picked up by itself', async ({ page }) => {
  // A folder picker cannot be driven from a test: a stand-in folder that the test puts files in.
  await page.addInitScript(() => {
    const files = new Map<string, { text: string; lastModified: number }>();
    const w = window as unknown as Record<string, unknown>;
    w.pfcTestDownload = (name: string, text: string) => files.set(name, { text, lastModified: Date.now() });
    w.showDirectoryPicker = async () => ({
      name: 'SongSelect',
      async *values() {
        for (const [name, file] of files) {
          yield { kind: 'file', name, getFile: async () => new File([file.text], name, { lastModified: file.lastModified }) };
        }
      },
    });
  });
  const watchedTitle = `${title} watched`;
  const watchedNumber = `${number}7`;
  const text = (line: string) => download(line).replace(title, watchedTitle).replace(number, watchedNumber);
  const drop = (name: string, content: string) =>
    page.evaluate(([n, c]) => (window as unknown as { pfcTestDownload: (n: string, c: string) => void }).pfcTestDownload(n, c), [name, content]);

  await open(page, '/songs/import');
  await drop('older-download.txt', text('E2E line that was there before'));
  await page.getByRole('button', { name: 'Choose the folder for SongSelect downloads' }).click();
  await expect(page.locator('#songselect-watching')).toContainText('SongSelect');

  await drop('notes.txt', 'Shopping list\n\nbread\nmilk\n'); // reads as a song, but has no CCLI song number
  await drop('watched-lyrics.txt', text('E2E watched line one'));
  const row = page.locator('#songselect-preview tbody tr').filter({ hasText: watchedTitle });
  await expect(row).toContainText('Added', { timeout: 15_000 });
  await expect(page.locator('#songselect-preview tbody tr')).toHaveCount(1); // not the older file, not the notes
  await evidence(page, 'songselect-watched-folder', page.locator('main'));

  // The same song again waits for a check, because it replaces a text.
  await drop('watched-lyrics (1).txt', text('E2E watched line changed'));
  const waiting = page.locator('#songselect-preview tbody tr').filter({ hasText: 'Replaces the text of' });
  await expect(waiting).toHaveCount(1, { timeout: 15_000 });
  await page.getByRole('button', { name: 'Import 1 song' }).click();
  await expect(page.getByText('0 added, 1 replaced, 0 already up to date.')).toBeVisible();

  await page.getByRole('button', { name: 'Stop watching' }).click();
  await expect(page.getByRole('button', { name: 'Choose the folder for SongSelect downloads' })).toBeVisible();
});
