package main

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"testing"
	"testing/synctest"
	"time"

	"github.com/nats-io/nats.go"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// chattyHub answers every roster.get with "more", after delay; revision
// gives the nth page's revision.
type chattyHub struct {
	delay    time.Duration
	revision func(page int) uint64
	pages    int
}

func (c *chattyHub) RequestWithContext(ctx context.Context, _ string, _ []byte) (*nats.Msg, error) {
	select {
	case <-ctx.Done():
		return nil, ctx.Err()
	case <-time.After(c.delay):
	}
	c.pages++
	b, err := proto.Marshal(&thalmeshv1.RosterChunk{Revision: c.revision(c.pages), More: true})
	return &nats.Msg{Data: b}, err
}

func rising(page int) uint64 { return uint64(page) }

func storeNothing([]*thalmeshv1.SignedRecord) error { return nil }

func TestGetAllStopsAtThePageCap(t *testing.T) {
	hub := &chattyHub{revision: rising}
	err := getAll(hub, "s", hubTimeout, storeNothing)
	if err == nil || !strings.Contains(err.Error(), "did not end") || hub.pages != 2048 {
		t.Fatalf("an endless roster: %d pages, %v", hub.pages, err)
	}
}

func TestGetAllStopsWhenTheRevisionDoesNotRise(t *testing.T) {
	hub := &chattyHub{revision: func(page int) uint64 { return uint64(min(page, 3)) }}
	err := getAll(hub, "s", hubTimeout, storeNothing)
	if err == nil || !strings.Contains(err.Error(), "did not advance") || hub.pages != 4 {
		t.Fatalf("a stuck revision: %d pages, %v", hub.pages, err)
	}
}

// Every page comes just within its own timeout: the pull as a whole ends at
// ten minutes (on the test's fake clock).
func TestGetAllStopsAtTheHubDeadline(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		start := time.Now()
		err := getAll(&chattyHub{delay: hubTimeout - time.Second, revision: rising}, "s", hubTimeout, storeNothing)
		if took := time.Since(start); !errors.Is(err, context.DeadlineExceeded) || took != 10*time.Minute {
			t.Fatalf("a slow endless roster took %v: %v", took, err)
		}
	})
}

// newTestMerger is a merger over the harness's roster directory.
func newTestMerger(t *testing.T, h *harness, root string) *merger {
	t.Helper()
	rk, _ := rootKey("scope-a", root)
	m, err := newMerger(rosterdir.Dir{Path: h.path("roster")}, rk)
	if err != nil {
		t.Fatal(err)
	}
	return m
}

// Records that do not verify are held up to 65536; one more gives the hub
// up, and none is stored.
func TestPullBoundsRecordsThatDoNotVerify(t *testing.T) {
	h, root := setup(t)
	before := len(dirBytes(t, h.path("roster")))
	m := newTestMerger(t, h, root)
	stranger, _ := idkey.GenerateKey()
	id := stranger.PublicKey().KeyID()
	sr, _ := roster.Sign(stranger, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{Scope: "scope-a", KeyId: id[:]})
	page := make([]*thalmeshv1.SignedRecord, 256)
	for i := range page {
		page[i] = sr
	}
	for range 65536 / len(page) {
		if err := m.page(page); err != nil {
			t.Fatalf("refused below the bound: %v", err)
		}
	}
	err := m.page(page[:1])
	var dirErr dirError
	if err == nil || errors.As(err, &dirErr) {
		t.Fatalf("held more than 65536 records: %v", err)
	}
	if after := len(dirBytes(t, h.path("roster"))); after != before {
		t.Fatalf("records that do not verify were stored: %d files, was %d", after, before)
	}
}

// A hub's own key signs epoch key records for any node id: a pull stores
// none of them.
func TestPullStoresNoEpochRecords(t *testing.T) {
	h, root := setup(t)
	nr, hubKey := signNode(t, h, "admin.key", "hub-a", 1, "h")
	putRecord(t, h, rosterdir.NodeKey("hub-a"), nr)
	before := len(dirBytes(t, h.path("roster")))
	m := newTestMerger(t, h, root)
	var page []*thalmeshv1.SignedRecord
	for i := range 300 {
		for _, node := range []string{"hub-a", fmt.Sprintf("x%d", i)} {
			sr, _ := roster.Sign(hubKey, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, &thalmeshv1.EpochKeyRecord{
				Scope: "scope-a", NodeId: node, EpochKeyId: []byte{byte(i), byte(i >> 8)}, CreatedAtUnixMs: 5})
			page = append(page, sr)
		}
	}
	if err := errors.Join(m.page(page), m.finish()); err != nil {
		t.Fatal(err)
	}
	if after := len(dirBytes(t, h.path("roster"))); after != before || len(m.pending) != 0 {
		t.Fatalf("a hub's epoch records left %d files (was %d), %d held", after, before, len(m.pending))
	}
}

// A newer ScopeRecord moves the old one to scope.<version>; a different
// record already there stays, and the old one goes to its conflict key.
func TestPullKeepsBothScopeRecordsOfOneVersion(t *testing.T) {
	h, root := setup(t)
	rootK, _ := idkey.LoadIdentityKey(h.path("root.key"))
	d := rosterdir.Dir{Path: h.path("roster")}
	old, err := d.Get(rosterdir.ScopeKey())
	if err != nil {
		t.Fatal(err)
	}
	scope := func(version uint64, hub string) *thalmeshv1.SignedRecord {
		sr, _ := roster.Sign(rootK, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
			Scope: "scope-a", RootPublicKey: rootK.PublicKey().Bytes(), Version: version, Hubs: []string{hub}})
		return sr
	}
	oldKey := scopeVersionKey(old)
	twin := scope(uint64(rank(old)), "hub-twin")
	putRecord(t, h, oldKey, twin)
	if err := newTestMerger(t, h, root).page([]*thalmeshv1.SignedRecord{scope(uint64(rank(old))+1, "hub-a")}); err != nil {
		t.Fatal(err)
	}
	if got, err := d.Get(oldKey); err != nil || recordHash(got) != recordHash(twin) {
		t.Errorf("%s was overwritten: %v", oldKey, err)
	}
	if _, err := d.Get("conflict." + recordHash(old)); err != nil {
		t.Errorf("the replaced scope record is gone: %v", err)
	}
}
