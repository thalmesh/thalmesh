package epoch

import (
	"bytes"
	"math"
	"slices"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// Deletable returns the ids of keys that must be deleted at now: a key
// goes once its successor was published Retention ago (superseded_at + 8 d,
// contracts 1.3). A key whose successor was never published is never
// deletable, nor is the newest key, so a device that was off for days
// still opens what was sealed to its last key.
func Deletable(keys []Key, nowUnixMs int64) []idkey.KeyID {
	cur := newest(keys)
	var out []idkey.KeyID
	for _, k := range keys {
		if k.ID != cur.ID && k.SupersededAtUnixMs != 0 && deletableAt(k.SupersededAtUnixMs, nowUnixMs) {
			out = append(out, k.ID)
		}
	}
	slices.SortFunc(out, func(a, b idkey.KeyID) int { return bytes.Compare(a[:], b[:]) })
	return out
}

// Due reports whether a rotation is due: no key yet, or the newest older
// than interval (NodeInterval or AppInterval).
func Due(keys []Key, nowUnixMs int64, interval time.Duration) bool {
	var newest int64 = -1 << 63
	for _, k := range keys {
		newest = max(newest, k.CreatedAtUnixMs)
	}
	return len(keys) == 0 || nowUnixMs-newest >= interval.Milliseconds()
}

// Record builds the signed EpochKeyRecord that publishes k.
func Record(signer idkey.Signer, scope, nodeID string, k Key) (*thalmeshv1.SignedRecord, error) {
	return roster.Sign(signer, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, &thalmeshv1.EpochKeyRecord{
		Scope:           scope,
		NodeId:          nodeID,
		EpochKeyId:      k.ID[:],
		PublicKey:       k.PublicKey(),
		CreatedAtUnixMs: k.CreatedAtUnixMs,
	})
}

// Publisher writes a record to the scope's ROSTER bucket (key
// epoch.<node id>) on every hub it can reach. It is the boundary to the
// node agent and the app.
type Publisher interface {
	PublishEpochKey(rec *thalmeshv1.SignedRecord) error
}

// Result is what one rotation call did.
type Result struct {
	Current Key
	Deleted []idkey.KeyID
	// Unreadable lists key files that could not be loaded; they are left
	// alone and the rest of the rotation goes on.
	Unreadable []error
}

// Rotate runs one rotation step in the order of contracts 1.3: generate,
// write the private part to the store (synced), publish the record, and only
// then report the key as current. It publishes the newest key's record on
// every call, also when no rotation is due: the put is idempotent, and a key
// whose first publish failed is published on the next call. Once a publish
// succeeds, every older key not yet marked is marked superseded at now;
// deletion counts from there.
func Rotate(st *FileStore, signer idkey.Signer, scope, nodeID string, pub Publisher, nowUnixMs int64, interval time.Duration) (Result, error) {
	keys, unreadable, err := st.List()
	res := Result{Unreadable: unreadable}
	if err != nil {
		return res, err
	}
	if Due(keys, nowUnixMs, interval) {
		k, err := Generate(nowUnixMs)
		if err != nil {
			return res, err
		}
		if err := st.Save(k); err != nil {
			return res, err
		}
		keys = append(keys, k)
	}
	res.Current = newest(keys)
	if err := publish(signer, scope, nodeID, pub, res.Current); err != nil {
		return res, err
	}
	if err := markSuperseded(st, keys, res.Current, nowUnixMs); err != nil {
		return res, err
	}
	for _, id := range Deletable(keys, nowUnixMs) {
		if err := st.Delete(id); err != nil {
			return res, err
		}
		res.Deleted = append(res.Deleted, id)
	}
	return res, nil
}

func publish(signer idkey.Signer, scope, nodeID string, pub Publisher, k Key) error {
	rec, err := Record(signer, scope, nodeID, k)
	if err != nil {
		return err
	}
	return pub.PublishEpochKey(rec)
}

// markSuperseded stamps every key but cur that has no superseded_at yet.
func markSuperseded(st *FileStore, keys []Key, cur Key, nowUnixMs int64) error {
	for i := range keys {
		if keys[i].ID == cur.ID || keys[i].SupersededAtUnixMs != 0 {
			continue
		}
		if err := st.MarkSuperseded(keys[i].ID, nowUnixMs); err != nil {
			return err
		}
		keys[i].SupersededAtUnixMs = nowUnixMs
	}
	return nil
}

// newest is the key with the latest created_at; on a tie the greater id,
// so every call picks the same one.
func newest(keys []Key) Key {
	var out Key
	for i, k := range keys {
		if i == 0 || k.CreatedAtUnixMs > out.CreatedAtUnixMs ||
			k.CreatedAtUnixMs == out.CreatedAtUnixMs && bytes.Compare(k.ID[:], out.ID[:]) > 0 {
			out = k
		}
	}
	return out
}

// Age returns how old a destination's epoch key is at now. Senders log a
// warning above 7 days and still send; the app warns about its own key
// above 3 days (contracts 1.3).
func Age(k roster.EpochKey, nowUnixMs int64) time.Duration {
	return time.Duration(nowUnixMs-k.CreatedAtUnixMs) * time.Millisecond
}

// deletableAt: now >= superseded + Retention, saturating: a superseded_at
// so large that the sum would overflow is never due.
func deletableAt(superseded, now int64) bool {
	r := Retention.Milliseconds()
	if superseded > math.MaxInt64-r {
		return false
	}
	return now >= superseded+r
}
