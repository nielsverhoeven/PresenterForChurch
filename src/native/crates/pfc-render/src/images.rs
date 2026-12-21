// SPDX-License-Identifier: GPL-3.0-only
//! Decoding (PNG, JPEG) and fitting of still images.
//!
//! Two levels of cache, both bounded by memory:
//!
//! * **sources**: the decoded, premultiplied image once per file (keyed by path, modification
//!   time and size);
//! * **scaled copies**: per output size and fit mode, derived from the cached source.
//!
//! Nothing is decoded or scaled while the cache's mutex is held: every entry has its own
//! once-cell, so two threads asking for the same image wait for one decode, and a thread asking
//! for another image is not delayed. `fs::metadata` is looked up at most once per second and
//! path. A missing or corrupt file gives an `Err` (the compositor draws "no image" and reports
//! one warning); it never panics and never stalls.

use image::imageops::FilterType;
use pfc_ipc::v1::ImageFit;
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock};
use std::time::{Duration, Instant, SystemTime};
use tiny_skia::Pixmap;

/// An image, scaled and ready to draw at (`x`, `y`).
#[derive(Debug)]
pub struct Placed {
    /// Premultiplied RGBA.
    pub pixmap: Pixmap,
    pub x: i32,
    pub y: i32,
}

/// What identifies a version of a file.
#[derive(Clone, Copy, PartialEq, Eq, Hash, Debug)]
struct Stamp {
    modified: Option<SystemTime>,
    len: u64,
}

#[derive(Clone, PartialEq, Eq, Hash)]
struct SourceKey {
    path: PathBuf,
    stamp: Stamp,
}

#[derive(Clone, PartialEq, Eq, Hash)]
struct ScaledKey {
    src: SourceKey,
    mode: u8,
    w: u32,
    h: u32,
}

type Decoded = Result<Arc<image::RgbaImage>, String>;
type Scaled = Result<Arc<Placed>, String>;

struct SourceSlot {
    cell: OnceLock<Decoded>,
    accounted: AtomicBool,
}

struct ScaledSlot {
    cell: OnceLock<Scaled>,
    accounted: AtomicBool,
}

/// Default memory bound of one cache: decoded sources and scaled copies together.
pub const DEFAULT_MAX_BYTES: usize = 384 * 1024 * 1024;
/// Decoded pixels above this are refused (a 16k x 16k photo would take 1 GiB).
const MAX_DECODED_BYTES: u64 = 256 * 1024 * 1024;
/// File metadata is not looked at more often than this per path.
const STAMP_TTL: Duration = Duration::from_secs(1);

#[derive(Default)]
struct Inner {
    sources: HashMap<SourceKey, (Arc<SourceSlot>, u64, usize)>,
    scaled: HashMap<ScaledKey, (Arc<ScaledSlot>, u64, usize)>,
    stamps: HashMap<PathBuf, (Instant, Option<Stamp>)>,
    clock: u64,
    bytes: usize,
}

/// Thread-safe image cache; clone the `Arc` it lives in.
pub struct ImageCache {
    inner: Mutex<Inner>,
    max_bytes: usize,
    decodes: AtomicU64,
    scales: AtomicU64,
}

impl Default for ImageCache {
    fn default() -> Self {
        Self::with_limit(DEFAULT_MAX_BYTES)
    }
}

fn premultiply(img: &mut image::RgbaImage) {
    for p in img.pixels_mut() {
        let a = u32::from(p.0[3]);
        if a != 255 {
            for c in &mut p.0[..3] {
                *c = ((u32::from(*c) * a + 127) / 255) as u8;
            }
        }
    }
}

fn to_pixmap(img: image::RgbaImage) -> Result<Pixmap, String> {
    let (w, h) = img.dimensions();
    let mut pm = Pixmap::new(w, h).ok_or("empty image")?;
    pm.data_mut().copy_from_slice(img.as_raw());
    Ok(pm)
}

/// Decodes and premultiplies. Panics inside the codecs are turned into errors.
fn decode(path: &Path) -> Decoded {
    let shown = path.display().to_string();
    let result = std::panic::catch_unwind(|| -> Result<image::RgbaImage, String> {
        let mut reader = image::ImageReader::open(path)
            .map_err(|e| e.to_string())?
            .with_guessed_format()
            .map_err(|e| e.to_string())?;
        let mut limits = image::Limits::default();
        limits.max_alloc = Some(MAX_DECODED_BYTES * 2);
        reader.limits(limits);
        let img = reader.decode().map_err(|e| e.to_string())?;
        Ok(img.to_rgba8())
    });
    match result {
        Ok(Ok(mut img)) => {
            let (w, h) = img.dimensions();
            if w == 0 || h == 0 {
                return Err(format!("{shown}: empty image"));
            }
            if u64::from(w) * u64::from(h) * 4 > MAX_DECODED_BYTES {
                return Err(format!("{shown}: image is too large ({w}x{h})"));
            }
            premultiply(&mut img);
            Ok(Arc::new(img))
        }
        Ok(Err(e)) => Err(format!("{shown}: {e}")),
        Err(_) => Err(format!("{shown}: the image decoder failed")),
    }
}

fn scale(src: &image::RgbaImage, out_w: u32, out_h: u32, fit: ImageFit) -> Result<Placed, String> {
    let (iw, ih) = src.dimensions();
    if iw == 0 || ih == 0 || out_w == 0 || out_h == 0 {
        return Err("empty image".into());
    }
    let (ow, oh) = (f64::from(out_w), f64::from(out_h));
    let (sx, sy) = (ow / f64::from(iw), oh / f64::from(ih));
    Ok(match fit {
        ImageFit::Stretch => {
            let r = image::imageops::resize(src, out_w, out_h, FilterType::CatmullRom);
            Placed {
                pixmap: to_pixmap(r)?,
                x: 0,
                y: 0,
            }
        }
        ImageFit::Cover => {
            let s = sx.max(sy);
            let (sw, sh) = (
                ((f64::from(iw) * s).round() as u32).max(out_w),
                ((f64::from(ih) * s).round() as u32).max(out_h),
            );
            let r = image::imageops::resize(src, sw, sh, FilterType::CatmullRom);
            let cx = (sw - out_w) / 2;
            let cy = (sh - out_h) / 2;
            let c = image::imageops::crop_imm(&r, cx, cy, out_w, out_h).to_image();
            Placed {
                pixmap: to_pixmap(c)?,
                x: 0,
                y: 0,
            }
        }
        ImageFit::Contain => {
            let s = sx.min(sy);
            let (sw, sh) = (
                ((f64::from(iw) * s).round() as u32).clamp(1, out_w),
                ((f64::from(ih) * s).round() as u32).clamp(1, out_h),
            );
            let r = image::imageops::resize(src, sw, sh, FilterType::CatmullRom);
            Placed {
                pixmap: to_pixmap(r)?,
                x: ((out_w - sw) / 2) as i32,
                y: ((out_h - sh) / 2) as i32,
            }
        }
    })
}

impl ImageCache {
    /// A cache that keeps at most about `max_bytes` of pixels (the entry in use is never evicted
    /// from under its users: they hold an `Arc`).
    pub fn with_limit(max_bytes: usize) -> Self {
        Self {
            inner: Mutex::new(Inner::default()),
            max_bytes,
            decodes: AtomicU64::new(0),
            scales: AtomicU64::new(0),
        }
    }

    fn lock(&self) -> MutexGuard<'_, Inner> {
        self.inner.lock().unwrap_or_else(|e| e.into_inner())
    }

    /// Files decoded so far (cache misses); for tests and diagnostics.
    pub fn decodes(&self) -> u64 {
        self.decodes.load(Ordering::Relaxed)
    }

    /// Scaled copies made so far.
    pub fn scales(&self) -> u64 {
        self.scales.load(Ordering::Relaxed)
    }

    /// Bytes currently held (sources and scaled copies).
    pub fn bytes(&self) -> usize {
        self.lock().bytes
    }

    /// The file's identity; `fs::metadata` at most once per second and path.
    fn stamp(&self, path: &Path) -> Result<Stamp, String> {
        let now = Instant::now();
        if let Some((at, stamp)) = self.lock().stamps.get(path) {
            if now.saturating_duration_since(*at) < STAMP_TTL {
                return stamp.ok_or_else(|| format!("{}: file not found", path.display()));
            }
        }
        let stamp = std::fs::metadata(path)
            .ok()
            .filter(std::fs::Metadata::is_file)
            .map(|m| Stamp {
                modified: m.modified().ok(),
                len: m.len(),
            });
        let mut g = self.lock();
        if g.stamps.len() > 256 {
            g.stamps
                .retain(|_, (at, _)| now.saturating_duration_since(*at) < STAMP_TTL * 30);
        }
        g.stamps.insert(path.to_path_buf(), (now, stamp));
        stamp.ok_or_else(|| format!("{}: file not found", path.display()))
    }

    fn source(&self, path: &Path, stamp: Stamp) -> Decoded {
        let key = SourceKey {
            path: path.to_path_buf(),
            stamp,
        };
        let slot = {
            let mut g = self.lock();
            g.clock += 1;
            let clock = g.clock;
            let e = g.sources.entry(key.clone()).or_insert_with(|| {
                (
                    Arc::new(SourceSlot {
                        cell: OnceLock::new(),
                        accounted: AtomicBool::new(false),
                    }),
                    clock,
                    0,
                )
            });
            e.1 = clock;
            e.0.clone()
        };
        let result = slot
            .cell
            .get_or_init(|| {
                self.decodes.fetch_add(1, Ordering::Relaxed);
                decode(path)
            })
            .clone();
        if !slot.accounted.swap(true, Ordering::SeqCst) {
            let bytes = result.as_ref().map_or(0, |i| i.as_raw().len());
            let mut g = self.lock();
            if let Some(e) = g.sources.get_mut(&key) {
                e.2 = bytes;
                g.bytes += bytes;
            }
            self.evict(&mut g);
        }
        result
    }

    /// Drops least recently used entries (scaled copies first) until under the limit.
    fn evict(&self, g: &mut Inner) {
        while g.bytes > self.max_bytes {
            let oldest_scaled = g
                .scaled
                .iter()
                .filter(|(_, e)| e.0.accounted.load(Ordering::SeqCst))
                .min_by_key(|(_, e)| e.1)
                .map(|(k, _)| k.clone());
            if let Some(k) = oldest_scaled {
                if let Some(e) = g.scaled.remove(&k) {
                    g.bytes = g.bytes.saturating_sub(e.2);
                }
                continue;
            }
            let oldest_source = g
                .sources
                .iter()
                .filter(|(_, e)| e.0.accounted.load(Ordering::SeqCst))
                .min_by_key(|(_, e)| e.1)
                .map(|(k, _)| k.clone());
            match oldest_source {
                Some(k) => {
                    if let Some(e) = g.sources.remove(&k) {
                        g.bytes = g.bytes.saturating_sub(e.2);
                    }
                }
                None => break,
            }
        }
    }

    fn scaled_entry(
        &self,
        path: &Path,
        mode: u8,
        w: u32,
        h: u32,
        make: impl FnOnce(&image::RgbaImage) -> Result<Placed, String>,
    ) -> Scaled {
        let stamp = self.stamp(path)?;
        let key = ScaledKey {
            src: SourceKey {
                path: path.to_path_buf(),
                stamp,
            },
            mode,
            w,
            h,
        };
        let slot = {
            let mut g = self.lock();
            g.clock += 1;
            let clock = g.clock;
            let e = g.scaled.entry(key.clone()).or_insert_with(|| {
                (
                    Arc::new(ScaledSlot {
                        cell: OnceLock::new(),
                        accounted: AtomicBool::new(false),
                    }),
                    clock,
                    0,
                )
            });
            e.1 = clock;
            e.0.clone()
        };
        let result = slot
            .cell
            .get_or_init(|| {
                let src = self.source(path, stamp)?;
                self.scales.fetch_add(1, Ordering::Relaxed);
                make(&src).map(Arc::new)
            })
            .clone();
        if !slot.accounted.swap(true, Ordering::SeqCst) {
            let bytes = result.as_ref().map_or(0, |p| p.pixmap.data().len());
            let mut g = self.lock();
            if let Some(e) = g.scaled.get_mut(&key) {
                e.2 = bytes;
                g.bytes += bytes;
            }
            self.evict(&mut g);
        }
        result
    }

    /// The image fitted to an output of `out_w` x `out_h` with `fit`.
    /// COVER and STRETCH fill the output; CONTAIN is centred (letterboxed).
    pub fn fitted(
        &self,
        path: &Path,
        out_w: u32,
        out_h: u32,
        fit: ImageFit,
    ) -> Result<Arc<Placed>, String> {
        self.scaled_entry(path, fit as u8, out_w, out_h, |src| {
            scale(src, out_w, out_h, fit)
        })
    }

    /// The image fitted inside `area_w` x `area_h` (aspect ratio kept, centred in the area),
    /// placed at (`area_x`, `area_y`) of the output.
    pub fn contained_in(
        &self,
        path: &Path,
        area: (i32, i32, u32, u32),
    ) -> Result<Arc<Placed>, String> {
        let (ax, ay, aw, ah) = area;
        let inner = self.fitted(path, aw.max(1), ah.max(1), ImageFit::Contain)?;
        // The cached entry is positioned inside the area; shift it by the area's origin.
        Ok(Arc::new(Placed {
            pixmap: inner.pixmap.clone(),
            x: inner.x + ax,
            y: inner.y + ay,
        }))
    }

    /// Makes sure the file is decoded and (when a size is given) scaled for it, so that the
    /// first `SetScene` that needs it is a cache hit. Errors are ignored (they surface when the
    /// image is really drawn).
    pub fn prewarm(&self, path: &Path, size: Option<(u32, u32, ImageFit)>) {
        match size {
            Some((w, h, fit)) => {
                let _ = self.fitted(path, w, h, fit);
            }
            None => {
                if let Ok(stamp) = self.stamp(path) {
                    let _ = self.source(path, stamp);
                }
            }
        }
    }
}
