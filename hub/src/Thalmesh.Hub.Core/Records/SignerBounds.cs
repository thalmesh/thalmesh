using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The per-signer storage bounds of contract 3.3: nothing signed by a key with a stored root revocation is stored
/// (root revocations are permanent, so it can never count again), and an admin key without one may make the store
/// keep at most <see cref="Cap"/> NodeRecords, as many RevocationRecords and as many SchedulerClaims (conflicts count; twins are never stored).
/// The root has no cap.
/// </summary>
public static class SignerBounds
{
    /// <summary>The most NodeRecords, and separately RevocationRecords and SchedulerClaims, one admin key may have stored.</summary>
    public const int Cap = 1024;

    /// <summary>The refusal reason for a put past the cap.</summary>
    public const string CapReason = "signer_cap";

    /// <summary>A refusal reason for a record that would be newly stored, or null when it may be.</summary>
    public static string? Check(SignedRecord s, RosterState state, string rootKeyId)
    {
        var signer = RosterState.Hex(s.Signature.KeyId);
        if (signer == rootKeyId)
        {
            return null;
        }

        if (state.RootRevoked(signer))
        {
            return "signer key is revoked by the root";
        }

        var stored = s.Type switch
        {
            RecordType.Node => state.StoredBy(signer).Nodes,
            RecordType.Revocation => state.StoredBy(signer).Revocations,
            RecordType.SchedulerClaim => state.StoredBy(signer).Claims,
            _ => 0,
        };
        return stored >= Cap ? CapReason : null;
    }
}
