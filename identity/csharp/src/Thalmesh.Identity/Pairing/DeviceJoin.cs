using System.Security.Cryptography;
using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Identity.Wire;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Pairing;

/// <summary>
/// The device side of one pairing, kept in a 0600 file under the tool's state dir between its steps (the
/// file is the caller's).
/// </summary>
public sealed class DeviceJoin
{
    private JoinChallenge? challenge;

    private DeviceJoin(JoinRequest request, byte[] raw)
    {
        Request = request;
        Raw = raw;
        Commitment = PairingCode.Commitment(raw);
    }

    /// <summary>The request.</summary>
    public JoinRequest Request { get; }

    /// <summary>R, exactly as revealed.</summary>
    public byte[] Raw { get; }

    /// <summary>C, shown first.</summary>
    public byte[] Commitment { get; }

    /// <summary>
    /// The one challenge this R answered, kept by <see cref="Reveal"/> and to be persisted by the caller with
    /// the pending state; <see cref="Complete"/> accepts only a bundle signed by its admin under its root.
    /// Null before <see cref="Reveal"/>.
    /// </summary>
    public JoinChallenge? Challenge => challenge?.Clone();

    /// <summary>
    /// Builds R with a fresh device nonce and its commitment. The identity key, NATS user and mailbox are
    /// made by the caller beforehand.
    /// </summary>
    public static DeviceJoin Create(JoinRequest request)
    {
        var copy = request.Clone();
        copy.DeviceNonce = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(PairingCode.NonceLength));
        return For(copy);
    }

    /// <summary>Builds a join for a request that already has its device nonce (resuming a pending join, and the test vectors).</summary>
    public static DeviceJoin For(JoinRequest request)
    {
        JoinRequestRules.Check(request);
        return new DeviceJoin(request, request.ToByteArray());
    }

    /// <summary>
    /// Takes the approver's challenge and returns R and the SAS to show. It accepts the first challenge and
    /// the same one again (a resumed pending join, with the challenge the caller stored), and refuses any
    /// other: a device that answered several could be made to show the code of a relay's root.
    /// </summary>
    public (byte[] Request, string Sas) Reveal(JoinChallenge challenge)
    {
        PairingCode.CheckChallenge(challenge);
        if (this.challenge is not null && !this.challenge.Equals(challenge))
        {
            throw new PairingException("this request already answered another challenge");
        }

        this.challenge = challenge.Clone();
        return (Raw, PairingCode.Sas(Raw, challenge));
    }

    /// <summary>
    /// Checks a SignedJoinBundle (contracts 1.7 step 7): it is signed by the admin key the challenge named,
    /// under the root the challenge named; the admin's AdminRecord inside chains to that root; the bundle's
    /// records load as a roster with a scope record; this device's node record is valid, signed by that same
    /// admin, and carries exactly its scope, node id, kind, identity key, NATS user and mailbox; and every
    /// hub of the scope record is a valid signed hub record. The plain hub_urls list is never used.
    /// </summary>
    public Joined Complete(SignedJoinBundle signed, long nowUnixMs)
    {
        if (challenge is null)
        {
            throw Refused();
        }

        if (!StrictUtf8.TryParse(JoinBundle.Parser, signed.Bundle, WireSchemas.JoinBundle, out var bundle)
            || !IdentityPublicKey.TryParse(bundle.RootPublicKey.Span, out var rootKey)
            || !rootKey.KeyId.Span.SequenceEqual(challenge.RootKeyId.Span)
            || !KeyId.TryFromBytes(challenge.AdminKeyId.Span, out var adminId)
            || !SignedByAdmin(signed, bundle, adminId))
        {
            throw Refused();
        }

        var root = new RootKey(Request.Scope, rootKey);
        var records = new[] { bundle.ScopeRecord, bundle.NodeRecord }
            .Concat(bundle.AdminRecords)
            .Concat(bundle.HubRecords)
            .OfType<SignedRecord>()
            .ToList();
        var roster = RosterLoader.Load(root, records, nowUnixMs).Roster;
        KeyId.TryFromBytes((bundle.NodeRecord?.Signature?.KeyId ?? ByteString.Empty).Span, out var nodeSigner);
        if (roster.ScopeRecord is null
            || !roster.TryGetNode(Request.NodeId, out var node)
            || !roster.IsAdmin(adminId)
            || nodeSigner != adminId
            || !Matches(node.Record))
        {
            throw Refused();
        }

        // Every hub the scope record names must come with a valid signed record; otherwise a relay could
        // strip them and leave only unsigned URLs.
        var hubs = roster.Hubs();
        if (hubs.Count == 0 || hubs.Count != roster.ScopeRecord.Hubs.Count)
        {
            throw Refused();
        }

        return new Joined(root, node, hubs);
    }

    private static PairingException Refused() => new("bundle does not enrol this device");

    /// <summary>
    /// Finds the AdminRecord for <paramref name="adminId"/> in the bundle and checks the bundle signature
    /// under its key. Whether that admin is valid under the root is checked by the roster Load that follows.
    /// </summary>
    private static bool SignedByAdmin(SignedJoinBundle signed, JoinBundle bundle, KeyId adminId)
    {
        var signature = signed.Signature;
        if (signature is null
            || signature.Algorithm != SignatureAlgorithm.EcdsaP256Sha256
            || !signature.KeyId.Span.SequenceEqual(adminId.Span))
        {
            return false;
        }

        foreach (var record in bundle.AdminRecords)
        {
            if (record.Type != RecordType.Admin || !TryAdminKey(record, out var key) || key.KeyId != adminId)
            {
                continue;
            }

            if (key.Verify(PairingCode.BundleContext, signed.Bundle.Span, signature.Value.Span))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryAdminKey(SignedRecord record, out IdentityPublicKey key)
    {
        key = null!;
        return StrictUtf8.TryParse(AdminRecord.Parser, record.Record, WireSchemas.Admin, out var admin)
            && IdentityPublicKey.TryParse(admin.AdminPublicKey.Span, out key);
    }

    private bool Matches(NodeRecord n)
    {
        var q = Request;
        return n.Scope == q.Scope && n.NodeId == q.NodeId && n.Kind == q.Kind
            && n.IdentityPublicKey.Span.SequenceEqual(q.IdentityPublicKey.Span)
            && n.NatsUser == q.NatsUser && n.Mailbox == q.Mailbox;
    }
}
