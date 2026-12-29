using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Pairing;

/// <summary>The token rules a join request has to meet.</summary>
internal static class JoinRequestRules
{
    /// <summary>Throws <see cref="PairingException"/> unless the request's fields are well formed.</summary>
    internal static void Check(JoinRequest request)
    {
        var ok = TokenRules.IsValidScope(request.Scope)
            && TokenRules.IsValidNodeId(request.NodeId)
            && request.DeviceNonce.Length == PairingCode.NonceLength
            && IdentityPublicKey.TryParse(request.IdentityPublicKey.Span, out _);
        ok = ok && request.Kind is DeviceKind.Node or DeviceKind.App
            && TokenRules.IsValidMailbox(request.Mailbox)
            && TokenRules.IsValidNatsUser(request.NatsUser);
        if (!ok)
        {
            throw new PairingException("bad join request");
        }
    }
}
