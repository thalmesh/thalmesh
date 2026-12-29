# Install

> Draft. The release URL and tag are placeholders until the first public release.

## The one-liner

```sh
curl --proto '=https' --tlsv1.2 -fsSL https://github.com/thalmesh/thalmesh/releases/download/v0.1.0/install.sh | sh
```

The URL names a release tag, so you always get the installer of that release, with that release's tag and signing
key written into it. It does not follow a moving "latest" link.

What it does:

1. Downloads `SHA256SUMS` and its signature `SHA256SUMS.sshsig` and checks the signature with `ssh-keygen -Y verify`
   against the release key written into the installer.
2. Downloads the archive for your OS and CPU and checks its SHA-256 against the verified `SHA256SUMS`.
3. Only then unpacks it into `~/.local/share/thalmesh/versions/<tag>` (or `$XDG_DATA_HOME/thalmesh/versions/<tag>`)
   and links `~/.local/bin/thalmesh` to it.
4. Starts [first-run setup](first-run.md) if you are at a terminal.

It never uses `sudo` and never edits your shell profile. It writes to three places only: the install folder
(`--prefix`), the link folder (`--bin-dir`) and a temporary folder under `$TMPDIR` (or `/tmp`) that it removes when it
ends. By default the first two are in your home folder; with `--prefix` or `--bin-dir` they are wherever you point
them. If `~/.local/bin` is not on your `PATH`, it says so; add it yourself:

```sh
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.zshrc   # or ~/.bashrc
```

## Prefer to read it first?

```sh
curl --proto '=https' --tlsv1.2 -fsSLO https://github.com/thalmesh/thalmesh/releases/download/v0.1.0/install.sh
less install.sh
sh install.sh
```

The release page lists the SHA-256 of `install.sh`; compare it with `shasum -a 256 install.sh` before you run it.

## Options

| Option | What it does |
|---|---|
| `--version TAG` | install another release (still checked against the key in this installer) |
| `--allow-downgrade` | allow `--version` to name a release older than this installer's own |
| `--from DIR` | install offline from a folder holding the release files (see below) |
| `--prefix DIR` | put the program files elsewhere (default `${XDG_DATA_HOME:-~/.local/share}/thalmesh`). It must be a new or empty folder, or an earlier install made by this installer; never your home folder or a folder above it |
| `--bin-dir DIR` | put the `thalmesh` link elsewhere (default `~/.local/bin`) |
| `--no-setup` | skip first-run setup; run `thalmesh setup` later |
| `--uninstall` | remove what this installer installed; see [Uninstall](uninstall.md) |
| `--purge` | with `--uninstall`: also remove your settings and state |
| `--dry-run` | say what would happen, change nothing |

Pass options through the pipe with `sh -s --`:

```sh
curl … | sh -s -- --no-setup
```

## Offline or air-gapped machines

On a machine with internet, download these four files from the release page into one folder:
`install.sh`, `SHA256SUMS`, `SHA256SUMS.sshsig` and `thalmesh-<tag>-<os>-<arch>.tar.gz` (for example
`thalmesh-v0.1.0-darwin-arm64.tar.gz`). Copy the folder over, then:

```sh
sh install.sh --from /path/to/folder
```

The same checks run; nothing is fetched. To use an internal mirror instead, set `THALMESH_BASE_URL` to an HTTPS URL
that serves `<tag>/<file>`. The signature check still applies, so a mirror cannot change what you install.

## If it fails

| Message | Meaning |
|---|---|
| `does not verify against the pinned release key` | the checksum file was changed or signed by someone else. Do not work around it; report it |
| `does not match SHA256SUMS` | the archive is damaged or was changed. Download again; if it repeats, report it |
| `missing tool: ssh-keygen` | install OpenSSH (Linux: `openssh-client`) |
| `OpenSSH … is too old to check release signatures` | update OpenSSH to 8.2 or newer (see the requirements in the [guide](README.md)) |
| `is older than this installer's …: pass --allow-downgrade` | `--version` names an older release than the installer's own; add `--allow-downgrade` if you mean it |
| `… exists and is not this install's link` | a `thalmesh` in the link folder, or `current` in the install folder, was not made by this installer. It is left alone; move it away, or pick another `--bin-dir` / `--prefix` |
| `is not empty and has no .thalmesh-install` | `--prefix` names a folder that holds other files. The installer only uses a new or empty folder, or one it made itself |
| `refusing --prefix` | `--prefix` is your home folder or a folder above it; name a folder of its own |
| `is not on PATH` | see above |
