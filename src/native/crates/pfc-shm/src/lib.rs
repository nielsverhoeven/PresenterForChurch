// SPDX-License-Identifier: GPL-3.0-only
//! Shared-memory frame ring between the engine (writer) and an NDI gateway send thread
//! (reader). The contract, including the lock-free protocol, is `schema/shm/v1.md`;
//! this crate is its Rust implementation and the reference for `Pfc.Interop.Shm`.
//!
//! This is a designated `unsafe` crate: mapping a file that another process writes
//! and placing atomics in it cannot be expressed in safe Rust. All `unsafe` is in
//! [`Region`].

use memmap2::MmapMut;
use std::fs::OpenOptions;
use std::io;
use std::path::Path;
use std::sync::atomic::{AtomicU32, AtomicU64, Ordering::SeqCst};

pub const MAGIC: [u8; 8] = *b"PFCSHM01";
pub const VERSION: u32 = 1;
pub const HEADER_SIZE: usize = 4096;
pub const NO_SLOT: u32 = u32::MAX;
pub const MIN_SLOTS: u32 = 3;
pub const MAX_SLOTS: u32 = 8;
/// A gateway heartbeat older than this (2 s) means no gateway uses the ring.
pub const GATEWAY_STALE_TICKS: u64 = 20_000_000;

/// Byte offsets of `schema/shm/v1.md` §1.
pub mod off {
    pub const MAGIC: usize = 0;
    pub const VERSION: usize = 8;
    pub const HEADER_SIZE: usize = 12;
    pub const WIDTH: usize = 16;
    pub const HEIGHT: usize = 20;
    pub const FOURCC: usize = 24;
    pub const FPS_NUM: usize = 28;
    pub const FPS_DEN: usize = 32;
    pub const SLOT_COUNT: usize = 36;
    pub const SLOT_STRIDE: usize = 40;
    pub const FRAME_BYTES: usize = 48;
    pub const LINE_STRIDE: usize = 56;
    pub const ALPHA_MODE: usize = 60;
    pub const ENGINE_PID: usize = 64;
    pub const LATEST: usize = 128;
    pub const ENGINE_HEARTBEAT: usize = 136;
    pub const RING_FULL_SKIPS: usize = 144;
    /// One 64-bit word: low 32 bits = in-flight slot, high 32 bits = claimed slot.
    pub const READER_SLOTS: usize = 192;
    pub const RECEIVERS: usize = 200;
    pub const GATEWAY_HEARTBEAT: usize = 208;
    pub const SLOT_DESC: usize = 1024;
    pub const SLOT_DESC_SIZE: usize = 64;
    pub const DESC_SEQ: usize = 0;
    pub const DESC_TIMECODE: usize = 8;
    pub const DESC_PUBLISH_TIME: usize = 16;
    pub const DESC_GRID_INDEX: usize = 24;
}

/// Geometry of one ring.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Layout {
    pub width: u32,
    pub height: u32,
    pub fourcc: u32,
    pub fps_num: u32,
    pub fps_den: u32,
    pub slot_count: u32,
}

/// NDI FourCC values of the formats a ring can carry.
pub const FOURCC_UYVY: u32 = u32::from_le_bytes(*b"UYVY");
pub const FOURCC_UYVA: u32 = u32::from_le_bytes(*b"UYVA");
/// 8-bit B, G, R, A bytes per pixel, straight alpha. Used by the preview ring only; an NDI
/// gateway never opens such a ring (`schema/shm/v1.md` §3).
pub const FOURCC_BGRA: u32 = u32::from_le_bytes(*b"BGRA");

impl Layout {
    pub fn validate(&self) -> io::Result<()> {
        let bad = |m: &str| Err(io::Error::new(io::ErrorKind::InvalidInput, m.to_string()));
        if self.width == 0 || self.height == 0 || self.width % 2 != 0 {
            return bad("width must be even and non-zero, height non-zero");
        }
        if self.width > 8192 || self.height > 8192 {
            return bad("resolution above 8192");
        }
        if !matches!(self.fourcc, FOURCC_UYVY | FOURCC_UYVA | FOURCC_BGRA) {
            return bad("fourcc must be UYVY, UYVA or BGRA");
        }
        if self.fps_num == 0 || self.fps_den == 0 {
            return bad("frame rate must be non-zero");
        }
        if !(MIN_SLOTS..=MAX_SLOTS).contains(&self.slot_count) {
            return bad("slot_count must be 3..=8");
        }
        Ok(())
    }

    pub fn has_alpha(&self) -> bool {
        matches!(self.fourcc, FOURCC_UYVA | FOURCC_BGRA)
    }

    /// Bytes per line of the first (or only) plane.
    pub fn line_stride(&self) -> usize {
        let bytes_per_pixel = if self.fourcc == FOURCC_BGRA { 4 } else { 2 };
        self.width as usize * bytes_per_pixel
    }

    pub fn frame_bytes(&self) -> usize {
        let px = self.width as usize * self.height as usize;
        match self.fourcc {
            FOURCC_UYVA => px * 3,
            FOURCC_BGRA => px * 4,
            _ => px * 2,
        }
    }

    pub fn slot_stride(&self) -> usize {
        self.frame_bytes().div_ceil(4096) * 4096
    }

    pub fn total_bytes(&self) -> usize {
        HEADER_SIZE + self.slot_stride() * self.slot_count as usize
    }
}

/// Descriptor of a published frame.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FrameInfo {
    pub seq: u64,
    pub timecode: u64,
    pub publish_time: u64,
    pub grid_index: u64,
}

fn pack(seq: u64, slot: u32) -> u64 {
    (seq << 8) | u64::from(slot)
}

fn unpack(v: u64) -> (u64, u32) {
    (v >> 8, (v & 0xFF) as u32)
}

fn pack_reader(inflight: u32, claim: u32) -> u64 {
    u64::from(inflight) | (u64::from(claim) << 32)
}

fn unpack_reader(v: u64) -> (u32, u32) {
    (v as u32, (v >> 32) as u32)
}

/// A mapped region with typed accessors. The only place with `unsafe`.
struct Region {
    map: MmapMut,
}

impl Region {
    /// Maps `path`. With `create_len`, a missing file is created with that length and an
    /// existing file is resized to it; the caller guarantees that no reader maps it then.
    fn open(path: &Path, create_len: Option<usize>) -> io::Result<Self> {
        let mut options = OpenOptions::new();
        options
            .read(true)
            .write(true)
            .create(create_len.is_some())
            .truncate(false);
        #[cfg(windows)]
        {
            use std::os::windows::fs::OpenOptionsExt;
            // FILE_ATTRIBUTE_TEMPORARY: keep the pages in memory, avoid writing them to disk.
            options.attributes(0x100);
        }
        let file = options.open(path)?;
        if let Some(len) = create_len {
            if file.metadata()?.len() != len as u64 {
                file.set_len(len as u64)?;
            }
        }
        let len = file.metadata()?.len() as usize;
        if len < HEADER_SIZE {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "region smaller than header",
            ));
        }
        // SAFETY: the file is shared with exactly one other process that follows
        // schema/shm/v1.md. The engine resizes or resets a ring only when the gateway
        // heartbeat is stale (`Writer::open_or_create`), and the reader re-maps on a header
        // change. Plain byte access to slots is coordinated by the atomic protocol.
        let map = unsafe { MmapMut::map_mut(&file)? };
        Ok(Self { map })
    }

    fn len(&self) -> usize {
        self.map.len()
    }

    fn u32_at(&self, off: usize) -> &AtomicU32 {
        assert!(off % 4 == 0 && off + 4 <= self.len());
        // SAFETY: in bounds and 4-byte aligned (the mapping is page aligned); AtomicU32
        // has the same layout as u32, and every access to these words, from both
        // processes, is atomic.
        unsafe { &*(self.map.as_ptr().add(off) as *const AtomicU32) }
    }

    fn u64_at(&self, off: usize) -> &AtomicU64 {
        assert!(off % 8 == 0 && off + 8 <= self.len());
        // SAFETY: as in `u32_at`, with 8-byte alignment.
        unsafe { &*(self.map.as_ptr().add(off) as *const AtomicU64) }
    }

    fn bytes(&self, range: std::ops::Range<usize>) -> &[u8] {
        &self.map[range]
    }

    fn bytes_mut(&mut self, range: std::ops::Range<usize>) -> &mut [u8] {
        &mut self.map[range]
    }

    fn read_layout(&self) -> io::Result<Layout> {
        let invalid = |m: String| io::Error::new(io::ErrorKind::InvalidData, m);
        if self.bytes(0..8) != MAGIC {
            return Err(invalid("bad magic".into()));
        }
        let get = |o| self.u32_at(o).load(SeqCst);
        if get(off::VERSION) != VERSION {
            return Err(invalid(format!(
                "unsupported version {}",
                get(off::VERSION)
            )));
        }
        if get(off::HEADER_SIZE) as usize != HEADER_SIZE {
            return Err(invalid("bad header size".into()));
        }
        let layout = Layout {
            width: get(off::WIDTH),
            height: get(off::HEIGHT),
            fourcc: get(off::FOURCC),
            fps_num: get(off::FPS_NUM),
            fps_den: get(off::FPS_DEN),
            slot_count: get(off::SLOT_COUNT),
        };
        layout.validate().map_err(|e| invalid(e.to_string()))?;
        if self.u64_at(off::SLOT_STRIDE).load(SeqCst) as usize != layout.slot_stride()
            || self.u64_at(off::FRAME_BYTES).load(SeqCst) as usize != layout.frame_bytes()
            || self.len() < layout.total_bytes()
        {
            return Err(invalid("header sizes do not match the geometry".into()));
        }
        Ok(layout)
    }

    fn slot_range(layout: &Layout, slot: u32) -> std::ops::Range<usize> {
        let start = HEADER_SIZE + slot as usize * layout.slot_stride();
        start..start + layout.frame_bytes()
    }

    fn desc(slot: u32, field: usize) -> usize {
        off::SLOT_DESC + slot as usize * off::SLOT_DESC_SIZE + field
    }

    fn info(&self, slot: u32) -> FrameInfo {
        FrameInfo {
            seq: self.u64_at(Self::desc(slot, off::DESC_SEQ)).load(SeqCst),
            timecode: self
                .u64_at(Self::desc(slot, off::DESC_TIMECODE))
                .load(SeqCst),
            publish_time: self
                .u64_at(Self::desc(slot, off::DESC_PUBLISH_TIME))
                .load(SeqCst),
            grid_index: self
                .u64_at(Self::desc(slot, off::DESC_GRID_INDEX))
                .load(SeqCst),
        }
    }
}

/// The engine side: the single writer of a ring.
pub struct Writer {
    region: Region,
    layout: Layout,
    seq: u64,
    latest_slot: u32,
}

impl Writer {
    /// Opens the ring at `path`, or creates it. If a ring with the same geometry already
    /// exists (an engine restart while the gateway keeps running), the sequence number
    /// continues and the gateway's fields are kept, so the receiver sees no gap.
    /// `now` is the engine clock (100 ns ticks since the Unix epoch).
    ///
    /// If the existing ring has a different geometry, it is only recreated when no gateway
    /// has used it in the last [`GATEWAY_STALE_TICKS`]: resizing or resetting a region that a
    /// reader still maps would pull memory from under the NDI runtime.
    pub fn open_or_create(path: &Path, layout: Layout, pid: u32, now: u64) -> io::Result<Self> {
        layout.validate()?;
        if let Ok(region) = Region::open(path, None) {
            if let Ok(existing) = region.read_layout() {
                if existing == layout {
                    let (seq, slot) = unpack(region.u64_at(off::LATEST).load(SeqCst));
                    region.u32_at(off::ENGINE_PID).store(pid, SeqCst);
                    return Ok(Self {
                        region,
                        layout,
                        seq,
                        latest_slot: if seq == 0 { NO_SLOT } else { slot },
                    });
                }
                let heartbeat = region.u64_at(off::GATEWAY_HEARTBEAT).load(SeqCst);
                if heartbeat != 0 && now.abs_diff(heartbeat) < GATEWAY_STALE_TICKS {
                    return Err(io::Error::new(
                        io::ErrorKind::AddrInUse,
                        format!(
                            "ring {} is in use by a gateway with another format ({}x{}); \
                             stop that gateway first or use another ring path",
                            path.display(),
                            existing.width,
                            existing.height
                        ),
                    ));
                }
            }
        }
        let mut region = Region::open(path, Some(layout.total_bytes()))?;
        // Fresh header. Magic last, so that a reader never sees a half-written header as valid.
        region.bytes_mut(0..HEADER_SIZE).fill(0);
        let r = &region;
        r.u32_at(off::VERSION).store(VERSION, SeqCst);
        r.u32_at(off::HEADER_SIZE).store(HEADER_SIZE as u32, SeqCst);
        r.u32_at(off::WIDTH).store(layout.width, SeqCst);
        r.u32_at(off::HEIGHT).store(layout.height, SeqCst);
        r.u32_at(off::FOURCC).store(layout.fourcc, SeqCst);
        r.u32_at(off::FPS_NUM).store(layout.fps_num, SeqCst);
        r.u32_at(off::FPS_DEN).store(layout.fps_den, SeqCst);
        r.u32_at(off::SLOT_COUNT).store(layout.slot_count, SeqCst);
        r.u64_at(off::SLOT_STRIDE)
            .store(layout.slot_stride() as u64, SeqCst);
        r.u64_at(off::FRAME_BYTES)
            .store(layout.frame_bytes() as u64, SeqCst);
        r.u32_at(off::LINE_STRIDE)
            .store(layout.line_stride() as u32, SeqCst);
        r.u32_at(off::ALPHA_MODE)
            .store(u32::from(layout.has_alpha()), SeqCst);
        r.u32_at(off::ENGINE_PID).store(pid, SeqCst);
        r.u64_at(off::READER_SLOTS)
            .store(pack_reader(NO_SLOT, NO_SLOT), SeqCst);
        region
            .bytes_mut(off::MAGIC..off::MAGIC + 8)
            .copy_from_slice(&MAGIC);
        std::sync::atomic::fence(SeqCst);
        Ok(Self {
            region,
            layout,
            seq: 0,
            latest_slot: NO_SLOT,
        })
    }

    pub fn layout(&self) -> &Layout {
        &self.layout
    }

    /// Step 1 of the protocol: a slot that neither the gateway nor the NDI runtime can
    /// be reading. `None` means the ring is full; the skip is counted.
    pub fn acquire(&mut self) -> Option<u32> {
        let (inflight, claim) = unpack_reader(self.region.u64_at(off::READER_SLOTS).load(SeqCst));
        let free = (0..self.layout.slot_count)
            .find(|&s| s != self.latest_slot && s != inflight && s != claim);
        if free.is_none() {
            self.region
                .u64_at(off::RING_FULL_SKIPS)
                .fetch_add(1, SeqCst);
        }
        free
    }

    /// Payload of a slot returned by [`Self::acquire`].
    pub fn slot_mut(&mut self, slot: u32) -> &mut [u8] {
        let range = Region::slot_range(&self.layout, slot);
        self.region.bytes_mut(range)
    }

    /// Step 2b and 3: writes the descriptor and publishes the slot. Returns the sequence number.
    pub fn publish(&mut self, slot: u32, timecode: u64, grid_index: u64, publish_time: u64) -> u64 {
        assert!(slot < self.layout.slot_count);
        self.seq += 1;
        let r = &self.region;
        r.u64_at(Region::desc(slot, off::DESC_TIMECODE))
            .store(timecode, SeqCst);
        r.u64_at(Region::desc(slot, off::DESC_PUBLISH_TIME))
            .store(publish_time, SeqCst);
        r.u64_at(Region::desc(slot, off::DESC_GRID_INDEX))
            .store(grid_index, SeqCst);
        r.u64_at(Region::desc(slot, off::DESC_SEQ))
            .store(self.seq, SeqCst);
        r.u64_at(off::ENGINE_HEARTBEAT).store(publish_time, SeqCst);
        r.u64_at(off::LATEST).store(pack(self.seq, slot), SeqCst);
        self.latest_slot = slot;
        self.seq
    }

    /// Receivers reported by the gateway (0 when no gateway is attached).
    pub fn receivers(&self) -> u32 {
        self.region.u32_at(off::RECEIVERS).load(SeqCst)
    }

    pub fn gateway_heartbeat(&self) -> u64 {
        self.region.u64_at(off::GATEWAY_HEARTBEAT).load(SeqCst)
    }

    pub fn ring_full_skips(&self) -> u64 {
        self.region.u64_at(off::RING_FULL_SKIPS).load(SeqCst)
    }
}

/// A frame the reader has safely claimed.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Claimed {
    pub slot: u32,
    pub info: FrameInfo,
}

/// The gateway side (in Rust for tests and tools; the production reader is C#).
pub struct Reader {
    region: Region,
    layout: Layout,
}

impl Reader {
    pub fn open(path: &Path) -> io::Result<Self> {
        let region = Region::open(path, None)?;
        let layout = region.read_layout()?;
        Ok(Self { region, layout })
    }

    pub fn layout(&self) -> &Layout {
        &self.layout
    }

    /// Steps 1–2: claims the newest frame if its sequence number is above `last_seq`.
    pub fn try_claim(&self, last_seq: u64) -> Option<Claimed> {
        let latest = self.region.u64_at(off::LATEST);
        let slots = self.region.u64_at(off::READER_SLOTS);
        let (inflight, _) = unpack_reader(slots.load(SeqCst));
        let mut claimed = false;
        loop {
            let v = latest.load(SeqCst);
            let (seq, slot) = unpack(v);
            if seq == 0 || seq <= last_seq || slot >= self.layout.slot_count {
                if claimed {
                    // Do not leave a stale claim behind: it would block a slot.
                    slots.store(pack_reader(inflight, NO_SLOT), SeqCst);
                }
                return None;
            }
            slots.store(pack_reader(inflight, slot), SeqCst);
            claimed = true;
            if latest.load(SeqCst) == v {
                return Some(Claimed {
                    slot,
                    info: self.region.info(slot),
                });
            }
        }
    }

    pub fn frame(&self, slot: u32) -> &[u8] {
        self.region.bytes(Region::slot_range(&self.layout, slot))
    }

    /// Step 4: after the send call returned, the claimed slot becomes the in-flight slot.
    pub fn sent(&self, slot: u32, now: u64) {
        // One store: the engine can never see the slot as neither in flight nor claimed.
        self.region
            .u64_at(off::READER_SLOTS)
            .store(pack_reader(slot, NO_SLOT), SeqCst);
        self.region
            .u64_at(off::GATEWAY_HEARTBEAT)
            .store(now, SeqCst);
    }

    pub fn set_receivers(&self, n: u32) {
        self.region.u32_at(off::RECEIVERS).store(n, SeqCst);
    }

    pub fn ring_full_skips(&self) -> u64 {
        self.region.u64_at(off::RING_FULL_SKIPS).load(SeqCst)
    }
}

#[cfg(test)]
mod tests;
