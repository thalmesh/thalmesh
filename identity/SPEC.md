# Thalmesh identity, v1

The identity layer: signing keys, the scope roster, epoch keys, pairing,
revocation, and sealing and opening envelopes. The decided shapes are in
`docs/contracts.md` section 1; this file gives the exact rules the code
implements, so that a reviewer can check the code against them and other
languages can implement the same thing.

Go (`identity/`, packages `idkey`, `roster`, `epoch`, `pairing`, `seal`) is
the reference. C# (`identity/csharp`) and Swift (`identity/swift`)
implement what the node agent and the app need. All three are checked
against the vectors in `identity/testdata` (section 7). Wire types come from
thalmesh-messaging (`proto/thalmesh/v1/roster.proto`, `envelope.proto`,
`body.proto`), pinned as the submodule `external/thalmesh-messaging`.

Notation: `||` concatenates bytes, `0x00` is one zero byte, `u8`, `u32be`,
`i64be` are fixed-width integers, big-endian. Strings are UTF-8 (all
contexts are ASCII).

## 1. Keys

- **Signing keys** (scope root, admin keys, identity keys): ECDSA P-256 with
  SHA-256. Public keys are 65-byte SEC1 uncompressed points everywhere,
  including `AdminRecord.admin_public_key`.
- **Key ids**, 16 bytes:
  - signing keys: `SHA-256("thalmesh.v1.identity-key-id" || 0x00 || point)[0:16]`
  - epoch keys: `SHA-256("thalmesh.v1.epoch-key-id" || 0x00 || point)[0:16]`
  - written as 32 lowercase hex characters where text is needed.
- **Signatures**: over `context || 0x00 || message`, 64 bytes `r || s`.
  Signers emit low S (`s <= n/2`); verifiers accept both forms and reject
  r or s outside [1, n-1]. Every place that signs through a signer
  interface (records, bodies, bundles) checks the output is 64 bytes with r
  and s in range and normalises it to low S, because a platform key such as
  the Secure Enclave returns high S about half the time. Go signs
  deterministically (RFC 6979); C# and Swift sign with their platform's
  randomized ECDSA. Contexts in use:
  - `thalmesh.v1.RosterRecord`, message `u8(type) || record` (section 2);
  - `thalmesh.v1.SignedBody`, message the serialized Body (section 6);
  - `thalmesh.v1.JoinBundle`, message the serialized JoinBundle (section 5).
- **Key files** (contracts 1.2): PKCS#8 in PEM (`PRIVATE KEY`), mode 0600,
  written to a temporary file, synced (F_FULLFSYNC on macOS), renamed into
  place, and the directory synced. `keys/<scope>/identity.key`,
  `keys/<scope>/epoch/<epoch_key_id hex>.key` plus sidecars holding unix
  milliseconds: `<id>.created`, and `<id>.superseded` once the key's
  successor was published (file times are not reliable). A key file that
  cannot be read is reported and skipped; it does not stop listing,
  rotation or deletion of the others.
- Key material in memory (content keys, decrypted plaintext, HPKE
  intermediates) is cleared after use where the language allows it.

## 2. Roster

A scope's roster is a set of `SignedRecord`s (roster.proto) in the hubs'
ROSTER bucket. The bucket is storage only. `Load(root, records, now)` checks
every record against the scope root pinned in the reader's config and
returns the roster plus the list of rejected records with the rule each
broke. One bad record never hides a good one.

### 2.1 Rules, in the order Load applies them

Every record first passes **R1**: its type is one of SCOPE, ADMIN, NODE,
EPOCH_KEY, REVOCATION, LEASE, SCHEDULER_CLAIM; its signature algorithm is
ECDSA_P256_SHA256 with a 16-byte key id; the record parses; and its `scope`
is the root's scope. A signature check below means: the signature's key id
equals the named key's id, and the signature verifies under that key with
context `thalmesh.v1.RosterRecord` over `u8(type) || record`.

Scope records:
- **S1** signed by the root.
- **S2** `root_public_key` equals the pinned root key.
- **S3** every entry of `hubs` is a valid node id.
- **S4** the highest version wins; lower versions are listed as S4. Two
  different records (by bytes) with the same highest version are both
  rejected (S4) and the next lower version is tried. Byte-identical copies
  count once.

Admin records:
- **A1** signed by the root.
- **A2** `admin_public_key` is a valid point and `key_id` is its key id,
  and it is not the root's own key (the root cannot also be an admin, which
  would let it sign node records); a non-empty `nats_user` is a user nkey.
  Of several records for one admin key the same one is kept everywhere: the
  later `issued_at` (so the root changes an admin's record by issuing a
  newer one), then more of `label` and `nats_user` set, then the smaller
  bytes; the others are listed under A2. Two admin keys with the same
  `nats_user` are both refused (A2); an admin with a counting root
  revocation (root-signed, passing V2-V4) does not count here, so a new admin
  may reuse a root-revoked admin's NATS user.
- **A3** (after revocations) its key is not revoked.

Revocation records:
- **V1** signed by the root, or by an admin key that passed A1 and A2, and
  counts only under these rules (contracts 1.4, decided):
  1. root revocations always count (the root itself cannot be revoked, V3);
  2. a revocation of an admin key counts iff its signer is a root-signed
     admin that the root has not revoked; so admins revoking each other are
     both out, in any order, and when the root revokes an admin, that
     admin's revocations of other admins stop counting (the recovery path:
     "admin-2 revokes admin-1, the root revokes admin-2" brings admin-1
     back);
  3. every other revocation counts iff its signer is the root or an admin
     revoked neither by 1 nor by 2.
  No signed times take part. A revocation that does not count is listed as
  V1.
- **V2** `key_id` is 16 bytes.
- **V3** `key_id` is not the root's: the root cannot be revoked (a new root
  is a new scope).
- **V4** a non-empty `node_id` matches `[a-z0-9][a-z0-9-]{0,31}`, a non-empty
  `nats_user` matches `^U[A-Z2-7]{55}$` and a non-empty `mailbox` matches
  `^[a-z0-9]{12,40}$` (no wildcards).
- V2 to V4 read the record alone, and V1 only who signed it: no node record
  decides whether a revocation counts. `node_id`, `nats_user` and `mailbox`
  are what the signer says, compared with nothing. A reader may show them,
  and an approver refuses a new device with a `nats_user` or `mailbox` that
  any valid revocation names (section 5), but nobody drops a user or mail
  because of them.
- When several valid revocations name the same key, the roster shows one,
  chosen the same way everywhere: a root-signed one first, then the one with
  more of `node_id`, `nats_user` and `mailbox` set, then the smaller record
  bytes.

Node records:
- **N1** signed by a valid admin (A1-A3), never by the root. Revoking an
  admin therefore
  invalidates every node record it signed; the revoke tool re-signs the
  survivors with another admin.
- **N2** fields: `node_id` matches `[a-z0-9][a-z0-9-]{0,31}`; the identity
  key is a valid point and `key_id` is its key id; every role matches
  `[a-z0-9][a-z0-9-]{0,31}`; kind NODE or APP needs a mailbox
  `^[a-z0-9]{12,40}$` and a NATS user `^U[A-Z2-7]{55}$`; kind ADMIN has no
  mailbox and an optional NATS user; kind UNSPECIFIED is refused. A
  `peer_nats_user` (contracts 3.3) is empty, or a NATS user nkey on a node
  whose roles include `hub` and not equal to its own `nats_user`.
- **N3** its identity key is not revoked. A revoked key never comes back,
  also not under another node id.
- **N4** conflicts: for one node id the record with the latest
  `enrolled_at` wins (a re-enrolment) and older ones are N4; two different
  records with the same latest `enrolled_at` are all N4. Then, among the
  winners, any key id, mailbox or NATS user claimed by two node ids takes
  out every node claiming it (N4); NATS users and peer users share one
  namespace, and a valid admin's NATS user is taken too (a node claiming it
  is rejected, the admin stays). Node mailboxes, the hex key ids of every
  root-signed admin (revoked or not) and the node ids of hubs with a peer
  user are one inbox namespace, since each names an `_INBOX_<x>.>` prefix:
  a node whose mailbox equals another node's mailbox, an admin key id or a
  peer hub's node id, and a peer hub whose node id equals an admin key id,
  is out (the admin stays); a hub's own mailbox may equal its node id.

Epoch key records:
- **E1** the node is valid (passed N1-N4) and the record is signed by its
  identity key.
- **E2** `public_key` is a valid P-256 point and `epoch_key_id` is its
  epoch key id.
- **E3** `created_at` is positive and not later than `now + 2 minutes`.
- A node's current epoch key is the valid one with the latest
  `created_at`; on a tie, the greater `epoch_key_id` (bytewise).

Scheduler claims (which role a host takes task orders from):
- **C1** signed by a valid admin (A1-A3), never by the root. Revoking an
  admin therefore invalidates its claims, as if they had never been written:
  a lower claim by a valid admin counts again, and without one the host has no
  claim. Whoever revokes an admin checks what its claims said and claims those
  hosts again where needed.
- **C2** `host_node_id` is a node id, `scheduler_role` is empty or a role
  token, and `epoch` is at least 1.
- **C3** the host is a valid node (passed N1-N4).
- **C4** for one host the highest epoch wins and lower ones are C4. Claims at
  the highest epoch that name the same role are one claim, whoever signed
  them and whatever their `issued_at`. When they name different roles, all of
  them are C4 and the host is in **conflict**: it follows nobody until a
  higher epoch. A conflict never falls back to a lower epoch, which could
  bring back a scheduler that was replaced. Signed times take no part. The
  epoch has no upper limit: an admin that wrote one that cannot be exceeded
  has to be revoked.

Lease records are not part of Load. `VerifyLease(record)` accepts one when
its scope is the roster's, its holder is a valid node, it is signed by that
node's identity key, and that node's `roles_allowed` contains the role.

`LeaseSigner` (Go `roster.LeaseSigner`, C# `Roster.LeaseSigner`) is the only
signing a node agent offers others (contracts 3.3, `local.v1.ctl.lease.sign`):
it signs only LEASE records, only for its own scope and node id as holder,
only for a role its valid NodeRecord allows and an epoch of at least 1,
sets `renewed_at_unix_ms` from its own clock but strictly above the last one
it signed for the role (`max(now, last + 1)`, so a clock stepping back does
not make a renewal look stale; a clock at or below 0 is refused; a sign
that would put it more than 2 minutes ahead of its clock is refused, since
the hubs would refuse it; `last` is kept in memory only), and checks its
output with `VerifyLease`.

### 2.2 Queries

`Node(id)`, `ByKeyID(key_id)` (valid, unrevoked nodes only: receiver rule
4), `Nodes()`, `CurrentEpochKey(node)`, `Hubs()` (the scope record's hubs
that are valid nodes, in its order), `HoldersAllowed(role)`,
`IsAdmin(key_id)`, `IsRevoked(key_id)`, `Claim(node)` and `Claims()` (the
scheduler claim of a host: role, epoch, conflict), and `Revocations()` (one
record per revoked key, with what its signer says about the node, V4) and
`RevocationNames(nats_user, mailbox)` (whether any valid revocation names one
of them).

## 3. Epoch keys

- Generated fresh from the CSPRNG at each rotation, never derived from a
  long-lived secret.
- Rotation (contracts 1.3) is due when there is no key or the newest is at
  least 24 h old (nodes) or 6 h old (the app). Order: generate, write the
  key file (synced), publish the signed EpochKeyRecord, only then treat it
  as current. Every rotation call publishes the newest key's record again
  (an idempotent put), so a key whose first publish failed is not left
  unknown to senders.
- **Deletion:** a key is deleted 8 days after it was superseded:
  `now >= superseded_at + 8 d` (saturating: a sum that would overflow is
  never due), where `superseded_at` is set (and stored)
  when a newer key's publish succeeds; every older key without one is
  stamped then. A key whose successor was never published is not deleted,
  nor is the newest key, so a device that was off for days still opens
  what was sealed to its last key.
- Receivers find their key by the `epoch_key_id` a wrap names, never by
  trying keys.
- Senders wrap to the destination's current epoch key (2.1). They log a
  warning when it is older than 7 days and still send; the app warns about
  its own newest key after 3 days.

## 4. Revocation

A RevocationRecord, signed by the root or a valid admin (V1), revokes one
key id for good. Its effects through the rules above: the node's records fail N3, its
epoch keys fail E1, `ByKeyID` no longer finds it (receivers drop its
envelopes, rule 4), and senders find no current epoch key for it. A revoked
admin key fails A3 and everything it signed fails N1. NATS (contracts,
change C1): hubs serve static nkey users rendered from the valid node
records, so a revocation removes the user at the next config render. Which
mail a hub drops follows from the revoked key and the node records that
carry it, never from what the revocation names (contracts 3.3).

## 5. Pairing (contracts 1.7)

`R` is a serialized JoinRequest exactly as transferred; it is never
re-encoded.

1. Device: `C = SHA-256("thalmesh.v1.join-commit" || 0x00 || R)`, shown
   alone.
2. Approver: stores C (a second begin for the same C is refused) and
   answers a JoinChallenge: a fresh 16-byte `approver_nonce`, the scope's
   `root_key_id` and its own `admin_key_id`.
3. Device: answers exactly one challenge per R. It keeps the first
   challenge with its pending state and refuses any other for the same R,
   after a restart too (the same challenge again is fine). It reveals R and
   shows the SAS.
4. Approver: refuses R unless it opens C, then shows the SAS.
5. Both: `SAS = u32be(SHA-256("thalmesh.v1.SAS" || 0x00 || R ||
   approver_nonce || root_key_id || admin_key_id)[0:4]) mod 10^6`, six
   digits, zero-padded, each over the challenge it sent or received. The
   human confirms a match; nothing is signed otherwise.
6. Approver: refuses a request for another scope; a node id that is
   already enrolled unless re-enrolment is asked for (and then with a new
   key); an identity key, mailbox or NATS user that another node holds
   (as its NATS user or its peer user), an admin holds, or a revocation
   names; and a mailbox or node id in the inbox namespace of another node
   or an admin (N4: another node's mailbox, a peer hub's node id, an admin
   key id; the node id counts because the joiner may become a hub) (two nodes sharing a claim are both rejected by
   N4, so a copied claim would evict the node holding it). A re-enrolment
   revokes the old identity key (with its NATS user and mailbox) in the
   same operation. It signs the NodeRecord (roles and hub URLs from its
   flags) and hands over a **SignedJoinBundle**: the serialized JoinBundle
   (scope record, node record, root key, the admin records, the hub node
   records) and its signature with the challenge's admin key, context
   `thalmesh.v1.JoinBundle`.
7. Device: refuses the bundle unless the signature verifies under the
   AdminRecord in the bundle whose key id is the challenge's
   `admin_key_id`; the root key's id is the challenge's `root_key_id`; Load
   over the bundle's records under that root has a scope record and that
   admin is valid; the node record of its node id is valid, signed by that
   same admin, and carries exactly its scope, node id, kind, identity key,
   NATS user and mailbox; and every hub the scope record names is a valid
   signed hub record. Hub URLs come only from those records; `hub_urls` is
   never used.
- Pending state on both sides expires 15 minutes after it was created.

Why it holds: the relay has to fix C before it sees the challenge, and the
challenge before it sees R, and the device answers one challenge per R, so
the relay can neither find a request of its own with the same code nor try
roots of its own (one try matches with probability 10^-6). The approver
signs the whole bundle, so nothing in it can be swapped, added or rolled
back on the way, also not with a revoked admin key.

## 6. Seal and open (contracts 1.6)

**Header AAD:** `"thalmesh.v1.Header" || 0x00 || u32be(schema_major) ||
u8(len(scope)) || scope || envelope_id (16 bytes) || u8(size_bucket) ||
u8(once) || i64be(expires_at_unix_ms)`.

The bucket must be a known one (1-4), so `u8(size_bucket)` cannot alias.

**Header expiry:** `Body.expires_at_unix_ms` rounded up to a whole minute;
0 stays 0. A negative expiry, or one above `2^63 - 1 - 59999` (where the
rounding would overflow), has no header form.

**Sender rules.** The public Seal derives the header from the Body
(schema 1, scope, envelope_id, once, header expiry) and refuses a Body
whose envelope_id is not 16 bytes, whose scope is not a scope token, whose
`sent_at` is not set, or whose expiry is not 0 and not between `sent_at`
and `sent_at + 7 days` (or has no header form). It draws fresh randoms for
every envelope and clears them; the seal with randoms as inputs is internal
to each library (resealing with the same randoms would reuse the AES-GCM
nonce) and used only by tests and the vector generator.

A recipient's `epoch_key_id` must be the epoch key id of its public key.

**Seal**, with all randoms as inputs (content key K: 32 bytes, nonce: 12
bytes, one ephemeral P-256 scalar per recipient):
1. Sign the serialized Body with the sender's identity key, context
   `thalmesh.v1.SignedBody`; check and normalise the signature (section 1).
2. Serialize `SignedBody{body, signature{ECDSA_P256_SHA256, key_id,
   value}}` with fields in order, then pad to **exactly** the smallest
   bucket (1024, 4096, 16384, 65536) that can be reached. With L the
   unpadded length and g = bucket - L: g = 0 needs no padding; otherwise
   append field 3 (`padding`): tag byte `0x1a`, `varint(n)` and `n` zero
   bytes with `n >= 1` (an empty field is not serialized), which costs
   `1 + len(varint(n)) + n`. Gaps no `n` hits (1, 2, 130, and wherever the
   varint grows) take the next bucket. Nothing fits above 64 KiB: refused.
3. Set `size_bucket` in the header; compute the header AAD.
4. `ciphertext = AES-256-GCM(K, nonce, padded, AAD)`.
5. Per recipient: HPKE base mode (RFC 9180), DHKEM(P-256, HKDF-SHA256),
   HKDF-SHA256, AES-256-GCM, with the given ephemeral key;
   `info = "thalmesh.v1.wrap" || 0x00 || scope || 0x00 || epoch_key_id`;
   `wrapped_key = Seal(aad = header AAD, pt = K)` (sequence 0); `enc` is
   the ephemeral public key. Go and CryptoKit do not let the caller pick the
   ephemeral key, so the sender side of HPKE is written out in each
   language (about 60 lines); the receiver side uses the platform's HPKE
   where one exists (Go, CryptoKit).

**Open** runs receiver rules 1 and 3-6 of envelope.proto and reports the
rule broken:
1. `schema_major` is 1. (Rule 2: the header's scope is the roster's.)
3. Before any crypto: suite 1, a known size bucket, a scope token and a
   16-byte envelope_id, a 12-byte nonce. Then a wrap whose `epoch_key_id`
   names a key we hold; the wrap and the ciphertext open (the header AAD
   binds every header field); the plaintext is exactly the bucket size; it
   parses as a SignedBody.
4. Signature algorithm 1; its key id is a valid, unrevoked node
   (`ByKeyID`); the signature verifies.
5. The Body parses and `Body.node` is that node's id.
6. `Body.envelope_id`, `scope` and `once` equal the header's, and the
   header expiry is the body's rounded up; a body expiry with no header
   form is a mismatch. Checking `Body.destination`
   against the subject is the caller's, as are rules 2 (subject) and 7-10.

## 7. Vectors

`identity/testdata/*/*.json`, written by `go run ./cmd/vectorgen` from fixed
keys and randoms; `internal/vectors` keeps them equal to what the Go code
produces. All byte strings are lowercase hex.

- `keys/keys.json`: signing and epoch keys with their ids; signature
  checks (low S, high S, wrong context, message and key).
- `roster/roster.json`: Load cases, each a list of serialized
  SignedRecords and the expected verdict: rejected records with their rule,
  scope version, admins, nodes, hubs, revoked key ids, current epoch keys,
  scheduler claims, and lease checks. Each bad record is built to break one named rule, and
  the generator checks that it does.
- `sas/sas.json`: commitment and SAS of a fixed request and challenge; a
  reveal that does and one that does not open the commitment; a second
  challenge for the same request (refused); signed bundles (good; root
  differs from the challenge; signed by another admin; node record by
  another admin; changed after signing; no or only some hub records; node
  record for another key) with the verdict and, for the good one, the hubs.
- `hubca/hubca.json`: certificates for the hub CA check of pairing step 6 and
  whether each is accepted. All readers want a version 3 certificate in strict DER
  (shortest lengths and integers, single-byte tags, nothing after it), with a
  serial that is not negative, the same signature algorithm inside and
  outside, no extension twice, no critical key identifier or authority
  information access, and basicConstraints with cA TRUE. An EC key is an
  uncompressed point on a named curve (P-224, P-256, P-384 or P-521; never
  parameters written out), an RSA key has NULL parameters, an Ed25519 key
  none. The signatures are fillers.
  Accepted risk: Go's parser also refuses an EC point off its curve and some
  contents of names, dates and other extensions (a name constraint with a
  trailing dot, a policy listed twice, `@` or `_` in a PrintableString, an
  OID part of 2^31 or more). C# and Swift do not check these, so they can
  sign or accept such a CA, and a Go device then refuses the bundle.
- `seal/seal.json`: seal cases for every bucket and the unreachable gaps
  (inputs, randoms, the body signature, the header AAD and the exact
  envelope bytes); refusals (sender rules, too large, the 64K varint hole);
  and open cases (an envelope, the receiver's epoch key, roster records,
  and the result or rule), among them tampered ciphertext, wrap and enc, an
  enc that is not a point, a short nonce, an unknown bucket, suite and
  signature algorithm, a wrong plaintext length, a high-S signature (valid)
  and an expiry that overflows the rounding.
