package main

import (
	"errors"
	"slices"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/pairing"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// buildBundle builds the signed JoinBundle from the directory snapshot with
// the pending records (the new node record, and a re-enrolment's
// revocation) laid over it, before anything is written: the scope record,
// every admin record, and the hub node records the scope record names. It
// refuses when a named hub is not enrolled, because the device would refuse
// the bundle.
func buildBundle(snap rosterdir.Snapshot, pending map[string]*thalmeshv1.SignedRecord, root roster.RootKey,
	admin idkey.Signer, node *thalmeshv1.SignedRecord, caHint string, hubCAPEM []byte, now int64) ([]byte, error) {
	byKey := map[string]*thalmeshv1.SignedRecord{}
	for i, k := range snap.Keys {
		byKey[k] = snap.Records[i]
	}
	for k, sr := range pending {
		byKey[k] = sr
	}
	keys := make([]string, 0, len(byKey))
	for k := range byKey {
		keys = append(keys, k)
	}
	slices.Sort(keys)
	all := make([]*thalmeshv1.SignedRecord, len(keys))
	for i, k := range keys {
		all[i] = byKey[k]
	}
	r, _ := roster.Load(root, all, now)
	if r.ScopeRecord() == nil {
		return nil, errors.New("roster directory has no valid scope record")
	}
	if len(r.Hubs()) != len(r.ScopeRecord().GetHubs()) || len(r.Hubs()) == 0 {
		return nil, errors.New("not every hub of the scope record is enrolled; enrol the hubs first")
	}
	var recs []*thalmeshv1.SignedRecord
	for _, k := range keys {
		if k == rosterdir.ScopeKey() || strings.HasPrefix(k, "admin.") {
			recs = append(recs, byKey[k])
		}
	}
	for _, h := range r.Hubs() {
		recs = append(recs, byKey[rosterdir.NodeKey(h.Record.GetNodeId())])
	}
	sb, err := pairing.Bundle(admin, root.PublicKey, node, recs, caHint, hubCAPEM)
	if err != nil {
		return nil, err
	}
	return proto.Marshal(sb)
}
