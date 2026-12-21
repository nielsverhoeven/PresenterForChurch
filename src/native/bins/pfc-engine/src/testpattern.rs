// SPDX-License-Identifier: GPL-3.0-only
//! The S1 test frame, in straight-alpha RGBA.
//!
//! Static part (rendered once): colour bars, two alpha ramps, a disc with a soft edge and
//! a semi-transparent lower-third box with a feathered edge. Dynamic part (per frame): a
//! bar that sweeps across once per second, the frame number in the lower third and the
//! grid index as a 32-bit binary strip at the bottom, so that drops and repeats can be
//! seen by eye and decoded by a tool. What to look for in a receiver is described in
//! `tools/ndi-spike/README.md`.

pub const BARS: [[u8; 3]; 8] = [
    [255, 255, 255],
    [255, 255, 0],
    [0, 255, 255],
    [0, 255, 0],
    [255, 0, 255],
    [255, 0, 0],
    [0, 0, 255],
    [0, 0, 0],
];

/// Lower-third box colour and alpha (straight).
pub const BOX_RGBA: [u8; 4] = [20, 40, 120, 204];
pub const STRIP_BITS: usize = 32;

/// 5×7 glyphs, one byte per row, bit 4 = leftmost pixel.
fn glyph(c: char) -> [u8; 7] {
    match c {
        '0' => [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E],
        '1' => [0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E],
        '2' => [0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F],
        '3' => [0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E],
        '4' => [0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02],
        '5' => [0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E],
        '6' => [0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E],
        '7' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08],
        '8' => [0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E],
        '9' => [0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C],
        'P' => [0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10],
        'F' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        'C' => [0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E],
        'T' => [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        'E' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F],
        'S' => [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        'A' => [0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'L' => [0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F],
        'H' => [0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        '#' => [0x0A, 0x0A, 0x1F, 0x0A, 0x1F, 0x0A, 0x0A],
        _ => [0; 7],
    }
}

/// Rectangles in pixels: `(x0, y0, x1, y1)`, end exclusive.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Rect {
    pub x0: usize,
    pub y0: usize,
    pub x1: usize,
    pub y1: usize,
}

pub struct TestPattern {
    pub width: usize,
    pub height: usize,
    base: Vec<u8>,
    frame: Vec<u8>,
    pub sweep_band: Rect,
    pub box_rect: Rect,
    pub counter_rect: Rect,
    pub strip_rect: Rect,
    scale: usize,
}

impl TestPattern {
    pub fn new(width: usize, height: usize) -> Self {
        assert!(
            width >= 320 && height >= 180,
            "test pattern needs at least 320x180"
        );
        let scale = (height / 120).max(1);
        let pct = |v: usize, p: usize| v * p / 100;
        let box_rect = Rect {
            x0: pct(width, 5),
            y0: pct(height, 70),
            x1: pct(width, 70),
            y1: pct(height, 88),
        };
        let glyph_h = 7 * scale;
        let cy = box_rect.y0 + (box_rect.y1 - box_rect.y0 - glyph_h) / 2;
        let counter_rect = Rect {
            x0: box_rect.x0 + 4 * scale,
            y0: cy,
            x1: box_rect.x1 - 4 * scale,
            y1: cy + glyph_h,
        };
        let cell = (width / (STRIP_BITS + 8)).max(4);
        let strip_rect = Rect {
            x0: (width - cell * STRIP_BITS) / 2,
            y0: height - pct(height, 2) - cell / 2,
            x1: (width - cell * STRIP_BITS) / 2 + cell * STRIP_BITS,
            y1: height - pct(height, 2),
        };
        let sweep_band = Rect {
            x0: 0,
            y0: pct(height, 40),
            x1: width,
            y1: pct(height, 66),
        };
        let mut p = Self {
            width,
            height,
            base: vec![0; width * height * 4],
            frame: Vec::new(),
            sweep_band,
            box_rect,
            counter_rect,
            strip_rect,
            scale,
        };
        p.draw_static();
        p.frame = p.base.clone();
        p
    }

    fn put(buf: &mut [u8], width: usize, x: usize, y: usize, rgba: [u8; 4]) {
        let i = (y * width + x) * 4;
        buf[i..i + 4].copy_from_slice(&rgba);
    }

    fn draw_static(&mut self) {
        let (w, h) = (self.width, self.height);
        let pct = |v: usize, p: usize| v * p / 100;
        // Colour bars, opaque.
        for y in pct(h, 4)..pct(h, 20) {
            for x in 0..w {
                let c = BARS[x * BARS.len() / w];
                Self::put(&mut self.base, w, x, y, [c[0], c[1], c[2], 255]);
            }
        }
        // Alpha ramps 0 → 255 from left to right: white, then yellow.
        for (band, rgb) in [((22, 27), [255, 255, 255]), ((28, 33), [255, 200, 0])] {
            for y in pct(h, band.0)..pct(h, band.1) {
                for x in 0..w {
                    let a = (x * 255 / (w - 1)) as u8;
                    Self::put(&mut self.base, w, x, y, [rgb[0], rgb[1], rgb[2], a]);
                }
            }
        }
        // White disc with a soft edge (feather = 3 % of the height), right of the sweep band.
        let (cx, cy) = (pct(w, 85) as f64, pct(h, 53) as f64);
        let r = pct(h, 10) as f64;
        let feather = (pct(h, 3) as f64).max(2.0);
        for y in 0..h {
            for x in 0..w {
                let d = ((x as f64 + 0.5 - cx).powi(2) + (y as f64 + 0.5 - cy).powi(2)).sqrt();
                let a = ((r + feather / 2.0 - d) / feather).clamp(0.0, 1.0);
                if a > 0.0 {
                    Self::put(
                        &mut self.base,
                        w,
                        x,
                        y,
                        [255, 255, 255, (a * 255.0).round() as u8],
                    );
                }
            }
        }
        // Lower-third box with a feathered edge.
        let b = self.box_rect;
        let feather = (pct(h, 1) as f64).max(2.0);
        for y in b.y0..b.y1 {
            for x in b.x0..b.x1 {
                let dx = (x - b.x0).min(b.x1 - 1 - x) as f64 + 0.5;
                let dy = (y - b.y0).min(b.y1 - 1 - y) as f64 + 0.5;
                let f = (dx.min(dy) / feather).clamp(0.0, 1.0);
                let a = (f64::from(BOX_RGBA[3]) * f).round() as u8;
                Self::put(
                    &mut self.base,
                    w,
                    x,
                    y,
                    [BOX_RGBA[0], BOX_RGBA[1], BOX_RGBA[2], a],
                );
            }
        }
    }

    fn draw_text(&mut self, x0: usize, y0: usize, text: &str, rgba: [u8; 4]) -> usize {
        let s = self.scale;
        let mut x = x0;
        for c in text.chars() {
            let g = glyph(c);
            for (row, bits) in g.iter().enumerate() {
                for col in 0..5 {
                    if bits & (0x10 >> col) != 0 {
                        for yy in 0..s {
                            for xx in 0..s {
                                let (px, py) = (x + col * s + xx, y0 + row * s + yy);
                                if px < self.width && py < self.height {
                                    Self::put(&mut self.frame, self.width, px, py, rgba);
                                }
                            }
                        }
                    }
                }
            }
            x += 6 * s;
        }
        x
    }

    /// Rows that differ from the static base in some frame. Only these are re-converted.
    pub fn dynamic_rows(&self) -> [std::ops::Range<usize>; 3] {
        [
            self.sweep_band.y0..self.sweep_band.y1,
            self.counter_rect.y0..self.counter_rect.y1,
            self.strip_rect.y0..self.strip_rect.y1,
        ]
    }

    /// Static base, for the one-time full conversion.
    pub fn base(&self) -> &[u8] {
        &self.base
    }

    /// Draws frame `index` (`frames_per_sweep` frames per sweep of the bar) and returns
    /// the RGBA buffer. Only [`Self::dynamic_rows`] change between frames.
    pub fn render(&mut self, index: u64, frames_per_sweep: u64) -> &[u8] {
        let w = self.width;
        for rows in self.dynamic_rows() {
            let r = rows.start * w * 4..rows.end * w * 4;
            self.frame[r.clone()].copy_from_slice(&self.base[r]);
        }
        // Sweep bar: opaque white, 1 % of the width.
        let bar_w = (w / 100).max(2);
        let x0 = ((index % frames_per_sweep) as usize * (w - bar_w))
            / (frames_per_sweep.max(2) as usize - 1);
        for y in self.sweep_band.y0..self.sweep_band.y1 {
            for x in x0..x0 + bar_w {
                Self::put(&mut self.frame, w, x, y, [255, 255, 255, 255]);
            }
        }
        // Frame number in the lower third.
        let c = self.counter_rect;
        let x = self.draw_text(c.x0, c.y0, "ALPHA #", [255, 255, 255, 255]);
        self.draw_text(
            x,
            c.y0,
            &format!("{:010}", index % 10_000_000_000),
            [255, 255, 255, 255],
        );
        // Binary strip of the low 32 bits of the grid index, MSB left; 1 = white, 0 = black.
        let s = self.strip_rect;
        let cell = (s.x1 - s.x0) / STRIP_BITS;
        for bit in 0..STRIP_BITS {
            let on = (index >> (STRIP_BITS - 1 - bit)) & 1 == 1;
            let v = if on { 255 } else { 0 };
            for y in s.y0..s.y1 {
                for x in s.x0 + bit * cell + 1..s.x0 + (bit + 1) * cell - 1 {
                    Self::put(&mut self.frame, w, x, y, [v, v, v, 255]);
                }
            }
        }
        &self.frame
    }

    /// Decodes the binary strip from a converted UYVY plane (for tests and tools).
    #[cfg_attr(not(test), allow(dead_code))]
    pub fn decode_strip_from_uyvy(&self, uyvy: &[u8]) -> u32 {
        let s = self.strip_rect;
        let cell = (s.x1 - s.x0) / STRIP_BITS;
        let y = (s.y0 + s.y1) / 2;
        let mut v = 0u32;
        for bit in 0..STRIP_BITS {
            let x = (s.x0 + bit * cell + cell / 2) & !1;
            let luma = uyvy[y * self.width * 2 + x * 2 + 1];
            v = (v << 1) | u32::from(luma > 128);
        }
        v
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use pfc_core::color::{convert_frame, PixelFormat};

    #[test]
    fn strip_round_trips_through_uyva() {
        let mut p = TestPattern::new(1280, 720);
        let f = PixelFormat::Uyva;
        let mut dst = vec![0; f.frame_bytes(1280, 720)];
        for index in [0u64, 1, 59, 123_456_789, u64::from(u32::MAX) + 5] {
            let rgba = p.render(index, 60).to_vec();
            convert_frame(&rgba, 1280, 720, f, &mut dst);
            assert_eq!(p.decode_strip_from_uyvy(&dst), index as u32);
        }
    }

    #[test]
    fn only_dynamic_rows_change() {
        let mut p = TestPattern::new(640, 360);
        let a = p.render(1, 60).to_vec();
        let b = p.render(2, 60).to_vec();
        let dynamic = p.dynamic_rows();
        for y in 0..360 {
            if dynamic.iter().any(|r| r.contains(&y)) {
                continue;
            }
            let r = y * 640 * 4..(y + 1) * 640 * 4;
            assert_eq!(a[r.clone()], b[r], "row {y} changed");
        }
        assert_ne!(a, b);
    }

    #[test]
    fn frame_counter_fits_inside_the_lower_third_box() {
        for (w, h) in [(1920, 1080), (1280, 720), (3840, 2160)] {
            let p = TestPattern::new(w, h);
            let chars = "ALPHA #".len() + 10;
            let text_end = p.counter_rect.x0 + chars * 6 * p.scale;
            assert!(
                text_end <= p.box_rect.x1,
                "{w}x{h}: text ends at {text_end}, box at {}",
                p.box_rect.x1
            );
        }
    }

    #[test]
    fn pattern_has_transparent_semi_transparent_and_opaque_pixels() {
        let p = TestPattern::new(1920, 1080);
        let alphas: std::collections::BTreeSet<u8> =
            p.base().chunks_exact(4).map(|px| px[3]).collect();
        assert!(alphas.contains(&0) && alphas.contains(&255));
        assert!(
            alphas.len() > 200,
            "expected smooth ramps, got {} levels",
            alphas.len()
        );
    }
}
