# ThalmeshClient

The Swift client for Thalmesh messaging. The app is a node of its own in each
scope it is enrolled in. Per scope the client keeps one NATS connection over
WebSocket to the scope's hubs, authenticates with the device's NKEY, and
pulls its mailbox from the hub's `MAIL` stream through the durable consumer
`mb-<mailbox>`. Wire types and receiver rules come from
[thalmesh-messaging](https://github.com/thalmesh/thalmesh-messaging). The root
`Package.swift` fetches it by URL at the commit of the `external/thalmesh-messaging`
submodule (Go and C# build from the submodule); `scripts/check-swift-messaging-pin.sh`
fails the CI
`changes` job when the two differ.

Opening and verifying go through `ThalmeshIdentity` (`identity/swift`); this
package keeps no second seal implementation. Both libraries are products of the
`Package.swift` at the repository root, so build and test from there.

## What is here

- `ScopeFile`, `ScopeConfig.load(scopeFile:credential:rootCertificate:)`: load a
  paired scope from `<state>/scopes/<scope>.json`. Hubs are the hubs'
  `app_websocket_urls` in file order. `ca_file` is resolved against the scope
  file's folder (absolute paths are kept); a root certificate passed by the
  caller wins. The NKEY seed is not in the file; the caller passes it.
- `ScopeConfig`, `HubList`, `NatsCredential`: one scope's id, this device's
  mailbox, its NKEY and the hubs in order of preference.
- `MailboxTransport`, `NatsMailboxTransport`: connect to the first hub that
  answers, pull and ack the mailbox, publish with `Nats-Msg-Id` dedup, flush
  acks (call it before the app suspends), and move back to a more preferred
  hub when it answers again (`returnHome()`).
- `InboxStore`, `InMemoryInboxStore`: the durable state the receiver needs (filed
  envelopes, settle, lane floors, prune); the in-memory one is for tests and
  tools, a persistent store comes separately.

- `Receiver`: takes what the transport pulls, opens it with `Opener` against a
  verified `Roster`, and applies the rest of the receiver rules: destination,
  expiry, dedup, ordered lanes with gap waits, per-sender quotas. It files each
  envelope in an `InboxStore` before the caller acks, hands messages to a
  `DeliverySink` (at least once) and passes end-to-end acks to an `AckSink`.
  `InMemoryInboxStore` is there for tests; a persistent store comes separately.

- `EnvelopeSealer`: stamps a body (`envelope_id`, scope, destination mailbox, node, seq, `sent_at`) and seals
  it with `ThalmeshIdentity`'s `Sealer`; the client writes no crypto. The identity sender rules apply:
  `sent_at` above 0, expiry 0 or within `sent_at` plus 7 days.
- `Outbox`, `OutboxStore`, `InMemoryOutboxStore`, `SQLiteOutboxStore`: `send` takes the lane's seq, seals, files the sealed bytes
  and publishes (`ScopeClient.send` connects only after filing, so a kill before the publish loses no message but a `once` one); `resendDue` republishes the same bytes (waits 10 minutes, doubling to 6 hours) until the
  destination acks or the message expires; `kick` resends at once for a node that is back. `Outbox` is an
  `AckSink`, so pass it to the `Receiver` and the acks it receives settle the entries. `SQLiteOutboxStore` is
  the durable store: its own file (`outbox.sqlite`, next to the inbox's; `InboxStoreLocation.openOutbox`),
  with the inbox store's durability settings and its policy for a damaged file.
- `AckBatcher`: collects the `AckTarget`s of received envelopes and sends each sender node one sealed `ack`
  message per batch (up to 256 ids, at most 2 seconds from the first id; `flushAll` before suspending).

A hub that drops the connection is given up at once, and the next `connect()`
walks the list from the top; a link is never reconnected in place. Every
connection attempt, pull and publish is bounded by a timeout, so a sleeping
hub cannot hang the client: the link is dropped and the call throws
`notConnected`. When no hub opens, `connect()` throws `noHubReachable`
carrying the last error (a TLS or CA failure shows up there).

A hub refuses valid logins while it reloads its config, which it does after
every roster change. So `connect()` tries a hub that answers "Authorization
Violation", or closes the connection during the login, three more times, with
less than two seconds of pauses, before it goes on to the next one. No other
error is retried there (JetStream that is not back yet after a reload neither),
and a device that really is refused still gets its error soon.

`returnHome()` does nothing while a fetch, publish or flush is under way
(swapping the link would fail it), so call it between pulls. Concurrent
`connect()` calls end up with one link.

## Use from an app

Depend on this repository by revision (there is no release tag yet); SwiftPM fetches thalmesh-messaging at the pinned commit:

```swift
.package(url: "https://github.com/thalmesh/thalmesh.git", revision: "<commit>"),
// in the target:
.product(name: "ThalmeshClient", package: "thalmesh"),
```

Do not also add thalmesh-messaging as a package of its own, at another URL or revision: SwiftPM would see
two packages with the same identity and fail to resolve (or build two copies of the wire types). If the app needs
the wire types itself, depend on thalmesh-messaging at exactly the revision this repository pins. Xcode users
open the root `Package.swift`.

## Build and test

```sh
swift build
client/swift/scripts/fetch-nats-server.sh
swift test --filter ThalmeshClientTests
```

The transport tests run real `nats-server` processes on 127.0.0.1 (WebSocket
without TLS, NKEY users, JetStream). The script downloads the pinned release
into `client/swift/.tools/` and checks its SHA-256; it installs nothing
system-wide. Without the binary the server tests are skipped; set
`THALMESH_REQUIRE_NATS=1` to make that a failure (CI does).

## nats.swift 0.5.0 behaviour the client works around

- `ack()` is fire-and-forget: flush before suspending, or acks can be lost and
  the message is redelivered.
- A pull on a dead connection returns an empty batch instead of failing; the
  transport watches the connection's `disconnected` event instead.
- `flush()` only pushes the local buffer to the socket; it does not wait for
  the server, so it cannot detect a frozen hub. Pulls and publishes can.
- A client freed while a flush is pending aborts debug builds (SwiftNIO's
  leaked-promise check). Links to hubs that stopped answering are therefore
  kept, never freed.
