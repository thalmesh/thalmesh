package pairing

import (
	"bytes"
	"crypto/rand"
	"errors"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// Approval is the approver side of one pairing.
type Approval struct {
	Commitment []byte
	Challenge  *thalmeshv1.JoinChallenge
}

// Begin stores C and builds the challenge from a fresh nonce, the key id of
// the scope root the device will be enrolled under, and the key id of the
// approving admin, which will sign the bundle.
func Begin(commitment []byte, root, admin idkey.KeyID) (*Approval, error) {
	if len(commitment) != 32 {
		return nil, errors.New("pairing: commitment must be 32 bytes")
	}
	n := make([]byte, NonceLen)
	if _, err := rand.Read(n); err != nil {
		return nil, err
	}
	ch := &thalmeshv1.JoinChallenge{ApproverNonce: n, RootKeyId: root[:], AdminKeyId: admin[:]}
	return &Approval{Commitment: bytes.Clone(commitment), Challenge: ch}, nil
}

// ErrReveal reports an R that does not open the commitment.
var ErrReveal = errors.New("pairing: request does not match the commitment")

// Finish refuses r unless it opens the commitment, parses it and returns it
// with the SAS to show. Nothing is signed before the human confirms.
func (a *Approval) Finish(r []byte) (*thalmeshv1.JoinRequest, string, error) {
	if !bytes.Equal(Commitment(r), a.Commitment) {
		return nil, "", ErrReveal
	}
	var q thalmeshv1.JoinRequest
	if err := proto.Unmarshal(r, &q); err != nil {
		return nil, "", err
	}
	if err := checkRequest(&q); err != nil {
		return nil, "", err
	}
	return &q, SAS(r, a.Challenge), nil
}

// Grant is what the approver adds when it signs: roles and hub URLs come
// from its flags, never from defaults.
type Grant struct {
	RolesAllowed     []string
	HubLeafURLs      []string
	AppWebSocketURLs []string
	// PeerNatsUser is the hub's peer user (hubs only, contracts 3.3).
	PeerNatsUser     string
	EnrolledAtUnixMs int64
}

// NodeRecord signs the NodeRecord for a confirmed request.
func NodeRecord(admin idkey.Signer, q *thalmeshv1.JoinRequest, g Grant) (*thalmeshv1.SignedRecord, error) {
	pub, err := idkey.ParsePublicKey(q.GetIdentityPublicKey())
	if err != nil {
		return nil, err
	}
	id := pub.KeyID()
	return roster.Sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
		Scope:             q.GetScope(),
		NodeId:            q.GetNodeId(),
		Kind:              q.GetKind(),
		IdentityPublicKey: q.GetIdentityPublicKey(),
		KeyId:             id[:],
		Mailbox:           q.GetMailbox(),
		NatsUser:          q.GetNatsUser(),
		RolesAllowed:      g.RolesAllowed,
		HubLeafUrls:       g.HubLeafURLs,
		AppWebsocketUrls:  g.AppWebSocketURLs,
		PeerNatsUser:      g.PeerNatsUser,
		EnrolledAtUnixMs:  g.EnrolledAtUnixMs,
	})
}

// Errors of CheckRequest.
var (
	ErrOtherScope = errors.New("pairing: request is for another scope")
	ErrNodeExists = errors.New("pairing: node id already enrolled; re-enrolment not asked for")
	ErrClaimTaken = errors.New("pairing: identity key, mailbox or NATS user already enrolled elsewhere or revoked")
	ErrSameKey    = errors.New("pairing: re-enrolment with the key already enrolled")
)

// CheckRequest is the approver's check of a confirmed request against its
// own roster: the scope must be the roster's; the node id must not be
// enrolled yet unless reEnrol is set (and then with a new key); and the
// identity key, mailbox and NATS user must not be revoked or claimed by
// another node, because two nodes sharing a claim are both rejected (N4) and
// a copied claim would evict the node that holds it. For a re-enrolment it
// returns the existing node, whose identity key the approver revokes in the
// same operation (ReEnrolRevocation).
func CheckRequest(r *roster.Roster, q *thalmeshv1.JoinRequest, reEnrol bool) (*roster.NodeView, error) {
	if q.GetScope() != r.Scope() {
		return nil, ErrOtherScope
	}
	pub, err := idkey.ParsePublicKey(q.GetIdentityPublicKey())
	if err != nil {
		return nil, err
	}
	old, exists := r.Node(q.GetNodeId())
	switch {
	case exists && !reEnrol:
		return nil, ErrNodeExists
	case exists && old.KeyID == pub.KeyID():
		return nil, ErrSameKey
	case claimTaken(r, q, pub.KeyID()):
		return nil, ErrClaimTaken
	case !exists:
		return nil, nil
	}
	return &old, nil
}

// inboxClash: the request's mailbox or node id names an inbox node n
// holds (its mailbox, or its node id when it is a hub with a peer user).
func inboxClash(n *thalmeshv1.NodeRecord, q *thalmeshv1.JoinRequest) bool {
	held := []string{n.GetMailbox()}
	if n.GetPeerNatsUser() != "" {
		held = append(held, n.GetNodeId())
	}
	return slices.Contains(held, q.GetMailbox()) || slices.Contains(held, q.GetNodeId())
}

// claimTaken reports whether another node holds the key, mailbox or NATS
// user of q (as its NATS user or its peer user), an admin holds the NATS
// user, or a revocation names one of them.
func claimTaken(r *roster.Roster, q *thalmeshv1.JoinRequest, id idkey.KeyID) bool {
	if r.IsRevoked(id) {
		return true
	}
	for _, n := range r.Nodes() {
		if n.Record.GetNodeId() == q.GetNodeId() {
			continue // the node being re-enrolled
		}
		if n.KeyID == id || n.Record.GetNatsUser() == q.GetNatsUser() || n.Record.GetPeerNatsUser() == q.GetNatsUser() ||
			inboxClash(n.Record, q) {
			return true
		}
	}
	// Mailboxes, admin key ids in hex and peer hubs' node ids are one inbox
	// namespace (N4); the joiner may become a hub, so its node id counts too.
	if r.InboxOfAdmin(q.GetMailbox()) || r.InboxOfAdmin(q.GetNodeId()) {
		return true
	}
	// NATS users, peer users and admin users share one namespace (N4).
	if slices.Contains(r.AdminNATSUsers(), q.GetNatsUser()) {
		return true
	}
	for _, rv := range r.Revocations() {
		if rv.GetMailbox() == q.GetMailbox() || rv.GetNatsUser() == q.GetNatsUser() {
			return true
		}
	}
	return false
}

// ReEnrolRevocation revokes the identity key of a node being re-enrolled,
// and names its NATS user and mailbox, for the check of new devices.
func ReEnrolRevocation(admin idkey.Signer, old roster.NodeView, atUnixMs int64) (*thalmeshv1.SignedRecord, error) {
	return roster.Sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: old.Record.GetScope(), KeyId: old.KeyID[:], NodeId: old.Record.GetNodeId(),
		Reason: thalmeshv1.RevocationReason_REVOCATION_REASON_RETIRED, RevokedAtUnixMs: atUnixMs,
		NatsUser: old.Record.GetNatsUser(), Mailbox: old.Record.GetMailbox(),
	})
}

// Bundle assembles the JoinBundle and signs it with the approving admin,
// the key the challenge named. records must hold the scope record, the
// admin records that make the node and hub records valid (the approving
// admin's among them), and the hub node records; Bundle sorts them into
// their fields by type. hubCAPEM, when set, is the hub CA in PEM; it is signed
// with the rest of the bundle.
func Bundle(admin idkey.Signer, root idkey.PublicKey, node *thalmeshv1.SignedRecord, records []*thalmeshv1.SignedRecord, caHint string, hubCAPEM []byte) (*thalmeshv1.SignedJoinBundle, error) {
	b := &thalmeshv1.JoinBundle{NodeRecord: node, RootPublicKey: root.Bytes(), CaCertPathHint: caHint, HubCaPem: hubCAPEM}
	for _, r := range records {
		switch r.GetType() {
		case thalmeshv1.RecordType_RECORD_TYPE_SCOPE:
			b.ScopeRecord = r
		case thalmeshv1.RecordType_RECORD_TYPE_ADMIN:
			b.AdminRecords = append(b.AdminRecords, r)
		case thalmeshv1.RecordType_RECORD_TYPE_NODE:
			b.HubRecords = append(b.HubRecords, r)
		}
	}
	raw, err := proto.MarshalOptions{Deterministic: true}.Marshal(b)
	if err != nil {
		return nil, err
	}
	sig, err := idkey.SignNormalized(admin, BundleContext, raw)
	if err != nil {
		return nil, err
	}
	id := admin.PublicKey().KeyID()
	return &thalmeshv1.SignedJoinBundle{Bundle: raw, Signature: &thalmeshv1.Signature{
		Algorithm: thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256,
		KeyId:     id[:],
		Value:     sig,
	}}, nil
}
