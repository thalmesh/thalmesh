//go:build ignore

// Command busdriver drives the Go host client's thalmesh Bus (package HOST_CLIENT_BUS_PKG) for the integration
// testbed. The bus may be an internal package of the host client's module, so scripts/integration.sh copies this file into an
// export of that module (cmd/thalmesh-itest-driver) and builds it there; the host client's repository is not changed.
//
//	busdriver send  --url U --seed F --scope S --to MAILBOX --text T --idem K   -> one JSON line on stdout
//	busdriver state --url U --seed F --scope S --id HEX                          -> one JSON line on stdout
//	busdriver status --url U --seed F                                             -> one JSON line on stdout
//	busdriver roster --url U --seed F --scope S                                   -> one JSON line on stdout
//	busdriver recv  --url U --seed F --scope S --durable D --count N --timeout T -> JSON lines appended to $IT_OUT
package main

import (
	"context"
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"os"
	"sync"
	"time"

	thalmesh "hostclient.invalid/HOST_CLIENT_BUS_PKG" // replaced with the host client's module and HOST_CLIENT_BUS_PKG at build time

	"github.com/thalmesh/thalmesh-messaging/go/kinds"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshappv1"
)

func main() {
	if len(os.Args) < 2 {
		fmt.Fprintln(os.Stderr, "usage: busdriver send|state|status|roster|recv [flags]")
		os.Exit(2)
	}
	fs := flag.NewFlagSet(os.Args[1], flag.ExitOnError)
	url := fs.String("url", "", "node server URL")
	seed := fs.String("seed", "", "host client LOCAL seed file")
	scope := fs.String("scope", "", "scope")
	to := fs.String("to", "", "destination mailbox")
	text := fs.String("text", "", "note text")
	idem := fs.String("idem", "", "idempotency key")
	id := fs.String("id", "", "envelope id, hex")
	durable := fs.String("durable", "host-it", "LOCAL_IN durable")
	count := fs.Int("count", 1, "Bodies to wait for")
	timeout := fs.Duration("timeout", 30*time.Second, "longest wait")
	_ = fs.Parse(os.Args[2:])

	bus, err := thalmesh.Dial(thalmesh.Config{URL: *url, NKeySeedFile: *seed, Timeout: 5 * time.Second})
	if err != nil {
		fail(err)
	}
	defer bus.Close()
	ctx := context.Background()
	switch os.Args[1] {
	case "send":
		send(ctx, bus, *scope, *to, *text, *idem)
	case "state":
		state(ctx, bus, *scope, *id)
	case "status":
		status(ctx, bus)
	case "roster":
		members(ctx, bus, *scope)
	case "recv":
		os.Exit(recv(ctx, bus, *scope, *durable, *count, *timeout))
	default:
		fail(fmt.Errorf("unknown command %q", os.Args[1]))
	}
}

func send(ctx context.Context, bus *thalmesh.Client, scope, to, text, idem string) {
	r, err := bus.Send(ctx, thalmesh.Outgoing{
		Scope: scope, Kind: kinds.AssistantNote, To: thalmesh.Destination{Mailbox: to}, Lane: "main",
		Payload: &thalmeshappv1.AssistantNote{Text: text}, IdempotencyKey: idem,
	})
	out := map[string]any{"envelope_id": hex.EncodeToString(r.EnvelopeID), "seq": r.Seq, "state": r.State.String(), "reason": r.Reason}
	if err != nil {
		out["error"] = err.Error()
	}
	emit(os.Stdout, out)
}

func state(ctx context.Context, bus *thalmesh.Client, scope, id string) {
	raw, err := hex.DecodeString(id)
	if err != nil {
		fail(err)
	}
	s, err := bus.State(ctx, scope, raw)
	out := map[string]any{"phase": s.Phase.String(), "attempts": s.Attempts, "reason": s.Reason}
	if err != nil {
		out["error"] = err.Error()
	}
	emit(os.Stdout, out)
}

// status writes the agent's view of each scope.
func status(ctx context.Context, bus *thalmesh.Client) {
	s, err := bus.Status(ctx)
	if err != nil {
		fail(err)
	}
	scopes := []map[string]any{}
	for _, sc := range s.Scopes {
		scopes = append(scopes, map[string]any{
			"scope": sc.Scope, "hub": sc.Hub, "leaf_up": sc.LeafUp, "outbox_depth": sc.OutboxDepth,
			"oldest_pending": sc.OldestPending.String(), "inbox_count": sc.InboxCount, "epoch_key_age": sc.EpochKeyAge.String(),
		})
	}
	emit(os.Stdout, map[string]any{"scopes": scopes})
}

// members writes the scope's nodes as the agent's verified roster has them.
func members(ctx context.Context, bus *thalmesh.Client, scope string) {
	r, err := bus.Roster(ctx, scope)
	if err != nil {
		fail(err)
	}
	nodes := []map[string]any{}
	for _, n := range r.Nodes {
		nodes = append(nodes, map[string]any{
			"node": n.Node, "mailbox": n.Mailbox, "app": n.App, "roles": n.Roles, "has_epoch_key": n.HasEpochKey,
		})
	}
	emit(os.Stdout, map[string]any{"scope": r.Scope, "hubs": r.Hubs, "nodes": nodes})
}

// recv subscribes and writes each Body as a JSON line. After count Bodies it listens 3 s longer, so a duplicate
// would still be written; it returns 0 then, or 1 when the timeout passes first.
func recv(ctx context.Context, bus *thalmesh.Client, scope, durable string, count int, timeout time.Duration) int {
	out, err := os.OpenFile(os.Getenv("IT_OUT"), os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o600)
	if err != nil {
		fail(err)
	}
	defer out.Close()
	var mu sync.Mutex
	got := 0
	reached := make(chan struct{})
	sub, err := bus.Subscribe(ctx, durable, scope, []string{kinds.AssistantNote}, func(_ context.Context, in thalmesh.Incoming) error {
		mu.Lock()
		defer mu.Unlock()
		note, _ := in.Payload.(*thalmeshappv1.AssistantNote)
		emit(out, map[string]any{
			"node": in.SenderNode, "envelope_id": hex.EncodeToString(in.Body.GetEnvelopeId()),
			"kind": in.Body.GetKind(), "text": note.GetText(),
		})
		got++
		if got == count {
			close(reached)
		}
		return nil
	})
	if err != nil {
		fail(err)
	}
	defer sub.Stop()
	select {
	case <-reached:
		time.Sleep(3 * time.Second)
		return 0
	case <-time.After(timeout):
		fmt.Fprintf(os.Stderr, "busdriver recv: %d of %d Bodies within %s\n", got, count, timeout)
		if count == 0 {
			return 0
		}
		return 1
	}
}

func emit(f *os.File, v any) {
	data, _ := json.Marshal(v)
	_, _ = f.Write(append(data, '\n'))
}

func fail(err error) {
	if err == nil {
		err = errors.New("unknown error")
	}
	fmt.Fprintln(os.Stderr, "busdriver:", err)
	os.Exit(1)
}
