package main

import (
	"errors"
	"fmt"
	"math"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// highEpoch is an epoch that honest use never reaches: only an admin that
// wants to use up the epochs claims there. The tool does not follow it by
// itself, else it would sign the last epochs with an honest key, and nobody
// could change that claim without revoking the honest admin.
const highEpoch = 1 << 32

type claimFlags struct {
	dir, scope, rootPub, adminKey, host, role string
	none, high                                bool
	pullFlags
}

func parseClaim(args []string) (claimFlags, error) {
	var f claimFlags
	fs := newFlags("roster claim")
	for name, p := range map[string]*string{"dir": &f.dir, "scope": &f.scope, "root-pub": &f.rootPub,
		"admin-key": &f.adminKey, "host": &f.host} {
		fs.StringVar(p, name, "", name)
	}
	fs.StringVar(&f.role, "scheduler", "", "the role whose holder the host takes task orders from")
	fs.BoolVar(&f.none, "no-scheduler", false, "the host takes task orders from nobody")
	fs.BoolVar(&f.high, "high-epoch-i-know", false, "claim also when the host's epoch is higher than honest use reaches")
	f.pullFlags.register(fs)
	if err := fs.Parse(args); err != nil {
		return f, err
	}
	if err := need(map[string]string{"dir": f.dir, "scope": f.scope, "root-pub": f.rootPub,
		"admin-key": f.adminKey, "host": f.host}); err != nil {
		return f, err
	}
	if (f.role == "") != f.none {
		return f, errors.New("give exactly one of --scheduler and --no-scheduler")
	}
	if f.role != "" && !roster.ValidRole(f.role) {
		return f, fmt.Errorf("bad --scheduler %q", f.role)
	}
	return f, nil
}

// rosterClaim writes a SchedulerClaim (contracts 1.4): the one role whose
// holder a host takes task orders from. Its epoch is one above the highest
// that counts for the host, so the hubs' rosters are pulled first: a claim
// planned on an old directory could lose to one it does not know, or conflict
// with it.
func rosterClaim(e env, args []string) error {
	f, err := parseClaim(args)
	if err != nil {
		return err
	}
	root, err := rootKey(f.scope, f.rootPub)
	if err != nil {
		return err
	}
	admin, err := idkey.LoadIdentityKey(f.adminKey)
	if err != nil {
		return err
	}
	d := rosterdir.Dir{Path: f.dir}
	if err := pullBeforePlanning(e, "a claim", f.pullFlags, root, d); err != nil {
		return err
	}
	now := e.now().UnixMilli()
	r, rejected, snap, err := d.Load(root, now)
	if err != nil {
		return err
	}
	if err := mustRead(snap, rejected); err != nil {
		return err
	}
	if !r.IsAdmin(admin.PublicKey().KeyID()) {
		return errors.New("--admin-key is not a valid admin")
	}
	if _, ok := r.Node(f.host); !ok {
		return fmt.Errorf("--host %q is not a valid node", f.host)
	}
	cur, claimed := r.Claim(f.host)
	if !cur.Conflict && cur.SchedulerRole == f.role {
		fmt.Fprintf(e.stdout, "nothing to write: %s has %s\n", f.host, describeClaim(cur, claimed))
		return nil
	}
	if cur.Epoch == math.MaxUint64 {
		return fmt.Errorf("the claim of %s is at the last epoch and cannot be exceeded: revoke the admin that signed it", f.host)
	}
	if cur.Epoch >= highEpoch && !f.high {
		return fmt.Errorf("the claim of %s is at epoch %d, which honest use never reaches: revoke the admin that signed it first, and the epoch falls back; --high-epoch-i-know claims above it all the same", f.host, cur.Epoch)
	}
	want := roster.HostClaim{HostNode: f.host, SchedulerRole: f.role, Epoch: cur.Epoch + 1}
	w, err := claimWrite(admin, f.scope, want, now)
	if err != nil {
		return err
	}
	if got, _ := evaluate(root, snap, []write{w}, now).Claim(f.host); got != want {
		return fmt.Errorf("the claim would not count: %s would have %s", f.host, describeClaim(got, got.Epoch > 0))
	}
	if err := d.Put(w.key, w.rec); err != nil {
		return err
	}
	fmt.Fprintf(e.stdout, "claim %s %s (before: %s)\n", f.host, describeClaim(want, true), describeClaim(cur, claimed))
	if f.role != "" && len(r.HoldersAllowed(f.role)) == 0 {
		fmt.Fprintf(e.stdout, "note: no valid node may hold role %s yet, so %s takes orders from nobody until one does\n", f.role, f.host)
	}
	return nil
}

func claimWrite(admin idkey.Signer, scope string, c roster.HostClaim, now int64) (write, error) {
	sr, err := roster.Sign(admin, thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM, &thalmeshv1.SchedulerClaim{
		Scope: scope, HostNodeId: c.HostNode, SchedulerRole: c.SchedulerRole, Epoch: c.Epoch, IssuedAtUnixMs: now,
	})
	return write{rosterdir.ClaimKey(c.HostNode, admin.PublicKey().KeyID(), c.SchedulerRole), sr}, err
}

// noteInherited tells the approver that a device takes over the claim of its
// node id: claims go by node id, so they outlive a revoked device.
func noteInherited(e env, root roster.RootKey, d rosterdir.Dir, node string) error {
	r, _, _, err := d.Load(root, e.now().UnixMilli())
	if err != nil {
		return err
	}
	if c, ok := r.Claim(node); ok && c.SchedulerRole != "" {
		fmt.Fprintf(e.stdout, "note: %s has %s from an earlier claim of this node id (change it with roster claim)\n", node, describeClaim(c, ok))
	}
	return nil
}

// describeClaim is a host's evaluated claim in words; ok is false when it has
// none.
func describeClaim(c roster.HostClaim, ok bool) string {
	switch {
	case !ok:
		return "no claim"
	case c.Conflict:
		return fmt.Sprintf("a conflict at epoch %d (follows nobody)", c.Epoch)
	case c.SchedulerRole == "":
		return fmt.Sprintf("no scheduler, epoch %d", c.Epoch)
	}
	return fmt.Sprintf("scheduler %s, epoch %d", c.SchedulerRole, c.Epoch)
}
