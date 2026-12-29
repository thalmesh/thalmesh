#!/usr/bin/env bash
# Runs the repo's own official SDK from .tools (fetch it with fetch-tools.sh first).
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
export DOTNET_ROOT="$root/.tools/dotnet"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
# Packages in the repo's own folder, never the machine-wide cache, so lock-file hashes come from nuget.org.
export NUGET_PACKAGES="$root/.tools/nuget-packages"
exec "$DOTNET_ROOT/dotnet" "$@"
