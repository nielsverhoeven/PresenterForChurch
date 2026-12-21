#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Publish the desktop app, the headless host, the import tool and the Bible download tool, self-contained, into one folder
# (src/dotnet/out/app). They share the runtime, so one copy of every library is enough - but only if the copies really
# are the same: each app is published to its own staging folder first, and a file that exists in more than one of them
# must have identical content (same runtime pack, same build of the shared assemblies), otherwise this script fails
# instead of letting the last app silently overwrite the others' libraries.
# Usage: publish-app.sh <rid>   (win-x64 or linux-x64); PFC_VERSION may be set.
set -euo pipefail
export AVALONIA_TELEMETRY_OPTOUT=1 # the build must not phone home (see src/dotnet/Directory.Build.targets)
rid="${1:?usage: publish-app.sh <rid>}"
version="${PFC_VERSION:-0.0.0-dev}"
cd "$(dirname "$0")/../../src/dotnet"

projects=(Pfc.Desktop Pfc.Host Pfc.Import Pfc.Bibles)
staging="out/staging"
final="out/app"
rm -rf "$staging" "$final"
mkdir -p "$staging" "$final"

for project in "${projects[@]}"; do
  dotnet publish "$project" -c Release -r "$rid" --self-contained -o "$staging/$project" -p:Version="$version"
done

# Merge: copy every file; where a name already exists, the content must be identical.
clashes=0
for project in "${projects[@]}"; do
  while IFS= read -r -d '' file; do
    rel="${file#"$staging/$project/"}"
    target="$final/$rel"
    if [[ -e "$target" ]]; then
      if ! cmp -s "$file" "$target"; then
        echo "publish-app: '$rel' differs between the published apps (conflict with an earlier one while merging $project)" >&2
        clashes=$((clashes + 1))
      fi
    else
      mkdir -p "$(dirname "$target")"
      cp -p "$file" "$target"
    fi
  done < <(find "$staging/$project" -type f -print0)
done

if [[ "$clashes" -ne 0 ]]; then
  echo "publish-app: $clashes shared file(s) differ; the apps must be published with the same runtime pack and build" >&2
  exit 1
fi

rm -rf "$staging"
echo "publish-app: $(find "$final" -type f | wc -l) files in $final"
