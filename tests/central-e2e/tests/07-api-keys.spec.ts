// SPDX-License-Identifier: GPL-3.0-only
// The library API (docs/api.md) with a key from the web page, and the MCP server (docs/mcp-server.md) when PFC_E2E_MCP_URL is set.
import { APIRequestContext, expect, test } from '@playwright/test';
import { baseURL, prefix } from '../support/env';
import { evidence, open, others } from '../support/ui';

test.describe.configure({ mode: 'serial' });

const mcpUrl = process.env.PFC_E2E_MCP_URL;
let keyName: string;
let key: string;
let api: APIRequestContext;

test.beforeAll(async ({ playwright }, info) => {
  keyName = `${prefix} key ${info.retry}`;
  api = await playwright.request.newContext({ baseURL, storageState: { cookies: [], origins: [] } });
});

test.afterAll(async () => {
  await api.dispose();
});

const authorised = () => ({ Authorization: `Bearer ${key}` });

test('a key is made on the page and shown once', async ({ page }) => {
  await open(page, '/api-keys');
  await expect(page.getByRole('radio', { name: 'Read only' })).toBeChecked();
  await page.getByLabel('What is it for?').fill(keyName);
  await page.getByRole('radio', { name: /^Read and write/ }).check();
  await page.getByLabel('Valid for').selectOption('30');
  await page.getByRole('button', { name: 'Make key' }).click();
  const shown = page.locator('#new-api-key');
  await expect(shown).toHaveText(/^pfc_[A-Za-z0-9_-]{40,}$/);
  key = (await shown.textContent())!;
  await expect(page.locator('table.rows tbody tr').filter({ hasText: keyName })).toContainText('Read and write');
  await evidence(page, 'api-key-made', undefined, [others(page), shown]);

  await open(page, '/api-keys');
  await expect(page.locator('table.rows tbody tr').filter({ hasText: keyName })).toBeVisible();
  await expect(page.locator('main')).not.toContainText(key);
});

test('the key opens the API, and nobody overwrites newer work', async () => {
  expect((await api.get('/api/v1/songs')).status()).toBe(401);
  const me = await api.get('/api/v1/me', { headers: authorised() });
  expect((await me.json()).keyName).toBe(keyName);

  const content = { title: `${prefix} API song`, sections: [{ kind: 'verse', number: 1, lines: ['Invented line'] }] };
  const created = await api.post('/api/v1/songs', { headers: authorised(), data: content });
  expect(created.status()).toBe(201);
  const song = await created.json();
  const url = `/api/v1/songs/${song.id}`;
  const changed = await api.put(url, { headers: { ...authorised(), 'If-Match': `"${song.revision}"` }, data: { ...content, copyright: 'Someone' } });
  expect(changed.status()).toBe(200);
  expect((await api.put(url, { headers: { ...authorised(), 'If-Match': `"${song.revision}"` }, data: content })).status()).toBe(412);
  expect((await api.delete(url, { headers: { ...authorised(), 'If-Match': changed.headers()['etag'] } })).status()).toBe(204);
});

test('an assistant reaches the library through the MCP server', async () => {
  test.skip(!mcpUrl, 'PFC_E2E_MCP_URL is not set');
  const call = async (method: string, params: object, headers: Record<string, string> = authorised()) => api.post(mcpUrl!, {
    headers: { ...headers, Accept: 'application/json, text/event-stream' },
    data: { jsonrpc: '2.0', id: 1, method, params },
  });
  expect((await call('tools/list', {}, {})).status()).toBe(401);

  // The answer is one event of an event stream.
  const result = async (tool: string, args: object) => {
    const response = await call('tools/call', { name: tool, arguments: args });
    expect(response.status()).toBe(200);
    const body = await response.text();
    const answer = JSON.parse(/^data: (.*)$/m.exec(body)?.[1] ?? body);
    expect(answer.result?.isError ?? false, body).toBe(false);
    return answer.result.structuredContent;
  };
  expect((await result('central_get_status', {})).keyName).toBe(keyName);
  const service = await result('central_create_service', { name: `${prefix} MCP service`, date: '2031-01-05', startTime: '10:00' });
  const filled = await result('central_add_service_items', {
    serviceId: service.serviceId, items: [{ kind: 'text', title: 'Welcome', slides: ['Good morning'] }],
  });
  expect(filled.items.map((item: { title: string }) => item.title)).toEqual(['Welcome']);
  expect((await result('central_delete_service', { serviceId: service.serviceId, revision: filled.revision })).isDeleted).toBe(true);
});

test('a revoked key stops at once', async ({ page }) => {
  await open(page, '/api-keys');
  await page.getByRole('button', { name: `Revoke ${keyName}`, exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Revoke' }).click();
  await expect(page.locator('table.rows tbody tr').filter({ hasText: keyName })).toHaveCount(0);
  expect((await api.get('/api/v1/me', { headers: authorised() })).status()).toBe(401);
});
