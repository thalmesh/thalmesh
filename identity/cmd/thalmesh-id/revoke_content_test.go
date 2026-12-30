package main

import (
	"fmt"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// shownID is the id roster revoke lists for the one stored record that the
// admin of signerFile signed about name (a node id, or a revoked key id).
func shownID(t *testing.T, h *harness, signerFile, name string) string {
	t.Helper()
	_, _, snap, err := rosterdir.Dir{Path: h.path("roster")}.Load(mustRootKey(t, h), h.now.UnixMilli())
	if err != nil {
		t.Fatal(err)
	}
	found := map[string]bool{}
	for _, sr := range snap.Records {
		if s, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId()); !ok || s != idOf(t, h, signerFile) {
			continue
		}
		var n thalmeshv1.NodeRecord
		var rv thalmeshv1.RevocationRecord
		switch sr.GetType() {
		case thalmeshv1.RecordType_RECORD_TYPE_NODE:
			if proto.Unmarshal(sr.GetRecord(), &n) == nil && n.GetNodeId() == name {
				found[mustContentID(t, name, &n)] = true
			}
		case thalmeshv1.RecordType_RECORD_TYPE_REVOCATION:
			if proto.Unmarshal(sr.GetRecord(), &rv) == nil && fmt.Sprintf("%x", rv.GetKeyId()) == name {
				found[mustContentID(t, name, &rv)] = true
			}
		}
	}
	if len(found) != 1 {
		t.Fatalf("%d records about %s by %s", len(found), name, signerFile)
	}
	return sortedIDs(found)[0]
}

func mustRootKey(t *testing.T, h *harness) roster.RootKey {
	t.Helper()
	k, err := idkey.LoadIdentityKey(h.path("root.key"))
	if err != nil {
		t.Fatal(err)
	}
	return roster.RootKey{Scope: "scope-a", PublicKey: k.PublicKey()}
}

func mustContentID(t *testing.T, name string, record proto.Message) string {
	t.Helper()
	id, err := contentID(name, record)
	if err != nil {
		t.Fatal(err)
	}
	return id
}

// putNamingRevocation stores signerFile's revocation of key id, which names
// mailbox, and returns the id it is listed by.
func putNamingRevocation(t *testing.T, h *harness, signerFile string, id idkey.KeyID, mailbox string) string {
	t.Helper()
	k, err := idkey.LoadIdentityKey(h.path(signerFile))
	if err != nil {
		t.Fatal(err)
	}
	rv := &thalmeshv1.RevocationRecord{Scope: "scope-a", KeyId: id[:], Mailbox: mailbox}
	sr, err := roster.Sign(k, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, rv)
	if err != nil {
		t.Fatal(err)
	}
	putRecord(t, h, rosterdir.RevokedKey(id, k.PublicKey().KeyID(), sr.GetRecord()), sr)
	return mustContentID(t, id.String(), rv)
}

// Between the run that showed node n and the one that decides, the admin
// being revoked signs another record for n, on a key of its own. The answer
// was not about that one, and neither is the bare node id.
func TestAKeptNodeIsTheOneShown(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	good, _ := signNode(t, h, "b.key", "n", 1, "g")
	putRecord(t, h, rosterdir.NodeKey("n"), good)
	b := idOf(t, h, "b.key")
	shown := shownID(t, h, "b.key", "n")
	out, err := revokeAs(h, root, "root.key", b.String())
	if err == nil || !strings.Contains(out, shown+": node, key ") || !strings.Contains(out, `roles ["assistant"]`) {
		t.Fatalf("n is not listed by its content: %v\n%s", err, out)
	}
	evil, _ := signNode(t, h, "b.key", "n", 2, "e")
	putRecord(t, h, rosterdir.NodeKey("n"), evil)
	now := shownID(t, h, "b.key", "n")
	for _, flag := range []string{"--keep-node", "--drop-node"} {
		for _, id := range []string{shown, "n"} {
			_, err := revokeAs(h, root, "root.key", b.String(), flag, id, "--resign-key", h.path("c.key"))
			if err == nil || !strings.Contains(err.Error(), "not one of the listed ids ("+now+")") {
				t.Fatalf("%s %s took an answer for another record: %v", flag, id, err)
			}
		}
	}
	if !loadDir(t, h, root).IsAdmin(b) {
		t.Fatal("a refused run wrote something")
	}
}

// The same for revocations, of a node key and of an admin: the second one of
// the same key names the mailbox of an honest node.
func TestAKeptRevocationIsTheOneShown(t *testing.T) {
	for _, tc := range []struct{ target, keep, drop string }{
		{"node", "--keep-revocation", "--drop-revocation"},
		{"admin", "--keep", "--drop"},
	} {
		t.Run(tc.target, func(t *testing.T) {
			h, root := setup(t)
			for _, k := range []string{"b.key", "c.key", "x.key"} {
				addAdmin(t, h, k)
			}
			b, x := idOf(t, h, "b.key"), idOf(t, h, "x.key")
			if tc.target == "node" {
				k, _ := idkey.GenerateKey()
				x = k.PublicKey().KeyID()
			}
			shown := putNamingRevocation(t, h, "b.key", x, "")
			out, err := revokeAs(h, root, "root.key", b.String())
			if err == nil || !strings.Contains(out, shown+`: node "", mailbox ""`) {
				t.Fatalf("the revocation is not listed by its content: %v\n%s", err, out)
			}
			victim := "victimmailboxaaaaaaa"
			added := putNamingRevocation(t, h, "b.key", x, victim)
			answer := []string{tc.keep, shown, "--resign-key", h.path("c.key")}
			_, err = revokeAs(h, root, "root.key", b.String(), answer...)
			if err == nil || !strings.HasSuffix(err.Error(), ": "+added) {
				t.Fatalf("the added revocation is not asked about: %v", err)
			}
			if _, err := revokeAs(h, root, "root.key", b.String(), tc.keep, x.String()); err == nil || !strings.Contains(err.Error(), "not one of the listed ids") {
				t.Fatalf("a bare key id was taken as an answer: %v", err)
			}
			out, err = revokeAs(h, root, "root.key", b.String(), append(answer, tc.drop, added)...)
			if err != nil || !strings.Contains(out, fmt.Sprintf("mailbox %q", victim)) {
				t.Fatalf("one kept, one dropped: %v\n%s", err, out)
			}
			var named []string
			r := loadDir(t, h, root)
			for _, rv := range r.Revocations() {
				named = append(named, rv.GetMailbox())
			}
			if !r.IsRevoked(x) || strings.Contains(strings.Join(named, " "), victim) {
				t.Fatalf("revoked %v, mailboxes named %q", r.IsRevoked(x), named)
			}
		})
	}
}

// No flag keeps what the operator has not seen.
func TestThereIsNoFlagThatKeepsAll(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	for _, flag := range []string{"--keep-all", "--keep-all-nodes", "--keep-all-revocations", "--keep-all-claims"} {
		_, err := revokeAs(h, root, "root.key", keyIDOf(t, h, "b.key"), flag)
		if err == nil || !strings.Contains(err.Error(), "flag provided but not defined") {
			t.Fatalf("%s: %v", flag, err)
		}
	}
}

// --keep/--drop are refused when the signer is not the root, and unlisted
// ids are refused.
func TestKeepDropFlagRefusals(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	c := idOf(t, h, "c.key")
	if _, err := revokeAs(h, root, "b.key", c.String(), "--keep", c.String()); err == nil {
		t.Fatal("--keep accepted with an admin as signer")
	}
	if _, err := revokeAs(h, root, "root.key", c.String(), "--drop", strings.Repeat("ab", 16)); err == nil {
		t.Fatal("--drop of an unlisted id accepted")
	}
}
