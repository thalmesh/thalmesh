using System.Security.Cryptography;
using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Wire;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Pairing;

/// <summary>The approver side of one pairing.</summary>
public sealed class Approval
{
    private Approval(byte[] commitment, JoinChallenge challenge)
    {
        Commitment = commitment;
        Challenge = challenge;
    }

    /// <summary>The stored commitment C.</summary>
    public byte[] Commitment { get; }

    /// <summary>The challenge sent to the device.</summary>
    public JoinChallenge Challenge { get; }

    /// <summary>
    /// Stores C and builds the challenge from a fresh nonce, the key id of the scope root the device will be
    /// enrolled under, and the key id of the approving admin, which will sign the bundle.
    /// </summary>
    public static Approval Begin(byte[] commitment, KeyId root, KeyId admin)
    {
        if (commitment.Length != 32)
        {
            throw new PairingException("commitment must be 32 bytes");
        }

        var challenge = new JoinChallenge
        {
            ApproverNonce = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(PairingCode.NonceLength)),
            RootKeyId = ByteString.CopyFrom(root.Span),
            AdminKeyId = ByteString.CopyFrom(admin.Span),
        };
        return new Approval((byte[])commitment.Clone(), challenge);
    }

    /// <summary>
    /// Refuses <paramref name="request"/> unless it opens the commitment; otherwise parses it and returns
    /// it with the SAS to show. Nothing is signed before the human confirms.
    /// </summary>
    public (JoinRequest Request, string Sas) Finish(byte[] request)
    {
        if (!CryptographicOperations.FixedTimeEquals(PairingCode.Commitment(request), Commitment))
        {
            throw new PairingException("request does not match the commitment");
        }

        if (!StrictUtf8.TryParse(JoinRequest.Parser, request, WireSchemas.JoinRequest, out var parsed))
        {
            throw new PairingException("request does not parse");
        }

        JoinRequestRules.Check(parsed);
        return (parsed, PairingCode.Sas(request, Challenge));
    }
}
