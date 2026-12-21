// SPDX-License-Identifier: GPL-3.0-only
//! Stage layouts (Stage profile): current and next text, item title, clock, timer, message.
//!
//! Layout 0: header row, current text large, next text smaller and dimmed below it.
//! Layout 1: header row, current text as large as possible, next text as one small line.
//! Layout 2: clock and timer large, current text small below them.

use crate::cpu::{fill_rect, rgb, CpuCompositor};
use crate::geom::IRect;
use crate::RenderCtx;
use pfc_ipc::v1 as pb;
use pfc_ipc::v1::{HAlign, VAlign};
use tiny_skia::{Color, Pixmap};

const DIM: (u8, u8, u8) = (140, 140, 140);
const TITLE: (u8, u8, u8) = (170, 170, 170);

#[allow(clippy::too_many_arguments)]
fn style(
    size: f32,
    color: (u8, u8, u8),
    bold: bool,
    h: HAlign,
    v: VAlign,
    margin_x: f32,
    margin_y: f32,
) -> pb::TextStyle {
    pb::TextStyle {
        size,
        color: rgb(color.0, color.1, color.2),
        bold,
        halign: h as i32,
        valign: v as i32,
        margin_x,
        margin_y,
        auto_shrink: true,
        ..Default::default()
    }
}

/// `HH:MM:SS` of the local time.
pub(crate) fn format_clock(wall_unix_ms: i64, utc_offset_min: i32) -> String {
    let secs = (wall_unix_ms.div_euclid(1000) + i64::from(utc_offset_min) * 60).rem_euclid(86_400);
    format!(
        "{:02}:{:02}:{:02}",
        secs / 3600,
        (secs / 60) % 60,
        secs % 60
    )
}

/// Countdown text and colour: `MM:SS` (or `H:MM:SS`) until the target, `-MM:SS` in red after it.
pub(crate) fn format_timer(end_unix_ms: i64, wall_unix_ms: i64) -> (String, (u8, u8, u8)) {
    let remaining = end_unix_ms - wall_unix_ms;
    let (secs, over) = if remaining >= 0 {
        ((remaining + 999) / 1000, false)
    } else {
        ((-remaining) / 1000, true)
    };
    let body = if secs >= 3600 {
        format!("{}:{:02}:{:02}", secs / 3600, (secs / 60) % 60, secs % 60)
    } else {
        format!("{:02}:{:02}", secs / 60, secs % 60)
    };
    if over {
        (format!("-{body}"), (255, 70, 70))
    } else if secs < 60 {
        (body, (255, 200, 0))
    } else {
        (body, (120, 230, 120))
    }
}

impl CpuCompositor {
    fn stage_text(&self, pm: &mut Pixmap, text: &str, st: &pb::TextStyle, area: IRect) {
        if let Some(t) = self.text_block(text, st, area) {
            t.draw(pm, 1.0);
        }
    }

    pub(crate) fn draw_stage(&self, pm: &mut Pixmap, s: &pb::StageContent, ctx: &RenderCtx) {
        let (w, h) = (self.w, self.h);
        let r = |x, y, ww, hh| IRect::frac(w, h, x, y, ww, hh);
        let clock = s
            .show_clock
            .then(|| format_clock(ctx.wall_unix_ms, ctx.utc_offset_min));
        let timer =
            (s.timer_end_unix_ms != 0).then(|| format_timer(s.timer_end_unix_ms, ctx.wall_unix_ms));

        match s.layout {
            2 => {
                self.stage_text(
                    pm,
                    &s.item_title,
                    &style(0.035, TITLE, false, HAlign::HLeft, VAlign::VTop, 0.03, 0.02),
                    r(0.0, 0.0, 1.0, 0.08),
                );
                if let Some(c) = &clock {
                    self.stage_text(
                        pm,
                        c,
                        &style(
                            0.22,
                            (255, 255, 255),
                            true,
                            HAlign::HCenter,
                            VAlign::VMiddle,
                            0.03,
                            0.0,
                        ),
                        r(0.0, 0.06, 1.0, 0.38),
                    );
                }
                if let Some((t, col)) = &timer {
                    self.stage_text(
                        pm,
                        t,
                        &style(
                            0.16,
                            *col,
                            true,
                            HAlign::HCenter,
                            VAlign::VMiddle,
                            0.03,
                            0.0,
                        ),
                        r(0.0, 0.42, 1.0, 0.30),
                    );
                }
                self.stage_text(
                    pm,
                    &s.current_text,
                    &style(
                        0.05,
                        (255, 255, 255),
                        false,
                        HAlign::HCenter,
                        VAlign::VMiddle,
                        0.04,
                        0.01,
                    ),
                    r(0.0, 0.72, 1.0, 0.24),
                );
            }
            layout => {
                self.stage_text(
                    pm,
                    &s.item_title,
                    &style(0.04, TITLE, false, HAlign::HLeft, VAlign::VTop, 0.03, 0.025),
                    r(0.0, 0.0, 0.52, 0.12),
                );
                if let Some((t, col)) = &timer {
                    self.stage_text(
                        pm,
                        t,
                        &style(0.05, *col, true, HAlign::HRight, VAlign::VTop, 0.01, 0.025),
                        r(0.52, 0.0, 0.26, 0.12),
                    );
                }
                if let Some(c) = &clock {
                    self.stage_text(
                        pm,
                        c,
                        &style(
                            0.05,
                            (255, 255, 255),
                            false,
                            HAlign::HRight,
                            VAlign::VTop,
                            0.03,
                            0.025,
                        ),
                        r(0.78, 0.0, 0.22, 0.12),
                    );
                }
                if layout == 1 {
                    self.stage_text(
                        pm,
                        &s.current_text,
                        &style(
                            0.12,
                            (255, 255, 255),
                            true,
                            HAlign::HCenter,
                            VAlign::VMiddle,
                            0.04,
                            0.01,
                        ),
                        r(0.0, 0.12, 1.0, 0.74),
                    );
                    self.stage_text(
                        pm,
                        &s.next_text,
                        &style(
                            0.035,
                            DIM,
                            false,
                            HAlign::HLeft,
                            VAlign::VBottom,
                            0.03,
                            0.02,
                        ),
                        r(0.0, 0.86, 1.0, 0.14),
                    );
                } else {
                    self.stage_text(
                        pm,
                        &s.current_text,
                        &style(
                            0.09,
                            (255, 255, 255),
                            true,
                            HAlign::HCenter,
                            VAlign::VMiddle,
                            0.04,
                            0.01,
                        ),
                        r(0.0, 0.12, 1.0, 0.58),
                    );
                    self.stage_text(
                        pm,
                        &s.next_text,
                        &style(0.05, DIM, false, HAlign::HCenter, VAlign::VTop, 0.04, 0.01),
                        r(0.0, 0.70, 1.0, 0.20),
                    );
                }
            }
        }

        if !s.stage_message.trim().is_empty() {
            let band = r(0.0, 0.88, 1.0, 0.12);
            fill_rect(pm, band, Color::from_rgba8(190, 25, 25, 255));
            self.stage_text(
                pm,
                &s.stage_message,
                &style(
                    0.06,
                    (255, 255, 255),
                    true,
                    HAlign::HCenter,
                    VAlign::VMiddle,
                    0.03,
                    0.01,
                ),
                band,
            );
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn clock_uses_the_offset_and_wraps() {
        // 1970-01-01 23:59:59 UTC + 2 h -> 01:59:59
        assert_eq!(format_clock(86_399_000, 120), "01:59:59");
        assert_eq!(format_clock(0, 0), "00:00:00");
        assert_eq!(format_clock(0, -60), "23:00:00");
    }

    #[test]
    fn timer_counts_down_then_up() {
        assert_eq!(format_timer(10_000, 0).0, "00:10");
        assert_eq!(
            format_timer(10_001, 0).0,
            "00:11",
            "rounds up while counting down"
        );
        assert_eq!(format_timer(0, 0).0, "00:00");
        assert_eq!(
            format_timer(0, 5_000),
            ("-00:05".to_string(), (255, 70, 70))
        );
        assert_eq!(format_timer(3_600_000, 0).0, "1:00:00");
        assert_eq!(format_timer(125_000, 0).1, (120, 230, 120));
        assert_eq!(format_timer(30_000, 0).1, (255, 200, 0));
    }
}
