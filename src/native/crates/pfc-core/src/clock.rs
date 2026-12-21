// SPDX-License-Identifier: GPL-3.0-only
//! Clocks in 100 ns ticks since the Unix epoch (UTC), the unit of NDI timecodes.

use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

/// 100 ns units.
pub type Ticks = u64;

pub const TICKS_PER_SECOND: u64 = 10_000_000;

pub fn ticks_to_duration(t: Ticks) -> Duration {
    Duration::from_nanos(t.saturating_mul(100))
}

pub fn duration_to_ticks(d: Duration) -> Ticks {
    (d.as_nanos() / 100) as Ticks
}

/// A source of time and a way to wait. Implemented by the real clock and by test fakes.
pub trait Clock {
    /// Current time in ticks since the Unix epoch.
    fn now(&self) -> Ticks;
    /// Blocks until `now() >= deadline` (as precisely as the platform allows).
    fn wait_until(&self, deadline: Ticks);
}

/// UTC anchored once to a monotonic clock: it never jumps when NTP adjusts the system
/// time, and two processes on the same PC agree to within the anchoring error
/// (micro- to milliseconds), which is enough to share the frame grid.
#[derive(Debug, Clone)]
pub struct MonotonicUtcClock {
    anchor_instant: Instant,
    anchor_utc: Ticks,
    spin_margin: Duration,
}

impl MonotonicUtcClock {
    /// `spin_margin` is the part before a deadline that is busy-waited instead of slept,
    /// to absorb the sleep granularity of the OS.
    pub fn new(spin_margin: Duration) -> Self {
        let utc = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap_or(Duration::ZERO);
        Self {
            anchor_instant: Instant::now(),
            anchor_utc: duration_to_ticks(utc),
            spin_margin,
        }
    }
}

impl Default for MonotonicUtcClock {
    fn default() -> Self {
        Self::new(Duration::from_micros(1500))
    }
}

impl Clock for MonotonicUtcClock {
    fn now(&self) -> Ticks {
        self.anchor_utc + duration_to_ticks(self.anchor_instant.elapsed())
    }

    fn wait_until(&self, deadline: Ticks) {
        loop {
            let now = self.now();
            if now >= deadline {
                return;
            }
            let remaining = ticks_to_duration(deadline - now);
            if remaining > self.spin_margin {
                // Rust's std uses a high-resolution waitable timer on Windows 10 1803+.
                std::thread::sleep(remaining - self.spin_margin);
            } else {
                std::hint::spin_loop();
                std::thread::yield_now();
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn monotonic_utc_is_close_to_system_time_and_monotonic() {
        let c = MonotonicUtcClock::default();
        let sys = duration_to_ticks(SystemTime::now().duration_since(UNIX_EPOCH).unwrap());
        let a = c.now();
        assert!(a.abs_diff(sys) < TICKS_PER_SECOND);
        let b = c.now();
        assert!(b >= a);
    }

    #[test]
    fn wait_until_does_not_return_early() {
        let c = MonotonicUtcClock::default();
        let deadline = c.now() + 20_000; // 2 ms
        c.wait_until(deadline);
        assert!(c.now() >= deadline);
    }
}
