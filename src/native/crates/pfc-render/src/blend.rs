// SPDX-License-Identifier: GPL-3.0-only
//! Cross-fade of two premultiplied RGBA frames.

/// `out = from * (1 - t) + to * t`, with `t256` in `0..=256`. Premultiplied data blends
/// linearly in all four channels, so this also fades transparent (Stream) frames correctly.
pub fn lerp_frames(from: &[u8], to: &[u8], out: &mut [u8], t256: u32) {
    debug_assert!(from.len() == to.len() && to.len() == out.len());
    let t = t256.min(256) as u16;
    let inv = 256 - t;
    for ((o, &a), &b) in out.iter_mut().zip(from).zip(to) {
        // Max 255 * 256 = 65280: fits u16, so this vectorises well.
        *o = ((u16::from(a) * inv + u16::from(b) * t + 128) >> 8).min(255) as u8;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn endpoints_and_midpoint() {
        let a = [0u8, 100, 255, 255];
        let b = [200u8, 0, 255, 0];
        let mut o = [0u8; 4];
        lerp_frames(&a, &b, &mut o, 0);
        assert_eq!(o, a);
        lerp_frames(&a, &b, &mut o, 256);
        assert_eq!(o, b);
        lerp_frames(&a, &b, &mut o, 128);
        assert_eq!(o, [100, 50, 255, 128]);
    }
}
