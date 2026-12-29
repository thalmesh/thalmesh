package main

import (
	"errors"
	"fmt"
	"slices"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// hubFetcher reads every current record of a scope from one hub
// ({scope}.hub.roster.get, all pages), handing each page to store as it
// arrives. urls are the hub's wss:// client URLs from its signed NodeRecord.
type hubFetcher interface {
	fetch(hubID string, urls []string, scope string, store func([]*thalmeshv1.SignedRecord) error) error
}

// dirError marks a failure to write the directory, not the hub's.
type dirError struct{ err error }

func (e dirError) Error() string { return e.err.Error() }

// pullHubs merges the records of every hub the ScopeRecord lists into the
// directory before an admin revocation is planned (contracts 1.4) or a
// scheduler claim is written: records the directory lacks (another admin's
// revocations, the target's node revocations, a higher claim) would otherwise
// go unseen. After each hub it evaluates
// again: a hub a newer ScopeRecord lists is pulled too, and the next hub's
// URLs come from its newest NodeRecord. Each hub is pulled once per run. If a
// hub cannot be reached the run is refused unless offline is set, which is
// then repeated as a warning.
func pullHubs(e env, fetch hubFetcher, root roster.RootKey, d rosterdir.Dir, offline bool) error {
	var hubs, missed []string
	for i := 0; ; i++ {
		r, _, _, err := d.Load(root, e.now().UnixMilli())
		if err != nil {
			return err
		}
		for _, id := range r.ScopeRecord().GetHubs() {
			if !slices.Contains(hubs, id) {
				hubs = append(hubs, id)
			}
		}
		if i == len(hubs) {
			break
		}
		why, err := pullOne(fetch, r, hubs[i], root, d)
		if err != nil {
			return err
		}
		if why != "" {
			missed = append(missed, why)
		}
	}
	if len(missed) == 0 {
		return nil
	}
	if !offline {
		return fmt.Errorf("could not pull the roster from every hub: %s; records only those hubs hold would go unseen. Retry, or pass --offline-i-know to plan on what was pulled", listed(missed))
	}
	fmt.Fprintf(e.stdout, "WARNING: --offline-i-know: planned without the roster of %s; records only those hubs hold are not seen\n", listed(missed))
	return nil
}

// pullOne pulls one hub over its wss:// URLs. It returns why the hub was
// missed, or an error when the directory failed.
func pullOne(fetch hubFetcher, r *roster.Roster, id string, root roster.RootKey, d rosterdir.Dir) (string, error) {
	n, ok := r.Node(id)
	if !ok {
		return id + " (no valid hub record)", nil
	}
	var urls []string
	for _, u := range n.Record.GetAppWebsocketUrls() {
		if strings.HasPrefix(u, "wss://") {
			urls = append(urls, u)
		}
	}
	if len(urls) == 0 {
		return id + " (no wss:// client URL)", nil
	}
	m, err := newMerger(d, root)
	if err != nil {
		return "", err
	}
	err = fetch.fetch(id, urls, root.Scope, m.page)
	var dirErr dirError
	if errors.As(err, &dirErr) {
		return "", dirErr.err
	}
	if err != nil {
		return fmt.Sprintf("%s (%v)", id, err), nil
	}
	return "", m.finish()
}
