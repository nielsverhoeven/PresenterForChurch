// SPDX-License-Identifier: GPL-3.0-only
// The canvas of the theme editor: selecting, dragging and resizing blocks and the keys. What a drag does is shown here at once and
// sent to the page when it ends; the page (ThemeCanvas.razor) holds the theme.
import { ALL, BOTTOM, LEFT, RIGHT, TOP, WIDTH, drag, linesX, linesY } from './theme-geometry.js';

const HANDLES = [LEFT | TOP, RIGHT | TOP, RIGHT | BOTTOM, LEFT | BOTTOM, TOP, RIGHT, BOTTOM, LEFT];
const HANDLE_REACH = 8;
const TOUCH_REACH = 18;
const SNAP_REACH = 7;
const DRAG_START = 3;
const SMALLEST_TEXT = 0.25;
const FIT_STEPS = 7;

const cqw = (pixels) => `${(pixels * 100) / WIDTH}cqw`;

/** Makes text that does not fit its block smaller, like the engine does. */
export function fit(root) {
    for (const block of root.querySelectorAll('.preview-block')) {
        const text = block.querySelector('.preview-text');
        if (!text) {
            continue;
        }

        text.style.fontSize = '';
        if (!block.hasAttribute('data-fit')) {
            continue;
        }

        const style = getComputedStyle(block);
        const room = block.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom) + 0.5;
        const width = block.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight) + 0.5;
        const fits = () => text.offsetHeight <= room && text.scrollWidth <= width;
        if (fits()) {
            continue;
        }

        let low = SMALLEST_TEXT;
        let high = 1;
        for (let i = 0; i < FIT_STEPS; i++) {
            const middle = (low + high) / 2;
            text.style.fontSize = `${middle}em`;
            if (fits()) {
                low = middle;
            } else {
                high = middle;
            }
        }

        text.style.fontSize = `${low}em`;
    }
}

/** Does the same for every picture of a theme on the page. */
export const fitAll = () => document.querySelectorAll('.preview').forEach(fit);

/** Connects the canvas with the page. Returns an object with dispose(). */
export function connect(stage, page, canWrite) {
    const canvas = stage.querySelector('.theme-canvas');
    const guideX = stage.querySelector('.theme-guide.vertical');
    const guideY = stage.querySelector('.theme-guide.horizontal');
    const away = new AbortController();
    let held = null;

    // Where a block was put while the page has not drawn that yet: the next drag starts there, also over a slow connection.
    const ahead = new Map();
    let underWay = 0;
    const state = () => {
        const { selected, blocks } = JSON.parse(canvas.dataset.state);
        return { selected, blocks: blocks.map((b) => ({ ...b, ...ahead.get(b.id) })) };
    };
    const scale = () => canvas.getBoundingClientRect().width / WIDTH;
    const pointOf = (event) => {
        const box = canvas.getBoundingClientRect();
        return { x: event.clientX - box.left, y: event.clientY - box.top };
    };

    // The page can be gone (the connection is lost) while a key or the end of a drag is on its way.
    const send = (method, ...args) => page.invokeMethodAsync(method, ...args).catch(() => null);

    /** Sends a new place of a block and shows it until the page does; the page can correct it. */
    async function place(id, rect, method, ...args) {
        ahead.set(id, rect);
        underWay++;
        const now = await send(method, ...args);
        underWay--;
        if (ahead.get(id) !== rect) {
            return;
        }

        if (now) {
            ahead.set(id, now);
            if (held?.id !== id) {
                show(id, now);
            }
        } else {
            ahead.delete(id);
        }
    }

    /** What is under a point: a handle of the selected block, else a block. Locked blocks come last, so that a locked panel does not cover the rest. */
    function hit(point, reach) {
        const { selected, blocks } = state();
        const s = scale();
        const current = blocks.find((b) => b.id === selected);
        if (canWrite && current && !current.locked && !current.hidden) {
            const found = HANDLES.find((edges) => {
                const x = current.x + (edges & LEFT ? 0 : edges & RIGHT ? current.width : current.width / 2);
                const y = current.y + (edges & TOP ? 0 : edges & BOTTOM ? current.height : current.height / 2);
                return Math.abs(x * s - point.x) <= reach && Math.abs(y * s - point.y) <= reach;
            });
            if (found) {
                return { block: current, edges: found };
            }
        }

        const under = blocks.filter((b) => !b.hidden
            && point.x >= b.x * s && point.x <= (b.x + b.width) * s && point.y >= b.y * s && point.y <= (b.y + b.height) * s);
        const block = under.findLast((b) => !b.locked) ?? under.at(-1) ?? null;
        return { block, edges: block ? ALL : 0 };
    }

    function cursor(edges) {
        switch (edges) {
            case 0: return '';
            case ALL: return 'move';
            case LEFT: case RIGHT: return 'ew-resize';
            case TOP: case BOTTOM: return 'ns-resize';
            case LEFT | TOP: case RIGHT | BOTTOM: return 'nwse-resize';
            default: return 'nesw-resize';
        }
    }

    function show(id, rect) {
        for (const element of [...canvas.querySelectorAll('[data-block]')].filter((e) => e.dataset.block === id)) {
            element.style.left = cqw(rect.x);
            element.style.top = cqw(rect.y);
            element.style.width = cqw(rect.width);
            element.style.height = cqw(rect.height);
        }

        fit(canvas);
    }

    function guides(x, y) {
        guideX.hidden = x === null;
        guideY.hidden = y === null;
        guideX.style.left = cqw(x ?? 0);
        guideY.style.top = cqw(y ?? 0);
    }

    function finish(cancelled) {
        if (!held) {
            return;
        }

        const { id, start, rect, pointer } = held;
        held = null;
        guides(null, null);
        if (stage.hasPointerCapture(pointer)) {
            stage.releasePointerCapture(pointer);
        }

        if (cancelled || !rect) {
            show(id, start);
            return;
        }

        place(id, rect, 'Move', id, rect.x, rect.y, rect.width, rect.height);
    }

    stage.addEventListener('pointerdown', (event) => {
        if (event.button !== 0 || !event.isPrimary || held) {
            return;
        }

        const point = pointOf(event);
        const { block, edges } = hit(point, event.pointerType === 'mouse' ? HANDLE_REACH : TOUCH_REACH);
        const { selected, blocks } = state();
        canvas.focus({ preventScroll: true });
        if ((block?.id ?? null) !== selected) {
            send('Select', block?.id ?? null);
        }

        // With a finger the first touch selects, so that the page can still be scrolled over the slide.
        if (!canWrite || !block || block.locked || (event.pointerType !== 'mouse' && block.id !== selected)) {
            return;
        }

        event.preventDefault();
        const others = blocks.filter((b) => b.id !== block.id && !b.hidden);
        const start = { x: block.x, y: block.y, width: block.width, height: block.height };
        held = { id: block.id, edges, start, point, rect: null, pointer: event.pointerId, linesX: linesX(others), linesY: linesY(others) };
        stage.setPointerCapture(event.pointerId);
    }, { signal: away.signal });

    stage.addEventListener('pointermove', (event) => {
        const point = pointOf(event);
        if (!held) {
            const { block, edges } = hit(point, HANDLE_REACH);
            stage.style.cursor = !canWrite || block?.locked ? '' : cursor(edges);
            return;
        }

        if (event.pointerId !== held.pointer) {
            return;
        }

        const dx = point.x - held.point.x;
        const dy = point.y - held.point.y;
        if (!held.rect && Math.abs(dx) < DRAG_START && Math.abs(dy) < DRAG_START) {
            return;
        }

        const s = scale();
        const result = drag(held.start, held.edges, dx / s, dy / s, held.linesX, held.linesY, event.altKey ? 0 : SNAP_REACH / s, event.shiftKey);
        held.rect = result.rect;
        guides(result.guideX, result.guideY);
        show(held.id, held.rect);
    }, { signal: away.signal });

    stage.addEventListener('pointerup', () => finish(false), { signal: away.signal });
    stage.addEventListener('pointercancel', () => finish(true), { signal: away.signal });
    stage.addEventListener('lostpointercapture', () => finish(false), { signal: away.signal });

    // The finger that moves the selected block does not scroll the page.
    stage.addEventListener('touchstart', (event) => {
        if (held) {
            event.preventDefault();
        }
    }, { signal: away.signal, passive: false });

    canvas.addEventListener('keydown', (event) => {
        if (held) {
            // During a drag only Escape does something: the block goes back.
            if (event.key === 'Escape') {
                finish(true);
            }

            event.preventDefault();
            event.stopPropagation();
            return;
        }

        if (!canWrite || event.ctrlKey || event.metaKey || event.altKey) {
            return;
        }

        const step = event.shiftKey ? 10 : 1;
        const by = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] }[event.key];
        if (by) {
            event.preventDefault();
            const { selected, blocks } = state();
            const block = blocks.find((b) => b.id === selected);
            if (block && !block.locked) {
                const rect = { x: block.x + by[0], y: block.y + by[1], width: block.width, height: block.height };
                show(block.id, rect);
                place(block.id, rect, 'Nudge', by[0], by[1]);
            }
        }
    }, { signal: away.signal });

    fit(canvas);
    // Fonts and the width of the page change what fits.
    const resized = new ResizeObserver(() => fit(canvas));
    resized.observe(canvas);
    const drawn = new MutationObserver(() => {
        if (underWay === 0) {
            ahead.clear();
        }
    });
    drawn.observe(canvas, { attributeFilter: ['data-state'] });
    document.fonts?.ready.then(() => fit(canvas));
    return {
        dispose() {
            away.abort();
            resized.disconnect();
            drawn.disconnect();
        },
    };
}

const typing = (element) => element instanceof HTMLTextAreaElement || element?.isContentEditable
    || (element instanceof HTMLInputElement && !['checkbox', 'radio', 'button', 'color', 'range'].includes(element.type));

/** The shortcuts of the whole editor. Fields where someone types keep their own undo. Returns an object with dispose(). */
export function shortcuts(editor, page) {
    const away = new AbortController();
    editor.addEventListener('keydown', (event) => {
        const control = (event.ctrlKey || event.metaKey) && !event.altKey;
        const key = event.key.toLowerCase();
        const field = typing(event.target);
        let command = null;
        if (control && key === 's') {
            // What is being typed counts too.
            if (field) {
                event.target.dispatchEvent(new Event('change', { bubbles: true }));
            }

            command = 'save';
        } else if (control && !field && key === 'z') {
            command = event.shiftKey ? 'redo' : 'undo';
        } else if (control && !field && key === 'y') {
            command = 'redo';
        } else if (!field && event.target.closest?.('[data-block-keys]')) {
            command = control && key === 'd' ? 'duplicate' : !control && (key === 'delete' || key === 'backspace') ? 'delete' : null;
        }

        if (command) {
            event.preventDefault();
            // The row in the list that has the focus can disappear, and the keys with it.
            if (command !== 'save' && event.target.closest?.('.theme-blocks li')) {
                editor.querySelector('.theme-canvas').focus({ preventScroll: true });
            }

            page.invokeMethodAsync('ShortcutAsync', command).catch(() => null);
        }
    }, { signal: away.signal });
    return { dispose: () => away.abort() };
}
