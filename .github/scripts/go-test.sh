#!/usr/bin/env bash
# go test for the module in the current folder; a skipped test fails the run (a NATS test skips without nats-server).
set -euo pipefail

out="$(mktemp)"
trap 'rm -f -- "$out"' EXIT
go test -count=1 -v ./... 2>&1 | tee "$out"
if grep -E '^[[:space:]]*--- SKIP:' "$out"; then
  echo "::error::the tests above were skipped; CI must run every test"
  exit 1
fi
