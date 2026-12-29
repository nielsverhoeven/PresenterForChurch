// SPDX-License-Identifier: GPL-3.0-only
// Files dropped on a <FileDrop>, or anywhere on its page, go to the file field inside it, as if they were chosen there.
// Classes, styled in library.css: filedrop-over on the area while files are above it, filedrop-folder on the root when a
// folder was dropped.

/** Makes the element (or the page around it) take dropped files; the returned object's dispose() undoes it. */
export function attach(root, wholePage) {
    const area = (wholePage && root.closest('main')) || root;
    const listeners = new AbortController();
    const options = { signal: listeners.signal };
    let ownDrag = false;

    // A picture of the page itself that is dragged also counts as a file for the browser.
    const hasFiles = (event) => !ownDrag && !!event.dataTransfer && [...event.dataTransfer.types].includes('Files');
    const field = () => root.querySelector('input[type="file"]');
    const isInside = (event) => area.contains(event.target);
    const isOtherField = (event) => !isInside(event) && event.target instanceof Element && !!event.target.closest('input[type="file"]');

    document.addEventListener('dragstart', () => { ownDrag = true; }, options);
    document.addEventListener('dragend', () => { ownDrag = false; }, options);
    // No dragend comes when the dragged element was removed from the page meanwhile.
    document.addEventListener('pointerdown', () => { ownDrag = false; }, options);
    document.addEventListener('pointermove', () => { ownDrag = false; }, options);

    document.addEventListener('dragover', (event) => {
        if (!hasFiles(event) || isOtherField(event)) {
            return;
        }

        // Also beside the area: a browser that is left to itself opens the file and leaves the page.
        event.preventDefault();
        const input = field();
        const takes = isInside(event) && !!input && !input.disabled;
        event.dataTransfer.dropEffect = takes ? 'copy' : 'none';
        area.classList.toggle('filedrop-over', takes);
    }, options);

    document.addEventListener('dragleave', (event) => {
        if (!event.relatedTarget) {
            area.classList.remove('filedrop-over'); // the pointer left the window
        }
    }, options);

    document.addEventListener('drop', (event) => {
        area.classList.remove('filedrop-over');
        if (!hasFiles(event) || isOtherField(event)) {
            return;
        }

        event.preventDefault();
        const input = field();
        if (!isInside(event) || !input || input.disabled) {
            return;
        }

        const files = new DataTransfer();
        let folders = false;
        for (const item of event.dataTransfer.items) {
            if (item.kind !== 'file') {
                continue;
            }

            if (item.webkitGetAsEntry?.()?.isDirectory) {
                folders = true;
                continue;
            }

            const file = item.getAsFile();
            if (file && (input.multiple || files.files.length === 0)) {
                files.items.add(file);
            }
        }

        root.classList.toggle('filedrop-folder', folders);
        if (files.files.length > 0) {
            input.files = files.files;
            input.dispatchEvent(new Event('change', { bubbles: true }));
        }
    }, options);

    root.dataset.ready = 'true'; // the end-to-end tests wait for this
    return {
        dispose() {
            listeners.abort();
            area.classList.remove('filedrop-over');
            root.classList.remove('filedrop-folder');
        },
    };
}
