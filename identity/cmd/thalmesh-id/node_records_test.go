package main

import (
	"os"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// The revoked admin a signed a newer record of hub-a with its own URLs, and a
// pull stored it under hub-a's key. The bundle carries no revocations, so with
// that record a new device would connect to a's hub.
func TestABundleCarriesNoRevokedAdminsHub(t *testing.T) {
	h, root := withHub(t)
	addAdmin(t, h, "a.key")
	if _, err := revokeAs(h, root, "root.key", idOf(t, h, "a.key").String()); err != nil {
		t.Fatal(err)
	}
	good, err := rosterdir.Dir{Path: h.path("roster")}.Get(rosterdir.NodeKey("hub-a"))
	if err != nil {
		t.Fatal(err)
	}
	var n thalmeshv1.NodeRecord
	if err := proto.Unmarshal(good.GetRecord(), &n); err != nil {
		t.Fatal(err)
	}
	k, _ := idkey.GenerateKey()
	kid := k.PublicKey().KeyID()
	n.IdentityPublicKey, n.KeyId, n.EnrolledAtUnixMs = k.PublicKey().Bytes(), kid[:], n.GetEnrolledAtUnixMs()+1
	n.HubLeafUrls = []string{"tls://evil.invalid:7422"}
	a, _ := idkey.LoadIdentityKey(h.path("a.key"))
	evil, err := roster.Sign(a, thalmeshv1.RecordType_RECORD_TYPE_NODE, &n)
	if err != nil {
		t.Fatal(err)
	}
	pullRecords(t, h, root, evil)
	if _, err := h.pair(root, "node-z", "y"); err != nil {
		t.Fatal(err)
	}
	sb := &thalmeshv1.SignedJoinBundle{}
	raw, err := untext(field(t, h.approved, "bundle"))
	if err != nil || proto.Unmarshal(raw, sb) != nil {
		t.Fatalf("no bundle: %v", err)
	}
	if strings.Contains(string(sb.GetBundle()), "evil.invalid") {
		t.Fatal("the bundle carries the revoked admin's hub record")
	}
	for _, sr := range bundleRecords(t, sb) {
		if id, ok := adminRecordKey(sr); ok && sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_ADMIN && id == a.PublicKey().KeyID() {
			t.Fatal("the bundle carries the revoked admin")
		}
	}
	if b, err := os.ReadFile(h.path("dev-2-node-z/scopes/scope-a.json")); err != nil || strings.Contains(string(b), "evil") {
		t.Fatalf("the device's hubs: %v\n%s", err, b)
	}
}

func bundleRecords(t *testing.T, sb *thalmeshv1.SignedJoinBundle) []*thalmeshv1.SignedRecord {
	t.Helper()
	var b thalmeshv1.JoinBundle
	if err := proto.Unmarshal(sb.GetBundle(), &b); err != nil {
		t.Fatal(err)
	}
	return b.GetAdminRecords()
}

// Two admins enrolled h with different keys, and nobody revoked the first:
// revoking the node takes both out.
func TestRevokeNodeRevokesAnOlderEnrolmentToo(t *testing.T) {
	h, root := claimScope(t)
	newer, _ := signNode(t, h, "b.key", "h", 5, "x")
	pullRecords(t, h, root, newer)
	out := h.must("", "roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("a.key"), "--node", "h")
	if strings.Count(out, "revoked node h key") != 2 {
		t.Fatalf("not both keys revoked:\n%s", out)
	}
	if _, ok := loadDir(t, h, root).Node("h"); ok {
		t.Fatal("h is still valid")
	}
}

// a signed h's key again with another mailbox. The revocation names the
// current record's mailbox and that record goes, so the older one needs a
// revocation of its own.
func TestRevokeNodeCoversAnotherMailboxOfTheSameKey(t *testing.T) {
	h, root := claimScope(t)
	d := rosterdir.Dir{Path: h.path("roster")}
	old, err := d.Get(rosterdir.NodeKey("h"))
	if err != nil {
		t.Fatal(err)
	}
	var n thalmeshv1.NodeRecord
	if err := proto.Unmarshal(old.GetRecord(), &n); err != nil {
		t.Fatal(err)
	}
	n.Mailbox, n.EnrolledAtUnixMs = "m"+strings.Repeat("z", 19), 5
	a, _ := idkey.LoadIdentityKey(h.path("a.key"))
	again, err := roster.Sign(a, thalmeshv1.RecordType_RECORD_TYPE_NODE, &n)
	if err != nil {
		t.Fatal(err)
	}
	pullRecords(t, h, root, again)
	if got, ok := loadDir(t, h, root).Node("h"); !ok || got.Record.GetMailbox() != n.GetMailbox() {
		t.Fatal("the newer record does not count; the test proves nothing")
	}
	h.must("", "roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--node", "h")
	if _, ok := loadDir(t, h, root).Node("h"); ok {
		t.Fatal("h is still valid in the directory")
	}
	pullRecords(t, h, root, again) // the hubs still have it
	if _, ok := loadDir(t, h, root).Node("h"); ok {
		t.Fatal("h is valid again after a pull")
	}
}

// c enrolled h, and a signed the same key again. Dropping a's record leaves
// c's, and the run says so.
func TestADroppedNodeThatStaysIsNamed(t *testing.T) {
	h, root := claimScope(t)
	d := rosterdir.Dir{Path: h.path("roster")}
	old, err := d.Get(rosterdir.NodeKey("h"))
	if err != nil {
		t.Fatal(err)
	}
	var n thalmeshv1.NodeRecord
	if err := proto.Unmarshal(old.GetRecord(), &n); err != nil {
		t.Fatal(err)
	}
	n.RolesAllowed, n.EnrolledAtUnixMs = append(n.RolesAllowed, "extra"), 5
	a, _ := idkey.LoadIdentityKey(h.path("a.key"))
	again, err := roster.Sign(a, thalmeshv1.RecordType_RECORD_TYPE_NODE, &n)
	if err != nil {
		t.Fatal(err)
	}
	pullRecords(t, h, root, again)
	out, err := revokeAs(h, root, "root.key", idOf(t, h, "a.key").String(), "--drop-node", shownID(t, h, "a.key", "h"))
	if err != nil || !strings.Contains(out, "note: h stays enrolled") {
		t.Fatalf("%v\n%s", err, out)
	}
}
