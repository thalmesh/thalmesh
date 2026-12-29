#!/bin/sh
# run.sh ROOT [SHELL]: tests install.sh against fake releases under ROOT (an empty folder), with HOME=ROOT/home.
# Never touches the real HOME or the network: every run uses --from. Needs cc, ssh-keygen, tar.
# The throwaway signing keys are made here and stay under ROOT.
set -eu
[ $# -ge 1 ] || { echo "usage: run.sh ROOT [SHELL]" >&2; exit 2; }
root="$1"
sh_under_test="${2:-sh}"
here="$(cd "$(dirname "$0")" && pwd)"
src="$here/.."
tag="v0.1.0-test"
os="$(uname -s | tr '[:upper:]' '[:lower:]')"
case "$(uname -m)" in arm64 | aarch64) arch=arm64 ;; *) arch=amd64 ;; esac
archive="thalmesh-$tag-$os-$arch.tar.gz"
pass=0
fail=0

ok() { pass=$((pass + 1)); echo "ok   $1"; }
bad() { fail=$((fail + 1)); echo "FAIL $1"; }

mkdir -p "$root/home" "$root/keys" "$root/build/bin"
[ -z "$(ls -A "$root/home")" ] || { echo "ROOT/home must be empty" >&2; exit 2; }

ssh-keygen -q -t ed25519 -N '' -C test -f "$root/keys/release"
ssh-keygen -q -t ed25519 -N '' -C other -f "$root/keys/other"
printf '#include <stdio.h>\n#include <string.h>\nint main(int c,char**v){if(c>1&&!strcmp(v[1],"version")){puts("thalmesh %s");}return 0;}\n' "$tag" >"$root/build/stub.c"
cc -o "$root/build/bin/thalmesh" "$root/build/stub.c"

# release DIR [KEY]: archive (from build/), SHA256SUMS over it, signature by KEY (default: the pinned key).
release() {
  mkdir -p "$1"
  tar -czf "$1/$archive" -C "$root/build" bin
  (cd "$1" && if command -v sha256sum >/dev/null; then sha256sum "$archive"; else shasum -a 256 "$archive"; fi >SHA256SUMS)
  ssh-keygen -q -Y sign -f "${2:-$root/keys/release}" -n thalmesh-release "$1/SHA256SUMS"
  mv "$1/SHA256SUMS.sig" "$1/SHA256SUMS.sshsig"
}

"$src/stamp-installer.sh" "$tag" "$root/keys/release.pub" "$root/install.sh"

# The installer honours XDG_DATA_HOME, XDG_CONFIG_HOME and XDG_STATE_HOME. Every run below clears them (run_sh), so a
# caller's real install is never the target. As a tripwire they point at a decoy install here; the last test checks it.
xdg="$root/xdg"
mkdir -p "$xdg/data/thalmesh/versions/keep" "$xdg/config/thalmesh" "$xdg/state/thalmesh"
for f in "$xdg/data/thalmesh/.thalmesh-install" "$xdg/data/thalmesh/versions/keep/f" "$xdg/config/thalmesh/f" "$xdg/state/thalmesh/f"; do
  echo decoy >"$f"
done
export XDG_DATA_HOME="$xdg/data" XDG_CONFIG_HOME="$xdg/config" XDG_STATE_HOME="$xdg/state"
decoy_before="$(find "$xdg" | sort)"

# run_sh SCRIPT ARGS...: the shell under test with HOME=ROOT/home and no XDG_* variables.
run_sh() { env -u XDG_DATA_HOME -u XDG_CONFIG_HOME -u XDG_STATE_HOME HOME="$root/home" "$sh_under_test" "$@"; }
inst() { PATH="/usr/bin:/bin:/usr/sbin:/sbin" run_sh "$root/install.sh" --no-setup "$@"; }
installed() { [ -x "$root/home/.local/bin/thalmesh" ] && "$root/home/.local/bin/thalmesh" version | grep -q "$tag"; }

release "$root/good"
if inst --from "$root/good" >"$root/log" 2>&1 && installed; then ok "happy path"; else bad "happy path"; cat "$root/log"; fi
if inst --from "$root/good" >"$root/log" 2>&1 && installed && ! find "$root/home/.local/share/thalmesh/versions" -name '.*' -mindepth 1 | grep -q .; then
  ok "reinstall of the same tag leaves no partial or old folders"
else bad "reinstall"; cat "$root/log"; fi

# expect_refused NAME WHY DIR [ARGS...]: install from DIR fails with WHY in its last line, the link unmoved.
expect_refused() {
  name="$1"; why="$2"; dir="$3"; shift 3
  before="$(readlink "$root/home/.local/share/thalmesh/current" 2>/dev/null || true)"
  if inst --from "$dir" "$@" >"$root/log" 2>&1; then bad "$name (installed)"; return; fi
  after="$(readlink "$root/home/.local/share/thalmesh/current" 2>/dev/null || true)"
  if ! tail -1 "$root/log" | grep -q "$why"; then bad "$name (other reason: $(tail -1 "$root/log"))"; return; fi
  if [ "$before" = "$after" ]; then ok "$name: $(tail -1 "$root/log")"; else bad "$name (link moved)"; fi
}

release "$root/tampered"; printf 'x' >>"$root/tampered/$archive"
expect_refused "tampered archive" "does not match SHA256SUMS" "$root/tampered"
release "$root/othersig" "$root/keys/other"
expect_refused "SHA256SUMS signed by another key" "does not verify" "$root/othersig"
release "$root/editedsums"; echo "0000000000000000000000000000000000000000000000000000000000000000  extra" >>"$root/editedsums/SHA256SUMS"
expect_refused "SHA256SUMS edited after signing" "does not verify" "$root/editedsums"
mkdir -p "$root/nosig"; cp "$root/good/$archive" "$root/good/SHA256SUMS" "$root/nosig/"
expect_refused "no signature file" "SHA256SUMS.sshsig not found" "$root/nosig"
expect_refused "tag with a path in it" "not a release tag" "$root/good" --version "v1.0.0/../../x"

mkdir -p "$root/build/bin/sub"; ln -s /etc/hosts "$root/build/bin/sub/link"
release "$root/links"; rm "$root/build/bin/sub/link"; rmdir "$root/build/bin/sub"
expect_refused "archive with a symlink" "holds links" "$root/links"

cp "$src/install.sh" "$root/unstamped.sh"
if run_sh "$root/unstamped.sh" --from "$root/good" --no-setup >"$root/log" 2>&1; then
  bad "unstamped copy installed"; else ok "unstamped copy refuses: $(tail -1 "$root/log")"; fi
if THALMESH_BASE_URL="http://example.invalid" run_sh "$root/install.sh" --no-setup >"$root/log" 2>&1; then
  bad "plain-HTTP base accepted"; else ok "plain-HTTP base refused: $(tail -1 "$root/log")"; fi

mkdir -p "$root/build/bin/sub"; ln "$root/build/bin/thalmesh" "$root/build/bin/sub/hard"
release "$root/hard"; rm "$root/build/bin/sub/hard"; rmdir "$root/build/bin/sub"
expect_refused "archive with a hard link" "holds links" "$root/hard"
mkfifo "$root/build/bin/fifo"
release "$root/fifo"; rm "$root/build/bin/fifo"
expect_refused "archive with a FIFO" "special files" "$root/fifo"
release "$root/twice"; line="$(cat "$root/twice/SHA256SUMS")"; printf '%s\n' "$line" >>"$root/twice/SHA256SUMS"
ssh-keygen -q -Y sign -f "$root/keys/release" -n thalmesh-release "$root/twice/SHA256SUMS"; mv "$root/twice/SHA256SUMS.sig" "$root/twice/SHA256SUMS.sshsig"
expect_refused "archive listed twice" "listed twice" "$root/twice"
expect_refused "older tag without --allow-downgrade" "older than" "$root/good" --version v0.0.9
expect_refused "prefix = HOME" "refusing --prefix" "$root/good" --prefix "$root/home"

# HOME in disguise: install and uninstall must both refuse, and ~/versions (not ours) must survive.
mkdir -p "$root/home/versions/keep" "$root/home/x"; echo keep >"$root/home/versions/keep/f"; ln -s "$root/home" "$root/homelink"
for p in "/" "$root" "$root/home/." "$root/home/x/.." "$root/home/" "$root/homelink" "." "x/.." "$root/home/../home"; do
  (cd "$root/home" && inst --from "$root/good" --prefix "$p" --bin-dir "$root/hb") >"$root/log" 2>&1 && { bad "prefix $p (installed)"; continue; }
  tail -1 "$root/log" | grep -q "refusing --prefix" || { bad "prefix $p (other reason: $(tail -1 "$root/log"))"; continue; }
  (cd "$root/home" && inst --uninstall --prefix "$p" --bin-dir "$root/hb") >"$root/log" 2>&1 && { bad "uninstall --prefix $p (ran)"; continue; }
  if [ -f "$root/home/versions/keep/f" ] && [ ! -e "$root/home/.thalmesh-install" ]; then ok "HOME as $p refused"; else bad "HOME as $p touched"; fi
done

ln -s /usr/bin/true "$root/foreign"; mkdir -p "$root/fb"; ln -s "$root/foreign" "$root/fb/thalmesh"
expect_refused "a foreign thalmesh link in bin-dir" "not this install's link" "$root/good" --bin-dir "$root/fb"
if [ "$(readlink "$root/fb/thalmesh")" = "$root/foreign" ]; then ok "the foreign link is untouched"; else bad "foreign link changed"; fi

head -c 2000 "$root/install.sh" >"$root/cut.sh"
before="$(find "$root/home" | wc -l)"
run_sh "$root/cut.sh" --from "$root/good" >"$root/log" 2>&1 || true
if [ "$(find "$root/home" | wc -l)" = "$before" ]; then ok "a cut-off script changes nothing"; else bad "cut-off script wrote files"; fi

mkdir -p "$root/home/.config/thalmesh" "$root/home/.local/state/thalmesh"
if inst --uninstall --purge >"$root/log" 2>&1 && [ ! -e "$root/home/.local/bin/thalmesh" ] && [ ! -e "$root/home/.local/share/thalmesh" ] &&
  [ ! -e "$root/home/.config/thalmesh" ] && [ ! -e "$root/home/.local/state/thalmesh" ]; then
  ok "uninstall --purge"; else bad "uninstall --purge"; cat "$root/log"; fi

# relative prefix and a shared prefix: the link must be absolute, uninstall must keep the neighbours.
mkdir -p "$root/home/.local/state/keep"; echo x >"$root/home/.local/state/keep/f"
if (cd "$root/home" && inst --from "$root/good" --prefix rel --bin-dir rb >"$root/log" 2>&1) &&
  (cd / && "$root/home/rb/thalmesh" version | grep -q "$tag"); then ok "relative prefix gives an absolute link"; else bad "relative prefix"; cat "$root/log"; fi
(cd "$root/home" && inst --uninstall --prefix rel --bin-dir rb >/dev/null 2>&1)
expect_refused "a shared prefix (~/.local)" "is not empty and has no" "$root/good" --prefix "$root/home/.local"
if [ -f "$root/home/.local/state/keep/f" ] && [ ! -e "$root/home/.local/.thalmesh-install" ]; then ok "the shared prefix is untouched"; else bad "the shared prefix changed"; fi

# Someone else's folder with a versions/ in it: install refuses, uninstall finds no marker, their files stay.
mkdir -p "$root/work/versions/myproject"; echo precious >"$root/work/versions/myproject/notes.txt"
expect_refused "a non-empty folder without the marker" "is not empty and has no" "$root/good" --prefix "$root/work" --bin-dir "$root/wb"
inst --uninstall --prefix "$root/work" --bin-dir "$root/wb" >"$root/log" 2>&1 || true
if [ -f "$root/work/versions/myproject/notes.txt" ] && [ ! -e "$root/work/.thalmesh-install" ]; then ok "their versions/ survives"; else bad "their versions/ was touched"; fi

# Our own folder that the user added to: uninstall removes only the tags in the marker; a bad marker line is ignored.
mkdir -p "$root/emptyp"
if inst --from "$root/good" --prefix "$root/emptyp" --bin-dir "$root/eb" >"$root/log" 2>&1; then ok "an empty existing folder is accepted"; else bad "empty folder refused"; cat "$root/log"; fi
mkdir -p "$root/emptyp/versions/mine" "$root/emptyp/outside"; echo mine >"$root/emptyp/versions/mine/f"; echo out >"$root/emptyp/outside/f"
printf '../outside\nmine\n' >>"$root/emptyp/.thalmesh-install"
inst --uninstall --prefix "$root/emptyp" --bin-dir "$root/eb" >"$root/log" 2>&1 || true
if [ ! -e "$root/emptyp/versions/$tag" ] && [ ! -e "$root/emptyp/current" ] && [ ! -e "$root/eb/thalmesh" ] &&
  [ -f "$root/emptyp/versions/mine/f" ] && [ -f "$root/emptyp/outside/f" ]; then
  ok "uninstall removes only the tags it recorded"; else bad "uninstall removed more or less than its tags"; cat "$root/log"; fi
# current that is not our link (a file, a folder, a link elsewhere): install and uninstall both refuse and keep it.
mkdir -p "$root/elsewhere"
for kind in file folder link; do
  p="$root/cur-$kind"
  inst --from "$root/good" --prefix "$p" --bin-dir "$p-bin" >"$root/log" 2>&1 || { bad "current as a $kind (setup)"; cat "$root/log"; continue; }
  rm "$p/current"
  case "$kind" in
    file) echo precious >"$p/current" ;;
    folder) mkdir "$p/current"; echo precious >"$p/current/f" ;;
    link) ln -s "$root/elsewhere" "$p/current" ;;
  esac
  snap="$(find "$p" | sort; cat "$p/current" "$p/current/f" 2>/dev/null || true)"
  inst --from "$root/good" --prefix "$p" --bin-dir "$p-bin" >"$root/log" 2>&1 && { bad "current as a $kind (replaced)"; continue; }
  tail -1 "$root/log" | grep -q "not this install's link" || { bad "current as a $kind (other reason: $(tail -1 "$root/log"))"; continue; }
  inst --uninstall --prefix "$p" --bin-dir "$p-bin" >"$root/log" 2>&1 && { bad "current as a $kind (uninstall ran)"; continue; }
  if [ "$(find "$p" | sort; cat "$p/current" "$p/current/f" 2>/dev/null || true)" = "$snap" ]; then
    ok "current as a $kind is kept by install and uninstall"; else bad "current as a $kind was changed"; fi
done

# versions/ as a link: install and uninstall both refuse, and the same-named tag folder it points at survives.
p="$root/vlink"
inst --from "$root/good" --prefix "$p" --bin-dir "$p-bin" >"$root/log" 2>&1 || { bad "versions as a link (setup)"; cat "$root/log"; }
mkdir -p "$root/vtarget/$tag"; echo precious >"$root/vtarget/$tag/f"
rm -rf "$p/versions"; ln -s "$root/vtarget" "$p/versions"
inst --from "$root/good" --prefix "$p" --bin-dir "$p-bin" >"$root/log" 2>&1 && bad "versions as a link (install ran)"
tail -1 "$root/log" | grep -q "is not a plain folder" || bad "versions as a link (install: $(tail -1 "$root/log"))"
inst --uninstall --prefix "$p" --bin-dir "$p-bin" >"$root/log" 2>&1 && bad "versions as a link (uninstall ran)"
if [ "$(cat "$root/vtarget/$tag/f" 2>/dev/null)" = precious ] && [ -L "$p/versions" ]; then
  ok "versions as a link is refused by install and uninstall"; else bad "versions as a link: the folder it points at changed"; fi

# Uninstall runs nothing from a folder without the marker.
mkdir -p "$root/nomark/current/bin"; printf '#!/bin/sh\necho ran >"%s"\n' "$root/ran" >"$root/nomark/current/bin/thalmesh"
chmod +x "$root/nomark/current/bin/thalmesh"
if inst --uninstall --prefix "$root/nomark" --bin-dir "$root/nomark-bin" >"$root/log" 2>&1 || [ -e "$root/ran" ]; then
  bad "uninstall ran the binary of a folder without the marker"; else ok "uninstall runs nothing from a folder without the marker"; fi

# A failed removal stops uninstall with an error, before it claims success. remove_fails NAME DIR CLAIM [ARGS...]: DIR
# is made read-only for the uninstall, then writable again; CLAIM is the success line that must not be printed.
remove_fails() {
  name="$1"; dir="$2"; claim="$3"; shift 3
  chmod 555 "$dir"
  if inst --uninstall "$@" >"$root/log" 2>&1; then r=ran; else r=failed; fi
  chmod 755 "$dir"
  if [ "$r" = failed ] && tail -1 "$root/log" | grep -q "cannot remove" && ! grep -qF "$claim" "$root/log"; then
    ok "a failed removal of $name stops uninstall"; else bad "a failed removal of $name went unnoticed"; cat "$root/log"; fi
}
for what in bin versions purge; do
  p="$root/rm-$what"
  inst --from "$root/good" --prefix "$p" --bin-dir "$p-bin" >"$root/log" 2>&1 || { bad "rm-$what (setup)"; cat "$root/log"; continue; }
  case "$what" in
    bin) remove_fails "the bin link" "$p-bin" "removed Thalmesh" --prefix "$p" --bin-dir "$p-bin" ;;
    versions) remove_fails "a version" "$p/versions/$tag/bin" "removed Thalmesh" --prefix "$p" --bin-dir "$p-bin" ;;
    purge)
      mkdir -p "$root/home/.config/thalmesh/locked"; echo x >"$root/home/.config/thalmesh/locked/f"
      remove_fails "the config (--purge)" "$root/home/.config/thalmesh/locked" "removed $root/home/.config" --purge --prefix "$p" --bin-dir "$p-bin"
      ;;
  esac
done

# A prefix with spaces: a failed link swap leaves no temporary link behind (macOS: an immutable current makes it fail).
if command -v chflags >/dev/null 2>&1; then
  p="$root/with space/p"
  inst --from "$root/good" --prefix "$p" --bin-dir "$root/with space/b" >"$root/log" 2>&1 || { bad "spaces (setup)"; cat "$root/log"; }
  chflags -h uchg "$p/current"
  inst --from "$root/good" --prefix "$p" --bin-dir "$root/with space/b" >"$root/log" 2>&1 && bad "spaces: swap onto an immutable current succeeded"
  chflags -h nouchg "$p/current"
  left="$(find "$p" -maxdepth 1 -name '.current.*')"
  if tail -1 "$root/log" | grep -q "cannot point" && [ -z "$left" ]; then
    ok "a prefix with spaces leaves no temporary link"; else bad "a prefix with spaces left a temporary link: $left $(tail -1 "$root/log")"; fi
else
  ok "a prefix with spaces: skipped (no chflags on this OS)"
fi

mkdir -p "$root/notours/versions"
if inst --uninstall --prefix "$root/notours" >"$root/log" 2>&1 || [ ! -d "$root/notours/versions" ]; then bad "uninstall without marker"
else ok "uninstall refuses a folder without the marker"; fi

if [ "$(find "$xdg" | sort)" = "$decoy_before" ]; then ok "the decoy XDG install is untouched"; else bad "a run acted on the caller's XDG folders"; fi

echo "$pass passed, $fail failed ($sh_under_test)"
[ "$fail" = 0 ]
