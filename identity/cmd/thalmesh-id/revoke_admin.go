package main

import (
	"errors"
	"fmt"
	"io"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// signedByTarget is what the admin about to be revoked signed.
type signedByTarget struct {
	nodes     []*thalmeshv1.SignedRecord     // node records
	nodeRevs  []*thalmeshv1.RevocationRecord // revocations of non-admin keys
	adminRevs []*thalmeshv1.RevocationRecord // revocations of admin keys
}

// planner carries one admin revocation's inputs through planning.
type planner struct {
	e        env
	f        revokeFlags
	root     roster.RootKey
	r        *roster.Roster
	snap     rosterdir.Snapshot
	id       idkey.KeyID // the admin being revoked
	signer   idkey.Signer
	byRoot   bool
	now      int64
	resigner idkey.Signer

	keptNodes, droppedNodes   []string // the operator's node decisions
	keptClaims, droppedClaims []string // the operator's claim decisions (host node ids)
	keptRevs                  []keptRevocation
}

// revokeAdmin revokes an admin key (contracts 1.4, the revoke tool). It
// plans everything, evaluates the roster with the plan applied, and only
// then writes, the admin's own revocation last, so a stop in between leaves
// a state the command can run again. For each kind of record the revoked
// admin signed the operator decides, with no default:
//   - its node records: kept (re-signed with --resign-key) or dropped, so a
//     compromised admin's rogue enrolments are not laundered;
//   - its revocations of non-admin keys: kept (re-issued with --resign-key)
//     or dropped, so its revocations of honest nodes do not become permanent
//     under an honest signer;
//   - its scheduler claims that count: kept (re-signed with --resign-key) or
//     dropped, so that no host changes its scheduler unseen;
//   - when the root revokes it, its revocations of other admins, which stop
//     counting: kept (the root re-issues them) or dropped.
//
// With the root as signer any root-signed admin may be the target, revoked
// or not (the recovery path). Any admin or node the plan would make valid
// that was not is listed and the run refuses unless --allow-revive names it.
func revokeAdmin(e env, f revokeFlags, root roster.RootKey, d rosterdir.Dir, signer idkey.Signer) error {
	id, err := idkey.ParseKeyID(f.admin)
	if err != nil {
		return fmt.Errorf("--admin: %w", err)
	}
	now := e.now().UnixMilli()
	r, rejected, snap, err := d.Load(root, now)
	if err != nil {
		return err
	}
	if err := mustRead(snap, rejected); err != nil {
		return err
	}
	p := &planner{e: e, f: f, root: root, r: r, snap: snap, id: id, signer: signer, now: now,
		byRoot: signer.PublicKey().KeyID() == root.PublicKey.KeyID()}
	if !r.IsAdmin(id) && !(p.byRoot && r.IsKnownAdmin(id)) {
		return fmt.Errorf("%s is not an admin this signer may revoke", id)
	}
	plan, err := p.plan()
	if err != nil {
		return err
	}
	if err := p.check(plan); err != nil {
		return err
	}
	for _, w := range plan {
		if err := d.Put(w.key, w.rec); err != nil {
			return err
		}
	}
	fmt.Fprintf(e.stdout, "revoked admin %s\n", id)
	return nil
}

// planAdminRevocation plans without notes (tests).
func planAdminRevocation(f revokeFlags, root roster.RootKey, r *roster.Roster, snap rosterdir.Snapshot, id idkey.KeyID,
	signer idkey.Signer, now int64) ([]write, error) {
	p := &planner{e: env{stdout: io.Discard}, f: f, root: root, r: r, snap: snap, id: id, signer: signer, now: now,
		byRoot: signer.PublicKey().KeyID() == root.PublicKey.KeyID()}
	return p.plan()
}

// plan lists the writes: kept node records, re-issued node revocations,
// re-issued kept admin revocations, kept claims, the admin's own revocation last.
func (p *planner) plan() ([]write, error) {
	if !p.byRoot && (len(p.f.keep)+len(p.f.drop) > 0 || p.f.dropAll) {
		return nil, errors.New("--keep/--drop decide revocations only when the root is the signer")
	}
	deps := collectSignedBy(p.r, p.snap, p.id)
	afterDrop, err := p.withoutRevocations()
	if err != nil {
		return nil, err
	}
	if err := p.reportLostNodes(findLostNodes(p.r, afterDrop, p.snap, p.id, deps.nodeRevs)); err != nil {
		return nil, err
	}
	plan, err := decideNodes(p, deps.nodes)
	if err != nil {
		return nil, err
	}
	nw, err := decideNodeRevocations(p, deps.nodeRevs)
	if err != nil {
		return nil, err
	}
	plan = append(plan, nw...)
	if p.byRoot {
		kw, err := decideAdmins(p, deps.adminRevs)
		if err != nil {
			return nil, err
		}
		plan = append(plan, kw...)
	}
	own, err := revocation(p.f, p.signer, &thalmeshv1.RevocationRecord{KeyId: p.id[:]}, p.now)
	if err != nil {
		return nil, err
	}
	last := write{rosterdir.RevokedKey(p.id, p.signer.PublicKey().KeyID(), own.GetRecord()), own}
	cw, err := decideClaims(p, append(slices.Clone(plan), last))
	if err != nil {
		return nil, err
	}
	return append(append(plan, cw...), last), nil
}

// resign loads --resign-key once, when something is kept.
func (p *planner) resign() (idkey.Signer, error) {
	if p.resigner != nil {
		return p.resigner, nil
	}
	if p.f.resignKey == "" {
		return nil, errors.New("--resign-key (another admin) is required to keep what the revoked admin signed")
	}
	k, err := idkey.LoadIdentityKey(p.f.resignKey)
	if err != nil {
		return nil, err
	}
	if k.PublicKey().KeyID() == p.id {
		return nil, errors.New("--resign-key is the admin being revoked")
	}
	p.resigner = k
	return k, nil
}

// collectSignedBy sorts the snapshot's records signed by id. A node record
// is listed only when it is the one evaluation picked for a valid node
// (contracts 1.4): a superseded copy, for instance pulled from a lagging
// hub, must not be re-signed over a re-enrolment, and a newer record that
// does not count must not hide the one that does.
func collectSignedBy(r *roster.Roster, snap rosterdir.Snapshot, id idkey.KeyID) signedByTarget {
	var out signedByTarget
	for _, sr := range snap.Records {
		if s, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId()); !ok || s != id {
			continue
		}
		switch sr.GetType() {
		case thalmeshv1.RecordType_RECORD_TYPE_NODE:
			var n thalmeshv1.NodeRecord
			if proto.Unmarshal(sr.GetRecord(), &n) == nil && isWinner(r, &n) {
				out.nodes = append(out.nodes, sr)
			}
		case thalmeshv1.RecordType_RECORD_TYPE_REVOCATION:
			var rv thalmeshv1.RevocationRecord
			if proto.Unmarshal(sr.GetRecord(), &rv) != nil {
				continue
			}
			if t, ok := idkey.KeyIDFromBytes(rv.GetKeyId()); ok && r.IsKnownAdmin(t) {
				out.adminRevs = append(out.adminRevs, &rv)
			} else {
				out.nodeRevs = append(out.nodeRevs, &rv)
			}
		}
	}
	return out
}

// isWinner reports whether n is the record of its valid node.
func isWinner(r *roster.Roster, n *thalmeshv1.NodeRecord) bool {
	cur, ok := r.Node(n.GetNodeId())
	return ok && proto.Equal(cur.Record, n)
}

func reissue(rv *thalmeshv1.RevocationRecord, k idkey.Signer) (write, error) {
	target, ok := idkey.KeyIDFromBytes(rv.GetKeyId())
	if !ok {
		return write{}, errors.New("a revocation with a malformed key id")
	}
	rs, err := roster.Sign(k, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, rv)
	if err != nil {
		return write{}, err
	}
	return write{rosterdir.RevokedKey(target, k.PublicKey().KeyID(), rs.GetRecord()), rs}, nil
}
