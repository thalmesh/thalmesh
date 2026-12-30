using Google.Protobuf;
using Thalmesh.Agent.Nats;
using Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// Answers local.v1.ctl.role.hold.{scope}.{role}. Which client may ask for which role is decided by the node server's
/// permissions alone, so the subject is served only once ready says that they are in force.
/// </summary>
public sealed class RoleHoldService(IReadOnlyDictionary<string, RoleHolder> scopes, Func<CancellationToken, Task> ready)
{
    private const string Prefix = "local.v1.ctl.role.hold.";

    /// <summary>The bridge handler.</summary>
    public LocalHandler Handler => new(Prefix + "*.*", "_INBOX_", async (subject, request, ct) => (await HoldAsync(subject, request, ct)).ToByteArray(), ready);

    /// <summary>Handles one serialized RoleHold.</summary>
    public async Task<RoleHoldResult> HoldAsync(string subject, byte[] request, CancellationToken ct)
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

        var tokens = subject[Prefix.Length..].Split('.');
        return tokens.Length == 2 && scopes.TryGetValue(tokens[0], out var scope)
            ? await scope.HoldAsync(tokens[1], hold.Epoch, ct)
            : new RoleHoldResult { Outcome = RoleHoldOutcome.NotAllowed, Reason = "unknown scope" };
    }
}
