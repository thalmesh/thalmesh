#!/usr/bin/env bash
# Downloads the pinned nats-server release into client/swift/.tools/ for the transport tests.
# Checks the archive's SHA-256 and installs nothing outside that folder.
set -euo pipefail

version="v2.15.4"
tools="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/.tools"

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "unsupported platform: $(uname -s) (darwin only)" >&2
  exit 1
fi
case "$(uname -m)" in
  arm64)
    arch="arm64"
    sha256="d66e8400b8451259f3908b7098e3df59942de32266503c71ae04132b381de783"
    ;;
  x86_64)
    arch="amd64"
    sha256="1242c2f024a838cc4fe3f36150cf02322df8142e718e5e6b801941d0285fd6c4"
    ;;
  *)
    echo "unsupported architecture: $(uname -m) (arm64 or x86_64 only)" >&2
    exit 1
    ;;
esac

name="nats-server-${version}-darwin-${arch}"
if [[ -x "${tools}/nats-server" ]] && "${tools}/nats-server" --version 2>/dev/null | grep -q "${version}"; then
  echo "nats-server ${version} already in ${tools}"
  exit 0
fi

work="$(mktemp -d)"
trap 'rm -rf "${work}"' EXIT
curl --fail --silent --show-error --location \
  --output "${work}/${name}.tar.gz" \
  "https://github.com/nats-io/nats-server/releases/download/${version}/${name}.tar.gz"
echo "${sha256}  ${work}/${name}.tar.gz" | shasum -a 256 --check --status || {
  echo "SHA-256 mismatch for ${name}.tar.gz" >&2
  exit 1
}
tar -xzf "${work}/${name}.tar.gz" -C "${work}"
mkdir -p "${tools}"
install -m 0755 "${work}/${name}/nats-server" "${tools}/nats-server"
echo "installed nats-server ${version} in ${tools}"
