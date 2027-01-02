#!/usr/bin/env bash
# Runs `swift test --filter <filter>` and fails where that alone would pass: no test ran, or a test was skipped.
# The only skips allowed are the halves of the kill tests that run as a child process of the other half.
set -euo pipefail

[ "$#" -eq 1 ] || { echo "usage: $0 <test filter>" >&2; exit 2; }

log="$(mktemp)"
trap 'rm -f "$log"' EXIT
swift test --filter "$1" 2>&1 | tee "$log"

if ! grep -qE 'Executed [1-9][0-9]* tests?,' "$log"; then
  echo "::error::the filter '$1' ran no test"
  exit 1
fi

children='SQLiteKillTests testChildFilesThenDies|SQLiteOutboxKillTests testChildPutsThenDies'
children="$children|ScopeClientSendKillTests testChildSendsAndHangsInTheConnect"
skipped="$(grep -E "^Test Case .* skipped " "$log" | grep -vE "\.($children)\]" || true)"
if [ -n "$skipped" ]; then
  echo "::error::tests were skipped; CI must run every test"
  echo "$skipped"
  exit 1
fi
