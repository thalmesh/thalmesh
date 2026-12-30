package main

import (
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// A stored root revocation of X that does not count (it fails V4) is not
// "already revoked by the root": --keep X re-issues the admin's revocation
// of X, and X stays out.
func TestKeepIgnoresANonCountingRootRevocation(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "x.key")
	xid := idOf(t, h, "x.key")
	if _, err := revokeAs(h, root, "admin.key", xid.String()); err != nil {
		t.Fatal(err)
	}
	rootK, err := idkey.LoadIdentityKey(h.path("root.key"))
	if err != nil {
		t.Fatal(err)
	}
	sr, _ := roster.Sign(rootK, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: "scope-a", KeyId: xid[:], NatsUser: "not-an-nkey"})
	d := rosterdir.Dir{Path: h.path("roster")}
	if err := d.Put(rosterdir.RevokedKey(xid, rootK.PublicKey().KeyID(), sr.GetRecord()), sr); err != nil {
		t.Fatal(err)
	}
	out, err := revokeAs(h, root, "root.key", keyIDOf(t, h, "admin.key"), "--keep", shownID(t, h, "admin.key", xid.String()))
	if err != nil || strings.Contains(out, "already revoked by the root") {
		t.Fatalf("--keep X: %v %q", err, out)
	}
	if loadDir(t, h, root).IsAdmin(xid) {
		t.Fatal("X is valid again after --keep X")
	}
}

// --allow-revive naming something the revocation does not revive is refused.
func TestAllowReviveOfNothingIsRefused(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	_, err := revokeAs(h, root, "root.key", idOf(t, h, "b.key").String(), "--allow-revive", "node-z")
	if err == nil || !strings.Contains(err.Error(), "does not make node-z valid again") {
		t.Fatalf("want a refusal of --allow-revive node-z, got %v", err)
	}
}

// A superseded node record of the revoked admin (a stale copy under a
// conflict key) is not listed for --keep-node: keeping it would revert the
// node's re-enrolment by another admin to the old key.
func TestStaleNodeRecordIsNotKept(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	d := rosterdir.Dir{Path: h.path("roster")}
	put := func(signer, key string, enrolled int64, user string) (idkey.KeyID, *thalmeshv1.SignedRecord) {
		sk, _ := idkey.LoadIdentityKey(h.path(signer))
		k, _ := idkey.GenerateKey()
		kid := k.PublicKey().KeyID()
		sr, _ := roster.Sign(sk, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
			Scope: "scope-a", NodeId: "n", Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
			IdentityPublicKey: k.PublicKey().Bytes(), KeyId: kid[:], Mailbox: "nmailboxaaaaaaaaaaaa",
			NatsUser: "U" + strings.Repeat(user, 55), RolesAllowed: []string{"assistant"}, EnrolledAtUnixMs: enrolled})
		if err := d.Put(key, sr); err != nil {
			t.Fatal(err)
		}
		return kid, sr
	}
	put("b.key", "conflict.stale", 1, "O") // B's enrolment, superseded
	newKey, _ := put("c.key", rosterdir.NodeKey("n"), 2, "N")
	out, err := revokeAs(h, root, "root.key", idOf(t, h, "b.key").String(), "--resign-key", h.path("c.key"),
		"--reason", "retired", "--keep-node", shownID(t, h, "b.key", "n"))
	if err == nil || !strings.Contains(err.Error(), "enrolled no node") {
		t.Fatalf("--keep-node n of a superseded record: %v %q", err, out)
	}
	if n, ok := loadDir(t, h, root).Node("n"); !ok || n.KeyID != newKey {
		t.Fatal("node n left its current key")
	}
}
