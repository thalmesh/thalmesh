# Update

> Draft. `thalmesh update` is *(planned)* under this name.

```sh
thalmesh update            # install the newest release now
thalmesh update --check    # only say whether there is one
```

A background agent also checks every 15 minutes and installs a new release when no agent is in the middle of a step.
Turn that off with `thalmesh update --auto off` *(planned)*.

## What an update checks

The same as the installer: the release's `SHA256SUMS` must carry a valid signature by the release key you installed
with, and every file must match it. On macOS the new program must also carry the same Apple developer signature as
the installed one. An update that fails any check installs nothing.

After installing, `thalmesh doctor --release` runs and the update counts as done only when it passes. Today a failed
check is reported and the previous release stays on disk; switching back to it by itself is *(planned)*.

## Go back one release *(planned)*

Every installed release stays in `~/.local/share/thalmesh/versions/` until the next cleanup:

```sh
thalmesh update --rollback
```

## Offline *(planned)*

Put the release files in a folder (see [Install](install.md#offline-or-air-gapped-machines)), then:

```sh
thalmesh update --from /path/to/folder
```
