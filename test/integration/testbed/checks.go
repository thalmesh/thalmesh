package testbed

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"strings"
	"time"

	"github.com/nats-io/nats.go"
	"github.com/nats-io/nats.go/jetstream"
)

// LeafHub is the server name of the hub a node server's leaf is connected to, or "" when it has none. It reads the
// node server's monitoring endpoint /leafz.
func (b *Bed) LeafHub(n *Node) string {
	var leafz struct {
		Leafs []struct {
			Name string `json:"name"`
		} `json:"leafs"`
	}
	c := http.Client{Timeout: time.Second}
	resp, err := c.Get(fmt.Sprintf("http://127.0.0.1:%d/leafz", n.Monitor))
	if err != nil {
		return ""
	}
	defer resp.Body.Close()
	if json.NewDecoder(resp.Body).Decode(&leafz) != nil || len(leafz.Leafs) == 0 {
		return ""
	}
	return leafz.Leafs[0].Name
}

// agentAnswers is true when the node's agent answers local.v1.ctl.status for the host client.
func (b *Bed) agentAnswers(n *Node) bool {
	nc, err := b.hostConn(n)
	if err != nil {
		return false
	}
	defer nc.Close()
	_, err = nc.Request("local.v1.ctl.status", nil, time.Second)
	return err == nil
}

func (b *Bed) hostConn(n *Node) (*nats.Conn, error) {
	client := "host"
	if n.hubHost {
		client = "hub"
	}
	return n.dial(client)
}

// dial connects to the node's server as one of its local clients, with the reply prefix the agent grants that client.
func (n *Node) dial(client string) (*nats.Conn, error) {
	opt, err := nats.NkeyOptionFromSeed(n.LocalSeed(client))
	if err != nil {
		return nil, err
	}
	return nats.Connect(n.URL(), opt, nats.CustomInboxPrefix("_INBOX_"+client), nats.Timeout(time.Second))
}

// serviceJS connects to a hub as its hub service user.
func (b *Bed) serviceJS(h *Hub) (*nats.Conn, jetstream.JetStream, error) {
	opt, err := nats.NkeyOptionFromSeed(h.path("service.nk"))
	if err != nil {
		return nil, nil, err
	}
	nc, err := nats.Connect(h.URL(), opt, nats.CustomInboxPrefix("_INBOX_testbed"), nats.Timeout(2*time.Second))
	if err != nil {
		return nil, nil, err
	}
	js, err := jetstream.New(nc)
	if err != nil {
		nc.Close()
		return nil, nil, err
	}
	return nc, js, nil
}

// MailMessages counts the messages a hub's MAIL holds for a mailbox.
func (b *Bed) MailMessages(h *Hub, mailbox string) (uint64, error) {
	nc, js, err := b.serviceJS(h)
	if err != nil {
		return 0, err
	}
	defer nc.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	s, err := js.Stream(ctx, "MAIL")
	if err != nil {
		return 0, err
	}
	subject := fmt.Sprintf("%s.node.%s.in", b.Scope.Name, mailbox)
	info, err := s.Info(ctx, jetstream.WithSubjectFilter(subject))
	if err != nil {
		return 0, err
	}
	return info.State.Subjects[subject], nil
}

// HasConsumer reports whether a hub's MAIL has the mailbox consumer mb-<mailbox>.
func (b *Bed) HasConsumer(h *Hub, mailbox string) (bool, error) {
	nc, js, err := b.serviceJS(h)
	if err != nil {
		return false, err
	}
	defer nc.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	_, err = js.Consumer(ctx, "MAIL", "mb-"+mailbox)
	if errors.Is(err, jetstream.ErrConsumerNotFound) {
		return false, nil
	}
	return err == nil, err
}

// MailHolds reports whether a hub's MAIL stored an envelope with Nats-Msg-Id msgID for the mailbox: proof of the
// hub the envelope travelled through.
func (b *Bed) MailHolds(h *Hub, mailbox, msgID string) (bool, error) {
	nc, js, err := b.serviceJS(h)
	if err != nil {
		return false, err
	}
	defer nc.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	cons, err := js.OrderedConsumer(ctx, "MAIL", jetstream.OrderedConsumerConfig{
		FilterSubjects: []string{fmt.Sprintf("%s.node.%s.in", b.Scope.Name, mailbox)},
	})
	if err != nil {
		return false, err
	}
	batch, err := cons.FetchNoWait(1000)
	if err != nil {
		return false, err
	}
	found := false
	for m := range batch.Messages() {
		if m.Headers().Get(nats.MsgIdHdr) == msgID {
			found = true
		}
	}
	return found, batch.Error()
}

// Republish stores a copy of an envelope already in a hub's MAIL again under a fresh Nats-Msg-Id, as a resend after
// the hub's duplicate window would: only the receiver's own dedup can catch it.
func (b *Bed) Republish(h *Hub, mailbox, msgID string) error {
	nc, js, err := b.serviceJS(h)
	if err != nil {
		return err
	}
	defer nc.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	subject := fmt.Sprintf("%s.node.%s.in", b.Scope.Name, mailbox)
	cons, err := js.OrderedConsumer(ctx, "MAIL", jetstream.OrderedConsumerConfig{FilterSubjects: []string{subject}})
	if err != nil {
		return err
	}
	batch, err := cons.FetchNoWait(1000)
	if err != nil {
		return err
	}
	var data []byte
	for m := range batch.Messages() {
		if m.Headers().Get(nats.MsgIdHdr) == msgID {
			data = m.Data()
		}
	}
	if data == nil {
		return fmt.Errorf("republish: %s holds no envelope %s for %s", h.ID, msgID, mailbox)
	}
	_, err = js.Publish(ctx, subject, data, jetstream.WithMsgID(msgID+"-again"))
	return err
}

// ConsumerPending is what mb-<mailbox> still has to deliver or have acked on a hub.
func (b *Bed) ConsumerPending(h *Hub, mailbox string) (int, error) {
	nc, js, err := b.serviceJS(h)
	if err != nil {
		return 0, err
	}
	defer nc.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	c, err := js.Consumer(ctx, "MAIL", "mb-"+mailbox)
	if err != nil {
		return 0, err
	}
	info, err := c.Info(ctx)
	if err != nil {
		return 0, err
	}
	return int(info.NumPending) + info.NumAckPending, nil
}

// RoleMail says for each hub how much mail to a role it stores and what the role's consumer has handed out, for logs.
func (b *Bed) RoleMail(role string) string {
	var out []string
	for _, id := range b.Scope.Hubs {
		out = append(out, id+": "+b.roleMailOn(b.Hubs[id], role))
	}
	return strings.Join(out, "; ")
}

func (b *Bed) roleMailOn(h *Hub, role string) string {
	nc, js, err := b.serviceJS(h)
	if err != nil {
		return err.Error()
	}
	defer nc.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	c, err := js.Consumer(ctx, "MAIL", "role-"+role)
	if err != nil {
		return err.Error()
	}
	info, err := c.Info(ctx)
	if err != nil {
		return err.Error()
	}
	return fmt.Sprintf("%d handed out, %d not acked, %d handed out again, %d waiting",
		info.Delivered.Consumer, info.NumAckPending, info.NumRedelivered, info.NumPending)
}
