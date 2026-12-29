using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// Verifies a roster record before the hub stores it, by the contract's rules (section 1.4): the ScopeRecord and
/// AdminRecords under the pinned root; NodeRecords under a valid admin only; RevocationRecords under the root or a
/// valid admin, never naming the root, with nats_user and mailbox matching the revoked NodeRecord; an EpochKeyRecord
/// under the identity key of a valid NodeRecord of the same node, not from the future; a SchedulerClaim under a stored admin key. Shapes are checked too, so a
/// stored record can always be rendered. Which stored records count is the identity library's decision, at evaluation.
/// </summary>
public sealed class RecordVerifier : IRecordVerifier
{
    /// <summary>Clock skew allowed on self-asserted timestamps.</summary>
    public static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    private readonly string scope;
    private readonly byte[] root;
    private readonly TimeProvider clock;
    private readonly IHostUsers host;

    /// <summary>Creates a verifier for a scope with its pinned root public key (SEC1, 65 bytes).</summary>
    public RecordVerifier(string scope, byte[] rootPublicKey, TimeProvider? clock = null, IHostUsers? host = null)
    {
        this.scope = scope;
        root = rootPublicKey;
        this.clock = clock ?? TimeProvider.System;
        this.host = host ?? HostUsers.None;
        RootKeyId = Convert.ToHexStringLower(P256.KeyId(rootPublicKey));
    }

    /// <inheritdoc />
    public string RootKeyId { get; }

    /// <inheritdoc />
    public RosterState NewState() => new(scope, root, clock);

    /// <inheritdoc />
    public VerifyResult Verify(SignedRecord s, RosterState state)
    {
        if (s.Signature is null || s.Signature.Algorithm != SignatureAlgorithm.EcdsaP256Sha256 || s.Signature.KeyId.Length != 16)
        {
            return VerifyResult.No("missing or unknown signature");
        }

        if (s.CalculateSize() > (PutPrecheck.IsSmall(s.Type) ? PutPrecheck.MaxSmallRecordBytes : PutPrecheck.MaxRecordBytes))
        {
            return VerifyResult.No("record too large");
        }

        if (SignedEnvelope.HasUnknownFields(s))
        {
            return VerifyResult.No("unknown fields in the SignedRecord envelope");
        }

        try
        {
            var v = s.Type switch
            {
                RecordType.Scope => VerifyScope(s),
                RecordType.Admin => VerifyAdmin(s),
                RecordType.Node => NodeRules.Verify(s, state, scope, this),
                RecordType.EpochKey => VerifyEpoch(s, state),
                RecordType.Revocation => RevocationRules.Verify(s, state, scope, this),
                RecordType.SchedulerClaim => ClaimRules.Verify(s, state, scope, this),
                _ => VerifyResult.No($"record type {s.Type} is not a roster record"),
            };

            // As strict as evaluation: a record that Load rejects must not take the place of one that counts.
            return v.Ok && !RosterRecords.IsWellFormed(s) ? VerifyResult.No("record does not decode") : v;
        }
        catch (InvalidProtocolBufferException)
        {
            return VerifyResult.No("record does not decode");
        }
    }

    /// <inheritdoc />
    public bool SignedBy(SignedRecord s, ReadOnlySpan<byte> point) =>
        s.Signature is not null && IdentityPublicKey.TryParse(point, out var key) && VerifiedRecord.TryVerify(s, key, out _);

    /// <summary>True when the record is signed by the root key.</summary>
    internal bool SignedByRoot(SignedRecord s) => SignedBy(s, root);

    /// <summary>
    /// True when the record is signed by a key the roster names: an admin key of a stored AdminRecord (revoked or
    /// not), or a node identity key of a stored NodeRecord. Validity is decided at evaluation.
    /// </summary>
    internal bool SignedByKnownKey(SignedRecord s, RosterState state, bool nodeKey) => SignerRefusal(s, state, nodeKey) is null;

    /// <summary>
    /// Null when a key the roster names signed the record; else <see cref="Refusals.UnknownSigner"/> when no stored
    /// record names the key (another record may still bring it), or <see cref="Refusals.BadSignature"/>.
    /// </summary>
    internal string? SignerRefusal(SignedRecord s, RosterState state, bool nodeKey)
    {
        var id = RosterState.Hex(s.Signature.KeyId);
        byte[]? point = nodeKey
            ? state.NodeRecordsWithKey(id).FirstOrDefault()?.IdentityPublicKey.ToByteArray()
            : state.Admins.TryGetValue(id, out var a) ? a.Record.AdminPublicKey.ToByteArray() : null;
        return point is null ? Refusals.UnknownSigner : SignedBy(s, point) ? null : Refusals.BadSignature;
    }

    /// <summary>True when the nkey is already a user in another scope this hub serves, or a hub service key.</summary>
    internal bool UsedElsewhere(string nkey) => host.UsedElsewhere(scope, nkey);

    private VerifyResult VerifyScope(SignedRecord s)
    {
        var r = ScopeRecord.Parser.ParseFrom(s.Record);
        if (r.Scope != scope || !r.RootPublicKey.Span.SequenceEqual(root) || r.Hubs.Any(h => !Roster.Tokens.IsToken(h))
            || r.Hubs.Distinct().Count() != r.Hubs.Count)
        {
            return VerifyResult.No("scope, root key or hub list does not match (or a hub is listed twice)");
        }

        return SignedByRoot(s) ? VerifyResult.Yes($"scope.{r.Version}") : VerifyResult.No("not signed by the scope root");
    }

    private VerifyResult VerifyAdmin(SignedRecord s)
    {
        var r = AdminRecord.Parser.ParseFrom(s.Record);
        if (r.Scope != scope || !P256.IsPoint(r.AdminPublicKey.Span) || !r.KeyId.Span.SequenceEqual(P256.KeyId(r.AdminPublicKey.Span)))
        {
            return VerifyResult.No("scope, admin key or key id is not valid");
        }

        if (r.AdminPublicKey.Span.SequenceEqual(root))
        {
            return VerifyResult.No("the root cannot also be an admin");
        }

        if (r.NatsUser.Length > 0 && (!Roster.Tokens.IsNatsUser(r.NatsUser) || UsedElsewhere(r.NatsUser)))
        {
            return VerifyResult.No("nats_user is malformed or a user elsewhere on this hub");
        }

        return SignedByRoot(s) ? VerifyResult.Yes("admin." + RosterState.Hex(r.KeyId)) : VerifyResult.No("not signed by the scope root");
    }

    private VerifyResult VerifyEpoch(SignedRecord s, RosterState state)
    {
        var r = EpochKeyRecord.Parser.ParseFrom(s.Record);
        if (r.Scope != scope || !Roster.Tokens.IsToken(r.NodeId) || !P256.IsPoint(r.PublicKey.Span)
            || !r.EpochKeyId.Span.SequenceEqual(P256.EpochKeyId(r.PublicKey.Span)))
        {
            return VerifyResult.No("scope, node id, epoch public key or epoch key id is not valid");
        }

        if (r.CreatedAtUnixMs > (clock.GetUtcNow() + Skew).ToUnixTimeMilliseconds())
        {
            return VerifyResult.No("created_at is more than 2 minutes ahead");
        }

        // Only the identity key a stored NodeRecord names for this same node id (revoked or not) signs its epochs.
        var signer = RosterState.Hex(s.Signature.KeyId);
        var carriers = state.NodeRecordsWithKey(signer).Where(n => n.NodeId == r.NodeId).ToList();
        if (carriers.Count == 0)
        {
            return VerifyResult.No(Refusals.UnknownSigner); // no stored NodeRecord names this key for this node (yet)
        }

        return carriers.Any(n => SignedBy(s, n.IdentityPublicKey.Span))
            ? VerifyResult.Yes($"epoch.{r.NodeId}.{signer}")
            : VerifyResult.No(Refusals.BadSignature);
    }
}
