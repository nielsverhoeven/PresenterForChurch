// SPDX-License-Identifier: GPL-3.0-only
//! CPU reference of the RGBA → UYVY/UYVA conversion (`schema/shm/v1.md` §3–4).
//!
//! Input: 8-bit RGBA, **straight** alpha, full range, sRGB-encoded values used as
//! BT.709 R'G'B'. Output: BT.709 limited range (Y 16–235, Cb/Cr 16–240), 4:2:2, with the
//! chroma of a pixel pair weighted by alpha; for UYVA a full-range alpha plane follows
//! the UYVY plane. This module is the golden reference for the GPU compute shader.

use std::ops::Range;

/// Output pixel format, with the NDI FourCC values.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum PixelFormat {
    /// 4:2:2 without alpha. Pixels are composited over black first.
    Uyvy,
    /// 4:2:2 plus a straight, full-range alpha plane.
    Uyva,
}

impl PixelFormat {
    pub const FOURCC_UYVY: u32 = u32::from_le_bytes(*b"UYVY");
    pub const FOURCC_UYVA: u32 = u32::from_le_bytes(*b"UYVA");

    pub fn fourcc(self) -> u32 {
        match self {
            PixelFormat::Uyvy => Self::FOURCC_UYVY,
            PixelFormat::Uyva => Self::FOURCC_UYVA,
        }
    }

    pub fn from_fourcc(v: u32) -> Option<Self> {
        match v {
            Self::FOURCC_UYVY => Some(Self::Uyvy),
            Self::FOURCC_UYVA => Some(Self::Uyva),
            _ => None,
        }
    }

    pub fn has_alpha(self) -> bool {
        matches!(self, PixelFormat::Uyva)
    }

    /// Payload bytes of one frame.
    pub fn frame_bytes(self, width: usize, height: usize) -> usize {
        match self {
            PixelFormat::Uyvy => width * height * 2,
            PixelFormat::Uyva => width * height * 3,
        }
    }
}

// BT.709 limited range from full-range 8-bit R'G'B', 16.16 fixed point.
// Y  = 16  + 219/255 * ( 0.2126 R + 0.7152 G + 0.0722 B)
// Cb = 128 + 224/255 * (-0.1146 R - 0.3854 G + 0.5    B)
// Cr = 128 + 224/255 * ( 0.5    R - 0.4542 G - 0.0458 B)
const YR: i32 = 11_966;
const YG: i32 = 40_254;
const YB: i32 = 4_064;
const UR: i32 = -6_596;
const UG: i32 = -22_188;
const UB: i32 = 28_784;
const VR: i32 = 28_784;
const VG: i32 = -26_145;
const VB: i32 = -2_639;
const HALF: i32 = 1 << 15;

#[inline]
fn luma(r: i32, g: i32, b: i32) -> u8 {
    (16 + ((YR * r + YG * g + YB * b + HALF) >> 16)) as u8
}

/// Chroma without the +128 offset, in 16.16 fixed point.
#[inline]
fn chroma_fx(r: i32, g: i32, b: i32) -> (i64, i64) {
    (
        i64::from(UR * r + UG * g + UB * b),
        i64::from(VR * r + VG * g + VB * b),
    )
}

#[inline]
fn finish_chroma(fx: i64) -> u8 {
    let v = 128 + ((fx + i64::from(HALF)) >> 16);
    v.clamp(16, 240) as u8
}

/// Division rounding half away from zero (numerators may be negative).
#[inline]
fn div_round(n: i64, d: i64) -> i64 {
    if n >= 0 {
        (n + d / 2) / d
    } else {
        (n - d / 2) / d
    }
}

#[inline]
fn premul(c: u8, a: u8) -> i32 {
    ((u32::from(c) * u32::from(a) + 127) / 255) as i32
}

/// Converts the rows `rows` of `src` (RGBA, `width * 4` bytes per row) into `dst`, laid
/// out as one full frame of `format` (`format.frame_bytes(width, height)` bytes).
///
/// # Panics
/// If `width` is odd, a buffer is too small, or `rows` exceeds `height`.
pub fn convert_rows(
    src: &[u8],
    width: usize,
    height: usize,
    rows: Range<usize>,
    format: PixelFormat,
    dst: &mut [u8],
) {
    assert!(width % 2 == 0, "width must be even");
    assert!(rows.end <= height, "rows out of range");
    assert!(src.len() >= width * height * 4, "source too small");
    assert!(
        dst.len() >= format.frame_bytes(width, height),
        "destination too small"
    );
    let (yuv, alpha) = dst.split_at_mut(width * height * 2);
    for y in rows {
        let s = &src[y * width * 4..(y + 1) * width * 4];
        let d = &mut yuv[y * width * 2..(y + 1) * width * 2];
        match format {
            PixelFormat::Uyva => {
                convert_row_uyva(s, d, &mut alpha[y * width..(y + 1) * width]);
            }
            PixelFormat::Uyvy => convert_row_uyvy_over_black(s, d),
        }
    }
}

/// Converts a whole frame. See [`convert_rows`].
pub fn convert_frame(src: &[u8], width: usize, height: usize, format: PixelFormat, dst: &mut [u8]) {
    convert_rows(src, width, height, 0..height, format, dst);
}

fn convert_row_uyva(src: &[u8], yuv: &mut [u8], alpha: &mut [u8]) {
    for ((px, out), a_out) in src
        .chunks_exact(8)
        .zip(yuv.chunks_exact_mut(4))
        .zip(alpha.chunks_exact_mut(2))
    {
        let (r0, g0, b0, a0) = (i32::from(px[0]), i32::from(px[1]), i32::from(px[2]), px[3]);
        let (r1, g1, b1, a1) = (i32::from(px[4]), i32::from(px[5]), i32::from(px[6]), px[7]);
        let (u0, v0) = chroma_fx(r0, g0, b0);
        let (u1, v1) = chroma_fx(r1, g1, b1);
        let (w0, w1) = (i64::from(a0), i64::from(a1));
        let (u, v) = if w0 + w1 == 0 {
            (div_round(u0 + u1, 2), div_round(v0 + v1, 2))
        } else {
            (
                div_round(u0 * w0 + u1 * w1, w0 + w1),
                div_round(v0 * w0 + v1 * w1, w0 + w1),
            )
        };
        out[0] = finish_chroma(u);
        out[1] = luma(r0, g0, b0);
        out[2] = finish_chroma(v);
        out[3] = luma(r1, g1, b1);
        a_out[0] = a0;
        a_out[1] = a1;
    }
}

fn convert_row_uyvy_over_black(src: &[u8], yuv: &mut [u8]) {
    for (px, out) in src.chunks_exact(8).zip(yuv.chunks_exact_mut(4)) {
        let (r0, g0, b0) = (
            premul(px[0], px[3]),
            premul(px[1], px[3]),
            premul(px[2], px[3]),
        );
        let (r1, g1, b1) = (
            premul(px[4], px[7]),
            premul(px[5], px[7]),
            premul(px[6], px[7]),
        );
        let (u0, v0) = chroma_fx(r0, g0, b0);
        let (u1, v1) = chroma_fx(r1, g1, b1);
        out[0] = finish_chroma(div_round(u0 + u1, 2));
        out[1] = luma(r0, g0, b0);
        out[2] = finish_chroma(div_round(v0 + v1, 2));
        out[3] = luma(r1, g1, b1);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn solid(w: usize, h: usize, rgba: [u8; 4]) -> Vec<u8> {
        rgba.iter().copied().cycle().take(w * h * 4).collect()
    }

    fn convert(src: &[u8], w: usize, h: usize, f: PixelFormat) -> Vec<u8> {
        let mut dst = vec![0u8; f.frame_bytes(w, h)];
        convert_frame(src, w, h, f, &mut dst);
        dst
    }

    #[test]
    fn fourcc_values_match_the_ndi_sdk() {
        // NDI_LIB_FOURCC('U','Y','V','Y') = 'U' | 'Y'<<8 | 'V'<<16 | 'Y'<<24
        assert_eq!(PixelFormat::FOURCC_UYVY, 0x5956_5955);
        assert_eq!(PixelFormat::FOURCC_UYVA, 0x4156_5955);
        assert_eq!(
            PixelFormat::from_fourcc(0x4156_5955),
            Some(PixelFormat::Uyva)
        );
    }

    /// Reference values for BT.709 limited range (ITU-R BT.709-6, 8-bit).
    #[test]
    fn primaries_match_bt709_limited_range() {
        let cases: [([u8; 3], [u8; 3]); 8] = [
            ([255, 255, 255], [235, 128, 128]),
            ([0, 0, 0], [16, 128, 128]),
            ([255, 0, 0], [63, 102, 240]),
            ([0, 255, 0], [173, 42, 26]),
            ([0, 0, 255], [32, 240, 118]),
            ([255, 255, 0], [219, 16, 138]),
            ([0, 255, 255], [188, 154, 16]),
            ([255, 0, 255], [78, 214, 230]),
        ];
        for (rgb, [y, cb, cr]) in cases {
            let src = solid(2, 1, [rgb[0], rgb[1], rgb[2], 255]);
            let d = convert(&src, 2, 1, PixelFormat::Uyva);
            let got = [d[1], d[0], d[2]];
            for k in 0..3 {
                assert!(
                    got[k].abs_diff([y, cb, cr][k]) <= 1,
                    "rgb {rgb:?}: got Y/Cb/Cr {got:?}, expected {:?}",
                    [y, cb, cr]
                );
            }
            assert_eq!(d[3], d[1]);
            assert_eq!(&d[4..6], &[255, 255]);
        }
    }

    #[test]
    fn uyva_layout_alpha_plane_follows_uyvy_plane() {
        let (w, h) = (4, 2);
        let mut src = solid(w, h, [255, 255, 255, 255]);
        src[3] = 0; // pixel (0,0) transparent
        src[(w + 3) * 4 + 3] = 128; // pixel (3,1) half
        let d = convert(&src, w, h, PixelFormat::Uyva);
        assert_eq!(d.len(), w * h * 3);
        let alpha = &d[w * h * 2..];
        assert_eq!(alpha, &[0, 255, 255, 255, 255, 255, 255, 128]);
        // Straight alpha: the colour of a semi-transparent white pixel stays white.
        assert_eq!(d[w * 2 + 3], 235);
    }

    #[test]
    fn chroma_ignores_the_colour_of_transparent_neighbours() {
        // Opaque red next to a fully transparent green pixel: chroma must be pure red.
        let src = [255, 0, 0, 255, 0, 255, 0, 0];
        let d = convert(&src, 2, 1, PixelFormat::Uyva);
        assert!(
            d[0].abs_diff(102) <= 1 && d[2].abs_diff(240) <= 1,
            "{:?}",
            &d[..4]
        );
        // Without weighting this would be the mean of red and green: Cb≈72, Cr≈133.
    }

    #[test]
    fn fully_transparent_pairs_use_the_plain_mean() {
        let src = [255, 255, 255, 0, 255, 255, 255, 0];
        let d = convert(&src, 2, 1, PixelFormat::Uyva);
        assert_eq!(&d[..4], &[128, 235, 128, 235]);
        assert_eq!(&d[4..], &[0, 0]);
    }

    #[test]
    fn uyvy_composites_over_black() {
        let src = solid(2, 1, [255, 255, 255, 0]);
        assert_eq!(
            convert(&src, 2, 1, PixelFormat::Uyvy),
            vec![128, 16, 128, 16]
        );
        let src = solid(2, 1, [255, 255, 255, 128]);
        let d = convert(&src, 2, 1, PixelFormat::Uyvy);
        // 50 % white over black ≈ grey 128 → Y = 16 + 219 * 128/255 ≈ 126.
        assert!(d[1].abs_diff(126) <= 1, "{d:?}");
    }

    #[test]
    fn partial_rows_leave_other_rows_untouched() {
        let (w, h) = (2, 3);
        let src = solid(w, h, [0, 0, 0, 255]);
        let mut dst = vec![7u8; PixelFormat::Uyva.frame_bytes(w, h)];
        convert_rows(&src, w, h, 1..2, PixelFormat::Uyva, &mut dst);
        assert_eq!(&dst[0..4], &[7, 7, 7, 7]);
        assert_eq!(&dst[4..8], &[128, 16, 128, 16]);
        assert_eq!(&dst[8..12], &[7, 7, 7, 7]);
        assert_eq!(&dst[12..], &[7, 7, 255, 255, 7, 7]);
    }

    #[test]
    fn exhaustive_grey_ramp_is_monotonic_and_in_range() {
        let mut src = Vec::new();
        for v in 0..=255u8 {
            src.extend_from_slice(&[v, v, v, 255, v, v, v, 255]);
        }
        let d = convert(&src, 512, 1, PixelFormat::Uyva);
        let mut prev = 0;
        for pair in d[..1024].chunks_exact(4) {
            assert_eq!(pair[0], 128);
            assert_eq!(pair[2], 128);
            assert!(pair[1] >= prev && (16..=235).contains(&pair[1]));
            prev = pair[1];
        }
    }
}
