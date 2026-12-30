package main

import (
	"errors"
	"fmt"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

type revokeFlags struct {
	dir, scope, rootPub, signerKey, node, admin, reason, resignKey string
	pullFlags
	keep, drop, keepNode, dropNode, keepRev, dropRev, allowRevive multi
	keepAll, dropAll, keepAllNodes, dropAllNodes                  bool
	keepAllRevs, dropAllRevs                                      bool
	keepClaim, dropClaim                                          multi
	dropAllClaims                                                 bool
}

var reasons = map[string]thalmeshv1.RevocationReason{
	"lost":        thalmeshv1.RevocationReason_REVOCATION_REASON_LOST,
	"retired":     thalmeshv1.RevocationReason_REVOCATION_REASON_RETIRED,
	"compromised": thalmeshv1.RevocationReason_REVOCATION_REASON_COMPROMISED,
}

// rosterRevoke revokes a node's identity key or an admin key for good
// (contracts 1.4, 1.8). For a node it also removes node.<id> and
// epoch.<id>; for an admin see revokeAdmin.
func rosterRevoke(e env, args []string) error {
	var f revokeFlags
	fs := newFlags("roster revoke")
	for name, p := range map[string]*string{"dir": &f.dir, "scope": &f.scope, "root-pub": &f.rootPub,
		"signer-key": &f.signerKey, "node": &f.node, "admin": &f.admin, "resign-key": &f.resignKey} {
		fs.StringVar(p, name, "", name)
	}
	f.pullFlags.register(fs)
	fs.StringVar(&f.reason, "reason", "compromised", "lost, retired or compromised")
	fs.Var(&f.keep, "keep", "admin key id whose revocation by the revoked admin the root re-issues (repeatable)")
	fs.Var(&f.drop, "drop", "admin key id whose revocation by the revoked admin lapses (repeatable)")
	fs.BoolVar(&f.keepAll, "keep-all", false, "--keep for every such revocation")
	fs.BoolVar(&f.dropAll, "drop-all", false, "--drop for every such revocation")
	fs.Var(&f.keepNode, "keep-node", "node id the revoked admin enrolled that stays (re-signed with --resign-key; repeatable)")
	fs.Var(&f.dropNode, "drop-node", "node id the revoked admin enrolled that lapses (repeatable)")
	fs.BoolVar(&f.keepAllNodes, "keep-all-nodes", false, "--keep-node for every node the revoked admin enrolled. Careful: it also keeps what the revoked admin added after you saw the list; name each one instead")
	fs.BoolVar(&f.dropAllNodes, "drop-all-nodes", false, "--drop-node for every node the revoked admin enrolled")
	fs.Var(&f.keepRev, "keep-revocation", "key id of a node key the revoked admin revoked whose revocation stays (re-issued with --resign-key; repeatable)")
	fs.Var(&f.dropRev, "drop-revocation", "key id of a node key the revoked admin revoked whose revocation lapses (repeatable)")
	fs.BoolVar(&f.keepAllRevs, "keep-all-revocations", false, "--keep-revocation for every node key the revoked admin revoked. Careful: it also keeps what the revoked admin added after you saw the list; name each one instead")
	fs.BoolVar(&f.dropAllRevs, "drop-all-revocations", false, "--drop-revocation for every node key the revoked admin revoked")
	fs.Var(&f.keepClaim, "keep-claim", "a scheduler claim by the revoked admin that stays, as listed: HOST=ROLE@EPOCH (re-signed with --resign-key; repeatable)")
	fs.Var(&f.dropClaim, "drop-claim", "a scheduler claim by the revoked admin that lapses, as listed: HOST=ROLE@EPOCH (repeatable)")
	fs.BoolVar(&f.dropAllClaims, "drop-all-claims", false, "--drop-claim for every such claim")
	fs.Var(&f.allowRevive, "allow-revive", "admin key id or node id this revocation may make valid again (repeatable)")
	if err := fs.Parse(args); err != nil {
		return err
	}
	if err := need(map[string]string{"dir": f.dir, "scope": f.scope, "root-pub": f.rootPub, "signer-key": f.signerKey}); err != nil {
		return err
	}
	if (f.node == "") == (f.admin == "") {
		return errors.New("give exactly one of --node and --admin")
	}
	if f.node != "" && f.decides() {
		return errors.New("--keep/--drop/--keep-node/--drop-node/--keep-revocation/--drop-revocation/--keep-claim/--drop-claim/--allow-revive apply to --admin only")
	}
	if _, ok := reasons[f.reason]; !ok {
		return fmt.Errorf("bad --reason %q", f.reason)
	}
	root, err := rootKey(f.scope, f.rootPub)
	if err != nil {
		return err
	}
	signer, err := idkey.LoadIdentityKey(f.signerKey)
	if err != nil {
		return err
	}
	d := rosterdir.Dir{Path: f.dir}
	r, _, snap, err := d.Load(root, e.now().UnixMilli())
	if err != nil {
		return err
	}
	if !r.IsAdmin(signer.PublicKey().KeyID()) && signer.PublicKey().KeyID() != root.PublicKey.KeyID() {
		return errors.New("--signer-key is neither a valid admin nor the scope root")
	}
	if f.node != "" {
		return revokeNode(e, f, root, r, snap, d, signer)
	}
	if err := pullBeforePlanning(e, "revoking an admin", f.pullFlags, root, d); err != nil {
		return err
	}
	if err := revokeAdmin(e, f, root, d, signer); err != nil {
		return err
	}
	if f.offline {
		fmt.Fprintln(e.stdout, "WARNING: planned with --offline-i-know: check every hub's roster once they are reachable")
	}
	return nil
}

// decides reports whether any admin-only decision flag is set.
func (f revokeFlags) decides() bool {
	n := len(f.keep) + len(f.drop) + len(f.keepNode) + len(f.dropNode) + len(f.keepRev) + len(f.dropRev) + len(f.keepClaim) + len(f.dropClaim) + len(f.allowRevive)
	return n > 0 || f.keepAll || f.dropAll || f.keepAllNodes || f.dropAllNodes || f.keepAllRevs || f.dropAllRevs ||
		f.dropAllClaims
}

func revocation(f revokeFlags, signer idkey.Signer, rv *thalmeshv1.RevocationRecord, at int64) (*thalmeshv1.SignedRecord, error) {
	rv.Scope, rv.Reason, rv.RevokedAtUnixMs = f.scope, reasons[f.reason], at
	return roster.Sign(signer, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, rv)
}

// revokeNode takes a node out for good: it revokes the key of its current
// record and of every other enrolment that would count without that one, for
// instance by another admin whose key nobody revoked.
func revokeNode(e env, f revokeFlags, root roster.RootKey, r *roster.Roster, snap rosterdir.Snapshot, d rosterdir.Dir, signer idkey.Signer) error {
	n, ok := r.Node(f.node)
	if !ok {
		return fmt.Errorf("no valid node %q", f.node)
	}
	writes, keys, err := planNodeRevocations(f, root, n, snap, signer, e.now().UnixMilli())
	if err != nil {
		return err
	}
	for _, w := range writes {
		if err := d.Put(w.key, w.rec); err != nil {
			return err
		}
	}
	if err := d.Delete(rosterdir.NodeKey(f.node)); err != nil {
		return err
	}
	if err := d.DeletePrefix(rosterdir.EpochPrefix(f.node)); err != nil {
		return err
	}
	for _, k := range keys {
		fmt.Fprintf(e.stdout, "revoked node %s key %s\n", f.node, k)
	}
	return nil
}

// planNodeRevocations evaluates each step without the node's current record,
// which the caller deletes: a revocation counts only when its mailbox and NATS
// user match a stored record of the key (V4), so an older record of the same
// key with other values needs a revocation of its own.
func planNodeRevocations(f revokeFlags, root roster.RootKey, n roster.NodeView, snap rosterdir.Snapshot, signer idkey.Signer, now int64) ([]write, []idkey.KeyID, error) {
	var rest rosterdir.Snapshot
	for i, k := range snap.Keys {
		if k != rosterdir.NodeKey(f.node) {
			rest.Keys, rest.Records = append(rest.Keys, k), append(rest.Records, snap.Records[i])
		}
	}
	var writes []write
	var keys []idkey.KeyID
	for ok := true; ok; n, ok = evaluate(root, rest, writes, now).Node(f.node) {
		sr, err := revocation(f, signer, &thalmeshv1.RevocationRecord{
			KeyId: n.KeyID[:], NodeId: f.node, NatsUser: n.Record.GetNatsUser(), Mailbox: n.Record.GetMailbox(),
		}, now)
		if err != nil {
			return nil, nil, err
		}
		w := write{rosterdir.RevokedKey(n.KeyID, signer.PublicKey().KeyID(), sr.GetRecord()), sr}
		if slices.ContainsFunc(writes, func(x write) bool { return x.key == w.key }) {
			return nil, nil, fmt.Errorf("node %s would stay valid on key %s after its revocation (see roster show)", f.node, n.KeyID)
		}
		writes = append(writes, w)
		if !slices.Contains(keys, n.KeyID) {
			keys = append(keys, n.KeyID)
		}
	}
	if _, ok := evaluate(root, snap, writes, now).Node(f.node); ok { // what hubs hold: they delete nothing
		return nil, nil, fmt.Errorf("node %s would stay valid on the hubs after its revocation (see roster show)", f.node)
	}
	return writes, keys, nil
}
