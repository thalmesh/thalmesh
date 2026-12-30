#!/usr/bin/env bash
# Runs the testbed scenarios that need neither the host client nor the app driver. Each one named here must pass: a name
# that no longer matches a test would otherwise run nothing and look green.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
tests=(TestRoleMailReachesTheHolderOfTheLease TestHubLeaseIsHeldAndRenewed)

out="$(mktemp)"
trap 'rm -f -- "$out"' EXIT
pattern="$(IFS='|'; echo "${tests[*]}")"
IT_SKIP_BUS=1 IT_SKIP_APP=1 GO=go "$root/scripts/integration.sh" -run "^($pattern)\$" 2>&1 | tee "$out"
for name in "${tests[@]}"; do
  if ! grep -qE "^--- PASS: $name " "$out"; then
    echo "::error::$name did not run and pass"
    exit 1
  fi
done
