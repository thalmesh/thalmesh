using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Identity;

/// <summary>What step 3's Open returns: the Body and its signer's node, or the receiver rule that failed.</summary>
public sealed record OpenResult(Body? Body, string SignerNode, string Reject)
{
    /// <summary>A failed open.</summary>
    public static OpenResult Rejected(string reason) => new(null, string.Empty, reason);
}
