// Package rosterdir keeps a scope's signed roster records as files, one per
// ROSTER key of contracts 1.5 (scope, admin.<key_id hex>, node.<node id>,
// epoch.<node id>.<signer key_id hex>, claim.<host node id>.<signer key_id hex>.<role or "-">, revoked.<key_id hex>.<signer key_id hex>.<record hash>,
// and conflict.<hash> for a pulled record that differs from the one under
// its key). The thalmesh-id tool uses it as the local copy it writes and
// reads; before it revokes an admin it pulls every hub's records into it.
package rosterdir

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// Dir is a roster directory.
type Dir struct {
	Path string
}

// Keys of contracts 1.5.
func ScopeKey() string               { return "scope" }
func AdminKey(id idkey.KeyID) string { return "admin." + id.String() }
func NodeKey(nodeID string) string   { return "node." + nodeID }

// EpochKey is epoch.<node id>.<signer key_id hex>: the newest epoch key
// record per node and identity key (contracts 1.5).
func EpochKey(nodeID string, signer idkey.KeyID) string { return EpochPrefix(nodeID) + signer.String() }

// EpochPrefix is the key prefix of every epoch key record of a node.
func EpochPrefix(nodeID string) string { return "epoch." + nodeID + "." }

// ClaimKey is claim.<host node id>.<signer key_id hex>.<role, or "-" for
// none>: the SchedulerClaim with the highest epoch per host, signer and role
// (contracts 1.5).
func ClaimKey(hostNode string, signer idkey.KeyID, role string) string {
	if role == "" {
		role = "-"
	}
	return "claim." + hostNode + "." + signer.String() + "." + role
}

// RevokedKey is revoked.<key_id>.<signer key_id>.<32 hex digits: the first 16 bytes of sha256(record)>
// (contracts 1.5): every distinct revocation of a key by a signer stays
// stored, under the same keys the hubs use. record is the SignedRecord's
// record bytes.
func RevokedKey(id, signer idkey.KeyID, record []byte) string {
	h := sha256.Sum256(record)
	return RevokedPrefix(id, signer) + hex.EncodeToString(h[:16])
}

// RevokedPrefix is the key prefix of every revocation of id by signer.
func RevokedPrefix(id, signer idkey.KeyID) string {
	return "revoked." + id.String() + "." + signer.String() + "."
}

// syncDir makes a rename or removal last through a power cut; a test sees the
// calls.
var syncDir = idkey.SyncDir

func validKey(k string) bool { return k != "" && !strings.ContainsAny(k, "/\\") && k[0] != '.' }

// Put writes a record under key, atomically.
func (d Dir) Put(key string, sr *thalmeshv1.SignedRecord) error {
	if !validKey(key) {
		return errors.New("rosterdir: bad key")
	}
	raw, err := proto.Marshal(sr)
	if err != nil {
		return err
	}
	if err := os.MkdirAll(d.Path, 0o755); err != nil {
		return err
	}
	tmp, err := os.CreateTemp(d.Path, ".rec-*")
	if err != nil {
		return err
	}
	defer os.Remove(tmp.Name())
	if _, err := tmp.Write(raw); err != nil {
		tmp.Close()
		return err
	}
	if err := tmp.Sync(); err != nil {
		tmp.Close()
		return err
	}
	if err := tmp.Close(); err != nil {
		return err
	}
	if err := os.Rename(tmp.Name(), filepath.Join(d.Path, key)); err != nil {
		return err
	}
	return syncDir(d.Path)
}

// Get reads the record under key.
func (d Dir) Get(key string) (*thalmeshv1.SignedRecord, error) {
	if !validKey(key) {
		return nil, errors.New("rosterdir: bad key")
	}
	raw, err := os.ReadFile(filepath.Join(d.Path, key))
	if err != nil {
		return nil, err
	}
	var sr thalmeshv1.SignedRecord
	if err := proto.Unmarshal(raw, &sr); err != nil {
		return nil, err
	}
	return &sr, nil
}

// Delete removes the record under key; a missing key is not an error.
// Revocation records are never deleted (contracts 1.5).
func (d Dir) Delete(key string) error {
	if strings.HasPrefix(key, "revoked.") || !validKey(key) {
		return errors.New("rosterdir: refusing to delete " + key)
	}
	err := os.Remove(filepath.Join(d.Path, key))
	if errors.Is(err, fs.ErrNotExist) {
		return nil
	}
	if err != nil {
		return err
	}
	return syncDir(d.Path)
}

// DeletePrefix removes every record whose key starts with prefix (not
// revocations).
func (d Dir) DeletePrefix(prefix string) error {
	snap, err := d.Snapshot()
	if err != nil {
		return err
	}
	for _, k := range snap.Keys {
		if strings.HasPrefix(k, prefix) {
			if err := d.Delete(k); err != nil {
				return err
			}
		}
	}
	return nil
}

// Snapshot is the directory read once: Keys[i] holds Records[i], sorted by
// key, so a roster.Rejected index from Load names a key. Files that do not
// parse as a SignedRecord are left out and listed in Unreadable: one bad
// file never hides the good ones.
type Snapshot struct {
	Keys       []string
	Records    []*thalmeshv1.SignedRecord
	Unreadable []string
}

// Snapshot reads every record in the directory.
func (d Dir) Snapshot() (Snapshot, error) {
	var snap Snapshot
	entries, err := os.ReadDir(d.Path)
	if errors.Is(err, fs.ErrNotExist) {
		return snap, nil
	}
	if err != nil {
		return snap, err
	}
	names := make([]string, 0, len(entries))
	for _, e := range entries {
		if !e.IsDir() && validKey(e.Name()) {
			names = append(names, e.Name())
		}
	}
	slices.Sort(names)
	for _, n := range names {
		sr, err := d.Get(n)
		if err != nil {
			snap.Unreadable = append(snap.Unreadable, n)
			continue
		}
		snap.Keys = append(snap.Keys, n)
		snap.Records = append(snap.Records, sr)
	}
	return snap, nil
}

// Load reads a snapshot and verifies every record in it against root.
func (d Dir) Load(root roster.RootKey, nowUnixMs int64) (*roster.Roster, []roster.Rejected, Snapshot, error) {
	snap, err := d.Snapshot()
	if err != nil {
		return nil, nil, snap, err
	}
	r, rej := roster.Load(root, snap.Records, nowUnixMs)
	return r, rej, snap, nil
}
