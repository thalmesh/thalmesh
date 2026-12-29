package idkey

import (
	"crypto/x509"
	"encoding/pem"
	"errors"
	"os"
	"path/filepath"
)

// Key files are PKCS#8 in PEM ("PRIVATE KEY"), mode 0600, written to a
// temporary file, synced, renamed into place and the directory synced (contracts 1.2: plain files
// under the agent's state dir, no Keychain).

// WriteKeyFile writes a PKCS#8 DER private key to path atomically.
func WriteKeyFile(path string, pkcs8 []byte) error {
	pemBytes := pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: pkcs8})
	defer clear(pemBytes)
	return WriteSecretFile(path, pemBytes)
}

// WriteSecretFile writes data to path with mode 0600: to a temporary file
// in the same directory, synced, renamed into place, and the directory
// synced.
func WriteSecretFile(path string, data []byte) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o700); err != nil {
		return err
	}
	tmp, err := os.CreateTemp(filepath.Dir(path), ".key-*")
	if err != nil {
		return err
	}
	defer os.Remove(tmp.Name()) // no-op after the rename
	if err := tmp.Chmod(0o600); err != nil {
		tmp.Close()
		return err
	}
	if _, err := tmp.Write(data); err != nil {
		tmp.Close()
		return err
	}
	if err := tmp.Sync(); err != nil {
		tmp.Close()
		return err
	}
	if err := tmp.Close(); err != nil {
		return err
	}
	if err := os.Rename(tmp.Name(), path); err != nil {
		return err
	}
	return SyncDir(filepath.Dir(path))
}

// SyncDir fsyncs a directory, so a rename or removal in it survives a power
// loss. On macOS, Go's File.Sync uses F_FULLFSYNC.
func SyncDir(dir string) error {
	d, err := os.Open(dir)
	if err != nil {
		return err
	}
	defer d.Close()
	return d.Sync()
}

// ReadKeyFile returns the PKCS#8 DER from a key file.
func ReadKeyFile(path string) ([]byte, error) {
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, err
	}
	block, _ := pem.Decode(data)
	if block == nil || block.Type != "PRIVATE KEY" {
		return nil, errors.New("idkey: not a PEM PRIVATE KEY file")
	}
	return block.Bytes, nil
}

// SaveIdentityKey writes k to path.
func SaveIdentityKey(path string, k *PrivateKey) error {
	der, err := x509.MarshalPKCS8PrivateKey(k.key)
	if err != nil {
		return err
	}
	return WriteKeyFile(path, der)
}

// LoadIdentityKey reads an identity key written by SaveIdentityKey.
func LoadIdentityKey(path string) (*PrivateKey, error) {
	der, err := ReadKeyFile(path)
	if err != nil {
		return nil, err
	}
	k, err := x509.ParsePKCS8PrivateKey(der)
	if err != nil {
		return nil, err
	}
	raw, err := privateScalar(k)
	if err != nil {
		return nil, err
	}
	return ParsePrivateKey(raw)
}
