package vectors

import (
	"math"

	"github.com/thalmesh/thalmesh/identity/epoch"
)

// EpochFile is testdata/epoch/deletion.json: the deletion rule of SPEC 3.
type EpochFile struct {
	Description string         `json:"description"`
	Cases       []DeletionCase `json:"cases"`
}

// DeletionCase: keys (id is any label), now, and which keys are deletable.
type DeletionCase struct {
	Name      string        `json:"name"`
	Keys      []DeletionKey `json:"keys"`
	NowUnixMs int64         `json:"now_unix_ms"`
	Deletable []string      `json:"deletable"`
}

// DeletionKey is one held key.
type DeletionKey struct {
	ID                 string `json:"epoch_key_id"`
	CreatedAtUnixMs    int64  `json:"created_at_unix_ms"`
	SupersededAtUnixMs int64  `json:"superseded_at_unix_ms"`
}

const dayMs = int64(86_400_000)

// EpochVectors builds the deletion cases with Go's epoch.Deletable.
func EpochVectors() EpochFile {
	f := EpochFile{Description: "epoch key deletion: a key goes once now >= superseded_at + 8 days (saturating); never the newest; never one whose successor was not published (superseded_at 0)."}
	k := func(name string, created, superseded int64) DeletionKey {
		return DeletionKey{ID: EpochKey(name, created).ID.String(), CreatedAtUnixMs: created, SupersededAtUnixMs: superseded}
	}
	for _, c := range []struct {
		name string
		keys []DeletionKey
		now  int64
	}{
		{"one day before the deadline", []DeletionKey{k("d0", 1, dayMs+5), k("d1", dayMs, 0)}, 9*dayMs + 4},
		{"at the deadline", []DeletionKey{k("d0", 1, dayMs+5), k("d1", dayMs, 0)}, 9*dayMs + 5},
		{"successor never published", []DeletionKey{k("d0", 1, 0), k("d1", dayMs, 0)}, 100 * dayMs},
		{"only the newest", []DeletionKey{k("d0", 1, 0)}, 100 * dayMs},
		{"superseded_at near the int64 limit", []DeletionKey{k("d0", 1, math.MaxInt64-5), k("d1", dayMs, 0)}, math.MaxInt64},
	} {
		var keys []epoch.Key
		for _, dk := range c.keys {
			ek := findKey(dk)
			ek.SupersededAtUnixMs = dk.SupersededAtUnixMs
			keys = append(keys, ek)
		}
		dc := DeletionCase{Name: c.name, Keys: c.keys, NowUnixMs: c.now, Deletable: []string{}}
		for _, id := range epoch.Deletable(keys, c.now) {
			dc.Deletable = append(dc.Deletable, id.String())
		}
		f.Cases = append(f.Cases, dc)
	}
	return f
}

// findKey rebuilds the fixed key a DeletionKey names.
func findKey(dk DeletionKey) epoch.Key {
	for _, n := range []string{"d0", "d1"} {
		if k := EpochKey(n, dk.CreatedAtUnixMs); k.ID.String() == dk.ID {
			return k
		}
	}
	panic("vectors: unknown deletion key")
}
