package main

import (
	"errors"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// fakeHubs serves each hub's roster from a directory, in pages of two
// records; a hub mapped to "" is unreachable, one not in the map serves an
// empty roster.
type fakeHubs map[string]string

func (f fakeHubs) fetch(hubID string, _ []string, _ string, store func([]*thalmeshv1.SignedRecord) error) error {
	dir, ok := f[hubID]
	if !ok {
		return nil
	}
	if dir == "" {
		return errors.New("connection refused")
	}
	snap, err := rosterdir.Dir{Path: dir}.Snapshot()
	if err != nil {
		return err
	}
	recs := snap.Records
	for len(recs) > 0 {
		n := min(2, len(recs))
		if err := store(recs[:n]); err != nil {
			return err
		}
		recs = recs[n:]
	}
	return nil
}

// reversed serves a hub's roster last record first, one per page.
type reversed struct{ fakeHubs }

func (r reversed) fetch(hubID string, urls []string, scope string, store func([]*thalmeshv1.SignedRecord) error) error {
	var all []*thalmeshv1.SignedRecord
	if err := r.fakeHubs.fetch(hubID, urls, scope, func(recs []*thalmeshv1.SignedRecord) error {
		all = append(all, recs...)
		return nil
	}); err != nil {
		return err
	}
	for i := len(all) - 1; i >= 0; i-- {
		if err := store(all[i : i+1]); err != nil {
			return err
		}
	}
	return nil
}
