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
use tiny_skia::{
    Color, FillRule, Mask, Paint, Path as Path2d, PathBuilder, Pixmap, PixmapPaint, Rect, Stroke,
    Transform,
};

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
                // The stream can show fewer lines of a song at a time than the audience.
                let own = scene.stream_slide.as_ref().filter(|_| !audience);
                if let Some(s) = own.or(scene.slide.as_ref()) {
                    self.draw_slide(&mut pm, s, audience, warnings);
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

    fn draw_slide(
        &self,
        pm: &mut Pixmap,
        slide: &pb::TextSlide,
        audience: bool,
        warnings: &mut Vec<Warning>,
    ) {
        if slide.use_blocks {
            for b in slide.blocks.iter().filter(|b| audience || !b.audience_only) {
                self.draw_block(pm, b, warnings);
            }
            return;
        }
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

    fn draw_block(&self, pm: &mut Pixmap, b: &pb::Block, warnings: &mut Vec<Warning>) {
        let opacity = 1.0 - b.transparency.clamp(0.0, 1.0);
        // Bounds that no sensible layout reaches, so that a wrong value cannot ask for a huge image.
        let limit = |v: f32| {
            if v.is_finite() {
                v.clamp(-4.0, 4.0)
            } else {
                0.0
            }
        };
        let r = IRect::frac(
            self.w,
            self.h,
            limit(b.x),
            limit(b.y),
            limit(b.width),
            limit(b.height),
        );
        if r.is_empty() || opacity <= 0.0 {
            return;
        }
        let text = (!b.text.trim().is_empty())
            .then(|| self.text_block(&b.text, &b.style.clone().unwrap_or_default(), r))
            .flatten();
        let radius = (b.corner_radius * self.h as f32).max(0.0);
        if opacity >= 1.0 && (b.image_path.is_empty() || radius < 1.0) {
            self.draw_block_parts(pm, b, r, (0, 0), text.as_deref(), warnings);
            return;
        }
        // The parts of a transparent block must not shine through each other, and a picture with round
        // corners needs a mask. Both work on a layer that is no larger than what the block covers.
        let (mut x0, mut y0, mut x1, mut y1) = (r.x, r.y, r.right(), r.bottom());
        if let Some(t) = &text {
            x0 = x0.min(t.x);
            y0 = y0.min(t.y);
            x1 = x1.max(t.x + t.pixmap.width() as i32);
            y1 = y1.max(t.y + t.pixmap.height() as i32);
        }
        (x0, y0) = (x0.max(0), y0.max(0));
        (x1, y1) = (x1.min(self.w as i32), y1.min(self.h as i32));
        if x1 <= x0 || y1 <= y0 {
            return;
        }
        let Some(mut layer) = Pixmap::new((x1 - x0) as u32, (y1 - y0) as u32) else {
            return;
        };
        self.draw_block_parts(&mut layer, b, r, (x0, y0), text.as_deref(), warnings);
        let paint = PixmapPaint {
            opacity,
            ..PixmapPaint::default()
        };
        pm.draw_pixmap(x0, y0, layer.as_ref(), &paint, Transform::identity(), None);
    }

    /// Draws a block on `pm`, whose top-left corner is at `origin` of the output.
    fn draw_block_parts(
        &self,
        pm: &mut Pixmap,
        b: &pb::Block,
        r: IRect,
        origin: (i32, i32),
        text: Option<&TextBitmap>,
        warnings: &mut Vec<Warning>,
    ) {
        let r = IRect::new(r.x - origin.0, r.y - origin.1, r.w, r.h);
        let h = self.h as f32;
        let radius = (b.corner_radius * h).max(0.0);
        if b.fill.is_some() {
            fill_rounded(pm, r, radius, color_of(&b.fill, [0, 0, 0, 0]));
        }
        if !b.image_path.is_empty() {
            let fit = ImageFit::try_from(b.image_fit).unwrap_or(ImageFit::Cover);
            let path = Path::new(&b.image_path);
            match self.res.images().fitted(path, r.w as u32, r.h as u32, fit) {
                Ok(p) => {
                    let mask = (radius >= 1.0)
                        .then(|| rounded_mask(pm.width(), pm.height(), r, radius))
                        .flatten();
                    pm.draw_pixmap(
                        r.x + p.x,
                        r.y + p.y,
                        p.pixmap.as_ref(),
                        &PixmapPaint::default(),
                        Transform::identity(),
                        mask.as_ref(),
                    );
                }
                Err(message) => warnings.push(Warning {
                    code: "image_load_failed",
                    message,
                }),
            }
        }
        if let Some(t) = text {
            pm.draw_pixmap(
                t.x - origin.0,
                t.y - origin.1,
                t.pixmap.as_ref(),
                &PixmapPaint::default(),
                Transform::identity(),
                None,
            );
        }
        let width = (b.border_width * h).max(0.0);
        if width > 0.0 {
            stroke_rounded(
                pm,
                r,
                radius,
                width,
                color_of(&b.border_color, [255, 255, 255, 255]),
            );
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

/// The outline of a rectangle, `inset` pixels inside `r`, with corners of `radius` pixels.
fn rounded_path(r: IRect, inset: f32, radius: f32) -> Option<Path2d> {
    let (x0, y0) = (r.x as f32 + inset, r.y as f32 + inset);
    let (x1, y1) = (r.right() as f32 - inset, r.bottom() as f32 - inset);
    let rect = Rect::from_ltrb(x0, y0, x1, y1).filter(|r| r.width() > 0.0 && r.height() > 0.0)?;
    let c = (radius - inset)
        .min(rect.width() / 2.0)
        .min(rect.height() / 2.0);
    if c < 0.5 {
        return Some(PathBuilder::from_rect(rect));
    }
    // Distance from a corner to the control point of a circular arc.
    let k = c * (1.0 - 0.552_284_8);
    let mut p = PathBuilder::new();
    p.move_to(x0 + c, y0);
    p.line_to(x1 - c, y0);
    p.cubic_to(x1 - k, y0, x1, y0 + k, x1, y0 + c);
    p.line_to(x1, y1 - c);
    p.cubic_to(x1, y1 - k, x1 - k, y1, x1 - c, y1);
    p.line_to(x0 + c, y1);
    p.cubic_to(x0 + k, y1, x0, y1 - k, x0, y1 - c);
    p.line_to(x0, y0 + c);
    p.cubic_to(x0, y0 + k, x0 + k, y0, x0 + c, y0);
    p.close();
    p.finish()
}

fn solid(color: Color) -> Paint<'static> {
    let mut paint = Paint {
        anti_alias: true,
        ..Paint::default()
    };
    paint.set_color(color);
    paint
}

fn fill_rounded(pm: &mut Pixmap, r: IRect, radius: f32, color: Color) {
    if radius < 1.0 {
        fill_rect(pm, r, color);
    } else if let Some(path) = rounded_path(r, 0.0, radius) {
        pm.fill_path(
            &path,
            &solid(color),
            FillRule::Winding,
            Transform::identity(),
            None,
        );
    }
}

/// A border inside the edge of `r`; one that is wider than the block fills it.
fn stroke_rounded(pm: &mut Pixmap, r: IRect, radius: f32, width: f32, color: Color) {
    if width * 2.0 >= r.w.min(r.h) as f32 {
        fill_rounded(pm, r, radius, color);
    } else if let Some(path) = rounded_path(r, width / 2.0, radius) {
        let stroke = Stroke {
            width,
            ..Stroke::default()
        };
        pm.stroke_path(&path, &solid(color), &stroke, Transform::identity(), None);
    }
}

fn rounded_mask(w: u32, h: u32, r: IRect, radius: f32) -> Option<Mask> {
    let mut mask = Mask::new(w, h)?;
    mask.fill_path(
        &rounded_path(r, 0.0, radius)?,
        FillRule::Winding,
        true,
        Transform::identity(),
    );
    Some(mask)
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
