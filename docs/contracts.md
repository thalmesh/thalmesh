# Thalmesh contracts

The interfaces between the Thalmesh components of the first build wave: identity (step 3), node agent (step 4), hub (step 5), the Go host client bus (step 6) and the app client (step 9). This file is the source of truth for these interfaces; change it by pull request. Wire types live in [thalmesh-messaging](https://github.com/thalmesh/thalmesh-messaging).

Rules for this document:
- **Decided** points are the contract. Build to them. If one does not work for you, raise it, naming the point; do not build a parallel shape.
- **OPEN** marks what is not settled. Stub it behind an interface and go on.
- **CHANGE** marks where this contract departs from the original design; all of them are confirmed (section 8).
- Wire types live in thalmesh-messaging. New shared protos go there as additive PRs (owners named below); never copy protos into another repo.

## 0. Ownership at a glance

| Piece | Owner | Lives in |
|---|---|---|
| Key formats, key ids, seal/open, signatures, SAS, roster records and their verification, test vectors | step 3 | thalmesh/thalmesh `identity/` (Go reference, C#, Swift); roster protos in thalmesh-messaging `proto/thalmesh/v1/roster.proto` |
| LOCAL subjects beyond `local.v1.out/in`, local request/reply protos, node server config, OUTBOX/INBOX/LANES buckets | step 4 | thalmesh/thalmesh `agent/`; protos in thalmesh-messaging `proto/thalmesh/local/v1/local.proto` plus `subjects.yaml` entries |
| MAIL stream, consumers, hub KV buckets, hub server config generator, lease; hub service in C# native AOT | step 5 | thalmesh/thalmesh `hub/` |
| Go `Bus` interface and its NATS implementation on LOCAL, transport switch | step 6 | the Go host client's repo |
| App as a node of its own: WebSocket to hubs, mailbox pull, CryptoKit seal/open via step 3's Swift library | step 9 | the app's repo |

PRs into thalmesh-messaging: `roster.proto` (shapes from section 1), `local.proto` and the `subjects.yaml` entries (sections 2-3) are added there by the messaging maintainers, small and additive, and merged first, because everything else depends on them. Until they land, steps 3 and 4 stub these types locally behind their own interfaces in exactly these shapes.

## 1. Identity (step 3)

### 1.1 Names and tokens
- **Node id:** `[a-z0-9][a-z0-9-]{0,31}`, chosen at join, unique within a scope. It is `Body.node`. Test data: `node-a`, `node-b`, `app-1`.
- **Mailbox id:** `^[a-z0-9]{12,40}$`, random per (node, scope), 20 chars base32-lowercase from a CSPRNG. Never derived from the node id.
- **Role:** `[a-z0-9][a-z0-9-]{0,31}` (`hub`, `assistant`, ...). Never hard-coded in library code; roles come from the roster.
- **Lane:** `[a-z0-9][a-z0-9-]{0,31}`. The agent treats it as opaque.
- **Device kind** in the roster: NODE (a Mac or server running the agent), APP (a phone or the desktop app), ADMIN (an approver terminal key with no mailbox).

### 1.2 Keys
- **Everything is per (node, scope).** A node in two scopes has two identity keys, two mailbox ids, two NATS nkeys and two epoch key series. Scopes stay unlinkable, and each scope keeps its own roster.
- **Scope root key:** ECDSA P-256. Created by `thalmesh-id scope init`, kept offline next to the NATS operator key. Its public key is pinned in every node's and app's config as the trust anchor of that scope.
- **Identity key:** ECDSA P-256, long-term, per (node, scope). It signs Bodies and the node's own epoch key records. The phone keeps it in the Secure Enclave.
- **Epoch key:** a P-256 KEM key pair, **generated fresh from a CSPRNG at each rotation and never derived** from a long-lived secret, because derivation would undo the forward secrecy.
- **NATS user nkey:** an ed25519 nkey (`U...`), per (node, scope). It is the node's user on that scope's hubs and the credential of its leaf link.
- **Key ids**, 16 bytes each:
  - `key_id = SHA-256("thalmesh.v1.identity-key-id" || 0x00 || SEC1 uncompressed point)[0:16]`
  - `epoch_key_id = SHA-256("thalmesh.v1.epoch-key-id" || 0x00 || SEC1 uncompressed point)[0:16]`
  - Hex, lowercase, wherever an id is a KV key or a subject token.
- **Key storage on Macs:** plain files, 0600, under the agent's state dir. No Keychain, because the Keychain prompts.
  - `keys/<scope>/identity.key`
  - `keys/<scope>/nats.nk`
  - `keys/<scope>/epoch/<epoch_key_id hex>.key`
  - The PEM/PKCS#8 encoding is step 3's choice.

### 1.3 Epoch rotation (forward secrecy)
- **Nodes rotate once per day:** at agent start when the newest key is over 24 h old, and then every 24 h.
- **The app rotates** on each app start and background refresh, at most once per 6 h.
- **Rotation order:**
  1. generate the key;
  2. write the private part to disk (fsync);
  3. publish the signed EpochKeyRecord to the scope's ROSTER;
  4. only then use it.
- **Senders** wrap to the newest valid EpochKeyRecord of the destination node.
  - Valid means: the signature verifies under the node's enrolled, unrevoked identity key, and `created_at` is not in the future beyond the 2 min skew.
  - v1 wraps to exactly one key. The format allows more (rollover), but nobody sends more in wave 1.
- **Deletion:** a receiver deletes an epoch private key 8 days after its *successor* was published (`superseded_at + 8 d`), not 8 days after its creation. A phone left closed for days therefore still opens what was sealed to its last key.
- **Stale warning:** the app warns when its newest key is older than 3 days. A sender logs a warning when a destination's newest key is older than 7 days, and still sends.

### 1.4 Roster records (thalmesh-messaging `proto/thalmesh/v1/roster.proto`, step 3 writes it)
Every record travels as
`SignedRecord { RecordType type; bytes record; Signature signature; }`,
using the existing `Signature` message. The signature input is `"thalmesh.v1.RosterRecord" || 0x00 || u8(type) || record`, which can never pass for a Body signature (Body uses `"thalmesh.v1.SignedBody"`).

| Record | Fields (minimum) | Signed by |
|---|---|---|
| ScopeRecord | scope, root public key, ordered `hubs` (node ids), version, issued_at | scope root |
| AdminRecord | scope, admin key (P-256 SPKI), key_id, label (free text, generic), issued_at | scope root |
| NodeRecord | scope, node id, device kind, identity public key, key_id, mailbox id, nats nkey public, roles allowed (list), hub leaf URLs (hubs only: list), app WebSocket URLs (hubs only), enrolled_at | an admin |
| EpochKeyRecord | scope, node id, epoch_key_id, public key (SEC1 uncompressed, 65 bytes), created_at | that node's identity key |
| RevocationRecord | scope, revoked key_id (identity or admin), node id, reason (enum), revoked_at | an admin, or the scope root |
| SchedulerClaim | scope, host node id, scheduler role (empty: none), epoch, issued_at | an admin |

Verification, the same in all three languages, with shared vectors in `identity/testdata/roster/*.json`:
- A ScopeRecord must verify under the pinned root. The highest `version` wins.
- An AdminRecord is valid if signed by the root and not revoked.
- A NodeRecord is valid if signed by a valid admin and neither its key nor its signer is revoked.
- An EpochKeyRecord is valid if signed by the identity key of a valid NodeRecord of the same node and scope.
- A SchedulerClaim says which one role a host takes task orders from. It is valid if signed by a valid admin for a valid node. The highest epoch per host wins; valid claims at that epoch that name different roles conflict, and the host then follows nobody until a higher epoch (never a lower one). Claims of a revoked admin count for nothing, so a lower claim by a valid admin counts again. The exact rules are C1-C4 in `identity/SPEC.md`. `roster claim` writes one at the epoch above the host's highest, after a pull from every hub as below.
- **Revoking an admin invalidates everything it signed.** The revoke tool re-signs the surviving NodeRecords with another admin in the same operation. Timestamps are self-asserted, so "signed before the revocation" counts for nothing.
- **Which revocations count:**
  - A revocation signed by the root always counts.
  - A revocation of an **admin** key counts when its signer is a root-signed admin that **the root** has not revoked (SPEC 2.1 V1, lead decision 2026-12-26). Admin revocations among admins do not undo each other: two admins revoking each other both stay revoked, whatever the order. When the root revokes an admin, every admin revocation that admin signed stops counting, so a compromised admin keeps no power and its revocations of honest admins are undone; to keep an admin out, the root revokes it itself.
  - Any other revocation counts only when its signer is valid: the root, or a root-signed admin revoked neither by the root nor by a counting admin revocation (the two rules above). A node revocation signed by a since-revoked admin is ignored, like everything else that admin signed; the revoke tool re-issues it with a valid signer before it writes the admin's revocation. An admin-key revocation signed by an admin the root now revokes also stops counting (rule 2); the tool cannot tell retiring an honest admin from recovering from a compromised one, so it lists those revocations and refuses until the operator says for each whether the root re-issues it (keep) or lets it lapse (drop), and writes the re-issued ones first. With the root as signer the tool accepts any root-signed admin as the target, revoked or not, and checks the re-signing admin against the roster with the new revocation applied. The tool plans only over a roster pulled from **every** hub of the ScopeRecord just before planning (union of verified records via `roster.get`; after the pull it re-evaluates and also pulls any hub a newer ScopeRecord lists, until no new hub appears; only `wss://` URLs, verified against the scope's pinned hub CA, never the system trust store; bounded like the agent's refresh: 2048 chunks or 10 minutes per hub); if a hub cannot be reached it refuses unless the operator passes an explicit offline flag, which it repeats as a warning, because records it does not see (another admin's revocations, the target's node revocations) would lapse unseen. The same keep/drop decision covers the revoked admin's node revocations (a compromised admin's revocations of honest nodes must not become permanent under an honest signer) and its NodeRecords: the tool lists every node it enrolled and re-signs only those the operator keeps (a compromised admin's rogue enrolments must not be laundered by an honest signer); there is no default. It also covers the scheduler claims the revoked admin signed, for every host whose claim would change without them: the tool says what the host has now and what it would have (perhaps an older scheduler of another admin), and a kept claim is re-signed with the same role and epoch. **Everything is kept or dropped by its content**, as the tool lists it, and there is no flag that keeps all: the admin being revoked may sign another record for the same node, key or host after the operator saw the list, and nothing is ever kept that was not shown. A record with fields the tool does not know cannot be kept. The `--drop-all...` flags drop whatever is not kept. A claim is `host=role@epoch`; a node record or a revocation is the node id or the revoked key id, `@`, and the SHA-256 of the record as the tool encodes it. For a revocation this covers the node, `nats_user` and `mailbox` it names; the tool also shows which node records carry the revoked key. Several revocations of one key are several decisions, and a kept one must count by itself (V1-V4) or the run refuses. A conflict cannot be kept, nor a claim at an epoch that honest use never reaches (2^32 and up): an admin that claims there uses the epochs up, and `roster claim` follows it only with an explicit flag. Whether a revocation is already counted is decided by evaluation (a counting root revocation), never by a storage key prefix. `roster add-admin` sets `issued_at` from the clock and takes the admin's `nats_user`, and evaluates the roster with the new record before writing it (refuse when any admin, hub or node would drop out, e.g. a nats_user already held). The tool lists a node as the revoked admin's enrolment only when that admin signed the node's current winning record, and refuses a kept node whose key would differ from its valid key before the plan. Before writing anything the tool evaluates the roster with the whole plan applied and compares it with the roster before: any admin or node that would become valid, and was not, is listed and the run refuses unless the operator names it explicitly (`--allow-revive <id>`); a kept target that is already root-revoked is reported, not silently skipped. `approve finish` likewise evaluates the roster with the new records and refuses unless the new node is valid and no other node or admin drops out.
  - This evaluates in one pass (root revocations, then admin revocations, then the rest), so every hub and reader gets the same result whatever the arrival order. Signed times count for nothing (a compromised admin can backdate).
- **A RevocationRecord's `node_id`, `nats_user` and `mailbox`** are empty or match the token patterns, so never a wildcard. They are what the signer says, compared with no NodeRecord: whether a revocation counts depends on the record and its signer alone. Hubs drop users and mail by the revoked key (3.3), never because of these fields.
- The root key cannot be revoked by a RevocationRecord (it is refused). Replacing a root is a new scope.
- NodeRecords are signed by an admin only; the root signs ScopeRecords, AdminRecords and revocations. roster.proto's comment that says "or the root" for NodeRecords is corrected.
- **Revocation is permanent.** A revoked key_id never comes back, even when a NodeRecord re-enrols the same node id with a new key.
  - Versions before c339c40 (30 Dec 2026) did not hold this. They compared the fields that a revocation names with the NodeRecords that carry the key, so any valid or once valid admin could undo a revocation, the root's included, by signing a NodeRecord of that key with other values. It was found in our own review of #16 and fixed in #23. Update every hub, agent and app; a revocation that was ignored because of such a difference counts after the update.
- **What one hostile admin can do until the root revokes it.** An admin key is trusted for the whole scope. Whoever holds one, or steals one, can do this with well-formed records:
  - **Nodes:** enrol nodes of its own with any role; replace the record of an existing node id, with another key, or with the same key and other roles, mailbox or NATS user; or put a node out by a conflict (N4).
  - **Revocations:** revoke any node key and any other admin, and with an admin every node, claim and **node** revocation it signed. A key that only such an admin revoked then counts again when a valid admin enrols it. Revocations of **admins** keep counting until the root revokes their signer (rule above). What the root revoked stays revoked.
  - **Claims:** end or replace the scheduler of any host: by a higher epoch, by another role at the same epoch (a conflict, the host follows nobody), or by putting the host or the claim's signer out. It can also leave the claim alone and take over the lease of the role that the claim names. So a host shows its owner when the role it follows changes, **and when the node or the key that holds that role changes**.
  - **Leases:** void a lease by putting its holder out, or by enrolling it again with another key or without the role. The next node allowed the role can take over at once, also one of its own.
  - **Mail:** make hubs and senders drop mail that waits for a node (by revoking its key), make receivers drop mail from a node that they have not delivered yet (by revoking its key or enrolling the node again with another key, 2.5), withhold mail (a node put out in another way: its mail waits until it is back or the mail expires), or fill the hubs' mail store.
  - **Lockout:** put out every other admin and their nodes, so that nobody else reaches the hubs. The root's revocation then has to go in on the hub's own host.
  - **After the root revoked the admin,** nothing that its key signed counts, the honest records from before a theft included: nodes it enrolled go out, and devices that only it revoked can count again. So another admin first signs again what is to stay. What it put out counts again, also an older claim that names a scheduler replaced on purpose.
  - **What stays after that:** dropped mail is gone, and so is mail that was sealed to its nodes. What it read, or what hosts ran on its orders, cannot be taken back. A filled mail store empties only as mail expires (7 days). A lease that moved stays where it is while its new holder is valid (the `hub` role fails back by itself).
  - **What it cannot do:** revoke the root, undo a revocation by the root, sign ScopeRecords or AdminRecords, or sign with a key it does not have. But it can enrol its own key under an existing node id and then speak as that node, so where the signer matters, compare key ids (2.5). It reads only mail that is sealed to a key it enrolled: later mail to a node id it took over, and later mail to a role that its node holds.

### 1.5 Where the roster lives
- On the hubs: KV bucket `ROSTER` in each scope account (section 3.3). The keys:

| KV key | Value | Write rule |
|---|---|---|
| `scope` | the ScopeRecord | |
| `admin.<key_id hex>` | an AdminRecord | |
| `node.<node id>` | a NodeRecord | |
| `epoch.<node id>.<signer key_id hex>` | the newest EpochKeyRecord per node and identity key | replaced in place by a newer one |
| `revoked.<key_id hex>.<signer key_id hex>.<32 hex digits: the first 16 bytes of sha256(record bytes)>` | a RevocationRecord; every distinct revocation of a key by a signer stays (3.3) | never deleted |
| `claim.<host node id>.<signer key_id hex>.<role, or "-" for none>` | the SchedulerClaim with the highest epoch per host, signer and role | replaced in place by a higher epoch |

- Every node and the app keep a verified local copy and replay it at start.
  - On a node it is the AGENT-account bucket `ROSTER_<scope>`, filled by the agent from `{scope}.hub.roster.get` and `.watch` (3.3).
  - Each reader verifies each record itself before using it. The KV is only storage, never trust.
- **Library API (Go shape; C# and Swift mirror it):**
  ```
  roster.Load(anchor RootKey, records []SignedRecord) (*Roster, []Rejected)
  (*Roster).Node(id) (NodeView, ok) // only valid, unrevoked
  (*Roster).ByKeyID(keyID) (NodeView, ok)
  (*Roster).CurrentEpochKey(nodeID) (EpochKey, ok)
  (*Roster).Hubs() []NodeView // ScopeRecord order
  (*Roster).HoldersAllowed(role) []NodeView
  (*Roster).Claim(hostNode) (HostClaim, ok) // role, epoch, conflict
  ```

### 1.6 Seal and open (closes open question 1's AAD part and question 3, padding)
- **Header AAD:** a canonical byte string, never a proto re-encoding:
  `"thalmesh.v1.Header" || 0x00 || u32be(schema_major) || u8(len(scope)) || scope || envelope_id(16) || u8(size_bucket) || u8(once) || i64be(expires_at_unix_ms)`.
- **Content:** K is 32 random bytes and the nonce 12 random bytes. `ciphertext = AES-256-GCM(K, nonce, SignedBody bytes, AAD = header AAD)`.
- **Wrap**, per recipient key: HPKE base mode with the suite in `Suite 1`.
  - `info = "thalmesh.v1.wrap" || 0x00 || scope || 0x00 || epoch_key_id`;
  - `wrapped_key = Seal(aad = header AAD, pt = K)`;
  - `enc` is stored next to it in the RecipientWrap.
- **Padding:**
  - The serialized SignedBody is padded so that its length is **exactly** the bucket size: 1024, 4096, 16384 or 65536.
  - The sender picks the smallest bucket that fits **exactly**:
    - let L be the length of the SignedBody serialized without padding, and g = bucket − L;
    - g = 0 needs no padding;
    - otherwise padding is n zero bytes in field 3, which costs 1 (tag) + len(varint(n)) + n bytes, with n ≥ 1 (an empty field is not serialized);
    - a bucket fits exactly when some n ≥ 1 gives exactly g; n is then unique.
    - No n exists for g = 1, g = 2, or g = 130 (n = 127 costs 129 bytes and n = 128 costs 131); in general, whenever the varint grows, a gap falls between the costs of n and n + 1.
    - When the gap of a bucket cannot be hit, the sender takes the next bucket.
    - A body that fits no bucket exactly is refused as too large (attachments are not in wave 1).
    - Every implementation uses this same rule, and the shared vectors in `identity/testdata/seal/` include gaps of 1, 2 and 130.
  - The receiver drops an envelope whose plaintext length is not exactly its header's bucket.
  - Larger bodies are not in wave 1 (OPEN: attachments).
- **Input checks before any crypto, the same in every implementation:**
  - `nonce` is exactly 12 bytes; any other length is dropped. Some AEAD APIs accept longer nonces, but Go's does not.
  - `size_bucket` must be a known bucket.
  - The scope must match the token pattern, and `envelope_id` must be 16 bytes.
  - Rounding the expiry up to the minute is done with overflow checks: an overflow is a header mismatch and the envelope is dropped, never a crash.
  - A sender refuses an expiry later than `sent_at + 7 d`.
- **Injected randoms are for tests only.** The content key, nonce and HPKE ephemeral can be injected only through an internal or test-only seam, never the public API: resealing with the same randoms and a changed header reuses the GCM nonce.
- **Epoch key deletion** uses `superseded_at`: the time the successor's EpochKeyRecord was published successfully (not its `created_at`). The key store records it when the publish succeeds.
- **The signer normalises to low-S inside `Seal` itself**, whatever the signing seam returns (a Secure Enclave key does not normalise), and checks that the value is 64 bytes.
- **Signature:** ECDSA P-256/SHA-256 over `"thalmesh.v1.SignedBody" || 0x00 || body`, as 64 bytes r||s. Verifiers accept high-S. Signers in all languages produce low-S.
- **Library API:**
  ```
  Seal(SealInput{Body bytes, Header, Recipients []EpochPublicKey, Signer IdentityKey}) (Envelope, error)
  Open(env Envelope, keys EpochKeyStore, roster *Roster) (Opened{Body, SignerNode}, error) // C# also returns SignerKeyId
  ```
  - `Open` runs receiver rules 1 and 3-6 of envelope.proto.
  - Rules 2 (subject), 7-10 (expiry, dedup, lanes, unknown kinds) belong to the agent and the app, using thalmesh-messaging's `rules` packages.
- **Shared vectors:** `identity/testdata/seal/*.json`, fixed keys and randoms, sealed by Go. C# and Swift must open them, and must produce byte-identical output from the same randoms.
- **OPEN (accepted for v1):** `RecipientWrap.epoch_key_id` is in clear and shows the recipient's daily key and the recipient count.

### 1.7 Enrolment
**CHANGE:** the design minted per-device NATS JWTs with `nsc`. Wave 1 uses static nkey users in server configs generated from the roster instead (section 4). There is no JWT, no resolver and no account signing key on hubs. Revocation is a config regeneration plus a reload. Reason: the roster then fully determines the server config, nothing mints credentials, and the spike already proved NKEY auth in Go, C# and Swift. JWT/operator mode stays possible later. Confirmed.

Flow, all out of band, with no network listener on the joining side. The pairing code is **commit-then-reveal**: the new device commits to its request before it sees the approver's nonce, so whoever relays the messages cannot grind a request that matches the code (a plain hash of the request could be ground with about 10^6 tries).
1. **Commit, on the new device:** `thalmesh-id join --scope <s> --node <id> [--kind node|app]`.
   - It creates the identity key, the nats nkey and the mailbox id.
   - It builds the **JoinRequest** R: a proto with node id, kind, identity public key, nkey public, mailbox and a 16-byte random `device_nonce`.
   - It shows only the commitment `C = SHA-256("thalmesh.v1.join-commit" || 0x00 || R)`, as base64url text or a QR code.
2. **Challenge, on the approver** (the admin key on a terminal; the app as approver is OPEN): `thalmesh-id approve begin <C>` stores C and shows a **JoinChallenge** as base64url: a 16-byte random `approver_nonce` and the scope's `root_key_id`.
3. **Reveal, on the new device:** `thalmesh-id join --challenge <JoinChallenge>` keeps the challenge's root_key_id, then shows R (text or QR) and the 6-digit SAS.
4. **Check, on the approver:** `thalmesh-id approve finish <R>`.
   - It refuses R unless `SHA-256("thalmesh.v1.join-commit" || 0x00 || R) == C`.
   - It shows the SAS: `u32be(SHA-256("thalmesh.v1.SAS" || 0x00 || R || approver_nonce || root_key_id)[0:4]) mod 10^6`, zero-padded. Both sides compute it over the challenge they themselves sent or received, so matching codes also mean both sides mean the same scope root.
   - The human compares the two codes and confirms. On a mismatch nothing is signed.
5. **Approve:**
   - It signs a NodeRecord. Roles and hub URLs come from flags, never defaults.
   - It writes the NodeRecord to `ROSTER` through the admin's NATS user.
   - It prints a **JoinBundle**: the signed ScopeRecord and NodeRecord, the scope's root public key, and the hub URLs plus a CA cert path hint.
   - The approver puts the hub CA (PEM) into the signed JoinBundle (`hub_ca_pem`); `pair join --complete` writes it next to the scope file and names it as the scope's `ca_file`. It is pinned by the bundle's signature, as the root key is. A bundle without it leaves the CA to the node's own config.
6. **On the new device:** `thalmesh-id join --complete <bundle>` refuses the bundle unless:
   - the key id of the bundle's root key equals the challenge's root_key_id;
   - the ScopeRecord and the NodeRecord verify under that root (the NodeRecord through a valid admin, carried in the bundle as AdminRecords);
   - the NodeRecord matches its own keys;
   - the bundle's `hub_ca_pem`, when present, is PEM made only of CA certificates (CERTIFICATE blocks, each a CA, nothing but whitespace around them); a signed bundle with anything else is refused.

   Hub URLs are taken only from the signed hub NodeRecords in the bundle, never from an unsigned list; the bundle's plain `hub_urls` is a hint and is ignored once records are present. Then it writes the agent's scope config: root anchor, hubs, its own ids.
7. The hub service sees the new `node.*` key and regenerates the server config (section 4). The node's nkey is accepted from then on. The node publishes its first EpochKeyRecord.

- **One challenge per request (review):** the device answers exactly one JoinChallenge per R. The first challenge is persisted with the pending state, and any other challenge for the same R is refused, after a restart too. Otherwise a relay can query SAS values for its own root until one matches (reproduced: about 660k tries, 0.15 s).
- **The approver is bound too.** JoinChallenge carries `admin_key_id`, the approving admin's key id, and the SAS covers it: `SHA-256("thalmesh.v1.SAS" || 0x00 || R || approver_nonce || root_key_id || admin_key_id)`. The approver signs the whole bundle with that admin key: `SignedJoinBundle { bytes bundle; Signature signature }`, signature input `"thalmesh.v1.JoinBundle" || 0x00 || bundle`. `join --complete` accepts only a SignedJoinBundle that verifies under the challenge's `admin_key_id`, whose AdminRecord inside chains to the root, and whose NodeRecord is signed by that admin. A relay therefore cannot swap, add or roll back anything in the bundle, even with a revoked admin key.
- **The approver refuses** a request whose scope is not its own, and a node id that already exists in the roster unless re-enrolment is asked for explicitly. A re-enrolment revokes the old identity key in the same operation.
- Pending join state (device and approver) carries `created_at`; both sides refuse to continue after 15 min, and a second `approve begin` for the same C is refused.
- Commitment, SAS and the refusal of a wrong reveal get shared vectors in `identity/testdata/sas/`, and so does a bundle whose root differs from the challenge's (refused).
- thalmesh-messaging additions (additive): `JoinChallenge { bytes approver_nonce; bytes root_key_id; }`; `JoinBundle` gains `repeated SignedRecord admin_records` and `repeated SignedRecord hub_records`.
- Why: the challenge and the bundle travel over the same relayed channel as the request. Without binding the root, a relay holding its own root could enrol the device into a fake scope (root binding, found in review). Without signed hub records, it could point the device at hubs of its choice.
- Pending join state (R, its keys, C on the approver side) lives in 0600 files under the tool's state dir and expires after 15 min.

- **Scope binding (security):** a node joins a scope only with a NodeRecord of that scope. The agent refuses to wrap a Body for scope S to any key that is not in S's roster. This is a policy test in the agent (step 4), with two reviews.
- OPEN: restricting approvals for a scope to one terminal. Today that follows only from who holds that scope's admin key; no extra rule is built in wave 1.

### 1.8 Revocation
`thalmesh-id revoke --scope <s> --node <id> [--reason lost|retired|compromised]`:
- it writes `RevocationRecord`s for the node's identity key;
- it deletes `node.<id>` and `epoch.<id>` (the revocation record stays);
- for an admin, it re-signs the dependants (1.4).

What each component does with it:
- **Senders** (agent, app) stop wrapping to the node at once. OUTBOX entries addressed to it are dropped and counted.
- **Receivers** reject signatures by a revoked key_id (rule 4), including envelopes already in MAIL.
- **Hubs** remove the nkey user, reload, kick every leaf of the scope account (4, D644), delete the consumer `mb-<mailbox>`, and purge subject `<scope>.node.<mailbox>.in` from MAIL.
- **Role holders:** if the revoked node held a role lease, the lease is void at once (no 10-minute wait).

## 2. Agent ⇄ local clients (step 4 serves, step 6 calls)

### 2.1 Who is a local client
- **The host client (a Go CLI and its daemons) is a local client.** They connect to the node's own nats-server, LOCAL account, on 127.0.0.1 only.
- **The app is never a local client, also not on the same Mac. CHANGE:** An earlier design had the app use a local socket. Here the app is a node of its own in the roster (kind APP) and always talks to hubs through its mailbox. One code path in the app; the cost is a hub round trip on the same Mac.
- **LOCAL users,** generated by the agent into the node server config:
  - the agent has two users, because nats-server refuses one nkey in two accounts: `agent` has everything in LOCAL, and `agentstate` (its own nkey) is the only user of account `AGENT` (below);
  - each local client program has its own nkey user, seed file 0600 at `<agent state>/local/<client>.nk`. Wave 1 has one client, `host`.
  - **Who creates the seed:** the agent, for each client in its config without an `nkey`, when the file is missing (at `render-config` and at `run`, before the node server config is written). It never replaces an existing seed. A client that keeps its own seed gives its public key as `nkey` instead, and the agent writes no file for it.
  - **Trust assumption:** local clients run as the agent's OS user, and their seeds sit in the same `<agent state>/local/` folder as `agent.nk`. The split into users and accounts guards against mistakes, not against a hostile local user.
  - **A configured `nkey` and an existing `local/<client>.nk` that disagree:** the configured `nkey` wins and the file is left unused. The agent does not warn about it yet (follow-up: log a warning at `render-config` and `run`).
  - A local user may publish `local.v1.out.>` and the `local.v1.ctl` requests that every client may make (`envelope.get`, `roster.get`, `status`, `lease.get`), each listed by its full subject and never `local.v1.ctl.>`. The client `hub` may also publish `local.v1.ctl.lease.sign`, and a client with `roles` the `role.hold` subjects of exactly those roles (2.4). It may use the `_INBOX_<client>.>` reply prefix, and consume `LOCAL_IN` through its own durables: the one named like the client, and those its config entry lists by full name. NATS wildcards match whole tokens only, so there is no `host-*`: a durable that is not listed is refused.
  - **Client entry in the agent's config** (`agent.json`). A host client that receives in several processes uses one durable per scope in each, so list them all for every scope of the node, for example:
    ```json
    "clients": [ { "name": "host", "durables": ["host-in-<scope>", "worker-in-<scope>"] } ]
    ```
    `roles` names, per scope, the roles a client may take for this node (2.4); without it, none: `"roles": { "<scope>": ["dispatcher"] }`. The role `hub` cannot be given.
    When the host client uses Call over NATS, add its `host-calls-<scope>` durable for each scope too; nothing calls it in production today.
    A change takes effect when the agent restarts: it then rewrites the node server config and reloads the server.
  - **The client's URL** is `nats://` and the agent config's `listen` (default `127.0.0.1:4222`). A node with another `listen` needs that port in the client's config too.
- **The agent's own state is out of reach of local clients.** OUTBOX, OUTBOX_SEQ, OUTBOX_IDEM, INBOX, LANES and the ROSTER copies live in a separate account `AGENT` on the node server. It has no exports, no imports and no leaf, and its only user is `agentstate`. The LOCAL account holds only the local subjects and the LOCAL_IN stream. Why (review of the agent's NATS wiring): any user with JetStream API rights, or any service that answers requests, can be made to publish a reply on a `$KV.<bucket>.<key>` subject, and the bucket stores it.
- **Reply rule:** the agent answers local requests only on reply subjects that start with `_INBOX_`. Any other reply subject is dropped and counted.
- **Who starts the node server:** not the agent. On macOS `thalmesh-agent service install` makes it a LaunchAgent of its own (`com.thalmesh.nats-server`, `nats-server -c <state>/server/server.conf`, KeepAlive), loaded before the agent's; the agent only reloads it through its pid file, and retries its first connection to it with backoff (at most 30 s) instead of exiting.
- **No dead loops:** every agent loop (outbox pass, receiver tick, ack flush, local bridge subscriptions, mailbox pull) catches, logs, backs off and continues. If a loop cannot continue, the whole agent exits non-zero so its supervisor restarts it. A loop never ends silently while the others go on.
- **Sender stamping:** the host client stamps `Body.from` (Sender) itself, because it already resolves the sending session through a process-ancestry check. The agent trusts `from` only from an authenticated local user and overwrites `node`, `envelope_id`, `seq`, `sent_at_unix_ms` and `scope`.

### 2.2 Subjects (step 4 adds the new ones to subjects.yaml)
| Subject | Pattern | Payload in → out |
|---|---|---|
| send | `local.v1.out.{scope}.{kind}` (exists) | request `thalmesh.v1.Body` → reply `thalmesh.local.v1.SendResult` |
| deliver | `local.v1.in.{scope}.{kind}` (exists) | `thalmesh.v1.Body`, published by the agent into stream `LOCAL_IN` |
| envelope state | `local.v1.ctl.envelope.get` | `EnvelopeQuery{scope, envelope_id}` → `EnvelopeState` |
| delivery events | `local.v1.evt.delivery.{scope}` | `EnvelopeState` on each change (acked, expired, dropped) |
| roster view | `local.v1.ctl.roster.get` | `RosterQuery{scope}` → `RosterView` (nodes: id, mailbox, kind, roles, has current epoch key, identity key id; hubs in order; the scheduler claims and `claims_known`, 2.5) |
| role lease | `local.v1.ctl.lease.get` | `RoleLeaseQuery{scope, role}` → `RoleLease` (2.4) |
| hold a role | `local.v1.ctl.role.hold.{scope}.{role}` | `RoleHold{epoch}` → `RoleHoldResult` (2.4) |
| status | `local.v1.ctl.status` | empty → `AgentStatus` (per scope: connected hub, leaf up, outbox depth, oldest pending age, inbox count, epoch key age) |

Protos in `thalmesh.local.v1` (step 4, in thalmesh-messaging):
```
SendResult  { bytes envelope_id; uint64 seq; State state; string reason; }
  State: QUEUED (filed in OUTBOX, durable) | REJECTED (reason: unknown kind, scope policy, no epoch key for destination, destination not in the verified roster, bad destination, too large)
EnvelopeState { bytes envelope_id; string scope; Phase phase; int64 at_unix_ms; uint32 attempts; string reason; }
  Phase: QUEUED | PUBLISHED (MAIL PubAck seen) | ACKED (e2e ack) | EXPIRED | DROPPED
```
- **The send reply comes after the OUTBOX write** (KV, sync_interval always), within the old 3 s budget. QUEUED is the old "enqueued".
  - There is no "held": hold, pacing, quiet hours and away batching stay above the transport, in the host client.
- **Destination:** the client sets `Body.destination` (mailbox or role) and looks mailboxes up with `local.v1.ctl.roster.get`. Node ids are never sent as destinations.
- **A destination outside the verified roster fails at once** (decided 2026-12-29): a well-formed mailbox that is not in the scope's verified roster (never enrolled, revoked, or a node of another scope) gets REJECTED with reason `destination not in the verified roster` and nothing is filed. The agent never accepts such a send to drop it silently later. A malformed or missing destination is `bad destination`. Mail already queued when its destination is revoked is DROPPED with reason `revoked` (1.8, delivery events).
- **Ordering fields:** the client sets `lane`, `unordered`, `once`, `expires_at_unix_ms`, `re`, `message_class`, `kind`, `payload`, `test`. The agent assigns `seq` per (scope, lane) and refuses a Body that has seq or envelope_id set.

### 2.3 LOCAL_IN, delivery to handlers
- Stream `LOCAL_IN` on the node server, LOCAL account:
  - subjects `local.v1.in.>`;
  - file storage, max age 7 d;
  - Msg-Id = `<scope>.<sender node>.<envelope_id hex>`, duplicate window 10 min. The scope is part of it because two scopes can hold the same node id.
- The agent publishes into it after filing into INBOX, in lane order, from the head of each lane only: a refused or failed publish stops that lane until it succeeds. The e2e ack may already have gone (3.2). After a restart the agent redelivers every filed, undelivered Body; a redelivery outside the 10 min duplicate window, or across the agent update that added the scope to the Msg-Id, reaches handlers twice, so handlers dedup on (scope, sender node, envelope_id) where a repeat matters.
- Handlers use durable pull consumers, named like the client (`host`) or listed for it in the agent's config (2.1; `[a-z0-9-]`, at most 64 characters), with their own filters on kinds and explicit acks. A handler that is down catches up on start.
- Request/reply across nodes (`Call`): the reply is a Body with `re = request envelope_id` and `message_class = REPLY`. The caller's bus library matches `re` on its LOCAL_IN consumer. There is no NATS-level request/reply across nodes.

### 2.4 Role leases for local clients
A role other than `hub` is held by a local client through its agent. The lease rules are those of 3.3; the exact meaning of every answer is in the comments of `local.proto`.
- **Who holds a role.** The agent looks up every role of a scope that a valid node may hold, every 20 s, and again for each `lease.get`. It verifies each lease against its roster. It uses the result to seal mail to the holder and to pull a role's mailbox while its own node holds the role. Only the node that a piece of mail was sealed to can ack it, also after the role moved.
  - A node's leaf is on one hub at a time, so "every hub the agent can reach" is that hub.
  - The agent keeps the highest lease and the highest epoch it has seen per role (bucket `LEASES`). While that lease is younger than 10 minutes, a hub that returns a lower one or none does not replace it. After that, the hub's answer counts.
  - A lease is void at once when its holder is no longer a valid node with the key that signed it and with the role allowed.
  - A renewal time more than 2 minutes ahead of the agent's clock says nothing about the lease's age: the state is UNKNOWN, nobody counts as the holder, and the agent does not remember the lease. Such a lease cannot be renewed, but it can be taken over, by the hub's rules and the hub's clock. A hub refuses a lease whose renewal time is more than 2 minutes away from its own clock, in either direction, and says so with both times (`hub` role: only ahead).
  - `lease.get` answers UNKNOWN when no hub answers. Mail still goes to the last holder known, until that lease is 10 minutes old.
- **Taking and renewing.** The agent signs a role lease only in answer to `role.hold`, never by itself. Epoch 0 takes the role with an epoch above every lease seen (at most 1024 above the hub's own); any other epoch renews exactly that lease while it is younger than 10 minutes. The agent answers HELD only after the hub gave the signed lease back. The agent handles the requests for one role one after the other; each waits for up to three hub requests of 2 s. Clients wait at least 10 s, and no reply counts as NO_ANSWER.
- **Who may ask.** The subject carries scope and role, and the node server's permissions alone decide. The agent cannot tell who sent a request, and the reply subject proves nothing. So it serves only the `role.hold` subjects of roles that some client was given, and only once the node server runs with exactly these permissions: the config carries a server tag with their hash, and `/varz` shows it. A server that refuses the new config keeps the old permissions; `role.hold` is then not served, and the agent asks for a reload again every 30 s.
- **Limits:**
  - **Two holders at once.** The hubs share the leases of these roles (3.3): while they reach each other and hold the same ScopeRecord, there is one holder. Two hubs can decide at the same time when they cannot reach each other, when the first one needs more than 1 s to answer, until the first one has been read again after such a time (a round every 10 s), and while the hub order changes, until every hub has the new ScopeRecord. A holder that lost learns it at its next renewal, and without an answer it counts itself as the holder until 10 minutes after its last one. So whoever is commanded through a role must survive two holders for minutes: the lease alone does not protect a job from running twice. After both leases met, an agent that saw both at one epoch answers CONTESTED until the loser's is 10 minutes old, and nobody counts as the holder there. Hubs without a peer seed, a peer CA or a `wss://` URL share nothing; then a role must not be used to command other machines when the nodes that may hold it can be on different hubs.
  - **Epochs can go back:** after a separation, when the holder with the higher epoch is gone or revoked and the one with the lower epoch lives. An epoch tells the leases of one moment apart; it is no counter that only rises.
  - **Nobody can take a role** while the first hub's clock is more than 2 minutes off (it refuses every lease; the refusal names that hub and both times). A hub whose own clock is that far off refuses the nodes behind it in the same way, although the first hub would accept them. While another hub answers whose roster a hub cannot read in full, that hub decides no role it had not read before: none after a restart, and no new one; the refusal and its log name that hub, and taking that hub offline or repairing it ends this. With three hubs, a node behind the third can neither take nor renew while only the link between the third and the first is down: the second answers "try again".
  - **A hostile hub** can pass on any lease that a node allowed the role really signed, so it can move the role between those nodes.
  - The epoch for a take also counts the epoch of a record that does not verify, because the hub compares with it. So a hostile hub can make a node sign a high epoch. Agents that saw that lease ignore lower ones until it is 10 minutes old, and their later takes rise by up to 1024 epochs instead of 1.
  - Mail to a role is sealed to the node that held it when the mail was sent. After a takeover the new holder pulls such mail from the role's mailbox and drops it, because it cannot open it. The sender learns this only when the mail expires, after up to 7 days, and has to send it again.

### 2.5 Who signed, and whom a host follows
A node id can be enrolled again with another key. A client for which the signer matters therefore compares key ids, never node ids.
- **Signer of a delivered message.** The agent publishes each Body into `LOCAL_IN` with the header `Thalmesh-Signer-Key-Id`: the key id of the identity key that signed it, as 32 lower-case hex digits. `RosterNode.identity_key_id` is the same id as 16 bytes. The agent files the key id with the Body, so a redelivery after a restart carries it too.
  - Without the header the signer is unknown and matches nothing. That happens for mail that an older agent filed or published.
  - A Body that waits in INBOX is dropped when its sender was revoked, or was enrolled again with another key: rule 4 would refuse the old key's signature now. The e2e ack has already gone, so the sender does not learn it.
  - While the sender is missing from the verified roster for another reason (two records conflict, or the admin that signed it was revoked and no other has signed it again), the Body waits, at most until it expires. On an ordered lane the later mail that was already filed waits with it; it is from the same sender. When the sender is back with the same key, that mail is delivered in order. New mail is refused meanwhile (rule 4), and the sender sends it again.
  - Mail filed without a key id is dropped as soon as its sender is missing, for any reason, because the agent cannot tell whose key signed it. A new key of the sender is not noticed there.
  - A Body already in `LOCAL_IN` stays there when its signer is revoked or replaced. So a handler compares the header with the roster view when it acts on the message.
  - A local client cannot set or change the header. But it can aim a pull of its own durable at a `local.v1.in` subject, and the server then stores that message in `LOCAL_IN` once more, header included, also after the 10 min duplicate window. So a handler that must act only once dedups on (scope, sender node, envelope_id) for as long as mail can live (7 d), checks the Body's expiry itself, and reads scope and kind from the Body, not from the subject.
- **Claims.** `RosterView.claims` lists what each host follows (rules C1 to C4 in `identity/SPEC.md`). `claims_known` is true once the agent has fetched the whole roster from a hub since it started, that fetch brought the ScopeRecord, and every valid record in it was stored. Before that, a missing claim says nothing: the stored copy can come from an agent that refused claims. While it is false, clients treat every host as one that nobody can speak for.
  - It becomes false again when the agent cannot store a valid record (a full bucket, or a signer at its limit; the log names the signer's key id), because the view may then show a claim that was replaced. The next whole fetch (every 5 min) without such a record makes it true again. While a hub offers a record past a signer's limit, every whole fetch refuses it again, so claims stay unknown. The lasting remedy is that the root revokes that admin key. That voids every claim the key signed (C1), so another admin first signs the claims that are to stay.
  - After a restart without a reachable hub it stays false until a hub answers.
  - **Known does not mean current.** It means that one hub's roster was read in full once, an exception to the rule in 3.3 that one hub's word is never complete. It stays true while no hub can be reached. A hub that is behind, was not updated, or holds records back can hide a claim, a newer claim (the host still seems to follow the replaced scheduler), one of two conflicting claims, or a revocation (then the old key still counts, in rule 4 and in the view). An honest hub that was away copies from the other hubs, and the agent reads it again within 5 min. With a roster of more than one chunk, a fetch can also miss records until the next one: when the node moves to another hub meanwhile, or when a record comes in an earlier chunk than the first record that names its signer.
  - So all hubs are updated before the first claim is written, and a scheduler that was replaced for a reason of trust is stopped by a revocation of its node, not by a claim alone.

## 3. Agent ⇄ hub (steps 4 and 5)

### 3.1 Servers and connections
- **Every node runs one nats-server** with:
  - accounts LOCAL, AGENT (2.1), plus one per scope it is enrolled in;
  - JetStream with domain `n-<node id>` and `sync_interval: always`, as decided before;
  - a client listener on 127.0.0.1 only;
  - one leaf remote per scope, with that scope's hub URLs in ScopeRecord order, credentials from the node's nkey for that scope, bound to that scope's account, with `no_randomize: true` (nats-server shuffles a remote's URLs otherwise).
  - `ping_interval 5s`, `ping_max 2`.
- **A hub host runs a second nats-server,** the hub server. Its node server is identical to every other node's. CHANGE: the design table showed one server per hub host; two keep the node config the same everywhere and the hub config purely additive.
  - Hub servers have JetStream domain `hub-<node id>`, the default sync interval, an explicit `leafnodes.advertise`, the same short pings, and a WebSocket listener for apps.
  - Hub servers of a scope are **not linked** to each other in wave 1 (independent hubs, the spike's tested case). Each has its own MAIL. Linked hubs are OPEN.
- **The agent connects only to its own node server:** one connection as `agent` in LOCAL, plus one per scope account with a local-only user per scope. It reaches a hub's JetStream API through the leaf, with the API prefix `$JS.hub-<hub node id>.API`.
- **Fail-back:** the agent rewrites the leaf remote list and reloads its node server when the preferred hub holds the lease or a probe answers, as in the spike.
  - A reload that changes a remote's URL list replaces the remote and closes its live leaf (nats-server keys a remote by URLs, account and nkey). So fail-back must not end with a reload that drops the leaf it just won. With `no_randomize`, a reload of the full ordered list solicits the preferred hub first; a preferred-only step, if it is still needed, must not cost a second disconnect.
  - The config on disk and in the server is always restored to the full list: at agent start the agent writes and reloads the full config, and a restore that failed or was cut short is retried until it succeeds (never on a cancelled token).
  - Failed fail-back attempts back off exponentially (a preferred hub that accepts TCP but refuses the leaf must not cost half the uptime).
  - The first observation of a scope after an agent start counts as a hub change and replays the outbox.
  - A leaf that comes back to the same hub, and a wake of the node (seen as a wall-clock jump of more than 12 s across a 2 s timer), clear the publish backoff and kick only the resends that fell due; entries that hub already stored (PubAck) are not replayed, because MAIL keeps them for 7 d and the resend rule (3.4) covers a hub that lost them. Only a move to another hub replays every unacked entry.
- **OPEN:** whether the agent uses the lease or only the probe in wave 1; the probe is enough until step 5's lease exists.

### 3.2 MAIL (step 5 creates it on every hub; agents never create it)
- name `MAIL`, subjects `{scope}.node.*.in`, `{scope}.role.*.in`;
- retention limits, `max_age 7d`, file storage, replicas 1;
- `duplicate_window 15m`, which covers one 10-minute resend; the receiver's dedup covers the rest;
- `max_msg_size 72 KiB` (64 KiB bucket plus header and wraps), `max_msgs_per_subject 10000`, `max_bytes 1 GiB` (OPEN: tune after measuring);
- `deny_delete true`, purge allowed (for revocation only).
- `discard new` with `discard_new_per_subject true`: a full mailbox refuses new mail instead of evicting old mail. A flooder can delay a victim's mail, but cannot delete it, because senders keep it in OUTBOX. OPEN: per-sender quotas.
- **Mailbox consumer:** `mb-<mailbox>`, durable pull, filter `{scope}.node.<mailbox>.in`, deliver all, ack explicit, ack_wait 60 s, max_deliver unlimited, max_ack_pending 1000. The hub service creates it for every valid NodeRecord and deletes it on revocation.
- **Role consumer:** `role-<role>`, filter `{scope}.role.<role>.in`, same settings. The hub creates it for every role that some NodeRecord allows. Only the node holding the role's lease pulls it.
- **Publishing:** the agent publishes the Envelope bytes with header `Nats-Msg-Id: <envelope_id hex>` and waits for the JetStream PubAck. A PubAck means PUBLISHED, never ACKED.
- **Receiving:** pull, open, then file into INBOX (KV Create is the dedup), then send the e2e ack, then the JetStream ack. The INBOX entry holds the Body until it has reached LOCAL_IN, so the e2e ack may go before delivery: an in-order Body goes to LOCAL_IN at once, and one waiting behind a gap goes when the gap closes or is skipped. The gap wait (envelope.proto, at most 60 s) counts only while the receiver is awake and connected to a hub: after a sleep or a lost link, and after a restart, it starts anew. After a restart, the agent delivers every filed, undelivered Body from INBOX in lane order. A redelivery after a crash is a duplicate and gets re-acked. A pull with no answer from the hub for 5 s is given up and made again; messages lost with it are delivered again after ack_wait.
- **E2E acks:** kind `ack`, a DeliveryAck batching up to 256 ids, unordered lane `ack`. They do **not** go through OUTBOX; a lost ack causes a resend and then a re-ack. A batch goes out after at most 2 s.

### 3.3 Hub state: ROSTER and LEASE (hub-internal account, every hub of the scope)
**No node, app or admin touches these buckets.** They live in a second account per scope, `<scope>-hub`, whose only user is the hub service. That account has no exports, no imports, no leaf and no WebSocket. Why, found in review and reproduced against nats-server:
- any user with put on one KV key can wipe the bucket with a `Nats-Rollup: all` header;
- any user with a JetStream API request in the same account can aim the reply at a `$KV.<bucket>.<key>` subject, and the stream stores the reply there;
- either way a node could delete RevocationRecords and undo a revocation.

Buckets in `<scope>-hub`: `ROSTER` (keys as in 1.5, history 8) and `LEASE` (key `role.<role>`). Both are created with `allow_rollup_hdrs: false` and `deny_purge: true` as defence in depth.

Nodes, apps and admins reach them only through the **hub service API**. This is request/reply on subjects in the scope account, served by the hub service in queue group `hub`. Requests and replies are protos in `thalmesh.v1` (roster.proto, added by step 5 in thalmesh-messaging):

| Subject | Request → reply | Rule |
|---|---|---|
| `{scope}.hub.roster.put` | `SignedRecord` → `PutResult{ok, reason}` | The hub verifies the record fully (chain to the pinned root, signer allowed for that type and node, not revoked) before it stores it. Any user may submit; a record is its own authority. |
| `{scope}.hub.roster.get` | `RosterGet{after_revision}` → `RosterChunk{records, revision, more}` | Paged, at most 256 records per chunk; all current records of the scope. |
| `{scope}.hub.roster.watch` | (none; the hub publishes) | Each newly stored `SignedRecord`, published by the hub service after storing it. Readers re-verify. |
| `{scope}.hub.lease.put` | `SignedRecord` (LEASE) → `PutResult` | Signed by the holder, and the holder must be allowed the role. The epoch must be ≥ the stored one. A takeover is accepted only after 10 min without renewal. |
| `{scope}.hub.lease.get` | `LeaseGet{role}` → `SignedRecord` or empty | |

- **Reply rule:** the hub service answers only to reply subjects that start with `_INBOX_`. Any other reply subject is dropped and counted, so its answers can never land in a stream.
- **Replies and watch messages are not proof of anything.** A node can inject bytes into another user's `_INBOX_<mailbox>.*` by aiming a JetStream reply there, if it guesses the reply token (reproduced in review), and it can publish on `roster.watch`. So:
  - clients use random, unguessable reply tokens (the client library default), never fixed ones;
  - every record taken from a reply or from watch is verified like any other record;
  - `PutResult.ok` is advisory: a writer that must know a record was stored (an admin storing a revocation) reads it back with `roster.get` from every hub it can reach and verifies it;
  - a reader that needs completeness (revocations) asks every reachable hub, takes the union of verified records, and never treats one chunk list as complete on one hub's word.
- **Replication between independent hubs:**
  - each node and admin submits its records to **every** hub of the scope it can reach;
  - each hub service also copies valid records it finds on the other hubs, using `roster.get` as a client;
  - records are idempotent, and a key holds the higher `version` or later `created_at`.
- **The hub stores only what identity/ accepts** (review of the hub API). Its verifier applies the same rules as the Go reference and the shared vectors in `identity/testdata/roster/`; a C# vector test is required:
  - field and token checks on every record (node id, mailbox, nats_user, roles, kind, scope, hub tokens), keys parsed as valid P-256 points, key ids derived and compared;
  - **conflicts, the same on every hub whatever the arrival order** (step 5's proposal, lead decision 2026-12-26): a validly signed record that conflicts with a stored one (N4: a key_id, mailbox or nats_user claimed by two node ids, or two NodeRecords of one node at the same enrolled_at; S4: two ScopeRecords at the top version) is not refused and not first-come. It is stored under `conflict.<32 hex digits: the first 16 bytes of sha256(u8(type) || record bytes || signer key_id)>` (see the storage-key rule below) (ScopeRecords under `scope.<version>`), served by `roster.get`, and evaluated exactly like the Go reference's Load: every claimant of a conflict is out, and S4 falls back to the highest version without a conflict. The renderer renders none of the claimants, so a stored roster always renders, and as defence in depth it also drops and logs any other invalid record instead of failing the whole scope;
  - EpochKeyRecords: epoch_key_id derived as in 1.3, a 65-byte point on the curve, and `created_at` no more than 2 minutes ahead of the hub's clock;
  - EpochKeyRecord ties go to the greater epoch_key_id, as in the Go reference;
  - the 1.4 rules on signers: NodeRecords from admins only, no root revocation, revocation fields checked, and revocations evaluated as in 1.4 (root always; admin revocations by admins the root has not revoked; others only with a valid signer), the same on every hub whatever the arrival order.
- **Storage is monotone; validity is decided only at evaluation** (review of the hub fix round, lead decision 2026-12-26). Whether a put is stored must never depend on which other records are already stored, so arrival order changes only timing, never the end state:
  - a put is refused only by checks on the record alone: well formed as evaluation requires it (R1 in `identity/SPEC.md`: the signature algorithm, which no signature covers, and strictly valid UTF-8 included, so that no record that Load rejects replaces one that counts), shape, scope, size, a signature that verifies under the key it names, and that key being the root or a key named by some stored root-signed AdminRecord or admin-signed NodeRecord (revoked or not). A record whose signer key is not yet known may be refused; it is accepted once the naming record arrives, and writers and hub-to-hub copying re-submit;
  - **the signer's kind fits the record type** (still a check on the record and the stored naming records alone, revoked or not; review of the agent's monotone copy): ScopeRecord and AdminRecord only from the root (roster.proto); RevocationRecord only from the root or a key named by a stored root-signed AdminRecord; NodeRecord and SchedulerClaim only from such an admin key; EpochKeyRecord only from the identity key that a stored admin-signed NodeRecord names **for the same node id** as the record's own node_id; LeaseRecord only from the holder's identity key so named. A node identity key (revoked or not) can make a store keep nothing but its own node's epoch and lease records;
  - **bounds per signer** (lead decision 2026-12-26, step 5's open question): a record signed by a key that has a stored **counting** root revocation (one that is well formed, V2-V4; the root's own key is never in this set) is refused, and a store may purge **only the records signed by that key itself**, never records signed by other keys that depend on it (a revoked admin's nodes' epoch records stay: evaluation and the refusal at put handle them, and re-signed dependants find them in place) (root revocations are permanent, so nothing that key signed can ever count again: evaluation is unchanged, only storage). Rule-2 revocations by admins are not final (the root can bring the admin back), so for admin keys without a root revocation each signer may make a store keep at most 1024 NodeRecords, 1024 RevocationRecords and 1024 SchedulerClaims (conflicts count, twins do not; a claim takes one place per host and role, which a higher epoch uses again, so an admin at the limit can still change those claims but not make one for another host or role); a put past that is refused with reason `signer_cap`, counted and logged. The root has no cap;
  - an EpochKeyRecord whose `created_at` is more than 2 minutes ahead of the storer's clock is refused (a later re-offer may pass); a stored one can still be from the future at evaluation (the hub's clock stepped back, or a restart with a corrected clock): evaluation then leaves it out by E3, and the hub evaluates again on the first read after its `created_at` comes within 2 minutes of the clock, never waiting for the next put; pruning of epoch records (KV history 8, the agent's copy likewise) keeps the newest **valid** records as evaluation sees them, never ranks by an unchecked time, and never prunes the record that evaluation picks as current;
  - **storage keys hash only what the signature binds, never the signature value**: `sha256(u8(type) || record bytes || signer key_id)` over the bytes as received, never the re-serialised SignedRecord envelope (C# keeps unknown fields, the signature does not cover them) and never the signature bytes (ECDSA is malleable: (r, n−s) is a second valid signature of the same record, so a key over the signature lets anyone store a twin and fake an N4/S4 conflict; review of the hub stack, reproduced). The same applies to `conflict.<…>` keys. A put whose key is already stored is idempotent (`superseded`), whatever its signature bytes; only a newer EpochKeyRecord or a SchedulerClaim with a higher epoch replaces what its key holds. Two claims of one signer for the same host, role and epoch say the same, so a store keeps the one it has. Evaluation likewise treats two SignedRecords with the same type, record bytes and signer as one record (as the Go reference compares record bytes), never as a conflict. Signers emit low-S; verifiers keep accepting high-S. A SignedRecord with unknown fields in its envelope or its Signature is refused, and the 8 KiB limit applies on every store, the agent's copy included;
  - the set of known signers (for the signer-kind check) comes from every stored record of the right kind, `conflict.<…>` ones included, so a re-enrolled node's new key is known as soon as its NodeRecord is stored anywhere in the bucket;
  - a store caches its evaluated state and updates it per put instead of rebuilding it under the write lock, and its buckets have a byte limit (ROSTER: 256 MiB) as a last guard;
  - nothing is refused because a key is revoked, an admin is revoked, or another record supersedes it. Those are evaluation questions (1.4, the conflict rules above), answered from the whole stored set by the same one-pass rules as the Go reference;
  - revocations are keyed per revoked key, signer **and record** (`revoked.<key_id hex>.<signer key_id hex>.<32 hex digits: the first 16 bytes of sha256(record bytes)>`), so a root revocation, an admin's revocation, a re-issued one and a corrected one of the same key all stay stored; none supersedes another (the per-signer bound limits how many);
  - **readers never fail a refresh on size**: an agent or hub fetching `roster.get` verifies and stores each chunk as it arrives instead of collecting all chunks first, so no total record count makes a refresh fail; its own copy has a byte limit (`ROSTER_<scope>`: 256 MiB) like the hub's;
  - **dropping mail on revocation (1.8)** is keyed by identity key, not by a revocation's node_id field: a node's queued mail is dropped only when evaluation has no valid NodeRecord for it **and** a counting revocation hits the identity key of its latest NodeRecord **among those signed by an admin that is valid in the evaluated roster** (a stored record from a revoked or rogue signer never decides this), at start and after each reload; a node that leaves for any other reason keeps its mail. A drop is idempotent and remembered per (node, key), so a re-enrolled node whose new key is later revoked is dropped again;
  - the only true supersession is the same key holding a newer version of the same record by the same rule (ScopeRecord version, NodeRecord enrolled_at, epoch created_at, and the epoch of a SchedulerClaim among claims of one signer for the same host and role; claims that conflict name different roles and so both stay), and even then the older one may be kept for evaluation where the Go reference needs it;
  - a test feeds every shared roster vector case in many random orders, with repeated puts until nothing new is stored, and asserts the same evaluated result as Load each time.
- **Sizes and cost:**
  - a SignedRecord over 8 KiB is refused; an EpochKeyRecord or a SchedulerClaim over 1 KiB is refused. Epoch records are bounded through the NodeRecords that name their keys (the per-admin cap): the hub keeps one per (node, identity key) under `epoch.<node>.<signer kid>`, the newest replacing the older in place (an overwrite of the same key, which deny_delete allows); the agent's copy keeps at most 8 per node. One admin's 1024 nodes thus stay within a few MiB of epoch records on either side;
  - a store that cannot write a record (bucket full, I/O error) keeps going with the rest of the batch and stores revocations first, so a full copy still takes the root revocation that lets it purge; a reload follows whenever anything was stored, also when the refresh failed midway; a refresh stops after 2048 chunks or 10 minutes;
  - `roster.get` cuts chunks at 256 records **or 256 KiB, whichever comes first**, so a chunk always fits the server's max_payload;
  - the cheap checks (size, parse, signature present, signer known) run before the write lock, and the hub keeps its roster state in memory instead of scanning the bucket per request.
- **PutResult** says `ok = false, reason = "superseded"` when the stored record won and nothing was written.
- **Lease renewal:** a lease.put by the current holder counts as a renewal only if its `renewed_at_unix_ms` is strictly greater than the stored one and no more than 2 minutes ahead of the hub's clock. A replayed or older record is refused and does not reset the takeover clock. The epoch stays the same on a renewal and rises by exactly 1 on a takeover, counted from the lease the taker read. A first lease (no stored record anywhere) has epoch 1. A hub whose own LEASE store is empty or behind (a new hub, a recreated bucket, a healed partition) accepts a valid lease with any higher epoch than it holds (fencing needs the epoch to rise, not to rise by one on every hub), and from then on applies the renewal and +1 rules to it. The catch-up applies only when the hub holds no lease for the role or its stored lease has expired or is void, and never by more than 1024 epochs past what the hub holds (an empty store counts as 0), so no holder can pin the epoch near its maximum; a void lease (revoked holder) is replaced by the next valid put at its epoch + 1 as usual. The same holder as a fresh stored lease may also raise its own epoch (it fences itself after reading a higher epoch elsewhere, e.g. its fail-back after a healed partition), which closes the gap where its own store refused it; while the stored lease is fresh, only its holder's renewal or a +1 takeover by a more preferred hub replaces it (a store cannot tell 'behind' from 'skipped', so a jump never displaces a live holder; after a partition heals, the losing side's holder steps down on reading the higher epoch, its lease expires, and the catch-up follows). A revoked holder's lease is void at once (1.8): the next valid put by any allowed node takes over with epoch + 1 without waiting.
- **Hub to hub** (step 5's question, lead decision 2026-12-26):
  - **Leases of the other roles.** For every role except `hub`, one hub decides each `lease.put`: the first in the ScopeRecord's hub order that answers.
    - A hub that is not first forwards the signed record to the first one as a `lease.put` with the header `Thalmesh-Forwarded-By: <its node id>`, waits up to 1 s, takes over the lease that hub then holds, and passes its answer on. Before that it checks the lease as for its own store, so junk is not forwarded. It says yes only if its own store holds the lease afterwards. A hub that does not answer counts as unreachable until it is read again, and the next one in the order decides.
    - A forwarded put is never forwarded again. A hub that gets one while a hub before it is reachable in its own view refuses it with a reason that ends in "try again". So hubs with different ScopeRecords cannot send a put in a circle. The header only stops forwarding, so it needs no trust.
    - Every 10 s each hub reads these leases from every other hub with `lease.get`. After a start it decides a role only once it has the roster of every hub that answers in full and has read the role from them (normally within about a minute). A hub that does not answer within 3 s counts as unreachable in that round. Hubs only read leases; none accepts one as a copy that somebody sends.
    - **Which lease stands when two hubs held different ones**, the same on every hub: a lease that verifies now wins over a void one; then one that is not over wins over one that is (over: `renewed_at` is 12 minutes old, 10 plus the 2 a holder's clock may be behind); then the higher epoch; then, for one holder, the later `renewed_at`; and for two holders at one epoch, the one whose node id sorts first (by bytes). The loser learns it at its next renewal, which is refused. "Over" depends on the hub's clock: when two hubs' clocks are N seconds apart, they can prefer different leases for N seconds near the end of one, and then agree. A lease read from another hub may be at most 1024 epochs ahead of one that this hub stored within the last 10 minutes, and at most 1,000,000 ahead when it holds none, a void one, or one that has not changed for 10 minutes.
    - **Age:** the 10 minutes of such a lease count from the time this hub stored it, but end at the latest 12 minutes after its `renewed_at`. So a copied lease hardly outlives the original, and a hub does not end a lease before its holder does while the holder's clock is at most 2 minutes behind the hub's.
  - **A stored time ahead of the hub's clock** (by more than 2 minutes, after the clock was set back; every role): the 10 minutes count from when the hub first looks at the lease.
  - **Path:** a hub's NodeRecord gains `peer_nats_user` (an nkey public, hubs only, additive in roster.proto). Every other hub of the scope renders it as a user with `allowed_connection_types: [WEBSOCKET]` and only the four hub API subjects plus its own `_INBOX_<hub node id>.>`. Hub services dial their peers' app WebSocket URLs (`wss://`) with it, verifying the peer against the scope's pinned hub CA: a hub with a peer seed configured and no peer CA file refuses to start its peer loop (and says so), never falling back to the system trust store. Fail-back of the hub role (lead decision 2026-12-26, instead of a readiness record): **the holder never yields**. A more preferred hub (earlier in the ScopeRecord's hub order) takes the role back itself, with a takeover put at epoch + 1 while the holder's lease is still fresh; hubs accept such a put only when its holder is more preferred than the stored holder and every other lease rule holds. So the takeover itself is the proof of readiness: a hub without a working lease path (no local agent, agent down, puts refused for skew) cannot take over and the role stays where it is. A preferred hub tries fail-back only after it has held a fresh accepted lease.sign round trip and its own hub API has been up for one full interval, and backs off exponentially after a takeover that did not reach every answering hub. The old holder steps down when it reads a higher epoch. The hub's node user stays LEAFNODE only; the peer seed lives in hub settings on the hub host, like the other hub service keys.
  - **Signer:** a LeaseRecord is signed by the holder's identity key, which only the node agent holds. The hub service asks its host's agent with a local request `local.v1.ctl.lease.sign` (`LeaseRecord` → `SignedRecord`, additive). The agent signs only LEASE records with its own scope and node id as holder and, here, only the role `hub`, if its NodeRecord allows it (other roles: 2.4). It sets `renewed_at_unix_ms` from its own clock and answers only the local user `hub`, a local client of its own. No component ever reads the identity key file, and the agent offers no general signing request.
- Hub-internal streams (HISTORY, the app cache, mirrors of scope state) also live in `<scope>-hub` and are step 5's own.

### 3.4 Node-side buckets (AGENT account, node server; step 4)
All buckets are created with `allow_rollup_hdrs: false`. OUTBOX entries are removed by purging the key, not deleting it, so settled entries leave no delete markers behind.
| Bucket | Key | Value |
|---|---|---|
| `OUTBOX` | `<scope>.<envelope_id hex>` | Envelope bytes + destination, first sent, last sent, deadline, attempts |
| `OUTBOX_SEQ` | `<scope>.<lane>` | last assigned seq |
| `OUTBOX_IDEM` | `<scope>.<sha256(idempotency key) hex>` | envelope_id + seq of the first send (7 d) |
| `INBOX` | `<scope>.<sender node>.<envelope_id hex>` | filed_at, lane, seq, the signer's key id, and the Body until it has reached LOCAL_IN; afterwards only the marker (CHANGE from subjects.yaml's `<node>/<hex>`: dots allow wildcard watches, and the scope is part of the key) |
| `LANES` | `<scope>.<sender node>.<lane>` | floor + recorded skips |
| `ROSTER_<scope>` | as ROSTER | local verified copy |
| `LEASES` | `<scope>.<role>` | the highest lease seen, as signed (2.4) |

Resend rule: the same bytes go out each time, until ACKED or the deadline (7 d; 10 min for Once).
- **Backoff:** the first resend comes after 10 min, then the interval doubles up to 6 h, which is about 35 copies in 7 days instead of 1000.
- **Kick:** any sign of life from the destination node resets its interval to 10 min and resends at once. Signs of life: an ack or Body from it, or a new EpochKeyRecord of it in the roster (which every live node publishes daily).
- There is no park state. Once requests keep the plain 10 min deadline and are not resent.

## 4. Hub ⇄ roster and config (step 5)
- A **pure generator:** `Render(RosterSnapshot[] per scope, HubSettings) -> nats-server.conf text`, with golden tests, plus a CLI `thalmesh-hub config render`.
  - HubSettings is host-local: server name, listen ports, TLS cert/key/CA paths, WebSocket port, store dir.
  - Ports are not in the roster. Hub URLs in NodeRecords are what nodes dial.
- **Accounts:** one per scope this host is a hub for, named by the scope id. No LOCAL on hub servers. A scope that is not configured cannot be carried, by construction.
- **Users per scope account,** one per valid NodeRecord, by nkey. Permissions are generated, never hand-written. Every JetStream API permission below is granted twice, as `$JS.API...` and as `$JS.hub-<hub node id>.API...`: apps call the first form directly, and calls from nodes arrive over the leaf in the domain form, which the server checks before mapping it (shown by the loopback test in hub/). Both forms carry exactly the same consumer and stream names, never a wider wildcard.
  - publish: `{scope}.node.*.in`, `{scope}.role.*.in`;
  - for the node's own consumer: `$JS.API.CONSUMER.MSG.NEXT.MAIL.mb-<mailbox>`, `$JS.API.CONSUMER.INFO.MAIL.mb-<mailbox>`, `$JS.ACK.MAIL.mb-<mailbox>.>`;
  - for each allowed role: the same three for `role-<role>`;
  - publish on `{scope}.hub.roster.put`, `{scope}.hub.roster.get`, `{scope}.hub.lease.put`, `{scope}.hub.lease.get`; subscribe `{scope}.hub.roster.watch`;
  - **no** `$KV.>` and no DIRECT.GET or STREAM APIs of any kind;
  - subscribe: `_INBOX_<mailbox>.>` (each user sets that inbox prefix), plus the watch subject above;
  - plus, for nodes (not apps), the leaf permissions they need.
- **One inbox namespace:** node mailboxes, admin key id hex and the node ids of hubs with a peer user all name `_INBOX_<x>.>` prefixes, so they form one N4 namespace: a node whose mailbox equals another node's mailbox, an admin key id hex or a peer hub's node id, and a hub whose node id equals an admin key id hex, is a claim conflict (every claimant out). Approvers pre-check the same.
- **Admin users** have an nkey (AdminRecord gains `nats_user`, additive) and only the four hub API subjects plus their own `_INBOX_<admin key id hex>.>`. They hold no KV or stream rights. The hub service has two users, because nats-server refuses one nkey in two accounts: `service_user` in the scope account (MAIL management, serving the hub API) and `state_user` in `<scope>-hub` (ROSTER, LEASE, hub-internal streams). Both nkeys come from hub settings, never from the roster.
- **Connection types:** nodes `LEAFNODE` only; apps `WEBSOCKET` only; admins `WEBSOCKET` (over `wss://`, so an approver need not sit at a hub) and `STANDARD` (on the hub host); the hub service `STANDARD` only (`allowed_connection_types`).
- **Listeners:** the leaf and WebSocket listeners require TLS unless bound to loopback; the renderer refuses anything else. Wave 1 does no client-certificate verification (nkeys authenticate), so the renderer writes no `verify` and the docs make no such claim.
- **Apps** connect over WebSocket (`wss://`, private CA) with the same per-user permissions as nodes. Apps have no leaf.
- **Reload:**
  - the hub service watches its own ROSTER bucket in `<scope>-hub`;
  - on a change in any valid record, it renders the config, writes it atomically, and signals the hub server to reload (`nats-server --signal reload=<pid>`);
  - it never restarts the server for a roster change;
  - then it creates or deletes `mb-*` and `role-*` consumers, and purges on revocation;
  - **after a reload that removed users,** it kicks every leaf connection of the affected scope accounts: `$SYS.REQ.SERVER.<server id>.LEAFZ` (filtered by account) to list them, then `$SYS.REQ.SERVER.<server id>.KICK` for each connection id. nats-server does not close a removed user's live leaf on reload, so the kick is what disconnects a revoked node; the honest nodes reconnect at once, and the reload's new config refuses the revoked nkey. For this the hub service has a **third user, `system_user`,** in the system account `SYS`, with only the LEAFZ and KICK requests and its own `_INBOX_` (nkey from hub settings, never from the roster).
- **Bootstrap:** the first config is rendered from a roster snapshot file, because the bucket does not exist yet. The hub service creates `MAIL` (scope account) and `ROSTER` and `LEASE` (`<scope>-hub`) idempotently on start.
- **Test,** in step 5's suite and a must for merge: a server rendered for scope A has no account, user or subject of scope B.
- **Account names:** the renderer refuses a scope id whose `<id>-hub` equals another configured scope id.
- **One nkey, one user, on the whole host:** nats-server refuses a config with a duplicate nkey in any two accounts, and a refused reload leaves the old config running. So the verifier refuses at put a NodeRecord, AdminRecord or peer user whose nkey any stored record of another scope this hub serves names, counted or not (superseded and root-revoked admins included), or that is a hub service key, and the renderer drops such a record and logs it rather than writing a config the server refuses.
- **A reload counts only once it took effect:** the hub service checks a new config with `nats-server -t -c <file>` before it signals, and after the signal waits for VARZ `config_load_time` to change before it kicks. A refused or unconfirmed reload is retried, never recorded as applied.
- **Abuse tests,** also a must for merge, against a real nats-server (tests fail, never skip, when the binary is missing): a node cannot wipe or overwrite ROSTER or LEASE, whether by a rollup header, by a JetStream reply aimed at `$KV.*`, or by a hub API reply aimed at a non-`_INBOX_` subject; a node cannot pull from or ack on another node's consumer; a node cannot write another node's epoch key through `roster.put`. Each assert checks a permission error, not a timeout. How: over a leaf, an honest node's own server silently withholds what the hub's permissions forbid, so node abuse is tested as a malicious spoke speaking raw leaf protocol (nkey-signed CONNECT, LMSG) and asserts the hub's `-ERR 'Permissions Violation'` and the closed link; app abuse is tested over WebSocket and asserts a PermissionsViolation.
- **Revocation test,** in step 5's suite, a must for merge (condition of C1): a node connected with its nkey and pulling its mailbox gets a RevocationRecord. The hub service regenerates the config and reloads the running server. Then the revoked nkey's connection is closed, a new connection with it is refused, its `mb-<mailbox>` consumer is gone and its MAIL subject purged. Another node, kicked with every other leaf, reconnects within seconds and pulls everything that was in its mailbox before and during the reload, with no mail lost; an app over `wss://` carries on undisturbed. The test fails, never skips, and a negative control with a kicker that does nothing must make it fail. (D644: nats-server 2.15.4 keeps a removed user's live leaf open across a reload.)

## 5. Go bus contract (step 6, the Go host client)
- **Package:** a `thalmesh` package next to the host client's existing bus (its name is the implementer's choice). The interface:
  ```go
  type Bus interface {
      // Send files the message durably (agent OUTBOX) and returns its id; it never waits for delivery.
      Send(ctx context.Context, m Outgoing) (SendResult, error)
      // State reports where one envelope is (queued, published, acked, expired, dropped).
      State(ctx context.Context, scope string, id EnvelopeID) (EnvelopeState, error)
      // Subscribe delivers verified, deduplicated Bodies of the given kinds through a durable consumer named
      // durable; a handler error leaves the message unacked for redelivery.
      Subscribe(ctx context.Context, durable string, scope string, kinds []string, h func(context.Context, Incoming) error) (Subscription, error)
      // Call sends a request and waits for the Body whose re is the request's id.
      Call(ctx context.Context, m Outgoing, timeout time.Duration) (Incoming, error)
      Status(ctx context.Context) (Status, error)
  }
  ```
- **Types:**
  - `Outgoing{Scope, Kind, To (Mailbox|Role), Lane, Unordered, Once, ExpiresAt, Re, Class, From Sender, Test, Payload proto.Message}`;
  - `Incoming{Body *thalmeshv1.Body, Payload proto.Message (from kinds.Decode), SenderNode string}`.
- **Implementation:** nats.go on LOCAL only, speaking section 2 exactly. No crypto, no scope policy (the agent enforces it), no knowledge of hubs.
- **Transport switch:**
  - per kind, values `matrix | nats | both`;
  - the default for every kind is `matrix`, and a missing or unreadable switch file means `matrix`;
  - `both` sends on both and receives from both, deduplicating by kind-specific id. The implementer defines the mapping and marks it OPEN where unclear.
  - With the default, the NATS code is not even connected: no dial, no goroutine.
  - The switch's file and location are the implementer's choice, inside the host client's config dir.
- **Merge rule:** nothing in the host client merges that changes behaviour with the switch at its default. Each PR states how that was checked.
- Typed kinds only (5.1). Wave 1 wires the contract and one kind end to end against a fake agent; more kinds follow as additive thalmesh-messaging PRs.

### 5.1 Kinds, replies and ids (decided)
- **Typed kinds only. There is no JSON bridge kind.**
  - A host bus type travels on NATS only once it has a typed kind in thalmesh-messaging, with a JSON-to-proto converter per kind in the host client.
  - The switch refuses `nats` and `both` for a type without a kind, and falls back to `matrix` with a log line.
  - New kinds are additive PRs to thalmesh-messaging, small, in batches per group.
  - Reason: a JSON bridge would freeze the host client's JSON as the cross-language wire, which the app and the C# side would then have to parse untyped.
- **The reply on `local.v1.out` is NATS request/reply with a `thalmesh.local.v1.SendResult`,** not an empty body with an error header.
  - REJECTED carries the reason. It is final: the bus returns it to the caller at once (a revoked or unknown destination included, 2.2), and the host client does not retry it or report it as sent.
  - "No responders" or a timeout means the agent is down. The bus returns an error and the host client keeps the message in its own outbox (its existing transport) or retries.
- **envelope_id and seq are assigned by the agent. The client leaves both empty.** Do not derive envelope_id from the client's own message id. Hubs see envelope_id, and `sha256(<host>-<epoch>-<seq>)` can be computed by anyone who guesses host names, so it would tie mail to a host.
  - Idempotency: the client sends its own message id in the request header `Thalmesh-Idempotency-Key`.
  - The agent keeps key → (envelope_id, seq) in bucket `OUTBOX_IDEM` (key `<scope>.<sha256(idempotency key) hex>`, 7 days).
  - The agent answers a repeat with the same SendResult and files nothing new.
  - Step 4 implements this.
- **Dedup across transports in mode `both`:** thalmesh-messaging gains an additive `Body` field `origin_id` (string, field 17): the sending client's own message id, opaque to the agent and the hubs. It travels inside the seal, so hubs and the relay never see it. A receiver in mode `both` dedups the two transports on (sender node, origin_id). The agent copies it unchanged and never uses it for its own dedup, which stays on envelope_id. The host client's PR adds the field.
- **The client's own send time:** an additive `Body` field `origin_sent_at_unix_ms` (int64, field 18), set by the sending client when it enqueues, carried inside the seal like `origin_id` and copied unchanged by the agent. It is for display only (an item's time equals its Matrix copy's after an outbox wait); no receiver rule, expiry or dedup ever reads it. The agent's `sent_at_unix_ms` stays the rule clock.
- **Pinned kinds over NATS:** the host switch names a pinned node per audience (`nats.pins`); a pinned kind is accepted over NATS only when the sender node is the audience's pinned node and still holds the role in the verified roster. Without a pin it is refused as unpinned. Move and work kinds stay on Matrix in wave 1.
- **The space of a host-to-assistant message is its scope** (lead decision, 2026-12-26): a receiver that keeps per-space personas takes the space from the scope the envelope arrived in, never from a field in Sender. Sender gains no space field; one scope maps to one space in the receiver's config, and an envelope from a scope with no mapped space is dropped and counted. A host-to-assistant kind that needs a space (the assistant kinds: ask, note, answer) travels on NATS only for a scope that maps to exactly one space; for any other scope the switch refuses `nats` and `both` for it and keeps Matrix, with a log line. The receiver fills the space from that mapping and the title from `Sender.name`, so a NATS copy and its Matrix copy produce the same item (step 6's question about a `Sender.group` field: decided against, 2026-12-26).
- **Scope and destination per audience come from the host client's config.** An audience with no scope or destination configured means nats is off for it, whatever the switch says.

## 6. App (step 9)
- The app is a node of kind APP in each scope it is enrolled in, with its own identity key (Secure Enclave), nkey, mailbox and epoch keys. It is approved through 1.7. Whether the app can be an approver is OPEN.
- It connects with nats.swift over `wss://` to the hub URLs from its roster's ScopeRecord, in order, falling through on failure. It pulls `mb-<mailbox>` and flushes acks before it suspends.
- Seal and open come from step 3's Swift library, CryptoKit underneath. Rules 7-10 come from `TMReceiverRules`/`TMLaneTracker`.
- The client library lives in `client/swift` (package `ThalmeshClient`). It opens through `ThalmeshIdentity` (`identity/swift`) and keeps no second seal implementation. The repository root's `Package.swift` exports both `ThalmeshIdentity` and `ThalmeshClient` for apps. It loads a paired scope from the scope file that pairing writes (`<state>/scopes/<scope>.json`), including `ca_file`.
- **Sending from the app:**
  - an app OUTBOX in its own store with the same resend rule;
  - lanes per conversation;
  - the app publishes straight to the destination's mailbox subject on the hub.
- **Two scopes:** two connections and two rosters. Nothing crosses between them in the app except the merged display.

## 7. Open points, in one list
1. Attachments over 64 KiB (no envelope above the 64K bucket in wave 1).
2. epoch_key_id in clear (accepted for v1).
3. App as an approver, and who may add admins without the root.
4. (closed: AdminRecord gains `nats_user`; admins write only through the hub API.)
5. Linked hubs and mirrors of scope state between hubs.
6. Lease vs probe for fail-back in wave 1.
7. MAIL size limits, to tune after measurement.
8. Which host bus types get typed kinds first (typed only is decided, 5.1).
9. Approval for a scope restricted to one terminal (key custody only, for now).

## 8. Changes from the original design (confirmed)
- **C1:** static nkey users from the roster instead of JWTs and nsc (1.7). Condition: the revocation test in section 4.
- **C2:** two nats-servers on a hub host, node server and hub server (3.1).
- **C3:** the app is always a node of its own, never a LOCAL client (2.1).
- **C4:** INBOX key `<scope>.<node>.<hex>` instead of `<node>/<hex>` (3.4).
