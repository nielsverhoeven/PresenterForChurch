// SPDX-License-Identifier: GPL-3.0-only
//! Core building blocks of the PfC engine that do not touch the GPU or the OS:
//! rational frame rates and the frame grid ([`rational`]), clocks ([`clock`]),
//! deadline-based pacing ([`pacer`]) and the CPU reference of the RGBA → UYVY/UYVA
//! conversion ([`color`]).

pub mod clock;
pub mod color;
pub mod pacer;
pub mod rational;

pub use clock::{Clock, MonotonicUtcClock, Ticks, TICKS_PER_SECOND};
pub use pacer::{Pacer, PacerStats, Tick};
pub use rational::FrameRate;
