// SPDX-License-Identifier: GPL-3.0-only
//! `pfc-engine` — spike S1: paces a test frame on the rational grid, converts it to
//! UYVY/UYVA and publishes it in the shared-memory ring of `schema/shm/v1.md`, where
//! `Pfc.NdiGateway` picks it up. The real engine (B04) replaces the test frame by the
//! wgpu compositor and the CPU conversion by the compute shader; ring, pacing and
//! timecodes stay as they are here.

mod run;
mod testpattern;

use anyhow::Result;
use clap::{Parser, Subcommand, ValueEnum};
use std::path::PathBuf;

#[derive(Parser)]
#[command(
    name = "pfc-engine",
    version,
    about = "PfC engine (spike S1: NDI test pattern)"
)]
struct Cli {
    #[command(subcommand)]
    command: Command,
}

#[derive(Clone, Copy, ValueEnum)]
enum Format {
    /// 4:2:2 without alpha (composited over black).
    Uyvy,
    /// 4:2:2 with a straight alpha plane.
    Uyva,
}

#[derive(Subcommand)]
enum Command {
    /// Publish the test pattern into a ring until stopped.
    TestPattern {
        /// Path of the ring file (created if missing). Use the same path for the gateway.
        #[arg(long)]
        ring: PathBuf,
        #[arg(long, default_value_t = 1920)]
        width: u32,
        #[arg(long, default_value_t = 1080)]
        height: u32,
        /// Rational frame rate: 60, 30, 50, 60000/1001, 59.94 …
        #[arg(long, default_value = "60")]
        fps: pfc_core::FrameRate,
        #[arg(long, value_enum, default_value_t = Format::Uyva)]
        format: Format,
        #[arg(long, default_value_t = 3)]
        slots: u32,
        /// Stop after this many seconds (0 = run until Ctrl+C).
        #[arg(long, default_value_t = 0)]
        seconds: u64,
        /// Seconds between statistics lines on stderr.
        #[arg(long, default_value_t = 5)]
        stats_interval: u64,
        /// Skip conversion while the gateway reports zero receivers (B05 AC5).
        #[arg(long)]
        only_with_receivers: bool,
    },
}

fn main() -> Result<()> {
    let cli = Cli::parse();
    match cli.command {
        Command::TestPattern {
            ring,
            width,
            height,
            fps,
            format,
            slots,
            seconds,
            stats_interval,
            only_with_receivers,
        } => {
            let format = match format {
                Format::Uyvy => pfc_core::color::PixelFormat::Uyvy,
                Format::Uyva => pfc_core::color::PixelFormat::Uyva,
            };
            let opts = run::Options {
                ring,
                width,
                height,
                fps,
                format,
                slots,
                duration: (seconds > 0).then(|| std::time::Duration::from_secs(seconds)),
                stats_interval: std::time::Duration::from_secs(stats_interval.max(1)),
                only_with_receivers,
            };
            let clock = pfc_core::MonotonicUtcClock::default();
            let summary = run::run(&opts, clock, &mut |line| eprintln!("{line}"))?;
            eprintln!("{summary}");
            Ok(())
        }
    }
}
