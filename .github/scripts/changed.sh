#!/usr/bin/env bash
# Reads changed paths on stdin, one per line, and prints which CI jobs they need as "<job>=true|false" lines.
# A path nobody lists here runs everything. "changed.sh all" prints true for every job.
set -euo pipefail

go=false csharp=false swift=false client=false agent=false hub=false testbed=false scenarios=false
all() { go=true csharp=true swift=true client=true agent=true hub=true testbed=true scenarios=true; }

if [ "${1:-}" = all ]; then
  all
else
  while IFS= read -r path; do
    case "$path" in
      *.md | .gitignore) ;;
      identity/testdata/*) all ;; # the shared vectors
      identity/csharp/*) csharp=true agent=true hub=true scenarios=true ;; # the agent and the hub build on the C# library
      identity/swift/*) swift=true client=true ;; # the client opens through it
      Package.swift | Package.resolved) swift=true client=true ;; # the root package builds both (identity-swift runs from it too)
      client/swift/*) client=true ;;
      identity/*) go=true testbed=true scenarios=true ;; # the testbed imports the roster package
      test/integration/*) testbed=true scenarios=true ;;
      agent/*) agent=true scenarios=true ;;
      hub/scripts/*) go=true csharp=true hub=true scenarios=true ;; # the tools of these three jobs
      hub/*) hub=true scenarios=true ;;
      *) all ;; # the submodule, .github and anything new
    esac
  done
fi

# swift: the one macOS job, needed when either Swift suite is.
macos=false
if [ "$swift" = true ] || [ "$client" = true ]; then
  macos=true
fi

printf 'identity-go=%s\nidentity-csharp=%s\nidentity-swift=%s\nclient-swift=%s\nswift=%s\nagent=%s\nhub=%s\ntestbed-vet=%s\nscenarios=%s\n' \
  "$go" "$csharp" "$swift" "$client" "$macos" "$agent" "$hub" "$testbed" "$scenarios"
