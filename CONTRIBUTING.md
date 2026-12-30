# Contributing

## Pull requests

- `main` is protected. Every change goes through a pull request, which is squash-merged.
- Required checks: **`ci-gate`** (all lint, test and build jobs) and **`pr-title`**.
  CodeQL runs on every pull request as well. Dependency review runs once the repository variable
  `DEPENDENCY_REVIEW` is `on` (the dependency graph answered 403 on this SHA-256 repository).
- Third-party actions are pinned to a commit SHA; Dependabot keeps them up to date.
- Open review conversations must be resolved before merging.

## Commit convention

Pull request titles follow [Conventional Commits](https://www.conventionalcommits.org/). Because pull requests
are squash-merged, the title becomes the commit on `main`, and the commits on `main` decide the version number.

```
<type>(<optional scope>)<optional !>: <description>
```

| Type | Use for | Version effect |
|---|---|---|
| `feat` | a new capability | minor |
| `fix` | a bug fix | patch |
| `perf` | a performance improvement | patch |
| `refactor`, `test`, `build`, `ci`, `docs`, `style`, `chore` | everything else | patch |
| `revert` | reverting an earlier change | patch |

A `!` after the type or scope, or a `BREAKING CHANGE:` line in the body, marks a breaking change: major from
1.0 onwards, minor before 1.0. Suggested scopes: `engine`, `shm`, `gateway`, `ndi`, `operator`, `remote`,
`import`, `probe`, `design`, `plan`, `ci`, `deps`.

Commits inside a pull request may be written freely; only the title counts.

## Versions and releases

- The version is computed by `tools/ci/version.sh` from the commits since the last stable tag `vX.Y.Z`.
  Before the first stable tag the project works towards `0.1.0`.
- Every merge to `main` publishes a **nightly pre-release** `vX.Y.Z-nightly.N` with the Windows installer
  (`pfc-<version>-windows-x64-setup.exe`, Inno Setup, `installer/windows/pfc.iss`), the Windows and Linux zips,
  the Android app and the Docker images of the central server and its MCP server. The newest 10 nightlies are kept.
- The two images also go to the container registry `ghcr.io/nielsverhoeven` (`pfc-central`, `pfc-central-mcp`), tagged with the
  version and with `nightly` or `latest`. They are the images the end-to-end tests ran against, plus the licence texts and
  labels (`tools/ci/package-central.sh`).
- Pull requests build and test the code but do not package it. The zips and the installer (with its silent
  install/uninstall test) are built only by the release after a merge to `main`.
- A **stable release** is published by running the `release` workflow by hand with `kind = stable`.
- Every stable release also gets a tested WinGet manifest (`.github/workflows/winget.yml`). It is sent to Microsoft only when
  the repository variable `WINGET_SUBMIT` is `on`: see `docs/winget.md`. Nightlies never go to WinGet.
- Builds receive the version as `PFC_VERSION` (environment variable, Rust) and `-p:Version=...` (.NET).

## Build layout expected by CI

CI builds whatever exists, and skips the rest:

- Rust workspace in `src/native` (`cargo fmt`, `clippy -D warnings`, `test`, release build).
- .NET solution `src/dotnet/*.slnx` or `*.sln` (`dotnet test`), with the SDK from `src/dotnet/global.json`.
  Keep the MAUI app **out of** this solution; CI builds it separately.
- NativeAOT publish of `src/dotnet/Pfc.NdiGateway`.
- The MAUI remote app: the first `.csproj` under `src` with `<UseMaui>true</UseMaui>`; Android is built and
  packaged, iOS is compile-checked for the simulator (no signing), only when the remote app or its contracts changed.
- `tools/ci/e2e-smoke.sh`: end-to-end smoke test, and `tools/ci/package.sh`: release packaging.

## Repository settings as code

The rulesets are in `.github/rulesets/` and are applied, together with the merge, security and Actions
settings, by `tools/repo/apply-settings.ps1` (GitHub CLI, repository admin). Change the JSON and run the script
again rather than editing the settings by hand.

## Licence

All code is GPL-3.0-only with SPDX headers; `reuse lint` must pass. See `REUSE.toml` and `LICENSES/`.
