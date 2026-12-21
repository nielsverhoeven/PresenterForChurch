// SPDX-License-Identifier: GPL-3.0-only
//! Deadline-based pacing on the rational frame grid.
//!
//! The pacer never sleeps "for the rest of the tick": it waits for the absolute deadline
//! `t(n)` of the next grid frame. Work that runs long therefore never shifts later
//! frames; when a whole period is missed, the pacer jumps to the current grid frame and
//! reports the skipped frames instead of bunching them up.

use crate::clock::{Clock, Ticks};
use crate::rational::FrameRate;

/// One paced frame.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Tick {
    /// Frame index on the grid (also the basis of the timecode).
    pub index: u64,
    /// Grid time of this frame, in ticks. This is the NDI timecode.
    pub deadline: Ticks,
    /// How late the pacer woke up after the deadline, in ticks.
    pub lateness: Ticks,
    /// Grid frames skipped just before this one because the caller was too slow.
    pub skipped: u64,
}

/// Summary of lateness over a window of ticks.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct PacerStats {
    pub frames: u64,
    pub skipped: u64,
    pub lateness_p50_us: f64,
    pub lateness_p99_us: f64,
    pub lateness_max_us: f64,
}

pub struct Pacer<C: Clock> {
    clock: C,
    rate: FrameRate,
    next_index: u64,
    window: Vec<Ticks>,
    window_skipped: u64,
}

impl<C: Clock> Pacer<C> {
    /// Starts at the first grid frame after `clock.now()`.
    pub fn new(clock: C, rate: FrameRate) -> Self {
        let next_index = rate.index_at(clock.now()) + 1;
        Self {
            clock,
            rate,
            next_index,
            window: Vec::with_capacity(1024),
            window_skipped: 0,
        }
    }

    pub fn rate(&self) -> FrameRate {
        self.rate
    }

    pub fn clock(&self) -> &C {
        &self.clock
    }

    /// Grid time of the frame `next_tick` will return (unless the caller is already late).
    pub fn next_deadline(&self) -> Ticks {
        self.rate.time_of(self.next_index)
    }

    /// Waits for the next deadline and returns the frame to produce.
    pub fn next_tick(&mut self) -> Tick {
        let deadline = self.rate.time_of(self.next_index);
        self.clock.wait_until(deadline);
        let now = self.clock.now();
        let current = self.rate.index_at(now);
        let (index, skipped) = if current > self.next_index {
            (current, current - self.next_index)
        } else {
            (self.next_index, 0)
        };
        let deadline = self.rate.time_of(index);
        let lateness = now.saturating_sub(deadline);
        self.next_index = index + 1;
        self.window.push(lateness);
        self.window_skipped += skipped;
        Tick {
            index,
            deadline,
            lateness,
            skipped,
        }
    }

    /// Returns the statistics since the last call and starts a new window.
    pub fn take_stats(&mut self) -> PacerStats {
        let mut w = std::mem::take(&mut self.window);
        let skipped = std::mem::take(&mut self.window_skipped);
        if w.is_empty() {
            return PacerStats {
                skipped,
                ..PacerStats::default()
            };
        }
        w.sort_unstable();
        let pct = |p: f64| {
            let i = ((w.len() as f64 - 1.0) * p).round() as usize;
            w[i] as f64 / 10.0
        };
        let stats = PacerStats {
            frames: w.len() as u64,
            skipped,
            lateness_p50_us: pct(0.50),
            lateness_p99_us: pct(0.99),
            lateness_max_us: *w.last().unwrap_or(&0) as f64 / 10.0,
        };
        w.clear();
        self.window = w;
        stats
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::Cell;
    use std::rc::Rc;

    /// Virtual clock: `wait_until` jumps to the deadline plus a fixed wake-up delay;
    /// `work` advances the time as if the caller rendered.
    #[derive(Clone)]
    struct FakeClock {
        now: Rc<Cell<Ticks>>,
        wake_delay: Ticks,
    }

    impl FakeClock {
        fn new(start: Ticks, wake_delay: Ticks) -> Self {
            Self {
                now: Rc::new(Cell::new(start)),
                wake_delay,
            }
        }
        fn work(&self, t: Ticks) {
            self.now.set(self.now.get() + t);
        }
    }

    impl Clock for FakeClock {
        fn now(&self) -> Ticks {
            self.now.get()
        }
        fn wait_until(&self, deadline: Ticks) {
            if self.now.get() < deadline {
                self.now.set(deadline + self.wake_delay);
            }
        }
    }

    fn rate(s: &str) -> FrameRate {
        s.parse().unwrap()
    }

    #[test]
    fn ticks_land_on_the_grid_without_drift() {
        let clock = FakeClock::new(17_980_000_000_000_123, 50);
        let r = rate("60000/1001");
        let mut p = Pacer::new(clock.clone(), r);
        let first = p.next_tick();
        for i in 1..10_000u64 {
            clock.work(40_000); // 4 ms of work per frame
            let t = p.next_tick();
            assert_eq!(t.index, first.index + i);
            assert_eq!(t.deadline, r.time_of(t.index));
            assert_eq!(t.lateness, 50);
            assert_eq!(t.skipped, 0);
        }
    }

    #[test]
    fn long_work_skips_frames_and_does_not_bunch_up() {
        let clock = FakeClock::new(0, 0);
        let r = rate("60");
        let mut p = Pacer::new(clock.clone(), r);
        let a = p.next_tick();
        clock.work(r.period() * 3 + 10); // a hitch of just over 3 periods
        let b = p.next_tick();
        assert_eq!(b.index, a.index + 3);
        assert_eq!(b.skipped, 2);
        // Back on the grid right after.
        let c = p.next_tick();
        assert_eq!(c.index, b.index + 1);
        assert_eq!(c.skipped, 0);
        assert_eq!(c.lateness, 0);
        let s = p.take_stats();
        assert_eq!(s.frames, 3);
        assert_eq!(s.skipped, 2);
    }

    #[test]
    fn work_shorter_than_a_period_never_skips() {
        let clock = FakeClock::new(5, 0);
        let r = rate("30");
        let mut p = Pacer::new(clock.clone(), r);
        for _ in 0..1000 {
            let t = p.next_tick();
            assert_eq!(t.skipped, 0);
            clock.work(r.period() - 1);
        }
    }

    #[test]
    fn stats_percentiles() {
        let clock = FakeClock::new(0, 20); // 2 µs
        let mut p = Pacer::new(clock, rate("60"));
        for _ in 0..100 {
            p.next_tick();
        }
        let s = p.take_stats();
        assert_eq!(s.frames, 100);
        assert!((s.lateness_p99_us - 2.0).abs() < 1e-9);
        assert_eq!(p.take_stats().frames, 0);
    }
}
