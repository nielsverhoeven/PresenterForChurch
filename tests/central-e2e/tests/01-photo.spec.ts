// SPDX-License-Identifier: GPL-3.0-only
import { expect, test } from '@playwright/test';
import { png } from '../support/files';
import { evidence } from '../support/ui';

test('choose, cut out and remove a profile photo', async ({ page }) => {
  await page.goto('/account');
  const saved = page.locator('main img.avatar');
  await expect(saved).toHaveCount(0);

  // A file that is no picture.
  const choose = page.getByLabel('Choose a photo');
  await choose.setInputFiles({ name: 'no-photo.png', mimeType: 'image/png', buffer: Buffer.from('text') });
  await expect(page.getByRole('alert')).toContainText('cannot be read as a photo');
  await expect(page.getByRole('button', { name: 'Save photo' })).toBeHidden();

  // Larger than the server takes: the browser cuts a small square out of it. The gradient goes from no red to full red.
  await choose.setInputFiles({ name: 'photo.png', mimeType: 'image/png', buffer: png(3000, 2000, 90) });
  const canvas = page.locator('pfc-photo canvas');
  const red = () => canvas.evaluate((c) => (c as HTMLCanvasElement).getContext('2d')!.getImageData(128, 128, 1, 1).data[0]);
  await expect(canvas).toBeVisible();
  const middle = await red();
  await page.getByLabel('Zoom').fill('2');
  const box = (await canvas.boundingBox())!;
  await page.mouse.move(box.x + 150, box.y + 128);
  await page.mouse.down();
  await page.mouse.move(box.x + 50, box.y + 128, { steps: 5 });
  await page.mouse.up();
  expect(await red()).toBeGreaterThan(middle + 10);
  await evidence(page, 'profile-photo-cut-out');

  // Of two files in quick succession the last one counts; the small one is read sooner. They differ in blue.
  const slow = { name: 'slow.png', mimeType: 'image/png', buffer: png(5000, 4000, 0) };
  const quick = { name: 'quick.png', mimeType: 'image/png', buffer: png(300, 300, 200) };
  await choose.setInputFiles(slow);
  await choose.setInputFiles(quick);
  const blue = () => canvas.evaluate((c) => (c as HTMLCanvasElement).getContext('2d')!.getImageData(128, 128, 1, 1).data[2]);
  await expect.poll(blue).toBeGreaterThan(150);
  await page.waitForTimeout(1000);
  expect(await blue()).toBeGreaterThan(150);

  // A finger drags too.
  const before = await red();
  const touch = await page.context().newCDPSession(page);
  await page.getByLabel('Zoom').fill('2');
  await canvas.scrollIntoViewIfNeeded();
  const at = (await canvas.boundingBox())!;
  const point = (x: number) => [{ x: at.x + x, y: at.y + 128 }];
  await touch.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: point(150) });
  await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: point(100) });
  await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: point(50) });
  await touch.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  await expect.poll(red).toBeGreaterThan(before + 10);

  await page.getByRole('button', { name: 'Save photo' }).click();
  await expect(page.getByRole('status')).toHaveText('Your profile photo is saved.');
  await expect(saved).toBeVisible();
  expect(await saved.evaluate((image) => (image as HTMLImageElement).naturalWidth)).toBe(256);
  await expect(page.locator('nav img.avatar')).toBeVisible();
  await evidence(page, 'profile-photo-saved');

  await page.getByRole('button', { name: 'Remove photo' }).click();
  await expect(page.getByRole('status')).toHaveText('Your profile photo is removed.');
  await expect(page.locator('img.avatar')).toHaveCount(0);
});
