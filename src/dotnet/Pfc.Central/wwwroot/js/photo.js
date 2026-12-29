// SPDX-License-Identifier: GPL-3.0-only
// The profile photo on "My account": cuts a small square out of the chosen picture in the browser, so that the original
// (with the place and time a phone writes into it) never leaves the computer. The form then posts only that square.

class PhotoPicker extends HTMLElement {
    connectedCallback() {
        const part = (name) => this.querySelector(`[data-photo="${name}"]`);
        this.form = this.querySelector('form');
        this.result = this.querySelector('input[name="photo"]');
        this.choose = part('choose');
        this.error = part('error');
        this.crop = part('crop');
        this.canvas = this.querySelector('canvas');
        this.zoom = this.querySelector('input[type="range"]');
        this.size = Number(this.dataset.size);

        this.choose.addEventListener('change', () => this.open(this.choose.files[0]));
        this.zoom.addEventListener('input', () => this.draw());
        part('cancel').addEventListener('click', () => {
            this.close();
            this.choose.value = ''; // so that choosing the same file again counts as a change
            this.choose.focus();
        });
        this.form.addEventListener('submit', (event) => {
            event.preventDefault();
            this.save();
        });
        // One finger or the mouse; from positions, because movementX is missing on older phones.
        let drag = null;
        this.canvas.addEventListener('pointerdown', (event) => {
            if (!drag) {
                this.canvas.setPointerCapture(event.pointerId);
                drag = { id: event.pointerId, x: event.clientX, y: event.clientY };
            }
        });
        this.canvas.addEventListener('pointermove', (event) => {
            if (drag?.id === event.pointerId) {
                const scale = this.size / this.canvas.clientWidth;
                this.move((event.clientX - drag.x) * scale, (event.clientY - drag.y) * scale);
                drag = { id: drag.id, x: event.clientX, y: event.clientY };
            }
        });
        this.canvas.addEventListener('lostpointercapture', (event) => {
            if (drag?.id === event.pointerId) {
                drag = null;
            }
        });
        this.canvas.addEventListener('keydown', (event) => {
            const step = { ArrowLeft: [-8, 0], ArrowRight: [8, 0], ArrowUp: [0, -8], ArrowDown: [0, 8] }[event.key];
            if (step) {
                event.preventDefault();
                this.move(...step);
            }
        });

        // Chosen before this script ran, or put back by the browser after a reload.
        if (this.choose.files.length > 0) {
            this.open(this.choose.files[0]);
        }
    }

    async open(file) {
        this.close();
        if (!file) {
            return;
        }

        const turn = this.turn;
        const picture = await createImageBitmap(file).catch(() => null);
        if (turn !== this.turn) {
            picture?.close(); // another file was chosen in the meantime
            return;
        }

        if (!picture) {
            this.error.hidden = false;
            return;
        }

        this.picture = picture;

        // The point of the picture that is in the middle of the circle.
        this.x = this.picture.width / 2;
        this.y = this.picture.height / 2;
        this.crop.hidden = false;
        this.draw();
        this.canvas.focus();
    }

    close() {
        this.turn = (this.turn ?? 0) + 1;
        this.picture?.close();
        this.picture = null;
        this.zoom.value = 1;
        this.crop.hidden = true;
        this.error.hidden = true;
    }

    side() {
        return Math.min(this.picture.width, this.picture.height) / Number(this.zoom.value);
    }

    move(x, y) {
        const scale = this.side() / this.size;
        this.x -= x * scale;
        this.y -= y * scale;
        this.draw();
    }

    draw() {
        if (!this.picture) {
            return;
        }

        // The circle stays filled: no further than the edges.
        const side = this.side();
        const within = (at, length) => Math.min(Math.max(at, side / 2), length - side / 2);
        this.x = within(this.x, this.picture.width);
        this.y = within(this.y, this.picture.height);

        const context = this.canvas.getContext('2d');
        context.fillStyle = '#ffffff';
        context.fillRect(0, 0, this.size, this.size);
        context.imageSmoothingQuality = 'high';
        context.drawImage(this.picture, this.x - side / 2, this.y - side / 2, side, side, 0, 0, this.size, this.size);
    }

    async save() {
        for (const quality of [0.9, 0.75, 0.5, 0.25]) {
            const blob = await new Promise((done) => this.canvas.toBlob(done, 'image/jpeg', quality));
            if (blob && blob.size <= Number(this.dataset.maxBytes)) {
                const files = new DataTransfer();
                files.items.add(new File([blob], 'photo.jpg', { type: 'image/jpeg' }));
                this.result.files = files.files;
                this.form.submit(); // does not raise "submit" again
                return;
            }
        }

        this.error.hidden = false;
    }
}

customElements.define('pfc-photo', PhotoPicker);
