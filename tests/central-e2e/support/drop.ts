// SPDX-License-Identifier: GPL-3.0-only
import { CDPSession, Locator, Page } from '@playwright/test';

/**
 * Files dragged into the page from the system. Chromium is told what a file manager would tell it, so the page gets the real
 * events, and the browser does what it does by itself: open the file when the page does not take the drop.
 */
export class FileDrag {
  private constructor(
    private readonly session: CDPSession,
    private readonly at: { x: number; y: number },
    private readonly data: object,
  ) {}

  static async over(page: Page, target: Locator, files: string[]): Promise<FileDrag> {
    await page.locator('.filedrop[data-ready]').waitFor({ state: 'attached' });
    await target.scrollIntoViewIfNeeded();
    const box = (await target.boundingBox())!;
    const drag = new FileDrag(
      await page.context().newCDPSession(page),
      { x: box.x + Math.min(box.width / 2, 200), y: box.y + box.height / 2 },
      { items: [], files, dragOperationsMask: 1 },
    );
    await drag.send('dragEnter');
    await drag.send('dragOver');
    return drag;
  }

  async drop(): Promise<void> {
    await this.send('drop');
    await this.session.detach();
  }

  private send(type: 'dragEnter' | 'dragOver' | 'drop'): Promise<unknown> {
    return this.session.send('Input.dispatchDragEvent', { type, ...this.at, data: this.data } as never);
  }
}
