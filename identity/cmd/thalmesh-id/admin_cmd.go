package main

import (
	"encoding/hex"
	"errors"
	"fmt"
	"math"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// putAdmin signs and writes an admin record (contracts 1.4). It evaluates
// the roster with the new record first and refuses when the admin would not
// be valid or any admin, hub or node would drop out (for instance a
// nats_user another admin or a node already holds: A2 or N4). Records in
// with (init's scope record) are checked with it and written first.
func putAdmin(e env, f rootSigned, root *idkey.PrivateKey, with ...write) error {
	raw, err := hex.DecodeString(f.adminPub)
	if err != nil {
		return fmt.Errorf("--admin-pub: %w", err)
	}
	pub, err := idkey.ParsePublicKey(raw)
	if err != nil {
		return fmt.Errorf("--admin-pub: %w", err)
	}
	id := pub.KeyID()
	if id == root.PublicKey().KeyID() {
		return errors.New("--admin-pub is the scope root's key; the root cannot also be an admin")
	}
	if !roster.ValidNATSUser(f.natsUser) {
		return fmt.Errorf("--nats-user %q is not a user nkey", f.natsUser)
	}
	d := rosterdir.Dir{Path: f.dir}
	rk := roster.RootKey{Scope: f.scope, PublicKey: root.PublicKey()}
	now := e.now().UnixMilli()
	before, rejected, snap, err := d.Load(rk, now)
	if err != nil {
		return err
	}
	if err := mustRead(snap, rejected); err != nil {
		return err
	}
	sr, err := roster.Sign(root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
		Scope: f.scope, AdminPublicKey: pub.Bytes(), KeyId: id[:], Label: f.label, NatsUser: f.natsUser,
		IssuedAtUnixMs: issuedAt(snap, root.PublicKey(), id, now),
	})
	if err != nil {
		return err
	}
	writes := append(with, write{rosterdir.AdminKey(id), sr})
	if err := checkAdmin(rk, before, snap, writes, id, now); err != nil {
		return err
	}
	for _, w := range writes {
		if err := d.Put(w.key, w.rec); err != nil {
			return err
		}
	}
	fmt.Fprintf(e.stdout, "admin %s\n", id)
	return nil
}

// checkAdmin evaluates the roster with the new admin record.
func checkAdmin(rk roster.RootKey, before *roster.Roster, snap rosterdir.Snapshot, writes []write, id idkey.KeyID, now int64) error {
	after := evaluate(rk, snap, writes, now)
	if !after.IsAdmin(id) {
		return fmt.Errorf("admin %s would not be valid with this record (revoked, or its nats_user is taken: see roster show)", id)
	}
	if c := diff(before, after, append(adminKeyIDs(snap), id)); len(c.lost) > 0 {
		return fmt.Errorf("this admin record would make invalid: %s (a nats_user they hold?)", listed(c.lost))
	}
	return nil
}

// issuedAt is now, or one past the newest root-signed record of the admin
// stored (under admin.<id> or a conflict key) when that is not older: a
// re-issued admin record is the newest, so it wins (A2) once hubs hold the
// others too. Records the root did not sign are ignored.
func issuedAt(snap rosterdir.Snapshot, root idkey.PublicKey, id idkey.KeyID, now int64) int64 {
	at := now
	for _, sr := range snap.Records {
		var a thalmeshv1.AdminRecord
		if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_ADMIN || !signedByRoot(sr, root) || proto.Unmarshal(sr.GetRecord(), &a) != nil {
			continue
		}
		if k, ok := idkey.KeyIDFromBytes(a.GetKeyId()); ok && k == id && a.GetIssuedAtUnixMs() >= at && a.GetIssuedAtUnixMs() < math.MaxInt64 {
			at = a.GetIssuedAtUnixMs() + 1
		}
	}
	return at
}

func signedByRoot(sr *thalmeshv1.SignedRecord, root idkey.PublicKey) bool {
	id, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId())
	return ok && id == root.KeyID() &&
		root.Verify(roster.RecordContext, roster.SignatureInput(sr.GetType(), sr.GetRecord()), sr.GetSignature().GetValue())
}
