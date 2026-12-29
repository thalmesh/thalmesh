package vectors

import (
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/pairing"
)

// SASFile is testdata/sas/sas.json.
type SASFile struct {
	Description      string          `json:"description"`
	Pairings         []PairingVec    `json:"pairings"`
	Reveals          []RevealVec     `json:"reveals"`
	SecondChallenges []SecondChalVec `json:"second_challenges"`
	Bundles          []BundleVec     `json:"bundles"`
	// ApproverChecks: roster records (root and now of roster.json) and
	// requests with the approver's verdict.
	ApproverChecks ApproverChecks `json:"approver_checks"`
}

// SecondChalVec: a device that answered challenge first must refuse second
// for the same request (and accept first again).
type SecondChalVec struct {
	Request string `json:"request"`
	First   string `json:"first"`
	Second  string `json:"second"`
}

// PairingVec is one request R with its commitment, a challenge and the SAS.
type PairingVec struct {
	Request       string `json:"request"`
	Commitment    string `json:"commitment"`
	ApproverNonce string `json:"approver_nonce"`
	RootKeyID     string `json:"root_key_id"`
	AdminKeyID    string `json:"admin_key_id"`
	Challenge     string `json:"challenge"`
	SAS           string `json:"sas"`
}

// RevealVec asks: does request open commitment?
type RevealVec struct {
	Name       string `json:"name"`
	Commitment string `json:"commitment"`
	Request    string `json:"request"`
	Valid      bool   `json:"valid"`
}

// BundleVec is one join --complete: the device's request, the challenge it
// saw, the SignedJoinBundle it got, and the verdict.
type BundleVec struct {
	Name      string   `json:"name"`
	Request   string   `json:"request"`
	Challenge string   `json:"challenge"`
	Bundle    string   `json:"bundle"`
	NowUnixMs int64    `json:"now_unix_ms"`
	Valid     bool     `json:"valid"`
	Hubs      []HubVec `json:"hubs,omitempty"`
}

// HubVec is a hub the device takes from a valid bundle, in order.
type HubVec struct {
	NodeID      string   `json:"node_id"`
	HubLeafURLs []string `json:"hub_leaf_urls"`
}

func joinRequest(nodeID string) *thalmeshv1.JoinRequest {
	k := Key(nodeID)
	return &thalmeshv1.JoinRequest{
		Scope: Scope, NodeId: nodeID, Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: k.PublicKey().Bytes(), NatsUser: "U" + strings.Repeat("J", 55),
		Mailbox: "mboxjjjjjjjjjjjjjjjj", DeviceNonce: scalar("device nonce " + nodeID)[:16],
	}
}

func challenge(nonce string) *thalmeshv1.JoinChallenge {
	return &thalmeshv1.JoinChallenge{ApproverNonce: scalar(nonce)[:16], RootKeyId: keyID(Key("root")), AdminKeyId: keyID(Key("admin-1"))}
}

// SASVectors builds the pairing file.
func SASVectors() SASFile {
	f := SASFile{Description: "Commit-then-reveal pairing (contracts 1.7). request, challenge and bundle are serialized JoinRequest, JoinChallenge and SignedJoinBundle, hex."}
	j := mustJoin(joinRequest("node-j"))
	ch := challenge("approver nonce")
	_, sas, _ := j.Reveal(ch)
	f.Pairings = append(f.Pairings, PairingVec{
		Request: Hex(j.Raw), Commitment: Hex(j.Commitment), ApproverNonce: Hex(ch.GetApproverNonce()),
		RootKeyID: Hex(ch.GetRootKeyId()), AdminKeyID: Hex(ch.GetAdminKeyId()), Challenge: Hex(marshal(ch)), SAS: sas,
	})
	second := challenge("a relay's nonce")
	if _, _, err := j.Reveal(second); err == nil {
		panic("vectors: second challenge accepted")
	}
	f.SecondChallenges = []SecondChalVec{{Request: Hex(j.Raw), First: Hex(marshal(ch)), Second: Hex(marshal(second))}}
	other := mustJoin(joinRequest("node-k"))
	f.Reveals = []RevealVec{
		{"the committed request", Hex(j.Commitment), Hex(j.Raw), true},
		{"another request (a relay's)", Hex(j.Commitment), Hex(other.Raw), false},
	}
	f.Bundles = bundleCases(j, ch)
	f.ApproverChecks = approverChecks()
	return f
}

func mustJoin(q *thalmeshv1.JoinRequest) *pairing.Join {
	j, err := pairing.JoinFor(q)
	if err != nil {
		panic(err)
	}
	return j
}

// bundleCases: a good bundle and every way a relay or a wrong approver
// could get one wrong.
func bundleCases(j *pairing.Join, ch *thalmeshv1.JoinChallenge) []BundleVec {
	evil := proto.Clone(j.Request).(*thalmeshv1.JoinRequest)
	evil.IdentityPublicKey = Key("evil").PublicKey().Bytes()
	cases := []struct {
		name string
		b    *thalmeshv1.SignedJoinBundle
	}{
		{"good", scopeBundle("root", "admin-1", "admin-1", j.Request, "node-a")},
		{"root differs from the challenge", scopeBundle("fake-root", "admin-1", "admin-1", j.Request, "node-a")},
		{"signed by another admin than the challenge names", scopeBundle("root", "admin-2", "admin-2", j.Request, "node-a")},
		{"node record by another admin than the signer", scopeBundle("root", "admin-1", "admin-2", j.Request, "node-a")},
		{"changed after signing", changed(scopeBundle("root", "admin-1", "admin-1", j.Request, "node-a"))},
		{"no hub records", scopeBundle("root", "admin-1", "admin-1", j.Request)},
		{"only some hub records", scopeBundle("root", "admin-1", "admin-1", j.Request, "node-a", "node-b-missing")},
		{"node record for another key", scopeBundle("root", "admin-1", "admin-1", evil, "node-a")},
	}
	var out []BundleVec
	for _, c := range cases {
		v := BundleVec{Name: c.name, Request: Hex(j.Raw), Challenge: Hex(marshal(ch)), Bundle: Hex(marshal(c.b)), NowUnixMs: Now}
		jj := mustJoin(j.Request)
		_, _, _ = jj.Reveal(ch)
		if joined, err := jj.Complete(c.b, Now); err == nil {
			v.Valid = true
			for _, h := range joined.Hubs {
				v.Hubs = append(v.Hubs, HubVec{NodeID: h.Record.GetNodeId(), HubLeafURLs: h.Record.GetHubLeafUrls()})
			}
		}
		out = append(out, v)
	}
	if !out[0].Valid {
		panic("vectors: the good bundle is refused")
	}
	for _, v := range out[1:] {
		if v.Valid {
			panic("vectors: bundle accepted: " + v.Name)
		}
	}
	return out
}

// changed appends an unsigned hub_urls entry to a signed bundle.
func changed(sb *thalmeshv1.SignedJoinBundle) *thalmeshv1.SignedJoinBundle {
	sb.Bundle = append(append([]byte(nil), sb.Bundle...), 0x22, 0x01, 'x')
	return sb
}

// scopeBundle builds a bundle enrolling q under the named root, with the
// node record signed by nodeAdmin and the bundle signed by bundleAdmin
// (both admins are enrolled), and the given hubs in the scope record (only
// node-a has a hub record).
func scopeBundle(rootName, bundleAdmin, nodeAdmin string, q *thalmeshv1.JoinRequest, hubs ...string) *thalmeshv1.SignedJoinBundle {
	root := Key(rootName)
	scope := sign(root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
		Scope: Scope, RootPublicKey: root.PublicKey().Bytes(), Hubs: hubs, Version: 1})
	recs := []*thalmeshv1.SignedRecord{scope, adminRecord(root, Key("admin-1")), adminRecord(root, Key("admin-2"))}
	if len(hubs) > 0 {
		recs = append(recs, sign(Key("admin-1"), thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-a", Now-900, "hub")))
	}
	nr, err := pairing.NodeRecord(Key(nodeAdmin), q, pairing.Grant{EnrolledAtUnixMs: Now - 10})
	if err != nil {
		panic(err)
	}
	sb, err := pairing.Bundle(Key(bundleAdmin), root.PublicKey(), nr, recs, "ca/scope.pem", nil)
	if err != nil {
		panic(err)
	}
	return sb
}
