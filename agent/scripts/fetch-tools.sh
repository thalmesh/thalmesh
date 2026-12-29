#!/usr/bin/env bash
# Downloads the official .NET SDK and nats-server (for the integration tests) into
# <repo>/.tools, each checked by a pinned SHA-256. Installs nothing system-wide.
# The host's dotnet may be a distro build that cannot link NativeAOT on macOS; use
# .tools/dotnet/dotnet (see agent/scripts/dotnet.sh).
# "fetch-tools.sh nats" fetches nats-server only.
set -euo pipefail

only="${1:-}"

root="$(cd "$(dirname "$0")/../.." && pwd)"
tools="$root/.tools"
dl="$tools/dl"
mkdir -p "$dl" "$tools/bin"

sdk_version="10.0.405"
nats_version="2.15.4"

case "$(uname -s)-$(uname -m)" in
  Darwin-arm64)
    sdk_rid="osx-arm64"; nats_os="darwin-arm64"
    sdk_sha256="e9a9245d260d7d1b988906d5758749454d2b1448fd3cabee219cf753eedcec32"
    nats_sha256="d66e8400b8451259f3908b7098e3df59942de32266503c71ae04132b381de783" ;;
  Linux-x86_64)
    sdk_rid="linux-x64"; nats_os="linux-amd64"
    sdk_sha256="503f51433c556f1e9c7dacfd2f30d0c77fa4a4d0d9fb0d80859255a15f7fd56f"
    nats_sha256="f18e89a0646174fef4eae3ba9f6e8bec96f277657f089f1c2e6b51d3f37b9d85" ;;
  Linux-aarch64)
    sdk_rid="linux-arm64"; nats_os="linux-arm64"
    sdk_sha256="3b0d8c79e3d1344218bc998a5e6bef2024a6d033826d246911a23d810097af69"
    nats_sha256="8ce448e40add804c5ed7be3fffe6d0e821d62afe4206c3241dad5c1266434d93" ;;
  *)
    echo "fetch-tools: no pinned hashes for $(uname -s)-$(uname -m) yet" >&2; exit 2 ;;
esac

check() { # file sha256
  local got
  if command -v sha256sum >/dev/null; then
    got="$(sha256sum "$1" | cut -d' ' -f1)"
  else
    got="$(shasum -a 256 "$1" | cut -d' ' -f1)"
  fi
  if [ "$got" != "$2" ]; then
    echo "fetch-tools: SHA-256 mismatch for $1: got $got, want $2" >&2
    exit 1
  fi
}

if [ "$only" != nats ]; then
  sdk_tgz="dotnet-sdk-$sdk_version-$sdk_rid.tar.gz"
  if [ ! -x "$tools/dotnet/dotnet" ] || ! "$tools/dotnet/dotnet" --list-sdks | grep -q "^$sdk_version "; then
    [ -f "$dl/$sdk_tgz" ] || curl -sSfL -o "$dl/$sdk_tgz" "https://builds.dotnet.microsoft.com/dotnet/Sdk/$sdk_version/$sdk_tgz"
    check "$dl/$sdk_tgz" "$sdk_sha256"
    mkdir -p "$tools/dotnet"
    tar -xzf "$dl/$sdk_tgz" -C "$tools/dotnet"
  fi
fi

nats_tgz="nats-server-v$nats_version-$nats_os.tar.gz"
if [ ! -x "$tools/bin/nats-server" ]; then
  cd "$dl"
  [ -f "$nats_tgz" ] || curl -sSfLO "https://github.com/nats-io/nats-server/releases/download/v$nats_version/$nats_tgz"
  check "$nats_tgz" "$nats_sha256"
  tar -xzf "$nats_tgz"
  cp "nats-server-v$nats_version-$nats_os/nats-server" "$tools/bin/"
fi

[ "$only" = nats ] || "$tools/dotnet/dotnet" --version
"$tools/bin/nats-server" --version
