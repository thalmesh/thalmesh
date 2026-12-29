using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>Decides whether the hub may store a roster record, and under which ROSTER key.</summary>
public interface IRecordVerifier
{
    /// <summary>The hex key id of the scope's pinned root.</summary>
    string RootKeyId { get; }

    /// <summary>An empty roster state anchored at the scope root.</summary>
    RosterState NewState();

    /// <summary>Verifies a record against the current roster.</summary>
    VerifyResult Verify(SignedRecord record, RosterState state);

    /// <summary>True when the record's signature is by the given SEC1 public key.</summary>
    bool SignedBy(SignedRecord record, ReadOnlySpan<byte> point);
}
