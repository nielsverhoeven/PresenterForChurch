// SPDX-License-Identifier: GPL-3.0-only
//! The CPU compositor: layer order and per-profile visibility of `design/05-system.md` and
//! `design/03-outputs-and-ndi.md`.

use crate::blend::lerp_frames;
use crate::geom::IRect;
use crate::images::ImageCache;
use crate::text::{color_of, TextBitmap, TextEngine};
use crate::{Compositor, FrameRef, RenderCtx, SceneOutcome, Warning};
use pfc_ipc::v1 as pb;
use pfc_ipc::v1::{ImageFit, Profile};
use std::path::Path;
use std::sync::{Arc, Mutex, MutexGuard};
use std::time::Instant;
use tiny_skia::{Color, Paint, Pixmap, PixmapPaint, Rect, Transform};

/// Fonts, glyph cache, text raster cache and image cache, shared by all compositors of a
/// process so that the same slide is rasterised once for all outputs of the same size.
pub struct Resources {
    pub(crate) text: Arc<Mutex<TextEngine>>,
    pub(crate) images: Arc<ImageCache>,
    system_fonts: bool,
    font_dirs: Mutex<Vec<std::path::PathBuf>>,
    /// Lazily created resources of the prewarm thread (own font system, shared text cache).
    prewarm: Mutex<Option<Arc<Resources>>>,
    /// System font faces scanned by `load_system_fonts`, for engines created afterwards.
    system_faces: Mutex<Option<Arc<Vec<cosmic_text::fontdb::FaceInfo>>>>,
}

impl Resources {
    /// Resources with the bundled font only, ready at once. Call [`Resources::load_system_fonts`]
    /// on a background thread to add the system fonts without delaying the first scene.
    pub fn new_deferred() -> Arc<Self> {
        Self::new(false)
    }

    /// Scans the system fonts (slow, outside every lock) and adds them to the text engines.
    /// Returns the number of faces. Text rasterised before is dropped from the cache, because
    /// a family that was missing may exist now.
    pub fn load_system_fonts(&self) -> usize {
        let faces = Arc::new(crate::fonts::scan_system_faces());
        *self.system_faces.lock().unwrap_or_else(|e| e.into_inner()) = Some(faces.clone());
        self.text().add_faces(&faces);
        if let Some(p) = self
            .prewarm
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .as_ref()
        {
            p.text().add_faces(&faces);
        }
        faces.len()
    }

    /// `system_fonts = false` gives the deterministic bundled-font-only setup of golden frames.
    pub fn new(system_fonts: bool) -> Arc<Self> {
        Arc::new(Self {
            text: Arc::new(Mutex::new(TextEngine::new(system_fonts))),
            images: Arc::new(ImageCache::default()),
            system_fonts,
            font_dirs: Mutex::new(Vec::new()),
            prewarm: Mutex::new(None),
            system_faces: Mutex::new(None),
        })
    }

    /// Makes the fonts in `dir` available to themes; returns the number of faces added.
    pub fn add_font_dir(&self, dir: &Path) -> usize {
        let n = self.text().add_font_dir(dir);
        self.font_dirs
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .push(dir.to_path_buf());
        if let Some(p) = self
            .prewarm
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .as_ref()
        {
            p.text().add_font_dir(dir);
        }
        n
    }

    /// Loads fonts and builds shaping/glyph state by laying out a short text, so that the first
    /// real slide does not pay for it (with system fonts this is several hundred ms). Call it
    /// on a thread at start-up; a `SetScene` that arrives meanwhile waits for it.
    pub fn warm_up(&self) {
        let style = pb::TextStyle {
            size: 0.07,
            ..Default::default()
        };
        let bold = pb::TextStyle {
            bold: true,
            ..style.clone()
        };
        let area = IRect::new(0, 0, 1920, 1080);
        let mut t = self.text();
        for st in [&style, &bold] {
            let _ = t.render("Warm up 0123", st, area, (1920, 1080));
        }
        t.clear_cache();
        t.misses = 0;
    }

    /// Resources for a background thread that rasterises text *into this cache* without
    /// holding its lock while doing so (see `Prewarmer`). Created on first use.
    pub fn prewarm_resources(&self) -> Arc<Resources> {
        let mut slot = self.prewarm.lock().unwrap_or_else(|e| e.into_inner());
        if let Some(r) = slot.as_ref() {
            return r.clone();
        }
        let mut engine = TextEngine::new_prewarm(self.system_fonts, self.text.clone());
        for d in self
            .font_dirs
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .iter()
        {
            engine.add_font_dir(d);
        }
        let r = Arc::new(Resources {
            text: Arc::new(Mutex::new(engine)),
            images: self.images.clone(),
            system_fonts: self.system_fonts,
            font_dirs: Mutex::new(Vec::new()),
            prewarm: Mutex::new(None),
            system_faces: Mutex::new(None),
        });
        if let Some(faces) = self
            .system_faces
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .as_ref()
        {
            r.text().add_faces(faces);
        }
        *slot = Some(r.clone());
        r
    }

    pub(crate) fn text(&self) -> MutexGuard<'_, TextEngine> {
        self.text.lock().unwrap_or_else(|e| e.into_inner())
    }

    pub(crate) fn images(&self) -> &ImageCache {
        &self.images
    }

    /// (decodes, scaled copies made, bytes held) of the image cache.
    pub fn image_stats(&self) -> (u64, u64, usize) {
        (
            self.images.decodes(),
            self.images.scales(),
            self.images.bytes(),
        )
    }

    /// Image cache statistics (decodes of source files so far); for tests and diagnostics.
    pub fn image_decodes(&self) -> u64 {
        self.images.decodes()
    }

    /// Text rasterisations performed so far (cache misses).
    pub fn text_misses(&self) -> u64 {
        self.text().misses
    }
}

struct Fade {
    from: Pixmap,
    to: Pixmap,
    start: Instant,
    ms: u32,
}

pub struct CpuCompositor {
    pub(crate) res: Arc<Resources>,
    pub(crate) profile: Profile,
    pub(crate) w: u32,
    pub(crate) h: u32,
    shown: Pixmap,
    fade: Option<Fade>,
    scene: pb::Scene,
    last_wall_sec: i64,
    generation: u64,
}

impl CpuCompositor {
    /// A compositor for `profile` at `width` x `height`, showing the empty scene (black on
    /// Audience and Stage, transparent on Stream).
    pub fn new(res: Arc<Resources>, profile: Profile, width: u32, height: u32) -> Self {
        let (w, h) = (width.max(2), height.max(2));
        let mut c = Self {
            res,
            profile,
            w,
            h,
            shown: Pixmap::new(w, h).expect("non-zero size"),
            fade: None,
            scene: pb::Scene::default(),
            last_wall_sec: i64::MIN,
            generation: 1,
        };
        let ctx = RenderCtx {
            now: Instant::now(),
            wall_unix_ms: 0,
            utc_offset_min: 0,
        };
        let mut warnings = Vec::new();
        c.shown = c.render_scene(&pb::Scene::default(), &ctx, &mut warnings);
        c
    }

    /// Rasterises the text of `scene` into the shared cache and decodes/scales its images into
    /// the shared image cache, without showing anything. Meant for a compositor built on
    /// `Resources::prewarm_resources`.
    pub fn prewarm(&self, scene: &pb::Scene, wall_unix_ms: i64) {
        let mut s = scene.clone();
        // A logo screen is drawn for real only when the Logo button is on; warm its image too.
        if let Some(o) = s.overlay.as_ref() {
            if !o.logo_path.is_empty() {
                let (ax, ay, aw, ah) = self.logo_area();
                let _ = (ax, ay);
                self.res
                    .images()
                    .prewarm(Path::new(&o.logo_path), Some((aw, ah, ImageFit::Contain)));
            }
        }
        s.overlay = None;
        let ctx = RenderCtx {
            now: Instant::now(),
            wall_unix_ms,
            utc_offset_min: 0,
        };
        let mut warnings = Vec::new();
        let _ = self.render_scene(&s, &ctx, &mut warnings);
    }

    fn time_dependent(&self) -> bool {
        self.profile == Profile::Stage
            && self
                .scene
                .stage
                .as_ref()
                .is_some_and(|s| s.show_clock || s.timer_end_unix_ms != 0)
    }

    fn base_pixmap(&self) -> Pixmap {
        let mut pm = Pixmap::new(self.w, self.h).expect("non-zero size");
        if self.profile != Profile::Stream {
            pm.fill(Color::BLACK);
        }
        pm
    }

    /// Composes one complete scene for this profile.
    pub(crate) fn render_scene(
        &self,
        scene: &pb::Scene,
        ctx: &RenderCtx,
        warnings: &mut Vec<Warning>,
    ) -> Pixmap {
        let mut pm = self.base_pixmap();
        match self.profile {
            Profile::Stage => {
                if let Some(stage) = &scene.stage {
                    self.draw_stage(&mut pm, stage, ctx);
                }
            }
            Profile::Audience | Profile::Stream => {
                if scene.blank {
                    return pm; // black (Audience) or transparent (Stream)
                }
                let audience = self.profile == Profile::Audience;
                if scene.overlay.as_ref().is_some_and(|o| o.logo_visible) {
                    // Logo screen: Stream is transparent; Audience shows the background
                    // colour and the logo only (plus a Message, which is an operator notice).
                    if audience {
                        let bg = scene.background.as_ref().and_then(|b| b.color);
                        fill_rect(&mut pm, self.full(), color_of(&bg, [0, 0, 0, 255]));
                        if let Some(o) = &scene.overlay {
                            self.draw_logo_screen(&mut pm, o, warnings);
                        }
                        if let Some(m) = &scene.message {
                            self.draw_message(&mut pm, m);
                        }
                    }
                    return pm;
                }
                if audience {
                    if let Some(bg) = &scene.background {
                        self.draw_background(&mut pm, bg, warnings);
                    }
                }
                if let Some(s) = &scene.slide {
                    self.draw_slide(&mut pm, s);
                }
                if let Some(l) = &scene.lower_third {
                    self.draw_lower_third(&mut pm, l);
                }
                if let Some(a) = &scene.announcement {
                    self.draw_announcement(&mut pm, a, audience, warnings);
                }
                if let Some(m) = &scene.message {
                    self.draw_message(&mut pm, m);
                }
            }
        }
        pm
    }

    pub(crate) fn full(&self) -> IRect {
        IRect::new(0, 0, self.w as i32, self.h as i32)
    }

    pub(crate) fn text_block(
        &self,
        text: &str,
        style: &pb::TextStyle,
        area: IRect,
    ) -> Option<Arc<TextBitmap>> {
        self.res.text().render(text, style, area, (self.w, self.h))
    }

    fn draw_background(&self, pm: &mut Pixmap, bg: &pb::Background, warnings: &mut Vec<Warning>) {
        if bg.color.is_some() {
            fill_rect(pm, self.full(), color_of(&bg.color, [0, 0, 0, 255]));
        }
        if !bg.image_path.is_empty() {
            let fit = ImageFit::try_from(bg.fit).unwrap_or(ImageFit::Cover);
            self.draw_image(pm, &bg.image_path, fit, warnings);
        }
    }

    fn draw_image(&self, pm: &mut Pixmap, path: &str, fit: ImageFit, warnings: &mut Vec<Warning>) {
        let placed = self
            .res
            .images()
            .fitted(Path::new(path), self.w, self.h, fit);
        match placed {
            Ok(p) => pm.draw_pixmap(
                p.x,
                p.y,
                p.pixmap.as_ref(),
                &PixmapPaint::default(),
                Transform::identity(),
                None,
            ),
            Err(message) => warnings.push(Warning {
                code: "image_load_failed",
                message,
            }),
        }
    }

    fn draw_slide(&self, pm: &mut Pixmap, slide: &pb::TextSlide) {
        let mut area = self.full();
        if !slide.footer.trim().is_empty() {
            let fstyle = slide.footer_style.clone().unwrap_or_else(default_footer);
            if let Some(f) = self.text_block(&slide.footer, &fstyle, self.full()) {
                if fstyle.valign == pb::VAlign::VBottom as i32 {
                    let gap = (0.01 * self.h as f32) as i32;
                    area.h = (f.block.y - gap).clamp(1, area.h);
                }
                f.draw(pm, 1.0);
            }
        }
        let style = slide.style.clone().unwrap_or_else(default_slide);
        if let Some(t) = self.text_block(&slide.text, &style, area) {
            t.draw(pm, 1.0);
        }
    }

    fn draw_lower_third(&self, pm: &mut Pixmap, lt: &pb::LowerThird) {
        let title_style = lt.style.clone().unwrap_or_else(default_lower_third);
        let h = self.h as f32;
        let gap = (0.006 * h) as i32;
        let top = title_style.valign == pb::VAlign::VTop as i32;
        let mut sub_style = title_style.clone();
        sub_style.size = title_style.size.max(0.01) * 0.65;
        sub_style.bold = false;

        let (title, sub);
        if lt.subtitle.trim().is_empty() {
            title = self.text_block(&lt.title, &title_style, self.full());
            sub = None;
        } else if top {
            title = self.text_block(&lt.title, &title_style, self.full());
            let y = title.as_ref().map_or(0, |t| t.block.bottom() + gap);
            let mut s = sub_style.clone();
            s.margin_y = 0.0;
            let area = IRect::new(0, y, self.w as i32, self.h as i32 - y);
            sub = self.text_block(&lt.subtitle, &s, area);
        } else {
            sub = self.text_block(&lt.subtitle, &sub_style, self.full());
            let bottom = sub.as_ref().map_or(self.h as i32, |s| s.block.y - gap);
            let mut t = title_style.clone();
            t.margin_y = 0.0;
            let area = IRect::new(0, 0, self.w as i32, bottom);
            title = self.text_block(&lt.title, &t, area);
        }

        let blocks: Vec<&Arc<TextBitmap>> = title.iter().chain(sub.iter()).collect();
        if blocks.is_empty() {
            return;
        }
        if lt.band_color.is_some() {
            let x0 = blocks.iter().map(|b| b.block.x).min().unwrap_or(0);
            let x1 = blocks.iter().map(|b| b.block.right()).max().unwrap_or(0);
            let y0 = blocks.iter().map(|b| b.block.y).min().unwrap_or(0);
            let y1 = blocks.iter().map(|b| b.block.bottom()).max().unwrap_or(0);
            let pad = (0.015 * h) as i32;
            let bar = ((0.008 * h) as i32).max(2);
            let band = IRect::new(
                x0 - pad - bar,
                y0 - pad,
                x1 - x0 + 2 * pad + bar,
                y1 - y0 + 2 * pad,
            );
            fill_rect(pm, band, color_of(&lt.band_color, [0, 0, 0, 160]));
            let mut accent = color_of(&lt.band_color, [0, 0, 0, 255]);
            accent.set_alpha(1.0);
            fill_rect(pm, IRect::new(band.x, band.y, bar, band.h), accent);
        }
        if let Some(t) = &title {
            t.draw(pm, 1.0);
        }
        if let Some(s) = &sub {
            s.draw(pm, 0.85);
        }
    }

    fn draw_announcement(
        &self,
        pm: &mut Pixmap,
        a: &pb::Announcement,
        audience: bool,
        warnings: &mut Vec<Warning>,
    ) {
        if !a.image_path.is_empty() {
            if audience {
                fill_rect(pm, self.full(), Color::BLACK);
            }
            self.draw_image(pm, &a.image_path, ImageFit::Contain, warnings);
        } else if !a.text.trim().is_empty() {
            if audience {
                // A text announcement covers the picture completely.
                fill_rect(pm, self.full(), Color::BLACK);
            }
            let style = a.style.clone().unwrap_or_else(default_announcement);
            if let Some(t) = self.text_block(&a.text, &style, self.full()) {
                t.draw(pm, 1.0);
            }
        }
    }

    /// The area (x, y, w, h) the logo is fitted into: the output minus a 10 % margin.
    fn logo_area(&self) -> (i32, i32, u32, u32) {
        let mx = (self.w as f32 * 0.10).round() as u32;
        let my = (self.h as f32 * 0.10).round() as u32;
        (
            mx as i32,
            my as i32,
            self.w.saturating_sub(2 * mx).max(1),
            self.h.saturating_sub(2 * my).max(1),
        )
    }

    fn draw_logo_screen(&self, pm: &mut Pixmap, o: &pb::Overlay, warnings: &mut Vec<Warning>) {
        if o.logo_path.is_empty() {
            return;
        }
        match self
            .res
            .images()
            .contained_in(Path::new(&o.logo_path), self.logo_area())
        {
            Ok(l) => pm.draw_pixmap(
                l.x,
                l.y,
                l.pixmap.as_ref(),
                &PixmapPaint::default(),
                Transform::identity(),
                None,
            ),
            Err(message) => warnings.push(Warning {
                code: "image_load_failed",
                message,
            }),
        }
    }

    fn draw_message(&self, pm: &mut Pixmap, m: &pb::Message) {
        let style = m.style.clone().unwrap_or_else(default_message);
        if let Some(t) = self.text_block(&m.text, &style, self.full()) {
            let pad = (0.014 * self.h as f32) as i32;
            let band = IRect::new(0, t.block.y - pad, self.w as i32, t.block.h + 2 * pad);
            fill_rect(pm, band, Color::from_rgba8(0, 0, 0, 191));
            t.draw(pm, 1.0);
        }
    }
}

impl Compositor for CpuCompositor {
    fn profile(&self) -> Profile {
        self.profile
    }

    fn size(&self) -> (u32, u32) {
        (self.w, self.h)
    }

    fn set_scene(
        &mut self,
        scene: &pb::Scene,
        transition: Option<&pb::Transition>,
        ctx: &RenderCtx,
    ) -> SceneOutcome {
        let t0 = Instant::now();
        let mut warnings = Vec::new();
        let new = self.render_scene(scene, ctx, &mut warnings);
        let render_micros = t0.elapsed().as_micros() as u64;
        self.scene = scene.clone();
        self.last_wall_sec = ctx.wall_unix_ms.div_euclid(1000);
        let fade_ms = transition
            .filter(|t| t.kind == pb::transition::Kind::Fade as i32)
            .map_or(0, |t| t.duration_ms);
        if fade_ms > 0 && new.data() != self.shown.data() {
            self.fade = Some(Fade {
                from: self.shown.clone(),
                to: new,
                start: ctx.now,
                ms: fade_ms,
            });
        } else {
            self.fade = None;
            if new.data() != self.shown.data() {
                self.shown = new;
                self.generation += 1;
            }
        }
        SceneOutcome {
            render_micros,
            warnings,
        }
    }

    fn tick(&mut self, ctx: &RenderCtx) -> bool {
        if let Some(f) = self.fade.take() {
            let elapsed = ctx.now.saturating_duration_since(f.start).as_millis() as u64;
            self.generation += 1;
            if elapsed >= u64::from(f.ms) {
                self.shown = f.to;
            } else {
                let t256 = (elapsed * 256 / u64::from(f.ms)) as u32;
                lerp_frames(f.from.data(), f.to.data(), self.shown.data_mut(), t256);
                self.fade = Some(f);
            }
            return true;
        }
        if self.time_dependent() {
            let sec = ctx.wall_unix_ms.div_euclid(1000);
            if sec != self.last_wall_sec {
                self.last_wall_sec = sec;
                let scene = self.scene.clone();
                let mut warnings = Vec::new();
                let new = self.render_scene(&scene, ctx, &mut warnings);
                if new.data() != self.shown.data() {
                    self.shown = new;
                    self.generation += 1;
                    return true;
                }
            }
        }
        false
    }

    fn is_animating(&self) -> bool {
        self.fade.is_some()
    }

    fn frame(&self) -> FrameRef<'_> {
        FrameRef {
            width: self.w,
            height: self.h,
            data: self.shown.data(),
            opaque: self.profile != Profile::Stream,
            generation: self.generation,
        }
    }
}

pub(crate) fn fill_rect(pm: &mut Pixmap, r: IRect, color: Color) {
    let x0 = r.x.max(0) as f32;
    let y0 = r.y.max(0) as f32;
    let x1 = (r.right() as f32).min(pm.width() as f32);
    let y1 = (r.bottom() as f32).min(pm.height() as f32);
    if let Some(rect) = Rect::from_ltrb(x0, y0, x1, y1) {
        let mut paint = Paint::default();
        paint.set_color(color);
        paint.anti_alias = false;
        pm.fill_rect(rect, &paint, Transform::identity(), None);
    }
}

pub(crate) fn rgb(r: u8, g: u8, b: u8) -> Option<pb::Color> {
    Some(pb::Color {
        r: r.into(),
        g: g.into(),
        b: b.into(),
        a: None,
    })
}

fn soft_shadow() -> Option<pb::Shadow> {
    Some(pb::Shadow {
        color: None,
        offset: 0.003,
        blur: 0.006,
    })
}

fn default_slide() -> pb::TextStyle {
    pb::TextStyle {
        size: 0.07,
        color: rgb(255, 255, 255),
        margin_x: 0.06,
        margin_y: 0.06,
        shadow: soft_shadow(),
        auto_shrink: true,
        ..Default::default()
    }
}

fn default_footer() -> pb::TextStyle {
    pb::TextStyle {
        size: 0.028,
        color: rgb(230, 230, 230),
        valign: pb::VAlign::VBottom as i32,
        margin_x: 0.06,
        margin_y: 0.025,
        shadow: soft_shadow(),
        auto_shrink: true,
        ..Default::default()
    }
}

fn default_lower_third() -> pb::TextStyle {
    pb::TextStyle {
        size: 0.055,
        bold: true,
        color: rgb(255, 255, 255),
        halign: pb::HAlign::HLeft as i32,
        valign: pb::VAlign::VBottom as i32,
        margin_x: 0.07,
        margin_y: 0.09,
        shadow: soft_shadow(),
        auto_shrink: true,
        ..Default::default()
    }
}

fn default_announcement() -> pb::TextStyle {
    pb::TextStyle {
        size: 0.08,
        bold: true,
        color: rgb(255, 255, 255),
        margin_x: 0.08,
        margin_y: 0.08,
        shadow: soft_shadow(),
        auto_shrink: true,
        ..Default::default()
    }
}

fn default_message() -> pb::TextStyle {
    pb::TextStyle {
        size: 0.05,
        bold: true,
        color: rgb(255, 255, 255),
        valign: pb::VAlign::VTop as i32,
        margin_x: 0.05,
        margin_y: 0.025,
        auto_shrink: true,
        ..Default::default()
    }
}
