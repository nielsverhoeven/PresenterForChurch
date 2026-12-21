// SPDX-License-Identifier: GPL-3.0-only
//! Background rasterisation of the text of scenes that are likely to be shown next.
//!
//! A [`Prewarmer`] owns one thread. [`Prewarmer::submit`] replaces whatever work is pending
//! (a running job is abandoned between two scenes). The thread rasterises with its *own* font
//! system (`Resources::prewarm_resources`) and stores the bitmaps in the shared raster cache,
//! locking that cache only for a lookup and an insert: a live `SetScene` never waits for it.
//! Between scenes the thread yields, so that live rendering keeps the CPU (Rust's `std` has no
//! thread priority, and `unsafe` is not allowed in this crate).

use crate::{CpuCompositor, Profile, Resources};
use pfc_ipc::v1 as pb;
use std::collections::HashMap;
use std::sync::{Arc, Condvar, Mutex};
use std::thread::JoinHandle;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

/// One output geometry to prepare for.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct PrewarmTarget {
    pub profile: Profile,
    pub width: u32,
    pub height: u32,
}

struct Job {
    scenes: Vec<pb::Scene>,
    targets: Vec<PrewarmTarget>,
}

#[derive(Default)]
struct State {
    job: Option<Job>,
    /// Counts submissions; a running job stops when it changes.
    submitted: u64,
    /// Jobs finished or abandoned.
    done: u64,
    busy: bool,
    stop: bool,
}

struct Shared {
    state: Mutex<State>,
    cv: Condvar,
}

impl Shared {
    fn lock(&self) -> std::sync::MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(|e| e.into_inner())
    }
}

pub struct Prewarmer {
    shared: Arc<Shared>,
    thread: Option<JoinHandle<()>>,
}

impl Prewarmer {
    pub fn new(res: &Arc<Resources>) -> std::io::Result<Self> {
        let shared = Arc::new(Shared {
            state: Mutex::new(State::default()),
            cv: Condvar::new(),
        });
        let worker_res = res.prewarm_resources();
        let sh = shared.clone();
        let thread = std::thread::Builder::new()
            .name("prewarm".into())
            .spawn(move || run(&sh, &worker_res))?;
        Ok(Self {
            shared,
            thread: Some(thread),
        })
    }

    /// Replaces pending work. Never blocks on rasterisation.
    pub fn submit(&self, scenes: Vec<pb::Scene>, targets: Vec<PrewarmTarget>) {
        let mut st = self.shared.lock();
        st.submitted += 1;
        st.job = Some(Job { scenes, targets });
        self.shared.cv.notify_all();
    }

    /// Waits until no job is pending or running (tests, shutdown).
    pub fn wait_idle(&self, timeout: Duration) -> bool {
        let end = Instant::now() + timeout;
        let mut st = self.shared.lock();
        while st.job.is_some() || st.busy {
            let left = end.saturating_duration_since(Instant::now());
            if left.is_zero() {
                return false;
            }
            st = self
                .shared
                .cv
                .wait_timeout(st, left)
                .unwrap_or_else(|e| e.into_inner())
                .0;
        }
        true
    }

    /// Jobs finished or abandoned so far.
    pub fn jobs_done(&self) -> u64 {
        self.shared.lock().done
    }
}

impl Drop for Prewarmer {
    fn drop(&mut self) {
        self.shared.lock().stop = true;
        self.shared.cv.notify_all();
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

fn run(sh: &Shared, res: &Arc<Resources>) {
    let mut comps: HashMap<PrewarmTarget, CpuCompositor> = HashMap::new();
    loop {
        let (job, ticket) = {
            let mut st = sh.lock();
            loop {
                if st.stop {
                    return;
                }
                if let Some(j) = st.job.take() {
                    st.busy = true;
                    break (j, st.submitted);
                }
                st = sh.cv.wait(st).unwrap_or_else(|e| e.into_inner());
            }
        };
        // Compositors of geometries that are no longer wanted are dropped (8 MB per 1080p).
        comps.retain(|k, _| job.targets.contains(k));
        'job: for scene in &job.scenes {
            for t in &job.targets {
                if sh.lock().submitted != ticket || sh.lock().stop {
                    break 'job; // replaced by a newer hint
                }
                let comp = comps.entry(*t).or_insert_with(|| {
                    CpuCompositor::new(res.clone(), t.profile, t.width, t.height)
                });
                let wall = SystemTime::now()
                    .duration_since(UNIX_EPOCH)
                    .map_or(0, |d| d.as_millis() as i64);
                comp.prewarm(scene, wall);
                std::thread::sleep(Duration::from_millis(1));
            }
        }
        let mut st = sh.lock();
        st.busy = false;
        st.done += 1;
        sh.cv.notify_all();
    }
}
