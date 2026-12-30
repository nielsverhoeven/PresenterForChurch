#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Compute the next version from Conventional Commits since the last stable tag (vX.Y.Z).
#
# Usage: version.sh nightly|stable [notes-file]
#   nightly -> X.Y.Z-nightly.N  (N = number of commits since the last stable tag)
#   stable  -> X.Y.Z
# Prints key=value lines (version, tag, base, bump) and, with a notes file, writes release notes
# grouped by commit type. Needs the full history and tags (git fetch --tags, no --depth).
#
# Bump rules. From 1.0.0: breaking change -> major, feat -> minor, anything else -> patch.
# Before 1.0.0: breaking change or feat -> minor, anything else -> patch.
set -euo pipefail

kind="${1:-nightly}"
notes="${2:-}"
repo_url="${GITHUB_SERVER_URL:-https://github.com}/${GITHUB_REPOSITORY:-nielsverhoeven/PresenterForChurch}"

last=$(git tag --list 'v[0-9]*.[0-9]*.[0-9]*' --sort=-v:refname | grep -vE -- '-' | head -1 || true)
if [ -n "$last" ]; then
  range="$last..HEAD"
  base="${last#v}"
else
  range="HEAD"
  base="0.0.0"
fi

IFS=. read -r major minor patch <<<"$base"

breaking=0
feat=0
# One record per commit: subject, body, separated by the ASCII record separator.
while IFS= read -r -d $'\x1e' record; do
  record="${record#$'\n'}"
  subject="${record%%$'\n'*}"
  if [[ "$subject" =~ ^[a-z]+(\([^\)]*\))?!: ]] || [[ "$record" == *"BREAKING CHANGE:"* ]] || [[ "$record" == *"BREAKING-CHANGE:"* ]]; then
    breaking=1
  elif [[ "$subject" =~ ^feat(\([^\)]*\))?: ]]; then
    feat=1
  fi
done < <(git log --no-merges --format='%s%n%b%x1e' "$range")

if [ "$major" -ge 1 ]; then
  if [ "$breaking" = 1 ]; then bump="major"; major=$((major + 1)); minor=0; patch=0
  elif [ "$feat" = 1 ]; then bump="minor"; minor=$((minor + 1)); patch=0
  else bump="patch"; patch=$((patch + 1)); fi
else
  if [ "$breaking" = 1 ] || [ "$feat" = 1 ]; then bump="minor"; minor=$((minor + 1)); patch=0
  else bump="patch"; patch=$((patch + 1)); fi
fi

# The first release line of the project is 0.1.
if [ -z "$last" ] && [ "$major" = 0 ] && [ "$minor" = 0 ]; then minor=1; patch=0; bump="minor"; fi

next="$major.$minor.$patch"
case "$kind" in
  nightly) version="$next-nightly.$(git rev-list --count "$range")" ;;
  stable) version="$next" ;;
  *) echo "unknown kind: $kind" >&2; exit 2 ;;
esac

echo "version=$version"
echo "tag=v$version"
echo "base=${last:-none}"
echo "bump=$bump"

if [ -n "$notes" ]; then
  {
    if [ "$kind" = nightly ]; then
      echo "Automatic pre-release built from \`main\`. Not for use during a service."
      echo
    fi
    owner="${GITHUB_REPOSITORY_OWNER:-nielsverhoeven}"
    images="ghcr.io/${owner,,}"
    echo "**Server** (PfC Central, the shared library): ready-made Docker images, x64."
    echo
    echo "- Server: \`docker pull $images/pfc-central:$version\` ([how to run it]($repo_url/blob/main/docs/central-server.md))"
    echo "- MCP server for AI assistants: \`docker pull $images/pfc-central-mcp:$version\` ([how to run it]($repo_url/blob/main/docs/mcp-server.md))"
    echo "- Without a registry: \`docker load -i <file>\` with a \`-docker-x64.tar.gz\` file from the list below."
    echo
    echo "The Windows files are not signed yet: [Code signing policy]($repo_url/blob/main/docs/code-signing-policy.md)."
    echo
    echo "Changes since ${last:-the start of the project}:"
    for group in "feat:Features" "fix:Fixes" "perf:Performance" "refactor:Refactoring" "docs:Documentation" "test:Tests" "build:Build" "ci:CI" "chore:Chores" "revert:Reverts"; do
      type="${group%%:*}"
      title="${group#*:}"
      lines=$(git log --no-merges --format="%s%x1f%H" "$range" | grep -E "^$type(\([^\)]*\))?!?:" || true)
      [ -z "$lines" ] && continue
      echo
      echo "### $title"
      while IFS=$'\x1f' read -r subject sha; do
        echo "- $subject ([${sha:0:10}]($repo_url/commit/$sha))"
      done <<<"$lines"
    done
    other=$(git log --no-merges --format="%s%x1f%H" "$range" | grep -vE '^(feat|fix|perf|refactor|docs|test|build|ci|chore|revert|style)(\([^)]*\))?!?:' || true)
    if [ -n "$other" ]; then
      echo
      echo "### Other"
      while IFS=$'\x1f' read -r subject sha; do
        echo "- $subject ([${sha:0:10}]($repo_url/commit/$sha))"
      done <<<"$other"
    fi
  } > "$notes"
fi
