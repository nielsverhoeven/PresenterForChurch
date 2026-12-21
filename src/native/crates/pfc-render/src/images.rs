// SPDX-License-Identifier: GPL-3.0-only
//! Decoding (PNG, JPEG) and fitting of still images, cached per file, size and fit mode.

use image::imageops::FilterType;
use pfc_ipc::v1::ImageFit;
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::SystemTime;
use tiny_skia::Pixmap;

/// An image, scaled and ready to draw at (`x`, `y`).
#[derive(Debug)]
pub struct Placed {
    /// Premultiplied RGBA.
    pub pixmap: Pixmap,
    pub x: i32,
    pub y: i32,
}

#[derive(Clone, PartialEq, Eq, Hash)]
struct Key {
    path: PathBuf,
    modified: Option<SystemTime>,
    mode: u8,
    w: u32,
    h: u32,
}

const MAX_ENTRIES: usize = 24;

#[derive(Default)]
pub struct ImageCache {
    entries: HashMap<Key, (Arc<Placed>, u64)>,
    clock: u64,
    /// Decodes performed so far (cache misses); for tests.
    pub decodes: u64,
}

fn decode(path: &Path) -> Result<image::RgbaImage, String> {
    image::open(path)
        .map(|i| i.to_rgba8())
        .map_err(|e| format!("{}: {e}", path.display()))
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

impl ImageCache {
    fn lookup(&mut self, key: &Key) -> Option<Arc<Placed>> {
        self.clock += 1;
        let clock = self.clock;
        self.entries.get_mut(key).map(|e| {
            e.1 = clock;
            e.0.clone()
        })
    }

    fn store(&mut self, key: Key, v: Arc<Placed>) -> Arc<Placed> {
        if self.entries.len() >= MAX_ENTRIES {
            if let Some(old) = self
                .entries
                .iter()
                .min_by_key(|(_, e)| e.1)
                .map(|(k, _)| k.clone())
            {
                self.entries.remove(&old);
            }
        }
        self.entries.insert(key, (v.clone(), self.clock));
        v
    }

    fn key(path: &Path, mode: u8, w: u32, h: u32) -> Key {
        Key {
            path: path.to_path_buf(),
            modified: std::fs::metadata(path).and_then(|m| m.modified()).ok(),
            mode,
            w,
            h,
        }
    }

    /// The image fitted to an output of `out_w` x `out_h` with `fit`.
    /// COVER and STRETCH fill the output; CONTAIN is centred (letterboxed).
    pub fn fitted(
        &mut self,
        path: &Path,
        out_w: u32,
        out_h: u32,
        fit: ImageFit,
    ) -> Result<Arc<Placed>, String> {
        let key = Self::key(path, fit as u8, out_w, out_h);
        if let Some(v) = self.lookup(&key) {
            return Ok(v);
        }
        self.decodes += 1;
        let img = decode(path)?;
        let (iw, ih) = img.dimensions();
        if iw == 0 || ih == 0 {
            return Err(format!("{}: empty image", path.display()));
        }
        let mut img = img;
        premultiply(&mut img);
        let (ow, oh) = (f64::from(out_w), f64::from(out_h));
        let (sx, sy) = (ow / f64::from(iw), oh / f64::from(ih));
        let placed = match fit {
            ImageFit::Stretch => {
                let r = image::imageops::resize(&img, out_w, out_h, FilterType::CatmullRom);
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
                let r = image::imageops::resize(&img, sw, sh, FilterType::CatmullRom);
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
                let r = image::imageops::resize(&img, sw, sh, FilterType::CatmullRom);
                Placed {
                    pixmap: to_pixmap(r)?,
                    x: ((out_w - sw) / 2) as i32,
                    y: ((out_h - sh) / 2) as i32,
                }
            }
        };
        Ok(self.store(key, Arc::new(placed)))
    }

    /// The image scaled to `width` pixels (aspect ratio kept), positioned at the origin.
    pub fn scaled_to_width(&mut self, path: &Path, width: u32) -> Result<Arc<Placed>, String> {
        let key = Self::key(path, 100, width, 0);
        if let Some(v) = self.lookup(&key) {
            return Ok(v);
        }
        self.decodes += 1;
        let mut img = decode(path)?;
        let (iw, ih) = img.dimensions();
        if iw == 0 || ih == 0 || width == 0 {
            return Err(format!("{}: empty image", path.display()));
        }
        premultiply(&mut img);
        let h = ((f64::from(ih) * f64::from(width) / f64::from(iw)).round() as u32).max(1);
        let r = image::imageops::resize(&img, width, h, FilterType::CatmullRom);
        Ok(self.store(
            key,
            Arc::new(Placed {
                pixmap: to_pixmap(r)?,
                x: 0,
                y: 0,
            }),
        ))
    }
}
