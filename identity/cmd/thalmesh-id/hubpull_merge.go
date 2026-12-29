package main

import (
	"bytes"
	"cmp"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

const (
	maxRecordBytes = 8 << 10 // the largest record a hub stores (contracts 1.5)
	maxClaimBytes  = 1 << 10 // the largest claim a hub stores (contracts 3.3)
	maxPending     = 1 << 16 // records of one hub that do not verify (yet)
)

// merger stores one hub's pages into the directory. Every record is
// verified once when it arrives; one whose signer's record has not arrived
// yet (a node record or revocation before its admin's) is held and tried
// again when the hub's roster is complete.
type merger struct {
	d       rosterdir.Dir
	keys    signerKeys
	held    map[string]bool // hashes of the good records the directory has
	pending []*thalmeshv1.SignedRecord
}

func newMerger(d rosterdir.Dir, root roster.RootKey) (*merger, error) {
	snap, err := d.Snapshot()
	if err != nil {
		return nil, err
	}
	m := &merger{d: d, keys: verifier(root, snap.Records), held: map[string]bool{}}
	for _, sr := range snap.Records {
		if m.keys.verifies(sr) { // else a hub's good copy may still replace it
			m.held[recordHash(sr)] = true
		}
	}
	return m, nil
}

// page is the fetcher's store callback.
func (m *merger) page(recs []*thalmeshv1.SignedRecord) error {
	for _, sr := range recs {
		if err := m.offer(sr); err != nil {
			return dirError{err}
		}
	}
	if len(m.pending) > maxPending {
		return errors.New("too many records that do not verify")
	}
	return nil
}

// finish tries the held records again, once: admin records verify under the
// root on arrival, so every admin key the hub has is known by now. What still
// does not verify is not stored.
func (m *merger) finish() error {
	todo := m.pending
	m.pending = nil
	for _, sr := range todo {
		if err := m.offer(sr); err != nil {
			return err
		}
	}
	return nil
}

func (m *merger) offer(sr *thalmeshv1.SignedRecord) error {
	h := recordHash(sr)
	if m.held[h] || len(sr.GetRecord()) > maxRecordBytes ||
		(sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM && proto.Size(sr) > maxClaimBytes) {
		return nil
	}
	key, ok := canonicalKey(sr)
	if !ok {
		return nil
	}
	if !m.keys.verifies(sr) {
		m.pending = append(m.pending, sr)
		return nil
	}
	m.keys.learn(sr)
	m.held[h] = true
	return m.store(key, sr)
}

// store puts a verified record under its own key when that is free or
// holds an older record, keeps an older one out (it loses anyway), and puts
// one that ties with the stored record under conflict.<hash> so the
// evaluation sees both (contracts 1.5). Two claims under one key at the same
// epoch say the same, so the stored one stays. Scope records of other versions go
// under scope.<version>, the S4 fallback. Two node records of one node by
// different signers are both kept: which signer counts is evaluation's
// question, so a revoked admin's newer record cannot hide a good one.
func (m *merger) store(key string, sr *thalmeshv1.SignedRecord) error {
	cur, err := m.d.Get(key)
	if err != nil {
		return m.d.Put(key, sr)
	}
	if bytes.Equal(cur.GetRecord(), sr.GetRecord()) && bytes.Equal(cur.GetSignature().GetKeyId(), sr.GetSignature().GetKeyId()) {
		if m.keys.verifies(cur) {
			return nil
		}
		return m.d.Put(key, sr) // the same record, but the stored copy is damaged
	}
	if !m.keys.verifies(cur) { // it does not count (now), so it must not keep out one that may
		if err := m.d.Put("conflict."+recordHash(cur), cur); err != nil {
			return err
		}
		return m.d.Put(key, sr)
	}
	otherSigner := sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_NODE &&
		!bytes.Equal(cur.GetSignature().GetKeyId(), sr.GetSignature().GetKeyId())
	isScope := sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_SCOPE
	switch order(sr, cur) {
	case 1:
		if isScope {
			if err := m.putFree(scopeVersionKey(cur), cur); err != nil {
				return err
			}
		}
		if otherSigner {
			if err := m.d.Put("conflict."+recordHash(cur), cur); err != nil {
				return err
			}
		}
		return m.d.Put(key, sr)
	case -1:
		if isScope {
			return m.putFree(scopeVersionKey(sr), sr)
		}
		if otherSigner {
			return m.d.Put("conflict."+recordHash(sr), sr)
		}
		return nil
	}
	if isScope {
		return m.putFree(scopeVersionKey(sr), sr)
	}
	if sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM {
		return nil
	}
	return m.d.Put("conflict."+recordHash(sr), sr)
}

// putFree puts sr under key, or under its conflict key when key holds
// another record.
func (m *merger) putFree(key string, sr *thalmeshv1.SignedRecord) error {
	if cur, err := m.d.Get(key); err == nil && !bytes.Equal(cur.GetRecord(), sr.GetRecord()) {
		key = "conflict." + recordHash(sr)
	}
	return m.d.Put(key, sr)
}

// order compares two records of one key by what makes one supersede the
// other: the scope version, the admin's issued_at, the node's enrolled_at,
// the claim's epoch (which uses all 64 bits).
func order(a, b *thalmeshv1.SignedRecord) int {
	if a.GetType() == thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM {
		return cmp.Compare(claimEpoch(a), claimEpoch(b))
	}
	return cmp.Compare(rank(a), rank(b))
}

func rank(sr *thalmeshv1.SignedRecord) int64 {
	switch sr.GetType() {
	case thalmeshv1.RecordType_RECORD_TYPE_SCOPE:
		var s thalmeshv1.ScopeRecord
		_ = proto.Unmarshal(sr.GetRecord(), &s)
		return int64(min(s.GetVersion(), 1<<62))
	case thalmeshv1.RecordType_RECORD_TYPE_ADMIN:
		var a thalmeshv1.AdminRecord
		_ = proto.Unmarshal(sr.GetRecord(), &a)
		return a.GetIssuedAtUnixMs()
	case thalmeshv1.RecordType_RECORD_TYPE_NODE:
		var n thalmeshv1.NodeRecord
		_ = proto.Unmarshal(sr.GetRecord(), &n)
		return n.GetEnrolledAtUnixMs()
	}
	return 0
}

// claimEpoch is a claim's epoch, 0 for a record that is not a claim.
func claimEpoch(sr *thalmeshv1.SignedRecord) uint64 {
	var c thalmeshv1.SchedulerClaim
	if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM || proto.Unmarshal(sr.GetRecord(), &c) != nil {
		return 0
	}
	return c.GetEpoch()
}

func scopeVersionKey(sr *thalmeshv1.SignedRecord) string {
	var s thalmeshv1.ScopeRecord
	_ = proto.Unmarshal(sr.GetRecord(), &s)
	return fmt.Sprintf("scope.%d", s.GetVersion())
}

// recordHash is 32 hex digits, the first 16 bytes of sha256(u8(type) ||
// record || signer key_id): the conflict key of contracts 1.5 (never over
// the signature value).
func recordHash(sr *thalmeshv1.SignedRecord) string {
	h := sha256.New()
	h.Write([]byte{byte(sr.GetType())})
	h.Write(sr.GetRecord())
	h.Write(sr.GetSignature().GetKeyId())
	return hex.EncodeToString(h.Sum(nil)[:16])
}
