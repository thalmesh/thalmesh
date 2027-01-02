package rosterdir

import (
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
)

// A record that was reported written or removed must not come back or go away
// with a power cut: the directory is synced after each.
func TestPutAndDeleteSyncTheDirectory(t *testing.T) {
	var synced []string
	real := syncDir
	syncDir = func(dir string) error {
		synced = append(synced, dir)
		return real(dir)
	}
	defer func() { syncDir = real }()

	d := Dir{Path: t.TempDir()}
	if err := d.Put("node.a", &thalmeshv1.SignedRecord{}); err != nil {
		t.Fatal(err)
	}
	if err := d.Delete("node.a"); err != nil {
		t.Fatal(err)
	}
	if len(synced) != 2 || synced[0] != d.Path || synced[1] != d.Path {
		t.Fatalf("synced %v, want %s twice", synced, d.Path)
	}
}
