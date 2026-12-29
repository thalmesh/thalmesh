package roster

import (
	"bytes"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// revocation is a revocation record that passed V1-V4 on its own, with who
// signed it.
type revocation struct {
	p       parsed
	rv      *thalmeshv1.RevocationRecord
	target  idkey.KeyID
	byRoot  bool
	byAdmin idkey.KeyID
}

// revocationPass applies V1-V4 (SPEC.md 2.1) and then A3:
//   - root revocations always count; the root itself cannot be revoked;
//   - a revocation of an admin key by an admin the root has not revoked
//     counts and is never undone, so two admins revoking each other are
//     both out;
//   - any other admin-signed revocation counts only if its signer is a
//     valid admin after the two steps above (a since-revoked admin's
//     revocations are ignored, like everything else it signed).
func (l *loader) revocationPass(candidates map[idkey.KeyID]adminKey) {
	var revs []revocation
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_REVOCATION] {
		if r, ok := l.checkRevocation(p, candidates); ok {
			revs = append(revs, r)
		}
	}
	rootRevoked := map[idkey.KeyID]bool{}
	for _, r := range revs {
		if r.byRoot {
			rootRevoked[r.target] = true
		}
	}
	revokedAdmin := map[idkey.KeyID]bool{}
	for _, r := range revs {
		_, targetIsAdmin := candidates[r.target]
		if targetIsAdmin && (r.byRoot || !rootRevoked[r.byAdmin]) {
			revokedAdmin[r.target] = true
		}
	}
	for _, r := range revs {
		_, targetIsAdmin := candidates[r.target]
		// Admin-on-admin revocations were settled above; any other one needs
		// a signer that is still a valid admin.
		counts := r.byRoot || targetIsAdmin && !rootRevoked[r.byAdmin] || !revokedAdmin[r.byAdmin]
		if !counts {
			l.reject(r.p, "V1", "signed by an admin that is revoked")
			continue
		}
		if cur, ok := l.revokedBy[r.target]; !ok || better(r, cur) {
			l.revokedBy[r.target] = r
			l.r.revoked[r.target] = r.rv
		}
	}
	for id, a := range candidates {
		if l.r.revoked[id] != nil {
			l.rejectAdmin(a, "A3")
		}
	}
}

// checkRevocation applies V1-V4 to one record: signed by the root or by a
// root-signed admin (V1), a 16-byte key id (V2) that is not the root's (V3),
// and NATS user and mailbox fields that match their token patterns and the
// revoked key's node record where one is present (V4).
func (l *loader) checkRevocation(p parsed, candidates map[idkey.KeyID]adminKey) (revocation, bool) {
	rv := p.msg.(*thalmeshv1.RevocationRecord)
	r := revocation{p: p, rv: rv, byRoot: verifiedBy(p.sr, l.root.PublicKey)}
	if signer, ok := candidates[p.signer]; !r.byRoot && ok && verifiedBy(p.sr, signer.pub) {
		r.byAdmin = p.signer
	} else if !r.byRoot {
		l.reject(p, "V1", "not signed by the root or an admin")
		return r, false
	}
	id, ok := idkey.KeyIDFromBytes(rv.GetKeyId())
	switch {
	case !ok:
		l.reject(p, "V2", "key_id is not 16 bytes")
		return r, false
	case id == l.root.PublicKey.KeyID():
		l.reject(p, "V3", "the scope root cannot be revoked")
		return r, false
	case !l.revocationFieldsOK(rv, id, l.fieldAdmins):
		l.reject(p, "V4", "nats_user, mailbox or node_id do not match the revoked node")
		return r, false
	}
	r.target = id
	return r, true
}

// revocationFieldsOK: non-empty nats_user and mailbox match their token
// patterns, and when a node record signed by a root-signed admin carries the
// revoked key, node_id, nats_user and mailbox equal one such record's
// (empty fields are allowed: they name nothing). admins is every root-signed
// admin that passed A1 and A2's per-record checks, the same set for the
// A2 exemption and for the revocation pass.
func (l *loader) revocationFieldsOK(rv *thalmeshv1.RevocationRecord, id idkey.KeyID, admins map[idkey.KeyID]adminKey) bool {
	if rv.GetNatsUser() != "" && !ValidNATSUser(rv.GetNatsUser()) || rv.GetMailbox() != "" && !ValidMailbox(rv.GetMailbox()) {
		return false
	}
	matched, seen := false, false
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_NODE] {
		n := p.msg.(*thalmeshv1.NodeRecord)
		signer, ok := admins[p.signer]
		nid, nidOK := idkey.KeyIDFromBytes(n.GetKeyId())
		if !nidOK || nid != id || !ok || !verifiedBy(p.sr, signer.pub) {
			continue
		}
		seen = true
		matched = matched || sameOrEmpty(rv.GetNodeId(), n.GetNodeId()) &&
			sameOrEmpty(rv.GetNatsUser(), n.GetNatsUser()) && sameOrEmpty(rv.GetMailbox(), n.GetMailbox())
	}
	return !seen || matched
}

func sameOrEmpty(field, want string) bool { return field == "" || field == want }

// better picks deterministically among valid revocations of the same key,
// so every reader shows the hubs the same NATS user and mailbox: a
// root-signed one first, then the one with more of node_id, nats_user and
// mailbox set, then the smaller record bytes.
func better(a, b revocation) bool {
	if a.byRoot != b.byRoot {
		return a.byRoot
	}
	if fa, fb := setFields(a.rv), setFields(b.rv); fa != fb {
		return fa > fb
	}
	return bytes.Compare(a.p.sr.GetRecord(), b.p.sr.GetRecord()) < 0
}

func setFields(rv *thalmeshv1.RevocationRecord) int {
	n := 0
	for _, f := range []string{rv.GetNodeId(), rv.GetNatsUser(), rv.GetMailbox()} {
		if f != "" {
			n++
		}
	}
	return n
}
