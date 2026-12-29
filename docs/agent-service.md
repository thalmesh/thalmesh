# Running the node agent as a service

## Commands

    thalmesh-agent service install <config.json>   # install (or reinstall) and start both services
    thalmesh-agent service status
    thalmesh-agent service uninstall

Exit codes: 0 done (for `status`: both services installed and running), 1 failed, 2 not supported on this system,
3 `status` when a service is not installed or not running, 64 usage.

Service install is supported on macOS only for now. On other systems every `service` command exits 2.

## Pair first, then install

`service install` refuses a node that is not paired yet: "pair this node first (thalmesh setup), then install the
service". It needs the node's scopes, from the config or from the scope files that pairing writes under
`<state_dir>/scopes`.

## Two services: the node's nats-server and the agent

`service install` installs two per-user LaunchAgents:

| Label | Runs |
|---|---|
| `com.thalmesh.nats-server` | `nats-server -c <state_dir>/server/server.conf` |
| `com.thalmesh.agent` | `thalmesh-agent run <config.json>` |

- **install** runs `render-config` (it creates missing local seeds and writes `<state_dir>/server/server.conf`), then
  loads the server, then the agent. A reinstall unloads the agent, then the server, first.
- **uninstall** unloads and removes the agent first, then the server.
- **status** reports both, one line each.

The server is not a child of the agent. Each restarts on its own: a crash of the agent does not drop the leaf links or
restart JetStream, and a killed agent leaves no orphaned server holding the port. The agent finds the server through
its pid file (`<state_dir>/server/nats-server.pid`) to reload it, as before.

When the server is not up yet, the agent does not exit: it retries its first connection with backoff (1 s, doubling,
at most 30 s) and logs one line per try. A missing or bad seed file still ends the agent at once.

nats-server is looked up next to the `thalmesh-agent` executable first, then on `PATH`.

## Executable paths

Install from the published executable. A run through `dotnet` is refused.

Both plists keep the path the programs were found by. When `thalmesh-agent` is started through a symlink (for
example a Homebrew-style `bin/thalmesh-agent` pointing into a versioned folder), the plist keeps the symlink, not the
versioned file, so an upgrade behind the link needs no reinstall. The same holds for a `nats-server` found through a
symlink. Install again after moving the config file, the state folder or a program to another path.

## macOS

Two per-user LaunchAgents, loaded into `gui/<uid>`. No root (install, uninstall and status refuse it), no keychain, no
dialog. macOS shows a "background item added" notification.

| Written | Content |
|---|---|
| `~/Library/LaunchAgents/com.thalmesh.nats-server.plist` | the server job (mode 0600) |
| `~/Library/LaunchAgents/com.thalmesh.agent.plist` | the agent job (mode 0600) |
| `<state_dir>/logs/nats-server.out.log`, `nats-server.err.log` | the server's output (folder mode 0700) |
| `<state_dir>/logs/agent.out.log`, `agent.err.log` | the agent's output |

Both jobs: argv only (never a shell), run at login, restart on exit (at most every 10 s), umask 077.

Logs are not rotated. `uninstall` keeps `<state_dir>/logs`, as it keeps the rest of the state folder.

If launchd refuses to load a job, its plist stays and loads at the next login; `service uninstall` removes it.
If `uninstall` cannot unload a job, it keeps that plist and fails.
