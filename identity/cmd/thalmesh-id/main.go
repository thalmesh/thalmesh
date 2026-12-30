// Command thalmesh-id administers identities of a Thalmesh scope
// (contracts 1.7, identity/SPEC.md): signing keys, the roster records an
// admin signs, pairing a new device with the root-bound code, and the
// device's epoch key rotation.
//
// Roster records are written to and read from a roster directory (see
// package rosterdir); moving them to and from the hubs is not this tool's.
// Every record a command reads is verified against the scope root first.
package main

import (
	"fmt"
	"io"
	"os"
	"time"
)

const usage = `usage: thalmesh-id <command> [flags]

  keygen --out FILE                          make a P-256 signing key (PKCS#8 PEM, 0600)
  roster init --dir D --scope S --root-key K --admin-pub HEX --nats-user U [--label L] [--hub ID]...
  roster add-admin --dir D --scope S --root-key K --admin-pub HEX --nats-user U [--label L]
  roster set-hubs --dir D --scope S --root-key K --hub ID...
  roster revoke --dir D --scope S --root-pub HEX --signer-key K (--node ID | --admin KEYID)
                [--reason lost|retired|compromised] [--resign-key A]
                [--keep KEYID@HASH]... [--drop KEYID@HASH]... [--drop-all]
                [--keep-node ID@HASH]... [--drop-node ID@HASH]... [--drop-all-nodes]
                [--keep-revocation KEYID@HASH]... [--drop-revocation KEYID@HASH]... [--drop-all-revocations]
                [--keep-claim HOST=ROLE@EPOCH]... [--drop-claim HOST=ROLE@EPOCH]... [--drop-all-claims]
                (a run with a decision missing changes nothing and lists the records to decide next, with their ids;
                --drop-all... drops what no --keep... names)
                [--allow-revive ID]... [--nats-seed FILE] [--ca FILE] [--offline-i-know]
  roster claim --dir D --scope S --root-pub HEX --admin-key A --host ID (--scheduler ROLE | --no-scheduler)
                [--nats-seed FILE] [--ca FILE] [--offline-i-know] [--high-epoch-i-know]
                                                                     says whose task orders a host takes
  roster show --dir D --scope S --root-pub HEX
  pair join --state D --scope S --node ID [--kind node|app]          step 1: prints the commitment
  pair join --state D --scope S --challenge X                        step 3: prints the request and the code
  pair join --state D --scope S --complete BUNDLE                    step 6: checks the bundle, writes the scope config
  pair approve begin --state D --scope S --root-pub HEX --admin-key A --commitment C   step 2: prints the challenge
  pair approve finish --state D --scope S --dir D --root-pub HEX --admin-key A --request R
                [--role R]... [--hub-leaf-url U]... [--app-ws-url U]... [--ca-hint P] [--ca FILE] [--re-enrol] [--peer-nats-user U]
                                                                     steps 4-6: asks, signs, prints the bundle
                                                                     --ca FILE: hub CA certificates (PEM, basicConstraints CA:TRUE, e.g.
                                                                     openssl req -x509 ... -addext basicConstraints=critical,CA:TRUE)
  epoch rotate --state D --scope S --dir D [--app]
`

// env is what commands read and write besides their flags; tests replace it.
type env struct {
	stdin  io.Reader
	stdout io.Writer
	now    func() time.Time
	fetch  hubFetcher // nil: the hubs over NATS (tests replace it)
}

func main() {
	e := env{stdin: os.Stdin, stdout: os.Stdout, now: time.Now}
	if err := run(e, os.Args[1:]); err != nil {
		fmt.Fprintln(os.Stderr, "thalmesh-id:", err)
		os.Exit(1)
	}
}

// run dispatches one command line.
func run(e env, args []string) error {
	if len(args) == 0 {
		return usageError()
	}
	switch {
	case args[0] == "keygen":
		return keygen(e, args[1:])
	case len(args) > 1 && args[0] == "roster":
		return rosterCommand(e, args[1], args[2:])
	case len(args) > 1 && args[0] == "pair" && args[1] == "join":
		return pairJoin(e, args[2:])
	case len(args) > 2 && args[0] == "pair" && args[1] == "approve":
		return pairApprove(e, args[2], args[3:])
	case len(args) > 1 && args[0] == "epoch" && args[1] == "rotate":
		return epochRotate(e, args[2:])
	}
	return usageError()
}

func usageError() error { return fmt.Errorf("unknown command\n%s", usage) }
