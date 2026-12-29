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
// no default (contracts 1.4).
type decision struct {
	keepFlag, dropFlag, keepAllFlag, dropAllFlag string
	keep, drop                                   []string
	keepAll, dropAll                             bool
}

func nodeDecision(f revokeFlags) decision {
	return decision{"keep-node", "drop-node", "keep-all-nodes", "drop-all-nodes", f.keepNode, f.dropNode, f.keepAllNodes, f.dropAllNodes}
}

func revocationDecision(f revokeFlags) decision {
	return decision{"keep-revocation", "drop-revocation", "keep-all-revocations", "drop-all-revocations",
		f.keepRev, f.dropRev, f.keepAllRevs, f.dropAllRevs}
}

func adminDecision(f revokeFlags) decision {
	return decision{"keep", "drop", "keep-all", "drop-all", f.keep, f.drop, f.keepAll, f.dropAll}
}

// split returns the kept and the dropped ids of all, refusing an id that is
// not listed, one both kept and dropped, and any id left undecided.
func (d decision) split(all []string, what string) (kept, dropped []string, err error) {
	if d.keepAll && d.dropAll {
		return nil, nil, fmt.Errorf("give --%s or --%s, not both", d.keepAllFlag, d.dropAllFlag)
	}
	if err := refuseUnlisted(d.keepFlag, d.keep, all); err != nil {
		return nil, nil, err
	}
	if err := refuseUnlisted(d.dropFlag, d.drop, all); err != nil {
		return nil, nil, err
	}
	var undecided []string
	for _, id := range all {
		k := d.keepAll || slices.Contains(d.keep, id)
		x := d.dropAll || slices.Contains(d.drop, id)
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
		all := "--" + d.dropAllFlag
		if d.keepAllFlag != "" {
			all = "--" + d.keepAllFlag + " / " + all
		}
		return nil, nil, fmt.Errorf("the revoked admin %s; say for each --%s <id> or --%s <id> (or %s): %s",
			what, d.keepFlag, d.dropFlag, all, listed(undecided))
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
// signer.
func decideNodes(p *planner, nodes []*thalmeshv1.SignedRecord) ([]write, error) {
	d := nodeDecision(p.f)
	byID := map[string]*thalmeshv1.NodeRecord{}
	var ids []string
	for _, sr := range nodes {
		var n thalmeshv1.NodeRecord
		if proto.Unmarshal(sr.GetRecord(), &n) != nil {
			continue
		}
		if _, seen := byID[n.GetNodeId()]; !seen { // copies of one record: all are the node's current one
			ids = append(ids, n.GetNodeId())
			byID[n.GetNodeId()] = &n
		}
	}
	if len(ids) == 0 { // nothing to decide (also on a rerun); named ids are still refused
		return nil, d.refuseNamed("the revoked admin enrolled no node (left)")
	}
	slices.Sort(ids)
	kept, dropped, err := d.split(ids, "enrolled these nodes")
	if err != nil {
		return nil, err
	}
	p.keptNodes, p.droppedNodes = kept, dropped
	if len(kept) == 0 {
		return nil, nil
	}
	k, err := p.resign()
	if err != nil {
		return nil, err
	}
	var out []write
	for _, id := range kept {
		rs, err := roster.Sign(k, thalmeshv1.RecordType_RECORD_TYPE_NODE, byID[id])
		if err != nil {
			return nil, err
		}
		out = append(out, write{rosterdir.NodeKey(id), rs})
	}
	return out, nil
}

// decideNodeRevocations re-issues, with the re-signing admin, the revoked
// admin's revocations of non-admin keys that the operator keeps (they stop
// counting with their signer); dropped ones lapse. A compromised admin's
// revocations of honest nodes must not become permanent under an honest
// signer. Ids are the revoked key ids.
func decideNodeRevocations(p *planner, revs []*thalmeshv1.RevocationRecord) ([]write, error) {
	d := revocationDecision(p.f)
	ids, byID := byTarget(revs)
	if len(ids) == 0 {
		return nil, d.refuseNamed("the revoked admin revoked no node key")
	}
	fmt.Fprintf(p.e.stdout, "node keys the revoked admin revoked:\n%s", describeRevocations(ids, byID))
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
		w, err := reissue(byID[id], k)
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
// never by a storage key: a dropped one the root already revoked cannot
// lapse, which is refused, saying what is stored; a kept one is reported
// and not written again.
func decideAdmins(p *planner, revs []*thalmeshv1.RevocationRecord) ([]write, error) {
	d := adminDecision(p.f)
	ids, byID := byTarget(revs)
	if len(ids) == 0 { // nothing to decide (also on a rerun); named ids are still refused
		return nil, d.refuseNamed("the revoked admin revoked no admin")
	}
	kept, dropped, err := d.split(ids, "revoked these admins")
	if err != nil {
		return nil, err
	}
	for _, id := range dropped {
		if p.rootRevoked(id) {
			return nil, fmt.Errorf("--drop %s: the root already revoked %s (a counting root revocation is stored, for instance from an earlier --keep run); it is permanent and --drop cannot undo it", id, id)
		}
	}
	var out []write
	for _, id := range kept {
		if p.rootRevoked(id) {
			fmt.Fprintf(p.e.stdout, "note: %s is already revoked by the root; nothing to re-issue\n", id)
			continue
		}
		w, err := reissue(byID[id], p.signer)
		if err != nil {
			return nil, err
		}
		out = append(out, w)
	}
	return out, nil
}

// byTarget indexes revocations by revoked key id hex, sorted.
func byTarget(revs []*thalmeshv1.RevocationRecord) ([]string, map[string]*thalmeshv1.RevocationRecord) {
	byID := map[string]*thalmeshv1.RevocationRecord{}
	var ids []string
	for _, rv := range revs {
		id := fmt.Sprintf("%x", rv.GetKeyId())
		if _, seen := byID[id]; !seen {
			ids = append(ids, id)
		}
		byID[id] = rv
	}
	slices.Sort(ids)
	return ids, byID
}

func describeRevocations(ids []string, byID map[string]*thalmeshv1.RevocationRecord) string {
	s := ""
	for _, id := range ids {
		s += fmt.Sprintf("  %s node %q\n", id, byID[id].GetNodeId())
	}
	return s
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
