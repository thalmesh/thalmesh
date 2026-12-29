using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The bound per signer on what one copy keeps (contracts 3.3): an admin key without a root revocation may make it
/// keep at most <see cref="PerType"/> NodeRecords, as many RevocationRecords and as many SchedulerClaims (conflicts count; a twin of a stored
/// record lands on its key and takes no place); the root has no cap. A record past the bound is refused with reason
/// signer_cap. Scope and Admin records come from the root only, so no admin can add those at all.
/// </summary>
internal sealed class SignerCap
{
    /// <summary>The most NodeRecords, and separately RevocationRecords and SchedulerClaims, one admin key may make a copy keep.</summary>
    public const int PerType = 1024;

    private readonly Dictionary<(KeyId Signer, RecordType Type), int> counts = [];
    private readonly KeyId root;

    /// <summary>Counts what stored already holds per signer and capped type.</summary>
    public SignerCap(RootKey root, IEnumerable<SignedRecord> stored)
    {
        this.root = root.PublicKey.KeyId;
        foreach (var record in stored)
        {
            if (Slot(record) is { } slot)
            {
                counts[slot] = counts.GetValueOrDefault(slot) + 1;
            }
        }
    }

    /// <summary>Takes a place for record if its signer has one left; false means refuse it (signer_cap).</summary>
    public bool TryTake(SignedRecord record)
    {
        if (Slot(record) is not { } slot)
        {
            return true;
        }

        var held = counts.GetValueOrDefault(slot);
        if (held >= PerType)
        {
            return false;
        }

        counts[slot] = held + 1;
        return true;
    }

    /// <summary>Gives back the place <see cref="TryTake"/> took for record (its put failed).</summary>
    public void Release(SignedRecord record)
    {
        if (Slot(record) is { } slot && counts.GetValueOrDefault(slot) > 0)
        {
            counts[slot]--;
        }
    }

    private (KeyId, RecordType)? Slot(SignedRecord record) =>
        record.Type is RecordType.Node or RecordType.Revocation or RecordType.SchedulerClaim
        && record.Signature is not null
        && KeyId.TryFromBytes(record.Signature.KeyId.Span, out var signer)
        && signer != root
            ? (signer, record.Type)
            : null;
}
