package main

import (
	"fmt"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// keptRevocation is a revocation the operator keeps, as it will be written.
type keptRevocation struct {
	flag, id string
	w        write
}

// keepRevocation re-issues a revocation of the revoked admin with k.
func (p *planner) keepRevocation(flag, id string, rv *thalmeshv1.RevocationRecord, k idkey.Signer) (write, error) {
	if err := onlyKnownFields(flag, id, rv); err != nil {
		return write{}, err
	}
	w, err := reissue(rv, k)
	if err == nil {
		p.keptRevs = append(p.keptRevs, keptRevocation{flag, id, w})
	}
	return w, err
}

// checkKeptRevocations refuses a kept revocation that would not count by
// itself, for instance because its mailbox is not the one of the revoked
// node (V4): the operator would believe the key is out, and the record could
// begin to count later, when the node's record is gone.
func (p *planner) checkKeptRevocations(plan []write) error {
	for _, kept := range p.keptRevs {
		key, err := idkey.ParseKeyID(contentName(kept.id))
		if err != nil {
			return fmt.Errorf("--%s %s: %w", kept.flag, kept.id, err)
		}
		var snap rosterdir.Snapshot
		for i, sr := range p.snap.Records {
			if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_REVOCATION || !revokes(sr, key) {
				snap.Keys, snap.Records = append(snap.Keys, p.snap.Keys[i]), append(snap.Records, sr)
			}
		}
		writes := []write{kept.w}
		for _, w := range plan {
			if w.rec.GetType() != thalmeshv1.RecordType_RECORD_TYPE_REVOCATION || !revokes(w.rec, key) {
				writes = append(writes, w)
			}
		}
		if !evaluate(p.root, snap, writes, p.now).IsRevoked(key) {
			return fmt.Errorf("--%s %s: this revocation would not count (its node id, NATS user or mailbox do not match the node record of that key here). If this run is offline, run it with the hubs first: a record may be missing here. Otherwise drop it, and revoke the key anew if it is to stay out", kept.flag, kept.id)
		}
	}
	return nil
}
