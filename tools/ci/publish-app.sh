#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Publish the desktop app, the headless host and the import tool, self-contained, into one folder
# (src/dotnet/out/app). They share the runtime, so one copy of every library is enough.
# Usage: publish-app.sh <rid>   (win-x64 or linux-x64); PFC_VERSION may be set.
set -euo pipefail
rid="${1:?usage: publish-app.sh <rid>}"
version="${PFC_VERSION:-0.0.0-dev}"
cd "$(dirname "$0")/../../src/dotnet"
for project in Pfc.Desktop Pfc.Host Pfc.Import; do
  dotnet publish "$project" -c Release -r "$rid" --self-contained -o out/app -p:Version="$version"
done
