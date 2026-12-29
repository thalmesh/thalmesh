package vectors

import (
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

func claim(signer idkey.Signer, host, role string, epoch uint64, issuedAt int64) *thalmeshv1.SignedRecord {
	return sign(signer, thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM, &thalmeshv1.SchedulerClaim{
		Scope: Scope, HostNodeId: host, SchedulerRole: role, Epoch: epoch, IssuedAtUnixMs: issuedAt,
	})
}

// schedulerClaims: node-a moves to another scheduler, node-b is in conflict
// above a good lower claim, app-c is released by a claim without a role that
// two admins signed at different times; and one record per claim rule.
func schedulerClaims() *recs {
	root, admin, admin2 := Key("root"), Key("admin-1"), Key("admin-2")
	r := base()
	r.add(adminRecord(root, admin2))
	r.bad("C4", claim(admin, "node-a", "dispatcher", 1, Now-300))
	r.add(claim(admin, "node-a", "other-scheduler", 2, Now-400)) // an earlier issued_at does not matter
	r.bad("C4", claim(admin, "node-b", "dispatcher", 6, Now-300))
	r.bad("C4", claim(admin, "node-b", "dispatcher", 7, Now-200))
	r.bad("C4", claim(admin2, "node-b", "other-scheduler", 7, Now-100))
	r.bad("C4", claim(admin, "app-c", "dispatcher", 1, Now-300))
	r.add(claim(admin, "app-c", "", 2, Now-200))
	r.add(claim(admin2, "app-c", "", 2, Now-100))
	// Epochs above the winners, so a rule that is not applied shows.
	r.bad("C1", claim(root, "node-a", "dispatcher", 9, Now))
	r.bad("C1", claim(Key("node-a"), "node-a", "dispatcher", 9, Now))
	r.bad("C2", claim(admin, "node-a", "Not A Role", 9, Now))
	r.bad("C2", claim(admin, "Not A Node", "dispatcher", 9, Now))
	r.bad("C2", claim(admin, "node-a", "dispatcher", 0, Now))
	r.bad("C3", claim(admin, "node-x", "dispatcher", 1, Now))
	raw := marshal(&thalmeshv1.SchedulerClaim{Scope: Scope, HostNodeId: "node-a", SchedulerRole: "dispatcher", Epoch: 9})
	r.bad("R1", signRaw(admin, thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM, invalidUTF8(raw, "dispatcher")))
	return r
}

// claimsAfterRevocation: the root revokes admin-1, so its higher claims go and
// admin-2's stay; node-b's claim goes with the node.
func claimsAfterRevocation() *recs {
	root, admin, admin2 := Key("root"), Key("admin-1"), Key("admin-2")
	r := base()
	r.intend = map[int]string{1: "A3", 2: "N1", 3: "N1", 4: "N1", 7: "E1"}
	r.add(adminRecord(root, admin2))
	r.add(revocation(root, admin, ""))
	r.add(sign(admin2, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-a", Now-100, "hub")))
	r.bad("N3", sign(admin2, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-b", Now-100)))
	r.add(revocation(admin2, Key("node-b"), "node-b"))
	r.add(claim(admin2, "node-a", "dispatcher", 3, Now-300))
	r.bad("C1", claim(admin, "node-a", "other-scheduler", 4, Now-200))
	r.bad("C3", claim(admin2, "node-b", "dispatcher", 1, Now-300))
	return r
}
