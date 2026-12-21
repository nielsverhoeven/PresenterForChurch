# Target architecture Presenter for Church

*Date: 03-11-2026. Version 1.1 (after verification of performance and licence/buildability; see "Verification"
at the bottom). Status: **for decision by Niels**.*

*This document is the final edit of three earlier architecture proposals (archived privately):*
- *the Rust-core proposal (hereafter **RK**, the winner);*
- *the C++-core proposal (**CK**);*
- *the .NET-maximal proposal (**DM**).*

*The improvements ("grafts") from two independent jury verdicts have been incorporated (§0, Appendix A and B).*

*Basis:*
- *`requirements.md` (R0–R13) and `decisions.md` (BP1, BP2, BP3, BP19);*
- *an earlier gap analysis (**FG**) and an earlier impact analysis of a .NET implementation (**IP**), both archived privately;*
- *an earlier draft plan v0.1 (**CPL**, archived privately). Strategy B from it has been superseded by BP2. The milestones up to the first
  Sunday, BP4–BP20 and the starter package remain usable.*

*Note (21-12-2026): an earlier plan to start from an existing open-source package, with that package as an interim
"bridge" host application, was dropped; PfC is built from scratch. The bridge-related parts of this document (the
interim host app, its follower API, step −1, O1–O3 as shadow deliveries) are kept in short form as a record of the
superseded plan; the technical architecture itself stands.*

**Reader's guide**

- **Markers.**
  - **[inference]** = conclusion or estimate by the editors, not directly demonstrated.
  - **[unknown]** = not established.
  - **[dk]** = domain knowledge (Dutch "vakkennis"), not verified in the sources of this research.
  - All hours, norms and dates are [inference], unless a source or measurement is given.
- **Evidence.**
  - Local sources are given as `path` + line (r.) (earlier analyses are archived privately and no longer linked); web sources as URL + date consulted (§13.2).
  - "(J1)" or "(J2)": web check by jury 1 or 2 on 03-11-2026.
  - "W…": web check by the authors of RK.
  - "(V)": web check by the verifiers on 03-11-2026 (see "Verification"). "(R)": checked by the editors themselves on
    03-11-2026.
  - What the editors read through themselves is listed in Appendix B.
- **Hours.**
  - Net hours of a single builder with AI agents, including review and testing on real hardware (convention of the earlier draft plan).
  - **The low–high band *is* the margin.** No ±50 % is added on top. "High" counts as a planning value with ≈ 90 %
    certainty (P90) [inference]; BP31/BP32 use it to test whether a milestone can be a hard one.
  - Capacity ≈ **64 net h/month** (BP3, `decisions.md` r. 13). That is 80 h/month minus maintenance of the interim package
    of 16 h/month (midpoint of 8–32). The range of 48–72 h/month is given as a sensitivity in §10.4. From O1 onward,
    production operations of PfC also come off that (§10.4).
- **Codes.**
  - R0–R13 from `requirements.md`; BP1–BP20 from CPL §2.
  - New in this document:
    - decision points **BP21–BP40** (§12). These replace BP21–BP32 of RK;
    - norms **L1–L17** (§1.2);
    - reference configurations **RC-1–RC-3** (§1.3);
    - deliveries **O1–O4** (§10);
    - spikes **S1–S3** (§11.2).
  - Working names: **PfC** = Presenter for Church; `pfc-*` = Rust crates and binaries; `Pfc.*` = .NET projects.
- No IP addresses, hostnames, licence or CCLI numbers in this document (README r. 29).

---

## Summary (1 page)

**The problem.** The impact analysis estimates D+ at 30–80 PM AI-assisted. At ≈ 64 net h/month that is
3.5–9 years (`decisions.md` r. 13). Technology does not solve that; scope and sequence do.

This target architecture serves R0 (`requirements.md` r. 8) as well as possible. It delimits an MVP and divides the
road to it into deliveries that are each usable on their own. (An earlier version kept an interim host app as a bridge running in
parallel; superseded 21-12-2026.)

**What does and does not fit in 12–18 months (honestly).** After verification and the reconciliation with IP (§10.4),
counting from the start of D+ (≈ July 2027, directly after the first Sunday):
- **O1 (Output Node: the PfC engine delivers stage and stream via NDI) fits in the order of 12–18 months.** The plan
  value is ≈ 19 months (band 13–25), with the cutting rules K0 ≈ 18 months.
- **O2 (all Sunday outputs, the interim host app operates) does not fit.** The plan value is ≈ 27 months (band 19–35).
- **The MVP (O4, host app off) does not fit either.** The plan value is ≈ 41 months (band 29–53).
- Counted from now (November 2026), ≈ 8 months are added.

Version 1.0 called O2 "11–19 months" and O4 "18–32 months". Those figures were not reconciled with IP and lacked items
(learning curve, quality harness, scaffolding, upgrades, production operations). BP31 puts the choice to you; BP32 makes
the hours a **provisional** plan value until S1–S3 provide a measured calibration factor.

**The architecture in six points.**

1. **One Rust engine owns the frame world.** `pfc-engine` runs as its own process and does:
   - GPU composition with **wgpu v30** (D3D12 / Metal / Vulkan);
   - text rasterisation;
   - media decode with FFmpeg (8.1.x or 9.0.x, BP26) and hardware acceleration;
   - audio;
   - the display outputs.

   No frame, texture handle or per-frame callback crosses the boundary to C#.
2. **C# (.NET 10 LTS) is the shell.** It holds the domain, storage, import, show logic, the Avalonia control UI, the
   ASP.NET Core server and, after the MVP, MAUI. The boundary is a **C ABI of ≈ 10 functions** with a **versioned
   protobuf schema**.
3. **NDI runs through one gateway process per NIC.** That process is called `Pfc.NdiGateway`, is written in C# NativeAOT
   and handles both sending and receiving.
   - The engine writes UYVY via an asynchronous readback ring into shared memory. **The planning basis is one memcpy**
     (≤ 0.5 ms at 1080p); zero-copy on D3D12 is a measured optimisation (G3, S1).
   - The engine wakes a separate send thread per NDI sender as soon as the readback is complete, not only in the next
     tick.

   What that delivers:
   - R6 per output, without the Advanced SDK;
   - technical isolation of the proprietary NDI runtime (the licence question itself is decided by BP29);
   - Rust needs no NDI FFI;
   - Niels' own P/Invoke layer for NDI is reused.
4. **Pixels stay on the GPU as long as possible.**
   - On Windows a decoded frame ends up in a texture without a copy. There are two candidate paths: D3D12VA, or D3D11VA
     with a shared NV12 texture. Spike S2 chooses per GPU brand.
   - The YUV conversion happens in a compute shader, before the readback.
   - The present queue is at most 1 frame. The **master output presents synchronously from the render thread**; every
     other screen gets its own present thread with a double-buffered composite.
5. **R0 is measurable.** There are norms L1–L17 on three reference configurations, with an additive step budget.
   Measurement uses a closed measurement loop (`Pfc.Probe`), PresentMon and a photodiode. CI guards this with hard gates.
6. **Every step in the build order has standalone value.** (The O1–O4 delivery steps below are the earlier bridge plan; superseded 21-12-2026, the MVP = O4 remains the goal.)
   - **O1:** the engine runs as Output Node alongside the interim host app (NDI). This is what fits in the order of 12–18 months (plan
     value ≈ 19 months after the start of D+).
   - **O2:** the engine delivers *all* Sunday outputs and the interim host app operates (plan value ≈ 27 months).
   - **O3:** the .NET control UI runs in a shadow service.
   - **O4:** the interim host app goes off; this is the MVP (plan value ≈ 41 months).

```mermaid
flowchart LR
  subgraph APP["Pfc.App — C# / .NET 10"]
    UI["Avalonia 12 control UI"]
    SHOW["Pfc.Show<br/>playlist, cues, output profiles to scene"]
    DOM["Domain and storage<br/>SQLite, bibles, CCLI"]
    SRV["Pfc.Server<br/>REST/WS"]
    CLI["Pfc.Engine.Client<br/>protobuf"]
    UI --> SHOW
    SHOW --> DOM
    SRV --> SHOW
    SHOW --> CLI
  end
  subgraph ENG["pfc-engine — Rust, separate process"]
    CORE["clock, scene, layers, output profiles"]
    TXT["text raster + cache"]
    MED["FFmpeg hw-decode"]
    GPU["wgpu v30<br/>compositor, effects, GPU YUV"]
    DISP["display windows<br/>master synchronous,<br/>present thread per other screen"]
    RB["async readback ring<br/>in shared memory"]
    CORE --> GPU
    TXT --> GPU
    MED --> GPU
    GPU --> DISP
    GPU --> RB
  end
  subgraph GW["Pfc.NdiGateway — C# NativeAOT, one per NIC"]
    TX["NDI send"]
    RX["NDI receive"]
  end
  CLI -- "C-ABI / pipe" --> CORE
  GPU -- "preview ring (shm)" --> UI
  RB -- "UYVY slots + signal" --> TX
  RX -- "UYVY slots" --> GPU
  LAU["pfc-launcher + pfc-guard"] -. "starts, supervises, last image" .-> ENG
  LAU -.-> GW
```

**Key figures.**
- **Latency at 60p** (§1.2; the norms add up from the step budget):
  - cue→flip on the master output p50 ≤ 29 ms, p99 ≤ 40 ms (≈ 2.4 frames), with independent flip;
  - cue→NDI-send p99 ≤ 35 ms (≈ 2.1 frames);
  - cue→NDI-receiver p99 ≤ 4 frames;
  - 0 unintended dropped or duplicated frames in 4 hours.
- **Recalibrated hours** (cumulative from the start of D+, including the bridge M2→M3; §10.4):
  - **O1 ≈ 855–1,595 h**, that is 13–25 months (plan value ≈ 19);
  - **O2 ≈ 1,145–2,135 h**, that is 19–35 months (plan value ≈ 27);
  - **O4 ≈ 1,695–3,165 h**, that is 29–53 months (plan value ≈ 41);
  - an estimate consistent with IP puts O4 even higher (≈ 1,600–5,800 h, §10.4).

**First step.** Three spikes S1–S3, together ≈ 110–180 h.

**Most important decision points:**
- BP21: Rust core;
- BP28: NDI gateway;
- BP29: licence of gateway and probe (additional permission or MIT);
- BP31: which delivery is the 12–18-month milestone (advice: O1);
- BP32: provisional hours budget and stop rule.

---

## 0. What this synthesis changes relative to the Rust proposal

The base design of RK stands. Both juries chose RK, with a 7.5 and a 7.0, and for the same reasons (Appendix A):
- RK has the cleanest separation between managed and native code;
- RK has demonstrable control over the present queue;
- RK makes use of the interop of wgpu v30.

The following points have been adjusted.

| # | Change | Where |
|---|---|---|
| G1 | NDI sending directly at readback completion, not "in the next tick"; full ring = measured readback pressure with controlled half frame rate | §3.2, §5.2 |
| G2 | NDI uniformly via one gateway process per NIC, in C# NativeAOT, for sending and receiving; reuse of `NdiNativeMethods.cs` | §2.4, §5.2 |
| G3 | Readback in shared memory. **v1.1:** planning basis is one memcpy; zero-copy only on D3D12 via `OpenExistingHeapFromFileMapping` (Windows build ≥ 20348) as a measured optimisation; Vulkan/Metal after the MVP | §2.5 |
| G4 | D3D11VA → GPU copy to shared NV12 → import into the wgpu D3D12 device, as an equivalent second Windows path next to D3D12VA; choice per vendor in S2 | §4.1 |
| G5 | Present thread per non-master swapchain with a double-buffered composite; the master presents synchronously from the render thread; non-master screens never block the master tick | §3.2, §5.1 |
| G6 | Text: Parley *and* `skia-safe` as equivalent candidates in S1, with text quality as the go criterion; Skottie after the MVP | §3.4 |
| G7 | `pfc-guard`: hold the last image during an engine restart | §2.1 |
| G8 | Reference configurations RC-1/2/3 with "Pilot-Sunday-max" as the R7 gate; PresentMon and photodiode as measuring instrument | §1.3, §1.4 |
| G9 | Boundary rule for Rust (the reverse triggers N1–N5): only per-frame pixel work or a measured R0 shortfall goes to Rust | §2.2 |
| G10 | Jitter discipline for the C# paths that determine latency: 0 bytes allocation in gateway and preview reader, a GC pause norm for the app, LoggerMessage generators; the own `[FrameLoop]` analyzer after the MVP | §2.6, §8.5 |
| G11 | Hours recalibrated (compositor + text, UI, learning curve). **v1.1:** reconciled with IP and supplemented (quality harness, scaffolding, upgrades, production operations); O1 is the 12–18-month milestone, O2 the next, O4 the MVP | §10 |
| G12 | Extra cutting rule: HDMI outputs later, the hall stays on the NDI→HDMI decoders | §10.5 |
| G13 | *Superseded (21-12-2026):* NDI-in of a "presentation" source from the interim host app already in O1/O2 | §10.2 |
| G14 | Media probe (`ffprobe`-like) in a short-lived helper process at import | §4.2 |
| G15 | Licence nuances: FreeType under FTL (or GPL-2.0-or-later), LGPL-shared FFmpeg as long as no encoder is needed; gateway and probe with an additional permission (GPL-3.0 §7) or as MIT from the first commit (BP29) | §9 |
| G16 | Build norm (cold CI ≤ 60 min, warm ≤ 15 min) and golden frames without a GPU | §8.3, §8.4 |

**Two grafts contradicted each other.**
- **Jury 1** wanted to keep NDI for the main NIC in the engine process, for R0: no memcpy and no extra step.
- **Jury 2** wanted NDI uniformly in a separate process: one code path, isolation of the licence and less Rust.

The synthesis chooses the **uniform gateway process, with the readback in shared memory** (G2 + G3).
- The memcpy that jury 1 wanted to avoid costs ≤ 0.5 ms at 1080p and ≤ 2 ms at 4K [inference]. That is the planning
  basis. Zero-copy on D3D12 removes it if S1 shows that it works (§2.5).
- Waking via an OS event is expected to cost microseconds, not a frame [dk]. S1 measures the wake time (norm p99
  ≤ 0.5 ms, §1.2).

The fallback is in BP28.

---

## 1. Latency and performance budget (R0)

R0 ranks above all other requirements: *"frames without stutter, minimal delay from cue to screen and to NDI, frugal
with CPU and GPU"* (`requirements.md` r. 8). The existing open-source reference implementation does not achieve that. On a CI runner with 4 cores,
CPU rasterising plus the readback of a single 4K NDI frame alone already costs p99 31.5–53.2 ms, and the readback
dominates.

### 1.1 Definitions

| Term | From | To |
|---|---|---|
| **cue→flip** (was: cue→screen) | Input event or API command in the control UI (C# timestamp `t0`, monotonic clock) | The vblank at which the first frame with that cue becomes visible on a display output. Source on Windows: PresentMon/DXGI "DisplayedTime" (QPC, same clock as `t0`). Separate for master and non-master |
| **glass-to-glass** | Visible reaction in the control UI, or `t0` via an API trigger | Photodiode **at the top** of the physical screen. Includes scanout up to the diode and the processing in the screen or projector. Reported separately, not a gate |
| **cue→NDI-send** | `t0` | **Start** of the call to `NDIlib_send_send_video_async_v2` in the send thread of that sender, with the first frame with that cue. The return of the call is logged separately |
| **cue→NDI-receiver** | `t0` | Reception of that frame in `Pfc.Probe` (cue id as NDI metadata) |
| **NDI-in→flip** | Return of `recv` in the gateway with a new frame | The vblank at which that frame becomes visible (same end point as cue→flip) |
| **video-start** | `t0` of a video cue | First video frame on an output (vblank) |
| **frame pacing** | Interval between consecutive frames per output | Deviation from the nominal period |

- **Frame periods:** 60p = 16.67 ms; 59.94p = 16.68 ms; 50p = 20.0 ms; 30p = 33.33 ms; 29.97p = 33.37 ms.
- **pilot AV chain:** it runs at 60p and 30p, not at 25/50. 50p and 25p are supported, though.
- **Transitions:** what counts there is the **start** of the transition.
- **Outside the norm:** the processing in a projector or an NDI→HDMI decoder. That is measured separately (§1.4).

### 1.2 Norms

**Budget per step** (60p, 1080p, pre-rendered slide, master output with independent flip). **Since v1.1 every L norm is
the sum of the p99s of the steps that fall within it.** In v1.0 the budget added up to more than the norm: "first present
plus one scanout" already reached ≈ 45 ms at p50 against a norm of 33 ms (verification, performance blocker).

| # | Step | p50 | p99 | Design measure |
|---|---|---|---|---|
| A | UI event → command (C#) | ≤ 1 ms | ≤ 5 ms | No I/O, storage or allocating code around the sending of a cue (§2.6; L17) |
| B | Command → engine (pipe/UDS) | ≤ 0.2 ms | ≤ 1 ms | Messages < 4 KB; assets as a path, not as bytes |
| C | Waiting for the next tick | ½ frame (8.3 ms) | 1 frame (16.7 ms) | Changes take effect at the start of a tick |
| D | Tick → flip of the master | 1 frame (16.7 ms) | 1 frame (16.7 ms) | Composition, post and present of the master fall within this frame as long as L12 is met; the flip follows on the next vblank. `desired_maximum_frame_latency = 1` sets `SetMaximumFrameLatency` on DX12, `maximumDrawableCount` on Metal and the number of images on Vulkan (J1-a). wgpu does call this "ultimately a hint … clamped" (V). That is why independent flip is a gate (§1.4) |
| D′ | Surcharge for a non-master screen | +1 frame | +1 frame | The present thread of that screen shows the most recent ready composite (§3.2) [inference] |
| D″ | Surcharge without independent flip (DWM composes) | +1 frame | +1 frame | [dk]. In that case the gate is not met |
| E | Tick → readback ready (network only) | ≈ 3–4 ms | ≤ 10 ms | GPU work of the tick (≤ L12) plus the readback copy; ring of 3 slots; sending at completion, not in the next tick (G1) |
| F | Transfer engine → gateway | ≤ 0.3 ms (1080p) | ≤ 0.5 ms (1080p), ≤ 2 ms (4K) | **Planning basis: one memcpy.** Zero-copy on D3D12 is a measured optimisation (G3, §2.5) [inference: memcpy times] |
| G | Waking the send thread (`slot_filled` → start of the call) | ≤ 0.1 ms | ≤ 0.5 ms | One send thread per sender, woken by its own OS event (§2.3, §5.2) [inference; S1 measures it under RC-2 load] |
| H | NDI encoding (SpeedHQ, on the CPU, in the runtime) | [unknown] | [unknown] | Measure in S1. This is the largest CPU item per output [dk]. Falls outside L3, inside L4 |
| I | Text raster on a cache miss | ≤ 8 ms (1080p) | ≤ 20 ms (also 4K) | On workers; pre-render the current slide ± 2 |
| J | NDI-in: copy to a slot and wake | ≤ 0.3 ms | ≤ 1 ms | 1080p UYVY = 4.1 MB per frame (§2.5) |

**Summation** [inference: arithmetic on the steps above]:

| Quantity | Steps | Sum p50 (60p) | Sum p99 (60p) | Sum p99 (30p, frame 33.4 ms) |
|---|---|---|---|---|
| cue→flip, master | A+B+C+D | 1 + 0.2 + 8.3 + 16.7 ≈ 26 ms | 5 + 1 + 16.7 + 16.7 ≈ 39.4 ms | 6 + 33.4 + 33.4 ≈ 72.8 ms |
| cue→flip, non-master | A+B+C+D+D′ | ≈ 43 ms | ≈ 56 ms | ≈ 106 ms |
| cue→flip, cache miss | A+B+I+C+D | ≈ 34 ms | ≈ 59.4 ms | ≈ 92.8 ms |
| cue→NDI-send | A+B+C+E+F+G | 1 + 0.2 + 8.3 + 3.5 + 0.3 + 0.1 ≈ 13 ms | 5 + 1 + 16.7 + 10 + 0.5 + 0.5 ≈ 33.7 ms | ≈ 50.4 ms |
| NDI-in→flip | J+C+D | ≈ 25 ms | 1 + 16.7 + 16.7 ≈ 34.4 ms | ≈ 67.8 ms |

**Targets** (proposal; to be fixed in BP33):

| # | Measured quantity | 60p / 59.94p | 30p / 29.97p | Source/remark |
|---|---|---|---|---|
| L1 | cue→flip, pre-rendered, master output, independent flip | p50 ≤ 29 ms, p95 ≤ 36 ms, **p99 ≤ 40 ms** (≈ 2.4 frames) | p50 ≤ 52 ms, p99 ≤ 73 ms | Sum A+B+C+D. Non-master: +1 frame (D′). Glass-to-glass is reported separately (§1.1). v1.0 had p99 ≤ 50 ms up to "present plus scanout"; that did not add up |
| L2 | cue→flip, cache miss | p99 ≤ 60 ms | p99 ≤ 93 ms | L1 + I (adjusted) |
| L3 | cue→NDI-send (start of the call), same clock domain as the tick | p50 ≤ 15 ms, **p99 ≤ 35 ms** (≈ 2.1 frames) | p99 ≤ 51 ms | Sum A+B+C+E+F+G. An NDI output in a different clock domain gets +1 frame of that output (§1.3) |
| L4 | cue→NDI-receiver (same LAN) | p95 ≤ 3 frames (50 ms), p99 ≤ 4 frames (67 ms) | p99 ≤ 3 frames (100 ms) | L3 + H + network + receiver; H is [unknown] until S1, so this norm does not add up yet |
| L5 | Video start, preloaded ("armed") | ≤ L1 + 1 frame | same | — |
| L6 | Video start, cold (local SSD) | ≤ 150 ms (1080p H.264), ≤ 250 ms (4K H.265); p99 ≤ 400 ms | same | — |
| L7 | Seamless loop | 0 black or duplicate frames | same | — |
| L8 | NDI-in→flip (source latency of encoder and network separately) | p50 ≤ 26 ms, p99 ≤ 35 ms | p99 ≤ 68 ms | Sum J+C+D |
| L9 | Display pacing | 0 missed vsyncs per hour; jitter p99 ≤ 2 ms on the present time | same | On macOS and Linux [unknown: measuring tool] until after the MVP (§1.4) |
| L10a | NDI timecode | Deviation 0 relative to the rational grid (n × period) | same | The engine sets the timecode itself from the grid, not from the completion time |
| L10b | NDI send jitter | σ ≤ 2 ms, max ≤ 4 ms around the average send interval | same | Sending at completion (G1) inherits the GPU variation; hence not "σ ≤ 0.5 ms around the grid" as in v1.0 [inference] |
| L11 | Unintended dropped or duplicate frames | 0 in 4 hours (RC-1), 0 in 2 hours (RC-2) | same | A repeat in a static scene does not count. **Deliberate frequency conversion counts separately**, with an expected value: 60↔59.94 ≈ 1 per 16.7 s; 30↔29.97 ≈ 1 per 33 s |
| L12 | GPU time per tick (all passes and outputs) | p95 ≤ 40 %, p99 ≤ 50 % of the period (≤ 8.3 ms) | same | Breakdown per pass in the table below |
| L13 | CPU (RC-1, 8 cores) | engine ≤ 15 %, all gateways together ≤ 25 % | same | report SpeedHQ separately |
| L14 | UI response | p95 ≤ 50 ms, p99 ≤ 100 ms | — | — |
| L15 | Recovery | Engine crash → image back in ≤ 2 s (p99 ≤ 5 s); the visible interruption is ≤ 2 frames (photodiode), with the last image held via the guard window (§2.1); on a UI crash the outputs continue uninterrupted | — | [inference: 2 frames; S3 measures] |
| L16 | 0-alloc in gateway and preview reader | 0 bytes allocation per gateway frame and per preview frame in the steady state; GC pause of the gateway p99 ≤ 1 ms | — | The cue path in the app falls under L17: protobuf messages and Avalonia events always allocate |
| L17 | GC and response of `Pfc.App` during live | GC pause p99 ≤ 2 ms (`GC.GetTotalPauseDuration` or EventPipe); step A p99 ≤ 5 ms; measured in a soak with a library of 10,000 songs | — | Verification [inference] |

**GPU budget per pass for RC-2** (p99 at 60p; [inference], to be calibrated in S1). In v1.0 there was a step norm per
composition (4K p99 ≤ 8 ms) alongside L12 per tick (≤ 8.3 ms); two 4K compositions then already exceeded L12. That is
why there is now a breakdown that adds up:
| Pass | p99 |
|---|---|
| Composition output profile "hall" (4K) | ≤ 2.0 ms |
| Composition output profile "stage" (4K) | ≤ 2.0 ms |
| Post per output (scaling, colour), 5 outputs together | ≤ 0.6 ms |
| Blit and present to 2 swapchains (4K) | ≤ 0.6 ms |
| YUV: 2× 1080p (≤ 0.2 ms each) + 1× 4K30 (≤ 0.5 ms, every second tick) | ≤ 0.9 ms |
| Video conversion 4K60 NV12/P010 → RGB | ≤ 0.8 ms |
| NDI-in 1080p: upload and conversion | ≤ 0.3 ms |
| Preview downscale (4 sources) | ≤ 0.4 ms |
| Reserve | ≥ 0.7 ms |
| **Total (L12)** | **≤ 8.3 ms** |

For RC-1 (1080p) ≤ 0.7 ms per composition applies [inference]. The engine trace reports the GPU time **per pass**
(timestamp queries), not only the total (§1.4).

For comparison with L3 and L4: in the interim host app a 4K NDI frame already costs ≥ 2 frames at 60p, even before
encoding.

### 1.3 Frame pacing, clock and reference configurations

**Clock model: one clock domain per output** (v1.1). 
- **Display outputs** run on their own vsync. The **render tick** comes from the master output.
  - On Windows the tick comes from the frame-latency waitable object of the master swapchain (via `hal`), with the DXGI
    frame statistics (QPC) as timestamp. `IDXGIOutput::WaitForVBlank` is the alternative [dk]. The return of the
    acquire is *not* a reliable tick source: that behaviour differs per backend (on Vulkan per driver, on Metal
    `nextDrawable` returns as soon as a drawable is free) [dk].
  - On macOS and Linux the tick source is [unknown] until RC-3.
- **NDI outputs** have an **internal rational clock** (60000/1001 etc.). Three cases:
  - **Same family as the master** (for example master at 59.94 Hz and NDI at 59.94 or 29.97): the NDI output sends on
    every (n-th) render tick. The timecode comes from the rational grid (n × period) and is therefore exact (L10a). The
    send moment follows the vsync (L10b).
  - **Different family** (for example master at 60.00 Hz, NDI at 59.94): an NDI tick in the engine picks the most
    recent ready UYVY slot per rational period. That gives expected repeats or skips (L11, counted separately) and +1
    frame of latency for that output (L3).
  - **Network outputs only:** the internal rational clock is the render tick.
- NDI frames get the rational frame rate of their output. The interim host app cannot do 29.97/59.94 at present.
- The engine paces itself: `clock_video` and `clock_audio` are off (§5.2).
- An integer time base applies everywhere.

**Rules.**
- **Media cadence, deterministic on PTS**:
  - 25p on 50p: exactly 2×;
  - 24p on 60p: fixed 3:2 pattern;
  - 29.97 on 30: one repeat per ≈ 33 s, which is logged.
- **Lower frame rate from the same clock.** A 30p NDI output from a 60p clock renders on every n-th tick. If 59.94 and
  60.00 are mixed, that gives controlled repeats, ≈ 1 per 16.7 s (≈ 108 per 30 min, ≈ 430 per 2 hours) [inference]. The
  configuration check warns about this and proposes setting the monitors to 59.94 Hz.
- **Static scene.** No new composition follows; the gateway resends the last UYVY buffer.
- **No receivers.** An output without NDI receivers skips conversion and readback
  (`NDIlib_send_get_no_connections`). The interim host app already does this.
- **A/V sync for media: ± 1 frame.** For picture without sound the video clock leads, for video with sound the audio
  clock [dk; S2 confirms the choice].

**Reference configurations** (G8):

| Code | Contents | When met | Source |
|---|---|---|---|
| **RC-1 Pilot-Sunday** | 2× HDMI 1080p60 (hall, stage) + 3× NDI 1080p (stream 60p, hall decoders 30p, stage) + background video 1080p60 H.264 with hw decode + 1× NDI-in 1080p (presentation source in the bridge phase) | O2 and O4 | — |
| **RC-2 Pilot-Sunday-max (R7 gate)** | 2× display 4K at 59.94 Hz + 2× NDI 1080p59.94 + 1× NDI 4K29.97 + 4K H.265 loop + text with transition, lower third and stage + 1× NDI-in 1080p59.94. One clock family, so that L11 = 0 is unambiguous. Variant **RC-2-mixed** (displays at 60.00 Hz) only measures that the conversion repeats have the expected value | Measured on the production PC before O2 acceptance | verification |
| **RC-3 portability** | 1× display 4K30 + 1× NDI 4K30, on Apple Silicon and on Linux/X11 | Smoke test and golden frames in the MVP; performance certification afterwards | — |
| Stretch (after the MVP) | 4× 4K60 mixed (display, NDI, DeckLink) | Measure, not a requirement | — |

**Bandwidth as justification.**
- A 4K frame is 33.2 MB in RGBA8 and 16.6 MB in UYVY.
- YUV before the readback halves the readback at 4K60 from ≈ 2.0 to ≈ 1.0 GB/s.

### 1.4 Measuring

| Instrument | What | Where and when |
|---|---|---|
| **Engine trace** | Per frame `{frame_id, tick, cue_ids, cpu_prepare_µs, gpu_µs per pass (timestamp queries), readback_ready, present_time}` in a ring. Goes as an event to C# and as CSV/Chrome-trace JSON to disk. Tracy (BSD-3) in dev builds | Always. A regression > 10 % breaks the nightly build |
| **Gateway trace** | Per sender: `slot_filled`, `send_start`, `send_return`, number of receivers and wait time per slot. From this follow the wake time (step G) and the duration of the call | Always |
| **`Pfc.Probe` (closed loop)** | Sends the cue itself via the API and receives all own NDI sources. Cue id and frame counter are in every frame as NDI metadata, and in test mode also as a pixel marker. Measures L3, L4, L10 and L11 | On the same PC (one clock) and on a second PC (round trip). In C#; reuses the interop of the gateway |
| **Present statistics** | **Windows:** DXGI frame statistics and **PresentMon** ("DisplayedTime" and "PresentMode"). **Hard gate per output: PresentMode = "Hardware: Independent Flip"**; if that fails, D″ applies (+1 frame). **Vulkan:** `VK_EXT_present_timing` if available (released in Vulkan 1.4.335, 28-11-2025; initially only in an NVIDIA beta driver; Mesa [unknown]) or `VK_GOOGLE_display_timing`; otherwise `VK_KHR_present_wait` plus a CPU timestamp, with known inaccuracy (scheduler jitter). For that, `pfc-gpu-interop` creates the Vulkan device via `hal` with these optional extensions, with a fallback. **Metal:** `presentedTime`, provided the `MTLDrawable` is reachable via `hal` [unknown]. wgpu v29/v30 has no present-timing API (V). **Consequence:** L1 and L9 are [unknown: measuring tool] on macOS and Linux until after the MVP; there the photodiode is the only source (BP30, RC-3) | L1 and L9; S1 and S3 |
| **Photodiode / 240 fps camera** | Glass-to-glass on a physical screen, with the diode at the top, including scaler, with a blink field in test mode. Also the interruption on an engine restart (L15) | Per release and per hardware change |
| **Reference swapchain** | A bare D3D12 swapchain with waitable object and maximum frame latency 1, on the same PC and monitor. Measures cue→flip without wgpu | Once in S1, and again at a wgpu upgrade. Without this reference the no-go on present latency does not apply (§11.2) |
| **HDMI capture back to NDI** | Via an existing HDMI→NDI encoder | Per release |
| **Scenarios as code** | `scenario/rc1-service.yaml` (song, bible, video, lower third, cut/dissolve, 2 hours), with RC-2 as the heavy variant. Also runs as a **baseline measurement on the interim host app** | Nightly on the self-hosted pilot test PC; soak weekly for 4 hours |

---

## 2. Layers and the managed ↔ native boundary

### 2.1 Process model

| Process | Language | Contents | Why |
|---|---|---|---|
| **`Pfc.App`** | C# (.NET 10, JIT + ReadyToRun) | Avalonia control UI, `Pfc.Show`, domain, storage, import, `Pfc.Server` (in the MVP in the same process), `Pfc.Engine.Client` | Productivity and AI support; no frame path |
| **`pfc-engine`** | Rust | Clock, scene, compositor, text raster, decode, audio, display windows, readback rings, preview ring | R0 |
| **`Pfc.NdiGateway`** (one per NIC) | C# NativeAOT | NDI send and receive, discovery, groups; later OMT | R6 per process via `NDI_CONFIG_DIR`; the proprietary runtime stands apart (§9) |
| **`pfc-launcher`** with **`pfc-guard`** | Rust (small) | Starts and supervises engine, gateways and app; passes on the wake fds (§2.3); keeps a guard window with the last image under the engine window per display output | L15 |
| **`Pfc.MediaProbe`** | C# + FFmpeg, short-lived | Analysis of a media file at import | A corrupt file never touches the engine |

**Authority over state.**
- `Pfc.Show` is the source of truth.
- The engine retains the last applied on-air snapshot and shows it if the connection drops.
- After a reconnect or restart the app sends `SetFullState`. That is idempotent.

**What happens on a crash.**
- **App crash.** Engine and gateways keep running with the last image. The new app gets the state back.
- **Engine crash.** The windows and swapchains belong to the engine process; if it dies, they vanish at once. That is
  why one mechanism was chosen (v1.1):
  - **Guard window per output.** At start-up `pfc-guard` creates, per display output, its own borderless fullscreen
    window on the same monitor, **directly below** the engine window in the z-order. It shows static content: the most
    recently composed full frame, which the engine writes to a shared segment per output on every content change (not
    per frame). If the engine drops out, the guard window is already visible; nothing has to be created.
  - **Not chosen:** the guard owns the windows and the engine presents into them. A swapchain on the window of another
    process is not reliable on Windows [dk], and it makes the guard part of the frame path.
  - **Risk:** a permanent underlying window can affect independent flip or composition [unknown]. S3 uses PresentMon to
    measure that the engine output stays on "Hardware: Independent Flip" in normal operation, and uses the photodiode to
    measure the interruption on a crash (target ≤ 2 frames, L15).
  - The gateways keep resending the last UYVY frame, so that NDI receivers do not fall to black.
  - The restart takes ≤ 2 s (L15).
- **Gateway crash.** The launcher restarts only that gateway. The engine notices an empty ring and keeps rendering.

### 2.2 What belongs where: the boundary rule (G9)

**Rule.** A component goes to Rust **only** in one of these three cases:
- (a) it touches pixels or GPU work per frame;
- (b) it needs the GPU device of the engine;
- (c) a measurement with `Pfc.Probe` shows that C# does not meet the R0 norm.

Everything outside that stays C#. The rule is the reverse form of the measurable triggers N1–N5 of DM.
That keeps the Rust surface and the learning curve small.

| Measurable trigger to move C# code to Rust | Threshold (reproducible twice on the pilot PC) |
|---|---|
| T1 GC jitter in a C# process in the latency path | GC pause p99 > 1 ms in the gateway or > 2 ms in the app (L16, L17), or > 1 missed frame per 4 hours due to GC |
| T2 CPU time of C# orchestration per frame | > 1 ms per frame at RC-2 |
| T3 A pixel loop on the CPU is needed | > 0.5 ms per frame. First try with a compute shader |

| Layer | Language | Contents |
|---|---|---|
| Domain and storage | C# | Library, songs, bibles, playlists, presentations, themes, output profiles, stage layouts and CCLI log; SQLite; importers |
| Show logic | C# | Live state, preview/take, layer status, transition choice and timers. Translates into **declarative scenes** |
| Control UI | C# (Avalonia 12) | Screens and input. Thumbnails come from the engine (WYSIWYG) |
| Server | C# (ASP.NET Core) | REST/WS, tokens, stage web view; contracts shared with MAUI |
| NDI/OMT gateway | C# NativeAOT | Network senders and receivers. No pixel work, only passing on buffers |
| Engine | Rust | Everything that happens per frame: composition, text raster, decode, audio, screens, readback and measurement points |
| DeckLink shim (after the MVP) | C++ (small) | The COM/C++ SDK behind a C API, in its own gateway process (§2.4) |

**Rule across the boundary.**
- No frame, texture handle or per-frame callback goes to C#.
- C# steers declaratively, for example "layer Slide gets cue X with output profile Y, dissolve 0.5 s".
- The engine gives back:
  - events: status, statistics, media position, thumbnails ready;
  - preview frames via shared memory.

### 2.3 The C ABI and the schema

These rules follow the earlier Rust-core proposal (RK):
- only POD types, explicit lengths, opaque handles and error codes;
- panics are converted into an error code with `catch_unwind`;
- the header comes from `cbindgen` and is compared in CI with the C# `[LibraryImport]` declarations;
- no C++/CLI.

```c
/* pfc_engine.h — ABI v1 (major.minor; a major break refuses to load) */
typedef struct PfcEngine PfcEngine;
uint32_t pfc_abi_version(void);
int32_t  pfc_engine_create(const uint8_t* config_pb, size_t len, PfcEngine** out);
int32_t  pfc_engine_submit(PfcEngine* e, const uint8_t* command_batch_pb, size_t len);
int32_t  pfc_engine_poll_events(PfcEngine* e, uint8_t* buf, size_t cap, size_t* written);
int32_t  pfc_engine_set_event_signal(PfcEngine* e, void (*signal)(void* user), void* user); /* only "something is there" */
int32_t  pfc_engine_open_ring(PfcEngine* e, uint32_t ring_id, uint8_t* info_pb, size_t cap, size_t* written);
int32_t  pfc_engine_render_offline(PfcEngine* e, const uint8_t* req_pb, size_t len); /* thumbnails, export */
const char* pfc_last_error(void);   /* thread-local */
void     pfc_engine_destroy(PfcEngine* e);
```

- **The content is in the schema** `schema/engine/v1/*.proto`, not in the ABI.
  - Types: Scene, Layer, Cue, Output profile, Output, Theme, TextBlock, MediaRef, Transition and Effect.
  - Events: FrameStats, OutputStatus, MediaStatus and Error.
  - Fields are only added, never renumbered. Every state has a `revision`.
  - Protobuf (`prost`, Apache-2.0 (V); `Google.Protobuf`, BSD-3) [dk].
  - **Cue path without unnecessary allocation.** The app path reuses protobuf message objects (`Clear()` plus
    `WriteTo(Span)`), or uses a fixed struct message for "Go/Next/Clear". Zero bytes is not a requirement here (L17).
  - FlatBuffers is an alternative. That choice is about the build chain, not about speed. In Rust and C#
    protobuf is the simplest (BP34).
- **Transport.** The same messages go:
  - in-process via P/Invoke, for tests and headless measuring;
  - over a named pipe or Unix socket to the engine process, in production.
- **Threading.**
  - `submit` may be called from any thread.
  - The engine processes commands in order, at the start of a tick.
  - The signal callback only wakes a waiting C# task.
- **Gateway protocol.** This is not an ABI but a **shared-memory contract**: `schema/shm/v1.md` plus a Rust and a C#
  implementation of the header.
  - The ring header contains: version, slot status (free/filled/in use) via atomics, sequence number, format,
    resolution, rational frame rate, timecode, `cue_id` and `frame_id`.
  - **Waking per OS**, with **one wake object per NDI sender** (not per gateway):
    - Windows: a named auto-reset event;
    - Linux: an `eventfd` that the launcher passes to engine and gateway at start-up (`eventfd` has no name, so pass it
      at start-up or via a Unix socket with `SCM_RIGHTS`);
    - macOS: a pipe or kqueue fd that the launcher passes on. `eventfd` does not exist there, and `sem_timedwait` is
      missing [dk].
  - The wake time (`slot_filled` → start of the call) has a norm: p99 ≤ 0.5 ms under RC-2 load (step G, §1.2; S1
    measures it in the gateway trace).
  - Both sides are fuzzed (§8.5).
  - **Design for a possible licence boundary (BP29).** The shm contract becomes a published, generic frame-transport
    format, usable by any producer, and not an intimate internal structure of the engine [inference, to be tested
    legally].

### 2.4 In-process or separate process

| Component | Default | Alternative |
|---|---|---|
| `pfc-engine` | **Separate process** (BP23) | In-process for tests, headless measuring and golden frames |
| NDI | **Gateway per NIC** (BP28); with one NIC that is one gateway | NDI in the engine for the main NIC, with a helper only for an extra NIC. Fallback if S1 rejects the gateway |
| `Pfc.Server` | In the app process (MVP) | Own process. Reconsider in the MAUI phase (BP36) |
| DeckLink (after the MVP) | **Own process** (`pfc-decklink-gateway` around the C++ shim), frames via the same shm contract as NDI. That way the proprietary Desktop Video runtime never loads into the GPL engine process, just as with NDI (§5.2) | Dynamic loading in the engine, only if a measurement requires it, with the same additional permission as for NDI (BP29) |
| FFmpeg decode | In the engine, because zero-copy requires the same device | — |
| Media probe at import | Short-lived helper process | — |

### 2.5 Frames across process boundaries

- **Inside the engine** everything stays on one GPU device in one process: decode → composition → screens. No GPU
  interop between processes is needed there.
- **Engine → gateway (sending).** G3 applies here, as revised in v1.1.
  - **Planning basis: map buffer plus one memcpy** to the slot in shared memory (1080p 4.1 MB; 4K 16.6 MB).
    Budget ≤ 0.5 ms (1080p) and ≤ 2 ms (4K), step F in §1.2. BP28 and L3 depend only on this.
  - **Zero-copy is a measured optimisation, in the MVP only on D3D12.** The compute pass then writes UYVY/UYVA directly
    into a heap on the shared memory.
    - The right API is `ID3D12Device3::OpenExistingHeapFromFileMapping`, with the handle from `CreateFileMapping`.
      Version 1.0 named `OpenExistingHeapFromAddress`; that wraps a `VirtualAlloc` region and is not meant for sharing
      between processes (V).
    - **Caveat (R).** Microsoft *also* describes `OpenExistingHeapFromFileMapping` as a "special-purpose diagnostic heap
      in system memory". The write performance of the GPU to such a heap is therefore [unknown], and the path may not be
      intended for production.
    - **OS requirement:** at least Windows 10 build 20348 (R), in practice Windows 11. The build of the production PC is [unknown] (§12, to be supplied).
    - wgpu v30 has no API for host-memory import (V). It therefore goes through `wgpu::hal` in `pfc-gpu-interop`, with
      its own synchronisation.
  - **Vulkan** (`VK_EXT_external_memory_host`) **and Metal** (`newBufferWithBytesNoCopy`) are MVP-plus. With Vulkan an
    implementation may refuse the import "due to additional platform-specific restrictions" (V); whether memory from
    `shm_open`/`mmap` is accepted everywhere is [unknown]. In addition, the `VULKAN_EXTERNAL_MEMORY_*` feature flags
    disappear in wgpu "Unreleased" (V): churn in precisely this corner.
  - S1 measures per vendor (NVIDIA, Intel, AMD): whether the D3D12 import works, the write bandwidth of the compute
    shader to that heap, and the read speed of the CPU in the gateway, next to the memcpy path.
  - At readback completion the engine sets the slot status to "filled" and wakes the send thread of that sender. That
    thread immediately calls `send_video_async_v2`, with a pointer into the slot.
  - The ring has ≥ 3 slots, because async send holds the buffer until the next call.
- **Gateway → engine (receiving).**
  - The gateway copies the received UYVY frame into a slot. The engine uploads it in the next tick and converts it in the
    input shader.
  - Cost: one memcpy (1080p60 UYVY ≈ 250 MB/s) and no extra frame [inference].
  - This deliberately deviates from which wants inputs without a process boundary. If this does not meet L8,
    NDI receiving moves to the engine (BP28).
- **Preview to the UI**.
  - For each requested source a frame of 640×360 or 960×540 BGRA goes into a ring with three buffers and a seqlock.
  - Avalonia copies that to a `WriteableBitmap`.
  - Cost: ≈ 120–240 MB/s memcpy with 4 sources, the same on all three OSes.
  - A full-resolution preview without a copy comes later. On macOS that is not possible as long as Avalonia has no
    IOSurface import (issue #9925, W18).
- **Implementation.** `CreateFileMapping` or `shm_open` + `mmap`. In C# that is `MemoryMappedFile`, with `unsafe`
  access only in `Pfc.Interop.*` [dk].

### 2.6 Jitter discipline in the C# shell (G10)

The latency path runs through three pieces of C#:
- the cue handling in `Pfc.Show` and `Pfc.Engine.Client`;
- the reader of the preview ring;
- the gateway.

The following rules apply to them:

- **0 bytes allocation** in the steady state, **only for the gateway and the preview-ring reader** (L16).
  - What is allowed: pre-allocated structs, and framebuffers in `NativeMemory`.
  - What is not allowed: LINQ, closures, `async`/`await`, string interpolation and boxing.
  - Enforced with:
    - in the MVP: a CI measurement with `GC.GetAllocatedBytesForCurrentThread()` and a list of banned APIs
      (`BannedApiAnalyzers`) [dk];
    - after the MVP: an own **`[FrameLoop]` Roslyn analyzer**.
- **The cue path in `Pfc.App`** cannot reach 0 bytes: `Google.Protobuf` messages are classes and Avalonia input runs via
  `RoutedEventArgs` objects. The real risk is a GC pause within the budget of step A. L17 applies to that (GC pause
  p99 ≤ 2 ms during live), plus reuse of message objects (§2.3).
- **Logging** via **`LoggerMessage` source generators**, outside the frame path.
- **The gateway** gets:
  - **NativeAOT** and the workstation GC, with `ConcurrentGarbageCollection=true` fixed in the project and checked in
    CI;
  - `GCSettings.LatencyMode = SustainedLowLatency` during live. That mode only works with background GC on and only
    suppresses foreground gen2 collections; gen0 and gen1 pauses remain (V: learn.microsoft.com, GC latency modes). The
    real measure therefore remains 0-alloc;
  - MMCSS ("Playback") on Windows [dk].
- **The UI thread** never does I/O or storage around a cue. Saving happens asynchronously, after sending.
- **The engine has no GC.** Jury 1 warned that the GC of DM is stop-the-world: allocations elsewhere also pause the
  render thread. Here that affects only the gateway, and it does no content work.

---

## 3. Render engine

### 3.1 GPU API
| Option | Verdict | Evidence |
|---|---|---|
| **wgpu v30, pinned (chosen)** | One API on D3D12 / Metal / Vulkan. WGSL is translated via naga to HLSL/MSL/SPIR-V. Precisely the interop that this work requires: `create_texture_from_hal` with `initial_state` (zero-copy video import), `texture_from_dmabuf_fd`, DX12 `with_plane_slice` for NV12/P010, foreign fences/semaphores, `MTLSharedEvent` and HDR colourspace. Control over the present queue (§1.2) | W1, W2; confirmed by J1 in the CHANGELOG (v30.0.0, 01-07-2026) |
| Dawn (C++) + Skia | No control over the frame latency on the surface; no semver (pin on a Chromium branch); heavy CMake/vcpkg build on 3 OSes | — |
| Raw Vulkan (in C# or via ash) + MoltenVK | Hand-written synchronisation is error-prone for AI code; on macOS a translation layer | — |
| Native per OS (D3D12 / Metal / Vulkan) | 3× the backend work; not maintainable for a single builder | — |

**Choice (BP22).**
- wgpu is pinned to one major (now v30.0.x).
- An upgrade happens at most twice a year, in its own PR, with the golden-frame suite as a safety net.
- All use of `wgpu::hal` sits in one crate (`pfc-gpu-interop`).
- On Linux Vulkan 1.2+ is the minimum requirement. There is no GL fallback.

### 3.2 Render path per tick

```
1.  Apply commands (scene diff) → update layers
2.  Prepare content: text textures from the cache (raster on workers), pick media frames on PTS,
    upload input frames from the gateway slots
3.  Per unique (output profile, resolution): composition pass over the layers, with transitions and effects
4.  Per output: post pass (scale/crop, colour correction; later edge blend and corner pin)
5a. Master screen: the render thread blits the composite itself to the master swapchain and presents (synchronously)
5b. Other screens: the composite goes into the free half of a double buffer per (output profile, resolution);
    the "latest ready" index is set atomically after the submit; the present thread of that screen reads only
    that ready buffer (non-blocking, G5)
5c. Network: compute pass RGBA → UYVY/UYVA (later v210, P216) → readback to a slot (memcpy basis, §2.5) → submit.
    A fence-wait thread marks the slot as "filled" and wakes the send thread of that sender directly (G1).
    If the ring is full: "readback pressure" counter +1 and that output goes in a controlled way to half frame rate;
    the tick never waits.
6.  Write the preview ring (downscale pass); record measurement points
```

**Threads.**
- A control thread processes the commands.
- A render thread owns the device and the queue, and presents the master.
- A worker pool rasterises text and decodes images.
- Every media item has its own decode thread.
- Every non-master swapchain has its own present thread.
- A fence-wait thread follows the readbacks; an NDI tick for outputs in a different clock domain (§1.3).
- An audio thread handles the sound.

**Present threads** (revised in v1.1). In v1.0 a separate present thread also fetched the swapchain texture for the
master and blitted "the ready texture". That cost an extra frame (at vsync V(k+1) that thread shows the composite of
tick k, visible at V(k+3) instead of V(k+2)), gave a race on a single composite texture, and made the tick phase depend
on the acquire behaviour per backend (verification, performance) [inference].
- **Master synchronous.** The render thread waits at the start of the tick for the tick source (§1.3), renders, blits to
  the master swapchain and presents. That keeps cue→flip within step C + D (§1.2).
- **Non-master screens decoupled.** Their present thread acquires, blits the most recently ready half of the double
  buffer and presents. That costs +1 frame (D′ in §1.2) and never blocks the master tick.
- **Shared queue.** In wgpu v30 `SurfaceTexture::present()` has been replaced by `Queue::present(surface_texture)` (V).
  All presents therefore run over the queue of the render thread. If a driver under Fifo blocks in `vkQueuePresentKHR`
  while a queue lock is held (usual on Vulkan/Linux [dk]), one screen can block the others [unknown]. Mitigation:
  Mailbox for non-master screens where available; S3 tests "a blocking present of screen B does not delay screen A" on
  Windows **and** on Linux/Vulkan (X11).
- Cost: one blit per screen per frame, plus a second composite buffer per (output profile, resolution) [inference; S3 tests it].

**Frugality (R0).**
- Outputs with the same output profile and resolution share the composition.
- Layers that do not change are not recomposed (dirty tracking).
- With a static scene there is no composition (§1.3).

### 3.3 Compositor and layer model

This is a fixed stack, from bottom to top: Background colour, Video input, Media, Slide, Announcement, Overlay, Message, Mask (plus Lower third between Slide and Announcement).

| # | Layer | Contents | MVP |
|---|---|---|---|
| 0 | Background colour | solid colour / black | yes |
| 1 | Video input | camera or an NDI source | camera after the MVP |
| 2 | Media | background video, still, loop | yes |
| 3 | Slide | song text, bible text, presentation page | yes |
| 4 | Lower Third / Captions | name and function, subtitles | yes (lower third) |
| 5 | Announcement | announcements (image or PDF page) | yes |
| 6 | Overlay | logo, clock, badge | basic |
| 7 | Message | short message over everything | yes |
| 8 | Mask | cut-out per output | after the MVP |
| — | Audio | non-visual | media audio yes |

**Per layer:** one active cue, one incoming cue and a transition state (A/B).

**Output profiles per output.** An output profile is:
- the set of layers that an output shows;
- style overrides per layer (theme, position, scale);
- a transformation.

Examples of output profiles:
- *hall*: everything;
- *stream*: without Background colour, with alpha for key;
- *stage*: a stage layout instead of Slide;
- *director*: multiview, after the MVP. For that the sources are internal textures, so no NDI loop is needed.

### 3.4 Text (G6)

**Two candidates.** Spike S1 decides between these two (BP24).
| | (a) Parley + HarfRust + CPU raster | (b) `skia-safe` as CPU text raster |
|---|---|---|
| Layout and shaping | Parley (Apache-2.0/MIT), HarfRust shaping, `fontique` fallback, UAX #14, ICU4X data (W22) | SkParagraph, HarfBuzz, ICU (skunicode) |
| Maturity | 0.x crates; maturity [unknown] | Mature |
| Build | Pure Rust, light | Heavier; skia-safe supplies prebuilt binaries [dk]. FreeType under FTL (§9) |
| Extra | — | Opens up Skottie for lower thirds and Lottie after the MVP |

**Go criterion in S1.**
- **Test set:** golden frames of ≥ 30 real songs from the legacy import.
- **What is tested:**
  - diacritics;
  - long lines and line breaking;
  - autofit;
  - outline and shadow.
- **Judgement:**
  - Niels and the technology team assess visually against the output of the interim host app;
  - the raster time is ≤ 8 ms at 1080p.
- **Decision rule:** if both are equivalent, (a) wins, because the build is lighter. If (a) drops out on quality, (b)
  becomes the choice.

**Working method, the same for both candidates**:
- **Rasterise on the CPU**, in worker threads, to RGBA8 premultiplied textures. That happens once per (slide, output profile,
  resolution). Established commercial software also rasterises text to a bitmap.
- **On the GPU** scrolling, lower-third animations and scaling happen, via transformations.
- **Pre-rendering:** the current slide ± 2, plus the first slide of the next playlist item.
- **Fonts:** system fonts plus Noto Sans/Serif (OFL-1.1) as a broad fallback, instead of Unifont
. At import, missing fonts are shown and can be replaced.
- **Formatting:** autofit, outline, shadow (as a blur pass), line height; ligatures on by default.
- **WYSIWYG:** thumbnails and the previews in the editor come from the same engine (`pfc_engine_render_offline`).

### 3.5 Effects and transitions as data

Effects and templates are data:
- **Files:** a JSON descriptor, a WGSL shader and a parameter schema.
- **Uniform ABI:** fixed, with `@group(0)` for frame and transition, `@group(1)` for general effect values and
  `@group(2)` for the `variables`.
- **Validation:** shaders are validated with naga, at load time and in CI for all three backends.
- **Pipelines:** these are cached at start-up. During a service there is no runtime compilation.
- **MVP set:**
  - transitions: cut, dissolve, fade-through-color, wipe, push and zoom;
  - effects: background blur, colour adjustment and chroma/luma key.
- **Extending** afterwards requires no code change.

### 3.6 Colour management

- **v1: SDR Rec.709, 8-bit, premultiplied alpha.**
  - The working space is gamma-encoded.
  - Blending is deliberately **not** linear as DM proposes. Linear blending gives dissolves and
    anti-aliasing that deviate from the usual look (J1).
- **Working format as a parameter.** Later `Rgb10a2` or linear `Rgba16Float` is possible; wgpu v30 has HDR surface
  colourspaces (W2). NDI 6 knows P216/PA16 (BP35).
- **YUV conversion on the GPU before the readback**:
  - BT.709 limited range, 4:2:2 with chroma averaging;
  - output formats: UYVY, UYVA and later v210/2vuy and P216.
- **Inputs**, the opposite direction:
  - NV12/P010 → RGB in the shader;
  - the variant is chosen on `color_range/primaries/trc` of the frame.

---

## 4. Media pipeline

### 4.1 Decode and hwaccel per OS

**FFmpeg as a library, 8.1.x or 9.0.x** (W3). On 03-11-2026 9.0.2 "Lei" (18-09-2026) and 8.1.3 "Hoare" (21-09-2026) are
the newest stable releases (R: ffmpeg.org/download.html). Version 1.0 named only 8.1; the choice is now in BP26, with as
criteria the status of d3d12va/AMF and the availability of pinned LGPL-shared builds.
- Via an own thin binding: `pfc-ffmpeg-sys` (`bindgen` on the pinned headers; the generated bindings are checked in).
- On top of that a small safe layer: `pfc-media`.
- Why no existing crate: `ffmpeg-next` is in maintenance mode and `rsmpeg` names only FFmpeg 6/7 (W8, W9; BP25). With
  9.0 as a possible pin, "`ffmpeg-next` up to 8.0" weighs less than in v1.0, but the argument of full hwaccel access
  remains.
- Build: **LGPL-shared** (BP26). For Windows and Linux pinned third-party builds exist (BtbN: `win64-lgpl-shared` and
  `linux64-lgpl-shared` for n8.1 and n9.0, R: GitHub API 03-11-2026); macOS is built ourselves (§8.2).

| OS | Path A | Path B | Zero-copy to wgpu | MVP |
|---|---|---|---|---|
| **Windows** | **D3D12VA** on the D3D12 device of wgpu | **D3D11VA** on a D3D11 device on the same adapter → **GPU copy** to a shared NV12 texture (decoder texture arrays cannot be shared [dk]) → NT handle + shared fence → `OpenSharedHandle` on the wgpu D3D12 device | Both via `create_texture_from_hal` (+ `initial_state`) and `with_plane_slice` per plane (wgpu v30, W2) | **Yes**; S2 chooses per vendor (BP27) |
| Linux | VAAPI (Intel, AMD) | NVIDIA: Vulkan Video of NVDEC | Later VAAPI → DMA-BUF → `texture_from_dmabuf_fd` | Copy-back |
| macOS | VideoToolbox | — | Later IOSurface → `CVMetalTextureCache` → hal-Metal | Copy-back (S2 does a trial) |
| All | Software (FFmpeg) | — | Upload of planar YUV | Always, as fallback |

**Why two Windows paths (G4).**
- **D3D11VA** is the path of Chromium (FFmpeg with `--enable-d3d11va`).
- **D3D12VA** saves the GPU copy, because there is only one device. It has been in FFmpeg **since FFmpeg 7.0** (V:
  FFmpeg changelog, "version 7.0"; v1.0 wrongly said 6.1).
- **AMD risk.** AMD decode via D3D12 required a "reference-only" mode (J1-c, March 2025). That was committed in April
  2025 ("avcodec/d3d12va_decode: enable reference-only mode", V) and is therefore in 8.0, 8.1 and 9.0. The risk is no
  longer "feature missing", but "stability and memory use on AMD unproven". S2 measures that, and records which AMD
  generation (Decode Tier 1 or 2) was tested.
- **Decision in S2 per vendor**, measured on 4K60 H.265:
  - D3D12VA where it is stable;
  - otherwise D3D11VA.

**Rules.**
- **Copy-back** (GPU → CPU → GPU) is available everywhere. For 1080p it probably suffices, for multiple 4K streams it
  does not.
- **Switch per media item:** **Automatic / Off** for hardware decode. For a profile that the hardware cannot handle, the
  fallback follows automatically.
- **Releasing decoder surfaces** happens in fence order, never earlier.

### 4.2 Import and analysis (G14)

- At import `Pfc.MediaProbe` runs as a short-lived helper process. It reads codec, duration, resolution, alpha and
  hw-decodability.
- The result goes into a catalogue in SQLite (path, hash, duration, codec).
- A corrupt file thus crashes the helper process, never the engine.

### 4.3 Playback, loops and audio

This follows the earlier Rust-core proposal (RK).
- **Decoding.** Per media item there is a decode thread with a frame queue of 3–6 frames. The engine picks the frame on
  PTS per output tick.
- **Armed.** A video cue in the preview opens the file, decodes the first frame and keeps the decoder warm.
- **Seamless loop.** Seek back in time, with forward decoding.
- **Soft loop.** Two decoders plus a crossfade shader.
- **Audio** runs like this: FFmpeg → `swresample` → mixer in the engine. After that it goes to:
  - `cpal` (WASAPI / CoreAudio / ALSA) for the local output (the mixing desk);
  - **NDI audio** via an audio ring to the gateway (planar float, `send_audio_v3`). The interim host app has no NDI audio.

  Output device and delay are configurable per output.

### 4.4 Alpha, stills and animations

| Type | Approach | MVP |
|---|---|---|
| Stills (PNG/JPEG/WebP) | `image` crate (MIT/Apache-2.0) [dk] | yes |
| Animated GIF/WebP | `image` crate, frames as a short loop | yes |
| PDF pages (announcements, speakers) | PDFium in C# to images at import (CPL BP15) | yes |
| PowerPoint (PPTX) from speakers | Per BP38: "PDF from the speaker" as working agreement, or LibreOffice headless in a helper process → PDF → PDFium | BP38 |
| HAP / HAP Alpha | BC1/BC3 blocks directly as a compressed texture (`TEXTURE_COMPRESSION_BC`) [dk] | after the MVP |
| ProRes 4444 | VideoToolbox on macOS, software elsewhere | after the MVP |
| HEIC | libheif (LGPL), dynamic | after the MVP |
| SVG | `resvg` | after the MVP |
| Lottie and animated lower thirds | Skottie via `skia-safe`; fallback `rlottie` | after the MVP |

### 4.5 Camera and other inputs

- **NDI-in via the gateway** (§2.5). This is the most important route at the pilot site, because the PTZ cameras are already NDI
  sources via hardware encoders.
  - **After the MVP:** cameras as layer Video Input and a low-bandwidth proxy for multiview.
- **RTSP H.264** directly via FFmpeg, as a fallback. The latency of RTSP is usually higher than that of NDI [dk].
- **Local capture** via FFmpeg `avdevice` (dshow / v4l2 / AVFoundation), and DeckLink capture via the shim. Both after
  the MVP.

---

## 5. Outputs

### 5.1 Physical screens

- **Display windows.** Every output gets its own `winit` window (Apache-2.0 [dk]) with its own wgpu surface.
  - Default: **borderless fullscreen on a chosen monitor**.
  - On Windows exclusive fullscreen is possible as an option. Borderless already gives "independent flip" with the flip
    model [dk]; because that is not guaranteed, PresentMode = "Hardware: Independent Flip" is a hard gate per output in
    S1/S3 (§1.4).
- **Vsync and present** (G5, §3.2).
  - Every output uses Fifo and a maximum frame latency of 1 (a hint, §1.2).
  - The master output is the timing source and presents synchronously from the render thread.
  - A non-master screen has its own present thread, shows the most recently ready composite (+1 frame) and logs repeats
    and skips. It never blocks the master tick.
- **Monitor binding.** An output is linked via EDID name and serial plus position.
  - On hot-unplug the output stays virtually active and the control UI reports it.
  - If the monitor comes back, the output is reassigned. The interim host app uses only geometry.
- **Linux.**
  - X11 and Wayland via winit; Wayland fullscreen via `xdg_toplevel.set_fullscreen(output)` [dk].
  - KMS/DRM-direct is a later kiosk option.
- **Independent of Avalonia.** The outputs run in the engine process. They therefore do not depend on the multi-monitor
  behaviour of Avalonia.

### 5.2 NDI: the gateway (G1, G2, G3)

**Structure of `Pfc.NdiGateway`.**
- **NativeAOT binary** in C#.
- **Interop:**
  - `[LibraryImport]` with source-generated marshalling;
  - the NDI runtime is loaded dynamically via `NativeLibrary.SetDllImportResolver`;
  - the basis is Niels' own earlier NDI interop code (separate project; 205 lines, still `[DllImport]` for now). That is
    converted to `LibraryImport`. According to its history it was written solely by Niels, and that project has no
    LICENSE file (R). Niels can therefore put a licence on it himself; do that before reuse (BP29).
  - **No code from the interim host app** in `Pfc.Interop.Ndi`, `Pfc.NdiGateway` and `Pfc.Probe`: nothing from its NDI runtime wrapper or native-binding layer. Otherwise the additional permission or MIT licence of BP29 is not possible.
- **Licence of the runtime.** The NDI runtime is not shipped (§9).
- **Threading (v1.1).** **One send thread per NDI sender**, woken by its own slot event (§2.3). Reason: a
  `send_video_async_v2` call "will wait for the previous frame to finish before asynchronously submitting the current
  one" (V: docs.ndi.video, NDI Send). If one thread serves several senders in turn, a slow SpeedHQ encoding of the 4K
  sender blocks the 1080p senders; that costs L3 and L10b. A separate thread per receiver.
- **SDK clocks off (v1.1).** `clock_video` = false and `clock_audio` = false at `send_create`. With `clock_video` on, the
  SDK makes a frame that is offered too early wait until its time (V: "If you submit a frame before this time, the call
  will wait until that time"); that costs up to 1 frame and undoes G1. The engine paces itself (§1.3).

**What the gateway does.**

| Function | Design |
|---|---|
| Senders (R3) | Several per gateway, each with its own send thread. Per output: resolution, rational frame rate and progressive. `send_video_async_v2` directly from the slot in shared memory, as soon as the engine reports the slot as filled (G1). Unique names; groups |
| Formats | UYVY; UYVA (alpha); fill + key as two sources (parity with the interim host app). Later P216/PA16 |
| Audio | `send_audio_v3` from the audio ring of the engine (O2) |
| Metadata | `cue_id`, `frame_id` and the engine time per frame, for the probe. Only in test mode or opt-in |
| Receivers | `recv` per source in its own thread, frames to a slot for the engine (§2.5) |
| Feedback | Number of connections per sender in the ring header, so that the engine skips outputs without a receiver |
| Pacing | Send as soon as the slot is filled (G1); the **timecode** comes from the rational grid of the engine (L10a), not from the completion time. With a static scene resend the last frame; that also happens during a restart of the engine |

**NIC choice (R6).**
1. **One gateway per NIC.** The launcher sets `NDI_CONFIG_DIR` to its own config folder with `ndi.adapters.allowed` and
   the address of the discovery server. That happens before `NDIlib_initialize`.
2. **That is how you get a NIC per output without the Advanced SDK.** Settings per instance are only possible with the
   Advanced SDK (W11; J1).
3. **A discovery server is mandatory.** At the pilot site all the NDI-to-HDMI decoders point to one discovery server; a source that does not
   register there is invisible to the decoders.
4. **The pilot AV chain** has 1080p60 for the stream and 1080p30 for the hall decoders. Both come from one
   composite: the same output profile, a different frame rate.

**Why not in the engine.**
- One code path instead of two (RK had two).
- **Technical isolation:** the proprietary runtime never loads into the engine process. That is *not* a licence argument
  in itself: engine and gateway exchange structured data via shared memory, and the GPL FAQ names "intimate exchanges of
  complex internal data structures" a possible basis for regarding two parts as one program (V). BP29 decides the
  licence question.
- ≈ 20 FFI functions fewer in Rust.
- `Pfc.Probe` reuses the same interop.
- The price is a process boundary: one memcpy (step F) and a wake moment (step G), together p99 ≤ 1 ms at 1080p
  [inference]. S1 measures it (BP28).

### 5.3 OMT and DeckLink (after the MVP)

- **OMT** comes into the gateway via **`libomtnet`** (MIT, .NET Standard 2.0, with a native `libvmx` per OS; W15). That
  fits naturally, because the gateway is a .NET process. The discovery server works as in the interim host app.
- **DeckLink** via `pfc-decklink-shim` (C++17, CMake, with a C API), **in its own gateway process** with the same shm
  contract as NDI (§2.4). FFmpeg counts DeckLink among the nonfree libraries (V: `configure` in release/8.1).
  - The interim host app's DeckLink code serves only as a functional reference; no code is taken
    from it (BP29).
  - **Status of the headers.** The SDK headers contain a Boost-like permission [dk: text in `DeckLinkAPI.h`]; the
    rest of the SDK falls under the EULA, which prohibits distribution. Until the legal review the
    headers do not go into the repo; they are read at build time from a local SDK installation.
  - Per output an **explicit mode choice**.
  - v210/2vuy from compute shaders.
  - Fill + key and the internal keyer.

### 5.4 Roles (R5)

| Role | Implementation | MVP |
|---|---|---|
| Audience (hall) | Output profile "hall" on HDMI and/or NDI to the decoders | yes |
| Stream | Output profile "stream" (optionally alpha/key) on NDI 1080p60 | yes |
| Stage | **Stage layout** that the engine renders: current and next slide text, clock, timer, notes, stage message; the layout is data | yes (2–3 fixed layouts) |
| Camera | Output profile with the layer Video Input (NDI-in) | after the MVP |
| Director / multiview | Tiles with program, preview, outputs and inputs, with labels, clock and audio meters; the sources are internal textures | after the MVP |

---

## 6. Application layer (C#)

### 6.1 Domain model

```
Library ─┬─ Song (title, authors, copyright, CCLI no., hymnal+number, sections[verse/chorus/bridge/ending], arrangements)
         ├─ Bible (translation, language, licence, books/chapters/verses)
         ├─ Presentation (slides: text blocks, image/PDF page, notes)
         └─ MediaItem (file, type, loop/soft-loop, hw-decode Auto/Off, audio, catalogue data from MediaProbe)
Playlist (service) ── PlaylistItem → (Song+arrangement | Bible passage | Presentation | MediaItem | LowerThird | Message)
Theme (fonts, colours, positions per slide type) ── Output profile (layer set + overrides) ── Output (screen/NDI, resolution, fps, NIC group)
StageLayout (elements: current/next text, clock, timer, notes, message)
UsageLog (CCLI: song, date, service, display/stream)
```

- `Pfc.Show` translates the state into scenes in `engine.proto`: what is live per layer and what is in preview.
- Undo/redo and autosave live in the app. The engine knows only scenes.
- **"Direct live" is the default**; preview/take is a preference (as in the interim host app).

### 6.2 Storage and file formats

| Format | Role | Source/evidence |
|---|---|---|
| SQLite (`Microsoft.Data.Sqlite`, WAL) | Index, playlists, themes, output profiles, CCLI log, media catalogue, settings | — |
| Legacy presentation system (SQLite song database with RTF lyrics) | Import via `Pfc.Import` | — |
| ChordPro / SongSelect text | Import (R2 without partner API) | — |
| Bibles: Zefania XML | MVP | — |
| Bibles: USX, USFM, OSIS | After the MVP, unless the licensed translation is supplied only that way (BP13) | FG F8.1 |

SQLite is leading from the start. Export to OpenLyrics remains available.

### 6.3 Search, CCLI, localisation

- **Search.**
  - SQLite **FTS5** with a tokenizer that folds diacritics and treats upper and lower case alike.
  - Dutch song numbers (`Song 123`, `Ps 42`) are a separate field.
  - Norm: result within 50 ms on 10,000 songs [inference].
- **CCLI (R2).**
  - Metadata per song.
  - The **licence number is kept only in local settings**.
  - The copyright line is on the slide.
  - There is a CSV report per period, with a streaming column.
- **Localisation.** `.resx` for NL and EN, with its own glossary for church terms. More languages only after the MVP.

---

## 7. Server and remote

This follows the earlier Rust-core proposal (RK).
- **Technology.** ASP.NET Core / Kestrel with Minimal APIs and raw WebSockets. The state is pushed as events with
  sequence numbers, without polling. In the MVP the server runs in the app process and by default only on loopback
  (BP36).
- **Security.**
  - Pairing via a pairing code that yields a token.
  - Roles: operator, stage viewer and read-only.
  - TLS with a self-signed certificate and pinning; no tunnel.
  - The AV network is not reliably shielded. Authentication is therefore a requirement.
- **Companion.** A subset of the host app's Companion API (next/prev, go to item, clear per layer, stage message) was
  to be wire-compatible, tested with golden JSON (superseded: PfC has its own endpoints, D8). Full parity is not the goal.
- **Stage web view.** Static HTML via WS, as a cheap intermediate step before MAUI.
- **`Pfc.Contracts`** (net10.0, without UI) is shared by server and MAUI. It is written ourselves from the
  documentation, so that a permissive licence for the MAUI app remains possible (CPL BP10).
- **MAUI app (after the MVP).**
  - Phone and tablet.
  - Contents: playlist, slide grid, next/prev/clear, stage message, timers and a preview snapshot.
  - On the order of 335–680 h including server.

---

## 8. Build, test and quality for a single builder with AI agents

### 8.1 Repo layout

**One public repository (D10, 21-12-2026).** `requirements.md` r. 28 requires the work to remain open source. The
documents (requirements, decisions, analysis, design, plan) and the code live in one public repository,
`PresenterForChurch`; earlier research is archived privately. (Earlier versions of this section described two
repositories, BP19/BP40; superseded.) The code part is laid out as follows:

```
PresenterForChurch/               (code part; documents sit alongside)
  schema/engine/v1/*.proto        protocol C# ↔ engine (source of truth)
  schema/shm/v1.md                shared-memory contract (engine ↔ gateway, preview, guard); generic format (§2.3)
  schema/contracts/golden/*.json  wire fixtures server/MAUI
  shaders/                        *.wgsl + *.pfx/*.ptx descriptors
  src/native/                     Cargo workspace
    crates/pfc-abi  pfc-core  pfc-gpu  pfc-gpu-interop  pfc-text  pfc-media  pfc-ffmpeg-sys
    crates/pfc-out-display  pfc-shm  pfc-audio  pfc-ipc
    bins/pfc-engine  pfc-launcher (incl. guard)
    shim-decklink/                C++17 + CMake (after the MVP, own process)
  src/dotnet/                     Pfc.sln
    Pfc.Domain Pfc.Storage Pfc.Import Pfc.Show Pfc.Engine.Client Pfc.Contracts
    Pfc.Desktop (Avalonia) Pfc.Server Pfc.Node Pfc.MediaProbe
    Pfc.NdiGateway (NativeAOT) Pfc.Probe Pfc.Interop.Ndi Pfc.Interop.Shm Pfc.Analyzers (after the MVP)
  src/mobile/                     Pfc.Remote (MAUI, after the MVP)
  tests/golden-frames/  scenario/  tools/
  third_party/native.toml         per native artefact: version, licence, SHA, source URL (§9)
  LICENSES/  NOTICE  REUSE.toml  deny.toml  rust-toolchain.toml  global.json
```

**Licence per path** in `REUSE.toml` (a single root LICENSE contradicts the licence split):
- default `GPL-3.0-only`;
- `Pfc.Contracts`: permissive (CPL BP10; §7);
- `Pfc.Interop.Ndi`, `Pfc.Interop.Shm`, `Pfc.NdiGateway`, `Pfc.Probe`: per BP29 (GPL-3.0-only with additional
  permission, or MIT).

### 8.2 Toolchains

- **Rust.**
  - Stable, pinned in `rust-toolchain.toml`; `cargo` with lockfile.
  - `cbindgen` for the header and `bindgen` for FFmpeg. The generated bindings are checked in, so that CI needs no
    libclang per OS.
  - `prost-build` requires `protoc` [dk]. The generated protobuf code is also checked in, or `protoc` comes along pinned
    as a tool; item 0a decides that.
- **.NET 10 LTS**, supported until 14-11-2028. **The migration to .NET 12 LTS is in the planning before November 2028**
  (item U in §10.4).
  - `global.json` and Central Package Management.
  - Nullable, analyzers and warnings-as-errors.
  - For the NativeAOT publish of gateway and probe a native toolchain per OS is needed; cross-OS publishing is not
    possible [dk]. CI therefore publishes on each OS itself.
- **FFmpeg (8.1.x or 9.0.x, BP26)**, LGPL-shared, without nonfree.
  - **Windows and Linux: pinned third-party builds** (BtbN `win64-lgpl-shared` and `linux64-lgpl-shared`), recorded
    with a SHA in `third_party/native.toml`, with the corresponding source per build archived (LGPL obligation). The
    BtbN release is called "latest" and is continually replaced (R: GitHub API 03-11-2026); pinning therefore happens on
    the downloaded files, not on the tag.
  - Whether those builds contain d3d12va, d3d11va, nvdec, qsv (libvpl), amf, vaapi and vulkan is checked in step 0
    with `ffmpeg -hwaccels` [unknown]. If one is missing, CI builds that variant itself.
  - **macOS: build ourselves** with videotoolbox, as a CI artefact with a SHA pin.
  - That way CI does not have to build FFmpeg on every cold build; that protects the build norm of §8.3.
- **`skia-safe`** only if BP24 chooses it. The prebuilt binaries then come via a pinned, locally mirrored cache
  (`SKIA_BINARIES_URL`) [dk], not live from GitHub during the build. That keeps the build reproducible and makes the
  corresponding source identifiable.
- **CMake** only for the DeckLink shim.

### 8.3 CI on three OSes

| Job | Windows | macOS (arm64) | Linux |
|---|---|---|---|
| `cargo build/test/clippy -D warnings`, `cargo deny` | per PR | nightly + label `macos` | per PR |
| `dotnet build/test`, AOT publish of gateway and probe, trimming warnings as errors | per PR | nightly + label | per PR |
| Golden frames (engine headless, software GPU) | D3D12-WARP [dk], **gate in the MVP** | Metal on the runner [unknown: GPU available]; smoke, no gate | Vulkan via lavapipe [dk]; smoke, no gate |
| Shader validation (naga → HLSL/MSL/SPIR-V) | yes (all three targets) | — | — |
| ABI test (round trip of all messages) + test of the shm contract (Rust ↔ C#) | per PR | nightly | per PR |
| Contract tests (golden JSON) | yes | — | yes |
| Installer/artefact | Velopack or MSIX (BP39) | `.app` arm64 (signing per BP39; x64 per BP30) | `.deb` |

**Why macOS is not per PR.** Where a repository is private, a macOS minute on GitHub-hosted runners
counts ×10 against the included allowance (2,000 min on Free, 3,000 on Pro or Team) (V, secondary source). One warm run
on three OSes then costs ≈ 15 + 30 + 150 = 195 "Linux minutes"; the allowance is used up after ≈ 10–15 PR runs per
month [inference]. That is why macOS runs nightly or on label. Consider the Mac from the test hardware as a
self-hosted runner.
**Costs:** CI minutes ≈ €0–100 per month [inference]; those were not in IP.

**Self-hosted runners and security.** The pilot test PC runs code written by AI agents. Requirement: the runner runs
outside the AV production network (own VLAN or no route to the AV chain), or runs only merged code. The production PC
is never a runner.

**Build norm (G16).** A cold CI build takes ≤ 60 min, a warm one ≤ 15 min. If it goes above that,
simplify before adding features. Pinned FFmpeg binaries instead of an own build per run keep this feasible (§8.2).

### 8.4 Benchmarks, soak and golden frames

- **Benchmark runner.** A self-hosted runner on a pilot test PC (Windows; NVIDIA and/or Intel, AMD if available), with
  PresentMon.
  - Every night RC-1 and RC-2 run with `Pfc.Probe`, plus micro-benchmarks (`criterion`, BenchmarkDotNet).
  - The thresholds come from §1.2. A regression > 10 % is red.
- **Gate per PR with native changes.** RC-2 runs for 2 minutes. The PR fails on:
  - GPU p99 > 8.3 ms, or a pass above its budget (§1.2);
  - unintended drops > 0 (L11);
  - L4 p95 > 50 ms;
  - an output that does not run in "Hardware: Independent Flip".
- **Soak.**
  - Weekly 4 hours RC-1, and 8 hours before a release. One soak per month with a library of 10,000 songs (L17).
  - Requirements: memory growth < 1 % per hour, 0 missed ticks, no handle leaks.
- **Golden frames.**
  - Per layer type, transition (at 0, 25, 50 and 100 %), input format (NV12, P010, BGRA) and output format.
  - In the MVP only on D3D12 (WARP and the test PC) as a gate; Metal and Vulkan as smoke. Three backends as a gate is
    MVP-plus.
  - The wire formats are compared **bit-exact**.
- **Hardware acceptance** per release on the production PC, with the real chain: encoders, decoders and discovery
  server.

### 8.5 Letting AI agents work safely

**MVP or MVP-plus (v1.1).** The quality programme in v1.0 was heavier than its budget (verification). Therefore:
- **In the MVP** (item 0d in §10.4): Miri on the ring buffer and the seqlock; `cargo-fuzz` on the shm header and the
  protobuf decoder; golden frames on D3D12; the benchmark runner with PresentMon; `cargo deny`, `reuse lint`, the
  allocation measurement (§2.6) and the notices from `third_party/native.toml`.
- **After the MVP:** nightly ASan/TSan, SharpFuzz on the importers, the own `[FrameLoop]` analyzer, golden frames as a
  gate on three backends, CycloneDX SBOM.

- **Rust: `unsafe` only where it must.**
  - `#![forbid(unsafe_code)]` applies everywhere, **except** in `pfc-ffmpeg-sys`, `pfc-gpu-interop`, `pfc-shm`,
    `pfc-ipc` and `pfc-abi`.
  - There `clippy::undocumented_unsafe_blocks` is an error. Every `unsafe` block has a `// SAFETY:` justification
.
- **Rust: verification.**
  - Miri on the ring buffer and the seqlock (MVP).
  - `cargo-fuzz` on the protobuf decoder and the shm header (MVP).
  - Every night ASan/TSan on Linux for the FFI crates (MVP-plus).
- **C#.**
  - `unsafe` only in `Pfc.Interop.*`, enforced with an architecture test.
  - The allocation measurement and `BannedApiAnalyzers` (MVP); the `[FrameLoop]` analyzer (MVP-plus, §2.6).
  - SharpFuzz on the importers (legacy import, ChordPro, Zefania) and on the shm header on the C# side
    (MVP-plus).
  - A contract test on the struct sizes.
- **Boundary contract.**
  - No panic across the FFI boundary; a test injects panics.
  - Ownership rules per handle.
  - The ABI version is checked at load time.
- **Agent context.**
  - `AGENTS.md` per crate and project, with invariants, threading and "do not".
  - **Pinned API notes for wgpu v30 and the chosen FFmpeg version** in the repo, because agents are trained on older
    wgpu versions. Example: `Queue::present` instead of `SurfaceTexture::present()` (V).
  - An agent never changes the schema and both sides at the same time, without an ABI test.
  - No code from the interim host app in `Pfc.Interop.Ndi`, `Pfc.NdiGateway` and `Pfc.Probe` (BP29); a CI check on provenance comments.
- **Review.** Niels himself reviews every change in the `unsafe` crates, in `Pfc.Interop*` and in the shm contract. Logic
  and UI may make do with a second AI review round.
- **Dependencies.** `cargo deny` and `cargo audit` (MVP); CycloneDX SBOM for Rust and .NET (MVP-plus).
---

## 9. Licences

**Basis.**
- The product is **GPL-3.0-only** (originally chosen because the then-planned starting point declared no "or later"; PfC now contains no code from it, BP29).
- `cargo deny` and a .NET licence report get an **allowlist in exact SPDX IDs**: `MIT`, `Apache-2.0`,
  `Apache-2.0 WITH LLVM-exception`, `BSD-2-Clause`, `BSD-3-Clause`, `ISC`, `Zlib`, `0BSD`, `BSL-1.0`, `CC0-1.0`,
  `MPL-2.0`, `LGPL-2.1-or-later`, `LGPL-3.0-or-later`, `Unicode-3.0`, `Unicode-DFS-2016`, `OFL-1.1` and `FTL`.
  - **Explicitly excluded:** `BSD-4-Clause` (advertising clause, not GPL-compatible) and `GPL-2.0-only`.
  - v1.0 named "BSD" and "LGPL"; those are not SPDX IDs, and common IDs in the Rust and .NET tree were missing.
  - Anything outside that breaks the build.

**Checked licences** (V: crates.io API and GitHub API, 03-11-2026; not queried again by the editors):

| Component | Licence | Compatible with GPL-3.0 |
|---|---|---|
| wgpu, naga 30.0.1 | MIT OR Apache-2.0 | yes |
| winit, cpal, prost | Apache-2.0 | yes |
| image | MIT OR Apache-2.0 | yes |
| resvg 0.49 | Apache-2.0 OR MIT | yes |
| parley, fontique 0.12 | Apache-2.0 OR MIT | yes |
| harfrust 0.15 | MIT | yes |
| skia-safe / rust-skia | MIT | yes |
| vello | Apache-2.0 OR MIT | yes |
| icu_segmenter | Unicode-3.0 | yes |
| bindgen | BSD-3-Clause | yes (tool only) |
| cbindgen | MPL-2.0 | yes (tool only) |
| libomtnet, libomt, libvmx | MIT | yes |
| Avalonia, SkiaSharp, Velopack, pdfium-binaries | MIT | yes |

| Component | Licence | Compatible | Remark |
|---|---|---|---|
| tracing, Tracy | MIT / BSD-3-Clause [dk] | yes | — |
| Skia / HarfBuzz / ICU (if BP24 b) | BSD-3-Clause / Old MIT / Unicode-3.0 [dk] | yes | **FreeType** offers the choice of FTL or "GPLv2 (any later version can be used also)" [dk]. Under GPL-3.0 both are therefore possible; FTL is the simplest to cite |
| **FFmpeg 8.1.x or 9.0.x** | **LGPL-shared build**, without `--enable-nonfree` | yes | A GPL build only if an encoder (x264/x265) is needed (BP26). An LGPL-shared build comes with an offer of the corresponding source of exactly that build |
| **NDI SDK/runtime** | Proprietary; headers MIT for open source (W12) | **Load dynamically, only in the gateway and the probe, do not ship the runtime** | The user installs the NDI runtime. Ship binaries only if the own EULA covers the NDI terms (W12). No Advanced SDK (commercial, W11). Brand rules: ®, link and attribution (W11) |
| **`Pfc.NdiGateway`, `Pfc.Probe`, `Pfc.Interop.Ndi`** | Per BP29: GPL-3.0-only with an additional permission (GPL-3.0 §7) for linking with the NDI runtime, or MIT | see BP29 | Under GPL-3.0-only **without** an exception a GPL program loads the proprietary runtime: precisely the combination that must be avoided. The system-library exception does not cover the NDI runtime [dk]. The interim host app itself has no extra permission. Precondition for (b) and (c): Niels is the sole rights holder; hence no code from the interim host app in these paths (§5.2) |
| **DeckLink SDK** | EULA for the SDK; the headers have a Boost-like permission [dk] | own gateway process, headers outside the repo until the review | FFmpeg counts DeckLink as nonfree (V). The same additional permission as for NDI (BP29) |
| ASP.NET Core, MAUI, Microsoft.Data.Sqlite, CommunityToolkit.Mvvm | MIT | yes | — |
| PDFium | BSD-3-Clause / Apache-2.0 [dk]; contains FreeType, libjpeg-turbo and OpenJPEG | yes | Include in `third_party/native.toml` |
| Noto fonts | OFL-1.1 | yes (as data) | |
| Do not use: Syncfusion, Aspose, QuestPDF community, Avalonia XPF, NDI Advanced SDK | — | no | — |

**Working method.**
- `SPDX-License-Identifier` in every source file; `reuse lint` runs in CI; licence per path in `REUSE.toml` (§8.1).
- `THIRD_PARTY_NOTICES` is generated from three sources:
  - `cargo about` for the Rust crates;
  - the .NET licence report;
  - **`third_party/native.toml`**, maintained by hand, with per native artefact the version, licence, SHA and source URL:
    FFmpeg DLLs, PDFium with its components, the Skia binaries of `skia-safe`, `libvmx`, and the NDI attribution and
    brand rules. The cargo and .NET reports do not cover those.
- The FFmpeg source is archived per pinned build.
- Before distribution outside the pilot site a **legal review** (CPL G5) follows of:
  - the NDI runtime and the licence of gateway and probe (BP29), including the question whether engine and gateway via
    the shm contract form one combined program;
  - the DeckLink gateway;
  - **codec patents with software decode** (H.264, HEVC, AAC, HEIC). Software decode in FFmpeg and libheif/libde265
    falls outside the patent licences that GPU and OS decoders bring along via the vendor [dk]. With internal use the
    risk is small. Consider switching off HEVC software decode in distribution builds, with hardware decode as the only
    path.
- Internal use within the pilot site is not distribution ("conveying"); installers for volunteers outside the organisation or other
  congregations are [inference, to be tested].

---

## 10. MVP delimitation and build order

### 10.1 Definition of the MVP

**The MVP (= O4): PfC runs a regular service on the Windows production PC, without the interim host app.**

For that PfC must achieve:
- the acceptance criteria of M2: songs with the right hymnal, the right number and NL labels; outputs
  as now; CCLI; a lawful bible; only permitted outgoing connections; no visible drops; a practised fallback;
- **plus** the R0 norms of §1 on RC-1;
- in **two successful shadow services**.
| In the MVP | Deliberately afterwards (MVP-plus) |
|---|---|
| Songs (PfC library, legacy import, ChordPro), search | MAUI remote (R10) |
| Bibles (Zefania), bible-passage slides | USX/USFM/OSIS import (unless BP13 requires it) |
| Playlist/service, direct live + preview/take, layers, 3–4 output profiles | Output profiles editor (in the MVP: output profiles as JSON + a simple form) |
| Themes via a form | Free slide editor, effects library |
| Background video (H.264/H.265, hwaccel; zero-copy on Windows after S2), stills, GIF/WebP, loops | Alpha video (HAP/ProRes), HEIC, Lottie/Skottie |
| Announcements as image or PDF page; **PowerPoint from speakers per BP38** | Camera inputs as a layer |
| Lower third (name/function), messages, basic overlays (logo, clock) | Multiview/director |
| Stage: 2–3 fixed layouts | Stage layout editor |
| 2× HDMI + ≈ 3× NDI 1080p (59.94/60/30), gateway per NIC, NDI audio, NDI-in (presentation source) | OMT, DeckLink, 4K production (the R7 gate *is* measured on RC-2), HDR/10-bit |
| CCLI registration + CSV, copyright line | Companion subset, server on the network, stage web view |
| NL/EN UI, Windows installer with signing (BP39) | Production parity on macOS/Linux (do build, smoke and RC-3; BP30) |
| Measurement harness, soak, runbook with fallback to the interim host app; quality harness per §8.5 | SongSelect, multiple operators, sync; quality-plus (§8.5) |

**R13 deviation (explicit).** The interim host app plays PPTX through a Java office library, the legacy system via PowerPoint, and IP calls
"announcements and PowerPoint from speakers" a must criterion for the first Sunday. R13 requires "losing
nothing of what the legacy system does now" (`requirements.md` r. 21). If Niels chooses "PDF from the speaker" in BP38, then
at O4 that is a deliberate R13 deviation and a working agreement with the speakers. If he chooses PPTX, 80–200 h are
added in O3/O4 (§10.4).

### 10.2 Build order with standalone value

*Superseded (21-12-2026).* The earlier build order ran through an interim host app (O1 Output Node, O2 all Sunday
outputs, O3 .NET control UI, O4 switchover = MVP). With no bridge phase, the build order is `plan/plan-v0.3.md` and
`design/specs/`; O4 (the MVP, §10.1) remains the goal.

### 10.3 Milestones: what "usable within 12–18 months" means (BP31)

*Superseded (21-12-2026).* The estimates here (O1 ≈ 19 months, O2 ≈ 27, O4 ≈ 41 from the start of D+) assumed the
interim bridge. The MVP is reviewed building block by building block (BP31); the calendar follows what has been built
and approved.

### 10.4 Hours per component (recalibrated in v1.1)

**Assumptions.**
1. **AI factors** as in IP §5.1: logic and tests ×4–6, UI ×2.5–4, and platform/GPU/drivers/hardware
   ×1–1.5.
2. **Learning curve (item 0c): 250–450 h, not accelerated.** IP counts +1–2 PM (160–320 h) for GPU, hwaccel *and*
   Avalonia for a C# developer, *without* a new language. This architecture adds Rust, `unsafe`
   FFI, `wgpu::hal` interop, cbindgen/bindgen and Miri. As long as Niels' Rust experience is [unknown] (§12), a Rust
   surcharge on top of IP's band applies. If that experience demonstrably exists, 0c drops to 160–320 h. v1.0 had
   100–200 h; that was lower than IP without a new language.
3. **The Avalonia control UI** is set at 250–450 h.
   - CK estimated 160–300 h and DM 280–500 h.
   - IP estimates a full-featured UI at 5–16 PM. The MVP scope is much smaller: no free editor,
     themes via a form. The learning curve of Avalonia is in 0c.
4. **Compositor and text** together 150–270 h (v1.0: 120–210 h, the band of CK A4 + A5); raised after the
   reconciliation with IP.
5. **The bridge phase up to M2** (CPL phase 0–1, 180–490 h) is **not** included. **Included** as step −1:
   the work from M2 to M3 (legacy system off, second technician, `Pfc.Probe` as smoke test; CPL cumulative 180–490 → 240–640 h,
   so 60–150 h). Under BP2 all build hours after the first Sunday go to D+, so this work competes with D+. v1.0 counted
   it nowhere.
6. **Tests, review and hardware testing are in the items.** The low–high band is the margin; no ±50 % is added on top.
   "High" is the P90 value [inference].
7. **Capacity.** 64 h/month until O1. From O1 engine and gateway run in production on Sunday; for that **production
   operations of PfC** comes off (incidents, Sunday preparation, releases, fallback): 6–12 h/month, midpoint 9
   [inference]. IP counts 1–2.5 PM/year of maintenance after delivery. Net after O1: ≈ 55 h/month.
8. **Upgrades (item U): 60–120 h over the duration.** .NET 10 is supported until 14-11-2028, so the migration to .NET 12
   LTS falls within the track (§8.2); wgpu upgrades ≤ 2× per year (§3.1, risk 3 "certain"); an FFmpeg major (9.0 is
   already out); Avalonia majors. Half falls before O2, half after.

| # | Component | Layer | Hours v1.1 | v1.0 |
|---|---|---|---|---|
| −1 | Bridge M2 → M3: legacy system off, second technician, `Pfc.Probe` as smoke test | — | 60–150 | not budgeted |
| 0a | Repos (§8.1), CI on 3 OSes (macOS nightly), `cargo deny`/REUSE per path, ABI skeleton, `engine.proto` v0, shm contract v0, pinned FFmpeg binaries with `native.toml`, protoc | infra | 70–130 | 30–50 |
| 0b | Spikes S1–S3 (§11.2) | platform | 110–180 | 90–150 |
| 0c | Learning curve Rust/wgpu/FFmpeg FFI/Avalonia (not accelerated) | — | 250–450 | 100–200 |
| 0d | Quality harness MVP (§8.5): Miri, cargo-fuzz, golden frames on D3D12, benchmark runner with PresentMon, allocation measurement | infra | 40–90 | — |
| | *Subtotal step 0* | | *470–850* | *220–400* |
| 1a | Engine core: device, clock domains and tick source, compositor with layers and output profiles, cut/dissolve + 4 transitions, dirty tracking, instrumentation per pass | Rust | 90–160 | 70–120 |
| 1b | Text: shaping, raster, cache, autofit, outline/shadow, fonts | Rust | 60–110 | 50–90 |
| 1c | GPU YUV, readback ring (memcpy basis; D3D12 zero-copy only if measured), `Pfc.NdiGateway` (send thread per sender, NIC per process, discovery, rational fps, metadata, receiver feedback) | Rust + C# | 55–100 | 45–80 |
| 1d | `Pfc.Engine.Client`, the pilot site's themes | C# | 25–45 | 40–70 (incl. Node) |
| 1e | `Pfc.Probe` v1, PresentMon coupling, report, nightly gates | C# | 25–45 | 25–45 |
| 1f | NDI-in in the gateway + the presentation source as a layer | C# + Rust | 20–35 | 15–30 |
| 1g | Acceptance O1: shadow services, runbook | — | 10–20 | 10–20 |
| 1h | *Superseded (21-12-2026): bridge scaffolding for the interim host app* | C# | 40–80 | in 1d |
| | *Subtotal O1* | | *325–595* | *255–455* |
| 2a | FFmpeg binding, decode thread, PTS scheduler, loops, copy-back on 3 OSes, zero-copy on Windows (path from S2) | Rust | 120–220 | 90–160 |
| 2b | Stills, GIF/WebP, audio (cpal + NDI audio via the gateway) | Rust + C# | 40–70 | 35–60 |
| 2c | Physical outputs: winit, monitor choice, hot-plug, master synchronous + present threads with double buffer, tick source, independent-flip gate | Rust | 55–100 | 45–80 |
| 2d | `pfc-launcher` + `pfc-guard` (guard windows), recovery of engine and gateway | Rust + C# | 30–60 | 20–40 |
| 2e | Acceptance O2: RC-1 soak, R7 gate on RC-2, shadow services with hall output | — | 15–30 | 15–30 |
| | *Subtotal O2* | | *260–480* | *205–370* |
| 3a | Domain + storage (SQLite, FTS5, media catalogue) | C# | 60–110 | 50–90 |
| 3b | Importers: legacy import (reuse), ChordPro, Zefania; PDF → image; `Pfc.MediaProbe` | C# | 30–70 | 25–50 |
| 3c | Show controller: playlist, cues, direct live + preview/take, layers, output profiles, messages, lower thirds, stage layouts | C# | 60–110 | 60–110 |
| 3d | Avalonia control UI MVP (library, playlist, slide grid, preview/program via shm, output configuration, theme form, NL/EN) | C# | 250–450 | 250–450 |
| 3e | Preview ring in the UI (multiple sources), reconnecting to the engine | C# | 30–60 | 10–20 |
| 3f | CCLI registration, report, copyright line | C# | 10–20 | 10–20 |
| | *Subtotal O3* | | *440–820* | *405–740* |
| 4a | Windows installer with signing of all binaries (BP39), update; macOS/Linux artefacts + smoke + RC-3 | infra | 50–100 | 30–60 |
| 4b | Soak, acceptance, 2 shadow services, runbook, fallback | — | 30–50 | 30–50 |
| | *Subtotal O4* | | *80–150* | *60–110* |
| U | Upgrades over the duration (.NET 12, wgpu, FFmpeg, Avalonia) | — | 60–120 | — |
| | **Total MVP (step 0 through O4 plus U)** | | **≈ 1,635–3,015** | **≈ 1,145–2,075** |
| | **Including step −1** | | **≈ 1,695–3,165** | — |
| | *Not included:* PPTX route under BP38 (b) | | *+80–200* | |

**Cumulative and calendar [inference].** Months = cumulative hours up to O1 ÷ 64, thereafter ÷ 55 (assumption 7). Start
of D+ (month 0) ≈ July 2027. Item U is distributed pro rata.

| Delivery | Cumulative hours (incl. −1) | Months after the start of D+ | Plan value (midpoint) | Calendar (band; plan value) | From now |
|---|---|---|---|---|---|
| **O1 Output Node** | **855–1,595** | **13–25** | **≈ 1,225 h ≈ 19 mo** | Aug 2028 – Aug 2029; ≈ Feb 2029 | ≈ 27 mo |
| O2 all outputs | 1,145–2,135 | 19–35 | ≈ 1,640 h ≈ 27 mo | Feb 2029 – Jun 2030; ≈ Oct 2029 | ≈ 35 mo |
| O3 .NET control UI | 1,615–3,015 | 27–51 | ≈ 2,315 h ≈ 39 mo | Oct 2029 – Oct 2031; ≈ Oct 2030 | ≈ 47 mo |
| **O4 MVP, host app off** | **1,695–3,165** | **29–53** | **≈ 2,430 h ≈ 41 mo** | Dec 2029 – Dec 2031; ≈ Dec 2030 | ≈ 49 mo |

The .NET 12 migration (in U) falls in the window Nov 2027 – Nov 2028, so during step 0 and O1 [dk: .NET 12 appears in
November 2027].

**Sensitivity to net capacity** (maintenance of the interim package 32, 16 or 8 h/month; after O1 another 9 h/month production operations
comes off), in months after the start of D+, band (plan value):

| Net h/month (before / after O1) | O1 | O2 | O4 |
|---|---|---|---|
| 48 / 39 | 18–33 (≈ 26) | 25–47 (≈ 36) | 39–74 (≈ 56) |
| **64 / 55 (base)** | **13–25 (≈ 19)** | **19–35 (≈ 27)** | **29–53 (≈ 41)** |
| 72 / 63 | 12–22 (≈ 17) | 16–31 (≈ 24) | 25–47 (≈ 36) |

**Reconciliation with IP §5.5** (new in v1.1). IP estimates the .NET MVP of D+ at 12–35 PM AI (≈ 1,920–5,600 h). With 1,145–2,075 h, v1.0 was around IP's lower bound and called the difference only "scope". Below, per IP
item: what part falls within the MVP (the MVP fraction [inference]), the estimate that follows from it
("IP-consistent"), and the v1.1 estimate. Rule: an item that lies more than 1.5× below the IP-consistent midpoint
stays only with a named scope cut *and* a measurement that tests it.

| IP item | IP AI-PM (h) | MVP fraction | IP-consistent (h; midpoint) | Items here | v1.0 (h) | v1.1 (h; midpoint) | Factor | Reason for the deviation; test |
|---|---|---|---|---|---|---|---|---|
| Domain, formats, importers | 2.5–5 (400–800) | 0.25–0.35 | 100–280; 190 | 3a, 3b, 3f | 85–160 | 100–200; 150 | 1.3 | Only Zefania, ChordPro; legacy import reused from `Pfc.Import`; no converters for other presentation packages, no USX |
| Render drawing layer | 1.5–5 (240–800) | 0.5–0.7 | 120–560; 340 | 1a, 1b | 120–210 | 150–270; 210 | **1.6** | Scope: fixed layer stack, 6 transitions, 3 effects, no Lottie or editor. Test: S1 (text) and *r* after O1 |
| Render platform layer | 6–18 (960–2,880) | 0.35–0.5 | 335–1,440; 888 | 1c, 1f, 2a, 2b, 2c, 2d | 250–450 | 320–585; 453 | **2.0** | Technology + scope: one GPU API (wgpu) instead of backends per OS; zero-copy only Windows; memcpy as basis; no DeckLink, OMT or camera. Test: S1–S3. **Largest residual uncertainty** |
| Host windows and preview across the process boundary | 1–3 (160–480) | 0.4–0.6 | 65–290; 178 | 3e (+ S3) | 10–20 | 30–60; 45 | **4.0** | Design: the display windows are in the engine process, no window crosses the boundary; preview is a memcpy of 640×360 on all OSes; IP risk 12 (macOS/Linux without copy) falls outside the MVP. Test: S3 |
| UI Avalonia | 5–16 (800–2,560) | 0.25–0.35 | 200–895; 548 | 3c, 3d | 310–560 | 310–560; 435 | 1.3 | No free editor; themes via a form |
| Server + contracts | 1–2.5 (160–400) | 0.1–0.2 | 15–80; 48 | 1d, 1h | 40–70 | 65–125; 95 | 0.5 | Higher due to the bridge scaffolding |
| MAUI remote | 3–6 | 0 | 0 | — | 0 | 0 | — | MVP-plus |
| Presentations | 2–6 (320–960) | 0.1–0.2 | 30–190; 110 | part of 3b | ≈ 10–20 | ≈ 10–20 | — | Only PDF; PPTX via BP38 (+80–200 h) |
| Localisation | 0.3–1 (48–160) | 0.5–0.8 | 25–130; 78 | in 3d | in 3d | in 3d | — | NL/EN |
| Packaging, CI, quality gates | 2–5 (320–800) | 0.5–0.7 | 160–560; 360 | 0a, 0d, 4a | 60–110 | 160–320; 240 | 1.5 | Quality-plus to MVP-plus (§8.5); pinned FFmpeg binaries |
| Tests | 3–6 (480–960) | 0.4–0.6 | 190–575; 383 | in the items | in the items | in the items | — | In the items (AI ×4–6). Not separately visible; a known weak point of this estimate |
| Baseline measurement, prototypes, acceptance | 2–4 (320–640) | 0.6–0.8 | 190–510; 350 | 0b, 1e, 1g, 2e, 4b | 170–295 | 190–325; 258 | 1.4 | — |
| Learning curve | 1–2 (160–320) | 1.0 | 160–320; 240 | 0c | 100–200 | 250–450; 350 | 0.7 | Rust surcharge (assumption 2) |
| *Not in IP* | — | — | — | −1, U | — | 120–270 | — | IP counts maintenance separately |
| **Total (without −1 and U)** | **30–80; MVP 12–35 PM** | | **≈ 1,590–5,830; 3,710** | | **1,145–2,075** | **≈ 1,575–2,895; 2,235** | **1.7** | |

**Conclusion of the reconciliation** [inference].
- The IP-consistent sum (≈ 1,590–5,830 h) practically coincides with IP's own MVP band (≈ 1,920–5,600 h). The fractions
  have therefore not been chosen skewed.
- v1.1 lies at the lower end of that band; the midpoint is 1.7× lower. The difference lies almost entirely in three
  items: render platform layer, render drawing layer and host/preview. There it is a consequence of the design choices
  (wgpu as one API, windows in the engine, memcpy preview) and of scope. Those choices are measured in S1–S3.
- **Pessimistic scenario:** with the IP-consistent band O4 (incl. −1 and U) becomes ≈ 1,700–6,100 h, with a midpoint of
  ≈ 3,900 h, that is ≈ 5.5–6 years; O2 pro rata ≈ 1,150–4,100 h, with a midpoint of ≈ 2,650 h, that is ≈ 3.5–4 years.
  That lies within IP's own 3.5–9 years for all of D+.
- That is why the v1.1 hours are a **provisional plan value** (BP32), which is fixed only after S1–S3 with a measured
  *r*.

### 10.5 Cut line
At every delivery the realised hours are compared with the plan value. If the ratio *r* is above 1.25, components shift
to MVP-plus, in this order. The savings are indicative.

**For O1 (the 12–18-month milestone), new in v1.1:**

| # | Cutting rule | Saving | Consequence |
|---|---|---|---|
| K0a | Text: one candidate (directly `skia-safe`), no double implementation in S1 | 20–40 h | Parley drops out without comparison; heavier build (§3.4) |
| K0b | No zero-copy investigation in S1; only the memcpy path | 5–10 h | Zero-copy becomes MVP-plus |
| K0c | Quality harness minimal: no Miri and fuzzing in the MVP, only golden frames on D3D12 and the allocation measurement | 15–40 h | More risk of silent errors in `unsafe` code (risk 2) |
| | **Together** | **40–90 h** | **O1 then 815–1,505 h ≈ 13–24 months, plan value ≈ 18** |

**For O2:**

| # | Cutting rule | Saving | Consequence |
|---|---|---|---|
| K1 | Zero-copy Windows → copy-back (the pilot site runs 1080p) | 20–40 h | More CPU/PCIe with video; 4K video only later |
| K2 | **HDMI outputs (2c) to MVP-plus; hall and stage stay via the NDI→HDMI decoders** (G12) | 55–100 h | Part of the screens already run that way. Precondition: the AV team confirms that every screen can go via a decoder. The extra latency of the decoder is [unknown] and is measured. R4 shifts |
| K3 | NDI audio to later; video sound via the local audio output | 10–20 h | The stream gets the sound via the mixing desk |
| K4 | Transitions: only cut + dissolve | 10–20 h | Less variety |
| K5 | Stage: one fixed layout | 10–20 h | — |
| | **Together** | **105–200 h** | **O2 then 1,040–1,935 h ≈ 17–31 months (plan value ≈ 24); with K0 added ≈ 16–30 (≈ 23)** |

**For O3/O4:**

| # | Cutting rule | Saving |
|---|---|---|
| K6 | Preview/take → direct live with a "next" preview | 15–30 h |
| K7 | Theme form → themes as JSON files | 15–30 h |
| K8 | EN UI → NL only | 5–10 h |
| K9 | No song editor: edit songs in the interim host app (CK K1) | 50–90 h |
| K10 | Bible import: only the format of the licensed translation (CK K2) | 15–30 h |
| K11 | Soft loop later; a hard loop suffices (CK K4) | 15–30 h |
| | **Together** | **115–220 h** |

With all cutting rules (K0–K11, together 260–510 h) O4 becomes 1,435–2,655 h (incl. −1), that is ≈ 24–44 months (plan
value ≈ 34). Even then the MVP does not fit in 18 months (BP31).

### 10.6 Stop rule and calibration (BP32)

v1.0 had absolute thresholds ("after 12 months < 40 % of the MVP hours"). At 64 h/month you can deliver at most 768 h in
12 months, whereas 40 % of the high estimate was 830 h: the rule already triggered with perfect execution. The rules are
now **relative to the plan value** and chosen so that they do not trigger in the base scenario and do trigger in the high
scenario (≈ 1.3× the plan value) [inference].

| Moment (after the start of D+) | Capacity until then | Done according to the plan value (midpoint) | Low scenario | High scenario | Threshold | On exceeding |
|---|---|---|---|---|---|---|
| Every delivery | — | — | — | — | *r* ≤ 1.25 | Cutting rules in order (§10.5); *r* > 1.5 at two consecutive deliveries: Niels reassesses |
| After S1–S3 (≈ month 4–7) | ≈ 250–450 h | Spikes done (≈ 145 h) | — | — | Go/no-go decided; *r* = hours ÷ 145 | Take BP21, BP22, BP24, BP27, BP28; fix BP32 with the measured *r* |
| 12 months | ≈ 770 h | Step −1 and step 0 done (≈ 765 h) | Step 0 done after ≈ 8 mo; O1 ≈ 70 % | Step 0 ≈ 77 % | Step 0 done | Niels decides on scope or capacity |
| 18 months | ≈ 1,150 h | O1 ≈ 94 % (acceptance 1g under way) | O1 done after ≈ 13 mo; O2 ≈ 85 % | O1 ≈ 72 % | O1 in shadow service (1g started) | Same |
| 27 months | ≈ 1,650 h | O2 done (≈ 1,640 h) | O2 done after ≈ 19 mo | O1 done; O2 ≈ 20 % | O2 accepted | Niels chooses: extra capacity (BP11), smaller scope, or O2 as end point with the host app as permanent control UI |

**The interim host app** remains in production until O4.

### 10.7 After the MVP (order of magnitude, not planned)

| Component | Hours (order) | Source |
|---|---|---|
| MAUI remote + secure server | 335–680 | CPL phase 4 |
| Camera inputs + multiview | 60–120 | — |
| Zero-copy macOS/Linux (incl. readback via Vulkan/Metal, G3) + production parity | 100–300 | — |
| DeckLink gateway (in/out, 4K, key) | 60–120 | — |
| OMT (in the gateway) | 20–40 | — |
| HDR/10-bit path | 60–200 | — |
| USX/USFM/OSIS, SongSelect text flow | 30–60 | — |
| Alpha video (HAP/ProRes), Lottie/Skottie | 40–120 | — |
| PPTX route (if BP38 does not put it in the MVP) | 80–200 | — |
| Quality-plus: ASan/TSan, SharpFuzz, `[FrameLoop]` analyzer, golden frames as a gate on 3 backends, SBOM | 60–120 | §8.5 [inference] |

The complete end picture remains a multi-year track. The MVP makes the pilot site independent of the interim host app.

---

## 11. Risks and the first spikes

### 11.1 Top 10 risks

| # | Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|---|
| 1 | **Capacity and scope**: after the recalibration only O1 fits in the order of 12–18 months; O2 (≈ 27 mo) and O4 (≈ 41 mo) do not. Capacity leaks: maintenance of the interim package up to 32 h/month, production operations from O1, upgrades. In the IP-consistent scenario O4 is ≈ 5.5–6 years | **certain** (for O2/O4 within 18 mo) | very high | O1 as 12–18-month milestone (BP31); deliveries with standalone value; cutting rules K0–K11 (§10.5); relative stop rule (§10.6); sensitivity table (§10.4); the interim host app remains production; extra capacity (BP11) |
| 2 | **Learning curve Rust + AI-written `unsafe` FFI** with silent errors (UB, use-after-free in FFmpeg buffers or shm) | medium–high | high | `unsafe` only in designated crates with SAFETY review; Miri and fuzzing in the MVP, sanitizers afterwards (§8.5); learning-curve item 0c (250–450 h); S1 as learning project; no NDI FFI in Rust |
| 3 | **wgpu API churn** (a major per quarter; v30 replaced `SurfaceTexture::present()`, for example, V) and outdated knowledge in agents | certain | medium | Pinning; upgrade ≤ 2× per year with golden frames (item U); `hal` in one crate; API notes in the repo |
| 4 | **Zero-copy decode per vendor** does not work stably. On AMD the reference-only mode has been in FFmpeg since April 2025 (V), but stability and memory use are unproven | medium (Windows), high (macOS/Linux) | high | Two Windows paths (G4), choice per vendor in S2 with the AMD generation recorded; copy-back always present; switch Auto/Off per item; K1 |
| 5 | **Text quality** of Parley (0.x) lags behind Skia | medium | medium–high | `skia-safe` as an equivalent candidate in S1, with a go criterion on real songs from the legacy import (G6); or K0a |
| 6 | **NDI**: SpeedHQ costs a lot of CPU with multiple outputs; a slow sender blocks others; licence question on distribution | medium | high | Measure in S1; send thread per sender (§5.2); gateways spread the CPU; render only when there are receivers; do not ship the runtime; additional permission or MIT from the first commit and a legal review (BP29) |
| 7 | **Gateway architecture**: the process boundary costs more than expected. Zero-copy via `OpenExistingHeapFromFileMapping` is a "diagnostic heap" with [unknown] GPU write performance and requires Windows build ≥ 20348 (R); wgpu has no host-memory import (V) | medium | medium | **memcpy is the planning basis** (step F, ≤ 2 ms at 4K); zero-copy only as a measured optimisation on D3D12; measurable trigger in BP28 → NDI in the engine (RK model) |
| 8 | **Frame pacing and present latency**: mixed refresh rates; DWM composition instead of independent flip (+1 frame); `desired_maximum_frame_latency` is a hint; present times on macOS/Linux not measurable | medium | high | Clock domain per output (§1.3); master synchronous, double-buffered composite for the rest (§3.2); independent flip as a gate; reference swapchain in S1; PresentMon, photodiode, HDMI capture; `VK_EXT_present_timing` where available; L1/L9 on macOS/Linux [unknown: measuring tool] until after the MVP |
| 9 | **Avalonia UI work underestimated** | medium–high | medium | UI band 250–450 h; tight scope (no free editor); K6–K9; thumbnails from the engine |
| 10 | **Bus factor 1** (the bridge part is superseded, 21-12-2026): Niels drops out | medium | high | `AGENTS.md`, ADRs and a runbook; a second technician can install and roll back (CPL G7) |

**Ranked lower:**
- macOS/Linux remain under-tested until after the MVP; that is a deliberate choice (BP30);
- the availability of test hardware from AMD and Intel;
- the legal status of the DeckLink gateway and codec patents with software decode (§9);
- a blocking present of one screen via the shared wgpu queue (§3.2) [unknown; S3 tests];
- signing: an OV certificate must be on an HSM or token, which makes signing in CI awkward [dk] (BP39).

### 11.2 The three spikes that prove the architecture

Each spike delivers production code, not throwaway work. The order is **S1 → S3 → S2**:
- S1 delivers the measuring instrument directly;
- S3 is the precondition for O1;
- S2 is only needed before O2.

**S1 — Engine → gateway → NDI end-to-end, with text choice (50–80 h)**

*Build:*
- The Rust engine is driven via the C ABI from a C# test host.
- Contents: a text slide with NL diacritics and a long song text, on a 4K background image, with a dissolve.
- Pipeline: GPU UYVY → readback ring → **memcpy to shared memory** (planning basis) → `Pfc.NdiGateway` sends at readback
  completion, with a send thread per sender and `clock_video` off. In addition, as a measurement: the D3D12 heap via
  `OpenExistingHeapFromFileMapping`.
- Two gateways on two NICs, each with its own `NDI_CONFIG_DIR`.
- `Pfc.Probe` receives on a second PC.
- One display window with `desired_maximum_frame_latency = 1`, master synchronous, measured with PresentMon. For
  comparison a **bare D3D12 reference swapchain** with waitable object on the same PC and monitor (§1.4).
- The text is rendered with **Parley *and* `skia-safe`** and compared in golden frames of ≥ 30 songs from the legacy import (or K0a).
- Platforms: the pilot Windows PC; in addition a trial run on an Apple Silicon Mac and on Linux/X11.

*Go criteria:*
- RC-2-light (1× display 4K at **59.94 Hz**, 2× NDI 1080p59.94, 1× NDI 4K29.97; one clock family) runs 30 min with
  **0 unintended drops** (L11);
- in the variant with the display at 60.00 Hz: conversion repeats ≈ 1 per 16.7 s and otherwise 0 drops;
- GPU p99 ≤ 8.3 ms, with the time per pass reported;
- cue→flip (L1) p95 ≤ 36 ms on the master;
- PresentMode = "Hardware: Independent Flip" (§1.4);
- L3 p99 ≤ 35 ms;
- L4 p95 ≤ 50 ms;
- L16 = 0 bytes in the gateway;
- wake time (step G) p99 ≤ 0.5 ms under this load;
- the 4K sender does not delay the 1080p senders (L3 and L10b per sender);
- the NDI sources are visible only on their own NIC;
- on Mac and Linux 1× 4K30 NDI runs stably;
- the text choice has been made per §3.4.

*Also measure:*
- the SpeedHQ CPU per stream (step H);
- per vendor (NVIDIA, Intel, AMD): whether the D3D12 heap import works, the write bandwidth of the compute shader to
  that heap and the read speed of the CPU in the gateway, versus the memcpy path;
- the difference between readback completion and "next tick";
- the Windows build on the production PC (≥ 20348 needed for the heap import).

*No-go:*
- If the gateway fails on L3 or L13 with the memcpy path, then BP28 (b): NDI in the engine.
- If wgpu fails on present latency, only then reconsider BP21/BP22 before O1 **if the bare D3D12 reference *does* meet
  the norm on the same PC**. If the reference also fails the norm, the norm is adjusted (BP33), not the architecture.

**S3 — Shell ↔ core, recovery and build chain (25–45 h)**

*Build:*
- An Avalonia test app starts `pfc-engine` as a separate process via the launcher.
- Protobuf over the pipe.
- The preview ring in shared memory.
- Two borderless fullscreen outputs on chosen monitors: the master synchronous, the second with its **own present thread**
  and a double-buffered composite. One monitor at a different frequency if available.
- Guard windows under the engine windows (§2.1).
- Crash tests:
  - engine crash with `pfc-guard`;
  - app crash;
  - gateway crash.
- The CI matrix on 3 OSes (macOS nightly).

*Go criteria:*
- the preview runs ≥ 25 fps without UI stutter;
- IPC round trip p99 ≤ 1 ms;
- cue→flip measured separately for master (L1) and non-master (L1 + 1 frame);
- with the guard windows present, PresentMode = "Hardware: Independent Flip" is kept in normal operation;
- engine restart to picture ≤ 2 s; visible interruption ≤ 2 frames (photodiode); NDI keeps running;
- an app crash gives no loss of picture;
- pacing jitter p99 ≤ 2 ms on both monitors, and the non-master screen does not block the master tick;
- "a blocking present of screen B does not delay screen A", tested on Windows **and** on Linux/Vulkan (X11);
- cold CI ≤ 60 min, warm ≤ 15 min;
- builds and starts on macOS and Linux/X11.

*No-go:*
- in the MVP an in-process engine with watchdog (BP23 b); or
- simplify the build chain.

**S2 — Zero-copy hardware decode to wgpu (35–55 h)**

*Build:*
- FFmpeg (pinned version, BP26) with both Windows paths:
  - (A) D3D12VA on the wgpu D3D12 device;
  - (B) D3D11VA → GPU copy to a shared NV12 → NT handle + fence → import.
- On **NVIDIA, Intel and AMD**, as far as available. For AMD it is recorded which generation (Decode Tier 1 or 2) was
  tested.
- On macOS a trial with VideoToolbox → IOSurface → Metal.
- Copy-back as reference.

*Go criteria:*
- 4K60 H.265 (8 and 10 bit) as a loop, together with the S1 outputs, 30 min with 0 unintended drops;
- every frame is decoded and imported before the tick of its PTS (0 late); from that tick to the flip step D applies
  (1 frame, same end point as L1). v1.0 had "decode to screen ≤ 2 frames" without an end point;
- engine CPU ≤ 15 %;
- no GPU→CPU copy in the trace;
- a chosen path per vendor (BP27); on AMD also stability and memory use over 30 min;
- copy-back costs recorded.

*No-go:*
- copy-back for the MVP (K1);
- zero-copy becomes an MVP-plus item.

**Together ≈ 110–180 h** (v1.0: 90–150 h; the extra measurements take time).

**When.** BP2 lets D+ start "immediately after the first Sunday". S1 and S3 do not change the interim package and
can therefore happen earlier, but only as an **option when M2 is on schedule**. The hours then come off the bridge
phase, which runs at 80 h/month without maintenance of the interim package and would otherwise delay M2 [inference].

---

## 12. Decision points for Niels

**Reading the table.**
- The advice is always [inference].
- "When" is the last moment at which the decision is needed.
- BP4–BP20 from CPL remain open; where these points touch them, that is noted.
- These BP21–BP40 replace the BP21–BP32 of RK, the AB1–AB12 of CK and the AV1–AV12 of DM. BP38–BP40 are new in v1.1.

| # | Decision point | Options | For / drawback | Advice | When |
|---|---|---|---|---|---|
| **BP21** | Language of the native core | (a) Rust · (b) C++ · (c) C# maximal (Vulkan in C#) | (a) safe, cargo, wgpu interop; second toolchain, learning curve (0c: 250–450 h) · (b) Skia/Dawn model; memory risk, heavy build · (c) one language; raw Vulkan synchronisation in unsafe C#, Windows driver risk | **(a)**, subject to S1/S2 | After the spikes, before O1 |
| **BP22** | GPU abstraction | (a) wgpu v30 pinned · (b) Dawn · (c) ash + MoltenVK | (a) one API, v30 interop, control over the frame latency (a hint, not a guarantee); quarterly churn · (b) mature interop; no frame-latency control, no semver · (c) control; lots of code | **(a)**; reconsider only if the bare D3D12 reference in S1 *does* meet the norm and wgpu does not | After S1 |
| **BP23** | Process model of the engine | (a) separate process + launcher + guard windows · (b) in-process | (a) crash isolation, live picture stays up; IPC work · (b) simpler; a UI crash means a black picture | **(a)** in production; (b) for tests | After S3 |
| **BP24** | Text rendering | (a) Parley + HarfRust · (b) `skia-safe` · (c) GPU text (vello) | (a) pure Rust, light; 0.x · (b) mature, Skottie later; heavier build · (c) fast; maturity [unknown] | **Choose on the S1 criterion (§3.4)**: (a) if equivalent, otherwise (b). With *r* > 1.25: directly (b) (K0a) | After S1 |
| **BP25** | FFmpeg binding | (a) own `bindgen` layer · (b) `ffmpeg-next` · (c) `rsmpeg` | (a) full hwaccel access; own maintenance · (b) maintenance mode, up to 8.0 · (c) only 6/7 | **(a)** | After S2 |
| **BP26** | FFmpeg: build, version and provenance | Build: (a) LGPL-shared · (b) GPL-shared. Version: (i) 8.1.x · (ii) 9.0.x. Provenance: (x) pinned third-party builds (BtbN) for Windows/Linux, macOS ourselves · (y) build everything ourselves | (a) keeps options open, no x264 · (b) encoders available. (i) known, 8.1.3 of 21-09-2026 · (ii) newest major (9.0.2 of 18-09-2026), longer support [dk]; d3d12va fixes [unknown]. (x) no FFmpeg build in CI, protects the build norm; check hwaccel content, archive source · (y) full control; CI time and maintenance | **(a)**, **(ii)** unless S2 finds a regression in d3d12va/AMF, **(x)** with SHA pin in `native.toml` | Version and provenance before S2; build before O2 |
| **BP27** | Windows decode path | (a) D3D12VA · (b) D3D11VA + shared NV12 · (c) per vendor | (a) no extra GPU copy; AMD: reference-only since April 2025 in FFmpeg, stability unproven · (b) proven (Chromium); one GPU copy, D3D11/12 interop · (c) best of both; two code paths | **(c)** based on S2; default (b) where (a) is not demonstrably stable | After S2 |
| **BP28** | NDI architecture (R3, R6; fills in CPL BP6) | (a) gateway per NIC in C# NativeAOT, memcpy to shared memory (zero-copy on D3D12 as optimisation), send thread per sender, send + receive · (b) NDI in the Rust engine for the main NIC + helper for an extra NIC (RK) · (c) Advanced SDK | (a) one code path, technical isolation of the runtime, reuse of own code, less Rust; process boundary (≤ 1 ms at 1080p) · (b) no process boundary; two code paths, NDI FFI in Rust, runtime in the GPL engine process · (c) neat; License ID, GPL question | **(a)**; switch to (b) if S1 with the memcpy path measures that L3 p99 > 35 ms because of the gateway, or that the gateways exceed L13 | Before O1 |
| **BP29** | Licence of gateway, probe and NDI interop (and later the DeckLink gateway) | (a) GPL-3.0-only without exception · (b) GPL-3.0-only with an **additional permission** (GPL-3.0 §7) for linking with the NDI runtime and later the DeckLink runtime, on all code of which Niels is the sole rights holder · (c) gateway, probe and `Pfc.Interop.Ndi` as **MIT** | (a) simple; but then a GPL program loads the proprietary runtime: only usable internally, legal risk on distribution · (b) remains copyleft; works only if there is no code from the interim host app in those paths · (c) cleanest for those paths; the question whether engine and gateway via the shm contract form one program remains (§5.2). For both: first give NDI-for-Android an explicit licence (it has no LICENSE now; R) | **(b) or (c) from the first commit**, with the rule "no code from the interim host app in `Pfc.Interop.Ndi`, `Pfc.NdiGateway` and `Pfc.Probe`", recorded per path in `REUSE.toml`; the shm contract as a generic, published format; legal review before distribution | Choice at step 0 (first commit); review before distribution outside the pilot site (CPL BP10, G5) |
| **BP30** | Platform scope of the MVP (CPL BP18) | (a) Windows production; macOS arm64/Linux build, smoke and RC-3 · (b) full parity · **plus: macOS x64 yes/no** | (a) fits better in the time; the platform requirement (`requirements.md` r. 27) is only formally covered until after the MVP · (b) +100–300 h. macOS x64: the interim host app currently ships arm64 *and* x64, signed and notarised; without a decision Intel Mac silently drops out | **(a)**, recorded explicitly as such; **macOS x64 only after the MVP**, as an explicit deviation | Now |
| **BP31** | Which delivery is the 12–18-month milestone | (a) **O1 hard** (plan value ≈ 19 mo, with K0 ≈ 18), O2 as the next hard milestone (≈ 27), O4 as MVP goal (≈ 41) · (b) O2 hard within 18 mo · (c) a smaller MVP definition (for example O3-light without preview/take, theme form and song editor, K6–K9) · (d) O4 hard | (a) honestly achievable in the band; the host app remains the control UI for a long time · (b) requires ≈ 90 h/month net or a measured *r* ≈ 0.7; with K0–K5 still ≈ 23 mo · (c) saves ≈ 85–160 h; O4 then remains ≈ 39 mo, so this does not fit either · (d) ≈ 41 mo, requires a lot of extra capacity (BP11) | **(a)**; reassess after S1–S3 with the measured *r* | Now |
| **BP32** | Hours budget and stop rule | **Provisional** plan value (midpoint, incl. −1): O1 ≈ 1,225 h, O2 ≈ 1,640 h, O4 ≈ 2,430 h; P90 = the high band; IP-consistent scenario as pessimistic test; cut line at *r* > 1.25; relative stop rule (§10.6) | A fixed budget before the spikes steers on an untested estimate; after S1–S3 there is a measured *r* | **Adopt provisionally; fix after S1–S3** with the measured *r* | Provisionally at the start of D+; final after S1–S3 |
| **BP33** | R0 norms and reference configurations (CPL BP12) | Adopt or adjust L1–L17 (additive, §1.2) and RC-1–RC-3 | Measurable gates from S1; norms that are too strict cost hours | **Adopt provisionally; recalibrate after S1** (with the D3D12 reference). The AV team confirms RC-1 and the refresh rate of the monitors (59.94 or 60 Hz) | Before S1 |
| **BP34** | Protocol format across the boundary | (a) protobuf · (b) FlatBuffers · (c) MessagePack | (a) mature in Rust and C# · (b) zero-copy reading; more tooling · (c) schemaless, risk of drift | **(a)** | Step 0 |
| **BP35** | Working colour space v1 | (a) 8-bit SDR, gamma-encoded, premultiplied · (b) RGBA16F linear · (c) sRGB target with linear blending | (a) frugal · (b) HDR-ready; 2× bandwidth · (c) a different look than the reference | **(a)**, format as a parameter | Before O1 |
| **BP36** | Location of the server | (a) in the app process · (b) own process | (a) simple · (b) network errors do not touch the app | **(a)** in the MVP; (b) reconsider at MAUI | Before MVP-plus |
| **BP37** | First delivery and order (CPL BP7/BP8) — **also the reading of BP2** | (a) Output Node first (stage → stream → hall), with the NDI presentation source, as an interpretation of BP2: no strangler fig, because the host app does not change and there is no C2/C3 (§10.2) · (b) the .NET app directly, strictly following the letter of BP2 | (a) early production value, really tests the engine; scaffolding ≈ 55–100 h and 2–3 years of two stacks in production · (b) no scaffolding; only after ≈ 3.5 years anything in production | **(a)**, and confirm BP2 explicitly that way | At the start of D+ |
| **BP38** | PowerPoint from speakers in the MVP (R13) | (a) "PDF from the speaker" as working agreement; explicit R13 deviation · (b) PPTX via LibreOffice headless in a helper process → PDF → PDFium · (c) decide after the inventory of current usage | (a) 0 h; speakers must export, animations and video are lost · (b) +80–200 h in O3/O4, larger installer, less faithful · (c) factual; requires the inventory (IP §8.2 point 1) | **(c)**, with (a) as provisional assumption | Before O3 |
| **BP39** | Signing and installer | Signing: (a) Microsoft Artifact Signing in the name of the organisation · (b) OV certificate in a cloud HSM · (c) unsigned within the pilot site. Installer: Velopack or MSIX | (a) fits CI; available to organisations in the EU, possibly with a requirement of three years of demonstrable history (V); not for Dutch private individuals · (b) works everywhere; costs, HSM coupling in CI · (c) free; SmartScreen warnings. To be signed: launcher, engine, gateway, app, probe, MediaProbe and the FFmpeg DLLs. Velopack signs all binaries and updates [dk]. macOS later: entitlements `allow-jit` (.NET) and `disable-library-validation` (NDI dylib from another Team ID) [dk] | **First request the eligibility of the organisation for (a); otherwise (b). Velopack.** Budgeted in 4a | Before O1 (first installation on the production PC) |
| **BP40** | Publication of the code | (a) code repo public from the first commit · (b) public at the first distribution outside the pilot site · (c) private until after the MVP | (a) maximum openness; more care with every commit · (b) satisfies `requirements.md` r. 28 at the moment it has to; no rush · (c) simplicity; tension with r. 28 on distribution | Superseded by D10: one public repository for documents and code from the start (§8.1) | Before the first distribution outside the pilot site |

**What Niels or the team still has to supply:**
- Can all NDI outputs go over one NIC, or are two needed (number of gateways)?
- Which PC becomes the production PC, which GPU vendor is in it (BP27), and which Windows build runs on it
  (≥ 20348 for the D3D12 heap import, §2.5)?
- At what frequency do the monitors and projectors run: 59.94 or 60 Hz (clock domains, §1.3)?
- Can hall and stage run completely via NDI→HDMI decoders (K2)? What is the decoder latency there?
- Does the AV crew want camera pictures on the screens in the first version? That determines whether the Video Input
  layer with cameras moves into the MVP.
- What is Niels' Rust experience? That determines item 0c (250–450 h or 160–320 h).
- How often does PowerPoint come in, and does PDF suffice (BP38; inventory of current usage)?
- Can the organisation apply for Artifact Signing (BP39)?
- Is there test hardware from AMD and Intel, and can the Mac be a self-hosted CI runner (§8.3)?
- Will fork maintenance end up closer to 8 or 32 h/month (sensitivity §10.4)?

---

## 13. Sources

### 13.1 Local

| Source | Used for |
|---|---|
| `requirements.md` r. 8, 11, 14, 17, 21, 27–28 | R0, R3, R6, R9, R13, platforms, GPL and open source |
| `decisions.md` r. 11–15 | BP1, BP2 (r. 12: no strangler fig), BP3, BP19, guiding principle |
| `README.md` r. 29 | No secrets or CCLI numbers |
| Earlier Rust-core, C++-core and .NET-maximal architecture proposals (RK, CK, DM; archived privately) | Base design; norms, NDI readback, guard, decode path, text, licences, hours, build norm, RC configurations, host memory, triggers, jitter, present threads, cutting rule, NDI bridge |
| Earlier impact analysis of a .NET implementation (IP; archived privately) | Measurements of the existing open-source reference, its platforms, YUV/readback, camera, hours, maintenance, strategy C and scaffolding, D+ estimate per item, R7 gate, licences, risks, inventory of current usage |
| Earlier gap analysis (FG; archived privately) | Site AV context; .NET 12 migration; PPTX route via LibreOffice → PDF → PDFium; open question "does PDF suffice?" |
| Earlier draft plan v0.1 (CPL; archived privately) | Hours convention and capacity (maintenance of the interim host app 8–32 h/month), Output Node, milestones M2/M3, limitations of the follower, gate, stop criteria, M2 criteria |
| Earlier research reports (archived privately) | FFmpeg build, NIC via `NDI_CONFIG_DIR`, layer order, CCLI; descriptors, SDR path, YUV outputs, text, soft loop, readback; NDI (fill+key, fractional fps, render at receivers), OMT; layers, output profiles, direct live |
| Niels' own earlier NDI interop code (separate project; 205 lines, counted 03-11-2026); its history: 5 commits, all by Niels; no LICENSE file in that project (R, 03-11-2026) | Reuse of the NDI P/Invoke; licence choice (BP29) |

### 13.2 Web

| # | Source | URL | Consulted |
|---|---|---|---|
| W1, W2 | wgpu releases and CHANGELOG (v30.0.0 01-07-2026, v30.0.1 21-08-2026) | https://github.com/gfx-rs/wgpu/releases ; https://raw.githubusercontent.com/gfx-rs/wgpu/trunk/CHANGELOG.md | 03-11-2026 (RK; J1) |
| J1-a | wgpu-types `SurfaceConfiguration` (`desired_maximum_frame_latency`) | https://docs.rs/wgpu-types/latest/wgpu_types/struct.SurfaceConfiguration.html | 03-11-2026 (J1) |
| W3 | FFmpeg releases: 9.0.2 "Lei" 18-09-2026, 8.1.3 "Hoare" 21-09-2026 (v1.0 named only 8.1 of 16-03-2026) | https://ffmpeg.org/download.html | 03-11-2026 (R; V) |
| V-1 | FFmpeg changelog: D3D12VA decode under "version 7.0" | https://raw.githubusercontent.com/FFmpeg/FFmpeg/master/Changelog | 03-11-2026 (V) |
| V-2 | ffmpeg-cvslog: "avcodec/d3d12va_decode: enable reference-only mode" (April 2025) | https://ffmpeg.org/pipermail/ffmpeg-cvslog/2025-April/148033.html | 03-11-2026 (V) |
| V-3 | FFmpeg `configure` (release/8.1) r. 2004–2008: `decklink` in the nonfree list | https://raw.githubusercontent.com/FFmpeg/FFmpeg/release/8.1/configure | 03-11-2026 (V) |
| V-4 | D3D12 `OpenExistingHeapFromAddress` and `OpenExistingHeapFromFileMapping` (both "special-purpose diagnostic heap"; FileMapping: at least Windows 10 build 20348) | https://learn.microsoft.com/en-us/windows/win32/api/d3d12/nf-d3d12-id3d12device3-openexistingheapfromaddress ; https://learn.microsoft.com/en-us/windows/win32/api/d3d12/nf-d3d12-id3d12device3-openexistingheapfromfilemapping | 03-11-2026 (V; R) |
| V-5 | wgpu CHANGELOG v30.0.0: `SurfaceTexture::present()` → `Queue::present(surface_texture)`; no host-memory import or present-timing API in v29/v30 | https://raw.githubusercontent.com/gfx-rs/wgpu/trunk/CHANGELOG.md | 03-11-2026 (V; R) |
| V-6 | Vulkan `VK_EXT_external_memory_host` (import may be refused) | https://hackage-origin.haskell.org/package/vulkan-3.6/docs/Vulkan-Extensions-VK_EXT_external_memory_host.html | 03-11-2026 (V) |
| V-7 | `VK_EXT_present_timing` (Vulkan 1.4.335, 28-11-2025) | https://www.phoronix.com/news/Vulkan-1.4.335-Released ; https://docs.vulkan.org/features/latest/features/proposals/VK_EXT_present_timing.html | 03-11-2026 (V) |
| V-8 | NDI Send: `clock_video` and the wait behaviour of `send_video_async_v2` | https://docs.ndi.video/all/developing-with-ndi/sdk/ndi-send | 03-11-2026 (V) |
| V-9 | .NET GC latency modes (`SustainedLowLatency`) | https://learn.microsoft.com/dotnet/standard/garbage-collection/latency#low-latency-settings | 03-11-2026 (V) |
| V-10 | BtbN FFmpeg-Builds: `win64-lgpl-shared` and `linux64-lgpl-shared` for n8.1 and n9.0 (release "latest", continually replaced) | https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/latest | 03-11-2026 (V; R) |
| V-11 | Artifact Signing and code-signing options (individuals only US/Canada; organisations also EU/UK) | https://learn.microsoft.com/azure/artifact-signing/quickstart ; https://learn.microsoft.com/windows/apps/package-and-deploy/code-signing-options | 03-11-2026 (V) |
| V-12 | GitHub Actions runner pricing (macOS ×10 on private repositories; secondary sources) | https://docs.github.com/en/enterprise-server@3.17/billing/reference/actions-runner-pricing | 03-11-2026 (V) |
| V-13 | GPL FAQ #MereAggregation ("intimate exchanges of complex internal data structures") | https://www.gnu.org/licenses/gpl-faq.html#MereAggregation | 03-11-2026 (V, via a quotation in mailing-list archives) |
| V-14 | Licences of crates and .NET packages (list in §9) | crates.io API; GitHub API | 03-11-2026 (V) |
| J1-b | FFmpeg D3D12VA hwcontext (own device) | https://ffmpeg.org/doxygen/trunk/hwcontext__d3d12va_8h_source.html | 03-11-2026 (J1) |
| J1-c | ffmpeg-devel: AMD decode via D3D12 (reference-only) | https://ffmpeg.org/pipermail/ffmpeg-devel/2025-March/340830.html | 03-11-2026 (J1) |
| J1-d | Dawn: SharedTextureMemory stable for DXGI/IOSurface | https://dawn.googlesource.com/dawn/+/66335ebb91726f0ef98894818e39701599e6fe2f%5E%21 | 03-11-2026 (J1) |
| J1-e | mpv discussion #13909 (coverage of Vulkan Video per vendor) | https://redirect.github.com/mpv-player/mpv/discussions/13909 | 03-11-2026 (J1) |
| W8, W9 | `ffmpeg-next` 9.0.0; `rsmpeg` | https://docs.rs/crate/ffmpeg-next/9.0.0 ; https://github.com/larksuite/rsmpeg | 03-11-2026 (RK) |
| W10–W12 | NDI release notes, Advanced SDK licensing, configuration files, software distribution | https://docs.ndi.video/all/docs/sdk/release-notes ; https://docs.ndi.video/all/developing-with-ndi/advanced-sdk/licensing ; https://docs.ndi.video/all/developing-with-ndi/sdk/configuration-files ; https://docs.ndi.video/docs/sdk/software-distribution | 03-11-2026 (RK; J1) |
| W15 | `libomtnet` (MIT) | https://github.com/openmediatransport/libomtnet | 03-11-2026 (RK) |
| W17, W18 | Avalonia 12.1; issue #9925 (GPU interop) | https://avaloniaui.net/blog/release-12-1 ; https://github.com/AvaloniaUI/Avalonia/issues/9925 | 03-11-2026 (RK) |
| W19 | .NET NativeAOT interop and libraries | https://learn.microsoft.com/dotnet/core/deploying/native-aot/interop | 03-11-2026 (RK) |
| W22 | Linebender October 2025 (Parley 0.6, HarfRust) | https://linebender.org/blog/tmil-22/ | 03-11-2026 (RK) |

---

## Appendix A — Jury scores and why the other proposals were not chosen

### A.1 Scores

| Proposal | Jury 1 (real-time video) | Jury 2 (builder fit) | Average | Core of the verdict |
|---|---|---|---|---|
| **Rust core (RK)** | **7.5** | **7.0** | **7.25** | Cleanest boundary (no frame across the boundary, C ABI of ≈ 10 functions); demonstrable control over the present queue; verified wgpu v30 interop; light toolchain; the safest way to let AI agents write native code. Weak: an extra frame cue→NDI, overly optimistic hours, a Windows decode path that leans on D3D12VA |
| C++ core (CK) | 7.0 | 5.5 | 6.25 | The most proven video path (D3D11VA → SharedTextureMemory), the best NDI readback design, the most honest planning and the strongest licence analysis. Weak: Dawn without frame-latency control and semver, the heaviest build chain, memory risk of AI C++, bus factor |
| .NET maximal (DM) | 5.5 | 6.0 | 5.75 | Best builder fit and jitter discipline, measurable triggers, clever bridges. Weak: raw Vulkan in unsafe C#, Vulkan Video as Windows preference, MoltenVK, linear blending, host app off only after 22–39 months |

Both juries chose RK as the winner.

### A.2 Why not the C++ core
- **Present latency.**
  - Dawn offers no control over the frame latency on the surface. CK says so itself and includes a
    native swapchain as a fallback.
  - wgpu does have that control (J1-a). For R0 this weighs heaviest.
- **Build chain.** Dawn and Skia from source, pinned to a Chromium branch without semver, via CMake/vcpkg on three OSes.
  CK itself sets a cold CI build of 60 minutes as the norm. For a single builder at 20 h/week
  that is a known time sink [dk].
- **Memory safety.** CK itself calls the risk of AI-written C++ "real", with likelihood medium and impact high. The target is 25–30k lines of C++ that a C# builder has to review, with a bus factor that it names
  as risk 9.
- **wgpu rejected on outdated data.** CK used v29.0.3, taken from a Dependabot PR in another project,
  whereas v30 with the zero-copy interop came out on 01-07-2026 (W2).
- **What was adopted** (§0):
  - NDI sending at readback completion and readback pressure (G1);
  - the D3D11VA path (G4);
  - `skia-safe`/Skottie (G6);
  - `pfc-guard` (G7);
  - the reference scenario and the L norms (G8);
  - the more honest hours and AB8 (G11);
  - the licence nuances and the MIT helper idea (G15);
  - the build norm (G16).

### A.3 Why not .NET maximal

- **"Zero lines native" moves the hardest code to unsafe C#.** That concerns raw Vulkan via Vortice.Vulkan: barriers,
  synchronisation, swapchains and external memory. There is no ASan, TSan or Miri for that.
  - The safety rule contradicts itself: `unsafe` only in `Pfc.Interop.*`, while the Vulkan backend is in
    `Pfc.Engine.Gpu`.
- **Windows, the production platform.**
  - Vulkan Video as preferred path is the least mature per vendor and generation (J1-e).
  - The fallback D3D11VA → Vulkan lacks the mandatory GPU copy [dk].
  - If it disappoints, a D3D12 backend costs +200–400 h.
- **macOS** runs via MoltenVK, a translation layer. The **linear blending** deviates from the usual look.
- **Planning.**
  - MVP-1 (engine live, the interim host app operates) costs 820–1,460 h, i.e. 13–23 months.
  - The interim host app goes off only after 22–39 months.
- **Counter-evidence.** Established commercial software itself uses .NET only as a shell.
- **What was adopted** (§0):
  - host-memory readback (G3);
  - present thread per swapchain (G5);
  - RC configurations, PresentMon and photodiode (G8);
  - the triggers as boundary rule (G9);
  - the jitter discipline and the analyzer (G10);
  - the UI hours (G11);
  - cutting rule K2 (G12);
  - the NDI presentation source (G13);
  - the media probe (G14);
  - the gateway-in-C# model with reuse of `NdiNativeMethods.cs` (G2).

### A.4 What both juries had in common

- All three proposals choose the same, correct base pattern:
  - GPU composition;
  - YUV before an async readback ring;
  - the engine as a separate process;
  - `NDI_CONFIG_DIR` per process for R6;
  - the engine first as Output Node alongside the interim host app.
- The licences are fundamentally in order for all three (GPL-3.0-only, NDI runtime loaded dynamically and not shipped,
  FFmpeg without nonfree). The verification showed that a GPL-3.0-only gateway without an exception does still load the
  proprietary runtime; that is why BP29 now chooses between an additional permission and MIT, both with a legal review.
- macOS and Linux are in the MVP only as build plus smoke test. That formally covers the platform requirement
  (`requirements.md` r. 27), but Niels must decide it explicitly (BP30).

---

## Appendix B — Handling of the grafts, corrections and verification

### B.1 Grafts that were adjusted or not adopted

| Graft | Decision of the editors | Reason |
|---|---|---|
| J1: keep NDI for the main NIC in the engine process | **Adjusted.** Uniform gateway, with the readback in shared memory; NDI in the engine remains the measured fallback (BP28 b) | Combines J1's R0 goal (no memcpy) with J2's simplicity and licence isolation. The hop is an OS event [dk]; S1 measures it |
| J1: re-estimate to ≈ 950–1,650 h | **Came out higher**: v1.0 1,145–2,075 h; v1.1 1,635–3,015 h (without step −1) | v1.0: J2's learning-curve item and a UI band between CK and DM. v1.1: reconciliation with IP and the items from the verification (§10.4, "Verification") |
| J2: the NDI send process in C# | **Adopted and extended**: receiving also runs via the gateway | One place for the NDI runtime; no NDI FFI in Rust. Deviates from fallback in BP28 |
| CK: FlatBuffers | **Not adopted** (BP34) | CK's argument (Abseil in C++) does not apply at a Rust/C# boundary |
| DM: linear blending | **Not adopted** (BP35) | Deviating look relative to the reference (J1) |
| CK: SDL3 for windows | **Not adopted** | winit is the native choice in Rust and provides the same functions [dk] |

### B.2 Corrections to source references in the proposals

- **`decisions.md` BP1–BP3** are on **r. 11–13** (BP19 on r. 14, the guiding principle on r. 15). RK named r. 39–42 (J2;
  re-read by the editors).
- **The bandwidth claim 2.0 → 1.0 GB/s** is in IP and in an earlier research report ("saves
  ~1 GB/s"). The line references in RK and CK were corrected (J2; re-read).
- **The text raster of a commercial reference product.** Jury 2 questioned a line reference in an earlier research
  report. Re-read: the module description and the inference that text is rasterised to a bitmap are both correct for
  their own claim.
- **The wgpu version in CK** (v29.0.3) has been replaced by v30.0.x (W1, W2).

### B.3 What the editors read through themselves (03-11-2026)

- `requirements.md` r. 8, 17, 27; `decisions.md` r. 11–15; `README.md` r. 29.
- the earlier analyses, research reports and plan referred to above (archived privately).
- `NdiNativeMethods.cs`: exists, 205 lines.
- The three proposals, in full.

**Not verified by the editors themselves.** The web checks of the juries (J1-a through J1-e), of RK (W…) and of the
verifiers (V) have been adopted with their date. That applies in particular to:
- the behaviour of `desired_maximum_frame_latency` per backend (wgpu itself calls it a hint, V);
- the licences from the crates.io and GitHub API (§9, V-14);
- the CI prices (V-12, secondary sources) and the eligibility requirements of Artifact Signing (V-11).

**Checked by the editors themselves in v1.1 (R, 03-11-2026):**
- the D3D12 APIs (V-4): `OpenExistingHeapFromFileMapping` exists, requires build 20348 and is *also* a "special-purpose
  diagnostic heap";
- the FFmpeg releases (W3): 9.0.2 (18-09-2026) and 8.1.3 (21-09-2026);
- the wgpu CHANGELOG (V-5): `Queue::present`, no host-memory import, no present-timing API in v29/v30;
- BtbN builds (V-10): `lgpl-shared` for win64 and linux64, n8.1 and n9.0;
- the history and LICENSE status of Niels' own earlier NDI interop code;
- the earlier gap analysis; `decisions.md` r. 8–16; `requirements.md` r. 20–30.

**Numbers recalculated (v1.1).**
- Step −1: 60–150.
- Step 0: 70–130 + 110–180 + 250–450 + 40–90 = 470–850.
- O1: 90–160 + 60–110 + 55–100 + 25–45 + 25–45 + 20–35 + 10–20 + 40–80 = 325–595.
- O2: 120–220 + 40–70 + 55–100 + 30–60 + 15–30 = 260–480.
- O3: 60–110 + 30–70 + 60–110 + 250–450 + 30–60 + 10–20 = 440–820.
- O4: 50–100 + 30–50 = 80–150.
- U: 60–120 (30–60 before O2, 30–60 after).
- Total step 0 through O4 plus U: 1,635–3,015; including −1: 1,695–3,165.
- Cumulative (incl. −1): O1 855–1,595; O2 = O1 + 260–480 + 30–60 = 1,145–2,135; O3 = O2 + 440–820 + 30–60 =
  1,615–3,015; O4 = O3 + 80–150 = 1,695–3,165.
- Months: up to O1 hours ÷ 64; thereafter the difference ÷ 55. Example O2 low: 855 ÷ 64 = 13.4; + 290 ÷ 55 = 5.3; together
  18.7.
- Step budget (§1.2): cue→flip p99 = 5 + 1 + 16.7 + 16.7 = 39.4 ms; cue→NDI-send p99 = 5 + 1 + 16.7 + 10 + 0.5 + 0.5
  = 33.7 ms; GPU budget RC-2: 2.0 + 2.0 + 0.6 + 0.6 + 0.9 + 0.8 + 0.3 + 0.4 + 0.7 = 8.3 ms.
- Cut line: K0 = 40–90; K1–K5 = 105–200; K6–K11 = 115–220; together 260–510; O4 with all cutting rules = 1,695 − 260 …
  3,165 − 510 = 1,435–2,655.
- Spikes: 50–80 + 25–45 + 35–55 = 110–180.
- Reconciliation: IP-consistent sum = 100 + 120 + 335 + 65 + 200 + 15 + 0 + 30 + 25 + 160 + 190 + 190 + 160 = 1,590 (low)
  and 280 + 560 + 1,440 + 290 + 895 + 80 + 0 + 190 + 130 + 560 + 575 + 510 + 320 = 5,830 (high).

---

## Verification

*Processing of the verification round on v1.0 (03-11-2026), by the final editors. Two lenses: performance and
licence/buildability.*

### Counts

| Lens | Blocker | Major | Minor | Total | Processed | Partly processed | Rejected |
|---|---|---|---|---|---|---|---|
| Performance | 1 | 3 | 7 | 11 | 11 | 0 | 0 |
| Licence/buildability | 1 | 9 | 9 | 19 | 17 | 2 | 0 |
| **Total** | **2** | **12** | **16** | **30** | **28** | **2** | **0** |

No finding was rejected. Two were partly processed (B18, B19). For P4, P11 and B1 the editors deliberately deviated from
or supplemented the proposed fix; the reason is in the table. Where the verifier gave a source, it was checked by the
editors themselves for P4, P5, B7 and B16 (R); the other web sources have been adopted as (V).

### Performance

| # | Severity | Finding | What was done | Where |
|---|---|---|---|---|
| P1 | blocker | Step budget adds up to more than L1 (p50 ≈ 45 ms against 33 ms); S1 gate fails by construction | **Processed.** Definition split into cue→flip and glass-to-glass; additive budget (steps A–J) with summation table; L1 p50 ≤ 29, p95 ≤ 36, p99 ≤ 40 ms; L2, L3, L8 and S2 with the same end points; independent flip as hard gate (+1 frame without); no-go only after comparison with a bare D3D12 reference swapchain | §1.1, §1.2, §1.4, §11.2 |
| P2 | major | Present thread for the master costs an extra frame, race on the composite, presents via the shared queue, tick source per backend | **Processed.** Master synchronous from the render thread; double-buffered composite with atomic "latest ready" index for non-master screens (+1 frame, D′); risk of the shared queue named with an S3 test also on Linux/Vulkan; tick source on Windows from the waitable object/DXGI statistics, on macOS/Linux [unknown] until RC-3 | §3.2, §5.1, §1.3, §11.2 |
| P3 | major | Mixed frequencies make "0 drops" unachievable; vsync against rational grid; G1 against L10; `clock_video` not fixed | **Processed.** Clock domain per output; L11 counts deliberate conversion separately with an expected value; RC-2 and S1 at 59.94 Hz plus a mixed variant; L10 split into timecode (exact) and send jitter (σ ≤ 2 ms); `clock_video`/`clock_audio` = false | §1.2, §1.3, §5.2, §11.2 |
| P4 | major | Wrong D3D12 API for sharing between processes; no host-memory import in wgpu; Vulkan import uncertain | **Processed, with an own supplement.** `OpenExistingHeapFromFileMapping` (build ≥ 20348); memcpy as planning basis; zero-copy only D3D12 as measurement; Vulkan/Metal to MVP-plus. The editors themselves established that the FileMapping variant is also a "diagnostic heap" (V-4), which strengthens the choice of memcpy as basis | §0 G3, §2.5, §1.2 (F), §11.1 risk 7 |
| P5 | minor | D3D12VA since 7.0, not 6.1; reference-only patch already merged | **Processed.** Version corrected; AMD risk rewritten to "stability unproven"; S2 records the AMD generation; sources V-1 and V-2 | §4.1, §11.1 risk 4, §13.2 |
| P6 | minor | Present times on Vulkan/Metal not with the named means | **Processed.** `VK_EXT_present_timing` with fallback; L1/L9 on macOS/Linux [unknown: measuring tool] until after the MVP; photodiode as the only source there | §1.4, §1.2 (L9) |
| P7 | minor | Step norm per composition and L12 per tick do not add up | **Processed.** GPU budget per pass for RC-2 that adds up to 8.3 ms; GPU time per pass in the engine trace and in the PR gate | §1.2, §1.4, §8.4 |
| P8 | minor | Async send waits for the previous frame; threading model missing; L3 end point unclear | **Processed.** One send thread per sender with its own wake object; L3 = start of the call, return logged separately; S1 measurement "4K sender does not block 1080p" | §5.2, §1.1, §2.3, §11.2 |
| P9 | minor | 0 bytes per cue unachievable in the app path; `SustainedLowLatency` requires background GC | **Processed.** L16 limited to gateway and preview reader; new L17 (GC pause p99 ≤ 2 ms, soak with 10,000 songs); reuse of protobuf messages; `ConcurrentGarbageCollection=true` with CI check | §1.2, §2.3, §2.6, §8.4 |
| P10 | minor | Guard mechanism missing | **Processed.** Chosen: guard window per output under the engine window; alternative rejected with reason; S3 measures the interruption (≤ 2 frames) and whether independent flip is kept | §2.1, §1.2 (L15), §11.2 |
| P11 | minor | `eventfd` does not exist on macOS and has no name; wake time without norm | **Processed, with a supplement.** Waking per OS specified and the wake-time norm (p99 ≤ 0.5 ms) included as S1 measurement. Own addition: the norm was also put in the additive budget as step G, so that it counts in L3 | §2.3, §1.2, §11.2 |

### Licence and buildability

| # | Severity | Finding | What was done | Where |
|---|---|---|---|---|
| B1 | blocker | No reconciliation per item with IP; estimates a factor 2–4 lower | **Processed, with an own approach.** Reconciliation table per IP item with MVP fraction, IP-consistent band, v1.0, v1.1, factor and reason. The IP-consistent band was derived by the editors themselves (sum 1,590–5,830 h, matches IP's 1,920–5,600 h) instead of the verifier's example "O2 ≈ 1,300–2,500 h". Items > 1.5× below IP stand only with a scope reason and a spike that tests them. BP32 is now a provisional plan value until after S1–S3 | §10.4, BP32 |
| B2 | major | Summary suggests the MVP fits in 12–18 months | **Processed.** Summary and §10.3 rewritten: only O1 fits (≈ 19 mo, with K0 ≈ 18); O2 ≈ 27, O4 ≈ 41 mo; reference point = start of D+ (≈ July 2027), from now + 8 mo. BP31 with four options, including a smaller MVP (c) | Summary, §10.3, BP31 |
| B3 | major | Stop rule triggers already with perfect execution | **Processed.** Relative thresholds per moment (12, 18, 27 months) with low, mid and high calculated; they trigger in the high scenario, not in the base scenario | §10.6 |
| B4 | major | Learning-curve item lower than IP without a new language | **Processed.** 0c = 250–450 h including Avalonia, depending on the Rust experience (160–320 h if it exists) | §10.4, §12 |
| B5 | major | 0a and 4a far too low for the quality and build programme | **Processed (both routes).** 0a 70–130, 4a 50–100, new item 0d quality harness 40–90; ASan/TSan, SharpFuzz, own analyzer, golden gates on three backends and SBOM to MVP-plus; pinned BtbN builds for Windows/Linux in BP26 | §8.2–8.5, §10.4, BP26 |
| B6 | major | Capacity leaks: midpoint of maintenance of the interim package, production operations, upgrades | **Processed.** Production operations 6–12 h/month from O1; item U 60–120 h incl. .NET 12 before November 2028; sensitivity table 48/64/72 h/month | §10.2, §10.4 |
| B7 | major | BP29 advice (a) lets a GPL program load the runtime; process boundary legally weak | **Processed.** BP29 with three options; advice (b) or (c) from the first commit, no code from the interim host app in those paths, licence per path, license Niels' earlier NDI interop code first; "runtime outside the GPL engine" weakened to technical isolation; shm contract as generic format | §5.2, §9, §2.3, BP29 |
| B8 | major | DeckLink shim in the engine conflicts with the NDI principle; contradiction about the headers | **Processed.** Own DeckLink gateway process as default; header status aligned (Boost-like [dk], SDK under EULA, headers outside the repo until the review) | §2.2, §2.4, §5.3, §9 |
| B9 | major | O1/O2 resembles strangler fig C1, while BP2 excludes it | **Processed.** Paragraph "Relation to BP2"; scaffolding budgeted separately (item 1h, together ≈ 55–100 h); BP37 asks to confirm BP2 explicitly that way | §10.2, §10.4, BP37 |
| B10 | major | PPTX dropped without a decision; regression on R13 | **Processed.** BP38 with three options; R13 deviation explicit in §10.1; PPTX route and hours named | §4.4, §10.1, BP38 |
| B11 | minor | macOS x64, Windows signing, notarisation entitlements missing | **Processed.** macOS x64 in BP30; new BP39 signing and installer; entitlements as precondition; budgeted in 4a | §8.3, BP30, BP39 |
| B12 | minor | CI costs on a private repository; runner isolation | **Processed.** macOS nightly or on label; cost item €0–100/month; runner outside the AV network or only merged code | §8.3 |
| B13 | minor | Allowlist not in SPDX IDs; FreeType choice | **Processed.** Exact SPDX allowlist with exclusions; table with checked licences and date (adopted from V, not queried again); FreeType dual licence named | §9 |
| B14 | minor | Notices do not cover native binaries; skia-safe fetches binaries live | **Processed.** `third_party/native.toml`; archive FFmpeg source; `SKIA_BINARIES_URL` with mirrored cache | §8.1, §8.2, §9 |
| B15 | minor | Disclosure and licence per path not arranged | **Processed.** Separate code repo; licence per path in `REUSE.toml`; new BP40 publication moment | §8.1, BP40 |
| B16 | minor | FFmpeg 9.0 is already out; version choice not argued | **Processed.** W3 updated and checked ourselves; version pin in BP26 (advice 9.0.x unless S2 finds a regression); one FFmpeg major in item U | §4.1, §8.2, BP26, §13.2 |
| B17 | minor | Codec patents missing | **Processed.** Included in the legal review, with the option to switch off HEVC software decode in distribution builds | §9 |
| B18 | minor | Spikes before M2 delay M2; M2→M3 not budgeted | **Partly processed.** M2→M3 as step −1 (60–150 h) in the calendar; S1/S3 before M2 only as an option if M2 is on schedule. Own approach: the start date of D+ was not shifted (BP2: start directly after M2), but step −1 counts in the months after the start | §10.4, §11.2 |
| B19 | minor | Unclear whether ±50 % comes on top of the bands | **Partly processed.** Recorded that the band *is* the margin and "high" counts as P90. A separate P90 column was not added: the high band fulfils that role and BP31/BP32 use it explicitly | Reader's guide, §10.4, BP32 |

### What this means for the verdict

- **The architecture stands** (Rust engine, wgpu, gateway per NIC, process model). The performance findings led to
  sharper definitions and a different present design for the master, not to a different technology choice.
- **The planning changes substantially.** v1.0 promised O2 in ≈ 15 months. After reconciliation and the missing items
  that is ≈ 27 months; only O1 fits in the order of 12–18 months. In the IP-consistent scenario it is longer still.
- **Until S1–S3 all hours are provisional.** The first hard calibration is the measured *r* after the spikes (BP32).
