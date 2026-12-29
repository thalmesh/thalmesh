using Thalmesh.Hub.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The put checks of a SchedulerClaim, on the record alone (contract 3.3): scope, the C2 fields and a signature by a
/// stored admin key. Whether the host is a valid node and which claim counts is decided at evaluation. Every distinct
/// claim stays, under a key of its own, so no claim supersedes another in the store and arrival order changes nothing.
/// </summary>
internal static class ClaimRules
{
    public static VerifyResult Verify(SignedRecord s, RosterState state, string scope, RecordVerifier v)
    {
        var r = SchedulerClaim.Parser.ParseFrom(s.Record);
        if (r.Scope != scope || !Tokens.IsToken(r.HostNodeId) || r.Epoch == 0
            || (r.SchedulerRole.Length > 0 && !Tokens.IsToken(r.SchedulerRole)))
        {
            return VerifyResult.No("scope, host node id, scheduler role or epoch is not valid");
        }

        if (v.SignerRefusal(s, state, nodeKey: false) is { } refusal)
        {
            return VerifyResult.No(refusal);
        }

        // claim.<host>.<hash over type, record bytes and signer> (3.3).
        return VerifyResult.Yes($"claim.{r.HostNodeId}.{Convert.ToHexStringLower(SignedEnvelope.Digest(s).AsSpan(0, 16))}");
    }
}
