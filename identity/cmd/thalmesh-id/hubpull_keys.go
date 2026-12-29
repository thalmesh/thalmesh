package main

import (
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// canonicalKey is the directory key of a record (contracts 1.5), for the
// types a pull stores: epoch key records are not among them.
func canonicalKey(sr *thalmeshv1.SignedRecord) (string, bool) {
	signer, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId())
	if !ok {
		return "", false
	}
	switch sr.GetType() {
	case thalmeshv1.RecordType_RECORD_TYPE_SCOPE:
		return rosterdir.ScopeKey(), true
	case thalmeshv1.RecordType_RECORD_TYPE_ADMIN:
		var a thalmeshv1.AdminRecord
		id, ok := recordKeyID(sr, &a, a.GetKeyId)
		return rosterdir.AdminKey(id), ok
	case thalmeshv1.RecordType_RECORD_TYPE_NODE:
		var n thalmeshv1.NodeRecord
		err := proto.Unmarshal(sr.GetRecord(), &n)
		return rosterdir.NodeKey(n.GetNodeId()), err == nil && roster.ValidNodeID(n.GetNodeId())
	case thalmeshv1.RecordType_RECORD_TYPE_REVOCATION:
		var rv thalmeshv1.RevocationRecord
		id, ok := recordKeyID(sr, &rv, rv.GetKeyId)
		return rosterdir.RevokedKey(id, signer, sr.GetRecord()), ok
	case thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM:
		var c thalmeshv1.SchedulerClaim
		if proto.Unmarshal(sr.GetRecord(), &c) != nil || !roster.ClaimFieldsOK(&c) {
			return "", false
		}
		return rosterdir.ClaimKey(c.GetHostNodeId(), signer, c.GetSchedulerRole()), true
	}
	return "", false
}

// recordScope is the scope a record of a type that a pull stores names.
func recordScope(sr *thalmeshv1.SignedRecord) (string, bool) {
	var m interface {
		proto.Message
		GetScope() string
	}
	switch sr.GetType() {
	case thalmeshv1.RecordType_RECORD_TYPE_SCOPE:
		m = &thalmeshv1.ScopeRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_ADMIN:
		m = &thalmeshv1.AdminRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_NODE:
		m = &thalmeshv1.NodeRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_REVOCATION:
		m = &thalmeshv1.RevocationRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM:
		m = &thalmeshv1.SchedulerClaim{}
	default:
		return "", false
	}
	if proto.Unmarshal(sr.GetRecord(), m) != nil {
		return "", false
	}
	return m.GetScope(), true
}

// recordKeyID decodes sr into m and reads its key_id field.
func recordKeyID(sr *thalmeshv1.SignedRecord, m proto.Message, keyID func() []byte) (idkey.KeyID, bool) {
	if proto.Unmarshal(sr.GetRecord(), m) != nil {
		return idkey.KeyID{}, false
	}
	return idkey.KeyIDFromBytes(keyID())
}
