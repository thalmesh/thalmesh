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

// lostNode is a node the revoked admin both enrolled and revoked. It is
// already invalid, so it is not offered for --keep-node; reviving it on a
// revocation signed by the key being revoked would trust that key's
// judgement again, so the operator pairs it again instead.
type lostNode struct {
	node string
	key  idkey.KeyID
}

// withoutRevocations is the roster as it would be with the admin revoked and
// every revocation the admin signed gone: what --drop-all-revocations
// leaves, before any re-signing. It uses the planner's own evaluation.
func (p *planner) withoutRevocations() (*roster.Roster, error) {
	var kept rosterdir.Snapshot
	for i, sr := range p.snap.Records {
		if s, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId()); ok && s == p.id &&
			sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_REVOCATION {
			continue
		}
		kept.Keys = append(kept.Keys, p.snap.Keys[i])
		kept.Records = append(kept.Records, sr)
	}
	own, err := revocation(p.f, p.signer, &thalmeshv1.RevocationRecord{KeyId: p.id[:]}, p.now)
	if err != nil {
		return nil, err
	}
	w := write{rosterdir.RevokedKey(p.id, p.signer.PublicKey().KeyID(), own.GetRecord()), own}
	return evaluate(p.root, kept, []write{w}, p.now), nil
}

// findLostNodes lists, sorted by node id and key, the nodes that have no
// valid record, whose key id the admin both enrolled and revoked, and that
// stay invalid when the admin's revocations no longer count (afterDrop): a
// node that dropping them restores is not lost.
func findLostNodes(r, afterDrop *roster.Roster, snap rosterdir.Snapshot, admin idkey.KeyID, nodeRevs []*thalmeshv1.RevocationRecord) []lostNode {
	revoked := map[idkey.KeyID]bool{}
	for _, rv := range nodeRevs {
		if t, ok := idkey.KeyIDFromBytes(rv.GetKeyId()); ok {
			revoked[t] = true
		}
	}
	var out []lostNode
	for _, sr := range snap.Records {
		if s, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId()); !ok || s != admin ||
			sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_NODE {
			continue
		}
		var n thalmeshv1.NodeRecord
		if proto.Unmarshal(sr.GetRecord(), &n) != nil {
			continue
		}
		k, ok := idkey.KeyIDFromBytes(n.GetKeyId())
		if _, valid := r.Node(n.GetNodeId()); valid || !ok || !revoked[k] {
			continue
		}
		if _, restored := afterDrop.Node(n.GetNodeId()); restored {
			continue
		}
		l := lostNode{n.GetNodeId(), k}
		if !slices.Contains(out, l) {
			out = append(out, l)
		}
	}
	slices.SortFunc(out, func(a, b lostNode) int {
		if a.node != b.node {
			return strings.Compare(a.node, b.node)
		}
		return strings.Compare(a.key.String(), b.key.String())
	})
	return out
}

// reportLostNodes prints the lost nodes in their own section and refuses
// --keep-node naming one; they are not an operator decision.
func (p *planner) reportLostNodes(lost []lostNode) error {
	for _, l := range lost {
		if slices.ContainsFunc(p.f.keepNode, func(id string) bool { return contentName(id) == l.node }) {
			return fmt.Errorf("--keep-node %s: %s is not restorable here (enrolled and revoked by %s); pair it again with a new key after this revocation",
				l.node, l.node, p.id)
		}
	}
	for _, l := range lost {
		fmt.Fprintf(p.e.stdout, "lost, not restorable here: %s (key %s), enrolled and revoked by %s; pair it again with a new key after this revocation\n",
			l.node, l.key, p.id)
	}
	return nil
}
