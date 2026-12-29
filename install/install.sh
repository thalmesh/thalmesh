#!/bin/sh
# Thalmesh installer (DRAFT, proposal: not published, not wired into any release yet).
#
#   curl --proto '=https' --tlsv1.2 -fsSL https://github.com/thalmesh/thalmesh/releases/download/<tag>/install.sh | sh
#
# What it does, in this order:
#   1. picks the release: the tag pinned into this file at release time, or --version;
#   2. downloads SHA256SUMS and SHA256SUMS.sshsig and verifies the signature with ssh-keygen -Y verify against the
#      release key pinned into this file (no key from the network is ever trusted);
#   3. downloads the archive for this OS and CPU and checks its SHA-256 against the verified SHA256SUMS;
#   4. only then unpacks (plain files and folders only) it into ~/.local/share/thalmesh/versions/<tag> and points ~/.local/bin/thalmesh at it;
#   5. hands over to `thalmesh setup` when a terminal is there (skip with --no-setup).
# Nothing downloaded is run or unpacked before steps 2 and 3 pass. No sudo, no system paths, no shell profile edits.
# The whole script is one function called on the last line, so a cut-off download runs nothing.
#
# Options:
#   --version TAG      install TAG instead of the pinned tag (still verified against the pinned key); a tag older
#                      than the pinned one also needs --allow-downgrade
#   --from DIR         offline: take SHA256SUMS, SHA256SUMS.sshsig and the archive from DIR, not the network
#   --prefix DIR       data folder (default ${XDG_DATA_HOME:-~/.local/share}/thalmesh)
#   --bin-dir DIR      where the thalmesh link goes (default ~/.local/bin)
#   --no-setup         do not start first-run setup
#   --uninstall        remove what this script installed (config and state stay; add --purge to remove them too)
#   --dry-run          print what would happen, change nothing
# Environment: THALMESH_BASE_URL replaces the download base (a mirror); the signature check still applies.

# Filled in by the release pipeline; a copy with the placeholders left in refuses to run without --version / a key.
PINNED_TAG="@THALMESH_TAG@"
RELEASE_KEY="@THALMESH_RELEASE_KEY@"
SIG_NAMESPACE="thalmesh-release"
SIGNER_ID="release@thalmesh"
MARKER=".thalmesh-install"
DEFAULT_BASE="https://github.com/thalmesh/thalmesh/releases/download"

say() { printf 'thalmesh-install: %s\n' "$*"; }
warn() { printf 'thalmesh-install: warning: %s\n' "$*" >&2; }
die() {
  printf 'thalmesh-install: error: %s\n' "$*" >&2
  exit 1
}
has() { command -v "$1" >/dev/null 2>&1; }

parse_args() {
  tag="" from="" prefix="" bin_dir="" run_setup=1 action=install purge=0 dry=0 downgrade=0
  while [ $# -gt 0 ]; do
    case "$1" in
      --version) [ $# -ge 2 ] || die "--version needs a tag"; tag="$2"; shift ;;
      --from) [ $# -ge 2 ] || die "--from needs a folder"; from="$2"; shift ;;
      --prefix) [ $# -ge 2 ] || die "--prefix needs a folder"; prefix="$2"; shift ;;
      --bin-dir) [ $# -ge 2 ] || die "--bin-dir needs a folder"; bin_dir="$2"; shift ;;
      --no-setup) run_setup=0 ;;
      --uninstall) action=uninstall ;;
      --purge) purge=1 ;;
      --dry-run) dry=1 ;;
      --allow-downgrade) downgrade=1 ;;
      -h | --help) sed -n '2,26p' "$0" 2>/dev/null || say "see the header of install.sh"; exit 0 ;;
      *) die "unknown option: $1" ;;
    esac
    shift
  done
  [ -n "${HOME:-}" ] || die "HOME is not set"
  prefix="${prefix:-${XDG_DATA_HOME:-$HOME/.local/share}/thalmesh}"
  bin_dir="${bin_dir:-$HOME/.local/bin}"
  prefix="$(canonical "$prefix")" || exit 1
  bin_dir="$(canonical "$bin_dir")" || exit 1
  home_c="$(canonical "$HOME")" || exit 1
  # HOME or any folder above it (/, /Users, ...) is never ours to fill or empty; compared after canonical, so
  # $HOME/., ~/x/.. and links to HOME count too.
  case "$prefix" in
    /) die "refusing --prefix $prefix: name a folder of its own" ;;
  esac
  case "$home_c/" in
    "$prefix/"*) die "refusing --prefix $prefix: name a folder of its own" ;;
  esac
  config_dir="${XDG_CONFIG_HOME:-$HOME/.config}/thalmesh"
  state_dir="${XDG_STATE_HOME:-$HOME/.local/state}/thalmesh"
}

# absolute PATH: PATH made absolute against the current folder (links must not depend on where the script ran).
absolute() {
  case "$1" in
    /*) printf '%s\n' "$1" ;;
    *) printf '%s/%s\n' "$(pwd)" "$1" ;;
  esac
}

# canonical PATH: PATH made absolute with links, . and .. resolved (cd -P, pwd -P). Parts that do not exist yet are
# kept as named and must be plain names. Call it as x="$(canonical ...)" || exit 1.
canonical() {
  c_dir="$(absolute "$1")"
  c_rest=""
  while :; do
    while [ "${#c_dir}" -gt 1 ] && [ "${c_dir%/}" != "$c_dir" ]; do c_dir="${c_dir%/}"; done
    [ -d "$c_dir" ] && break
    if [ -e "$c_dir" ] || [ -L "$c_dir" ]; then
      die "$1: $c_dir exists and is not a folder"
    fi
    c_base="${c_dir##*/}"
    case "$c_base" in
      . | ..) die "$1: cannot resolve $c_base under a folder that does not exist" ;;
    esac
    c_rest="/$c_base$c_rest"
    c_dir="${c_dir%/*}"
    [ -n "$c_dir" ] || c_dir=/
  done
  c_dir="$(cd -P -- "$c_dir" 2>/dev/null && pwd -P)" || die "$1: cannot enter $c_dir"
  case "$c_dir$c_rest" in
    //*) printf '%s\n' "${c_rest:-/}" ;;
    *) printf '%s\n' "$c_dir$c_rest" ;;
  esac
}

# older A B: true when tag A's MAJOR.MINOR.PATCH is lower than B's (suffixes ignored).
older() {
  a="${1#v}" b="${2#v}"
  a="${a%%-*}" b="${b%%-*}"
  old_ifs="$IFS"
  IFS=.
  both="$a.$b"
  # shellcheck disable=SC2086
  set -- $both
  IFS="$old_ifs"
  [ $# = 6 ] || return 1
  [ "$1" -lt "$4" ] && return 0
  [ "$1" -gt "$4" ] && return 1
  [ "$2" -lt "$5" ] && return 0
  [ "$2" -gt "$5" ] && return 1
  [ "$3" -lt "$6" ]
}

# check_tag: a release tag is vMAJOR.MINOR.PATCH with an optional -suffix of [0-9A-Za-z.-]; nothing that could
# leave a URL path segment or a folder name.
check_tag() {
  valid_tag "$1" || die "not a release tag: $1"
}

valid_tag() {
  case "$1" in
    v[0-9]*.[0-9]*.[0-9]*) ;;
    *) return 1 ;;
  esac
  case "${1%%-*}" in
    v*[!0-9.]* | v*.*.*.*) return 1 ;;
  esac
  case "$1" in
    *[!0-9A-Za-z.-]*) return 1 ;;
  esac
}

pick_tag() {
  if [ -z "$tag" ]; then
    case "$PINNED_TAG" in
      @*) die "this copy of install.sh has no pinned release; pass --version TAG" ;;
    esac
    tag="$PINNED_TAG"
  fi
  check_tag "$tag"
  case "$PINNED_TAG" in
    @*) ;;
    *)
      if older "$tag" "$PINNED_TAG" && [ "$downgrade" != 1 ]; then
        die "$tag is older than this installer's $PINNED_TAG: pass --allow-downgrade if you mean it"
      fi
      ;;
  esac
  case "$RELEASE_KEY" in
    ssh-ed25519\ *) ;;
    *) die "this copy of install.sh has no pinned release key; download it from a release page" ;;
  esac
}

detect_platform() {
  case "$(uname -s)" in
    Darwin) os=darwin ;;
    Linux) os=linux ;;
    *) die "unsupported OS $(uname -s): macOS and Linux only for now (Windows: use WSL)" ;;
  esac
  case "$(uname -m)" in
    arm64 | aarch64) arch=arm64 ;;
    x86_64 | amd64) arch=amd64 ;;
    *) die "unsupported CPU $(uname -m)" ;;
  esac
  archive="thalmesh-$tag-$os-$arch.tar.gz"
}

need_tools() {
  for t in uname mktemp tar ssh-keygen; do
    has "$t" || die "missing tool: $t"
  done
  check_openssh
  if has sha256sum; then
    sha_cmd="sha256sum"
  elif has shasum; then
    sha_cmd="shasum -a 256"
  else
    die "missing tool: sha256sum or shasum"
  fi
  if [ -z "$from" ]; then
    if has curl; then
      fetch_cmd=curl
    elif has wget && wget --help 2>&1 | grep -q -- --https-only; then
      fetch_cmd=wget
    else
      die "missing tool: curl, or a wget with --https-only (or use --from DIR)"
    fi
  fi
}

# check_openssh: ssh-keygen -Y verify needs OpenSSH 8.2 or newer; say so plainly instead of a failed verification.
check_openssh() {
  v="$(ssh -V 2>&1 | sed -n 's/^OpenSSH_\([0-9][0-9]*\)\.\([0-9][0-9]*\).*/\1 \2/p')"
  if [ -z "$v" ]; then
    warn "cannot tell the OpenSSH version; ssh-keygen must support -Y verify (OpenSSH 8.2+)"
    return
  fi
  # shellcheck disable=SC2086
  set -- $v
  if [ "$1" -lt 8 ] || { [ "$1" = 8 ] && [ "$2" -lt 2 ]; }; then
    die "OpenSSH $1.$2 is too old to check release signatures: 8.2 or newer is needed"
  fi
}

# fetch NAME: copies the release file NAME into the work folder, from --from or over HTTPS only.
fetch() {
  if [ -n "$from" ]; then
    [ -f "$from/$1" ] || die "$from/$1 not found"
    cp "$from/$1" "$work/$1" || die "copy of $1 failed"
    return
  fi
  url="${THALMESH_BASE_URL:-$DEFAULT_BASE}/$tag/$1"
  case "$url" in
    https://*) ;;
    *) die "refusing a non-HTTPS download base: ${THALMESH_BASE_URL:-}" ;;
  esac
  if [ "$fetch_cmd" = curl ]; then
    curl --proto '=https' --tlsv1.2 -fsSL --retry 3 -o "$work/$1" "$url" || die "download failed: $url"
  else
    wget -q --https-only -O "$work/$1" "$url" || die "download failed: $url"
  fi
}

# verify_sums: SHA256SUMS must carry a valid signature by the pinned key, in our namespace.
verify_sums() {
  printf '%s namespaces="%s" %s\n' "$SIGNER_ID" "$SIG_NAMESPACE" "$RELEASE_KEY" >"$work/allowed_signers"
  if ! ssh-keygen -Y verify -f "$work/allowed_signers" -I "$SIGNER_ID" -n "$SIG_NAMESPACE" \
    -s "$work/SHA256SUMS.sshsig" <"$work/SHA256SUMS" >/dev/null 2>&1; then
    die "SHA256SUMS of $tag does not verify against the pinned release key: nothing installed"
  fi
}

# verify_archive: the archive's SHA-256 must equal its line in the verified SHA256SUMS (exactly one line).
verify_archive() {
  want="$(awk -v n="$archive" '$2 == n || $2 == "*" n { print $1 }' "$work/SHA256SUMS")"
  [ -n "$want" ] || die "$archive is not listed in SHA256SUMS: nothing installed"
  [ "$(printf '%s\n' "$want" | wc -l | tr -d ' ')" = 1 ] || die "$archive is listed twice in SHA256SUMS"
  got="$($sha_cmd <"$work/$archive" | awk '{ print $1 }')"
  [ "$got" = "$want" ] || die "$archive does not match SHA256SUMS: nothing installed"
}

# unpack: into a staging folder beside the target, then one rename. Only plain files and folders, no absolute or ..
# paths. A failed rename puts the previous copy of the same tag back.
unpack() {
  if tar -tzf "$work/$archive" | grep -Eq '(^/|(^|/)\.\.(/|$))'; then
    die "$archive holds absolute or .. paths: nothing installed"
  fi
  if tar -tvzf "$work/$archive" | grep -q '^[^-d]'; then
    die "$archive holds links or special files: nothing installed"
  fi
  mkdir -p "$prefix" || die "cannot create $prefix"
  record_tag
  mkdir -p "$prefix/versions" || die "cannot create $prefix/versions"
  stage="$prefix/versions/.$tag.partial.$$"
  mkdir "$stage" || die "cannot create $stage"
  tar -xzf "$work/$archive" -C "$stage" || die "unpack failed"
  [ -f "$stage/bin/thalmesh" ] && [ -x "$stage/bin/thalmesh" ] || die "$archive has no bin/thalmesh"
  old="$prefix/versions/.$tag.old.$$"
  if [ -e "$prefix/versions/$tag" ]; then
    mv "$prefix/versions/$tag" "$old" || die "cannot move the old $tag aside"
  fi
  if ! mv "$stage" "$prefix/versions/$tag"; then
    [ -e "$old" ] && mv "$old" "$prefix/versions/$tag"
    die "cannot place $tag"
  fi
  stage=""
  if [ -e "$old" ]; then
    rm -rf "$old" || warn "could not remove the old $tag at $old (uninstall removes it)"
  fi
}

# marker_ok: the prefix carries this script's marker (a plain file, not a link).
marker_ok() {
  [ -f "$prefix/$MARKER" ] && [ ! -L "$prefix/$MARKER" ]
}

# check_prefix: install only into a new or empty folder, or into one this script made (it has the marker). A folder of
# someone else's is never filled, so uninstall can never empty it.
check_prefix() {
  [ -d "$prefix" ] || return 0
  if ! marker_ok; then
    entries="$(ls -A "$prefix")" || die "cannot read $prefix"
    [ -z "$entries" ] || die "$prefix is not empty and has no $MARKER: name a new or empty folder (nothing installed)"
  fi
  check_current
  check_versions
}

# check_versions: $prefix/versions is absent or a real folder. A link (or anything else) is never followed: through a
# link, install would replace and uninstall would remove a same-named tag folder outside the prefix.
check_versions() {
  if [ -L "$prefix/versions" ] || { [ -e "$prefix/versions" ] && [ ! -d "$prefix/versions" ]; }; then
    die "$prefix/versions is not a plain folder: move it away first (nothing changed)"
  fi
}

# check_current: $prefix/current is absent or this script's link to versions/<tag>; anything else (a file, a folder,
# a link elsewhere) is never replaced or removed.
check_current() {
  if [ -L "$prefix/current" ]; then
    cur="$(readlink "$prefix/current")"
    case "$cur" in
      versions/*) valid_tag "${cur#versions/}" && return 0 ;;
    esac
  elif [ ! -e "$prefix/current" ]; then
    return 0
  fi
  die "$prefix/current exists and is not this install's link: move it away first (nothing changed)"
}

# record_tag: the marker lists every tag this script placed under versions/, one per line; uninstall removes only those.
record_tag() {
  if ! marker_ok; then
    if [ -e "$prefix/$MARKER" ] || [ -L "$prefix/$MARKER" ]; then
      die "$prefix/$MARKER is not a plain file"
    fi
    printf '# Thalmesh install folder. Tags placed under versions/ by install.sh, one per line:\n' >"$prefix/$MARKER" ||
      die "cannot write $prefix/$MARKER"
  fi
  if ! grep -qxF -- "$tag" "$prefix/$MARKER"; then
    printf '%s\n' "$tag" >>"$prefix/$MARKER" || die "cannot write $prefix/$MARKER"
  fi
}

# remove_versions: removes versions/<tag> (and its leftover staging folders) for each valid tag in the marker, then
# versions/ itself if nothing else is in it.
remove_versions() {
  while IFS= read -r t; do
    case "$t" in
      "" | "#"*) continue ;;
    esac
    if ! valid_tag "$t"; then
      warn "ignoring a line in $MARKER that is not a release tag: $t"
      continue
    fi
    for d in "$prefix/versions/$t" "$prefix/versions/.$t.partial."* "$prefix/versions/.$t.old."*; do
      if [ -e "$d" ] || [ -L "$d" ]; then
        rm -rf "$d" || die "cannot remove $d"
      fi
    done
  done <"$prefix/$MARKER"
  if [ -d "$prefix/versions" ] && ! rmdir "$prefix/versions" 2>/dev/null; then
    warn "$prefix/versions holds folders this script did not install: left in place"
  fi
}

# ours LINK: LINK is a symlink to this prefix's thalmesh.
ours() {
  [ -L "$1" ] && [ "$(readlink "$1")" = "$prefix/current/bin/thalmesh" ]
}

# swap_link NEW LINK: renames the symlink NEW over LINK without following LINK into a folder (GNU -T, BSD -h).
swap_link() {
  mv -fT "$1" "$2" 2>/dev/null || mv -fh "$1" "$2" 2>/dev/null
}

# link: current -> versions/<tag>, and bin_dir/thalmesh -> current/bin/thalmesh (both replaced atomically).
link() {
  mkdir -p "$bin_dir" || die "cannot create $bin_dir"
  if { [ -e "$bin_dir/thalmesh" ] || [ -L "$bin_dir/thalmesh" ]; } && ! ours "$bin_dir/thalmesh"; then
    die "$bin_dir/thalmesh exists and is not this install's link: move it away first"
  fi
  # Two variables, always quoted: a prefix with spaces in it must not split into other paths.
  tmp_cur="$prefix/.current.$$"
  tmp_bin="$bin_dir/.thalmesh.$$"
  ln -s "versions/$tag" "$tmp_cur" || die "cannot link in $prefix"
  swap_link "$tmp_cur" "$prefix/current" || die "cannot point $prefix/current at $tag"
  ln -s "$prefix/current/bin/thalmesh" "$tmp_bin" || die "cannot link in $bin_dir"
  swap_link "$tmp_bin" "$bin_dir/thalmesh" || die "cannot link $bin_dir/thalmesh"
  tmp_cur="" tmp_bin=""
  case ":${PATH:-}:" in
    *":$bin_dir:"*) ;;
    *) warn "$bin_dir is not on PATH: add it in your shell profile (this script does not edit profiles)" ;;
  esac
}

handover() {
  installed="$("$prefix/current/bin/thalmesh" version 2>/dev/null)" || die "the installed thalmesh does not start"
  say "installed $installed in $prefix/versions/$tag"
  if [ "$run_setup" = 1 ] && [ -r /dev/tty ] && [ -w /dev/tty ] && (: </dev/tty) 2>/dev/null; then
    say "starting first-run setup (thalmesh setup); Ctrl-C leaves it for later"
    "$prefix/current/bin/thalmesh" setup --from-installer </dev/tty
  else
    say "next: run 'thalmesh setup' in a terminal"
  fi
}

install_main() {
  pick_tag
  detect_platform
  need_tools
  check_prefix
  if [ "$dry" = 1 ]; then
    say "would install $archive from ${from:-${THALMESH_BASE_URL:-$DEFAULT_BASE}/$tag} into $prefix, link in $bin_dir"
    return
  fi
  umask 022
  work="$(mktemp -d "${TMPDIR:-/tmp}/thalmesh-install.XXXXXX")" || die "mktemp failed"
  trap 'cleanup' EXIT
  trap 'exit 130' INT TERM
  fetch SHA256SUMS
  fetch SHA256SUMS.sshsig
  verify_sums
  fetch "$archive"
  verify_archive
  unpack
  link
  handover
}

cleanup() {
  [ -n "${work:-}" ] && [ -d "$work" ] && rm -rf "$work"
  [ -n "${stage:-}" ] && [ -d "$stage" ] && rm -rf "$stage"
  for l in "${tmp_cur:-}" "${tmp_bin:-}"; do
    if [ -n "$l" ] && [ -L "$l" ]; then
      rm -f "$l"
    fi
  done
  return 0
}

uninstall_main() {
  # Nothing in the prefix is run or removed before it is known to be ours.
  marker_ok || die "$prefix has no $MARKER: not a Thalmesh install folder, nothing removed"
  check_current
  check_versions
  if [ "$dry" = 1 ]; then
    say "would stop agents (thalmesh uninstall --agents-only), remove the versions listed in $prefix/$MARKER and $bin_dir/thalmesh"
    [ "$purge" = 1 ] && say "would also remove $config_dir and $state_dir"
    return
  fi
  if [ -x "$prefix/current/bin/thalmesh" ]; then
    "$prefix/current/bin/thalmesh" uninstall --agents-only || warn "thalmesh could not remove its background agents"
  fi
  if ours "$bin_dir/thalmesh"; then
    rm -f "$bin_dir/thalmesh" || die "cannot remove $bin_dir/thalmesh"
  fi
  remove_versions
  rm -f "$prefix/current" || die "cannot remove $prefix/current"
  rm -f "$prefix/$MARKER" || die "cannot remove $prefix/$MARKER"
  rmdir "$prefix" 2>/dev/null || warn "$prefix holds other files: left in place"
  say "removed Thalmesh from $prefix"
  if [ "$purge" = 1 ]; then
    rm -rf "$config_dir" "$state_dir" || die "cannot remove $config_dir or $state_dir"
    say "removed $config_dir and $state_dir"
  else
    say "kept your config ($config_dir) and state ($state_dir); --uninstall --purge removes them"
  fi
}

main() {
  set -u
  parse_args "$@"
  if [ "$action" = uninstall ]; then
    uninstall_main
  else
    install_main
  fi
}

main "$@"
