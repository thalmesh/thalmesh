// Package testbed runs the Thalmesh pieces together on loopback: hub servers with their hub service, node servers with
// their node agent, the host client's bus and the app client. The scope and every member are made with thalmesh-id.
package testbed

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"slices"

	"github.com/nats-io/nkeys"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// Member is one enrolled device of the scope: a hub, a node or an app. State is its state folder, as thalmesh-id and
// the node agent lay it out (contracts 1.2); Mailbox is read from the scope file that pairing wrote.
type Member struct {
	ID       string
	Kind     thalmeshv1.DeviceKind
	State    string
	Mailbox  string
	Roles    []string
	LeafURLs []string
	AppURLs  []string
	Peer     NKey // hubs only: the hub service's user on the other hubs
}

// NKey is a NATS user key pair as text.
type NKey struct {
	Public string
	Seed   string
}

// Scope is the scope as its operator holds it: the root and admin key files, and a roster folder with the signed
// records (package rosterdir). The hubs' ROSTER is the live copy.
type Scope struct {
	Name       string
	RootPublic string // hex, as thalmesh-id prints it
	AdminNKey  NKey
	Hubs       []string
	Members    map[string]*Member
	CAFile     string // hub CA (PEM) the approver puts into every bundle; pairing writes it as the device's ca_file
	dir        string
	idCLI      string
}

// NewNKey creates a NATS user key pair.
func NewNKey() (NKey, error) {
	kp, err := nkeys.CreateUser()
	if err != nil {
		return NKey{}, err
	}
	pub, err := kp.PublicKey()
	if err != nil {
		return NKey{}, err
	}
	seed, err := kp.Seed()
	if err != nil {
		return NKey{}, err
	}
	return NKey{Public: pub, Seed: string(seed)}, nil
}

// NewScope creates the scope root, one admin with its NATS user, and the scope record naming the first hub. Pairing
// refuses a scope that names hubs not enrolled yet, so EnrolHubs adds the others once they are.
func NewScope(idCLI, dir, name string, hubs []string) (*Scope, error) {
	s := &Scope{Name: name, Hubs: hubs, Members: map[string]*Member{}, dir: dir, idCLI: idCLI}
	var err error
	if s.AdminNKey, err = NewNKey(); err != nil {
		return nil, err
	}
	if err = writeAtomic(s.adminSeedPath(), []byte(s.AdminNKey.Seed)); err != nil {
		return nil, err
	}
	root, err := s.thalmeshID("", "keygen", "--out", s.rootKeyPath())
	if err != nil {
		return nil, err
	}
	s.RootPublic = root["public_key"]
	admin, err := s.thalmeshID("", "keygen", "--out", s.adminKeyPath())
	if err != nil {
		return nil, err
	}
	_, err = s.thalmeshID("", "roster", "init", "--dir", s.rosterDir().Path, "--scope", name, "--root-key", s.rootKeyPath(),
		"--admin-pub", admin["public_key"], "--nats-user", s.AdminNKey.Public, "--label", "testbed approver", "--hub", hubs[0])
	return s, err
}

// EnrolHubs pairs the hubs and then names all of them, in order, in the scope record.
func (s *Scope) EnrolHubs(hubs []*Member) error {
	for _, m := range hubs {
		if err := s.Enrol(m); err != nil {
			return err
		}
	}
	if len(s.Hubs) == 1 {
		return nil
	}
	args := []string{"roster", "set-hubs", "--dir", s.rosterDir().Path, "--scope", s.Name, "--root-key", s.rootKeyPath()}
	for _, id := range s.Hubs {
		args = append(args, "--hub", id)
	}
	_, err := s.thalmeshID("", args...)
	return err
}

// Enrol pairs a member and reads its mailbox id from the scope file the pairing wrote. An app also gets its first
// epoch key; a node's agent makes and publishes its own when it starts.
func (s *Scope) Enrol(m *Member) error {
	if err := s.pair(m); err != nil {
		return err
	}
	data, err := os.ReadFile(filepath.Join(m.State, "scopes", s.Name+".json"))
	if err != nil {
		return err
	}
	var file struct {
		Mailbox string `json:"mailbox"`
	}
	if err := json.Unmarshal(data, &file); err != nil {
		return err
	}
	m.Mailbox = file.Mailbox
	s.Members[m.ID] = m
	if m.Kind != thalmeshv1.DeviceKind_DEVICE_KIND_APP {
		return nil
	}
	_, err = s.thalmeshID("", "epoch", "rotate", "--state", m.State, "--scope", s.Name, "--dir", s.rosterDir().Path, "--app")
	return err
}

// Revocation revokes a node with `thalmesh-id roster revoke --node`, signed by the admin key, and returns the
// RevocationRecord that command left in the roster folder. (The hub pull of the same command applies to revoking an
// admin; revoking a node reads only the folder.)
func (s *Scope) Revocation(id string) (*thalmeshv1.SignedRecord, error) {
	if _, ok := s.Members[id]; !ok {
		return nil, fmt.Errorf("testbed: no member %q", id)
	}
	return s.newRecord(thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, "roster", "revoke", "--dir", s.rosterDir().Path,
		"--scope", s.Name, "--root-pub", s.RootPublic, "--signer-key", s.adminKeyPath(), "--node", id, "--reason", "compromised")
}

// Claim names the scheduler role that a host follows, with `thalmesh-id roster claim`, and returns the SchedulerClaim
// that command left in the roster folder. The command pulls every hub's roster first, so the hubs must run.
func (s *Scope) Claim(host, role string) (*thalmeshv1.SignedRecord, error) {
	return s.newRecord(thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM, "roster", "claim", "--dir", s.rosterDir().Path,
		"--scope", s.Name, "--root-pub", s.RootPublic, "--admin-key", s.adminKeyPath(), "--host", host, "--scheduler", role,
		"--nats-seed", s.adminSeedPath(), "--ca", s.CAFile)
}

// newRecord runs a thalmesh-id command and returns the one record of that type which it added to the roster folder.
func (s *Scope) newRecord(kind thalmeshv1.RecordType, args ...string) (*thalmeshv1.SignedRecord, error) {
	before, err := s.Records()
	if err != nil {
		return nil, err
	}
	if _, err := s.thalmeshID("", args...); err != nil {
		return nil, err
	}
	after, err := s.Records()
	if err != nil {
		return nil, err
	}
	added := slices.DeleteFunc(after, func(rec *thalmeshv1.SignedRecord) bool {
		return rec.GetType() != kind || slices.ContainsFunc(before, func(o *thalmeshv1.SignedRecord) bool { return proto.Equal(o, rec) })
	})
	if len(added) != 1 {
		return nil, fmt.Errorf("testbed: thalmesh-id %s left %d new records of type %s, want 1", args[1], len(added), kind)
	}
	return added[0], nil
}

// AdminKeyID is the admin's key id; it names the admin's reply prefix on the hubs.
func (s *Scope) AdminKeyID() (idkey.KeyID, error) {
	k, err := idkey.LoadIdentityKey(s.adminKeyPath())
	if err != nil {
		return idkey.KeyID{}, err
	}
	return k.PublicKey().KeyID(), nil
}

func (s *Scope) rootKeyPath() string      { return filepath.Join(s.dir, "root.key") }
func (s *Scope) adminKeyPath() string     { return filepath.Join(s.dir, "admin.key") }
func (s *Scope) adminSeedPath() string    { return filepath.Join(s.dir, "admin.nk") }
func (s *Scope) rosterDir() rosterdir.Dir { return rosterdir.Dir{Path: filepath.Join(s.dir, "roster")} }
