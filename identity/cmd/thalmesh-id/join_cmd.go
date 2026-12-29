package main

import (
	"errors"
	"fmt"
	"os"

	"github.com/nats-io/nkeys"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/pairing"
	"github.com/thalmesh/thalmesh/identity/roster"
)

type joinFlags struct{ state, scope, node, kind, challenge, complete string }

// pairJoin runs the device's steps 1, 3 and 6 (contracts 1.7).
func pairJoin(e env, args []string) error {
	var f joinFlags
	fs := newFlags("pair join")
	for name, p := range map[string]*string{"state": &f.state, "scope": &f.scope, "node": &f.node,
		"challenge": &f.challenge, "complete": &f.complete} {
		fs.StringVar(p, name, "", name)
	}
	fs.StringVar(&f.kind, "kind", "node", "node or app")
	if err := fs.Parse(args); err != nil {
		return err
	}
	if err := need(map[string]string{"state": f.state, "scope": f.scope}); err != nil {
		return err
	}
	if !roster.ValidScope(f.scope) {
		return fmt.Errorf("bad --scope %q", f.scope)
	}
	switch {
	case f.complete != "":
		return joinComplete(e, f)
	case f.challenge != "":
		return joinReveal(e, f)
	case f.node != "":
		return joinCommit(e, f)
	}
	return errors.New("give --node (start), --challenge or --complete")
}

// joinCommit creates the identity key, the NATS user key and the mailbox,
// builds R and shows only its commitment.
func joinCommit(e env, f joinFlags) error {
	kinds := map[string]thalmeshv1.DeviceKind{"node": thalmeshv1.DeviceKind_DEVICE_KIND_NODE, "app": thalmeshv1.DeviceKind_DEVICE_KIND_APP}
	kind, ok := kinds[f.kind]
	if !ok {
		return fmt.Errorf("bad --kind %q", f.kind)
	}
	if _, err := os.Stat(identityKeyPath(f.state, f.scope)); err == nil {
		return fmt.Errorf("this state dir already has an identity for scope %s", f.scope)
	}
	id, err := idkey.GenerateKey()
	if err != nil {
		return err
	}
	user, err := natsUser(f.state, f.scope)
	if err != nil {
		return err
	}
	mailbox, err := pairing.NewMailbox()
	if err != nil {
		return err
	}
	j, err := pairing.NewJoin(&thalmeshv1.JoinRequest{
		Scope: f.scope, NodeId: f.node, Kind: kind, IdentityPublicKey: id.PublicKey().Bytes(),
		NatsUser: user, Mailbox: mailbox,
	})
	if err != nil {
		return err
	}
	if err := idkey.SaveIdentityKey(identityKeyPath(f.state, f.scope), id); err != nil {
		return err
	}
	p := pending{CreatedAtUnixMs: e.now().UnixMilli(), Request: text(j.Raw)}
	if err := writeJSON(joinPendingPath(f.state, f.scope), p); err != nil {
		return err
	}
	fmt.Fprintf(e.stdout, "commitment %s\n", text(j.Commitment))
	return nil
}

// natsUser makes the device's NATS user nkey for the scope and writes its
// seed, 0600.
func natsUser(state, scope string) (string, error) {
	kp, err := nkeys.CreateUser()
	if err != nil {
		return "", err
	}
	seed, err := kp.Seed()
	if err != nil {
		return "", err
	}
	if err := idkey.WriteSecretFile(natsSeedPath(state, scope), append(seed, '\n')); err != nil {
		return "", err
	}
	return kp.PublicKey()
}

// resume rebuilds the device's Join from its pending state, with the
// challenge it already answered, so a different one is refused after a
// restart too.
func resume(e env, f joinFlags) (pending, *pairing.Join, error) {
	p, err := readPending(joinPendingPath(f.state, f.scope), e.now())
	if err != nil {
		return p, nil, err
	}
	raw, err := untext(p.Request)
	if err != nil {
		return p, nil, err
	}
	var q thalmeshv1.JoinRequest
	if err := proto.Unmarshal(raw, &q); err != nil {
		return p, nil, err
	}
	j, err := pairing.JoinFor(&q)
	if err != nil || p.Challenge == "" {
		return p, j, err
	}
	ch, err := parseChallenge(p.Challenge)
	if err != nil {
		return p, nil, err
	}
	if _, _, err := j.Reveal(ch); err != nil {
		return p, nil, err
	}
	return p, j, nil
}

func parseChallenge(s string) (*thalmeshv1.JoinChallenge, error) {
	raw, err := untext(s)
	if err != nil {
		return nil, err
	}
	var ch thalmeshv1.JoinChallenge
	return &ch, proto.Unmarshal(raw, &ch)
}

// joinReveal takes the approver's challenge, keeps it, and shows R and the
// code.
func joinReveal(e env, f joinFlags) error {
	p, j, err := resume(e, f)
	if err != nil {
		return err
	}
	ch, err := parseChallenge(f.challenge)
	if err != nil {
		return fmt.Errorf("--challenge: %w", err)
	}
	r, sas, err := j.Reveal(ch)
	if err != nil {
		return err
	}
	p.Challenge = f.challenge
	if err := writeJSON(joinPendingPath(f.state, f.scope), p); err != nil {
		return err
	}
	fmt.Fprintf(e.stdout, "request %s\ncode %s\n", text(r), sas)
	return nil
}
