#!/usr/bin/env bash
# dotnet-test.sh <dotnet.sh> <test project>: dotnet test with the repo's own SDK. Fails when nats-server is missing
# (some hub tests pass without running anything then), when a test is skipped, or when no test ran.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
"$root/.tools/bin/nats-server" --version

export DOTNET_CLI_UI_LANGUAGE=en
out="$(mktemp)"
trap 'rm -f -- "$out"' EXIT
"$root/$1" test "$root/$2" 2>&1 | tee "$out"
if ! grep -qE 'Passed: +[1-9]' "$out"; then
  echo "::error::no test ran"
  exit 1
fi
if grep -E 'Skipped: +[1-9]' "$out"; then
  echo "::error::tests were skipped; CI must run every test"
  exit 1
fi
