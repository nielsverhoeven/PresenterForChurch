// SPDX-License-Identifier: GPL-3.0-only
import { expect, Page, test } from '@playwright/test';
import { prefix, runId } from '../support/env';
import {
  bibleRow, ensureBible, ensureMedia, ensureSong, ensureTheme, fixtureBible, fixtureMedia, fixtureSong, fixtureTheme, searchBox,
} from '../support/library';
import { createService, deleteOpenService, openService, saved, serviceRow, tab } from '../support/services';
import { evidence, expectStored, open, others } from '../support/ui';

test.describe.configure({ mode: 'serial' });

let name: string;
let url: string;
let gone: { id: string; name: string };
const passage = 'John 3:16–17';

const titles = (page: Page) => page.locator('ol.svc-order .svc-what strong');
const rowOf = (page: Page, title: string) =>
  page.locator('ol.svc-order > li').filter({ has: page.locator('.svc-what strong', { hasText: title }) });

// The preview's label says "theme" too.
const defaultTheme = (page: Page) => page.locator('#svc-panel label.svc-field').filter({ hasText: 'Theme' }).locator('select');

test.beforeAll(({}, info) => {
  name = `${prefix} service ${info.retry}`;
  gone = { id: `E2E${runId}G${info.retry}`, name: `${prefix} passing Bible ${info.retry}` };
});

test('the song, translation, picture and theme to plan with', async ({ page }) => {
  await ensureSong(page);
  await ensureBible(page);
  await ensureBible(page, gone);
  await ensureMedia(page);
  await ensureTheme(page);
});

test('create a service and add a song, a reading, text and media', async ({ page }) => {
  url = await createService(page, name);
  await expect(page.getByText('Nothing in the order of service yet.')).toBeVisible();

  await page.getByRole('button', { name: '+ Song' }).click();
  const songs = page.getByRole('dialog', { name: 'Add a song' });
  await songs.getByRole('searchbox').fill(fixtureSong);
  await songs.getByRole('button', { name: new RegExp(fixtureSong) }).click();
  await expect(titles(page)).toHaveText([fixtureSong]);

  await page.getByRole('button', { name: '+ Reading' }).click();
  const reading = page.getByRole('dialog', { name: 'Add a reading' });
  await reading.getByLabel('Translation').selectOption(fixtureBible.id);
  await reading.getByLabel(/^Reference/).fill('not a reference');
  await reading.getByRole('button', { name: 'Add to the order' }).click();
  await expect(reading.getByRole('alert')).toContainText('This reference cannot be read.');
  await reading.getByLabel(/^Reference/).fill('John 3:16-17');
  await reading.getByRole('button', { name: 'Add to the order' }).click();
  await expect(titles(page)).toHaveText([fixtureSong, passage]); // shown with a dash for the range

  await page.getByRole('button', { name: '+ Text' }).click();
  const text = page.getByRole('dialog', { name: 'Add text slides' });
  await text.getByLabel('Title').fill('E2E welcome');
  await text.getByLabel('Slide 1', { exact: true }).fill('E2E first slide');
  await text.getByRole('button', { name: '+ Slide' }).click();
  await text.getByLabel('Slide 2', { exact: true }).fill('E2E second slide');
  await text.getByRole('button', { name: 'Add to the order' }).click();
  await expect(rowOf(page, 'E2E welcome')).toContainText('2 slides');

  await page.getByRole('button', { name: '+ Media' }).click();
  const media = page.getByRole('dialog', { name: 'Add media from the library' });
  await media.getByRole('searchbox').fill(fixtureMedia);
  await media.getByRole('button', { name: fixtureMedia }).click();
  await expect(titles(page)).toHaveText([fixtureSong, passage, 'E2E welcome', fixtureMedia]);
  await expect(saved(page)).toBeVisible();
  await evidence(page, 'service-order-with-four-items');
});

test('reorder with the up and down buttons; theme and operator note per item', async ({ page }) => {
  await openService(page, url);
  await page.getByRole('button', { name: 'Move E2E welcome up' }).click();
  await expect(titles(page)).toHaveText([fixtureSong, 'E2E welcome', passage, fixtureMedia]);
  await page.getByRole('button', { name: 'Move E2E welcome up' }).click();
  await expect(titles(page)).toHaveText(['E2E welcome', fixtureSong, passage, fixtureMedia]);
  await page.getByRole('button', { name: `Move ${fixtureSong} down` }).click();
  await expect(titles(page)).toHaveText(['E2E welcome', passage, fixtureSong, fixtureMedia]);
  await expect(page.getByRole('button', { name: 'Move E2E welcome up' })).toBeDisabled();

  const song = rowOf(page, fixtureSong);
  await song.getByLabel('Theme').selectOption({ label: fixtureTheme });
  await song.getByLabel('Note for the operator').fill('E2E note for the operator');
  await expectStored(page, url, async (fresh) => {
    await expect(titles(fresh)).toHaveText(['E2E welcome', passage, fixtureSong, fixtureMedia], { timeout: 2000 });
    await expect(rowOf(fresh, fixtureSong).getByLabel('Note for the operator')).toHaveValue('E2E note for the operator', { timeout: 2000 });
    await expect(rowOf(fresh, fixtureSong).getByLabel('Theme').locator('option:checked')).toHaveText(fixtureTheme, { timeout: 2000 });
  });
  await evidence(page, 'service-reordered-with-theme-and-note');
});

test('the Songs and Readings tabs show the slides and the verses', async ({ page }) => {
  await openService(page, url);
  await tab(page, 'Songs');
  const slides = page.getByRole('list', { name: 'Slides' });
  await expect(slides).toContainText('E2E placeholder line one');
  await expect(slides).toContainText('E2E placeholder line two');
  await expect(page.getByText(`Theme "${fixtureTheme}"`)).toBeVisible();
  await evidence(page, 'service-songs-tab-slides');

  await tab(page, 'Readings');
  await expect(page.locator('.svc-verses')).toContainText('Verse text 16');
  await expect(page.locator('.svc-verses')).toContainText('Verse text 17');
  await evidence(page, 'service-readings-tab-verses');

  // An unreadable reference is said so and not kept.
  const reference = page.getByLabel('Reference', { exact: true });
  await reference.fill('nonsense reference');
  await reference.blur();
  await expect(page.getByRole('alert')).toContainText('This reference cannot be read and is not saved.');
  await reference.fill('John 3:16-17');
  await reference.blur();
  await expect(page.getByRole('alert')).toHaveCount(0);
});

test('Look, Media and People & notes', async ({ page }) => {
  await openService(page, url);
  await tab(page, 'Look');
  await defaultTheme(page).selectOption({ label: fixtureTheme });
  await expect(page.getByRole('img', { name: `Preview of the theme ${fixtureTheme}` })).toBeVisible();
  await expect(page.getByRole('listitem').filter({ hasText: fixtureSong })).toContainText(fixtureTheme);
  await evidence(page, 'service-look-tab');

  await tab(page, 'Media');
  await expect(page.locator('ul.svc-list img.svc-thumb')).toHaveCount(1);
  await expect(page.locator('ul.svc-list')).toContainText(fixtureMedia);

  await tab(page, 'People & notes');
  await page.getByLabel('Start time').last().fill('10:15');
  await page.getByRole('button', { name: '+ Person' }).click();
  await page.getByLabel('Role').fill('E2E role');
  await page.getByRole('textbox', { name: 'Name', exact: true }).last().fill('E2E person');
  await page.getByRole('textbox', { name: 'Notes' }).fill('E2E notes for the team');
  await expectStored(page, `${url}?tab=people`, async (fresh) => {
    await expect(fresh.getByRole('textbox', { name: 'Notes' })).toHaveValue('E2E notes for the team', { timeout: 2000 });
    await expect(fresh.getByLabel('Role')).toHaveValue('E2E role', { timeout: 2000 });
    await expect(fresh.getByRole('textbox', { name: 'Name', exact: true }).last()).toHaveValue('E2E person', { timeout: 2000 });
    await expect(fresh.getByLabel('Start time').last()).toHaveValue('10:15', { timeout: 2000 });
  });
  await evidence(page, 'service-people-and-notes');
});

test('the Check tab reports a reading whose translation is gone; make ready anyway', async ({ page }) => {
  await openService(page, url);
  await page.getByRole('button', { name: '+ Reading' }).click();
  const reading = page.getByRole('dialog', { name: 'Add a reading' });
  await reading.getByLabel('Translation').selectOption(gone.id);
  await reading.getByLabel(/^Reference/).fill('John 3:17');
  await reading.getByRole('button', { name: 'Add to the order' }).click();
  await expect(titles(page)).toHaveCount(5);
  await expect(saved(page)).toBeVisible();

  const library = await page.context().newPage();
  await open(library, '/bibles');
  await searchBox(library).fill(gone.id);
  await bibleRow(library, gone.id).getByRole('button', { name: `Delete ${gone.name}`, exact: true }).click();
  await library.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(library.getByText(`"${gone.name}" is deleted.`)).toBeVisible();
  await library.close();

  await openService(page, url);
  await tab(page, 'Check');
  const issues = page.locator('ul.svc-issues');
  await expect(issues).toContainText(`the translation "${gone.id}" is not on the server.`);
  await expect(issues.locator('li.svc-issue-problem')).toHaveCount(1);
  await expect(page.locator('.svc-scroll')).toContainText(fixtureSong);
  await evidence(page, 'service-check-tab-problem');

  const status = page.getByLabel('Status');
  await status.selectOption('Ready');
  const question = page.getByRole('alert').filter({ hasText: 'make ready anyway?' });
  await expect(question).toContainText('1 problem');
  await evidence(page, 'service-make-ready-anyway-prompt');
  await question.getByRole('button', { name: 'Keep draft' }).click();
  await expect(status).toHaveValue('Draft');

  await status.selectOption('Ready');
  await question.getByRole('button', { name: 'Make ready', exact: true }).click();
  await expect(page.getByText('Ready, with 1 problem')).toBeVisible();
  await expect(status).toHaveValue('Ready');
  await expectStored(page, url, async (fresh) => {
    await expect(fresh.getByLabel('Status')).toHaveValue('Ready', { timeout: 2000 });
  });
});

test('everything is still there after a reload', async ({ page }) => {
  await openService(page, url);
  await expect(page.getByLabel('Name', { exact: true }).first()).toHaveValue(name);
  await expect(page.getByLabel('Status')).toHaveValue('Ready');
  await expect(page.getByLabel('Start time')).toHaveValue('10:15');
  await expect(titles(page)).toHaveText(['E2E welcome', passage, fixtureSong, fixtureMedia, 'John 3:17']);
  await expect(rowOf(page, fixtureSong).getByLabel('Note for the operator')).toHaveValue('E2E note for the operator');
  await expect(rowOf(page, fixtureSong).getByLabel('Theme').locator('option:checked')).toHaveText(fixtureTheme);
  await tab(page, 'Look');
  await expect(defaultTheme(page).locator('option:checked')).toHaveText(fixtureTheme);
  await tab(page, 'People & notes');
  await expect(page.getByRole('textbox', { name: 'Notes' })).toHaveValue('E2E notes for the team');
  await tab(page, 'Order');
  await evidence(page, 'service-after-reload');
});

test('the order fits a phone held upright', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await openService(page, url);
  await expect(titles(page)).toHaveCount(5);
  const widths = await page.evaluate(() => ({
    page: document.documentElement.scrollWidth,
    viewport: document.documentElement.clientWidth,
    wide: Array.from(document.querySelectorAll('#svc-panel, #svc-panel *'))
      .filter((element) => element.getBoundingClientRect().right > document.documentElement.clientWidth + 1)
      .map((element) => `${element.tagName}.${element.className}`),
    scrolled: Array.from(document.querySelectorAll('main, div.svc, #svc-panel'))
      .filter((element) => element.scrollWidth > element.clientWidth + 1)
      .map((element) => `${element.tagName}.${element.className}`),
  }));
  expect(widths.page).toBeLessThanOrEqual(widths.viewport);
  expect(widths.wide).toEqual([]);
  expect(widths.scrolled).toEqual([]);
  await evidence(page, 'service-order-on-phone');
  await rowOf(page, fixtureSong).scrollIntoViewIfNeeded();
  await evidence(page, 'service-order-on-phone-song-row');
});

test('duplicate and delete', async ({ page }) => {
  await openService(page, url);
  await page.getByRole('button', { name: 'Duplicate', exact: true }).click();
  await expect(page).not.toHaveURL(new RegExp(`${url}$`));
  await expect(page).toHaveURL(/\/services\/[0-9a-f-]{36}$/);
  await expect(page.getByLabel('Status')).toHaveValue('Draft');
  await expect(titles(page)).toHaveCount(5);

  await open(page, '/services');
  await page.getByLabel('Search by name').fill(name);
  await expect(serviceRow(page, name)).toHaveCount(2);
  await evidence(page, 'service-duplicated-in-list', undefined, [others(page)]);

  for (let left = 2; left > 0; left--) {
    await open(page, '/services');
    await page.getByLabel('Search by name').fill(name);
    await expect(serviceRow(page, name)).toHaveCount(left);
    await serviceRow(page, name).first().getByRole('link', { name, exact: true }).click();
    await expect(page.locator('div.svc[data-interactive="true"] .svc-header')).toBeVisible();
    await deleteOpenService(page);
  }
  await page.getByLabel('Search by name').fill(name);
  await expect(page.getByText('No service matches.')).toBeVisible();
  await page.goto(url);
  await expect(page.getByRole('heading', { name: 'Service not found' })).toBeVisible();
  await expect(searchBox(page)).toHaveCount(0);
});
