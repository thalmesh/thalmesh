package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/epoch"
	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// dirPublisher publishes epoch records as epoch.<node id>.<signer key_id> in
// the roster dir.
type dirPublisher struct {
	d    rosterdir.Dir
	node string
}

func (p dirPublisher) PublishEpochKey(rec *thalmeshv1.SignedRecord) error {
	signer, ok := idkey.KeyIDFromBytes(rec.GetSignature().GetKeyId())
	if !ok {
		return errors.New("an epoch key record without a signer key id")
	}
	return p.d.Put(rosterdir.EpochKey(p.node, signer), rec)
}

// epochRotate runs one rotation for an enrolled device: a new key when due
// (24 h for nodes, 6 h with --app), the newest record published, old keys
// deleted 8 days after their successor.
func epochRotate(e env, args []string) error {
	fs := newFlags("epoch rotate")
	state := fs.String("state", "", "state dir")
	scope := fs.String("scope", "", "scope id")
	dir := fs.String("dir", "", "roster directory to publish to")
	app := fs.Bool("app", false, "use the app's 6 h interval")
	if err := fs.Parse(args); err != nil {
		return err
	}
	if err := need(map[string]string{"state": *state, "scope": *scope, "dir": *dir}); err != nil {
		return err
	}
	if !roster.ValidScope(*scope) { // the scope names paths under --state
		return fmt.Errorf("bad --scope %q", *scope)
	}
	var cfg scopeConfig
	data, err := os.ReadFile(scopeConfigPath(*state, *scope))
	if err != nil {
		return fmt.Errorf("not joined to scope %s: %w", *scope, err)
	}
	if err := json.Unmarshal(data, &cfg); err != nil {
		return err
	}
	id, err := idkey.LoadIdentityKey(identityKeyPath(*state, *scope))
	if err != nil {
		return err
	}
	interval := epoch.NodeInterval
	if *app {
		interval = epoch.AppInterval
	}
	st := &epoch.FileStore{Dir: epochDir(*state, *scope)}
	res, err := epoch.Rotate(st, id, *scope, cfg.NodeID, dirPublisher{rosterdir.Dir{Path: *dir}, cfg.NodeID}, e.now().UnixMilli(), interval)
	for _, u := range res.Unreadable {
		fmt.Fprintf(e.stdout, "warning: unreadable key file %v\n", u)
	}
	if err != nil {
		return err
	}
	fmt.Fprintf(e.stdout, "current epoch key %s, deleted %d\n", res.Current.ID, len(res.Deleted))
	return nil
}
