// Command vectorgen writes the shared test vectors to identity/testdata.
// Run it from identity/: go run ./cmd/vectorgen
package main

import (
	"fmt"
	"os"
	"path/filepath"

	"github.com/thalmesh/thalmesh/identity/internal/vectors"
)

func main() {
	for path, v := range vectors.Files() {
		b, err := vectors.Encode(v)
		if err != nil {
			fail(err)
		}
		full := filepath.Join("testdata", path)
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			fail(err)
		}
		if err := os.WriteFile(full, b, 0o644); err != nil {
			fail(err)
		}
		fmt.Println("wrote", full)
	}
	if err := vectors.WriteGoKeyFiles(filepath.Join("testdata", "keyfiles", "go")); err != nil {
		fail(err)
	}
	fmt.Println("wrote testdata/keyfiles/go")
}

func fail(err error) {
	fmt.Fprintln(os.Stderr, "vectorgen:", err)
	os.Exit(1)
}
