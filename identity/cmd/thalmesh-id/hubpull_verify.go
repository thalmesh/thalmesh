package main

import (
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// signerKeys are the keys a pulled record may be signed with, by record
// type: the root signs scope and admin records, the root or a root-signed
// admin (revoked or not: what it signed still matters to the evaluation)
// signs node records and revocations, and such an admin alone signs scheduler
// claims. Replies are not proof: a record that
// verifies under none of them is not stored. Epoch key records are signed by
// nodes, hubs included, and planning a revocation never reads them, so they
// verify under no key here: a hub cannot fill the directory with its own.
//
// verifies also checks what evaluation checks first (R1): the scope and the
// signature algorithm, which no signature covers. A record that evaluation
// refuses must not take the place of a good one.
type signerKeys struct {
	scope  string
	root   idkey.PublicKey
	admins map[idkey.KeyID]idkey.PublicKey
}

func verifier(root roster.RootKey, recs []*thalmeshv1.SignedRecord) signerKeys {
	k := signerKeys{scope: root.Scope, root: root.PublicKey, admins: map[idkey.KeyID]idkey.PublicKey{}}
	for _, sr := range recs {
		if k.verifies(sr) {
			k.learn(sr)
		}
	}
	return k
}

// learn takes the key a verified admin record names.
func (k signerKeys) learn(sr *thalmeshv1.SignedRecord) {
	var a thalmeshv1.AdminRecord
	if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_ADMIN || proto.Unmarshal(sr.GetRecord(), &a) != nil {
		return
	}
	if pub, err := idkey.ParsePublicKey(a.GetAdminPublicKey()); err == nil {
		k.admins[pub.KeyID()] = pub
	}
}

func (k signerKeys) verifies(sr *thalmeshv1.SignedRecord) bool {
	if scope, ok := recordScope(sr); !ok || scope != k.scope {
		return false // an admin key may be in use in another scope too
	}
	switch sr.GetType() {
	case thalmeshv1.RecordType_RECORD_TYPE_SCOPE, thalmeshv1.RecordType_RECORD_TYPE_ADMIN:
		return signedBy(sr, k.root)
	case thalmeshv1.RecordType_RECORD_TYPE_NODE, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION:
		return signedBy(sr, k.root) || k.byAdmin(sr)
	case thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM:
		return k.byAdmin(sr)
	}
	return false
}

func (k signerKeys) byAdmin(sr *thalmeshv1.SignedRecord) bool {
	id, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId())
	if !ok {
		return false
	}
	pub, ok := k.admins[id]
	return ok && signedBy(sr, pub)
}

func signedBy(sr *thalmeshv1.SignedRecord, pub idkey.PublicKey) bool {
	id, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId())
	return ok && id == pub.KeyID() && sr.GetSignature().GetAlgorithm() == thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256 &&
		pub.Verify(roster.RecordContext, roster.SignatureInput(sr.GetType(), sr.GetRecord()), sr.GetSignature().GetValue())
}
