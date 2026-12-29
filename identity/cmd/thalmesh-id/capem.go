package main

import (
	"bytes"
	"crypto/x509"
	"encoding/pem"
	"errors"
	"fmt"
)

// checkCAPEM accepts only PEM made of one or more CERTIFICATE blocks that
// each parse as a CA certificate, with nothing but whitespace around and
// between them, no headers.
// The hub CA travels in the signed bundle and becomes a trust anchor, so
// anything else is refused.
func checkCAPEM(data []byte) error {
	rest := data
	n := 0
	for {
		before := rest
		var blk *pem.Block
		blk, rest = pem.Decode(before)
		if blk == nil {
			rest = before
			break
		}
		// pem.Decode skips text ahead of a block; only whitespace may be there.
		if i := bytes.Index(before, []byte("-----BEGIN")); i < 0 || len(bytes.TrimSpace(before[:i])) != 0 {
			return fmt.Errorf("CA PEM: unexpected data before block %d", n+1)
		}
		if len(blk.Headers) != 0 {
			return fmt.Errorf("CA PEM: block %d has headers", n+1)
		}
		if blk.Type != "CERTIFICATE" {
			return fmt.Errorf("CA PEM: block %d is %q, not CERTIFICATE", n+1, blk.Type)
		}
		c, err := x509.ParseCertificate(blk.Bytes)
		if err != nil {
			return fmt.Errorf("CA PEM: block %d: %w", n+1, err)
		}
		if !c.IsCA {
			return fmt.Errorf("CA PEM: block %d is not a CA certificate", n+1)
		}
		n++
	}
	if n == 0 {
		return errors.New("CA PEM: no PEM block found")
	}
	if len(bytes.TrimSpace(rest)) != 0 {
		return errors.New("CA PEM: unexpected data after the last block")
	}
	// pem.Decode skips a malformed BEGIN block; every BEGIN must have been one of ours.
	if bytes.Count(data, []byte("-----BEGIN")) != n {
		return errors.New("CA PEM: a BEGIN line is not part of a valid block")
	}
	return nil
}
