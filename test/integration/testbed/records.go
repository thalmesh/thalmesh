package testbed

import (
	"cmp"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// putOrder is the order a hub can take records in: it refuses one whose signer it does not know yet.
var putOrder = []thalmeshv1.RecordType{
	thalmeshv1.RecordType_RECORD_TYPE_SCOPE, thalmeshv1.RecordType_RECORD_TYPE_ADMIN,
	thalmeshv1.RecordType_RECORD_TYPE_NODE, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY,
	thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION,
}

// Records are the roster folder's records, signers before what they sign.
func (s *Scope) Records() ([]*thalmeshv1.SignedRecord, error) {
	snap, err := s.rosterDir().Snapshot()
	if err != nil {
		return nil, err
	}
	if len(snap.Unreadable) > 0 {
		return nil, fmt.Errorf("testbed: unreadable roster files %v", snap.Unreadable)
	}
	out := slices.Clone(snap.Records)
	slices.SortStableFunc(out, func(a, b *thalmeshv1.SignedRecord) int {
		return cmp.Compare(slices.Index(putOrder, a.GetType()), slices.Index(putOrder, b.GetType()))
	})
	return out, nil
}

// Roster verifies the roster folder under the pinned root, as every reader does; a rejected record is an error,
// because the testbed writes only valid ones.
func (s *Scope) Roster() (*roster.Roster, error) {
	recs, err := s.Records()
	if err != nil {
		return nil, err
	}
	r, rejected, err := s.verify(recs)
	if err != nil {
		return nil, err
	}
	if len(rejected) > 0 {
		return nil, fmt.Errorf("testbed: roster rejected %d records, first: %s", len(rejected), rejected[0].Rule)
	}
	return r, nil
}

func (s *Scope) verify(recs []*thalmeshv1.SignedRecord) (*roster.Roster, []roster.Rejected, error) {
	raw, err := hex.DecodeString(s.RootPublic)
	if err != nil {
		return nil, nil, err
	}
	pub, err := idkey.ParsePublicKey(raw)
	if err != nil {
		return nil, nil, err
	}
	r, rejected := roster.Load(roster.RootKey{Scope: s.Name, PublicKey: pub}, recs, time.Now().UnixMilli())
	return r, rejected, nil
}

// WriteBootstrap writes the current records as the RosterChunk a hub service stores at its first start.
func (s *Scope) WriteBootstrap(path string) error {
	recs, err := s.Records()
	if err != nil {
		return err
	}
	data, err := proto.Marshal(&thalmeshv1.RosterChunk{Records: recs})
	if err != nil {
		return err
	}
	return writeAtomic(path, data)
}

type snapshotNode struct {
	ID       string   `json:"id"`
	Kind     string   `json:"kind"`
	Mailbox  string   `json:"mailbox"`
	NKey     string   `json:"nkey"`
	Roles    []string `json:"roles,omitempty"`
	LeafURLs []string `json:"leaf_urls,omitempty"`
	AppURLs  []string `json:"app_urls,omitempty"`
}

type snapshot struct {
	Scope string         `json:"scope"`
	Nodes []snapshotNode `json:"nodes"`
	Hubs  []string       `json:"hubs"`
}

// WriteSnapshot writes the roster snapshot from which `thalmesh-hub config render` makes a hub's first config, before
// its service has a server to read ROSTER from. It names the hubs only; the service adds everyone else.
func (s *Scope) WriteSnapshot(path string) error {
	r, err := s.Roster()
	if err != nil {
		return err
	}
	snap := snapshot{Scope: s.Name}
	for _, n := range r.Hubs() {
		snap.Hubs = append(snap.Hubs, n.Record.GetNodeId())
		snap.Nodes = append(snap.Nodes, snapshotNode{
			ID: n.Record.GetNodeId(), Kind: "node", Mailbox: n.Record.GetMailbox(), NKey: n.Record.GetNatsUser(),
			Roles: n.Record.GetRolesAllowed(), LeafURLs: n.Record.GetHubLeafUrls(), AppURLs: n.Record.GetAppWebsocketUrls(),
		})
	}
	return writeJSON(path, snap)
}

func writeJSON(path string, v any) error {
	data, err := json.MarshalIndent(v, "", "  ")
	if err != nil {
		return err
	}
	return writeAtomic(path, data)
}

// writeAtomic writes data next to path and renames it into place, mode 0600.
func writeAtomic(path string, data []byte) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o700); err != nil {
		return err
	}
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, data, 0o600); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}
