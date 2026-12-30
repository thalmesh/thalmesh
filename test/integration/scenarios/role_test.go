package scenarios

import (
	"encoding/hex"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/kinds"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshdispatchv1"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshlocalv1"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

const (
	dispatcher = "dispatcher"
	planner    = "planner"
	standby    = "standby"
	worker     = "worker"
	program    = "dispatch" // the local client on each of the three nodes
)

// mailWait is longer than the hubs' ack_wait of 60 s (contracts 3.2). Mail normally takes about a second, but a revocation
// closes every leaf link of the scope for a moment, and mail handed out into a closing link comes again only after that.
const mailWait = 100 * time.Second

// Two nodes may hold the role "dispatcher"; the third is a host that a claim makes follow that role. No host client.
func roleBed(t *testing.T) (b *testbed.Bed, first, second, host *testbed.LocalClient) {
	t.Helper()
	holder := []testbed.ClientSpec{{Name: program, Roles: []string{dispatcher}}}
	b = testbed.StartWith(t, testbed.Options{Nodes: []testbed.NodeSpec{
		{ID: planner, Roles: []string{dispatcher}, Clients: holder},
		{ID: standby, Roles: []string{dispatcher}, Clients: holder},
		{ID: worker, Clients: []testbed.ClientSpec{{Name: program}}, Scheduler: dispatcher},
	}})
	return b, localClient(t, b, planner, program), localClient(t, b, standby, program), localClient(t, b, worker, program)
}

// A role is held by a local client through its agent, and mail to the role reaches the node that holds it, once,
// with the key id of its signer. Taking the role again ends the older epoch, a client without a grant takes
// nothing, a claim says whom a host follows, and a revoked holder loses the role without the 10-minute wait.
func TestRoleMailReachesTheHolderOfTheLease(t *testing.T) {
	b, first, second, host := roleBed(t)

	waitLease(t, host, thalmeshlocalv1.RoleLeaseState_ROLE_LEASE_STATE_NONE, "")
	if r := sendHeartbeat(t, host, 1); r.GetState() != thalmeshlocalv1.SendState_SEND_STATE_REJECTED || r.GetReason() != "no holder for role" {
		t.Fatalf("mail to a role that nobody holds must be rejected with a reason, got %v", r)
	}
	expectClaim(t, host, dispatcher, 1)

	epoch := takeRole(t, first)
	expectOutcome(t, second, 0, thalmeshlocalv1.RoleHoldOutcome_ROLE_HOLD_OUTCOME_NOT_HELD)
	expectNoGrant(t, b, first, epoch)
	waitLease(t, host, thalmeshlocalv1.RoleLeaseState_ROLE_LEASE_STATE_HELD, planner)
	deliverHeartbeat(t, b, host, first, 2)

	again := takeRole(t, first)
	if again <= epoch {
		t.Fatalf("taking the role again must raise the epoch: %d after %d", again, epoch)
	}
	expectOutcome(t, first, epoch, thalmeshlocalv1.RoleHoldOutcome_ROLE_HOLD_OUTCOME_NOT_HELD)

	if err := b.Claim(worker, "other-dispatcher"); err != nil {
		t.Fatal(err)
	}
	expectClaim(t, host, "other-dispatcher", 2)

	rec, err := b.Scope.Revocation(planner)
	if err != nil {
		t.Fatal(err)
	}
	if err := b.PutOnAllHubs(rec); err != nil {
		t.Fatal(err)
	}
	revoked := time.Now()
	after := takeRole(t, second, thalmeshlocalv1.RoleHoldOutcome_ROLE_HOLD_OUTCOME_NOT_HELD)
	t.Logf("%s took the role %s after the holder's revocation", standby, time.Since(revoked).Round(time.Millisecond))
	if after <= again {
		t.Fatalf("a takeover must raise the epoch: %d after %d", after, again)
	}
	waitLease(t, host, thalmeshlocalv1.RoleLeaseState_ROLE_LEASE_STATE_HELD, standby)
	deliverHeartbeat(t, b, host, second, 3)
}

func localClient(t *testing.T, b *testbed.Bed, node, name string) *testbed.LocalClient {
	t.Helper()
	c, err := b.LocalClient(b.Nodes[node], name)
	if err != nil {
		t.Fatal(err)
	}
	return c
}

// hold asks until the agent gives an answer that counts. After a start the hubs refuse to decide a role until they have
// read it from each other (about a minute), which the agent reports as NO_ANSWER; after a revocation NOT_HELD goes on
// until the agent has the record, so retry names the outcomes to ask again on.
func hold(t *testing.T, c *testbed.LocalClient, epoch uint64, retry ...thalmeshlocalv1.RoleHoldOutcome) *thalmeshlocalv1.RoleHoldResult {
	t.Helper()
	var last *thalmeshlocalv1.RoleHoldResult
	var err error
	testbed.Eventually(120*time.Second, func() bool {
		if last, err = c.Hold(dispatcher, epoch); err != nil {
			return false
		}
		for _, o := range append(retry, thalmeshlocalv1.RoleHoldOutcome_ROLE_HOLD_OUTCOME_NO_ANSWER) {
			if last.GetOutcome() == o {
				return false
			}
		}
		return true
	})
	if err != nil {
		t.Fatalf("role.hold with epoch %d on %s: %v", epoch, c.Node.ID, err)
	}
	return last
}

// takeRole takes the role with a new epoch and returns it. retry is for the take after a revocation (see hold).
func takeRole(t *testing.T, c *testbed.LocalClient, retry ...thalmeshlocalv1.RoleHoldOutcome) uint64 {
	t.Helper()
	r := hold(t, c, 0, retry...)
	if r.GetOutcome() != thalmeshlocalv1.RoleHoldOutcome_ROLE_HOLD_OUTCOME_HELD || r.GetEpoch() == 0 {
		t.Fatalf("%s must get the role, got %v", c.Node.ID, r)
	}
	return r.GetEpoch()
}

func expectOutcome(t *testing.T, c *testbed.LocalClient, epoch uint64, want thalmeshlocalv1.RoleHoldOutcome) {
	t.Helper()
	if r := hold(t, c, epoch); r.GetOutcome() != want {
		t.Fatalf("role.hold with epoch %d on %s: want %s, got %v", epoch, c.Node.ID, want, r)
	}
}

// expectNoGrant asks for the role as the host client of the holder's node, which was not given it: no answer, and the
// holder's lease goes on at its epoch, which a take would have ended.
func expectNoGrant(t *testing.T, b *testbed.Bed, holder *testbed.LocalClient, epoch uint64) {
	t.Helper()
	other := localClient(t, b, holder.Node.ID, "host")
	if _, err := other.Roster(); err != nil { // the client is connected and the agent answers it
		t.Fatal(err)
	}
	if r, err := other.Hold(dispatcher, 0); err == nil {
		t.Fatalf("a client without the role in its config got an answer to role.hold: %v", r)
	}
	r := hold(t, holder, epoch)
	if r.GetOutcome() != thalmeshlocalv1.RoleHoldOutcome_ROLE_HOLD_OUTCOME_HELD || r.GetEpoch() != epoch {
		t.Fatalf("the holder's renewal of epoch %d: %v", epoch, r)
	}
}

func waitLease(t *testing.T, c *testbed.LocalClient, state thalmeshlocalv1.RoleLeaseState, holder string) {
	t.Helper()
	var last *thalmeshlocalv1.RoleLease
	var err error
	if !testbed.Eventually(60*time.Second, func() bool {
		last, err = c.Lease(dispatcher)
		return err == nil && last.GetState() == state && last.GetHolderNode() == holder
	}) {
		t.Fatalf("%s must see the role %s, holder %q; got %v (%v)", c.Node.ID, state, holder, last, err)
	}
}

// expectClaim waits until the host's own agent names role as the one the host follows.
func expectClaim(t *testing.T, host *testbed.LocalClient, role string, epoch uint64) {
	t.Helper()
	var view *thalmeshlocalv1.RosterView
	var err error
	if !testbed.Eventually(60*time.Second, func() bool {
		if view, err = host.Roster(); err != nil || !view.GetClaimsKnown() || len(view.GetClaims()) != 1 {
			return false
		}
		c := view.GetClaims()[0]
		return c.GetHostNode() == host.Node.ID && c.GetSchedulerRole() == role && c.GetEpoch() == epoch && !c.GetConflict()
	}) {
		t.Fatalf("%s must follow %s by its claim of epoch %d; got claims %v, known %v (%v)", host.Node.ID, role, epoch, view.GetClaims(), view.GetClaimsKnown(), err)
	}
}

// sendHeartbeat sends a heartbeat to the role; mark goes in as its claim epoch, to tell one message from another.
func sendHeartbeat(t *testing.T, from *testbed.LocalClient, mark uint64) *thalmeshlocalv1.SendResult {
	t.Helper()
	to := &thalmeshv1.Destination{Target: &thalmeshv1.Destination_Role{Role: dispatcher}}
	r, err := from.Send(to, &thalmeshdispatchv1.Heartbeat{SchedulerRole: dispatcher, ClaimEpoch: mark})
	if err != nil {
		t.Fatal(err)
	}
	return r
}

// deliverHeartbeat sends one heartbeat to the role and checks that the holder's client gets exactly that one, once,
// signed with the key the roster names for the sender, and that the sender's agent sees the end-to-end ack.
func deliverHeartbeat(t *testing.T, b *testbed.Bed, from, holder *testbed.LocalClient, mark uint64) {
	t.Helper()
	sent := sendHeartbeat(t, from, mark)
	if sent.GetState() != thalmeshlocalv1.SendState_SEND_STATE_QUEUED {
		t.Fatalf("mail to the role held by %s: want QUEUED, got %v", holder.Node.ID, sent)
	}
	since := time.Now()
	in, err := holder.Receive(mailWait)
	if err != nil || in == nil {
		phase, perr := from.Phase(sent.GetEnvelopeId())
		t.Fatalf("%s holds the role and got no mail within %s (%v); the sender's agent says %s (%v); %s",
			holder.Node.ID, mailWait, err, phase, perr, b.RoleMail(dispatcher))
	}
	t.Logf("mail to the role reached %s after %s; %s", holder.Node.ID, time.Since(since).Round(time.Millisecond), b.RoleMail(dispatcher))
	msg, err := kinds.Decode(in.Body)
	if err != nil {
		t.Fatal(err)
	}
	beat, ok := msg.(*thalmeshdispatchv1.Heartbeat)
	if !ok || beat.GetClaimEpoch() != mark || in.Body.GetNode() != from.Node.ID ||
		in.Body.GetDestination().GetRole() != dispatcher || hex.EncodeToString(in.Body.GetEnvelopeId()) != hex.EncodeToString(sent.GetEnvelopeId()) {
		t.Fatalf("%s got another message than the one sent: %v", holder.Node.ID, in.Body)
	}
	if want := keyIDOf(t, holder, from.Node.ID); in.SignerKeyID != want {
		t.Fatalf("signer key id %q, the roster names %q for %s", in.SignerKeyID, want, from.Node.ID)
	}
	if !testbed.Eventually(30*time.Second, func() bool {
		phase, err := from.Phase(sent.GetEnvelopeId())
		return err == nil && phase == thalmeshlocalv1.EnvelopePhase_ENVELOPE_PHASE_ACKED
	}) {
		t.Fatalf("%s's agent did not report the end-to-end ack", from.Node.ID)
	}
	expectNoMail(t, holder)
}

func expectNoMail(t *testing.T, c *testbed.LocalClient) {
	t.Helper()
	in, err := c.Receive(3 * time.Second)
	if err != nil {
		t.Fatal(err)
	}
	if in != nil {
		t.Fatalf("%s must get no further mail, got %v", c.Node.ID, in.Body)
	}
}

// keyIDOf is the key id of a node's identity key as c's agent has it in the verified roster; never empty.
func keyIDOf(t *testing.T, c *testbed.LocalClient, node string) string {
	t.Helper()
	view, err := c.Roster()
	if err != nil {
		t.Fatal(err)
	}
	for _, n := range view.GetNodes() {
		if n.GetNode() == node && len(n.GetIdentityKeyId()) == 16 {
			return hex.EncodeToString(n.GetIdentityKeyId())
		}
	}
	t.Fatalf("%s's roster view has no key id for %s", c.Node.ID, node)
	return ""
}
