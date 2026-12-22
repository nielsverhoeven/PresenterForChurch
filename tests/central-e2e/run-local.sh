#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Builds PfC Central from source, starts it on port 5290 with an empty temporary data folder, runs the end-to-end tests
# against it and stops it. Extra arguments go to "playwright test". PFC_DOTNET_ARGS adds arguments to "dotnet publish".
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../.." && pwd)"
port=5290
work="$(mktemp -d)"
server=""

cleanup() {
  if [ -n "$server" ] && kill -0 "$server" 2>/dev/null; then
    kill "$server"
    wait "$server" 2>/dev/null || true
  fi
  rm -rf "$work"
}
trap cleanup EXIT

if curl -s -o /dev/null "http://127.0.0.1:$port/healthz"; then
  echo "Something already answers on port $port; stop it first." >&2
  exit 1
fi

# shellcheck disable=SC2086 # PFC_DOTNET_ARGS is split into arguments on purpose
dotnet publish "$root/src/dotnet/Pfc.Central" -c Release -o "$work/app" ${PFC_DOTNET_ARGS:-}

export PFC_E2E_BASE_URL="http://127.0.0.1:$port"
export PFC_E2E_ADMIN_EMAIL="admin@e2e.example.org"
PFC_E2E_ADMIN_PASSWORD="$(head -c 24 /dev/urandom | base64 | tr '+/' '-_')"
export PFC_E2E_ADMIN_PASSWORD

(
  cd "$work/app"
  exec env ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="$PFC_E2E_BASE_URL" \
    Central__DataDirectory="$work/data" \
    Central__Bootstrap__AdminEmail="$PFC_E2E_ADMIN_EMAIL" \
    Central__Bootstrap__AdminPassword="$PFC_E2E_ADMIN_PASSWORD" \
    dotnet pfc-central.dll >"$work/server.log" 2>&1
) &
server=$!

for _ in $(seq 1 60); do
  curl -sf -o /dev/null "$PFC_E2E_BASE_URL/healthz" && break
  if ! kill -0 "$server" 2>/dev/null; then break; fi
  sleep 1
done
if ! curl -sf -o /dev/null "$PFC_E2E_BASE_URL/healthz"; then
  echo "The server did not start:" >&2
  grep -v 'setup code' "$work/server.log" >&2 || true
  exit 1
fi

status=0
(cd "$here" && npx playwright test "$@") || status=$?
if [ "$status" -ne 0 ]; then
  echo "--- last lines of the server log ---" >&2
  grep -v 'setup code' "$work/server.log" | tail -40 >&2 || true
fi
exit "$status"
