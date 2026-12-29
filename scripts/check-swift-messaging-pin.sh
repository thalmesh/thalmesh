#!/usr/bin/env bash
# Fails when the root Package.swift pins thalmesh-messaging at another commit than the submodule
# external/thalmesh-messaging. Swift fetches messaging by URL (an app cannot depend on a package that uses a local
# path); Go and C# build from the submodule. Both must read the same protos.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"

submodule="$(git rev-parse HEAD:external/thalmesh-messaging)"
# Only a real dependency line counts (a comment holding the right sha must not pass); it must stay on one line.
manifest="$(sed -n 's|^[[:space:]]*\.package(url: "https://github.com/thalmesh/thalmesh-messaging.git", revision: "\([0-9a-f]\{40\}\)").*|\1|p' Package.swift)"
resolved="$(awk '/"identity" : "thalmesh-messaging"/{f=1} f && /"revision"/{gsub(/[",]/,"",$3); print $3; exit}' Package.resolved)"

fail=0
if [ "$manifest" != "$submodule" ]; then
  echo "Package.swift pins thalmesh-messaging at '${manifest:-nothing}', the submodule is at $submodule" >&2
  fail=1
fi
if [ "$resolved" != "$submodule" ]; then
  echo "Package.resolved has thalmesh-messaging at '${resolved:-nothing}', the submodule is at $submodule" >&2
  fail=1
fi
[ "$fail" = 0 ] && echo "thalmesh-messaging: Package.swift, Package.resolved and the submodule agree on $submodule"
exit "$fail"
