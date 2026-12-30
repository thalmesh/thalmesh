package main

import (
	"fmt"
	"strings"

	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// rosterShow verifies the roster directory and prints what is valid, what
// is revoked and what was rejected, with the rule.
func rosterShow(e env, args []string) error {
	fs := newFlags("roster show")
	dir := fs.String("dir", "", "roster directory")
	scope := fs.String("scope", "", "scope id")
	rootPub := fs.String("root-pub", "", "scope root public key, hex SEC1")
	if err := fs.Parse(args); err != nil {
		return err
	}
	if err := need(map[string]string{"dir": *dir, "scope": *scope, "root-pub": *rootPub}); err != nil {
		return err
	}
	root, err := rootKey(*scope, *rootPub)
	if err != nil {
		return err
	}
	now := e.now().UnixMilli()
	r, rejected, snap, err := rosterdir.Dir{Path: *dir}.Load(root, now)
	if err != nil {
		return err
	}
	w := e.stdout
	fmt.Fprintf(w, "scope %s version %d\n", r.Scope(), r.ScopeRecord().GetVersion())
	for _, h := range r.Hubs() {
		fmt.Fprintf(w, "hub %s %s\n", h.Record.GetNodeId(), strings.Join(h.Record.GetHubLeafUrls(), " "))
	}
	for _, n := range r.Nodes() {
		age := "no epoch key"
		if k, ok := r.CurrentEpochKey(n.Record.GetNodeId()); ok {
			age = fmt.Sprintf("epoch key %s, %d h old", k.EpochKeyID, (now-k.CreatedAtUnixMs)/3_600_000)
		}
		fmt.Fprintf(w, "node %s %s key %s mailbox %s roles %v, %s\n", n.Record.GetNodeId(),
			strings.ToLower(strings.TrimPrefix(n.Record.GetKind().String(), "DEVICE_KIND_")),
			n.KeyID, n.Record.GetMailbox(), n.Record.GetRolesAllowed(), age)
	}
	for _, c := range r.Claims() {
		fmt.Fprintf(w, "claim %s %s\n", c.HostNode, describeClaim(c, true))
	}
	for _, rv := range r.Revocations() {
		fmt.Fprintf(w, "revoked %x, named as node %q, %s\n", rv.GetKeyId(), rv.GetNodeId(), rv.GetReason())
	}
	for _, x := range rejected {
		fmt.Fprintf(w, "rejected %s: rule %s, %s\n", snap.Keys[x.Index], x.Rule, x.Reason)
	}
	for _, k := range snap.Unreadable {
		fmt.Fprintf(w, "unreadable %s\n", k)
	}
	return nil
}
