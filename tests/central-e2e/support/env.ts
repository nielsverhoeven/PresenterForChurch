// SPDX-License-Identifier: GPL-3.0-only
import * as path from 'node:path';

const root = path.resolve(__dirname, '..');

export const baseURL = process.env.PFC_E2E_BASE_URL || 'http://127.0.0.1:5290';
export const evidenceDir = path.resolve(root, process.env.PFC_E2E_EVIDENCE_DIR || 'evidence');
export const adminState = path.join(root, '.auth', 'admin.json');

// Set once by the runner (which loads the configuration first) and inherited by every worker, also a restarted one.
process.env.PFC_E2E_RUN_ID ||= Date.now().toString(36) + Math.floor(Math.random() * 1296).toString(36);
export const runId = process.env.PFC_E2E_RUN_ID;
if (!/^[a-z0-9]{4,20}$/.test(runId)) {
  throw new Error('PFC_E2E_RUN_ID has 4 to 20 lower-case letters and digits.');
}

/** Everything the suite makes starts with this; only such things are ever changed or deleted. */
export const prefix = `E2E ${runId}`;
export const emailPrefix = `e2e-${runId}-`;

export function admin(): { email: string; password: string } {
  const email = process.env.PFC_E2E_ADMIN_EMAIL;
  const password = process.env.PFC_E2E_ADMIN_PASSWORD;
  if (!email || !password) {
    throw new Error('Set PFC_E2E_ADMIN_EMAIL and PFC_E2E_ADMIN_PASSWORD to a local administrator of the server.');
  }
  return { email, password };
}
