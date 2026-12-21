#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# End-to-end smoke test without an NDI runtime: test-pattern engine -> shared-memory ring ->
# dry-run gateway, including an engine restart. Skips when the binaries are not in the tree.
set -euo pipefail
ext=""
[ "${RUNNER_OS:-}" = Windows ] && ext=.exe
engine="src/native/target/release/pfc-engine$ext"
gateway="src/dotnet/out/Pfc.NdiGateway$ext"
if [ ! -x "$engine" ] || [ ! -x "$gateway" ]; then
  echo "e2e smoke test skipped: engine or gateway binary not built"
  exit 0
fi
ring="${RUNNER_TEMP:-/tmp}/e2e.ring"
"$gateway" --ring "$ring" --dry-run --seconds 12 --stats 3 2> gw.log &
sleep 1
"$engine" test-pattern --ring "$ring" --seconds 4
sleep 2
"$engine" test-pattern --ring "$ring" --seconds 4
wait
tr -d '\r' < gw.log > gw.txt   # .NET writes CRLF on Windows
cat gw.txt
grep -q "dropped=0$" gw.txt
grep -qE "done: new=[0-9]+ repeats=[1-9]" gw.txt
