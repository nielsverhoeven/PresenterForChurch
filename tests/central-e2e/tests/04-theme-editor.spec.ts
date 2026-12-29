// SPDX-License-Identifier: GPL-3.0-only
// The theme editor: templates, dragging, resizing, keys, undo and pictures in blocks.
import { expect, Page, test } from '@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { prefix } from '../support/env';
import { ensureMedia, fixtureMedia } from '../support/library';
import { evidence, open, ready } from '../support/ui';

test.describe.configure({ mode: 'serial' });

interface Block { id: string; x: number; y: number; width: number; height: number; hidden: boolean; locked: boolean }
interface State { selected: string | null; blocks: Block[] }

let theme: string;
let themeUrl: string;

test.beforeAll(({}, info) => {
  theme = `${prefix} blocks ${info.retry}`;
});

const canvas = (page: Page) => page.locator('.theme-canvas');
const state = async (page: Page): Promise<State> => JSON.parse((await canvas(page).getAttribute('data-state'))!);
const block = async (page: Page, id: string): Promise<Block> => (await state(page)).blocks.find((b) => b.id === id)!;
const name = (page: Page, text: string) => page.locator('.theme-blocks li .name', { hasText: text });

/** The editor listens once its script is connected; the first click tells. */
async function select(page: Page, id: string, x: number, y: number): Promise<void> {
  await expect(async () => {
    await click(page, x, y);
    expect((await state(page)).selected).toBe(id);
  }).toPass({ timeout: 10_000 });
}

/** A point of the 1920 x 1080 slide on the screen. */
async function at(page: Page, x: number, y: number): Promise<{ x: number; y: number }> {
  const box = (await canvas(page).boundingBox())!;
  return { x: box.x + (x * box.width) / 1920, y: box.y + (y * box.width) / 1920 };
}

async function click(page: Page, x: number, y: number): Promise<void> {
  const point = await at(page, x, y);
  await page.mouse.click(point.x, point.y);
}

async function drag(page: Page, from: [number, number], to: [number, number], hold?: 'Shift' | 'Alt', before?: () => Promise<void>): Promise<void> {
  const start = await at(page, ...from);
  const end = await at(page, ...to);
  await page.mouse.move(start.x, start.y);
  await page.mouse.down();
  if (hold) {
    await page.keyboard.down(hold);
  }
  await page.mouse.move((start.x + end.x) / 2, (start.y + end.y) / 2, { steps: 4 });
  await page.mouse.move(end.x, end.y, { steps: 4 });
  await before?.();
  await page.mouse.up();
  if (hold) {
    await page.keyboard.up(hold);
  }
}

test('the arithmetic of a drag is that of the application', async ({ page }) => {
  await page.goto('/themes');
  const cases = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', 'theme-geometry-cases.json'), 'utf8'));
  const wrong = await page.evaluate(async (all) => {
    const address = '/js/theme-geometry.js';
    const g = await import(address);
    return all.filter((c: any) => {
      const r = g.drag(c.start, c.edges, c.dx, c.dy, g.linesX(c.others), g.linesY(c.others), c.reach, c.straight);
      return ['x', 'y', 'width', 'height'].some((key) => r.rect[key] !== c.rect[key]) || r.guideX !== c.guideX || r.guideY !== c.guideY;
    });
  }, cases);
  expect(cases.length).toBeGreaterThan(100);
  expect(wrong).toEqual([]);
});

test('a new theme starts from a template for songs, Bible texts or presentations', async ({ page }) => {
  // Only links on this page, so there is nothing to wait for.
  await page.goto('/themes/new');
  for (const kind of ['Songs', 'Bible texts', 'Presentations', 'General']) {
    await expect(page.getByRole('region', { name: kind }).locator('.preview').first()).toBeVisible();
  }
  await evidence(page, 'theme-templates');
  await page.getByRole('link', { name: 'Title above the lyrics' }).click();
  await expect(page).toHaveURL(/template=/);
  await expect(page.locator('#theme-name')).toHaveValue('Title above the lyrics');
  await expect(page.locator('.theme-blocks li')).toHaveCount(5);
  await page.locator('#inspect-theme').click();
  await expect(page.locator('#theme-kind')).toHaveValue('Song');
});

test('move and resize blocks with the mouse', async ({ page }) => {
  await open(page, '/themes/new?template=SongTitled');
  await page.locator('#theme-name').fill(theme);
  await select(page, 'title', 900, 95);
  await expect(page.locator('#block-name')).toHaveText('Title');

  // Alt: exactly along with the mouse. Without it the block is pulled to a guide.
  const before = await block(page, 'title');
  await drag(page, [900, 95], [1000, 125], 'Alt');
  await expect.poll(async () => Math.abs((await block(page, 'title')).x - before.x - 100)).toBeLessThan(3);
  expect(Math.abs((await block(page, 'title')).y - before.y - 30)).toBeLessThan(3);
  await expect(page.locator('#block-x')).toHaveValue(String((await block(page, 'title')).x));

  await drag(page, [1000, 125], [902, 127], undefined, async () => {
    await expect(page.locator('.theme-guide.vertical')).toBeVisible();
    await evidence(page, 'theme-drag-with-guide');
  });
  await expect.poll(async () => (await block(page, 'title')).x).toBe(120);
  await expect(page.locator('.theme-guide.vertical')).toBeHidden();

  // The handle at the bottom right.
  const now = await block(page, 'title');
  await drag(page, [now.x + now.width, now.y + now.height], [now.x + 900, now.y + 200], 'Alt');
  await expect.poll(async () => Math.abs((await block(page, 'title')).width - 900)).toBeLessThan(4);
  expect(Math.abs((await block(page, 'title')).height - 200)).toBeLessThan(4);
  expect((await block(page, 'title')).x).toBe(120);

  // Escape puts the block back; undo takes back one drag at a time.
  const sized = await block(page, 'title');
  await drag(page, [300, sized.y + 60], [600, 800], undefined, () => page.keyboard.press('Escape'));
  await page.waitForTimeout(300);
  expect(await block(page, 'title')).toEqual(sized);
  await page.keyboard.press('Control+z');
  await expect.poll(async () => (await block(page, 'title')).width).toBe(now.width);
  await page.keyboard.press('Control+y');
  await expect.poll(async () => (await block(page, 'title')).width).toBe(sized.width);

  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page).toHaveURL(/\/themes\/[0-9a-f-]{36}$/);
  themeUrl = new URL(page.url()).pathname;
  await page.reload();
  await ready(page);
  expect((await block(page, 'title')).width).toBe(sized.width);
});

test('keys, the list of blocks and the properties', async ({ page }) => {
  await open(page, themeUrl);
  await select(page, 'text', 900, 850);
  const start = await block(page, 'text');
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('Shift+ArrowDown');
  await expect.poll(async () => { const b = await block(page, 'text'); return [b.x - start.x, b.y - start.y]; }).toEqual([1, 10]);
  await page.keyboard.press('Control+d');
  await expect(page.locator('.theme-blocks li')).toHaveCount(6);
  await page.keyboard.press('Delete');
  await expect(page.locator('.theme-blocks li')).toHaveCount(5);

  // A locked block stays where it is.
  await name(page, 'Title').click();
  await page.getByRole('button', { name: 'Lock Title in its place' }).click();
  const title = await block(page, 'title');
  await drag(page, [title.x + 100, title.y + 60], [900, 900]);
  await page.waitForTimeout(300);
  expect(await block(page, 'title')).toEqual({ ...title, locked: true });
  await page.getByRole('button', { name: 'Hide Copyright' }).click();
  await expect.poll(async () => (await block(page, 'copyright')).hidden).toBe(true);

  // An impossible number comes back within its bounds, and a wrong colour stops saving.
  await name(page, 'Authors').click();
  await expect(page.locator('#block-name')).toHaveText('Authors');
  await page.locator('#block-size').fill('9999');
  await page.locator('#block-size').press('Tab');
  await expect(page.locator('#block-size')).toHaveValue('400');
  await page.getByRole('button', { name: 'Undo (Ctrl+Z)' }).click();
  await expect(page.locator('#block-size')).toHaveValue('26');
  await page.getByLabel('Text colour', { exact: true }).fill('blue');
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Text colour is not a valid colour')).toBeVisible();
  await page.getByLabel('Text colour', { exact: true }).fill('#FFD166');
  await page.keyboard.press('Control+s');
  await expect(page.getByText('Saved.')).toBeVisible();
  await evidence(page, 'theme-editor');
});

test('typing in the name leaves the blocks alone, and a deleted row keeps the keys', async ({ page }) => {
  await open(page, themeUrl);
  await select(page, 'text', 900, 850);
  await page.locator('#theme-name').click();
  await page.keyboard.press('End');
  await page.keyboard.type('xy');
  await page.keyboard.press('Backspace');
  await page.keyboard.press('Backspace');
  await page.keyboard.press('Tab');
  await expect(page.locator('#theme-name')).toHaveValue(theme);
  await expect(page.locator('.theme-blocks li')).toHaveCount(5);

  await name(page, 'Authors').click();
  await page.keyboard.press('Delete');
  await expect(page.locator('.theme-blocks li')).toHaveCount(4);
  await page.keyboard.press('Control+z');
  await expect(page.locator('.theme-blocks li')).toHaveCount(5);
});

test('drags that follow each other quickly over a slow connection add up', async ({ page }) => {
  // Every message of the page to the server waits.
  await page.routeWebSocket(/_blazor/, (socket) => {
    const server = socket.connectToServer();
    socket.onMessage((message) => void setTimeout(() => server.send(message), 400));
  });
  await open(page, themeUrl);
  await select(page, 'text', 900, 850);
  await page.waitForTimeout(1000);
  const start = await block(page, 'text');
  await drag(page, [900, 850], [1000, 850], 'Alt');
  await drag(page, [1000, 850], [1100, 850], 'Alt');
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('ArrowRight');
  await expect.poll(async () => Math.abs((await block(page, 'text')).x - start.x - 202)).toBeLessThan(5);
  await page.waitForTimeout(1000);
  const end = await block(page, 'text');
  expect(Math.abs(end.x - start.x - 202)).toBeLessThan(5);
  expect(await page.locator('.theme-frame').evaluate((e) => parseFloat((e as HTMLElement).style.left))).toBeCloseTo((end.x * 100) / 1920, 1);
});

test('a picture from Media in a block', async ({ page }) => {
  await ensureMedia(page);
  await open(page, themeUrl);
  await page.locator('#add-block').selectOption({ label: 'Picture' });
  await expect(page.locator('.theme-empty')).toHaveText('Picture');
  await page.locator('#block-picture').selectOption({ label: fixtureMedia });
  await expect(page.locator('.theme-canvas .preview-block img')).toHaveAttribute('src', /^\/files\/[0-9a-f]{64}$/);
  await expect(page.locator('.theme-empty')).toHaveCount(0);
  await page.getByRole('button', { name: 'Align right', exact: true }).click();
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Saved.')).toBeVisible();

  await page.reload();
  await ready(page);
  await expect(page.locator('.theme-canvas .preview-block img')).toHaveCount(1);
  await page.waitForLoadState('networkidle');
  await evidence(page, 'theme-with-picture-block');

  await open(page, '/media');
  await page.locator('label.search input').fill(fixtureMedia);
  await page.getByRole('button', { name: `Delete ${fixtureMedia}`, exact: true }).click();
  await expect(page.getByRole('alertdialog')).toContainText(`the theme "${theme}" in a block`);
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancel' }).click();
});

test('title slides have a layout of their own, and leaving with changes asks', async ({ page }) => {
  await open(page, '/themes/new?template=PresentationTitleText');
  await expect(page.locator('.theme-blocks li')).toHaveCount(5);
  await page.getByRole('button', { name: 'Title slide' }).click();
  await expect(page.locator('.theme-blocks li')).toHaveCount(3);
  await page.locator('#add-block').selectOption({ label: 'Own text' });
  await page.locator('#block-text').fill('Welcome');
  await page.locator('#block-text').press('Tab');
  await expect(page.locator('.theme-canvas .preview-text', { hasText: 'Welcome' })).toBeVisible();
  await expect(name(page, 'Welcome')).toBeVisible();
  await page.getByRole('button', { name: 'Content' }).click();
  await expect(page.locator('.theme-blocks li')).toHaveCount(5);
  await page.locator('#long-sample').check();
  await expect.poll(() => page.locator('.theme-canvas [data-block="text"] .preview-text').evaluate((e) => (e as HTMLElement).style.fontSize)).toBe('');
  await evidence(page, 'theme-for-presentations');

  await page.getByRole('link', { name: '← All themes' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Discard changes' }).click();
  await expect(page).toHaveURL(/\/themes$/);
});

test('on a phone the slide stays in view above the properties', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 800 });
  await open(page, themeUrl);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await page.locator('#block-size, #block-x').first().scrollIntoViewIfNeeded();
  await expect(canvas(page)).toBeInViewport();
  await evidence(page, 'theme-editor-phone');
});

test('delete the theme with blocks', async ({ page }) => {
  await open(page, themeUrl);
  await page.getByRole('button', { name: 'Delete', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.getByText('The theme is deleted.')).toBeVisible();
});
