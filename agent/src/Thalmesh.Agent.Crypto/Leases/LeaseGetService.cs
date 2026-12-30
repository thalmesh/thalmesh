using Google.Protobuf;
using Thalmesh.Agent.Nats;
using Thalmesh.Messaging;
using Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>Answers local.v1.ctl.lease.get: who holds a role now, by a fresh look at a hub for every request.</summary>
public sealed class LeaseGetService(IReadOnlyDictionary<string, ScopeLeases> scopes)
{
    /// <summary>The bridge handler.</summary>
    public LocalHandler Handler => new(Subjects.LocalCtlLeaseGet, "_INBOX_", async (_, request, ct) => (await GetAsync(request, ct)).ToByteArray());

    /// <summary>Handles one serialized RoleLeaseQuery.</summary>
    public async Task<RoleLease> GetAsync(byte[] request, CancellationToken ct)
    {
        RoleLeaseQuery query;
        try
        {
            query = RoleLeaseQuery.Parser.ParseFrom(request);
        }
        catch (InvalidProtocolBufferException)
        {
            return new RoleLease { State = RoleLeaseState.Unknown };
        }

        var known = scopes.TryGetValue(query.Scope, out var scope) && scope.Roles().Contains(query.Role);
        var verdict = known && await scope!.LookAsync(query.Role, ct) is { } look ? look.Verdict : LeaseVerdict.Unknown;
        return new RoleLease
        {
            Scope = query.Scope,
            Role = query.Role,
            State = verdict.State,
            Epoch = verdict.Epoch,
            HolderNode = verdict.Lease?.Holder ?? string.Empty,
            RenewedAtUnixMs = verdict.Lease?.RenewedAtMs ?? 0,
        };
    }
}
