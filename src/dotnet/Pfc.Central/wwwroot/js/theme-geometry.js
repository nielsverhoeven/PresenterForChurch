// SPDX-License-Identifier: GPL-3.0-only
// Moving and resizing blocks, in pixels of the 1920 x 1080 reference canvas. This is Pfc.Domain/ThemeEditing/BlockGeometry.cs in the
// browser, so that a drag does not wait for the server. The two must give the same answers: both are tested with
// tests/theme-geometry-cases.json. Change them together.

export const WIDTH = 1920;
export const HEIGHT = 1080;
export const LEFT = 1;
export const TOP = 2;
export const RIGHT = 4;
export const BOTTOM = 8;
export const ALL = 15;

const MINIMUM_SIZE = 20;
const MINIMUM_VISIBLE = 40;
const SAFE_MARGIN = 0.05;

const clamp = (value, low, high) => Math.min(high, Math.max(low, value));

/** Halves go to the even number, like Math.Round in .NET. */
function round(value) {
    const down = Math.floor(value);
    const rest = value - down;
    return rest < 0.5 || (rest === 0.5 && down % 2 === 0) ? down : down + 1;
}

const lines = (size) => [0, size / 2, size, size * SAFE_MARGIN, size * (1 - SAFE_MARGIN)];

/** The vertical lines a block is pulled to: edges, middle and safe margins of the slide, edges and middles of the other blocks. */
export const linesX = (others) => [...lines(WIDTH), ...others.flatMap((o) => [o.x, o.x + o.width / 2, o.x + o.width])];

/** The horizontal lines a block is pulled to. */
export const linesY = (others) => [...lines(HEIGHT), ...others.flatMap((o) => [o.y, o.y + o.height / 2, o.y + o.height])];

/** Moves a span so that its start, middle or end is on the nearest line within reach. */
function pull(position, size, candidates, reach) {
    let best = Number.MAX_VALUE;
    let on = null;
    for (const line of candidates) {
        for (const anchor of size === 0 ? [0] : [0, size / 2, size]) {
            const distance = line - (position + anchor);
            if (Math.abs(distance) <= reach && Math.abs(distance) < Math.abs(best)) {
                best = distance;
                on = line;
            }
        }
    }

    return reach > 0 && on !== null ? [position + best, on] : [position, null];
}

/** Pushes a block back when too little of it is inside the slide. */
export function keepVisible(r) {
    const w = Math.min(MINIMUM_VISIBLE, r.width);
    const h = Math.min(MINIMUM_VISIBLE, r.height);
    return { ...r, x: clamp(r.x, w - r.width, WIDTH - w), y: clamp(r.y, h - r.height, HEIGHT - h) };
}

function edge(start, end, movesStart, movesEnd, delta, candidates, reach, most) {
    if (!movesStart && !movesEnd) {
        return [start, end, null];
    }

    const [pulled, line] = pull((movesStart ? start : end) + delta, 0, candidates, reach);
    const wanted = round(pulled);
    const least = Math.min(MINIMUM_SIZE, end - start);
    const value = movesStart ? clamp(wanted, end - most, end - least) : clamp(wanted, start + least, start + most);
    const kept = value === wanted ? line : null;
    return movesStart ? [value, end, kept] : [start, value, kept];
}

/** Moves the held edges of a block; see BlockGeometry.Drag. Returns { rect, guideX, guideY }. */
export function drag(start, edges, dx, dy, candidatesX, candidatesY, reach, straight) {
    if (edges === ALL) {
        if (straight) {
            [dx, dy] = Math.abs(dx) >= Math.abs(dy) ? [dx, 0] : [0, dy];
        }

        const [x, guideX] = straight && dx === 0 ? [start.x, null] : pull(start.x + dx, start.width, candidatesX, reach);
        const [y, guideY] = straight && dy === 0 ? [start.y, null] : pull(start.y + dy, start.height, candidatesY, reach);
        return { rect: keepVisible({ ...start, x: round(x), y: round(y) }), guideX, guideY };
    }

    const left = (edges & LEFT) !== 0;
    const top = (edges & TOP) !== 0;
    const corner = (edges & (LEFT | RIGHT)) !== 0 && (edges & (TOP | BOTTOM)) !== 0;
    if (straight && corner && start.width > 0 && start.height > 0) {
        // The pointer is projected on the diagonal, so that a flat block does not explode when it is pulled a little up or down.
        const wide = left ? -dx : dx;
        const high = top ? -dy : dy;
        const wanted = 1 + (wide * start.width + high * start.height) / (start.width * start.width + start.height * start.height);
        const least = Math.min(1, Math.max(MINIMUM_SIZE / start.width, MINIMUM_SIZE / start.height));
        const factor = clamp(wanted, least, Math.max(1, Math.min((2 * WIDTH) / start.width, (2 * HEIGHT) / start.height)));
        const width = round(start.width * factor);
        const height = round(start.height * factor);
        return {
            rect: { x: left ? start.x + start.width - width : start.x, y: top ? start.y + start.height - height : start.y, width, height },
            guideX: null,
            guideY: null,
        };
    }

    const [x1, x2, guideX] = edge(start.x, start.x + start.width, left, (edges & RIGHT) !== 0, dx, candidatesX, reach, 2 * WIDTH);
    const [y1, y2, guideY] = edge(start.y, start.y + start.height, top, (edges & BOTTOM) !== 0, dy, candidatesY, reach, 2 * HEIGHT);
    return { rect: keepVisible({ x: x1, y: y1, width: x2 - x1, height: y2 - y1 }), guideX, guideY };
}
