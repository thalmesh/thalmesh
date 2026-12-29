package main

import (
	"encoding/hex"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// scopeConfig is what a completed pairing writes for the node agent: the
// root anchor, the device's own ids and the hubs from signed records.
type scopeConfig struct {
	Scope         string      `json:"scope"`
	RootPublicKey string      `json:"root_public_key"`
	NodeID        string      `json:"node_id"`
	Kind          string      `json:"kind"`
	Mailbox       string      `json:"mailbox"`
	NATSUser      string      `json:"nats_user"`
	Hubs          []hubConfig `json:"hubs"`
	CAFile        string      `json:"ca_file,omitempty"` // relative to this file's directory
}

type hubConfig struct {
	NodeID           string   `json:"node_id"`
	HubLeafURLs      []string `json:"hub_leaf_urls"`
	AppWebSocketURLs []string `json:"app_websocket_urls"`
}

// joinComplete checks the approver's bundle against the kept challenge and
// the device's own keys, then writes the scope config.
func joinComplete(e env, f joinFlags) error {
	p, j, err := resume(e, f)
	if err != nil {
		return err
	}
	if p.Challenge == "" {
		return fmt.Errorf("no challenge seen yet; run --challenge first")
	}
	raw, err := untext(f.complete)
	if err != nil {
		return fmt.Errorf("--complete: %w", err)
	}
	var b thalmeshv1.SignedJoinBundle
	if err := proto.Unmarshal(raw, &b); err != nil {
		return fmt.Errorf("--complete: %w", err)
	}
	joined, err := j.Complete(&b, e.now().UnixMilli())
	if err != nil {
		return err
	}
	cfg := scopeConfig{
		Scope: f.scope, RootPublicKey: hex.EncodeToString(joined.Root.PublicKey.Bytes()),
		NodeID: joined.Node.Record.GetNodeId(), Kind: f.kindOf(joined.Node.Record),
		Mailbox: joined.Node.Record.GetMailbox(), NATSUser: joined.Node.Record.GetNatsUser(),
	}
	for _, h := range joined.Hubs {
		cfg.Hubs = append(cfg.Hubs, hubConfig{h.Record.GetNodeId(), h.Record.GetHubLeafUrls(), h.Record.GetAppWebsocketUrls()})
	}
	if err := writeCA(f, joined.HubCAPEM, &cfg); err != nil {
		return err
	}
	if err := writeJSON(scopeConfigPath(f.state, f.scope), cfg); err != nil {
		return err
	}
	// Only now that the scope file no longer names it: a stale CA from an earlier pairing.
	if cfg.CAFile == "" {
		if err := os.Remove(caFilePath(f)); err != nil && !errors.Is(err, fs.ErrNotExist) {
			return err
		}
	}
	os.Remove(joinPendingPath(f.state, f.scope))
	fmt.Fprintf(e.stdout, "joined scope %s as %s with %d hubs\n", f.scope, cfg.NodeID, len(cfg.Hubs))
	return nil
}

func (f joinFlags) kindOf(n *thalmeshv1.NodeRecord) string {
	if n.GetKind() == thalmeshv1.DeviceKind_DEVICE_KIND_APP {
		return "app"
	}
	return "node"
}

// writeCA stores the hub CA the verified bundle carried next to the scope
// file, before the scope file names it. Nothing is written for a bundle
// without one; joinComplete then removes a CA file left by an earlier pairing.
func writeCA(f joinFlags, caPEM []byte, cfg *scopeConfig) error {
	if len(caPEM) == 0 {
		return nil
	}
	if err := checkCAPEM(caPEM); err != nil {
		return fmt.Errorf("bundle: %w", err)
	}
	cfg.CAFile = f.scope + ".ca.pem"
	return idkey.WriteSecretFile(caFilePath(f), caPEM)
}

// caFilePath: <scope>.ca.pem next to the scope file belongs to pairing.
func caFilePath(f joinFlags) string {
	return filepath.Join(filepath.Dir(scopeConfigPath(f.state, f.scope)), f.scope+".ca.pem")
}
