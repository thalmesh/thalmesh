// Package vectors builds the shared test vectors in identity/testdata from
// fixed keys, so the files are reproducible: cmd/vectorgen writes them, and
// this package's test checks that they are current and that the Go
// implementation agrees with every expectation in them. C# and Swift read
// the same files.
//
// All byte strings in the files are lowercase hex.
package vectors

import (
	"crypto/sha256"
	"encoding/hex"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/epoch"
	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// Scope and Now are the scope and clock of every vector.
const (
	Scope = "scope-a"
	Now   = int64(1_800_000_000_000)
)

// scalar derives a fixed 32-byte private scalar from a name.
func scalar(name string) []byte {
	h := sha256.Sum256([]byte("thalmesh identity vector key " + name))
	return h[:]
}

// Key returns the fixed signing key of a name.
func Key(name string) *idkey.PrivateKey {
	k, err := idkey.ParsePrivateKey(scalar(name))
	if err != nil {
		panic(err)
	}
	return k
}

// EpochKey returns the fixed epoch key of a name, created at created.
func EpochKey(name string, created int64) epoch.Key {
	k, err := epoch.FromScalar(scalar("epoch "+name), created)
	if err != nil {
		panic(err)
	}
	return k
}

// Hex encodes bytes as lowercase hex.
func Hex(b []byte) string { return hex.EncodeToString(b) }

func keyID(k *idkey.PrivateKey) []byte {
	id := k.PublicKey().KeyID()
	return id[:]
}

func sign(s idkey.Signer, t thalmeshv1.RecordType, m proto.Message) *thalmeshv1.SignedRecord {
	sr, err := roster.Sign(s, t, m)
	if err != nil {
		panic(err)
	}
	return sr
}

func scopeRecord(version uint64, hubs ...string) *thalmeshv1.SignedRecord {
	root := Key("root")
	return sign(root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
		Scope: Scope, RootPublicKey: root.PublicKey().Bytes(), Hubs: hubs, Version: version, IssuedAtUnixMs: Now - 1000,
	})
}

func adminRecord(signer idkey.Signer, admin *idkey.PrivateKey) *thalmeshv1.SignedRecord {
	return sign(signer, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
		Scope: Scope, AdminPublicKey: admin.PublicKey().Bytes(), KeyId: keyID(admin), Label: "approver",
	})
}

// node is a NodeRecord of a fixed node: its key is Key(id), its mailbox and
// NATS user are derived from the id's last letter.
func node(id string, enrolledAt int64, roles ...string) *thalmeshv1.NodeRecord {
	k := Key(id)
	c := id[len(id)-1:]
	rec := &thalmeshv1.NodeRecord{
		Scope: Scope, NodeId: id, Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: k.PublicKey().Bytes(), KeyId: keyID(k),
		Mailbox: "mbox" + strings.Repeat(strings.ToLower(c), 16), NatsUser: "U" + strings.Repeat(strings.ToUpper(c), 55),
		RolesAllowed: roles, EnrolledAtUnixMs: enrolledAt,
	}
	if len(roles) > 0 && roles[0] == "hub" {
		rec.HubLeafUrls = []string{"tls://" + id + ".invalid:7422"}
		rec.AppWebsocketUrls = []string{"wss://" + id + ".invalid:8443"}
	}
	return rec
}

func epochRecord(nodeID string, k epoch.Key) *thalmeshv1.SignedRecord {
	sr, err := epoch.Record(Key(nodeID), Scope, nodeID, k)
	if err != nil {
		panic(err)
	}
	return sr
}

func revocation(signer idkey.Signer, revoked *idkey.PrivateKey, nodeID string) *thalmeshv1.SignedRecord {
	return sign(signer, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(revoked), NodeId: nodeID,
		Reason: thalmeshv1.RevocationReason_REVOCATION_REASON_COMPROMISED, RevokedAtUnixMs: Now - 500,
	})
}

func marshal(m proto.Message) []byte {
	b, err := proto.MarshalOptions{Deterministic: true}.Marshal(m)
	if err != nil {
		panic(err)
	}
	return b
}
