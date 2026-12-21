#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Collect the release binaries of one platform into dist/pfc-<version>-<platform>.zip.
# Usage: package.sh <platform>   (windows-x64 or linux-x64); PFC_VERSION must be set.
set -euo pipefail
platform="$1"
version="${PFC_VERSION:?PFC_VERSION is not set}"
ext=""
[ "${RUNNER_OS:-}" = Windows ] && ext=.exe
stage="dist/pfc-$version-$platform"
mkdir -p "$stage"
for f in src/native/target/release/pfc-engine"$ext" src/dotnet/out/Pfc.NdiGateway"$ext"; do
  [ -f "$f" ] && cp "$f" "$stage/"
done
# The desktop app, pfc-host and pfc-import (self-contained, published by tools/ci/publish-app.sh). The engine and
# the gateway sit next to them, which is where the binary lookup of the app finds them.
if [ -d src/dotnet/out/app ]; then
  cp -R src/dotnet/out/app/. "$stage/"
fi
if [ -z "$(ls -A "$stage")" ]; then
  echo "nothing to package for $platform"
  rm -rf dist
  exit 0
fi
cp LICENSE "$stage/"
[ -f NOTICE ] && cp NOTICE "$stage/"
[ -f docs/getting-started.md ] && cp docs/getting-started.md "$stage/GETTING-STARTED.md"
[ -d LICENSES ] && cp -R LICENSES "$stage/"
printf '%s\n' "$version" > "$stage/VERSION"
if [ "$platform" = windows-x64 ] && [ "${RUNNER_OS:-}" = Windows ]; then
  bash "$(dirname "$0")/installer-windows.sh" "$stage" dist
fi
(cd dist && if command -v 7z >/dev/null; then 7z a -bd "pfc-$version-$platform.zip" "pfc-$version-$platform" >/dev/null; else zip -qr "pfc-$version-$platform.zip" "pfc-$version-$platform"; fi)
rm -rf "$stage"
ls -la dist
