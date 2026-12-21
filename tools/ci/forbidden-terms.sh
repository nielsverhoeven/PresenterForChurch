#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Fail when the tree, or the pull request title or body, contains a forbidden term (repository
# rule 1). Terms come from $TERMS (one per line, case-insensitive). Never prints a term.
set -euo pipefail
if [ -z "${TERMS:-}" ]; then
  echo "::notice::PFC_FORBIDDEN_TERMS is not set; forbidden-terms check skipped"
  exit 0
fi
list=$(mktemp)
printf '%s\n' "$TERMS" | tr -d '\r' | sed '/^[[:space:]]*$/d' > "$list"
status=0
files=$(git ls-files -z | xargs -0 grep -lIiF -f "$list" -- 2>/dev/null || true)
if [ -n "$files" ]; then
  echo "::error::Forbidden terms found in these files:"
  printf '%s\n' "$files"
  status=1
fi
if grep -qiF -f "$list" <<<"${PR_TITLE:-}"$'\n'"${PR_BODY:-}"; then
  echo "::error::The pull request title or body contains a forbidden term (it becomes the commit message)"
  status=1
fi
rm -f "$list"
[ "$status" = 0 ] && echo "no forbidden terms found"
exit "$status"
