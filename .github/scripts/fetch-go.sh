#!/usr/bin/env bash
# fetch-go.sh <go.mod>: downloads the Go toolchain that go.mod names into <repo>/.tools/go, checked by a pinned SHA-256,
# and puts it on the job's PATH. Fails when go.mod asks for another version than the one pinned here, so a bump of
# go.mod comes with new hashes (from https://go.dev/dl/?mode=json&include=all).
set -euo pipefail

go_version="1.26.12"

want="$(sed -n 's/^go \([0-9.]*\)$/\1/p' "$1")"
if [ "$want" != "$go_version" ]; then
  echo "::error::$1 asks for go $want, fetch-go.sh pins $go_version; update the version and hashes here" >&2
  exit 1
fi

case "$(uname -s)-$(uname -m)" in
  Darwin-arm64) go_os="darwin-arm64"; go_sha256="8b4ad658d0e26c675a8ea1577dd19720e0abaa71d1b74745fb780e271889674d" ;;
  Linux-x86_64) go_os="linux-amd64"; go_sha256="625e6b3f7170876645a980a9c5813c1bba8b3182ba2d06f002b8dcbb599b9f1f" ;;
  Linux-aarch64) go_os="linux-arm64"; go_sha256="f9d17b1a3568a74cf5ff519f43de64dd6b90460fb0fc875324b3df8aba991428" ;;
  *) echo "fetch-go: no pinned hash for $(uname -s)-$(uname -m)" >&2; exit 2 ;;
esac

root="$(cd "$(dirname "$0")/../.." && pwd)"
tools="$root/.tools"
dl="$tools/dl"
mkdir -p "$dl"

if [ ! -x "$tools/go/bin/go" ] || [ "$(GOTOOLCHAIN=local "$tools/go/bin/go" env GOVERSION)" != "go$go_version" ]; then
  tgz="go$go_version.$go_os.tar.gz"
  if [ ! -f "$dl/$tgz" ]; then # a download lands under its name only once complete
    curl -sSfL -o "$dl/$tgz.part" "https://go.dev/dl/$tgz"
    mv -f -- "$dl/$tgz.part" "$dl/$tgz"
  fi
  if command -v sha256sum >/dev/null; then
    got="$(sha256sum "$dl/$tgz" | cut -d' ' -f1)"
  else
    got="$(shasum -a 256 "$dl/$tgz" | cut -d' ' -f1)"
  fi
  if [ "$got" != "$go_sha256" ]; then
    echo "fetch-go: SHA-256 mismatch for $tgz: got $got, want $go_sha256; deleting it" >&2
    rm -f -- "$dl/$tgz"
    exit 1
  fi
  if [ -e "$tools/go" ]; then
    echo "fetch-go: $tools/go holds another or a broken Go; remove it first" >&2
    exit 1
  fi
  unpack="$(mktemp -d "$tools/go-unpack.XXXXXX")" # .tools/go appears only once fully unpacked
  tar -xzf "$dl/$tgz" -C "$unpack"
  mv -- "$unpack/go" "$tools/go"
  rmdir -- "$unpack"
fi

# Only this toolchain: GOTOOLCHAIN=local stops go from fetching another one for a toolchain line in go.mod.
if [ -n "${GITHUB_PATH:-}" ] && [ -n "${GITHUB_ENV:-}" ]; then
  echo "$tools/go/bin" >> "$GITHUB_PATH"
  echo "GOTOOLCHAIN=local" >> "$GITHUB_ENV"
fi
GOTOOLCHAIN=local "$tools/go/bin/go" version
