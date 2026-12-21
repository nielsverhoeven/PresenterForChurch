// SPDX-License-Identifier: GPL-3.0-only
//! Small integer geometry used by the layer code.

/// An integer rectangle in output pixels.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, Default)]
pub struct IRect {
    pub x: i32,
    pub y: i32,
    pub w: i32,
    pub h: i32,
}

impl IRect {
    pub const fn new(x: i32, y: i32, w: i32, h: i32) -> Self {
        Self { x, y, w, h }
    }

    pub fn bottom(&self) -> i32 {
        self.y + self.h
    }

    pub fn right(&self) -> i32 {
        self.x + self.w
    }

    /// A rectangle given as fractions of the output size.
    pub fn frac(out_w: u32, out_h: u32, x: f32, y: f32, w: f32, h: f32) -> Self {
        let (ow, oh) = (out_w as f32, out_h as f32);
        Self {
            x: (x * ow).round() as i32,
            y: (y * oh).round() as i32,
            w: (w * ow).round() as i32,
            h: (h * oh).round() as i32,
        }
    }

    pub fn is_empty(&self) -> bool {
        self.w <= 0 || self.h <= 0
    }
}
