# Development environment: on the Unraid server or on a laptop

*04-11-2026. Status: **open**. Niels has asked what is needed to develop on his Unraid server
instead of on the laptop, preferring Docker and a VM if there is no other way. For now he
continues on another laptop (see `START-HERE.md`). This document preserves the trade-off, so that the choice can
be made later without new investigation.*

## What the project requires of a development environment

From `analysis/target-architecture.md` (v1.1, §8) and `plan/plan-v0.3.md`:

- Rust toolchain (stable, clippy, `cargo deny`, `cargo audit`; `cargo-nextest` is our own choice as test runner, not
  from the target architecture; Miri and `cargo-fuzz` for the quality harness), .NET 10 SDK, protobuf, FFmpeg development libraries,
  Vulkan loader.
- NDI SDK (EULA to be accepted by Niels; never in a repo).
- For the Windows part: MSVC Build Tools, Windows SDK, Rust `msvc` target, .NET NativeAOT for `win-x64`,
  PresentMon, NDI Tools, Velopack.
- A GPU for real rendering, hardware decode and latency measurements; a screen on that GPU for
  cue→flip measurements (norm L1 in the target architecture).

## What can be done in a Linux container on Unraid (Docker)

- Everything that is platform-independent: building and testing the Rust engine, the C# projects (`Pfc.Import`, domain,
  storage, server, Avalonia logic), protobuf and ABI tests, `cargo deny`, licence checks (`reuse lint`).
- Vulkan with a software GPU (lavapipe) for golden frames as a smoke test. With a passed-through NVIDIA card
  (Unraid Nvidia plugin, `--gpus all`) or Intel/AMD (`/dev/dri`) also real Vulkan rendering and
  hardware decode under Linux.
- Sending and receiving NDI with the Linux NDI runtime, provided the container has host networking (mDNS and the
  NDI ports).
- Claude Code with agents and workflows. The Claude desktop app on a laptop can start a session on that
  host via SSH; for long runs `claude` in a `tmux` session via SSH is more robust, because it survives a dropped
  connection.
- A self-hosted GitHub Actions runner for the Linux jobs.

## What cannot be done in a Linux container

- D3D12, the Windows screen outputs, PresentMon and the WARP golden frames that in the target architecture are the gate
  for the MVP.
- .NET NativeAOT for `win-x64` (gateway, probe): cannot be cross-compiled from Linux. Rust to
  `x86_64-pc-windows-msvc` is possible with `cargo-xwin`, but testing still cannot be done then.
- Velopack installer, signing, MSIX.
- Any real cue→screen measurement: that requires a monitor on a graphics card.

## Two set-ups

### A. Docker devbox (always worthwhile)

Own image `pfc-devbox` (Dockerfile in the code repo): Ubuntu 24.04 with Rust stable plus clippy/deny/audit,
.NET 10 SDK, protobuf, FFmpeg-dev, Vulkan loader plus lavapipe, `gh`, Claude Code, sshd and an
ordinary user. Persistent volumes for home and repos; an **encrypted** folder outside every repo for the
copy of the legacy system's data folder. SSH key from the laptop; the host as an SSH connection in the Claude desktop app;
inside it `claude` and `gh auth login` (tokens stay in the container, outside OneDrive).

### B. Windows 11 VM with GPU passthrough (only if a graphics card is free)

VFIO passthrough of the card, virtio drivers, a dummy HDMI plug so that the card really flips at 60 Hz, Sunshine
or Parsec to watch along (RDP disturbs exactly what is being measured), OpenSSH server so that Claude Code can
run there too, and the Windows toolchain above. Also the Windows CI runner. Windows licence needed. Measurements from a
VM are indicative; the norm is measured on the production PC.

### Without a free graphics card

No VM. Windows builds via the GitHub-hosted Windows runner (sufficient for builds on a public repository,
not for GPU tests). All Windows/GPU runtime work on a test PC at the pilot site, as the target architecture §8.3
already provides. The production PC is never a runner.

## What stays on real hardware, regardless of the choice

The baseline measurement (step 0.3), the latency figures of S1 and S2 on the production PC, hardware decode per vendor to
the extent that vendor is not in the server, the test with all outputs at the same time (3.2), the installation on the
production PC (3.7).

## Advice

Docker devbox (A) as the permanent build place for the agents; the Windows VM (B) only if the server can spare a card,
otherwise the test PC in the church for that part.

## Still needed from Niels to set this up

1. Does the Unraid server have a graphics card that can be freed for a VM or container? Make and model.
2. CPU (cores), RAM, free disk space.
3. Unraid version.
4. Is the server at home or in the church, and is there already SSH access from the laptop?

As soon as this is known: finish this document, add a step "0.0 Development environment" to `plan/plan-v0.3.md`
and create the Dockerfile plus compose definition in the code repo.
