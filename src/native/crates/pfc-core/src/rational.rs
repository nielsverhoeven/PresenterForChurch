// SPDX-License-Identifier: GPL-3.0-only
//! Rational frame rates and the frame grid of `schema/shm/v1.md` §5.
//!
//! Frame `n` has its deadline at `t(n) = n * den * 10^7 / num` ticks (100 ns). All
//! arithmetic is integer (u128 intermediates), so there is no accumulated drift, also
//! not for 60000/1001.

use crate::clock::{Ticks, TICKS_PER_SECOND};
use std::fmt;
use std::str::FromStr;

/// A frame rate `num / den` frames per second, e.g. 60/1 or 60000/1001.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct FrameRate {
    num: u32,
    den: u32,
}

impl FrameRate {
    /// Creates a frame rate. Returns `None` for zero values or rates above 1000 fps.
    pub fn new(num: u32, den: u32) -> Option<Self> {
        if num == 0 || den == 0 || u64::from(num) > 1000 * u64::from(den) {
            return None;
        }
        Some(Self { num, den })
    }

    pub fn num(self) -> u32 {
        self.num
    }

    pub fn den(self) -> u32 {
        self.den
    }

    /// Start time of frame `n` on the grid, in ticks.
    pub fn time_of(self, n: u64) -> Ticks {
        let t = u128::from(n) * u128::from(self.den) * u128::from(TICKS_PER_SECOND)
            / u128::from(self.num);
        t as Ticks
    }

    /// Index of the frame whose interval contains `t`: the largest `n` with
    /// `time_of(n) <= t`. Exact inverse of [`Self::time_of`], despite its rounding.
    pub fn index_at(self, t: Ticks) -> u64 {
        // time_of(n) <= t  <=>  n * K < (t + 1) * num, with K = den * 10^7.
        let k = u128::from(self.den) * u128::from(TICKS_PER_SECOND);
        let n = ((u128::from(t) + 1) * u128::from(self.num) - 1) / k;
        n as u64
    }

    /// Nominal frame period in ticks (rounded down; use [`Self::time_of`] for deadlines).
    pub fn period(self) -> Ticks {
        (u128::from(self.den) * u128::from(TICKS_PER_SECOND) / u128::from(self.num)) as Ticks
    }

    pub fn as_f64(self) -> f64 {
        f64::from(self.num) / f64::from(self.den)
    }
}

impl fmt::Display for FrameRate {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{}/{}", self.num, self.den)
    }
}

impl FromStr for FrameRate {
    type Err = String;

    /// Parses `60`, `60/1`, `60000/1001`, and the shorthands `59.94`, `29.97`, `23.976`.
    fn from_str(s: &str) -> Result<Self, Self::Err> {
        let s = s.trim();
        let (num, den) = match s {
            "59.94" => (60000, 1001),
            "29.97" => (30000, 1001),
            "23.976" | "23.98" => (24000, 1001),
            _ => match s.split_once('/') {
                Some((n, d)) => (
                    n.trim()
                        .parse()
                        .map_err(|_| format!("bad numerator in '{s}'"))?,
                    d.trim()
                        .parse()
                        .map_err(|_| format!("bad denominator in '{s}'"))?,
                ),
                None => (s.parse().map_err(|_| format!("bad frame rate '{s}'"))?, 1),
            },
        };
        FrameRate::new(num, den).ok_or_else(|| format!("frame rate '{s}' out of range"))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn integer_rates_are_exact() {
        let r = FrameRate::new(60, 1).unwrap();
        assert_eq!(r.time_of(0), 0);
        assert_eq!(r.time_of(60), TICKS_PER_SECOND);
        assert_eq!(r.period(), 166_666);
        assert_eq!(r.index_at(TICKS_PER_SECOND), 60);
        assert_eq!(r.index_at(TICKS_PER_SECOND - 1), 59);
    }

    #[test]
    fn ntsc_rate_has_no_drift_after_one_day() {
        let r: FrameRate = "59.94".parse().unwrap();
        // 60000/1001 fps: exactly 60000 frames take 1001 s.
        assert_eq!(r.time_of(60_000), 1001 * TICKS_PER_SECOND);
        let day_frames = 60_000 * 86; // 86 * 1001 s ≈ 23.9 h
        assert_eq!(r.time_of(day_frames), 86 * 1001 * TICKS_PER_SECOND);
    }

    #[test]
    fn index_and_time_round_trip_on_realistic_utc_values() {
        // 2026 in ticks since 1970: ~1.8e16. u128 intermediates must not overflow.
        let now: Ticks = 17_980_000_000_000_000;
        for r in ["60/1", "50", "30", "60000/1001", "25/1"] {
            let r: FrameRate = r.parse().unwrap();
            let n = r.index_at(now);
            assert!(r.time_of(n) <= now, "{r}");
            assert!(r.time_of(n + 1) > now, "{r}");
            assert_eq!(r.index_at(r.time_of(n)), n, "{r}");
        }
    }

    #[test]
    fn index_at_is_the_exact_inverse_of_time_of() {
        for r in [
            "60",
            "30",
            "50",
            "25",
            "60000/1001",
            "30000/1001",
            "24000/1001",
        ] {
            let r: FrameRate = r.parse().unwrap();
            for n in (0..2_000u64).chain(105_999_999_000..106_000_001_000) {
                let t = r.time_of(n);
                assert_eq!(r.index_at(t), n, "{r} n={n}");
                assert_eq!(
                    r.index_at(t.saturating_sub(1)),
                    n.saturating_sub(1),
                    "{r} n={n}"
                );
            }
        }
    }

    #[test]
    fn parsing() {
        assert_eq!(
            "60000/1001".parse::<FrameRate>().unwrap(),
            FrameRate::new(60000, 1001).unwrap()
        );
        assert_eq!(
            "30".parse::<FrameRate>().unwrap(),
            FrameRate::new(30, 1).unwrap()
        );
        assert!("0/1".parse::<FrameRate>().is_err());
        assert!("abc".parse::<FrameRate>().is_err());
        assert!("5000".parse::<FrameRate>().is_err());
    }
}
