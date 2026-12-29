# hub

The scope hub: the hub server's nats-server config generated from the roster, and the hub service. C# on .NET 10, native AOT.

## Layout

| Path | What |
|---|---|
| `src/Thalmesh.Hub.Core/Roster` | The hub's view of a scope's roster (`RosterSnapshot`, `NodeView`) behind `IRosterSource`. The identity library's verified roster replaces `FileRosterSource` once it lands. |
| `src/Thalmesh.Hub.Core/Config` | `HubConfigRenderer`: a pure renderer from roster snapshots plus host-local `HubSettings` to config text. Also the generated permissions (`PermissionRules`). |
| `src/Thalmesh.Hub.Core/Mail` | `MailStore`: the scope's MAIL stream and its `mb-<mailbox>` and `role-<role>` consumers, with the settings the contract fixes. |
| `src/Thalmesh.Hub` | The `thalmesh-hub` executable. |
| `tests/Thalmesh.Hub.Tests` | Golden, rejection and loopback tests. |

## The hub server config

```sh
thalmesh-hub config render --settings hub.json --roster scope-a=roster-a.json [--roster ...] [--out hub.conf]
```

What the config contains:
- **Two accounts per scope** the host is a hub of:
  - the scope account, named by the scope id, holding MAIL and every user;
  - the hub-only account `<scope>-hub`, holding ROSTER and LEASE, whose only user is the hub service's state user. It has no exports, no imports, no leaf and no WebSocket.

  There is no LOCAL account. A scope that is not configured has no account, so the server cannot carry it. The renderer refuses a roster for such a scope, and a scope id whose `<id>-hub` would collide with another configured scope.
- **Users in the scope account**, all with a pinned connection type:
  - One user per valid NodeRecord, by nkey: nodes `LEAFNODE` only, apps `WEBSOCKET` only. Their generated permissions:
    - publish to the scope's node and role mailboxes;
    - their own `mb-<mailbox>` consumer and the `role-<role>` consumers of roles they may hold (next, info, ack);
    - the hub API requests `{scope}.hub.roster.put|get` and `{scope}.hub.lease.put|get`;
    - subscribe on `_INBOX_<mailbox>.>` and `{scope}.hub.roster.watch`.

    JetStream API subjects are allowed both as `$JS.API...` and under the hub's domain `$JS.hub-<node id>.API...`, with the same exact names. No user gets a `$KV` subject, DIRECT.GET or any STREAM API.
  - Admins from the roster (AdminRecord's `nats_user`), `STANDARD` or `WEBSOCKET` (wss): the four hub API requests and their own `_INBOX_<admin key id>.>`.
  - The hub service's user (from the settings), `STANDARD` only: MAIL management and serving the hub API.
- **JetStream.** Domain `hub-<node id>`, the default sync interval, and per-scope account limits.
- **Leaf listener** with an explicit `advertise`, and a **WebSocket listener** for apps. Both need TLS unless they are bound to loopback. Wave 1 does no client-certificate verification: nkeys authenticate.
- **Links between hubs:** none. Hubs of a scope are not linked in wave 1.
- **Pings:** `ping_interval 5s`, `ping_max 2`.

Rendering is deterministic: node order in the roster does not change the output.

## The hub service

```sh
thalmesh-hub run --service service.json
```

`service.json` names the hub settings, the config path, the nats-server binary and pid file, the seed file of the system user, and per scope the seed files of the service user (scope account) and the state user (`<scope>-hub`), the scope root's public key, and optional bootstrap records. The service then:
- creates MAIL, ROSTER and LEASE idempotently, and stores the bootstrap records after verifying them;
- serves the hub API in queue group `hub`: `roster.put|get`, `lease.put|get`, and publishes each stored record on `roster.watch`. Every record is verified by the contract's rules before it is stored (`Records/RecordVerifier`, until the identity library replaces it). Answers go only to `_INBOX_` reply subjects;
- on every ROSTER change, renders the config from the valid stored records, writes it atomically, reloads the server (never restarts it), and creates or deletes consumers, purging a removed node's mailbox;
- closes the scope accounts' leaf links after a reload that removed users, through the system-account user, because nats-server does not re-check leaf links on a reload. Valid nodes reconnect within seconds, and MAIL keeps their mail.

### Hub to hub: the hub-role lease

A hub's NodeRecord may carry a `peer_nats_user`; every other hub of the scope renders it as a WebSocket-only user with the four hub API requests and `_INBOX_<hub node id>.>`. With a scope's `peer_seed_file` and the service options' `local_agent` (the node server's LOCAL account and the seed of its local user `hub`) set, the service runs a lease loop for the role `hub`:
- every minute it reads the hub-role lease from every hub (its own through its server, the others over wss with the peer user) and verifies each one;
- `HubLeaseDecider` decides: the holder renews; it yields when a more preferred hub is reachable; the preferred hub takes over with epoch + 1 once caught up and the lease is stale (10 minutes, the store's rule); a holder that is no longer a valid hub is taken over at once; and a hub fences itself when a higher epoch appears;
- a renewal or takeover is signed by the host's node agent (`local.v1.ctl.lease.sign`) and put on every reachable hub. The role counts as held only when a hub accepted it.

## Build and test

```sh
hub/scripts/fetch-tools.sh                 # official .NET SDK 10.0.405 and nats-server 2.15.4 into .tools/, SHA-256 checked
hub/scripts/dotnet.sh test hub/tests/Thalmesh.Hub.Tests
THALMESH_UPDATE_GOLDEN=1 hub/scripts/dotnet.sh test hub/tests/Thalmesh.Hub.Tests   # accept a changed rendering
hub/scripts/dotnet.sh publish hub/src/Thalmesh.Hub -c Release -r osx-arm64        # native AOT
```

The abuse tests (`tests/.../Abuse`) run against a real nats-server and **fail when it is missing**; they never skip.
- **Nodes.** A node test acts as a malicious node server: a raw leaf connection with the node's nkey that sends what the hub's permissions forbid. An honest node server would withhold such messages. The cases are a rollup on a ROSTER or LEASE key, and next, info, ack, purge or delete on another node's or role's consumer. Each test asserts the hub's `-ERR 'Permissions Violation for Publish to ...'`, that the link is closed, and that ROSTER, LEASE and MAIL are unchanged.
- **Apps.** An app over WebSocket gets the same cases as a client `PermissionsViolation` error.
- **Replies aimed at `$KV`.** The server never checks a reply subject. So a JetStream request on a user's own subject with its reply aimed at `$KV` is accepted, and it changes nothing only because no stream in the scope account captures `$KV`. The tests assert exactly that.

The loopback tests start nats-servers on 127.0.0.1 only. They pass without running anything when nats-server is missing. Test data uses made-up scopes, nodes, mailboxes and keys; keys for loopback runs are created per run.
