using Thalmesh.Hub.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The put checks of a SchedulerClaim, on the record alone (contract 3.3): scope, the C2 fields and a signature by a
/// stored admin key. Whether the host is a valid node and which claim counts is decided at evaluation. The store
/// keeps one claim per host, signer and role, the one with the highest epoch: a lower one of the same signer can never
/// count beside it, and claims that conflict name different roles, so both stay.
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

        // claim.<host>.<signer>.<role> (3.3); "-" is no role token, so it can stand for "no scheduler".
        return VerifyResult.Yes($"claim.{r.HostNodeId}.{RosterState.Hex(s.Signature.KeyId)}.{(r.SchedulerRole.Length > 0 ? r.SchedulerRole : "-")}");
    }

    /// <summary>True when a claim replaces the stored one under the same key: a higher epoch.</summary>
    public static bool Replaces(SignedRecord s, SignedRecord stored) =>
        SchedulerClaim.Parser.ParseFrom(s.Record).Epoch > SchedulerClaim.Parser.ParseFrom(stored.Record).Epoch;
}
