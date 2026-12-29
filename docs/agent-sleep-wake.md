# Sleep and wake of a node

What happens to mail when a node's machine, or the machine of its hub, sleeps. No envelope is lost: the sender keeps it
in OUTBOX until the end-to-end ack, the hub keeps it in MAIL for 7 days, and the receiver drops duplicates by id.

| Part | On a dead link or after a wake |
|---|---|
| Leaf link | The rendered node config has `ping_interval 5s`, `ping_max 2`, so nats-server drops a half-open leaf after about 10 to 15 s and dials the hub list again every 2 s. |
| Mailbox pull | A pull whose answer was lost with the link is given up after 5 s (`MailboxPuller.AnswerWait`) and made again, logged as one info line. The client library has no limit of its own for a no-wait fetch that is lost. |
| Outbox, same hub | The leaf monitor reports the leaf that is back, at most once per 30 s per scope, so a flapping leaf cannot clear the backoff on every flap; a link back inside that window is reported when it ends. That scope's publish backoff (up to 5 min) is cleared, so held mail goes out in the next pass, and resends that fell due meanwhile go out one per 5 s. |
| Outbox, other hub | As before (contracts 3.1): every unacked entry is replayed. |
| Wake of this machine | `WakeWatch` does the same as "same hub" for every scope, also when the leaf never went down. |

Stored and not yet due entries are not sent again after a wake to the same hub. That hub still has them, and a
replayed entry holds back newer mail of its lane.

Backoff is cleared per scope: a hub change or a link back of one scope clears and kicks only that scope; only a wake
clears every scope.

## What the catch-up does not cover

- **Messages lost with a pull come back only after ack_wait (60 s).** Messages already on their way to this node in a
  pull that was lost with the link stay unacked on the hub. The hub delivers them again only once ack_wait (60 s,
  contracts 3.2) has passed, not within the few seconds of the rest of the catch-up.
- **New mail waits behind kicked resends, 5 s each.** Kicked resends go one per 5 s and hold their lane, so new mail
  behind k resends that fell due waits about k × 5 s.

## Why there is no power notification hook

`WakeWatch` compares the wall clock before and after a 2 s wait. Timers stand still during sleep, so a wait that took
over 12 s means the machine slept. That is seen at most 2 s after the wake, works the same on macOS, Windows and
Linux, and needs no run loop, native callback or permission. IOKit's notification would save those 2 s, while the
slowest part of a wake is the ping window of a half-open leaf. Forcing a leaf reconnect on every wake would also cut
leafs that survived a short sleep, so nats-server decides that by its pings.

## Tests

`SleepWakeTests` freezes real nats-servers with SIGSTOP: the receiving node's server while mail arrives at the hub, and
the hub while mail is queued on the sender (then killed and restarted, so nothing survives in socket buffers). Everything arrives in order and once, and copies are dropped by id.
A real sleep, where the agent process stops too, is not covered by an automated test.
