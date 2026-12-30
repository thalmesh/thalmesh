package main

import (
	"crypto/sha256"
	"fmt"
	"slices"
	"strings"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// contentID names a record by its content, name@<SHA-256 of the record>. The
// operator decides on what an earlier run showed, and the admin being revoked
// may sign another record for the same node or key in between (another key,
// more roles, another node's mailbox): that one must not be signed by an
// honest signer on an answer given for the first. So there is also no flag
// that keeps everything. The hash is not shortened: that admin chooses both
// records, so it could search for two that share a short one.
func contentID(name string, record proto.Message) (string, error) {
	b, err := proto.MarshalOptions{Deterministic: true}.Marshal(record)
	if err != nil {
		return "", err
	}
	return fmt.Sprintf("%s@%x", name, sha256.Sum256(b)), nil
}

// contentName is the node or key id of a contentID.
func contentName(id string) string {
	name, _, _ := strings.Cut(id, "@")
	return name
}

// nodesByContent indexes node records by contentID, sorted.
func nodesByContent(nodes []*thalmeshv1.SignedRecord) ([]string, map[string]*thalmeshv1.NodeRecord, error) {
	byID := map[string]*thalmeshv1.NodeRecord{}
	for _, sr := range nodes {
		var n thalmeshv1.NodeRecord
		if proto.Unmarshal(sr.GetRecord(), &n) != nil {
			continue
		}
		id, err := contentID(n.GetNodeId(), &n)
		if err != nil {
			return nil, nil, err
		}
		byID[id] = &n
	}
	return sortedIDs(byID), byID, nil
}

// revocationsByContent indexes revocations by contentID, sorted. One key may
// have several with different content, and each is a decision of its own.
func revocationsByContent(revs []*thalmeshv1.RevocationRecord) ([]string, map[string]*thalmeshv1.RevocationRecord, error) {
	byID := map[string]*thalmeshv1.RevocationRecord{}
	for _, rv := range revs {
		id, err := contentID(fmt.Sprintf("%x", rv.GetKeyId()), rv)
		if err != nil {
			return nil, nil, err
		}
		byID[id] = rv
	}
	return sortedIDs(byID), byID, nil
}

// onlyKnownFields refuses to keep a record with fields that this version of
// the tool cannot show: an honest signer must not sign what nobody saw.
func onlyKnownFields(flag, id string, record proto.Message) error {
	if len(record.ProtoReflect().GetUnknown()) > 0 {
		return fmt.Errorf("--%s %s: the record has fields that this version of thalmesh-id does not know and cannot show; use a newer version, or drop it", flag, id)
	}
	return nil
}

func sortedIDs[T any](byID map[string]T) []string {
	var ids []string
	for id := range byID {
		ids = append(ids, id)
	}
	slices.Sort(ids)
	return ids
}

// describeNodes says what keeping each record would sign.
func describeNodes(ids []string, byID map[string]*thalmeshv1.NodeRecord) string {
	s := ""
	for _, id := range ids {
		n := byID[id]
		s += fmt.Sprintf("  %s: %s, key %x, roles %q, mailbox %q, NATS user %q, enrolled %s", id,
			strings.ToLower(strings.TrimPrefix(n.GetKind().String(), "DEVICE_KIND_")), n.GetKeyId(), n.GetRolesAllowed(),
			n.GetMailbox(), n.GetNatsUser(), showTime(n.GetEnrolledAtUnixMs()))
		if len(n.GetHubLeafUrls())+len(n.GetAppWebsocketUrls()) > 0 || n.GetPeerNatsUser() != "" {
			s += fmt.Sprintf(", leaf URLs %q, client URLs %q, peer NATS user %q",
				n.GetHubLeafUrls(), n.GetAppWebsocketUrls(), n.GetPeerNatsUser())
		}
		s += "\n"
	}
	return s
}

// describeRevocations says what keeping each revocation would sign. The node
// it names is the revoked admin's word; owners says which nodes' records
// carry the key it revokes.
func describeRevocations(ids []string, byID map[string]*thalmeshv1.RevocationRecord, owners map[idkey.KeyID][]string) string {
	s := ""
	for _, id := range ids {
		rv := byID[id]
		s += fmt.Sprintf("  %s: node %q, mailbox %q, NATS user %q, %s, revoked %s",
			id, rv.GetNodeId(), rv.GetMailbox(), rv.GetNatsUser(),
			strings.ToLower(strings.TrimPrefix(rv.GetReason().String(), "REVOCATION_REASON_")), showTime(rv.GetRevokedAtUnixMs()))
		id, _ := idkey.KeyIDFromBytes(rv.GetKeyId())
		if nodes := owners[id]; len(nodes) > 0 {
			s += fmt.Sprintf("; the key is in node records of %q", nodes)
			if name := rv.GetNodeId(); name != "" && (len(nodes) > 1 || nodes[0] != name) {
				s += " (CHECK: the revocation hits this key, whatever node it names)"
			}
		}
		s += "\n"
	}
	return s
}

// keyOwners maps each key id to the nodes whose stored records carry it,
// sorted, whoever signed them and whether or not they count.
func keyOwners(records []*thalmeshv1.SignedRecord) map[idkey.KeyID][]string {
	out := map[idkey.KeyID][]string{}
	for _, sr := range records {
		var n thalmeshv1.NodeRecord
		if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_NODE || proto.Unmarshal(sr.GetRecord(), &n) != nil {
			continue
		}
		if id, ok := idkey.KeyIDFromBytes(n.GetKeyId()); ok && !slices.Contains(out[id], n.GetNodeId()) {
			out[id] = append(out[id], n.GetNodeId())
			slices.Sort(out[id])
		}
	}
	return out
}

func showTime(ms int64) string { return time.UnixMilli(ms).UTC().Format(time.RFC3339) }
