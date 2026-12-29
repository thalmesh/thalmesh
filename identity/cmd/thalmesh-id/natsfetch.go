package main

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"time"

	"github.com/nats-io/nats.go"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// One hub's pull is bounded (contracts 1.4): at most maxPages chunks and
// hubDeadline in all, so a hub that keeps answering "more" is given up.
const (
	maxPages    = 2048
	hubDeadline = 10 * time.Minute
)

// natsFetcher reads a hub's roster as an admin user (contracts 3.x): the
// admin's NATS user nkey, its own reply prefix _INBOX_<admin key id hex>,
// over the hub's wss:// client URLs, trusting only the scope's pinned hub CA
// (never the system trust store).
type natsFetcher struct {
	seedFile string // the admin's NATS user seed (an nkey seed file)
	caFile   string // the scope's pinned hub CA
	adminID  idkey.KeyID
	timeout  time.Duration
}

func (n natsFetcher) fetch(hubID string, urls []string, scope string, store func([]*thalmeshv1.SignedRecord) error) error {
	auth, err := nats.NkeyOptionFromSeed(n.seedFile)
	if err != nil {
		return err
	}
	if n.caFile == "" {
		return errors.New("no pinned hub CA (--ca)")
	}
	for _, u := range urls {
		if !strings.HasPrefix(u, "wss://") {
			return fmt.Errorf("%s is not a wss:// URL", u)
		}
	}
	opts := []nats.Option{auth, nats.Name("thalmesh-id"), nats.Timeout(n.timeout), nats.NoReconnect(),
		nats.CustomInboxPrefix("_INBOX_" + n.adminID.String()), nats.RootCAs(n.caFile)}
	nc, err := nats.Connect(strings.Join(urls, ","), opts...)
	if err != nil {
		return err
	}
	defer nc.Close()
	return getAll(nc, scope+".hub.roster.get", n.timeout, store)
}

// requester is the part of *nats.Conn getAll uses.
type requester interface {
	RequestWithContext(ctx context.Context, subject string, data []byte) (*nats.Msg, error)
}

// getAll reads roster.get page by page, within hubDeadline, and stores each
// page as it arrives (no total record count fails a pull); the revision must
// rise.
func getAll(nc requester, subject string, timeout time.Duration, store func([]*thalmeshv1.SignedRecord) error) error {
	ctx, cancel := context.WithTimeout(context.Background(), hubDeadline)
	defer cancel()
	var after uint64
	for range maxPages {
		req, err := proto.Marshal(&thalmeshv1.RosterGet{AfterRevision: after})
		if err != nil {
			return err
		}
		rctx, cancel := context.WithTimeout(ctx, timeout)
		msg, err := nc.RequestWithContext(rctx, subject, req)
		cancel()
		if err != nil {
			return err
		}
		var chunk thalmeshv1.RosterChunk
		if err := proto.Unmarshal(msg.Data, &chunk); err != nil {
			return fmt.Errorf("a malformed roster chunk: %w", err)
		}
		if err := store(chunk.GetRecords()); err != nil {
			return err
		}
		if !chunk.GetMore() {
			return nil
		}
		if chunk.GetRevision() <= after {
			return errors.New("the hub's roster revision did not advance between pages")
		}
		after = chunk.GetRevision()
	}
	return errors.New("the hub's roster did not end")
}
