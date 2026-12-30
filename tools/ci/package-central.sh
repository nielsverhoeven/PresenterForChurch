#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Package the tested images of the central server (pfc-central:ci) and its MCP server (pfc-central-mcp:ci) into
# dist/<name>-<version>-docker-x64.tar.gz, for "docker load" and for the push to the registry by release.yml.
# The only additions are the licence texts and labels, so what is released is what was tested.
# PFC_VERSION must be set.
set -euo pipefail
version="${PFC_VERSION:?PFC_VERSION is not set}"
owner="${GITHUB_REPOSITORY_OWNER:-nielsverhoeven}"
source_url="${GITHUB_SERVER_URL:-https://github.com}/${GITHUB_REPOSITORY:-nielsverhoeven/PresenterForChurch}"
revision=$(git rev-parse HEAD)
context=$(mktemp -d)
trap 'rm -rf "$context"' EXIT
mkdir "$context/licenses"
cp -R LICENSE NOTICE LICENSES "$context/licenses/"
mkdir -p dist

package() {
  local name="$1" title="$2" description="$3"
  local image="ghcr.io/${owner,,}/$name:$version"
  printf 'FROM %s:ci\nCOPY licenses/ /licenses/\n' "$name" > "$context/Dockerfile"
  docker build -t "$image" \
    --label "org.opencontainers.image.title=$title" \
    --label "org.opencontainers.image.description=$description" \
    --label "org.opencontainers.image.version=$version" \
    --label "org.opencontainers.image.revision=$revision" \
    --label "org.opencontainers.image.source=$source_url" \
    --label "org.opencontainers.image.licenses=GPL-3.0-only" \
    "$context"
  docker save "$image" | gzip > "dist/$name-$version-docker-x64.tar.gz"
}

package pfc-central "PfC Central" "Central library server of Presenter for Church"
package pfc-central-mcp "PfC Central MCP server" "MCP server for AI assistants, for the library of PfC Central"
ls -la dist
