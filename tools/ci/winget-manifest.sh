#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Fill in the WinGet manifest (installer/winget) for a published release. Downloads the installer from the release page,
# as WinGet does, and compares it with the checksum there.
# Usage: winget-manifest.sh <version> <output folder> [release date, YYYY-MM-DD; today if left out]
set -euo pipefail
version="${1:?usage: winget-manifest.sh <version> <output folder>}"
out="${2:?usage: winget-manifest.sh <version> <output folder>}"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-nightly\.[0-9]+)?$ ]] || { echo "not a version: $version" >&2; exit 2; }
date="${3:-$(date -u +%F)}"
[[ "$date" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] || { echo "not a date: $date" >&2; exit 2; }
root="$(cd "$(dirname "$0")/../.." && pwd)"
release="https://github.com/nielsverhoeven/PresenterForChurch/releases/download/v$version"
setup="pfc-$version-windows-x64-setup.exe"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

curl -sSfL --retry 5 --retry-all-errors -o "$work/setup.exe" "$release/$setup"
curl -sSfL --retry 5 --retry-all-errors -o "$work/sums" "$release/SHA256SUMS.txt"
sha=$(sha256sum < "$work/setup.exe" | cut -d' ' -f1)
# sha256sum on Windows puts "*" before the name of a file.
expected=$(tr -d '\r' < "$work/sums" | awk -v f="$setup" '$2 == f || $2 == "*" f { print $1 }')
[ "$sha" = "$expected" ] || { echo "checksum of $setup is $sha, SHA256SUMS.txt says '$expected'" >&2; exit 1; }

mkdir -p "$out"
# Our own comments stay here; the copy for Microsoft keeps only the line that names the schema.
for f in "$root"/installer/winget/*.yaml; do
  sed -e '/^# yaml-language-server/!{/^#/d;}' -e "s/@VERSION@/$version/g" -e "s/@SHA256@/${sha^^}/g" -e "s/@DATE@/$date/g" "$f" > "$out/$(basename "$f")"
done
if grep -rn '@[A-Z0-9]*@' "$out"; then echo "a placeholder was not filled in" >&2; exit 1; fi
echo "manifest of $version written to $out"
