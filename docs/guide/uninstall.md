# Uninstall

> Draft. `thalmesh uninstall` is *(planned)*; the installer's `--uninstall` is in the draft installer.

```sh
thalmesh uninstall
```

This stops and removes the background agents (LaunchAgents or systemd user units), removes the program from
`~/.local/share/thalmesh` and the `~/.local/bin/thalmesh` link, and unregisters this computer from your other
computers and your phone.

It keeps:

- your answers and settings in `~/.config/thalmesh/`;
- history, logs and keys in `~/.local/state/thalmesh/`;
- your project folders and your repositories.

To remove settings and state as well:

```sh
thalmesh uninstall --purge
```

`--purge` deletes this computer's keys. A phone paired with it loses access to it; pair again after a reinstall.

## If the `thalmesh` command is broken

Use the installer of any release:

```sh
curl --proto '=https' --tlsv1.2 -fsSL https://github.com/thalmesh/thalmesh/releases/download/v0.1.0/install.sh | sh -s -- --uninstall
```

Add `--purge` to remove settings and state too.

Give the installer the same `--prefix` and `--bin-dir` you installed with, if you changed them. It also reads
`XDG_DATA_HOME`, `XDG_CONFIG_HOME` and `XDG_STATE_HOME` as the install did, so run it with the same values set.

The installer removes only what it put there: the release folders listed in the `.thalmesh-install` file of the
install folder, its `current` link and its own `thalmesh` link. It refuses a folder without that file, and leaves
anything else you added to the install folder in place.
