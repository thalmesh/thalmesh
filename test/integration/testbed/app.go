package testbed

import (
	"encoding/hex"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"

	"github.com/thalmesh/thalmesh/identity/epoch"
	"github.com/thalmesh/thalmesh/identity/idkey"
)

// appNode is one roster entry as the app driver reads it. The app client keeps a static roster today; it gets
// these from the verified roster (only valid, unrevoked members).
type appNode struct {
	NodeID         string `json:"node_id"`
	Mailbox        string `json:"mailbox"`
	IdentityPublic string `json:"identity_public_key"`
	EpochKeyID     string `json:"epoch_key_id"`
	EpochPublic    string `json:"epoch_public_key"`
}

type appConfig struct {
	Scope           string    `json:"scope"`
	Node            string    `json:"node"`
	Mailbox         string    `json:"mailbox"`
	NKeySeed        string    `json:"nkey_seed"`
	CAFile          string    `json:"ca_file"`
	Hubs            []string  `json:"hubs"`
	IdentityPrivate string    `json:"identity_private_key"`
	EpochPrivate    string    `json:"epoch_private_key"`
	Roster          []appNode `json:"roster"`
}

// WriteAppConfig writes the app driver's config: its own keys (hex scalars), its NATS seed, the hubs' WebSocket
// URLs in ScopeRecord order and the roster's nodes with their current epoch keys.
func (b *Bed) WriteAppConfig() (string, error) {
	r, err := b.HubRoster(b.Hubs[b.Scope.Hubs[0]])
	if err != nil {
		return "", err
	}
	scalar, epochScalar, seed, err := b.appKeys()
	if err != nil {
		return "", err
	}
	cfg := appConfig{
		Scope: b.Scope.Name, Node: b.App.ID, Mailbox: b.App.Mailbox, NKeySeed: seed, CAFile: b.certs.CA,
		IdentityPrivate: hex.EncodeToString(scalar), EpochPrivate: hex.EncodeToString(epochScalar),
	}
	for _, h := range r.Hubs() {
		cfg.Hubs = append(cfg.Hubs, h.Record.GetAppWebsocketUrls()...)
	}
	for _, n := range r.Nodes() {
		e, ok := r.CurrentEpochKey(n.Record.GetNodeId())
		if !ok {
			continue
		}
		cfg.Roster = append(cfg.Roster, appNode{
			NodeID: n.Record.GetNodeId(), Mailbox: n.Record.GetMailbox(),
			IdentityPublic: hex.EncodeToString(n.PublicKey.Bytes()),
			EpochKeyID:     e.EpochKeyID.String(), EpochPublic: hex.EncodeToString(e.PublicKey),
		})
	}
	path := filepath.Join(b.Dir, AppOne, "app.json")
	return path, writeJSON(path, cfg)
}

// appKeys reads the app's keys from its state folder: the identity and epoch private scalars and the NATS seed.
func (b *Bed) appKeys() (identity, epochKey []byte, seed string, err error) {
	keys := filepath.Join(b.App.State, "keys", b.Scope.Name)
	id, err := idkey.LoadIdentityKey(filepath.Join(keys, "identity.key"))
	if err != nil {
		return nil, nil, "", err
	}
	if identity, err = id.Bytes(); err != nil {
		return nil, nil, "", err
	}
	epochs, _, err := (&epoch.FileStore{Dir: filepath.Join(keys, "epoch")}).List()
	if err != nil {
		return nil, nil, "", err
	}
	if len(epochs) != 1 {
		return nil, nil, "", fmt.Errorf("the app has %d epoch keys, want 1", len(epochs))
	}
	nk, err := os.ReadFile(filepath.Join(keys, "nats.nk"))
	return identity, epochs[0].Private.Bytes(), strings.TrimSpace(string(nk)), err
}

// StartApp starts the app driver: it connects to the hubs over WebSocket as the app, pulls its mailbox, opens what
// it receives, sends the end-to-end acks and acks the hub. It ends after count Bodies plus a quiet period.
func (b *Bed) StartApp(count int, within time.Duration) (*Recv, error) {
	if b.Tools.AppDriver == "" {
		return nil, errors.New("the app driver was not built (IT_APP_DRIVER is empty): see test/integration/README.md")
	}
	path, err := b.WriteAppConfig()
	if err != nil {
		return nil, err
	}
	return b.startDriver("app "+AppOne, filepath.Join(b.Dir, AppOne, "app"), b.Tools.AppDriver,
		"--config", path, "--count", strconv.Itoa(count), "--timeout", strconv.Itoa(int(within.Seconds())))
}
