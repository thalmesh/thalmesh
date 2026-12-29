package main

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"time"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// PendingLife is how long a pending pairing lives (contracts 1.7).
const PendingLife = 15 * time.Minute

// Layout of the tool's state dir; key paths follow contracts 1.2.
func identityKeyPath(state, scope string) string {
	return filepath.Join(state, "keys", scope, "identity.key")
}
func natsSeedPath(state, scope string) string { return filepath.Join(state, "keys", scope, "nats.nk") }
func epochDir(state, scope string) string     { return filepath.Join(state, "keys", scope, "epoch") }
func joinPendingPath(state, scope string) string {
	return filepath.Join(state, "pending", "join-"+scope+".json")
}
func approvePendingPath(state, scope string) string {
	return filepath.Join(state, "pending", "approve-"+scope+".json")
}
func scopeConfigPath(state, scope string) string {
	return filepath.Join(state, "scopes", scope+".json")
}

// pending is one side's state between pairing steps.
type pending struct {
	CreatedAtUnixMs int64  `json:"created_at_unix_ms"`
	Request         string `json:"request,omitempty"`    // device: R, base64url
	Commitment      string `json:"commitment,omitempty"` // approver: C, base64url
	Challenge       string `json:"challenge,omitempty"`  // both: the JoinChallenge, base64url
}

// writeJSON writes v to path, 0600, synced, renamed into place, and the
// directory synced.
func writeJSON(path string, v any) error {
	data, err := json.MarshalIndent(v, "", "  ")
	if err != nil {
		return err
	}
	return idkey.WriteSecretFile(path, append(data, '\n'))
}

// readPending loads a pending pairing and refuses it once expired; an
// expired one is removed.
func readPending(path string, now time.Time) (pending, error) {
	var p pending
	data, err := os.ReadFile(path)
	if err != nil {
		return p, errors.New("no pending pairing; start again")
	}
	if err := json.Unmarshal(data, &p); err != nil {
		return p, err
	}
	if now.UnixMilli()-p.CreatedAtUnixMs > PendingLife.Milliseconds() {
		os.Remove(path)
		return p, errors.New("pending pairing expired after 15 minutes; start again")
	}
	return p, nil
}
