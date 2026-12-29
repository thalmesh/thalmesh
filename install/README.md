# install/ (draft)

The one-line installer and what a release must carry for it. Proposal only: no release pipeline uses this yet.

| File | What |
|---|---|
| `install.sh` | POSIX sh installer, template: `@THALMESH_TAG@` and `@THALMESH_RELEASE_KEY@` are filled in per release |
| `stamp-installer.sh` | fills them in (`stamp-installer.sh TAG release.pub OUT`) |
| `test/run.sh` | tests against fake releases in a throwaway folder: `test/run.sh "$(mktemp -d)" dash` |

## Release contract

Every release (tag `vMAJOR.MINOR.PATCH[-suffix]`) uploads:

- `thalmesh-<tag>-<os>-<arch>.tar.gz` for `darwin`/`linux` × `arm64`/`amd64`, holding `bin/thalmesh` (plus whatever
  else ships) with no symlinks, hard links, absolute or `..` paths; macOS binaries Developer ID signed and notarized;
- `install.sh`, stamped with the tag and the release public key;
- `SHA256SUMS` (`shasum -a 256` format) over every other asset, `install.sh` included;
- `SHA256SUMS.sshsig`: `ssh-keygen -Y sign -n thalmesh-release -f <release key> SHA256SUMS`, renamed from `.sig`.

The release key is an ed25519 SSH key kept offline; only its public half is stamped into `install.sh`. A key change
ships as a release signed by the old key whose installer carries the new one.

## What install and uninstall may touch

- `--prefix` and `--bin-dir` are resolved first (links, `.` and `..`); the prefix may not be `/`, HOME or above HOME.
- Install uses a prefix only when it is new, empty, or carries `.thalmesh-install`; it lists each tag it places under
  `versions/` in that file. `current` and the bin link are replaced only when they are this installer's links.
- Uninstall runs and removes nothing without that file, removes only the listed `versions/<tag>`, `current` and its
  own bin link, and stops with an error when a removal fails.
- The test harness clears `XDG_DATA_HOME`, `XDG_CONFIG_HOME` and `XDG_STATE_HOME` for every run and checks that a decoy
  install they point at stays untouched.

## Why ssh-keygen

Every macOS and every current Linux has OpenSSH 8.2+ with `ssh-keygen -Y verify`; macOS ships LibreSSL, whose
`openssl` cannot verify ed25519, and minisign or cosign would be an extra download that itself needs verifying.

## Limits (known, by design for now)

- `install.sh` itself is fetched unverified over HTTPS, as with every `curl | sh`; the tagged URL and the read-first
  route in the guide are the mitigations.
- A tag older than the pinned one needs `--allow-downgrade`, but any release signed by the pinned key installs with
  it: a leaked key stays trusted by every installer stamped with it until those installers are gone. Key revocation
  needs a channel the installer checks (open question in the design note).
- The installer checks no Apple signature: the SHA-256 chain already pins the exact bytes, and `codesign --verify`
  without a team requirement accepts ad hoc signatures. `thalmesh update` keeps the team check for updates.
- One file on purpose (it is piped into `sh`), so it is longer than our usual 300-line limit.
