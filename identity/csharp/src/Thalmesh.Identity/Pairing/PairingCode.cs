using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Pairing;

/// <summary>
/// The commit-then-reveal pairing code (contracts 1.7, SPEC.md section 5). The device first shows only
/// C = SHA-256("thalmesh.v1.join-commit" || 0x00 || R); the approver answers with a challenge; only then
/// does the device reveal R, and both show the six digits of SAS(R, approver_nonce, root_key_id,
/// admin_key_id).
/// </summary>
public static class PairingCode
{
    /// <summary>Context of the commitment.</summary>
    public const string CommitContext = "thalmesh.v1.join-commit";

    /// <summary>Context of the short authentication string.</summary>
    public const string SasContext = "thalmesh.v1.SAS";

    /// <summary>The signature context of a SignedJoinBundle.</summary>
    public const string BundleContext = "thalmesh.v1.JoinBundle";

    /// <summary>The length of device_nonce and approver_nonce.</summary>
    public const int NonceLength = 16;

    /// <summary>Returns C for the serialized JoinRequest <paramref name="request"/>.</summary>
    public static byte[] Commitment(ReadOnlySpan<byte> request) => HashWithContext(CommitContext, request);

    /// <summary>
    /// The six digits both sides show:
    /// u32be(SHA-256("thalmesh.v1.SAS" || 0x00 || r || approver_nonce || root_key_id || admin_key_id)[0:4]) mod 10^6,
    /// zero-padded, over the challenge this side sent or received.
    /// </summary>
    public static string Sas(ReadOnlySpan<byte> request, JoinChallenge challenge)
    {
        byte[] input = [.. request, .. challenge.ApproverNonce, .. challenge.RootKeyId, .. challenge.AdminKeyId];
        var hash = HashWithContext(SasContext, input);
        var digits = BinaryPrimitives.ReadUInt32BigEndian(hash) % 1_000_000;
        return digits.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Checks the lengths of a challenge's fields.</summary>
    internal static void CheckChallenge(JoinChallenge challenge)
    {
        if (challenge.ApproverNonce.Length != NonceLength
            || challenge.RootKeyId.Length != KeyId.Length
            || challenge.AdminKeyId.Length != KeyId.Length)
        {
            throw new PairingException("bad challenge");
        }
    }

    private static byte[] HashWithContext(string context, ReadOnlySpan<byte> message)
    {
        byte[] input = [.. Encoding.ASCII.GetBytes(context), 0, .. message];
        return SHA256.HashData(input);
    }
}
