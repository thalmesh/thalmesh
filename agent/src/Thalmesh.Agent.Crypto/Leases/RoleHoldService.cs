using Google.Protobuf;
using Thalmesh.Agent.Nats;
using Thalmesh.Messaging;
using Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// Answers local.v1.ctl.role.hold.{scope}.{role} for one role that some local client was given. Which client may ask is
/// decided by the node server's permissions alone, so the subject is served only once ready says that they are in
/// force. Each role has a subscription of its own, so a slow request holds up no other role.
/// </summary>
public sealed class RoleHoldService(string scope, string role, RoleHolder holder, Func<CancellationToken, Task> ready)
{
    /// <summary>The bridge handler.</summary>
    public LocalHandler Handler => new(Subjects.LocalCtlRoleHold(scope, role), "_INBOX_", async (request, ct) => (await HoldAsync(request, ct)).ToByteArray(), ready);

    /// <summary>Handles one serialized RoleHold.</summary>
    public async Task<RoleHoldResult> HoldAsync(byte[] request, CancellationToken ct)
    {
        RoleHold hold;
        try
        {
            hold = RoleHold.Parser.ParseFrom(request);
        }
        catch (InvalidProtocolBufferException)
        {
            return new RoleHoldResult { Outcome = RoleHoldOutcome.NoAnswer, Reason = "malformed request" };
        }

        return await holder.HoldAsync(hold.Epoch, ct);
    }
}
