using Google.Protobuf;
using Thalmesh.Identity.Wire;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>
/// Verifies the signed records of a scope's roster (SPEC.md section 2) against the scope root pinned in
/// the reader's config.
/// </summary>
public static class RosterLoader
{
    /// <summary>The clock skew allowed on created_at: 2 minutes.</summary>
    public const long SkewMs = 2 * 60 * 1000;

    /// <summary>
    /// Verifies records against <paramref name="root"/> and builds the scope's roster at time
    /// <paramref name="nowUnixMs"/>. Records that fail a rule are left out and listed; the rest stand on
    /// their own, so one bad record never hides a good one. The passes run in the order of SPEC.md 2.1:
    /// scope, admins, revocations, nodes, epoch keys, scheduler claims.
    /// </summary>
    public static LoadResult Load(RootKey root, IReadOnlyList<SignedRecord> records, long nowUnixMs)
    {
        var state = new LoaderState(root, nowUnixMs);
        for (var i = 0; i < records.Count; i++)
        {
            state.Decode(i, records[i]);
        }

        return Run(state);
    }

    /// <summary>
    /// Like <see cref="Load(RootKey, IReadOnlyList{SignedRecord}, long)"/> over records this library has
    /// already verified (<see cref="VerifiedRecord.TryVerify"/>): a rule that expects the key a record was
    /// verified under skips the signature check, every other check runs as before, so the roster is the same.
    /// Rejected indexes count in the order of <paramref name="records"/>.
    /// </summary>
    public static LoadResult Load(RootKey root, IEnumerable<VerifiedRecord> records, long nowUnixMs)
    {
        ArgumentNullException.ThrowIfNull(records);
        var state = new LoaderState(root, nowUnixMs);
        var i = 0;
        foreach (var r in records)
        {
            ArgumentNullException.ThrowIfNull(r, nameof(records));
            state.Decode(i++, r.Inner, r.Signer);
        }

        return Run(state);
    }

    private static LoadResult Run(LoaderState state)
    {
        state.ScopePass();
        var candidates = state.AdminPass();
        state.Roster.KnownAdminKeys = candidates;
        state.RevocationPass(candidates);
        foreach (var (id, admin) in candidates)
        {
            if (!state.Roster.IsRevoked(id))
            {
                state.Roster.AdminKeys[id] = admin;
            }
        }

        state.NodePass();
        state.EpochPass();
        state.ClaimPass();
        return new LoadResult(state.Roster, state.Rejected);
    }

    internal static IMessage? NewRecord(RecordType type) => type switch
    {
        RecordType.Scope => new ScopeRecord(),
        RecordType.Admin => new AdminRecord(),
        RecordType.Node => new NodeRecord(),
        RecordType.EpochKey => new EpochKeyRecord(),
        RecordType.Revocation => new RevocationRecord(),
        RecordType.Lease => new LeaseRecord(),
        RecordType.SchedulerClaim => new SchedulerClaim(),
        _ => null,
    };

    /// <summary>The string fields of the message a record type holds; the caller has checked the type is known.</summary>
    internal static WireSchema SchemaOf(RecordType type) => type switch
    {
        RecordType.Scope => WireSchemas.Scope,
        RecordType.Admin => WireSchemas.Admin,
        RecordType.Node => WireSchemas.Node,
        RecordType.EpochKey => WireSchemas.EpochKey,
        RecordType.Revocation => WireSchemas.Revocation,
        RecordType.SchedulerClaim => WireSchemas.Claim,
        _ => WireSchemas.Lease,
    };

    internal static string RecordScope(IMessage message) => message switch
    {
        ScopeRecord m => m.Scope,
        AdminRecord m => m.Scope,
        NodeRecord m => m.Scope,
        EpochKeyRecord m => m.Scope,
        RevocationRecord m => m.Scope,
        LeaseRecord m => m.Scope,
        SchedulerClaim m => m.Scope,
        _ => string.Empty,
    };
}
