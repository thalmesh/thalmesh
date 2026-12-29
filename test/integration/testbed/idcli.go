package testbed

import (
	"bytes"
	"context"
	"fmt"
	"os/exec"
	"path/filepath"
	"strings"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
)

// thalmeshID runs one thalmesh-id command and returns its "name value" output lines as a map. stdin answers its
// question, if it asks one.
func (s *Scope) thalmeshID(stdin string, args ...string) (map[string]string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), childTimeout)
	defer cancel()
	c := exec.CommandContext(ctx, s.idCLI, args...)
	c.WaitDelay = 5 * time.Second // a grandchild that holds the pipe cannot keep Wait blocked
	c.Stdin = strings.NewReader(stdin)
	var stdout, stderr bytes.Buffer
	c.Stdout, c.Stderr = &stdout, &stderr
	err := c.Run()
	if ctx.Err() != nil {
		return nil, fmt.Errorf("thalmesh-id %s %s hung: killed after %s: %s", args[0], args[1], childTimeout, strings.TrimSpace(stderr.String()))
	}
	if err != nil {
		return nil, fmt.Errorf("thalmesh-id %s %s: %w: %s", args[0], args[1], err, strings.TrimSpace(stderr.String()))
	}
	out := map[string]string{}
	for line := range strings.Lines(stdout.String()) {
		if name, value, ok := strings.Cut(strings.TrimSpace(line), " "); ok {
			out[name] = value
		}
	}
	return out, nil
}

// pair enrols a member the way two people would (contracts 1.7): the device shows a commitment, the approver answers
// with a challenge, the device reveals its request and code, the approver confirms the code and signs, and the device
// checks the bundle. It leaves the member's keys and scope file in its state folder and its record in the roster
// folder.
func (s *Scope) pair(m *Member) error {
	device := []string{"pair", "join", "--state", m.State, "--scope", s.Name}
	approve := func(step string, more ...string) []string {
		return append([]string{"pair", "approve", step, "--state", filepath.Join(s.dir, "approver"), "--scope", s.Name,
			"--root-pub", s.RootPublic, "--admin-key", s.adminKeyPath()}, more...)
	}
	kind := "node"
	if m.Kind == thalmeshv1.DeviceKind_DEVICE_KIND_APP {
		kind = "app"
	}
	out, err := s.thalmeshID("", append(device, "--node", m.ID, "--kind", kind)...)
	if err != nil {
		return err
	}
	if out, err = s.thalmeshID("", approve("begin", "--commitment", out["commitment"])...); err != nil {
		return err
	}
	if out, err = s.thalmeshID("", append(device, "--challenge", out["challenge"])...); err != nil {
		return err
	}
	finish := approve("finish", "--dir", s.rosterDir().Path, "--request", out["request"])
	if s.CAFile != "" {
		finish = append(finish, "--ca", s.CAFile)
	}
	if out, err = s.thalmeshID("y\n", append(finish, m.grantFlags()...)...); err != nil {
		return err
	}
	_, err = s.thalmeshID("", append(device, "--complete", out["bundle"])...)
	return err
}

// grantFlags are what the approver grants besides the enrolment: a hub's role, URLs and peer user.
func (m *Member) grantFlags() []string {
	var f []string
	for _, r := range m.Roles {
		f = append(f, "--role", r)
	}
	for _, u := range m.LeafURLs {
		f = append(f, "--hub-leaf-url", u)
	}
	for _, u := range m.AppURLs {
		f = append(f, "--app-ws-url", u)
	}
	if m.Peer.Public != "" {
		f = append(f, "--peer-nats-user", m.Peer.Public)
	}
	return f
}
