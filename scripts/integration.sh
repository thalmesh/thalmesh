#!/usr/bin/env bash
# Builds every piece of the loopback integration testbed and runs its scenarios (test/integration/README.md).
# Everything listens on 127.0.0.1 only; every process it starts is stopped and its run folder removed at the end.
#
#   HOST_CLIENT_REPO=<path to a git clone of the Go host client> HOST_CLIENT_BUS_REF=<commit> \
#   HOST_CLIENT_BUS_PKG=<package path of its thalmesh bus> HOST_CLIENT_APP_REF=<commit> \
#   HOST_CLIENT_APP_PATH=<folder of the Swift app client in that repo> scripts/integration.sh [go test flags, e.g. -run Revoked]
#
# Optional: IT_SKIP_APP=1 (do not build the app driver, and HOST_CLIENT_APP_* are not needed; the app scenario then
# fails, saying so), GO (a go 1.26 command). test/integration/README.md says what each variable names.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
tools="$root/.tools"
it="$root/test/integration"
need() { # variable
  if [ -z "${!1:-}" ]; then
    echo "integration: set $1 (see test/integration/README.md)" >&2
    exit 2
  fi
}
need HOST_CLIENT_REPO
if [ ! -d "$HOST_CLIENT_REPO" ]; then
  echo "integration: HOST_CLIENT_REPO is not a folder: $HOST_CLIENT_REPO" >&2
  exit 2
fi
need HOST_CLIENT_BUS_REF
need HOST_CLIENT_BUS_PKG
bus_ref="$HOST_CLIENT_BUS_REF"
if [ "${IT_SKIP_APP:-}" != "1" ]; then
  need HOST_CLIENT_APP_REF
  need HOST_CLIENT_APP_PATH
fi
app_ref="${HOST_CLIENT_APP_REF:-}"
if [ -z "${GO:-}" ]; then
  if command -v mise >/dev/null 2>&1; then GO="mise x go@1.26.12 -- go"; else GO="go"; fi
fi

step() { echo "== $*" >&2; }

step "tools: official .NET SDK and nats-server into .tools/ (SHA-256 checked)"
"$root/agent/scripts/fetch-tools.sh" >/dev/null

# Each component's own wrapper; it keeps the packages in the repo's own folder and builds against its lock file.
build() { # component project
  local log
  if ! log="$("$root/$1/scripts/dotnet.sh" build "$root/$1/src/$2" -nologo -v quiet -nodeReuse:false -p:UseSharedCompilation=false 2>&1)"; then
    echo "$log" >&2
    echo "integration: building $2 failed" >&2
    exit 1
  fi
}

step "build: hub service, node agent, identity tool"
build hub Thalmesh.Hub
build agent Thalmesh.Agent
mkdir -p "$tools/bin"
(cd "$root/identity" && $GO build -o "$tools/bin/thalmesh-id" ./cmd/thalmesh-id)

# export <ref> <name> [path] [patch]: a tree of the host client at ref (only its folder path, when one is given) under
# .tools/<name>-<ref>, with .tools/<name> linked to that folder; the patch applies there too. A patch is applied once,
# inside the export step, and .exported-v2 is written in that folder only after it applied (or was found to be in the
# ref already), so a failed patch leaves no half-patched tree to be reused, and another path at the same ref is
# exported on its own: the next run exports again.
export_host_client() {
  local ref="$1" name="$2" dir="$tools/$2-${1:0:12}" out path="${3:-}"
  path="${path#./}"
  path="${path%/}"
  local top="$dir${path:+/$path}"
  if [ ! -f "$top/.exported-v2" ]; then
    mkdir -p "$dir"
    git -C "$HOST_CLIENT_REPO" archive "$ref" ${path:+"$path"} | tar -x -C "$dir"
    if [ -n "${4:-}" ] && ! patch -p1 --dry-run -d "$top" < "$4" >/dev/null 2>&1 && patch -R -p1 --dry-run -d "$top" < "$4" >/dev/null 2>&1; then
      echo "integration: $(basename "$4") is already in the host client at $ref; not applying it" >&2
    elif [ -n "${4:-}" ]; then
      if ! out="$(patch -p1 --dry-run -d "$top" < "$4" 2>&1)" || ! out="$(patch -p1 -d "$top" < "$4" 2>&1)"; then
        echo "$out" >&2
        echo "integration: $(basename "$4") does not apply to the host client at $ref (upstream changed the file it patches?)" >&2
        exit 1
      fi
    fi
    touch "$top/.exported-v2"
  fi
  ln -sfn "$top" "$tools/$name"
}

step "build: the host client bus driver (host client at $bus_ref, unchanged; the driver is built in an export)"
export_host_client "$bus_ref" hostclient-bus
module="$(awk '/^module /{print $2}' "$tools/hostclient-bus/go.mod")"
mkdir -p "$tools/hostclient-bus/cmd/thalmesh-itest-driver" "$tools/bin"
sed -e "s|hostclient.invalid/HOST_CLIENT_BUS_PKG|$module/$HOST_CLIENT_BUS_PKG|" -e '/^\/\/go:build ignore/d' "$it/busdriver/main.go" \
  > "$tools/hostclient-bus/cmd/thalmesh-itest-driver/main.go"
(cd "$tools/hostclient-bus" && $GO build -o "$tools/bin/busdriver" ./cmd/thalmesh-itest-driver)

app_driver=""
if [ "${IT_SKIP_APP:-}" != "1" ]; then
  step "build: the app driver against the app client (host client at $app_ref)"
  # StaticRoster has no public init on the app client yet; until that lands there, the export gets the one-line patch.
  export_host_client "$app_ref" thalmesh-client "$HOST_CLIENT_APP_PATH" "$it/appdriver/patches/staticroster-public-init.patch"
  swift build -c debug --package-path "$it/appdriver" >/dev/null
  app_driver="$it/appdriver/.build/debug/appdriver"
fi

keep_dir="${TMPDIR:-/tmp}" # where IT_KEEP puts a failed run: $run is removed at the end
run="$(mktemp -d "${TMPDIR:-/tmp}/thalmesh-it.XXXXXX")"
cleanup() {
  if [ -f "$run/pids" ]; then
    # The testbed keeps only running processes in the file (reaped ones are dropped: their pids may be reused).
    # Each leads its own process group: kill the group, so grandchildren go too, and only while it still leads it.
    while read -r pid; do
      if [ "$(ps -o pgid= -p "$pid" 2>/dev/null | tr -d ' ')" = "$pid" ]; then
        kill -9 -- "-$pid" 2>/dev/null || true
      fi
    done < "$run/pids"
  fi
  rm -rf -- "$run"
}
trap cleanup EXIT

step "run: scenarios"
bin="Debug/net10.0"
export IT_NATS_SERVER="$tools/bin/nats-server"
export IT_DOTNET="$tools/dotnet/dotnet" DOTNET_ROOT="$tools/dotnet"
export IT_HUB_CLI="$root/hub/src/Thalmesh.Hub/bin/$bin/thalmesh-hub.dll"
export IT_AGENT="$root/agent/src/Thalmesh.Agent/bin/$bin/thalmesh-agent.dll"
export IT_ID_CLI="$tools/bin/thalmesh-id"
export IT_BUS_DRIVER="$tools/bin/busdriver"
export IT_APP_DRIVER="$app_driver"
export IT_PIDFILE="$run/pids"
cd "$it"
IT_KEEP_DIR="$keep_dir" TMPDIR="$run" $GO test ./scenarios -count=1 -v -timeout 15m "$@"
