package main

import (
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// signNodeOn is a NodeRecord of node on the given key, signed by the admin
// key file; u, a letter, makes its mailbox and NATS user.
func signNodeOn(t *testing.T, h *harness, signerFile, node string, k *idkey.PrivateKey, enrolled int64, u string) *thalmeshv1.SignedRecord {
	t.Helper()
	signer, err := idkey.LoadIdentityKey(h.path(signerFile))
	if err != nil {
		t.Fatal(err)
	}
	kid := k.PublicKey().KeyID()
	sr, err := roster.Sign(signer, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
		Scope: "scope-a", NodeId: node, Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: k.PublicKey().Bytes(), KeyId: kid[:], Mailbox: "m" + strings.Repeat(strings.ToLower(u), 19),
		NatsUser: "U" + strings.Repeat(strings.ToUpper(u), 55), RolesAllowed: []string{"assistant"}, EnrolledAtUnixMs: enrolled})
	if err != nil {
		t.Fatal(err)
	}
	return sr
}

// A enrols n on key k and revokes k; C has a later record for n on the same
// key, rejected only because A revoked k. Dropping A's revocation restores
// n, so it is not lost and --keep-node n is not refused as lost.
func TestNodeRestoredByDroppingRevocationIsNotLost(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "a.key")
	addAdmin(t, h, "c.key")
	nr, k := signNode(t, h, "a.key", "n", 1, "n")
	putRecord(t, h, "conflict.a", nr)
	putRevocation(t, h, "a.key", k.PublicKey().KeyID(), "n")
	putRecord(t, h, rosterdir.NodeKey("n"), signNodeOn(t, h, "c.key", "n", k, 2, "n"))
	a := idOf(t, h, "a.key")
	out, err := revokeAs(h, root, "root.key", a.String(), "--resign-key", h.path("c.key"), "--drop-all-revocations")
	if strings.Contains(out, "lost, not restorable") {
		t.Fatalf("a restorable node listed as lost:\n%s", out)
	}
	if err == nil || !strings.Contains(err.Error(), "node n") {
		t.Fatalf("expected the revive refusal for n: %v", err)
	}
	_, err = revokeAs(h, root, "root.key", a.String(), "--resign-key", h.path("c.key"), "--keep-node", shownID(t, h, "a.key", "n"), "--drop-all-revocations")
	if err != nil && strings.Contains(err.Error(), "not restorable here") {
		t.Fatalf("--keep-node n refused as lost: %v", err)
	}
}

// B revoked n's key; A enrolled n and did not revoke it: not A's loss.
func TestNodeRevokedByAnotherAdminIsNotListedAsLost(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "a.key")
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	nr, k := signNode(t, h, "a.key", "n", 1, "n")
	putRecord(t, h, rosterdir.NodeKey("n"), nr)
	putRevocation(t, h, "b.key", k.PublicKey().KeyID(), "n")
	out, err := revokeAs(h, root, "root.key", idOf(t, h, "a.key").String(), "--resign-key", h.path("c.key"), "--drop-all-revocations")
	if err != nil || strings.Contains(out, "lost, not restorable") {
		t.Fatalf("a node A did not revoke is listed as lost: %v\n%s", err, out)
	}
}

// A re-keyed n: two records, both keys revoked by A. Each (node, key) is
// listed once, sorted.
func TestReKeyedNodeIsListedOncePerKeySorted(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "a.key")
	addAdmin(t, h, "c.key")
	n1, k1 := signNode(t, h, "a.key", "n", 1, "n")
	n2, k2 := signNode(t, h, "a.key", "n", 2, "o")
	putRecord(t, h, "conflict.1", n1)
	putRecord(t, h, rosterdir.NodeKey("n"), n2)
	putRevocation(t, h, "a.key", k1.PublicKey().KeyID(), "n")
	putRevocation(t, h, "a.key", k2.PublicKey().KeyID(), "n")
	a := idOf(t, h, "a.key")
	out, err := revokeAs(h, root, "root.key", a.String(), "--resign-key", h.path("c.key"), "--drop-all-revocations")
	if err != nil {
		t.Fatal(err)
	}
	ids := []string{k1.PublicKey().KeyID().String(), k2.PublicKey().KeyID().String()}
	if ids[0] > ids[1] {
		ids[0], ids[1] = ids[1], ids[0]
	}
	var got []string
	for _, l := range strings.Split(out, "\n") {
		if strings.HasPrefix(l, "lost, not restorable here: n (key ") {
			got = append(got, strings.TrimSuffix(strings.TrimPrefix(l, "lost, not restorable here: n (key "), "), enrolled and revoked by "+a.String()+"; pair it again with a new key after this revocation"))
		}
	}
	if len(got) != 2 || got[0] != ids[0] || got[1] != ids[1] {
		t.Fatalf("want keys %v once each, sorted; got %v\n%s", ids, got, out)
	}
}
