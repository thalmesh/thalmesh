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
		l.r.addNamed(r.rv)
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
// root-signed admin (V1), and what it says is well formed (V2-V4).
func (l *loader) checkRevocation(p parsed, candidates map[idkey.KeyID]adminKey) (revocation, bool) {
	rv := p.msg.(*thalmeshv1.RevocationRecord)
	r := revocation{p: p, rv: rv, byRoot: verifiedBy(p.sr, l.root.PublicKey)}
	if signer, ok := candidates[p.signer]; !r.byRoot && ok && verifiedBy(p.sr, signer.pub) {
		r.byAdmin = p.signer
	} else if !r.byRoot {
		l.reject(p, "V1", "not signed by the root or an admin")
		return r, false
	}
	id, rule, reason := l.revokedKey(rv)
	if rule != "" {
		l.reject(p, rule, "%s", reason)
		return r, false
	}
	r.target = id
	return r, true
}

// revokedKey applies V2-V4: a 16-byte key id (V2) that is not the root's
// (V3), and a node id, a NATS user and a mailbox that are empty or match
// their token patterns (V4). It returns the revoked key, or the rule the record breaks.
// It reads the record alone: no other record decides whether a revocation is
// well formed.
func (l *loader) revokedKey(rv *thalmeshv1.RevocationRecord) (id idkey.KeyID, rule, reason string) {
	id, ok := idkey.KeyIDFromBytes(rv.GetKeyId())
	switch {
	case !ok:
		return id, "V2", "key_id is not 16 bytes"
	case id == l.root.PublicKey.KeyID():
		return id, "V3", "the scope root cannot be revoked"
	case rv.GetNodeId() != "" && !ValidNodeID(rv.GetNodeId()):
		return id, "V4", "node_id is malformed"
	case rv.GetNatsUser() != "" && !ValidNATSUser(rv.GetNatsUser()):
		return id, "V4", "nats_user is malformed"
	case rv.GetMailbox() != "" && !ValidMailbox(rv.GetMailbox()):
		return id, "V4", "mailbox is malformed"
	}
	return id, "", ""
}

// better picks deterministically among valid revocations of the same key,
// so every reader shows the same one: a root-signed one first, then the one
// with more of node_id, nats_user and mailbox set, then the smaller record
// bytes.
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
