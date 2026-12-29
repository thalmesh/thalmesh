package scenarios

import (
	"fmt"
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// Every record of the scope that is not a hub's reached each hub through its hub API. A hub's first start stores the
// bootstrap file, which holds only the scope, admin and hub records (the hub refuses to render its config until its
// roster names it); the nodes', the app's and every epoch key arrive through roster.put, and each hub's roster.get
// returns what the roster folder holds. The bed's setup puts the records on both hubs; this test shows the hub-to-hub
// roster copy (it runs once a minute): one more member's records are put on h1 only, and h2 has to get them.
func TestRosterRecordsReachTheHubsThroughTheirAPI(t *testing.T) {
	b := testbed.Start(t)
	h1, h2 := b.Hubs[testbed.HubOne], b.Hubs[testbed.HubTwo]
	extra := &testbed.Member{ID: "app-copy", Kind: thalmeshv1.DeviceKind_DEVICE_KIND_APP, State: filepath.Join(b.Dir, "app-copy")}
	if err := b.Scope.Enrol(extra); err != nil {
		t.Fatal(err)
	}
	recs, err := b.Scope.Records()
	if err != nil {
		t.Fatal(err)
	}
	if err := b.PutRecords(h1, recs...); err != nil {
		t.Fatal(err)
	}
	if !testbed.Eventually(150*time.Second, func() bool {
		got, err := b.HubRoster(h2)
		if err != nil {
			return false
		}
		n, ok := got.Node(extra.ID)
		return ok && n.Record.GetMailbox() == extra.Mailbox
	}) {
		t.Fatalf("%s did not get the record of %s, put on %s only, through the roster copy", h2.ID, extra.ID, h1.ID)
	}
	boot := bootstrapTypes(t, b.Hubs[testbed.HubOne].BootstrapPath())
	if n := boot[thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY]; n != 0 {
		t.Errorf("the bootstrap file carries %d epoch keys; they come through roster.put", n)
	}
	if boot[thalmeshv1.RecordType_RECORD_TYPE_NODE] != len(b.Hubs) {
		t.Errorf("the bootstrap file carries %d node records, want the %d hubs' only", boot[thalmeshv1.RecordType_RECORD_TYPE_NODE], len(b.Hubs))
	}
	want, err := b.Scope.Roster()
	if err != nil {
		t.Fatal(err)
	}
	for _, h := range b.Hubs {
		// The node agents put their epoch keys on the hub they are on; the other hub copies them within a minute.
		var problems []string
		if !testbed.Eventually(90*time.Second, func() bool {
			problems = rosterProblems(b, h, len(want.Nodes()))
			return len(problems) == 0
		}) {
			t.Errorf("%s: roster.get does not hold the roster folder's records: %v", h.ID, problems)
		}
	}
}

// rosterProblems lists what a hub's roster.get lacks of the enrolled members, their mailboxes and epoch keys.
func rosterProblems(b *testbed.Bed, h *testbed.Hub, nodes int) []string {
	got, err := b.HubRoster(h)
	if err != nil {
		return []string{err.Error()}
	}
	var out []string
	for _, id := range []string{testbed.NodeA, testbed.NodeB, testbed.AppOne} {
		if n, ok := got.Node(id); !ok || n.Record.GetMailbox() != b.Scope.Members[id].Mailbox {
			out = append(out, "no valid record of "+id)
		}
		if _, ok := got.CurrentEpochKey(id); !ok {
			out = append(out, "no epoch key of "+id)
		}
	}
	if len(got.Nodes()) < nodes {
		out = append(out, fmt.Sprintf("%d valid nodes, the folder has %d", len(got.Nodes()), nodes))
	}
	return out
}

// bootstrapTypes counts the record types in a hub's bootstrap file.
func bootstrapTypes(t *testing.T, path string) map[thalmeshv1.RecordType]int {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	var chunk thalmeshv1.RosterChunk
	if err := proto.Unmarshal(data, &chunk); err != nil {
		t.Fatal(err)
	}
	out := map[thalmeshv1.RecordType]int{}
	for _, r := range chunk.GetRecords() {
		out[r.GetType()]++
	}
	return out
}
