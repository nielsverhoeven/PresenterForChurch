#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Build the engine and the NDI gateway, then run the desktop app from source.
# Usage: tools/run-dev.sh [pfc-desktop arguments]   e.g. --library /tmp/pfc.db --demo --no-engine
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
export AVALONIA_TELEMETRY_OPTOUT=1
echo "== engine (cargo build --release -p pfc-engine)"
(cd "$root/src/native" && cargo build --release -p pfc-engine)
echo "== NDI gateway (dotnet build)"
dotnet build "$root/src/dotnet/Pfc.NdiGateway" -c Release --nologo -v quiet
echo "== desktop app"
exec dotnet run --project "$root/src/dotnet/Pfc.Desktop" -c Release -- "$@"
