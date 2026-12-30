# Integration testbed

One place where the Thalmesh pieces meet. The testbed runs the real components together on loopback on one machine
and proves the whole path, from one node's local client to another node's local client and to an app:

- two **hubs** (`h1` preferred, `h2` for failover), each a nats-server and the hub service (`thalmesh-hub run`). The
  service stores the roster, renders and reloads the server's config, keeps MAIL and the mailbox consumers, closes the
  leaf links after a revocation, and copies the other hub's roster every minute;
- **node servers** (`node-a` and `node-b`, or those a scenario names), leafed to both hubs, each configured by its **node agent**
  (`thalmesh-agent`), which also runs the fail-back to the preferred hub;
- local clients that a scenario drives itself over the LOCAL API;
- the **host client's Go bus** (a thalmesh Bus package in a Go host client) as each node's local client, driven by a small
  driver;
- this repository's **app client** (`ThalmeshClient`, Swift, `client/swift`) as an app node on WebSocket, driven by a
  small macOS driver.

The scope is set up in an operator's order with `thalmesh-id`: root and admin keys, `roster init`, pairing of the hubs,
start of the hubs, then pairing of the nodes and the app. Hubs speak TLS under a CA made per run.

## Run it

```sh
export HOST_CLIENT_REPO=<path to a git clone of the Go host client>
export HOST_CLIENT_BUS_REF=<commit> HOST_CLIENT_BUS_PKG=<package path of the thalmesh Bus in that module>
scripts/integration.sh
scripts/integration.sh -run Revoked                          # one scenario; any go test flags pass through
IT_LONG=1 scripts/integration.sh -run Expires -timeout 30m   # the hub lease's expiry: about 14 minutes
IT_KEEP=1 scripts/integration.sh                             # a failed test keeps its run folder
IT_SKIP_APP=1 scripts/integration.sh                         # no app driver
IT_SKIP_APP=1 IT_SKIP_BUS=1 scripts/integration.sh -run Role # needs neither the app nor the host client
```

| Variable | What it names |
|---|---|
| `HOST_CLIENT_REPO` | a git clone of the Go host client: the program on each node that uses the mesh through its node server |
| `HOST_CLIENT_BUS_REF` | the commit to build the bus driver from |
| `HOST_CLIENT_BUS_PKG` | the import path of the client's thalmesh Bus inside its module, e.g. `internal/bus/thalmesh` |

There are no defaults: the script says which one is missing. With `IT_SKIP_BUS=1` none is needed and the bus driver is
not built; the scenarios that use it then fail and say why.

`TestWithheldRevocationCutsNothingOff` (`IT_LONG=1` only, about 160 seconds) is the control of the revocation scenario:
the revocation is made and withheld from the hubs, and nothing may be cut off for 90 seconds. It shows that the cut-off
checks can fail. Run it with `IT_LONG=1 ... scripts/integration.sh -run Withheld`.

With `IT_KEEP=1`, a failed test copies its run folder (logs, state, stores) to a `thalmesh-it-kept-*` folder in the
caller's temporary directory (`TMPDIR`, or `/tmp`) and prints the path; without it the folder is removed with the test. Every process the testbed
starts gets `HOME=<run folder>/home`, so none of them can read or write the real home folder.

The script:
1. fetches the official .NET SDK and nats-server into `.tools/`, each checked by SHA-256;
2. builds the hub service, the node agent and `thalmesh-id`;
3. exports the host client at the given commit into `.tools/` and builds the bus driver there (the host client's
   repository is not changed), and builds the app driver against this repository's `client/swift`;
4. runs the scenarios.

Everything listens on 127.0.0.1 only. Every process is stopped when its test ends. The script also kills anything
listed in its pid file and removes its run folder on exit, so nothing is left behind.

It needs Go 1.26 (through mise when it is installed, or set `GO`) and Swift 6 with Xcode for the app driver.
`IT_SKIP_APP=1` skips the app driver's build; the app scenario then fails and says why. A full run takes about
6 minutes after the builds, without `IT_LONG`. A bed's setup puts the records on both hubs, so no test waits for the
hub-to-hub roster copy (it runs once a minute) except the roster scenario, which shows the copy; the lease test and the
revocation wait for more. The go test timeout is 15 minutes.

## Scenarios (`scenarios/`)

Every scenario is a Go test. A failure fails the test loudly and prints the tail of every process's log.

| Test | What it proves |
|---|---|
| `TestNoteFromAReachesBAckedEndToEnd` | A note sent through node A's host client Bus is queued by A's agent (OUTBOX), sealed with the identity library to B's epoch key and stored in h1's MAIL. B's agent pulls and opens it and files it in INBOX and LOCAL_IN. B's host client Bus receives it exactly once. B's e2e ack travels back, and A's agent reports `ACKED` through `Bus.State`. |
| `TestNoteThroughHubFailoverAndReturnHome` | h1 is killed: both leaves move to h2, and a note goes through h2's MAIL, acked end to end. h1 restarts with its store: both nodes return home, and the next note goes through h1's MAIL again. |
| `TestRevokedNodeIsCutOffAndItsMailIsNotDelivered` | B's agent is down while A sends it a note, so the note waits in MAIL. B is revoked with `thalmesh-id roster revoke --node` and the record is put on h1 only. The test checks: h1 closes B's live leaf link, deletes its consumer and purges its mail; h2 does the same after the roster copy; B's server has no hub then, and gets none after a restart; A's agent drops the queued envelope (`DROPPED`) and rejects new sends to B; B's restarted agent delivers nothing to B's local client. |
| `TestDuplicateSendIsActedOnOnce` | The same message is sent twice with one idempotency key: the second send gets the first send's envelope id and seq, and B receives one Body. The stored envelope is then put into MAIL again under a new `Nats-Msg-Id`, as a resend after the hub's duplicate window would be. B's agent takes the copy from its mailbox, and its INBOX dedup keeps it from reaching B's local client. |
| `TestNodeSendsToItsOwnMailbox` | Node A sends to its own mailbox: the note goes up A's leaf into MAIL, comes back to A's agent, is opened with A's own epoch key and reaches A's local client once, acked end to end. |
| `TestRosterRecordsReachTheHubsThroughTheirAPI` | The bootstrap file holds only the scope, admin and hub records and no epoch key. The testbed's setup puts the nodes' and the app's records on both hubs, through `roster.put`; every node's epoch key reaches both hubs from the agents. The test then puts one more member's records on h1 only and waits up to 150 seconds for h2 to hold them: that shows the hub-to-hub roster copy. Each hub's `roster.get` shows them all, and none of the records a hub holds is rejected when verified under the scope root. |
| `TestWithheldRevocationCutsNothingOff` | `IT_LONG=1` only. The control: B's revocation is signed but put on no hub. For 90 seconds B's leaf link stays on h1, and both hubs keep B's consumer and h1 B's queued note. |
| `TestHubLeaseIsHeldAndRenewed` | With a node agent on each hub host, the preferred hub holds the hub role at epoch 1 on both hubs, signed by its agent, and renews it at the next look: same holder and epoch, later renewal time. |
| `TestHubLeaseExpiresAndTheOtherHubTakesOver` | `IT_LONG=1` only. The holder's host dies; after ten minutes without renewal the other hub takes the role with epoch 2. Fixed in [thalmesh#59](https://github.com/thalmesh/thalmesh/issues/59): before that the other hub never took the role. |
| `TestRoleMailReachesTheHolderOfTheLease` | Three nodes, no host client: two may hold the role `dispatcher`, and a claim makes the third follow it. Mail to the role is refused while nobody holds it. A local client takes the role through its agent; the second node gets `NOT_HELD`, and a client without the grant gets no answer. The third node's mail reaches the holder's client once, with the signer's key id, and is acked end to end. Taking the role again ends the older epoch. A new claim shows in the host's roster view. The holder is revoked: the second node takes the role with a higher epoch, without the 10-minute wait, and the next mail reaches it. |
| `TestAppOnWebSocketReceivesItsMailboxAndAcks` | A note from node A's host client to the app's mailbox. The app client connects to the hub over WebSocket with its nkey, pulls `mb-<mailbox>`, pulls the roster from the hub and verifies it under the pinned scope root, opens the note with its epoch key and seals the e2e ack back to A. A's agent reports `ACKED`, and the app's hub consumer has nothing pending. |

### Status on 2026-12-27

All scenarios of that day pass, the IT_LONG lease takeover included. nats-server keeps a removed user's live leaf link open over a reload; the hub service closes
it through the system account, and the revocation scenario fails without that.

## What is built from where

| Piece | Source |
|---|---|
| hub service, node agent, `thalmesh-id` | this repository |
| thalmesh-messaging | the submodule |
| host client Go bus | the host client at `HOST_CLIENT_BUS_REF` |
| app client | this repository, `client/swift` (product `ThalmeshClient` of the root `Package.swift`, which the driver depends on by path) |

### CI needs of the app driver

- The Swift package depends on the root package by path, so `thalmesh-messaging` comes at the commit the root
  `Package.swift` pins (see `appdriver/Package.resolved`). thalmesh-messaging is public, so fetching it needs no key.
  The checkout folder must not be named `appdriver`: SwiftPM names a path dependency after its folder.
- A CI run that builds the bus driver needs read access to the host client's repository for `HOST_CLIENT_REPO`; the
  app driver needs nothing from outside this repository.
- CI runs `go vet` of this module (job `testbed-vet`) and the scenarios that need neither driver (job `scenarios`,
  listed in `.github/scripts/scenarios.sh`). The others run by hand.

## What is stubbed, and whose it is

| Stand-in | Where | Belongs to |
|---|---|---|
| Putting signed records on the hubs, as the admin through `roster.put` | `testbed/hubapi.go` | `thalmesh-id` |
| The roster snapshot for a hub's first config, and the bootstrap records (scope, admin, hubs), from the roster folder | `testbed/records.go` | `thalmesh-id` or the hub CLI |
| The scope entry in the agent's config, with the CA file: the scope file that pairing writes has no CA, and the agent then trusts only the system's | `testbed/nodes.go` | the agent and `thalmesh-id` |
| The app's keys and NATS seed, read from its state folder and handed to the driver in `app.json` with the scope's pinned root key (the app client has no key store or pairing yet) | `testbed/app.go`, `appdriver/` | the app client |

Not covered yet:
- fail-back of the hub role to the preferred hub after it returns;
- revoking an admin (`thalmesh-id roster revoke --admin`, with its pull from the hubs): the scenario revokes a node;
- epoch key rotation beyond each member's first key;
- a role lease that expires (the hub role's expiry is covered), and two holders after a separation of the hubs;
- the app's own sending path apart from e2e acks;
- the transport switch of the host client (the driver calls the bus directly).

## Other nodes and clients

`testbed.Options.Nodes` replaces `node-a` and `node-b` with any nodes: each with the roles it may hold, the scheduler role
its claim names, and further local clients with the roles they may take. `Bed.LocalClient` connects as such a client and
speaks the LOCAL API directly: send, receive, roster, leases and `role.hold`. A lease request can answer `NO_ANSWER` for
up to about a minute after a start, until the hubs have read each other's leases; ask again.

## Layout

| Path | What |
|---|---|
| `testbed/` | Go: scope and pairing through `thalmesh-id`, certificates, process control, hub and node lifecycle, checks against the hubs, driver calls |
| `scenarios/` | the scenarios |
| `busdriver/` | Go: the host client bus driver (send, state, status, roster, recv). It is built inside an export of the host client, because the bus may be an internal package there |
| `appdriver/` | Swift: the app client driver |
| `../../scripts/integration.sh` | build and run |
