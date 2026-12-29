package main

import (
	"fmt"
	"slices"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// write is one record to put, in order.
type write struct {
	key string
	rec *thalmeshv1.SignedRecord
}

// evaluate loads the roster with the writes laid over the snapshot, without
// writing anything (contracts 1.4: the tool evaluates before it writes).
func evaluate(root roster.RootKey, snap rosterdir.Snapshot, writes []write, now int64) *roster.Roster {
	byKey := map[string]*thalmeshv1.SignedRecord{}
	for i, k := range snap.Keys {
		byKey[k] = snap.Records[i]
	}
	for _, w := range writes {
		byKey[w.key] = w.rec
	}
	all := make([]*thalmeshv1.SignedRecord, 0, len(byKey))
	for _, sr := range byKey {
		all = append(all, sr)
	}
	r, _ := roster.Load(root, all, now)
	return r
}

// adminKeyIDs lists the admin key ids the snapshot has records for.
func adminKeyIDs(snap rosterdir.Snapshot) []idkey.KeyID {
	var out []idkey.KeyID
	for _, sr := range snap.Records {
		if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_ADMIN {
			continue
		}
		if id, ok := adminRecordKey(sr); ok && !slices.Contains(out, id) {
			out = append(out, id)
		}
	}
	return out
}

func adminRecordKey(sr *thalmeshv1.SignedRecord) (idkey.KeyID, bool) {
	var a thalmeshv1.AdminRecord
	if err := proto.Unmarshal(sr.GetRecord(), &a); err != nil {
		return idkey.KeyID{}, false
	}
	return idkey.KeyIDFromBytes(a.GetKeyId())
}

// change is what differs between two rosters: admins and nodes that become
// valid (revived) and those that stop being valid (lost). A node counts by
// node id and key: a re-enrolled node's new key is not a revival of its old
// one.
type change struct {
	revived, lost []string
}

func diff(before, after *roster.Roster, admins []idkey.KeyID) change {
	var c change
	for _, id := range admins {
		switch {
		case after.IsAdmin(id) && !before.IsAdmin(id):
			c.revived = append(c.revived, id.String())
		case before.IsAdmin(id) && !after.IsAdmin(id):
			c.lost = append(c.lost, id.String())
		}
	}
	for _, n := range after.Nodes() {
		if old, ok := before.Node(n.Record.GetNodeId()); !ok || old.KeyID != n.KeyID {
			c.revived = append(c.revived, n.Record.GetNodeId())
		}
	}
	for _, n := range before.Nodes() {
		if now, ok := after.Node(n.Record.GetNodeId()); !ok || now.KeyID != n.KeyID {
			c.lost = append(c.lost, n.Record.GetNodeId())
		}
	}
	return c
}

func listed(ids []string) string { return strings.Join(ids, ", ") }

func refuseUnlisted(flag string, given, allowed []string) error {
	for _, g := range given {
		if !slices.Contains(allowed, g) {
			return fmt.Errorf("--%s %s: not one of the listed ids (%s)", flag, g, listed(allowed))
		}
	}
	return nil
}
