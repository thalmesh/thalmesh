package testbed

import (
	"context"
	"errors"
	"fmt"
	"time"

	"github.com/nats-io/nats.go"
	"github.com/nats-io/nats.go/jetstream"
	"github.com/thalmesh/thalmesh-messaging/go/kinds"
	"github.com/thalmesh/thalmesh-messaging/go/subjects"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshlocalv1"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"
)

// localTimeout is longer than the agent needs to ask a hub, store a lease and read it back.
const localTimeout = 15 * time.Second

// LocalClient is a local program on a node that a scenario drives itself. It speaks the LOCAL API (local.proto) with
// its node's server, under the permissions the agent gave it.
type LocalClient struct {
	Node *Node
	Name string
	nc   *nats.Conn
	js   jetstream.JetStream
}

// Incoming is one Body from LOCAL_IN and the key id that signed it, as the agent wrote it into the header.
type Incoming struct {
	Body        *thalmeshv1.Body
	SignerKeyID string
}

// LocalClient connects as a client of node's config: one of its ClientSpecs, or "host". It is closed with the test.
func (b *Bed) LocalClient(n *Node, name string) (*LocalClient, error) {
	nc, err := n.dial(name)
	if err != nil {
		return nil, fmt.Errorf("local client %s on %s: %w", name, n.ID, err)
	}
	b.T.Cleanup(nc.Close)
	js, err := jetstream.New(nc)
	if err != nil {
		return nil, err
	}
	return &LocalClient{Node: n, Name: name, nc: nc, js: js}, nil
}

// Send hands the agent a message for a mailbox or a role, on an unordered lane. An ordered lane counts one sequence for
// all its addressees, so a new holder of a role would wait 60 s for the messages that went to the old one. A rejected
// send is a result, not an error.
func (c *LocalClient) Send(to *thalmeshv1.Destination, payload proto.Message) (*thalmeshlocalv1.SendResult, error) {
	body := &thalmeshv1.Body{
		Destination: to, Lane: "events", Unordered: true, MessageClass: thalmeshv1.MessageClass_MESSAGE_CLASS_EVENT,
		From: &thalmeshv1.Sender{Name: c.Name, Kind: thalmeshv1.SenderKind_SENDER_KIND_NODE},
	}
	if err := kinds.Encode(body, payload); err != nil {
		return nil, err
	}
	subject, err := subjects.LocalOut(ScopeName, body.GetKind())
	if err != nil {
		return nil, err
	}
	out := &thalmeshlocalv1.SendResult{}
	return out, c.request(subject, body, out)
}

// Phase asks the agent where a sent envelope is.
func (c *LocalClient) Phase(envelopeID []byte) (thalmeshlocalv1.EnvelopePhase, error) {
	var out thalmeshlocalv1.EnvelopeState
	err := c.request(subjects.LocalCtlEnvelopeGet, &thalmeshlocalv1.EnvelopeQuery{Scope: ScopeName, EnvelopeId: envelopeID}, &out)
	return out.GetPhase(), err
}

// Roster asks the agent for the scope's verified roster.
func (c *LocalClient) Roster() (*thalmeshlocalv1.RosterView, error) {
	out := &thalmeshlocalv1.RosterView{}
	return out, c.request(subjects.LocalCtlRosterGet, &thalmeshlocalv1.RosterQuery{Scope: ScopeName}, out)
}

// Lease asks the agent who holds a role.
func (c *LocalClient) Lease(role string) (*thalmeshlocalv1.RoleLease, error) {
	out := &thalmeshlocalv1.RoleLease{}
	return out, c.request(subjects.LocalCtlLeaseGet, &thalmeshlocalv1.RoleLeaseQuery{Scope: ScopeName, Role: role}, out)
}

// Hold asks the agent once to take a role for the node (epoch 0) or to renew its lease of that epoch. A client whose
// config does not grant the role gets no answer: the node server drops the request.
func (c *LocalClient) Hold(role string, epoch uint64) (*thalmeshlocalv1.RoleHoldResult, error) {
	subject, err := subjects.LocalCtlRoleHold(ScopeName, role)
	if err != nil {
		return nil, err
	}
	out := &thalmeshlocalv1.RoleHoldResult{}
	return out, c.request(subject, &thalmeshlocalv1.RoleHold{Epoch: epoch}, out)
}

// Receive reads the next Body from LOCAL_IN through the client's own durable and acks it; nil when none came within.
func (c *LocalClient) Receive(within time.Duration) (*Incoming, error) {
	ctx, cancel := context.WithTimeout(context.Background(), localTimeout)
	defer cancel()
	filter, err := subjects.LocalInAll(ScopeName)
	if err != nil {
		return nil, err
	}
	cons, err := c.js.CreateOrUpdateConsumer(ctx, "LOCAL_IN", jetstream.ConsumerConfig{
		Durable: c.Name, FilterSubject: filter, AckPolicy: jetstream.AckExplicitPolicy,
	})
	if err != nil {
		return nil, fmt.Errorf("durable %s on %s: %w", c.Name, c.Node.ID, err)
	}
	msg, err := cons.Next(jetstream.FetchMaxWait(within))
	if errors.Is(err, nats.ErrTimeout) || errors.Is(err, jetstream.ErrNoMessages) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	in := &Incoming{Body: &thalmeshv1.Body{}, SignerKeyID: msg.Headers().Get("Thalmesh-Signer-Key-Id")}
	if err := proto.Unmarshal(msg.Data(), in.Body); err != nil {
		return nil, err
	}
	return in, msg.Ack()
}

func (c *LocalClient) request(subject string, in, out proto.Message) error {
	data, err := proto.Marshal(in)
	if err != nil {
		return err
	}
	reply, err := c.nc.Request(subject, data, localTimeout)
	if err != nil {
		return fmt.Errorf("%s of %s on %s: %w", subject, c.Name, c.Node.ID, err)
	}
	return proto.Unmarshal(reply.Data, out)
}
