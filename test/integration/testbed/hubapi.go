package testbed

import (
	"fmt"
	"time"

	"github.com/nats-io/nats.go"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/roster"
)

// adminConn connects to a hub as the scope's admin, with the NATS user of its AdminRecord.
func (b *Bed) adminConn(h *Hub) (*nats.Conn, error) {
	id, err := b.Scope.AdminKeyID()
	if err != nil {
		return nil, err
	}
	opt, err := nats.NkeyOptionFromSeed(b.Scope.adminSeedPath())
	if err != nil {
		return nil, err
	}
	return nats.Connect(h.URL(), opt, nats.CustomInboxPrefix("_INBOX_"+id.String()), nats.Timeout(2*time.Second))
}

// PutRecords submits records to a hub through its roster.put API, as the admin. Moving records from the roster folder
// to the hubs has no tool yet. "superseded" means the hub holds the record already.
func (b *Bed) PutRecords(h *Hub, recs ...*thalmeshv1.SignedRecord) error {
	nc, err := b.adminConn(h)
	if err != nil {
		return err
	}
	defer nc.Close()
	for _, rec := range recs {
		data, err := proto.Marshal(rec)
		if err != nil {
			return err
		}
		reply, err := nc.Request(b.Scope.Name+".hub.roster.put", data, 5*time.Second)
		if err != nil {
			return fmt.Errorf("roster.put on %s: %w", h.ID, err)
		}
		var res thalmeshv1.PutResult
		if err := proto.Unmarshal(reply.Data, &res); err != nil {
			return err
		}
		if !res.GetOk() && res.GetReason() != "superseded" {
			return fmt.Errorf("roster.put of a %s on %s: %s", rec.GetType(), h.ID, res.GetReason())
		}
	}
	return nil
}

// PutOnAllHubs submits records to every hub, so nothing has to wait for the hub-to-hub roster copy.
func (b *Bed) PutOnAllHubs(recs ...*thalmeshv1.SignedRecord) error {
	for _, id := range b.Scope.Hubs {
		if err := b.PutRecords(b.Hubs[id], recs...); err != nil {
			return err
		}
	}
	return nil
}

// HubRoster reads a hub's whole roster through roster.get and verifies it under the scope root.
func (b *Bed) HubRoster(h *Hub) (*roster.Roster, error) {
	nc, err := b.adminConn(h)
	if err != nil {
		return nil, err
	}
	defer nc.Close()
	var recs []*thalmeshv1.SignedRecord
	for after, more := uint64(0), true; more; {
		data, err := proto.Marshal(&thalmeshv1.RosterGet{AfterRevision: after})
		if err != nil {
			return nil, err
		}
		reply, err := nc.Request(b.Scope.Name+".hub.roster.get", data, 5*time.Second)
		if err != nil {
			return nil, fmt.Errorf("roster.get on %s: %w", h.ID, err)
		}
		var chunk thalmeshv1.RosterChunk
		if err := proto.Unmarshal(reply.Data, &chunk); err != nil {
			return nil, err
		}
		recs = append(recs, chunk.GetRecords()...)
		after, more = chunk.GetRevision(), chunk.GetMore()
	}
	r, rejected, err := b.Scope.verify(recs)
	if err != nil {
		return nil, err
	}
	if len(rejected) != 0 {
		return nil, fmt.Errorf("%s holds %d records that do not verify under the scope root", h.ID, len(rejected))
	}
	return r, nil
}

// HubLease reads the hub-role lease a hub holds through lease.get, as the admin; nil when it holds none.
func (b *Bed) HubLease(h *Hub) (*thalmeshv1.LeaseRecord, error) {
	nc, err := b.adminConn(h)
	if err != nil {
		return nil, err
	}
	defer nc.Close()
	data, err := proto.Marshal(&thalmeshv1.LeaseGet{Role: "hub"})
	if err != nil {
		return nil, err
	}
	reply, err := nc.Request(b.Scope.Name+".hub.lease.get", data, 5*time.Second)
	if err != nil {
		return nil, fmt.Errorf("lease.get on %s: %w", h.ID, err)
	}
	if len(reply.Data) == 0 {
		return nil, nil
	}
	var sr thalmeshv1.SignedRecord
	if err := proto.Unmarshal(reply.Data, &sr); err != nil {
		return nil, err
	}
	r, err := b.Scope.Roster()
	if err != nil {
		return nil, err
	}
	return r.VerifyLease(&sr)
}
