// SPDX-License-Identifier: GPL-3.0-only
//! `pfc-engine` — the PfC render engine.
//!
//! * `run`: the engine proper. Receives `engine/v1` messages on stdin, turns scenes into pixels
//!   for screen windows, NDI rings and a preview ring, reports on stdout.
//! * `render`: one scene to one PNG (golden frames, manual checks).
//! * `test-pattern`: spike S1, a paced test pattern into one ring.

mod engine;
mod render_cmd;
mod run;
mod testpattern;

use anyhow::Result;
use clap::{Parser, Subcommand, ValueEnum};
use std::path::PathBuf;

#[derive(Parser)]
#[command(name = "pfc-engine", version = engine::VERSION, about = "PfC render engine")]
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

#[derive(Clone, Copy, ValueEnum)]
enum ProfileArg {
    Audience,
    Stream,
    Stage,
}

#[derive(Subcommand)]
enum Command {
    /// Run the engine: engine/v1 frames on stdin, replies on stdout, logs on stderr.
    Run,
    /// Render one scene (proto3 JSON) to a PNG with the bundled font.
    Render {
        /// Scene file: JSON of a `Scene` (or of a `SetScene`).
        #[arg(long)]
        scene: PathBuf,
        #[arg(long, value_enum, default_value_t = ProfileArg::Audience)]
        profile: ProfileArg,
        /// Output size, e.g. 1920x1080.
        #[arg(long, default_value = "1920x1080")]
        size: String,
        #[arg(long)]
        out: PathBuf,
        /// Also load the system fonts (default: bundled font only, deterministic).
        #[arg(long)]
        system_fonts: bool,
        /// Wall clock for the stage clock/timer, ms since the Unix epoch.
        #[arg(long, default_value_t = 0)]
        now_ms: i64,
        /// Local time zone offset for the stage clock, minutes east of UTC.
        #[arg(long, default_value_t = 0, allow_hyphen_values = true)]
        utc_offset_min: i32,
    },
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
        Command::Run => engine::run_engine(std::io::stdin(), std::io::stdout()),
        Command::Render {
            scene,
            profile,
            size,
            out,
            system_fonts,
            now_ms,
            utc_offset_min,
        } => {
            let (width, height) = render_cmd::parse_size(&size)?;
            render_cmd::run(&render_cmd::Options {
                scene,
                profile: match profile {
                    ProfileArg::Audience => pfc_render::Profile::Audience,
                    ProfileArg::Stream => pfc_render::Profile::Stream,
                    ProfileArg::Stage => pfc_render::Profile::Stage,
                },
                width,
                height,
                out,
                system_fonts,
                now_ms,
                utc_offset_min,
            })
        }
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
