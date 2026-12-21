#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Build the Windows installer (Inno Setup 6) from a staged release folder.
# Usage: installer-windows.sh <staged folder> <output folder>; PFC_VERSION must be set. Windows runners only.
set -euo pipefail
stage="${1:?usage: installer-windows.sh <staged folder> <output folder>}"
out="${2:?usage: installer-windows.sh <staged folder> <output folder>}"
version="${PFC_VERSION:?PFC_VERSION is not set}"
root="$(cd "$(dirname "$0")/../.." && pwd)"

if [ ! -f "$stage/pfc-desktop.exe" ]; then
  echo "installer skipped: no desktop app in $stage"
  exit 0
fi

# Windows file versions are four numbers: X.Y.Z plus the nightly number (0 for a stable release).
core="${version%%-*}"
build=0
if [[ "$version" =~ -nightly\.([0-9]+)$ ]]; then build="${BASH_REMATCH[1]}"; fi
file_version="$core.$build"

iscc_unix="/c/Program Files (x86)/Inno Setup 6/ISCC.exe"
if [ ! -f "$iscc_unix" ]; then
  echo "Inno Setup not found; installing it with Chocolatey"
  choco install innosetup -y --no-progress >/dev/null
fi

mkdir -p "$out"
# "-D" rather than "/D", and no MSYS path conversion: Git Bash would rewrite "/D..." into a path.
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' "$iscc_unix" -Q \
  "-DAppVersion=$version" \
  "-DFileVersion=$file_version" \
  "-DSourceDir=$(cygpath -w "$(cd "$stage" && pwd)")" \
  "-DOutputDir=$(cygpath -w "$(cd "$out" && pwd)")" \
  "$(cygpath -w "$root/installer/windows/pfc.iss")"
ls -la "$out"/*-setup.exe
