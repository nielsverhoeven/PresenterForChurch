// SPDX-License-Identifier: GPL-3.0-only
// Helpers of the page "Import from SongSelect". Nothing here talks to SongSelect: the page opens the site in a window of
// its own, and reads only files in a folder that the user picked and text that the user copied.

let timer = 0;
let busy = false;
let seen = new Map();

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
    seen = new Map();
    for await (const file of lyricsFiles(folder, extensions)) {
        seen.set(file.name, file.lastModified);
    }

    timer = window.setInterval(async () => {
        if (busy) {
            return;
        }

        busy = true;
        try {
            for await (const file of lyricsFiles(folder, extensions)) {
                if (seen.get(file.name) === file.lastModified || file.size === 0) {
                    continue;
                }

                seen.set(file.name, file.lastModified);
                if (file.size <= maxBytes) {
                    await page.invokeMethodAsync('ReceiveDownloadAsync', file.name, new Uint8Array(await file.arrayBuffer()));
                }
            }
        } catch (error) {
            // The folder is gone or the permission was taken back.
            stop();
            try {
                await page.invokeMethodAsync('WatchEndedAsync');
            } catch {
                // The page is gone as well.
            }
        } finally {
            busy = false;
        }
    }, 2000);
    return folder.name;
}

export function stop() {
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
