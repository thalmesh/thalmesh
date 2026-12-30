using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Identity;

/// <summary>
/// What step 3's Open returns: the Body, its signer's node and the key id of the identity key that
/// signed it (32 lower-case hex digits), or the receiver rule that failed.
/// </summary>
public sealed record OpenResult(Body? Body, string SignerNode, string SignerKeyId, string Reject)
{
    /// <summary>A failed open.</summary>
    public static OpenResult Rejected(string reason) => new(null, string.Empty, string.Empty, reason);
}
