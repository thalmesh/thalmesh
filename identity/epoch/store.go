package epoch

import (
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"strconv"
	"strings"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// FileStore keeps epoch keys as files keys/<scope>/epoch/<epoch_key_id
// hex>.key (contracts 1.2): PKCS#8 PEM, mode 0600. Two sidecars hold unix
// milliseconds, so the deletion rule does not depend on file times:
// <id>.created, and <id>.superseded once the key's successor was published.
// Every write is atomic and synced, and so is the directory.
type FileStore struct {
	Dir string
}

// Save writes the key, synced, before anything publishes it. The sidecar
// comes first: List finds keys by their .key file.
func (s *FileStore) Save(k Key) error {
	der, err := k.PKCS8()
	if err != nil {
		return err
	}
	if err := writeMs(s.path(k.ID, ".created"), k.CreatedAtUnixMs); err != nil {
		return err
	}
	if k.SupersededAtUnixMs != 0 {
		if err := writeMs(s.path(k.ID, ".superseded"), k.SupersededAtUnixMs); err != nil {
			return err
		}
	}
	return idkey.WriteKeyFile(s.path(k.ID, ".key"), der)
}

// MarkSuperseded records when the key's successor was published.
func (s *FileStore) MarkSuperseded(id idkey.KeyID, atUnixMs int64) error {
	return writeMs(s.path(id, ".superseded"), atUnixMs)
}

func writeMs(path string, ms int64) error {
	return idkey.WriteSecretFile(path, []byte(strconv.FormatInt(ms, 10)+"\n"))
}

// List loads every stored key. A key file that cannot be read does not stop
// it: that key is left out and reported in unreadable, so rotation and the
// deletion of the other keys go on.
func (s *FileStore) List() (keys []Key, unreadable []error, err error) {
	entries, err := os.ReadDir(s.Dir)
	if errors.Is(err, fs.ErrNotExist) {
		return nil, nil, nil
	}
	if err != nil {
		return nil, nil, err
	}
	for _, e := range entries {
		name, ok := strings.CutSuffix(e.Name(), ".key")
		if !ok || strings.HasPrefix(name, ".") {
			continue
		}
		id, err := idkey.ParseKeyID(name)
		if err != nil {
			unreadable = append(unreadable, fmt.Errorf("%s: %w", e.Name(), err))
			continue
		}
		k, err := s.load(id)
		if err != nil {
			unreadable = append(unreadable, fmt.Errorf("%s: %w", e.Name(), err))
			continue
		}
		keys = append(keys, k)
	}
	return keys, unreadable, nil
}

func readMs(path string) (int64, error) {
	raw, err := os.ReadFile(path)
	if err != nil {
		return 0, err
	}
	return strconv.ParseInt(strings.TrimSpace(string(raw)), 10, 64)
}

func (s *FileStore) load(id idkey.KeyID) (Key, error) {
	der, err := idkey.ReadKeyFile(s.path(id, ".key"))
	if err != nil {
		return Key{}, err
	}
	created, err := readMs(s.path(id, ".created"))
	if err != nil {
		return Key{}, err
	}
	k, err := keyFromPKCS8(der, created)
	clear(der)
	if err != nil {
		return Key{}, err
	}
	if k.ID != id {
		return Key{}, errors.New("epoch: key file name does not match its key")
	}
	if at, err := readMs(s.path(id, ".superseded")); err == nil {
		k.SupersededAtUnixMs = at
	} else if !errors.Is(err, fs.ErrNotExist) {
		return Key{}, err
	}
	return k, nil
}

// Delete removes a key and its sidecars, then syncs the directory. The
// private key is gone from the file system; copies in memory are the
// caller's to drop.
func (s *FileStore) Delete(id idkey.KeyID) error {
	for _, ext := range []string{".key", ".created", ".superseded"} {
		if err := os.Remove(s.path(id, ext)); err != nil && !errors.Is(err, fs.ErrNotExist) {
			return err
		}
	}
	return idkey.SyncDir(s.Dir)
}

// ByID loads the key a RecipientWrap names; receivers never try keys.
func (s *FileStore) ByID(id idkey.KeyID) (Key, bool) {
	k, err := s.load(id)
	return k, err == nil
}

func (s *FileStore) path(id idkey.KeyID, ext string) string {
	return filepath.Join(s.Dir, id.String()+ext)
}
