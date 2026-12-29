package testbed

import (
	"io/fs"
	"os"
	"path/filepath"
)

// keepRun copies the run folder (logs, state, stores) to a folder that outlives the test and prints where it is. It
// runs after a failure when IT_KEEP=1, because t.TempDir is removed even for a failed test.
func (b *Bed) keepRun() {
	// integration.sh points TMPDIR at a run folder it removes at its end, so it passes the caller's folder as IT_KEEP_DIR.
	dst, err := os.MkdirTemp(os.Getenv("IT_KEEP_DIR"), "thalmesh-it-kept-")
	if err != nil {
		b.T.Logf("IT_KEEP: %v", err)
		return
	}
	err = filepath.WalkDir(b.Dir, func(path string, d fs.DirEntry, err error) error {
		if err != nil {
			return nil
		}
		rel, rerr := filepath.Rel(b.Dir, path)
		if rerr != nil {
			return nil
		}
		target := filepath.Join(dst, rel)
		switch {
		case d.IsDir():
			return os.MkdirAll(target, 0o700)
		case d.Type().IsRegular():
			data, rerr := os.ReadFile(path)
			if rerr != nil {
				return nil
			}
			return os.WriteFile(target, data, 0o600)
		}
		return nil
	})
	if err != nil {
		b.T.Logf("IT_KEEP: copy incomplete: %v", err)
	}
	b.T.Logf("IT_KEEP: the run folder of this failed test is kept in %s", dst)
}
