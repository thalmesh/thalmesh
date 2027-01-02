package main

import (
	"bufio"
	"bytes"
	"errors"
	"fmt"
	"os"
	"slices"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/pairing"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

type approveFlags struct {
	state, scope, dir, rootPub, adminKey, commitment, request, caHint, peerUser string
	roles, hubLeafURLs, appWSURLs                                               multi
	reEnrol                                                                     bool
	ca                                                                          string // file with the hub CA (PEM) for the bundle
}

func parseApprove(name string, args []string) (approveFlags, error) {
	var f approveFlags
	fs := newFlags(name)
	for n, p := range map[string]*string{"state": &f.state, "scope": &f.scope, "dir": &f.dir, "root-pub": &f.rootPub,
		"admin-key": &f.adminKey, "commitment": &f.commitment, "request": &f.request, "ca-hint": &f.caHint, "ca": &f.ca} {
		fs.StringVar(p, n, "", n)
	}
	fs.Var(&f.roles, "role", "role the node may hold (repeatable)")
	fs.Var(&f.hubLeafURLs, "hub-leaf-url", "hubs only: leaf URL (repeatable)")
	fs.Var(&f.appWSURLs, "app-ws-url", "hubs only: app WebSocket URL (repeatable)")
	fs.BoolVar(&f.reEnrol, "re-enrol", false, "replace an enrolled node's key (revokes the old one)")
	fs.StringVar(&f.peerUser, "peer-nats-user", "", "hubs only: the hub service's peer NATS user (kept on re-enrolment unless given)")
	if err := fs.Parse(args); err != nil {
		return f, err
	}
	return f, need(map[string]string{"state": f.state, "scope": f.scope, "root-pub": f.rootPub, "admin-key": f.adminKey})
}

// pairApprove runs the approver's steps 2 (begin) and 4-5 (finish).
func pairApprove(e env, step string, args []string) error {
	f, err := parseApprove("pair approve "+step, args)
	if err != nil {
		return err
	}
	root, err := rootKey(f.scope, f.rootPub)
	if err != nil {
		return err
	}
	switch step {
	case "begin":
		return approveBegin(e, f, root)
	case "finish":
		return approveFinish(e, f, root)
	}
	return usageError()
}

// approveBegin stores C and shows the challenge: a fresh nonce, the scope
// root's key id and the approving admin's key id. One pairing at a time per
// scope: a second begin while one is pending is refused.
func approveBegin(e env, f approveFlags, root roster.RootKey) error {
	c, err := untext(f.commitment)
	if err != nil || f.commitment == "" {
		return errors.New("--commitment: give the device's commitment")
	}
	if p, err := readPending(approvePendingPath(f.state, f.scope), e.now()); err == nil {
		if p.Commitment == f.commitment {
			return errors.New("this commitment already has a challenge; the device answers only one")
		}
		return errors.New("another pairing is pending for this scope; finish it or wait 15 minutes")
	}
	admin, err := idkey.LoadIdentityKey(f.adminKey)
	if err != nil {
		return err
	}
	a, err := pairing.Begin(c, root.PublicKey.KeyID(), admin.PublicKey().KeyID())
	if err != nil {
		return err
	}
	ch, err := proto.Marshal(a.Challenge)
	if err != nil {
		return err
	}
	p := pending{CreatedAtUnixMs: e.now().UnixMilli(), Commitment: f.commitment, Challenge: text(ch)}
	if err := writeJSON(approvePendingPath(f.state, f.scope), p); err != nil {
		return err
	}
	fmt.Fprintf(e.stdout, "challenge %s\n", text(ch))
	return nil
}

// approveFinish checks R against C, shows the code and asks the human; only
// on a "y" does it sign the node record, store it and print the bundle.
func approveFinish(e env, f approveFlags, root roster.RootKey) error {
	if err := need(map[string]string{"dir": f.dir, "request": f.request}); err != nil {
		return err
	}
	caPEM, err := readCAFile(f.ca)
	if err != nil {
		return err
	}
	a, err := loadApproval(e, f)
	if err != nil {
		return err
	}
	r, err := untext(f.request)
	if err != nil {
		return fmt.Errorf("--request: %w", err)
	}
	q, sas, err := a.Finish(r)
	if err != nil {
		return err
	}
	os.Remove(approvePendingPath(f.state, f.scope)) // one attempt per commitment
	if !confirm(e, fmt.Sprintf("node %s (%s): does the device show %s? [y/N] ", q.GetNodeId(), q.GetKind(), sas)) {
		return errors.New("codes not confirmed; nothing signed")
	}
	bundle, err := enrol(e, f, root, q, a.Challenge, caPEM)
	if err != nil {
		return err
	}
	if err := noteInherited(e, root, rosterdir.Dir{Path: f.dir}, q.GetNodeId()); err != nil {
		return err
	}
	fmt.Fprintf(e.stdout, "bundle %s\n", text(bundle))
	return nil
}

// readCAFile reads and checks the --ca file; "" means none.
func readCAFile(path string) ([]byte, error) {
	if path == "" {
		return nil, nil
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("--ca: %w", err)
	}
	if err := checkCAPEM(data); err != nil {
		return nil, fmt.Errorf("--ca %s: %w", path, err)
	}
	return data, nil
}

func loadApproval(e env, f approveFlags) (*pairing.Approval, error) {
	p, err := readPending(approvePendingPath(f.state, f.scope), e.now())
	if err != nil {
		return nil, err
	}
	c, err := untext(p.Commitment)
	if err != nil {
		return nil, err
	}
	ch, err := parseChallenge(p.Challenge)
	if err != nil {
		return nil, err
	}
	return &pairing.Approval{Commitment: c, Challenge: ch}, nil
}

func confirm(e env, prompt string) bool {
	fmt.Fprint(e.stdout, prompt)
	line, _ := bufio.NewReader(e.stdin).ReadString('\n')
	fmt.Fprintln(e.stdout) // ends the prompt line also when stdin is not a terminal
	return strings.EqualFold(strings.TrimSpace(line), "y")
}

// enrol signs and stores the node record (revoking the old key on a
// re-enrolment), then builds the signed bundle from the verified roster
// directory. The admin key must be the one the challenge named.
func enrol(e env, f approveFlags, root roster.RootKey, q *thalmeshv1.JoinRequest, ch *thalmeshv1.JoinChallenge, caPEM []byte) ([]byte, error) {
	admin, err := idkey.LoadIdentityKey(f.adminKey)
	if err != nil {
		return nil, err
	} else if id := admin.PublicKey().KeyID(); !bytes.Equal(id[:], ch.GetAdminKeyId()) {
		return nil, errors.New("--admin-key is not the key the challenge named")
	}
	d := rosterdir.Dir{Path: f.dir}
	now := e.now().UnixMilli()
	r, rejected, snap, err := d.Load(root, now)
	if err != nil {
		return nil, err
	}
	if err := mustRead(snap, rejected); err != nil {
		return nil, err
	}
	if !r.IsAdmin(admin.PublicKey().KeyID()) {
		return nil, errors.New("--admin-key is not a valid admin of this scope")
	}
	old, err := pairing.CheckRequest(r, q, f.reEnrol)
	if err != nil {
		return nil, err
	}
	peer := f.peerUser
	if peer == "" && old != nil && slices.Contains(f.roles, roster.HubRole) {
		peer = old.Record.GetPeerNatsUser() // a re-enrolled hub keeps its peer user; without the hub role it goes
	}
	nr, err := pairing.NodeRecord(admin, q, pairing.Grant{RolesAllowed: f.roles, HubLeafURLs: f.hubLeafURLs,
		AppWebSocketURLs: f.appWSURLs, PeerNatsUser: peer, EnrolledAtUnixMs: now})
	if err != nil {
		return nil, err
	}
	pending := map[string]*thalmeshv1.SignedRecord{rosterdir.NodeKey(q.GetNodeId()): nr}
	var revokedKey string
	if old != nil {
		rv, err := pairing.ReEnrolRevocation(admin, *old, now)
		if err != nil {
			return nil, err
		}
		revokedKey = rosterdir.RevokedKey(old.KeyID, admin.PublicKey().KeyID(), rv.GetRecord())
		pending[revokedKey] = rv
	}
	// Everything is checked before anything is written.
	if err := checkEnrolment(root, r, snap, pending, q, now); err != nil {
		return nil, err
	}
	bundle, err := buildBundle(snap, pending, root, admin, nr, f.caHint, caPEM, now)
	if err != nil {
		return nil, err
	}
	return bundle, writeEnrolment(d, q.GetNodeId(), nr, old, revokedKey, pending[revokedKey])
}

// writeEnrolment writes the new node record first: a stop before the old
// key's revocation leaves the node enrolled under its new key (the newer
// enrolled_at wins, N4), never out of the roster.
func writeEnrolment(d rosterdir.Dir, nodeID string, nr *thalmeshv1.SignedRecord, old *roster.NodeView, revokedKey string, rv *thalmeshv1.SignedRecord) error {
	if err := d.Put(rosterdir.NodeKey(nodeID), nr); err != nil {
		return err
	}
	if old == nil {
		return nil
	}
	if err := d.Put(revokedKey, rv); err != nil {
		return err
	}
	return d.DeletePrefix(rosterdir.EpochPrefix(old.Record.GetNodeId()))
}

// checkEnrolment evaluates the roster with the pending records (contracts
// 1.4, approve finish): the new node must be valid with its new key, and no
// other node or admin may drop out (a re-enrolled node's old key is
// expected to go).
func checkEnrolment(root roster.RootKey, before *roster.Roster, snap rosterdir.Snapshot,
	pending map[string]*thalmeshv1.SignedRecord, q *thalmeshv1.JoinRequest, now int64) error {
	var writes []write
	for k, sr := range pending {
		writes = append(writes, write{k, sr})
	}
	after := evaluate(root, snap, writes, now)
	pub, err := idkey.ParsePublicKey(q.GetIdentityPublicKey())
	if err != nil {
		return err
	}
	if n, ok := after.Node(q.GetNodeId()); !ok || n.KeyID != pub.KeyID() {
		return fmt.Errorf("the node record for %s would not be valid (check --role and --peer-nats-user)", q.GetNodeId())
	}
	var lost []string
	for _, x := range diff(before, after, adminKeyIDs(snap)).lost {
		if x != q.GetNodeId() {
			lost = append(lost, x)
		}
	}
	if len(lost) > 0 {
		return fmt.Errorf("enrolling %s would take out: %s; nothing written", q.GetNodeId(), listed(lost))
	}
	return nil
}
