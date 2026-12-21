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
find "$out" -maxdepth 1 -name "*-setup.exe" -exec ls -la {} +

# Setup and the uninstaller only accept "/" options (a "-" option opens the wizard and waits), so MSYS path
# conversion is switched off for them; "timeout" stops a wizard that waits for input anyway.
# Smoke test on the runner: silent all-users install with the firewall task, check the files and the firewall rule,
# then a silent uninstall that must remove both.
if [ "${PFC_INSTALLER_TEST:-1}" = 1 ]; then
  setup=$(find "$out" -maxdepth 1 -name "*-setup.exe" | head -1)
  dir="${RUNNER_TEMP:-/tmp}/pfc-install-test"
  dir_win=$(cygpath -w "$dir")
  rm -rf "$dir"
  MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' timeout 600 "$setup" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ALLUSERS \
    "/DIR=$dir_win" "/TASKS=firewall" "/LOG=$dir_win.log"
  for f in pfc-desktop.exe pfc-host.exe pfc-import.exe pfc-engine.exe Pfc.NdiGateway.exe LICENSE VERSION unins000.exe; do
    [ -f "$dir/$f" ] || { echo "installer test: $f missing after install"; cat "$dir.log" || true; exit 1; }
  done
  rules=$(MSYS_NO_PATHCONV=1 netsh advfirewall firewall show rule name="Presenter for Church" | grep -c '^Rule Name' || true)
  [ "$rules" -ge 3 ] || { echo "installer test: expected 3 firewall rules, found $rules"; exit 1; }
  MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' timeout 300 "$dir/unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
  for _ in $(seq 1 30); do [ -f "$dir/pfc-desktop.exe" ] || break; sleep 1; done
  [ ! -f "$dir/pfc-desktop.exe" ] || { echo "installer test: files left after uninstall"; exit 1; }
  if MSYS_NO_PATHCONV=1 netsh advfirewall firewall show rule name="Presenter for Church" >/dev/null 2>&1; then
    echo "installer test: firewall rules left after uninstall"; exit 1
  fi
  echo "installer test: install, firewall rules and uninstall OK"
fi
