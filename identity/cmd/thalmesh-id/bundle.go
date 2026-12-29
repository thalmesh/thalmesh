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
// every valid admin's record, and the hub node records the scope record names.
// It refuses when a named hub is not enrolled, because the device would refuse
// the bundle. The device gets no revocations with it, so nothing signed by a
// revoked admin may be in it: a hub's record is the one evaluation picked, not
// whatever is stored under its key.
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
	recs := []*thalmeshv1.SignedRecord{byKey[rosterdir.ScopeKey()]}
	for _, k := range keys {
		if id, ok := adminRecordKey(byKey[k]); ok && strings.HasPrefix(k, "admin.") && r.IsAdmin(id) {
			recs = append(recs, byKey[k])
		}
	}
	signers := verifier(root, all)
	for _, h := range r.Hubs() {
		if i := slices.IndexFunc(all, func(sr *thalmeshv1.SignedRecord) bool { return carries(r, signers, sr, h) }); i >= 0 {
			recs = append(recs, all[i])
		}
	}
	if err := checkBundle(root, r, recs, now); err != nil {
		return nil, err
	}
	sb, err := pairing.Bundle(admin, root.PublicKey, node, recs, caHint, hubCAPEM)
	if err != nil {
		return nil, err
	}
	return proto.Marshal(sb)
}

// carries reports whether sr is the record evaluation picked for h, signed by
// a valid admin.
func carries(r *roster.Roster, signers signerKeys, sr *thalmeshv1.SignedRecord, h roster.NodeView) bool {
	var n thalmeshv1.NodeRecord
	id, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId())
	return ok && sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_NODE && r.IsAdmin(id) &&
		proto.Unmarshal(sr.GetRecord(), &n) == nil && proto.Equal(&n, h.Record) && signers.verifies(sr)
}

// checkBundle evaluates the bundle's records alone, as the device will: it
// must see the scope and the hubs this directory's roster has.
func checkBundle(root roster.RootKey, want *roster.Roster, recs []*thalmeshv1.SignedRecord, now int64) error {
	got, _ := roster.Load(root, recs, now)
	same := proto.Equal(got.ScopeRecord(), want.ScopeRecord()) &&
		slices.EqualFunc(got.Hubs(), want.Hubs(), func(a, b roster.NodeView) bool { return proto.Equal(a.Record, b.Record) })
	if !same {
		return errors.New("the bundle would show the device another scope record or other hubs than this roster has (see roster show)")
	}
	return nil
}
