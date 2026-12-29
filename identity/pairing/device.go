package pairing

import (
	"bytes"
	"crypto/rand"
	"encoding/base32"
	"errors"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// MailboxLen is the length of a new mailbox id (contracts 1.1).
const MailboxLen = 20

// NewMailbox draws a random mailbox id: 20 characters of lowercase base32
// from the CSPRNG, never derived from the node id.
func NewMailbox() (string, error) {
	raw := make([]byte, 13) // 13 bytes = 104 bits, 21 base32 characters
	if _, err := rand.Read(raw); err != nil {
		return "", err
	}
	enc := base32.StdEncoding.WithPadding(base32.NoPadding).EncodeToString(raw)
	return strings.ToLower(enc[:MailboxLen]), nil
}

// Join is the device side of one pairing, kept in a 0600 file under the
// tool's state dir between its steps (the file is the caller's).
type Join struct {
	Request    *thalmeshv1.JoinRequest
	Raw        []byte // R, exactly as revealed
	Commitment []byte // C, shown first
	// challenge is the one challenge this R answers, kept by Reveal and
	// persisted by the caller; Complete accepts only a bundle signed by its
	// admin under its root.
	challenge *thalmeshv1.JoinChallenge
}

// NewJoin builds R with a fresh device nonce and its commitment. The
// identity key, NATS user and mailbox are made by the caller beforehand.
func NewJoin(req *thalmeshv1.JoinRequest) (*Join, error) {
	req = proto.Clone(req).(*thalmeshv1.JoinRequest)
	req.DeviceNonce = make([]byte, NonceLen)
	if _, err := rand.Read(req.DeviceNonce); err != nil {
		return nil, err
	}
	return JoinFor(req)
}

// JoinFor builds a Join for a request that already has its device nonce
// (resuming a pending join from its state file, and the test vectors).
func JoinFor(req *thalmeshv1.JoinRequest) (*Join, error) {
	if err := checkRequest(req); err != nil {
		return nil, err
	}
	raw, err := proto.MarshalOptions{Deterministic: true}.Marshal(req)
	if err != nil {
		return nil, err
	}
	return &Join{Request: req, Raw: raw, Commitment: Commitment(raw)}, nil
}

// ErrSecondChallenge reports a challenge for an R that already answered
// another one. A device that answered several could be made to show the
// code of a relay's root; one challenge per R, after a restart too.
var ErrSecondChallenge = errors.New("pairing: this request already answered another challenge")

// Reveal takes the approver's challenge and returns R and the SAS to show.
// It accepts the first challenge and the same one again (a resumed pending
// join), and refuses any other.
func (j *Join) Reveal(ch *thalmeshv1.JoinChallenge) (r []byte, sas string, err error) {
	if err := checkChallenge(ch); err != nil {
		return nil, "", err
	}
	if j.challenge != nil && !proto.Equal(j.challenge, ch) {
		return nil, "", ErrSecondChallenge
	}
	j.challenge = proto.Clone(ch).(*thalmeshv1.JoinChallenge)
	return j.Raw, SAS(j.Raw, ch), nil
}

// Challenge returns the challenge this R answered, for the pending state
// file, or nil.
func (j *Join) Challenge() *thalmeshv1.JoinChallenge { return j.challenge }

// ErrBundle reports a JoinBundle that does not enrol this device.
var ErrBundle = errors.New("pairing: bundle does not enrol this device")

// Joined is what a completed pairing gives the device to write into its
// scope config.
type Joined struct {
	Root RootKey
	Node roster.NodeView
	// Hubs are the scope's valid hubs in preference order, from signed
	// records only; their HubLeafUrls and AppWebsocketUrls are what to dial.
	Hubs []roster.NodeView
	// HubCAPEM is the bundle's hub_ca_pem, read from the bundle bytes the admin
	// signature was verified over; empty when the bundle carries none.
	HubCAPEM []byte
}

// RootKey is roster.RootKey, repeated here for callers of this package.
type RootKey = roster.RootKey

// BundleContext is the signature context of a SignedJoinBundle.
const BundleContext = "thalmesh.v1.JoinBundle"

// Complete checks a SignedJoinBundle (contracts 1.7 step 6): it must be
// signed by the admin key the challenge named, under the root the challenge
// named; the admin's AdminRecord inside must chain to that root; the bundle's
// records must load as a roster with a scope record; this device's node
// record must be valid, signed by that same admin, and carry exactly its
// scope, node id, kind, identity key, NATS user and mailbox; and every hub
// of the scope record must be a valid signed hub record. The plain hub_urls
// list is never used.
func (j *Join) Complete(sb *thalmeshv1.SignedJoinBundle, nowUnixMs int64) (*Joined, error) {
	if j.challenge == nil {
		return nil, ErrBundle
	}
	var b thalmeshv1.JoinBundle
	if proto.Unmarshal(sb.GetBundle(), &b) != nil {
		return nil, ErrBundle
	}
	rootPub, err := idkey.ParsePublicKey(b.GetRootPublicKey())
	if err != nil || !bytesEqual(rootPub.KeyID(), j.challenge.GetRootKeyId()) {
		return nil, ErrBundle
	}
	adminID, _ := idkey.KeyIDFromBytes(j.challenge.GetAdminKeyId())
	if !bundleSignedBy(sb, &b, adminID) {
		return nil, ErrBundle
	}
	root := roster.RootKey{Scope: j.Request.GetScope(), PublicKey: rootPub}
	recs := append([]*thalmeshv1.SignedRecord{b.GetScopeRecord(), b.GetNodeRecord()}, b.GetAdminRecords()...)
	recs = append(recs, b.GetHubRecords()...)
	r, _ := roster.Load(root, recs, nowUnixMs)
	node, ok := r.Node(j.Request.GetNodeId())
	signer, _ := idkey.KeyIDFromBytes(b.GetNodeRecord().GetSignature().GetKeyId())
	if r.ScopeRecord() == nil || !ok || !r.IsAdmin(adminID) || signer != adminID || !j.matches(node.Record) {
		return nil, ErrBundle
	}
	// Every hub the ScopeRecord names must come with a valid signed record;
	// otherwise a relay could strip them and leave only unsigned URLs.
	hubs := r.Hubs()
	if len(hubs) == 0 || len(hubs) != len(r.ScopeRecord().GetHubs()) {
		return nil, ErrBundle
	}
	return &Joined{Root: root, Node: node, Hubs: hubs, HubCAPEM: b.GetHubCaPem()}, nil
}

// bundleSignedBy finds the AdminRecord for adminID in the bundle and checks
// the bundle signature under its key. Whether that admin is valid under the
// root is checked by the roster Load that follows.
func bundleSignedBy(sb *thalmeshv1.SignedJoinBundle, b *thalmeshv1.JoinBundle, adminID idkey.KeyID) bool {
	sig := sb.GetSignature()
	if sig.GetAlgorithm() != thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256 ||
		!bytesEqual(adminID, sig.GetKeyId()) {
		return false
	}
	for _, sr := range b.GetAdminRecords() {
		var a thalmeshv1.AdminRecord
		if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_ADMIN || proto.Unmarshal(sr.GetRecord(), &a) != nil {
			continue
		}
		pub, err := idkey.ParsePublicKey(a.GetAdminPublicKey())
		if err == nil && pub.KeyID() == adminID && pub.Verify(BundleContext, sb.GetBundle(), sig.GetValue()) {
			return true
		}
	}
	return false
}

func bytesEqual(id idkey.KeyID, b []byte) bool { return bytes.Equal(id[:], b) }

func (j *Join) matches(n *thalmeshv1.NodeRecord) bool {
	q := j.Request
	return n.GetScope() == q.GetScope() && n.GetNodeId() == q.GetNodeId() && n.GetKind() == q.GetKind() &&
		bytes.Equal(n.GetIdentityPublicKey(), q.GetIdentityPublicKey()) &&
		n.GetNatsUser() == q.GetNatsUser() && n.GetMailbox() == q.GetMailbox()
}

// checkRequest applies the token rules to a request.
func checkRequest(q *thalmeshv1.JoinRequest) error {
	ok := roster.ValidScope(q.GetScope()) && roster.ValidNodeID(q.GetNodeId()) &&
		len(q.GetDeviceNonce()) == NonceLen
	if _, err := idkey.ParsePublicKey(q.GetIdentityPublicKey()); err != nil {
		ok = false
	}
	switch q.GetKind() {
	case thalmeshv1.DeviceKind_DEVICE_KIND_NODE, thalmeshv1.DeviceKind_DEVICE_KIND_APP:
		ok = ok && roster.ValidMailbox(q.GetMailbox()) && roster.ValidNATSUser(q.GetNatsUser())
	default:
		ok = false
	}
	if !ok {
		return errors.New("pairing: bad join request")
	}
	return nil
}
