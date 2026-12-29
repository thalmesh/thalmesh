package roster

import (
	"bytes"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// adminPass applies A1 and A2 and returns every root-signed admin key, the
// candidates; A3 (not revoked) is applied after the revocation pass. A2
// refuses an admin record for the root's own key (it would let the root sign
// node records) and a nats_user that is not a user nkey. Of several records
// for one key the same one is kept everywhere (more fields set, then the
// smaller bytes); the others are listed under A2. Two admin keys with the
// same nats_user are both refused (A2).
func (l *loader) adminPass() map[idkey.KeyID]adminKey {
	best := map[idkey.KeyID]parsed{}
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_ADMIN] {
		a := p.msg.(*thalmeshv1.AdminRecord)
		pub, ok := signingKey(a.GetAdminPublicKey(), a.GetKeyId())
		switch {
		case !verifiedBy(p.sr, l.root.PublicKey):
			l.reject(p, "A1", "not signed by the scope root")
		case !ok:
			l.reject(p, "A2", "admin key or key_id invalid")
		case pub.KeyID() == l.root.PublicKey.KeyID():
			l.reject(p, "A2", "the scope root cannot also be an admin")
		case a.GetNatsUser() != "" && !ValidNATSUser(a.GetNatsUser()):
			l.reject(p, "A2", "nats_user is not a user nkey")
		default:
			if cur, seen := best[pub.KeyID()]; !seen || betterAdmin(p, cur) {
				if seen {
					l.reject(cur, "A2", "another record for the same admin key is kept")
				}
				best[pub.KeyID()] = p
			} else {
				l.reject(p, "A2", "another record for the same admin key is kept")
			}
		}
	}
	return l.uniqueAdminUsers(best)
}

// betterAdmin: the later issued_at (so the root can change an admin's
// record, e.g. its nats_user, by issuing a newer one), then more of label
// and nats_user set, then the smaller bytes.
func betterAdmin(a, b parsed) bool {
	ia, ib := a.msg.(*thalmeshv1.AdminRecord).GetIssuedAtUnixMs(), b.msg.(*thalmeshv1.AdminRecord).GetIssuedAtUnixMs()
	if ia != ib {
		return ia > ib
	}
	fa, fb := adminFields(a), adminFields(b)
	if fa != fb {
		return fa > fb
	}
	return bytes.Compare(a.sr.GetRecord(), b.sr.GetRecord()) < 0
}

func adminFields(p parsed) int {
	a := p.msg.(*thalmeshv1.AdminRecord)
	n := 0
	for _, f := range []string{a.GetLabel(), a.GetNatsUser()} {
		if f != "" {
			n++
		}
	}
	return n
}

// uniqueAdminUsers refuses (A2) every admin whose nats_user another admin
// also claims, and returns the rest. Admins the root has revoked do not
// count (only counting root revocations: V2-V4): they are out for good,
// so a new admin may reuse the NATS user of a root-revoked one without
// taking out both (and with them the revoked admin's counting revocations).
func (l *loader) uniqueAdminUsers(best map[idkey.KeyID]parsed) map[idkey.KeyID]adminKey {
	rootRevoked := l.rootRevokedKeys(best)
	count := map[string]int{}
	for id, p := range best {
		if u := p.msg.(*thalmeshv1.AdminRecord).GetNatsUser(); u != "" && !rootRevoked[id] {
			count[u]++
		}
	}
	out := map[idkey.KeyID]adminKey{}
	for id, p := range best {
		a := p.msg.(*thalmeshv1.AdminRecord)
		if u := a.GetNatsUser(); u != "" && count[u] > 1 && !rootRevoked[id] {
			l.reject(p, "A2", "nats_user shared with another admin")
			continue
		}
		pub, _ := signingKey(a.GetAdminPublicKey(), a.GetKeyId())
		out[id] = adminKey{record: a, pub: pub}
	}
	return out
}

// rejectAdmin lists a revoked admin's record under its rule.
func (l *loader) rejectAdmin(a adminKey, rule string) {
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_ADMIN] {
		if p.msg == a.record {
			l.reject(p, rule, "admin key revoked")
		}
	}
}

// nodePass applies N1-N3 per record, then N4 across records.
func (l *loader) nodePass() {
	var ok []parsed
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_NODE] {
		n := p.msg.(*thalmeshv1.NodeRecord)
		admin, isAdmin := l.r.admins[p.signer]
		id, _ := idkey.KeyIDFromBytes(n.GetKeyId())
		switch {
		case !isAdmin || !verifiedBy(p.sr, admin.pub):
			l.reject(p, "N1", "not signed by a valid admin")
		case !nodeFieldsOK(n):
			l.reject(p, "N2", "bad fields")
		case l.r.revoked[id] != nil:
			l.reject(p, "N3", "identity key revoked")
		default:
			ok = append(ok, p)
		}
	}
	for _, p := range l.resolveNodes(ok) {
		l.r.addNode(p.msg.(*thalmeshv1.NodeRecord))
	}
}

// resolveNodes applies N4. For one node id the latest enrolled_at wins (a
// re-enrolment); a tie between different records rejects them all. A key
// id, mailbox or NATS user claimed by two node ids rejects both claims.
func (l *loader) resolveNodes(ok []parsed) []parsed {
	latest := map[string][]parsed{}
	for _, p := range ok {
		n := p.msg.(*thalmeshv1.NodeRecord)
		cur := latest[n.GetNodeId()]
		switch {
		case len(cur) == 0 || n.GetEnrolledAtUnixMs() > cur[0].msg.(*thalmeshv1.NodeRecord).GetEnrolledAtUnixMs():
			for _, old := range cur {
				l.reject(old, "N4", "superseded by a later enrolment of %s", n.GetNodeId())
			}
			latest[n.GetNodeId()] = []parsed{p}
		case n.GetEnrolledAtUnixMs() == cur[0].msg.(*thalmeshv1.NodeRecord).GetEnrolledAtUnixMs():
			if !bytes.Equal(cur[0].sr.GetRecord(), p.sr.GetRecord()) {
				latest[n.GetNodeId()] = append(cur, p)
			}
		default:
			l.reject(p, "N4", "superseded by a later enrolment of %s", n.GetNodeId())
		}
	}
	var single []parsed
	for _, ps := range latest {
		if len(ps) > 1 {
			for _, p := range ps {
				l.reject(p, "N4", "two different records enrol %s at the same time", p.msg.(*thalmeshv1.NodeRecord).GetNodeId())
			}
			continue
		}
		single = append(single, ps[0])
	}
	return l.dropSharedClaims(single)
}

// dropSharedClaims rejects nodes that share a key id, mailbox or NATS user
// with another node id.
func (l *loader) dropSharedClaims(nodes []parsed) []parsed {
	count := map[string]int{}
	for _, p := range nodes {
		for _, c := range nodeClaims(p.msg.(*thalmeshv1.NodeRecord)) {
			count[c]++
		}
	}
	// A valid admin's NATS user is taken too: a node claiming it is
	// rejected, the admin stays.
	for _, a := range l.r.admins {
		if u := a.record.GetNatsUser(); u != "" {
			count["u:"+u]++
		}
	}
	// Every root-signed admin key id in hex (revoked or not) names an inbox:
	// a node's mailbox or a peer hub's node id equal to it is taken.
	for id := range l.r.known {
		count["i:"+id.String()]++
	}
	var out []parsed
	for _, p := range nodes {
		shared := false
		for _, c := range nodeClaims(p.msg.(*thalmeshv1.NodeRecord)) {
			shared = shared || count[c] > 1
		}
		if shared {
			l.reject(p, "N4", "key, inbox or NATS user shared with another node or admin")
			continue
		}
		out = append(out, p)
	}
	return out
}

// epochPass applies E1-E3 and keeps each node's newest key.
func (l *loader) epochPass() {
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY] {
		e := p.msg.(*thalmeshv1.EpochKeyRecord)
		node, isNode := l.r.nodes[e.GetNodeId()]
		switch {
		case !isNode || node.KeyID != p.signer || !verifiedBy(p.sr, node.PublicKey):
			l.reject(p, "E1", "not signed by the identity key of a valid node %q", e.GetNodeId())
		case !epochKeyOK(e):
			l.reject(p, "E2", "public key or epoch_key_id invalid")
		case e.GetCreatedAtUnixMs() <= 0 || e.GetCreatedAtUnixMs() > l.nowMs+SkewMs:
			l.reject(p, "E3", "created_at is not positive or is in the future")
		default:
			l.r.offerEpochKey(e)
		}
	}
}

// nodeClaims lists what a node claims in the scope's namespaces (N4), each
// once: its key, its inboxes (its mailbox, and for a hub with a peer user
// its node id: both name _INBOX_<x>.> prefixes, like an admin key id hex)
// and its NATS users (nats_user and peer user share one namespace).
func nodeClaims(n *thalmeshv1.NodeRecord) []string {
	c := []string{"k:" + string(n.GetKeyId())}
	if n.GetMailbox() != "" {
		c = append(c, "i:"+n.GetMailbox())
	}
	if n.GetPeerNatsUser() != "" && n.GetNodeId() != n.GetMailbox() {
		c = append(c, "i:"+n.GetNodeId())
	}
	if n.GetNatsUser() != "" {
		c = append(c, "u:"+n.GetNatsUser())
	}
	if n.GetPeerNatsUser() != "" && n.GetPeerNatsUser() != n.GetNatsUser() {
		c = append(c, "u:"+n.GetPeerNatsUser())
	}
	return c
}

// rootRevokedKeys returns the key ids of counting root revocations
// (contracts 1.4): signed by the root and passing V2-V4 (a 16-byte key id
// that is not the root's, and fields that match their patterns and the
// revoked node's record). best are the admin records that passed A1 and A2,
// whose node records V4 compares against.
func (l *loader) rootRevokedKeys(best map[idkey.KeyID]parsed) map[idkey.KeyID]bool {
	admins := map[idkey.KeyID]adminKey{}
	for id, p := range best {
		a := p.msg.(*thalmeshv1.AdminRecord)
		pub, _ := signingKey(a.GetAdminPublicKey(), a.GetKeyId())
		admins[id] = adminKey{record: a, pub: pub}
	}
	// The revocation pass checks V4 against the same admin set.
	l.fieldAdmins = admins
	out := map[idkey.KeyID]bool{}
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_REVOCATION] {
		if !verifiedBy(p.sr, l.root.PublicKey) {
			continue
		}
		rv := p.msg.(*thalmeshv1.RevocationRecord)
		id, ok := idkey.KeyIDFromBytes(rv.GetKeyId())
		if ok && id != l.root.PublicKey.KeyID() && l.revocationFieldsOK(rv, id, admins) {
			out[id] = true
		}
	}
	return out
}
