package vectors

import (
	"fmt"
	"os"
	"path/filepath"

	"github.com/thalmesh/thalmesh/identity/epoch"
	"github.com/thalmesh/thalmesh/identity/idkey"
)

// Key files written by every language (testdata/keyfiles/<lang>/) for the
// same fixed keys; every language's tests load the files of all three
// (contracts 1.2 layout: identity.key, epoch/<id>.key with its sidecars).
const (
	KeyFileCreatedMs    = int64(1_800_000_000_000)
	KeyFileSupersededMs = int64(1_800_086_400_000)
)

// KeyFilesFile is testdata/keyfiles/expected.json.
type KeyFilesFile struct {
	Description       string `json:"description"`
	IdentityScalar    string `json:"identity_private_scalar"`
	IdentityPublicKey string `json:"identity_public_key"`
	IdentityKeyID     string `json:"identity_key_id"`
	EpochScalar       string `json:"epoch_private_scalar"`
	EpochPublicKey    string `json:"epoch_public_key"`
	EpochKeyID        string `json:"epoch_key_id"`
	EpochCreatedMs    int64  `json:"epoch_created_at_unix_ms"`
	EpochSupersededMs int64  `json:"epoch_superseded_at_unix_ms"`
}

// KeyFilesVectors describes the fixed keys every language writes.
func KeyFilesVectors() KeyFilesFile {
	id := Key("keyfile identity")
	ep := EpochKey("keyfile", KeyFileCreatedMs)
	return KeyFilesFile{
		Description: "Key files: each language writes these keys to keyfiles/<lang>/ (identity.key; epoch/<epoch_key_id>.key, .created, " +
			".superseded) and loads the files of every language. The scalars are given so writers can rebuild the keys.",
		IdentityScalar:    Hex(scalar("keyfile identity")),
		IdentityPublicKey: Hex(id.PublicKey().Bytes()), IdentityKeyID: id.PublicKey().KeyID().String(),
		EpochScalar: Hex(scalar("epoch keyfile")), EpochPublicKey: Hex(ep.PublicKey()), EpochKeyID: ep.ID.String(),
		EpochCreatedMs: KeyFileCreatedMs, EpochSupersededMs: KeyFileSupersededMs,
	}
}

// WriteGoKeyFiles writes Go's key files to dir (testdata/keyfiles/go).
func WriteGoKeyFiles(dir string) error {
	if err := idkey.SaveIdentityKey(filepath.Join(dir, "identity.key"), Key("keyfile identity")); err != nil {
		return err
	}
	ep := EpochKey("keyfile", KeyFileCreatedMs)
	ep.SupersededAtUnixMs = KeyFileSupersededMs
	st := &epoch.FileStore{Dir: filepath.Join(dir, "epoch")}
	return st.Save(ep)
}

// CheckKeyFiles loads one language's key files and compares them with the
// expected keys.
func CheckKeyFiles(dir string) error {
	want := KeyFilesVectors()
	id, err := idkey.LoadIdentityKey(filepath.Join(dir, "identity.key"))
	if err != nil {
		return fmt.Errorf("%s identity.key: %w", dir, err)
	}
	if id.PublicKey().KeyID().String() != want.IdentityKeyID {
		return fmt.Errorf("%s identity.key: another key", dir)
	}
	keys, unreadable, err := (&epoch.FileStore{Dir: filepath.Join(dir, "epoch")}).List()
	if err != nil || len(unreadable) != 0 || len(keys) != 1 {
		return fmt.Errorf("%s epoch: %v %v, %d keys", dir, err, unreadable, len(keys))
	}
	k := keys[0]
	if k.ID.String() != want.EpochKeyID || k.CreatedAtUnixMs != want.EpochCreatedMs || k.SupersededAtUnixMs != want.EpochSupersededMs {
		return fmt.Errorf("%s epoch: %s created %d superseded %d", dir, k.ID, k.CreatedAtUnixMs, k.SupersededAtUnixMs)
	}
	return nil
}

// keyFileDirs lists the language directories present under testdata/keyfiles.
func keyFileDirs(root string) ([]string, error) {
	entries, err := os.ReadDir(root)
	if err != nil {
		return nil, err
	}
	var out []string
	for _, e := range entries {
		if e.IsDir() {
			out = append(out, filepath.Join(root, e.Name()))
		}
	}
	return out, nil
}
