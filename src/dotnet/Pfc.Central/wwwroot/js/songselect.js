// SPDX-License-Identifier: GPL-3.0-only
// Helpers of the page "Import from SongSelect". Nothing here talks to SongSelect: the page opens the site in a window of
// its own, and reads only files in a folder that the user picked and text that the user copied.

let timer = 0;
let generation = 0;

/** True when this browser lets a page read a folder the user picks (Chromium browsers). */
export function canWatch() {
    return typeof window.showDirectoryPicker === 'function';
}

/** Opens a site in a window on the right half of the screen, so that this page stays visible next to it. */
export function openBeside(url) {
    const width = Math.max(480, Math.floor(window.screen.availWidth / 2));
    const left = (window.screen.availLeft || 0) + window.screen.availWidth - width;
    const top = window.screen.availTop || 0;
    window.open(url, '_blank', `popup=yes,noopener=yes,noreferrer=yes,width=${width},height=${window.screen.availHeight},left=${left},top=${top}`);
}

async function* lyricsFiles(folder, extensions) {
    for await (const entry of folder.values()) {
        if (entry.kind !== 'file') {
            continue;
        }

        const name = entry.name.toLowerCase();
        if (extensions.some((extension) => name.endsWith(extension))) {
            yield await entry.getFile();
        }
    }
}

/**
 * Asks for a folder and from then on hands every new or changed lyrics file in it to the page
 * (ReceiveDownloadAsync). Returns the folder's name, or null when the user picked none.
 */
export async function watch(page, extensions, maxBytes) {
    stop();
    const mine = ++generation;
    let folder;
    try {
        folder = await window.showDirectoryPicker({ id: 'pfc-songselect', mode: 'read', startIn: 'downloads' });
    } catch (error) {
        if (error && error.name === 'AbortError') {
            return null;
        }

        throw error;
    }

    // What is there already was not downloaded for this import.
    const seen = new Map();
    for await (const file of lyricsFiles(folder, extensions)) {
        seen.set(file.name, file.lastModified);
    }

    if (mine !== generation) {
        return null; // stopped, or the page was left, while the folder was being chosen
    }

    let busy = false;
    timer = window.setInterval(async () => {
        if (busy || mine !== generation) {
            return;
        }

        busy = true;
        try {
            const found = [];
            try {
                for await (const entry of folder.values()) {
                    found.push(entry);
                }
            } catch {
                // The folder is gone or the permission was taken back.
                if (mine === generation) {
                    stop();
                    await page.invokeMethodAsync('WatchEndedAsync');
                }

                return;
            }

            for (const entry of found) {
                const name = entry.name.toLowerCase();
                if (entry.kind !== 'file' || !extensions.some((extension) => name.endsWith(extension))) {
                    continue;
                }

                try {
                    const file = await entry.getFile();
                    if (seen.get(file.name) === file.lastModified || file.size === 0) {
                        continue;
                    }

                    if (file.size <= maxBytes) {
                        await page.invokeMethodAsync('ReceiveDownloadAsync', file.name, new Uint8Array(await file.arrayBuffer()));
                    }

                    // Only now: a file that could not be handed over (the connection was away) is tried again.
                    seen.set(file.name, file.lastModified);
                } catch {
                    // This file vanished or the page could not be reached: the next round looks again.
                }
            }
        } catch {
            // The page is gone.
        } finally {
            busy = false;
        }
    }, 2000);
    return folder.name;
}

export function stop() {
    generation++;
    if (timer) {
        window.clearInterval(timer);
        timer = 0;
    }
}

/** The text on the clipboard, cut to a length; null when the browser or the user does not allow reading it. */
export async function clipboardText(maxLength) {
    try {
        return (await navigator.clipboard.readText()).slice(0, maxLength);
    } catch {
        return null;
    }
}
