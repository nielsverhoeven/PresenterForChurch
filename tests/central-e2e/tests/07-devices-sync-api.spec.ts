// SPDX-License-Identifier: GPL-3.0-only
// The wire contract: src/dotnet/Pfc.Central.Contracts/SyncProtocol.cs.
import { APIRequestContext, expect, test } from '@playwright/test';
import { createHash } from 'node:crypto';
import { baseURL, prefix } from '../support/env';
import { ensureMedia, ensureSong, fixtureMedia, fixtureSong, searchBox } from '../support/library';
import { evidence, open, others } from '../support/ui';

test.describe.configure({ mode: 'serial' });

let device: string;
let token: string;
let api: APIRequestContext;

interface SyncItem { kind: string; name: string; deleted: boolean; blob: { hash: string; size: number } | null }

test.beforeAll(async ({ playwright }, info) => {
  device = `${prefix} device ${info.retry}`;
  api = await playwright.request.newContext({ baseURL, storageState: { cookies: [], origins: [] } });
});

test.afterAll(async () => {
  await api.dispose();
});

const authorised = () => ({ Authorization: `Bearer ${token}` });

async function changes(): Promise<SyncItem[]> {
  const items: SyncItem[] = [];
  let since = 0;
  for (;;) {
    const response = await api.get(`/api/sync/v1/changes?since=${since}`, { headers: authorised() });
    expect(response.status()).toBe(200);
    const page = await response.json();
    items.push(...page.items);
    if (!page.hasMore) return items;
    expect(page.nextCursor).toBeGreaterThan(since);
    since = page.nextCursor;
  }
}

test('something to synchronise', async ({ page }) => {
  await ensureSong(page);
  await ensureMedia(page);
});

test('an enrolment code from the web page enrols a read-only device', async ({ page }) => {
  await open(page, '/devices');
  await expect(page.getByRole('radio', { name: /^Read only/ })).toBeChecked();
  await page.getByRole('button', { name: 'Create enrolment code' }).click();
  const shown = page.locator('#enrolment-code');
  await expect(shown).toBeVisible();
  const code = (await shown.textContent())!.trim();
  await searchBox(page).fill(prefix);
  await evidence(page, 'devices-enrolment-code', undefined, [shown, others(page)]);

  const enrol = await api.post('/api/sync/v1/enrol', { data: { code, deviceName: device, appVersion: '0.0.0-e2e' } });
  expect(enrol.status()).toBe(200);
  const answer = await enrol.json();
  expect(answer.canWrite).toBe(false);
  expect(answer.token).toBeTruthy();
  token = answer.token;

  // The code works once.
  const again = await api.post('/api/sync/v1/enrol', { data: { code, deviceName: device } });
  expect(again.status()).toBe(401);
  expect((await again.json()).code).toBe('invalid_code');
});

test('info, changes and a ranged blob download', async () => {
  const info = await api.get('/api/sync/v1/info', { headers: authorised() });
  expect(info.status()).toBe(200);
  const server = await info.json();
  expect(server.protocol).toBe(1);
  expect(server.canWrite).toBe(false);
  expect(server.latestRevision).toBeGreaterThan(0);

  const items = await changes();
  expect(items.filter((i) => !i.deleted && i.kind === 'song').map((i) => i.name)).toContain(fixtureSong);
  const media = items.find((i) => !i.deleted && i.kind === 'media' && i.name === fixtureMedia);
  expect(media?.blob).toBeTruthy();
  const { hash, size } = media!.blob!;

  const part = await api.get(`/api/sync/v1/blobs/${hash}`, { headers: { ...authorised(), Range: 'bytes=0-7' } });
  expect(part.status()).toBe(206);
  expect(part.headers()['content-range']).toBe(`bytes 0-7/${size}`);
  expect([...(await part.body())]).toEqual([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);

  const whole = await api.get(`/api/sync/v1/blobs/${hash}`, { headers: authorised() });
  expect(whole.status()).toBe(200);
  const body = await whole.body();
  expect(body.length).toBe(size);
  expect(createHash('sha256').update(body).digest('hex')).toBe(hash);
});

test('a read-only device may not send items', async () => {
  const response = await api.post('/api/sync/v1/items', { headers: authorised(), data: { items: [] } });
  expect(response.status()).toBe(403);
});

test('the Activity page lists the enrolment', async ({ page }) => {
  await open(page, '/activity');
  const row = page.locator('table.rows tbody tr').filter({ hasText: device }).filter({ hasText: 'enrolled' });
  await expect(row).toHaveCount(1);
  await row.scrollIntoViewIfNeeded();
  await evidence(page, 'activity-lists-enrolment', undefined, [others(page)]);
});

test('after revoking in the web page the token is refused', async ({ page }) => {
  await open(page, '/devices');
  await searchBox(page).fill(device);
  const row = page.locator('table.rows tbody tr').filter({ hasText: device });
  await expect(row).toContainText('Read only');
  await expect(row).toContainText('0.0.0-e2e');
  await page.getByRole('button', { name: `Revoke ${device}`, exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Revoke' }).click();
  await expect(row).toContainText('Revoked');
  await evidence(page, 'device-revoked', undefined, [others(page)]);

  const response = await api.get('/api/sync/v1/info', { headers: authorised() });
  expect(response.status()).toBe(401);
  expect((await response.json()).code).toBe('unauthorized');
});
