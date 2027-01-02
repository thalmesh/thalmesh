package main

import (
	"fmt"
	"slices"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

func rosterCommand(e env, sub string, args []string) error {
	switch sub {
	case "init":
		return rosterInit(e, args)
	case "add-admin":
		return rosterAddAdmin(e, args)
	case "set-hubs":
		return rosterSetHubs(e, args)
	case "revoke":
		return rosterRevoke(e, args)
	case "claim":
		return rosterClaim(e, args)
	case "show":
		return rosterShow(e, args)
	}
	return usageError()
}

// rootSigned holds the flags of commands signed by the scope root.
type rootSigned struct {
	dir, scope, rootKey, adminPub, label, natsUser string
	hubs                                           multi
}

func parseRootSigned(name string, args []string, wantAdmin bool) (rootSigned, *idkey.PrivateKey, error) {
	var f rootSigned
	fs := newFlags(name)
	fs.StringVar(&f.dir, "dir", "", "roster directory")
	fs.StringVar(&f.scope, "scope", "", "scope id")
	fs.StringVar(&f.rootKey, "root-key", "", "scope root key file")
	fs.StringVar(&f.adminPub, "admin-pub", "", "admin public key, hex SEC1")
	fs.StringVar(&f.label, "label", "approver", "admin key label")
	fs.StringVar(&f.natsUser, "nats-user", "", "the admin's NATS user (a user nkey, U...), for reaching the hub API")
	fs.Var(&f.hubs, "hub", "hub node id, in preference order (repeatable)")
	if err := fs.Parse(args); err != nil {
		return f, nil, err
	}
	req := map[string]string{"dir": f.dir, "scope": f.scope, "root-key": f.rootKey}
	if wantAdmin {
		req["admin-pub"] = f.adminPub
		req["nats-user"] = f.natsUser // an admin without one cannot reach the hub API
	}
	if err := need(req); err != nil {
		return f, nil, err
	}
	if !roster.ValidScope(f.scope) {
		return f, nil, fmt.Errorf("bad --scope %q", f.scope)
	}
	root, err := idkey.LoadIdentityKey(f.rootKey)
	return f, root, err
}

// rosterInit writes version 1 of the scope record and the first admin.
func rosterInit(e env, args []string) error {
	f, root, err := parseRootSigned("roster init", args, true)
	if err != nil {
		return err
	}
	d := rosterdir.Dir{Path: f.dir}
	snap, err := d.Snapshot()
	if err != nil {
		return err
	}
	if k, ok := holdsScope(snap); ok {
		return fmt.Errorf("the directory already holds a scope record (%s): init would reset the scope to version 1; use set-hubs and add-admin", k)
	}
	scope, err := scopeWrite(f, root, 1)
	if err != nil {
		return err
	}
	// The scope and the first admin are checked together before either is
	// written.
	return putAdmin(e, f, root, scope)
}

// holdsScope finds a scope record in the directory: any record of type
// SCOPE whatever its key, or a scope or scope.* file, also one that does
// not parse.
func holdsScope(snap rosterdir.Snapshot) (string, bool) {
	for i, sr := range snap.Records {
		if sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_SCOPE {
			return snap.Keys[i], true
		}
	}
	for _, k := range append(append([]string{}, snap.Keys...), snap.Unreadable...) {
		if k == rosterdir.ScopeKey() || strings.HasPrefix(k, rosterdir.ScopeKey()+".") {
			return k, true
		}
	}
	return "", false
}

// mustRead refuses to decide around a scope or revocation file that is broken:
// one that does not parse, is no record (an empty file is one), or a scope
// record the root did not sign. What is left would give an older scope version,
// or a revoked key as valid. Revoking a node does not ask, so that stays
// possible. A revocation the rules ignore on purpose is not broken.
func mustRead(snap rosterdir.Snapshot, rejected []roster.Rejected) error {
	broken := slices.Clone(snap.Unreadable)
	for _, r := range rejected {
		if r.Rule == "R1" || r.Rule == "S1" {
			broken = append(broken, snap.Keys[r.Index])
		}
	}
	for _, k := range broken {
		if k == rosterdir.ScopeKey() || strings.HasPrefix(k, rosterdir.ScopeKey()+".") || strings.HasPrefix(k, "revoked.") {
			return fmt.Errorf("the roster file %s is broken: restore it first", k)
		}
	}
	return nil
}

func rosterAddAdmin(e env, args []string) error {
	f, root, err := parseRootSigned("roster add-admin", args, true)
	if err != nil {
		return err
	}
	return putAdmin(e, f, root)
}

// rosterSetHubs writes the next scope record version with new hubs.
func rosterSetHubs(e env, args []string) error {
	f, root, err := parseRootSigned("roster set-hubs", args, false)
	if err != nil {
		return err
	}
	d := rosterdir.Dir{Path: f.dir}
	r, rejected, snap, err := d.Load(roster.RootKey{Scope: f.scope, PublicKey: root.PublicKey()}, e.now().UnixMilli())
	if err != nil {
		return err
	}
	if err := mustRead(snap, rejected); err != nil {
		return err
	}
	version := r.ScopeRecord().GetVersion() + 1
	if err := putScope(f, root, version); err != nil {
		return err
	}
	fmt.Fprintf(e.stdout, "scope %s version %d hubs %v\n", f.scope, version, []string(f.hubs))
	return nil
}

func putScope(f rootSigned, root *idkey.PrivateKey, version uint64) error {
	w, err := scopeWrite(f, root, version)
	if err != nil {
		return err
	}
	return rosterdir.Dir{Path: f.dir}.Put(w.key, w.rec)
}

func scopeWrite(f rootSigned, root *idkey.PrivateKey, version uint64) (write, error) {
	for _, h := range f.hubs {
		if !roster.ValidNodeID(h) {
			return write{}, fmt.Errorf("bad --hub %q", h)
		}
	}
	sr, err := roster.Sign(root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
		Scope: f.scope, RootPublicKey: root.PublicKey().Bytes(), Hubs: f.hubs, Version: version,
	})
	return write{rosterdir.ScopeKey(), sr}, err
}
