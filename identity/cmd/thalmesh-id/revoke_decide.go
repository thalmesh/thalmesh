package main

import (
	"fmt"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// decision is the operator's keep/drop answer for a list of ids; there is
// no default, and no flag that keeps all (contracts 1.4, contentID).
type decision struct {
	keepFlag, dropFlag, dropAllFlag string
	keep, drop                      []string
	dropAll                         bool
}

func nodeDecision(f revokeFlags) decision {
	return decision{"keep-node", "drop-node", "drop-all-nodes", f.keepNode, f.dropNode, f.dropAllNodes}
}

func revocationDecision(f revokeFlags) decision {
	return decision{"keep-revocation", "drop-revocation", "drop-all-revocations", f.keepRev, f.dropRev, f.dropAllRevs}
}

func adminDecision(f revokeFlags) decision {
	return decision{"keep", "drop", "drop-all", f.keep, f.drop, f.dropAll}
}

// split returns the kept and the dropped ids of all, refusing an id that is
// not listed, one both kept and dropped, and any id left undecided. The
// drop-all flag drops what is not kept: an admin that goes on signing while
// it is being revoked cannot hold the run up with records nobody named.
func (d decision) split(all []string, what string) (kept, dropped []string, err error) {
	if err := refuseUnlisted(d.keepFlag, d.keep, all); err != nil {
		return nil, nil, err
	}
	if err := refuseUnlisted(d.dropFlag, d.drop, all); err != nil {
		return nil, nil, err
	}
	var undecided []string
	for _, id := range all {
		k := slices.Contains(d.keep, id)
		x := slices.Contains(d.drop, id) || d.dropAll && !k
		switch {
		case k && x:
			return nil, nil, fmt.Errorf("%s is both kept and dropped", id)
		case k:
			kept = append(kept, id)
		case x:
			dropped = append(dropped, id)
		default:
			undecided = append(undecided, id)
		}
	}
	if len(undecided) > 0 {
		return nil, nil, fmt.Errorf("the revoked admin %s; say for each --%s <id> or --%s <id> (or --%s): %s",
			what, d.keepFlag, d.dropFlag, d.dropAllFlag, listed(undecided))
	}
	return kept, dropped, nil
}

// refuseNamed refuses explicit ids when there is nothing to decide.
func (d decision) refuseNamed(why string) error {
	if len(d.keep)+len(d.drop) > 0 {
		return fmt.Errorf("--%s/--%s name ids, but %s", d.keepFlag, d.dropFlag, why)
	}
	return nil
}

// decideNodes re-signs, with the re-signing admin, the node records the
// revoked admin signed that the operator keeps; dropped ones lapse. A
// compromised admin's rogue enrolments must not be laundered by an honest
// signer. Ids name the record, not only the node (contentID).
func decideNodes(p *planner, nodes []*thalmeshv1.SignedRecord) ([]write, error) {
	d := nodeDecision(p.f)
	ids, byID, err := nodesByContent(nodes)
	if err != nil {
		return nil, err
	}
	if len(ids) == 0 { // nothing to decide (also on a rerun); named ids are still refused
		return nil, d.refuseNamed("the revoked admin enrolled no node (left)")
	}
	fmt.Fprintf(p.e.stdout, "nodes the revoked admin enrolled:\n%s", describeNodes(ids, byID))
	kept, dropped, err := d.split(ids, "enrolled these nodes")
	if err != nil {
		return nil, err
	}
	for _, id := range dropped {
		p.droppedNodes = append(p.droppedNodes, byID[id].GetNodeId())
	}
	if len(kept) == 0 {
		return nil, nil
	}
	k, err := p.resign()
	if err != nil {
		return nil, err
	}
	var out []write
	for _, id := range kept {
		if err := onlyKnownFields(d.keepFlag, id, byID[id]); err != nil {
			return nil, err
		}
		rs, err := roster.Sign(k, thalmeshv1.RecordType_RECORD_TYPE_NODE, byID[id])
		if err != nil {
			return nil, err
		}
		p.keptNodes = append(p.keptNodes, byID[id].GetNodeId())
		out = append(out, write{rosterdir.NodeKey(byID[id].GetNodeId()), rs})
	}
	return out, nil
}

// decideNodeRevocations re-issues, with the re-signing admin, the revoked
// admin's revocations of non-admin keys that the operator keeps (they stop
// counting with their signer); dropped ones lapse. A compromised admin's
// revocations of honest nodes must not become permanent under an honest
// signer. Ids name the revocation, not only the revoked key (contentID): the
// honest signer vouches for the node, NATS user and mailbox it names too.
func decideNodeRevocations(p *planner, revs []*thalmeshv1.RevocationRecord) ([]write, error) {
	d := revocationDecision(p.f)
	ids, byID, err := revocationsByContent(revs)
	if err != nil {
		return nil, err
	}
	if len(ids) == 0 {
		return nil, d.refuseNamed("the revoked admin revoked no node key")
	}
	fmt.Fprintf(p.e.stdout, "node keys the revoked admin revoked:\n%s", describeRevocations(ids, byID, keyOwners(p.snap.Records)))
	kept, _, err := d.split(ids, "revoked these node keys")
	if err != nil || len(kept) == 0 {
		return nil, err
	}
	k, err := p.resign()
	if err != nil {
		return nil, err
	}
	var out []write
	for _, id := range kept {
		w, err := p.keepRevocation(d.keepFlag, id, byID[id], k)
		if err != nil {
			return nil, err
		}
		out = append(out, w)
	}
	return out, nil
}

// decideAdmins handles the revoked admin's revocations of admin keys when
// the root revokes it (they stop counting, V1 rule 2): kept ones are
// re-issued by the root, dropped ones lapse. Whether the root already
// revoked a key is decided by evaluation (a counting root revocation),
// never by a storage key: such a key stays revoked whatever is said here,
// which is reported, and nothing is written for it. Ids name the revocation (contentID).
func decideAdmins(p *planner, revs []*thalmeshv1.RevocationRecord) ([]write, error) {
	d := adminDecision(p.f)
	ids, byID, err := revocationsByContent(revs)
	if err != nil {
		return nil, err
	}
	if len(ids) == 0 { // nothing to decide (also on a rerun); named ids are still refused
		return nil, d.refuseNamed("the revoked admin revoked no admin")
	}
	fmt.Fprintf(p.e.stdout, "admin keys the revoked admin revoked:\n%s", describeRevocations(ids, byID, keyOwners(p.snap.Records)))
	kept, dropped, err := d.split(ids, "revoked these admins")
	if err != nil {
		return nil, err
	}
	noted := map[string]bool{} // one look and one note per key, however many revocations of it there are
	for _, id := range dropped {
		key := contentName(id)
		if noted[key] {
			continue
		}
		noted[key] = true
		if p.rootRevoked(key) {
			fmt.Fprintf(p.e.stdout, "note: %s stays revoked: the root already revoked it (for instance in an earlier --keep run), which is permanent\n", key)
		}
	}
	var out []write
	for _, id := range kept {
		if key := contentName(id); p.rootRevoked(key) {
			fmt.Fprintf(p.e.stdout, "note: %s is already revoked by the root; nothing to re-issue\n", key)
			continue
		}
		w, err := p.keepRevocation(d.keepFlag, id, byID[id], p.signer)
		if err != nil {
			return nil, err
		}
		out = append(out, w)
	}
	return out, nil
}

// rootRevoked reports whether the snapshot holds a counting root revocation
// of id: with every other revocation of id left out, id is still revoked.
func (p *planner) rootRevoked(idHex string) bool {
	id, err := idkey.ParseKeyID(idHex)
	if err != nil {
		return false
	}
	rootID := p.root.PublicKey.KeyID()
	var recs []*thalmeshv1.SignedRecord
	for _, sr := range p.snap.Records {
		if sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_REVOCATION && revokes(sr, id) {
			if s, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId()); !ok || s != rootID {
				continue
			}
		}
		recs = append(recs, sr)
	}
	r, _ := roster.Load(p.root, recs, p.now)
	return r.IsRevoked(id)
}

func revokes(sr *thalmeshv1.SignedRecord, id idkey.KeyID) bool {
	var rv thalmeshv1.RevocationRecord
	if proto.Unmarshal(sr.GetRecord(), &rv) != nil {
		return false
	}
	t, ok := idkey.KeyIDFromBytes(rv.GetKeyId())
	return ok && t == id
}
