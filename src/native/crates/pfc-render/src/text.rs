// SPDX-License-Identifier: GPL-3.0-only
//! Text layout (cosmic-text) and rasterisation (tiny-skia paths) with a raster cache.
//!
//! A request is "this text, in this style, inside this box of the output". The result is a
//! premultiplied bitmap containing fill, outline and shadow, plus the position of the text
//! block, so that callers can place bands or stack further text. Results are cached by
//! (text, style, box, output size): the same slide on several outputs of the same size is
//! rasterised once.

use crate::fonts::{build_font_system, BUNDLED_FAMILY};
use crate::geom::IRect;
use cosmic_text::fontdb::FaceInfo;
use cosmic_text::{
    Align, Attrs, Buffer, CacheKeyFlags, Family, FontSystem, Metrics, Shaping, Style, SwashCache,
    Weight, Wrap,
};
use pfc_ipc::v1 as pb;
use pfc_ipc::ProstMessage;
use std::collections::{HashMap, HashSet};
use std::sync::{Arc, Mutex};
use tiny_skia::{
    Color, FillRule, LineCap, LineJoin, Paint, PathBuilder, Pixmap, PixmapPaint, Stroke, Transform,
};

/// Default size of a line as a fraction of the output height.
pub const DEFAULT_SIZE: f32 = 0.07;
const DEFAULT_LINE_SPACING: f32 = 1.2;
/// Auto-shrink never goes below this fraction of the requested size.
const MIN_SHRINK: f32 = 0.25;
/// Raster cache budget.
const CACHE_BYTES: usize = 160 * 1024 * 1024;
const CACHE_ENTRIES: usize = 96;

/// A rasterised text block.
#[derive(Debug)]
pub struct TextBitmap {
    /// Premultiplied RGBA.
    pub pixmap: Pixmap,
    /// Position of the bitmap's top-left corner in output pixels (may be negative).
    pub x: i32,
    pub y: i32,
    /// The laid-out text block (without shadow/outline) in output pixels.
    pub block: IRect,
}

impl TextBitmap {
    /// Draws the bitmap onto `target`, with `opacity` 0..=1.
    pub fn draw(&self, target: &mut Pixmap, opacity: f32) {
        let paint = PixmapPaint {
            opacity,
            ..PixmapPaint::default()
        };
        target.draw_pixmap(
            self.x,
            self.y,
            self.pixmap.as_ref(),
            &paint,
            Transform::identity(),
            None,
        );
    }
}

#[derive(Clone, PartialEq, Eq, Hash)]
struct Key {
    text: String,
    style: Vec<u8>,
    area: IRect,
    out: (u32, u32),
}

struct Entry {
    bitmap: Option<Arc<TextBitmap>>,
    used: u64,
    bytes: usize,
}

/// Font system, glyph cache and text raster cache.
pub struct TextEngine {
    fs: FontSystem,
    swash: SwashCache,
    families: HashSet<String>,
    cache: HashMap<Key, Entry>,
    cache_bytes: usize,
    clock: u64,
    /// Set on the engine of the prewarm thread: rasterises with its own font system, but looks
    /// up and stores results in this shared engine's cache, holding its lock only briefly.
    upstream: Option<Arc<Mutex<TextEngine>>>,
    /// Number of cache misses (rasterisations) so far; for tests and statistics.
    pub misses: u64,
}

pub fn color_of(c: &Option<pb::Color>, default: [u8; 4]) -> Color {
    match c {
        Some(c) => Color::from_rgba8(
            c.r.min(255) as u8,
            c.g.min(255) as u8,
            c.b.min(255) as u8,
            c.a.map_or(255, |a| a.min(255) as u8),
        ),
        None => Color::from_rgba8(default[0], default[1], default[2], default[3]),
    }
}

impl TextEngine {
    pub fn new(system_fonts: bool) -> Self {
        let fs = build_font_system(system_fonts);
        let mut e = Self {
            fs,
            swash: SwashCache::new(),
            families: HashSet::new(),
            cache: HashMap::new(),
            cache_bytes: 0,
            clock: 0,
            upstream: None,
            misses: 0,
        };
        e.refresh_families();
        e
    }

    /// An engine for a background thread: it never rasterises under the lock of `upstream`.
    pub fn new_prewarm(system_fonts: bool, upstream: Arc<Mutex<TextEngine>>) -> Self {
        let mut e = Self::new(system_fonts);
        e.upstream = Some(upstream);
        e
    }

    fn lookup(&mut self, key: &Key) -> Option<Option<Arc<TextBitmap>>> {
        self.clock += 1;
        let clock = self.clock;
        self.cache.get_mut(key).map(|e| {
            e.used = clock;
            e.bitmap.clone()
        })
    }

    fn insert(&mut self, key: Key, bitmap: Option<Arc<TextBitmap>>) {
        let bytes = bitmap.as_ref().map_or(0, |b| b.pixmap.data().len());
        self.clock += 1;
        if let Some(old) = self.cache.insert(
            key,
            Entry {
                bitmap,
                used: self.clock,
                bytes,
            },
        ) {
            self.cache_bytes -= old.bytes;
        }
        self.cache_bytes += bytes;
        self.evict();
    }

    fn refresh_families(&mut self) {
        self.families = self
            .fs
            .db()
            .faces()
            .flat_map(|f| f.families.iter().map(|(n, _)| n.to_lowercase()))
            .collect();
    }

    /// Loads all fonts of a folder; returns how many faces were added.
    pub fn add_font_dir(&mut self, dir: &std::path::Path) -> usize {
        let before = self.fs.db().len();
        self.fs.db_mut().load_fonts_dir(dir);
        let added = self.fs.db().len() - before;
        if added > 0 {
            self.refresh_families();
            self.clear_cache();
        }
        added
    }

    /// Adds faces that were scanned elsewhere (system fonts, loaded in the background).
    pub fn add_faces(&mut self, faces: &[FaceInfo]) {
        for f in faces {
            self.fs.db_mut().push_face_info(f.clone());
        }
        if !faces.is_empty() {
            self.refresh_families();
            self.clear_cache();
        }
    }

    pub fn clear_cache(&mut self) {
        self.cache.clear();
        self.cache_bytes = 0;
    }

    /// Number of cached rasters.
    pub fn cached(&self) -> usize {
        self.cache.len()
    }

    fn family(&self, wanted: &str) -> String {
        if !wanted.is_empty() && self.families.contains(&wanted.to_lowercase()) {
            wanted.to_string()
        } else {
            BUNDLED_FAMILY.to_string()
        }
    }

    /// Lays out and rasterises `text` in `style` inside `area` (output pixels) of an output of
    /// size `out`. `None` when there is nothing visible (empty or blank text, empty box).
    pub fn render(
        &mut self,
        text: &str,
        style: &pb::TextStyle,
        area: IRect,
        out: (u32, u32),
    ) -> Option<Arc<TextBitmap>> {
        if text.trim().is_empty() || area.is_empty() {
            return None;
        }
        let key = Key {
            text: text.to_string(),
            style: style.encode_to_vec(),
            area,
            out,
        };
        if let Some(up) = self.upstream.clone() {
            // Prewarm path: the shared lock is held for a lookup and an insert only, never
            // while rasterising, so that a live SetScene is not delayed.
            let hit = up.lock().unwrap_or_else(|e| e.into_inner()).lookup(&key);
            if let Some(b) = hit {
                return b;
            }
            self.misses += 1;
            let bitmap = self.rasterise(text, style, area, out).map(Arc::new);
            up.lock()
                .unwrap_or_else(|e| e.into_inner())
                .insert(key, bitmap.clone());
            return bitmap;
        }
        if let Some(b) = self.lookup(&key) {
            return b;
        }
        self.misses += 1;
        let bitmap = self.rasterise(text, style, area, out).map(Arc::new);
        self.insert(key, bitmap.clone());
        bitmap
    }

    fn evict(&mut self) {
        while self.cache.len() > CACHE_ENTRIES || self.cache_bytes > CACHE_BYTES {
            // Never evict the entry just inserted (highest `used`).
            let Some(oldest) = self
                .cache
                .iter()
                .min_by_key(|(_, e)| e.used)
                .map(|(k, _)| k.clone())
            else {
                break;
            };
            if self.cache.len() == 1 {
                break;
            }
            if let Some(e) = self.cache.remove(&oldest) {
                self.cache_bytes -= e.bytes;
            }
        }
    }

    fn rasterise(
        &mut self,
        text: &str,
        style: &pb::TextStyle,
        area: IRect,
        out: (u32, u32),
    ) -> Option<TextBitmap> {
        let (out_w, out_h) = (out.0 as f32, out.1 as f32);
        let size = if style.size > 0.0 {
            style.size
        } else {
            DEFAULT_SIZE
        };
        let requested_px = (size * out_h).max(4.0);
        let spacing = if style.line_spacing > 0.0 {
            style.line_spacing
        } else {
            DEFAULT_LINE_SPACING
        };
        let mx = (style.margin_x * out_w).round();
        let my = (style.margin_y * out_h).round();
        let bx = area.x as f32 + mx;
        let by = area.y as f32 + my;
        let bw = area.w as f32 - 2.0 * mx;
        let bh = area.h as f32 - 2.0 * my;
        if bw < 4.0 || bh < 4.0 {
            return None;
        }

        let family = self.family(&style.font_family);
        let attrs = Attrs::new()
            .family(Family::Name(&family))
            .weight(if style.bold {
                Weight::BOLD
            } else {
                Weight::NORMAL
            })
            .style(if style.italic {
                Style::Italic
            } else {
                Style::Normal
            })
            .cache_key_flags(CacheKeyFlags::DISABLE_HINTING);
        let align = match pb::HAlign::try_from(style.halign).unwrap_or(pb::HAlign::HCenter) {
            pb::HAlign::HCenter => Align::Center,
            pb::HAlign::HLeft => Align::Left,
            pb::HAlign::HRight => Align::Right,
        };
        // Empty lines keep their height: give them a space to lay out.
        let prepared: String = text
            .replace("\r\n", "\n")
            .split('\n')
            .map(|l| if l.is_empty() { " " } else { l })
            .collect::<Vec<_>>()
            .join("\n");

        let mut font_px = requested_px;
        let mut buffer = Buffer::new_empty(Metrics::new(font_px, font_px * spacing));
        buffer.set_wrap(Wrap::WordOrGlyph);
        let (mut lines, mut total_h);
        let mut attempts = 0;
        loop {
            buffer.set_metrics(Metrics::new(font_px, font_px * spacing));
            buffer.set_size(Some(bw), None);
            buffer.set_text(&prepared, &attrs, Shaping::Advanced, Some(align));
            buffer.shape_until_scroll(&mut self.fs, false);
            lines = buffer.layout_runs().count();
            total_h = lines as f32 * font_px * spacing;
            attempts += 1;
            if !style.auto_shrink || total_h <= bh || attempts >= 14 {
                break;
            }
            let next = font_px * (bh / total_h).sqrt().clamp(0.5, 0.96);
            if next < requested_px * MIN_SHRINK {
                font_px = requested_px * MIN_SHRINK;
                buffer.set_metrics(Metrics::new(font_px, font_px * spacing));
                buffer.set_size(Some(bw), None);
                buffer.set_text(&prepared, &attrs, Shaping::Advanced, Some(align));
                buffer.shape_until_scroll(&mut self.fs, false);
                lines = buffer.layout_runs().count();
                total_h = lines as f32 * font_px * spacing;
                break;
            }
            font_px = next;
        }

        let valign = pb::VAlign::try_from(style.valign).unwrap_or(pb::VAlign::VMiddle);
        let y0 = match valign {
            pb::VAlign::VTop => by,
            pb::VAlign::VMiddle => by + (bh - total_h) / 2.0,
            pb::VAlign::VBottom => by + bh - total_h,
        };

        // Collect the outlines of all glyphs into one path.
        let mut pb_path = PathBuilder::new();
        let mut max_w = 0.0f32;
        let mut min_x = f32::MAX;
        for run in buffer.layout_runs() {
            max_w = max_w.max(run.line_w);
            for g in run.glyphs.iter() {
                let phys = g.physical((0.0, 0.0), 1.0);
                let ox = bx + phys.x as f32;
                let oy = y0 + run.line_y + phys.y as f32;
                min_x = min_x.min(ox);
                if let Some(cmds) = self
                    .swash
                    .get_outline_commands(&mut self.fs, phys.cache_key)
                {
                    append_outline(&mut pb_path, cmds, ox, oy);
                }
            }
        }
        let block_x = match align {
            Align::Left => bx,
            Align::Right => bx + bw - max_w,
            _ => bx + (bw - max_w) / 2.0,
        };
        let block = IRect::new(
            block_x.floor() as i32,
            y0.floor() as i32,
            max_w.ceil() as i32,
            total_h.ceil() as i32,
        );
        let path = pb_path.finish()?;
        let b = path.bounds();

        // Effects, in pixels.
        let outline_px = (style.outline_width * out_h).max(0.0);
        let shadow = style.shadow.as_ref();
        let (sh_off, sh_blur) = shadow.map_or((0.0, 0.0), |s| {
            ((s.offset * out_h).max(0.0), (s.blur * out_h).max(0.0))
        });
        let pad = (outline_px / 2.0 + sh_off + sh_blur * 1.5 + 3.0).ceil();
        let left = (b.left() - pad).floor();
        let top = (b.top() - pad).floor();
        let right = (b.right() + pad).ceil() + sh_off.ceil();
        let bottom = (b.bottom() + pad).ceil() + sh_off.ceil();
        let (w, h) = ((right - left) as u32, (bottom - top) as u32);
        if w == 0 || h == 0 || w > 16384 || h > 16384 {
            return None;
        }
        let mut pixmap = Pixmap::new(w, h)?;
        let to_local = Transform::from_translate(-left, -top);

        let fill_color = color_of(&style.color, [255, 255, 255, 255]);
        let mut paint = Paint {
            anti_alias: true,
            ..Paint::default()
        };
        let stroke = Stroke {
            width: outline_px,
            line_join: LineJoin::Round,
            line_cap: LineCap::Round,
            ..Stroke::default()
        };

        if let Some(s) = shadow {
            if s.offset != 0.0 || s.blur != 0.0 || s.color.is_some() {
                let mut layer = Pixmap::new(w, h)?;
                paint.set_color(color_of(&s.color, [0, 0, 0, 153]));
                let t = to_local.post_translate(sh_off, sh_off);
                layer.fill_path(&path, &paint, FillRule::Winding, t, None);
                if outline_px > 0.0 {
                    layer.stroke_path(&path, &paint, &stroke, t, None);
                }
                if sh_blur > 0.5 {
                    let r = ((sh_blur / 2.0).round() as usize).max(1);
                    for _ in 0..3 {
                        box_blur(layer.data_mut(), w as usize, h as usize, r);
                    }
                }
                pixmap.draw_pixmap(
                    0,
                    0,
                    layer.as_ref(),
                    &PixmapPaint::default(),
                    Transform::identity(),
                    None,
                );
            }
        }
        if outline_px > 0.0 {
            paint.set_color(color_of(&style.outline_color, [0, 0, 0, 255]));
            pixmap.stroke_path(&path, &paint, &stroke, to_local, None);
        }
        paint.set_color(fill_color);
        pixmap.fill_path(&path, &paint, FillRule::Winding, to_local, None);

        Some(TextBitmap {
            pixmap,
            x: left as i32,
            y: top as i32,
            block,
        })
    }
}

fn append_outline(pb: &mut PathBuilder, cmds: &[zeno::Command], ox: f32, oy: f32) {
    use zeno::Command as C;
    // zeno outlines are y-up; the bitmap is y-down.
    let p = |pt: &zeno::Point| (ox + pt.x, oy - pt.y);
    for c in cmds {
        match c {
            C::MoveTo(a) => {
                let (x, y) = p(a);
                pb.move_to(x, y);
            }
            C::LineTo(a) => {
                let (x, y) = p(a);
                pb.line_to(x, y);
            }
            C::QuadTo(c1, a) => {
                let (cx, cy) = p(c1);
                let (x, y) = p(a);
                pb.quad_to(cx, cy, x, y);
            }
            C::CurveTo(c1, c2, a) => {
                let (c1x, c1y) = p(c1);
                let (c2x, c2y) = p(c2);
                let (x, y) = p(a);
                pb.cubic_to(c1x, c1y, c2x, c2y, x, y);
            }
            C::Close => pb.close(),
        }
    }
}

/// One horizontal and one vertical box-blur pass over premultiplied RGBA.
fn box_blur(data: &mut [u8], w: usize, h: usize, r: usize) {
    let win = (2 * r + 1) as u32;
    let mut tmp = vec![0u8; data.len()];
    // Horizontal: data -> tmp.
    for y in 0..h {
        let row = y * w * 4;
        for c in 0..4 {
            let mut sum: u32 = 0;
            for x in 0..=r.min(w - 1) {
                sum += u32::from(data[row + x * 4 + c]);
            }
            for x in 0..w {
                tmp[row + x * 4 + c] = ((sum + win / 2) / win) as u8;
                if x + r + 1 < w {
                    sum += u32::from(data[row + (x + r + 1) * 4 + c]);
                }
                if x >= r {
                    sum -= u32::from(data[row + (x - r) * 4 + c]);
                }
            }
        }
    }
    // Vertical: tmp -> data.
    let stride = w * 4;
    for x in 0..w {
        for c in 0..4 {
            let col = x * 4 + c;
            let mut sum: u32 = 0;
            for y in 0..=r.min(h - 1) {
                sum += u32::from(tmp[y * stride + col]);
            }
            for y in 0..h {
                data[y * stride + col] = ((sum + win / 2) / win) as u8;
                if y + r + 1 < h {
                    sum += u32::from(tmp[(y + r + 1) * stride + col]);
                }
                if y >= r {
                    sum -= u32::from(tmp[(y - r) * stride + col]);
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn style() -> pb::TextStyle {
        pb::TextStyle {
            size: 0.1,
            ..Default::default()
        }
    }

    #[test]
    fn renders_and_caches() {
        let mut e = TextEngine::new(false);
        let area = IRect::new(0, 0, 640, 360);
        let a = e.render("First line", &style(), area, (640, 360)).unwrap();
        assert!(a.pixmap.data().iter().any(|&b| b != 0));
        assert_eq!(e.misses, 1);
        let b = e.render("First line", &style(), area, (640, 360)).unwrap();
        assert_eq!(e.misses, 1, "second request must hit the cache");
        assert!(Arc::ptr_eq(&a, &b));
        e.render("Other", &style(), area, (640, 360));
        assert_eq!(e.misses, 2);
    }

    #[test]
    fn empty_text_renders_nothing() {
        let mut e = TextEngine::new(false);
        assert!(e
            .render("  \n ", &style(), IRect::new(0, 0, 100, 100), (100, 100))
            .is_none());
    }

    #[test]
    fn auto_shrink_fits_the_box() {
        let mut e = TextEngine::new(false);
        let long = "word ".repeat(80);
        let area = IRect::new(0, 0, 640, 360);
        let s = pb::TextStyle {
            size: 0.1,
            auto_shrink: true,
            margin_x: 0.05,
            margin_y: 0.05,
            ..Default::default()
        };
        let bm = e.render(&long, &s, area, (640, 360)).unwrap();
        assert!(bm.block.h <= 360, "block {:?}", bm.block);
        let fixed = pb::TextStyle {
            auto_shrink: false,
            ..s
        };
        let bm2 = e.render(&long, &fixed, area, (640, 360)).unwrap();
        assert!(bm2.block.h > 360, "without shrink the text overflows");
    }

    #[test]
    fn unknown_family_falls_back_to_bundled() {
        let mut e = TextEngine::new(false);
        let s = pb::TextStyle {
            font_family: "No Such Family".into(),
            size: 0.1,
            ..Default::default()
        };
        assert!(e
            .render("abc", &s, IRect::new(0, 0, 200, 100), (200, 100))
            .is_some());
    }

    #[test]
    fn blur_spreads_and_keeps_total_roughly() {
        let (w, h) = (21usize, 21usize);
        let mut d = vec![0u8; w * h * 4];
        let c = (10 * w + 10) * 4;
        d[c..c + 4].copy_from_slice(&[255, 255, 255, 255]);
        box_blur(&mut d, w, h, 2);
        assert!(d[c + 3] < 255 && d[c + 3] > 0);
        assert!(d[(10 * w + 12) * 4 + 3] > 0);
        assert_eq!(d[(10 * w + 14) * 4 + 3], 0);
    }
}
