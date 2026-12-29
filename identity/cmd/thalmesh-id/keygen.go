package main

import (
	"errors"
	"fmt"
	"os"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// keygen makes a signing key: a scope root, an admin key or an identity key.
func keygen(e env, args []string) error {
	fs := newFlags("keygen")
	out := fs.String("out", "", "key file to write")
	if err := fs.Parse(args); err != nil {
		return err
	}
	if err := need(map[string]string{"out": *out}); err != nil {
		return err
	}
	if _, err := os.Stat(*out); err == nil {
		return errors.New("refusing to overwrite " + *out)
	}
	k, err := idkey.GenerateKey()
	if err != nil {
		return err
	}
	if err := idkey.SaveIdentityKey(*out, k); err != nil {
		return err
	}
	printKey(e, k.PublicKey())
	return nil
}

func printKey(e env, pub idkey.PublicKey) {
	fmt.Fprintf(e.stdout, "public_key %x\nkey_id %s\n", pub.Bytes(), pub.KeyID())
}
