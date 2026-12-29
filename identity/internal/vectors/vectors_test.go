package vectors

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
)

// TestFilesAreCurrent fails when a vector file differs from what the Go
// implementation produces now. Every expectation in the files is computed
// by the Go code (and each bad record is checked against the rule it was
// built to break), so this is also the Go side of the cross-language check.
// After an intended change: go run ./cmd/vectorgen.
func TestFilesAreCurrent(t *testing.T) {
	for path, v := range Files() {
		want, err := Encode(v)
		if err != nil {
			t.Fatal(err)
		}
		got, err := os.ReadFile(filepath.Join("..", "..", "testdata", path))
		if err != nil {
			t.Fatal(err)
		}
		if !bytes.Equal(got, want) {
			t.Errorf("%s is stale: run go run ./cmd/vectorgen", path)
		}
	}
}

// TestGoKeyFilesAreCurrent: Go's committed key files are what it writes now.
func TestGoKeyFilesAreCurrent(t *testing.T) {
	tmp := t.TempDir()
	if err := WriteGoKeyFiles(tmp); err != nil {
		t.Fatal(err)
	}
	committed := filepath.Join("..", "..", "testdata", "keyfiles", "go")
	err := filepath.WalkDir(tmp, func(path string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return err
		}
		rel, _ := filepath.Rel(tmp, path)
		want, _ := os.ReadFile(path)
		got, err := os.ReadFile(filepath.Join(committed, rel))
		if err != nil || !bytes.Equal(got, want) {
			t.Errorf("keyfiles/go/%s is stale: run go run ./cmd/vectorgen", rel)
		}
		return nil
	})
	if err != nil {
		t.Fatal(err)
	}
}

// TestKeyFilesOfEveryLanguage loads the key files each language wrote.
func TestKeyFilesOfEveryLanguage(t *testing.T) {
	dirs, err := keyFileDirs(filepath.Join("..", "..", "testdata", "keyfiles"))
	if err != nil {
		t.Fatal(err)
	}
	for _, d := range dirs {
		if err := CheckKeyFiles(d); err != nil {
			t.Error(err)
		}
	}
	if len(dirs) == 0 {
		t.Fatal("no key files")
	}
}
