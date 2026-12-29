#!/bin/sh
# stamp-installer.sh TAG PUBKEY_FILE [OUT] (DRAFT): writes install.sh with the release tag and the release public key
# (one "ssh-ed25519 AAAA..." line) filled in, as the release pipeline would before it uploads install.sh beside
# SHA256SUMS and SHA256SUMS.sshsig. The stamped install.sh is itself listed in SHA256SUMS.
set -eu
[ $# -ge 2 ] || { echo "usage: stamp-installer.sh TAG PUBKEY_FILE [OUT]" >&2; exit 2; }
tag="$1"
key="$(awk 'NR == 1 { print $1 " " $2 }' "$2")"
out="${3:-install.sh.stamped}"
case "$tag" in *[!0-9A-Za-z.-]*) echo "bad tag" >&2; exit 2 ;; esac
case "$key" in "ssh-ed25519 "*) ;; *) echo "not an ssh-ed25519 public key: $2" >&2; exit 2 ;; esac
case "$key" in *[!0-9A-Za-z+/=\ -]*) echo "unexpected characters in the key" >&2; exit 2 ;; esac
src="$(dirname "$0")/install.sh"
sed -e "s|@THALMESH_TAG@|$tag|" -e "s|@THALMESH_RELEASE_KEY@|$key|" "$src" >"$out"
chmod 0755 "$out"
