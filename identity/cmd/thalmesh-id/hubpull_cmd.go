package main

import (
	"errors"
	"flag"
	"fmt"
	"os"
	"slices"
	"time"

	"github.com/nats-io/nkeys"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// hubTimeout bounds connecting to a hub and each roster.get page.
const hubTimeout = 10 * time.Second

// pullFlags say how a command reaches the hubs before it plans.
type pullFlags struct {
	natsSeed, ca string
	offline      bool
}

func (f *pullFlags) register(fs *flag.FlagSet) {
	fs.StringVar(&f.natsSeed, "nats-seed", "", "an admin's NATS user seed file, to pull every hub's roster first")
	fs.StringVar(&f.ca, "ca", "", "the scope's pinned hub CA file; required to pull, the system trust store is never used")
	fs.BoolVar(&f.offline, "offline-i-know", false, "plan without the roster of hubs that cannot be reached")
}

// pullBeforePlanning pulls every hub's roster into the directory before what
// (an admin revocation, contracts 1.4, or a claim) is planned. With --offline-i-know and no
// --nats-seed it plans on the directory alone, warning.
func pullBeforePlanning(e env, what string, f pullFlags, root roster.RootKey, d rosterdir.Dir) error {
	fetch := e.fetch
	if fetch == nil {
		if f.natsSeed == "" {
			if !f.offline {
				return errors.New(what + " pulls the roster from every hub first: give --nats-seed (an admin's NATS user seed) and --ca (the scope's hub CA), or --offline-i-know to plan on this directory alone")
			}
			fmt.Fprintln(e.stdout, "WARNING: --offline-i-know: planned on this directory alone; records only the hubs hold are not seen")
			return nil
		}
		if f.ca == "" {
			return errors.New("--ca (the scope's pinned hub CA) is required to pull from the hubs: the system trust store is never used")
		}
		n, err := natsFetcherFor(f, root, d, e.now().UnixMilli())
		if err != nil {
			return err
		}
		fetch = n
	}
	return pullHubs(e, fetch, root, d, f.offline)
}

// natsFetcherFor connects as the valid admin whose nats_user the seed's
// NATS user is: its replies come back under _INBOX_<that admin's key id>.
func natsFetcherFor(f pullFlags, root roster.RootKey, d rosterdir.Dir, now int64) (natsFetcher, error) {
	raw, err := os.ReadFile(f.natsSeed)
	if err != nil {
		return natsFetcher{}, err
	}
	defer clear(raw)
	kp, err := nkeys.ParseDecoratedNKey(raw)
	if err != nil {
		return natsFetcher{}, fmt.Errorf("--nats-seed: %w", err)
	}
	defer kp.Wipe()
	user, err := kp.PublicKey()
	if err != nil {
		return natsFetcher{}, fmt.Errorf("--nats-seed: %w", err)
	}
	id, err := adminWithNATSUser(root, d, user, now)
	if err != nil {
		return natsFetcher{}, err
	}
	return natsFetcher{seedFile: f.natsSeed, caFile: f.ca, adminID: id, timeout: hubTimeout}, nil
}

// adminWithNATSUser finds the one valid admin (A1-A3, evaluated) whose kept
// record carries user.
func adminWithNATSUser(root roster.RootKey, d rosterdir.Dir, user string, now int64) (idkey.KeyID, error) {
	r, _, snap, err := d.Load(root, now)
	if err != nil {
		return idkey.KeyID{}, err
	}
	var found []idkey.KeyID
	if slices.Contains(r.AdminNATSUsers(), user) {
		for _, sr := range snap.Records {
			var a thalmeshv1.AdminRecord
			if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_ADMIN || proto.Unmarshal(sr.GetRecord(), &a) != nil || a.GetNatsUser() != user {
				continue
			}
			if id, ok := idkey.KeyIDFromBytes(a.GetKeyId()); ok && r.IsAdmin(id) && !slices.Contains(found, id) {
				found = append(found, id)
			}
		}
	}
	if len(found) != 1 {
		return idkey.KeyID{}, fmt.Errorf("--nats-seed: NATS user %s is not the nats_user of exactly one valid admin", user)
	}
	return found[0], nil
}
