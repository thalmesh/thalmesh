using System.Globalization;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.Local.V1;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// Takes and renews the roles of this node in one scope, only when asked (contracts 2.4). Epoch 0 takes a role with a
/// new epoch, also when this node holds it already; any other epoch renews exactly that lease while it is younger than
/// 10 minutes. HELD is said only after a hub gave the signed lease back. Not for concurrent calls: the bridge handles
/// one request after the other.
/// </summary>
public sealed class RoleHolder(ScopeLeases leases, LeaseSigner signer, ScopeKeys keys, string scope, string node)
{
    /// <summary>The hubs' own role; the hub service holds it through lease.sign, no local client does.</summary>
    public const string HubRole = "hub";

    /// <summary>Handles one request for role.</summary>
    public async Task<RoleHoldResult> HoldAsync(string role, ulong epoch, CancellationToken ct)
    {
        if (leases.Roster is not { } roster)
        {
            return Answer(RoleHoldOutcome.NoAnswer, "no roster yet");
        }

        if (!MayHold(roster, role))
        {
            return Answer(RoleHoldOutcome.NotAllowed, "this node's record does not allow the role");
        }

        if (await leases.LookAsync(role, ct) is not { } look)
        {
            return Answer(RoleHoldOutcome.NoAnswer, "no hub answered");
        }

        return Refusal(look.Verdict, epoch) ?? await PutAsync(role, epoch == 0 ? look.NextEpoch : epoch, roster, ct);
    }

    private static RoleHoldResult Answer(RoleHoldOutcome outcome, string reason) => new() { Outcome = outcome, Reason = reason };

    private static string Text(ulong epoch) => epoch.ToString(CultureInfo.InvariantCulture);

    private bool MayHold(ScopeRoster roster, string role) =>
        role != HubRole
        && roster.TryGetNode(node, out var self)
        && self.KeyId == keys.Signer.PublicKey.KeyId
        && self.Record.RolesAllowed.Contains(role);

    // Why the request cannot go on, or null.
    private RoleHoldResult? Refusal(LeaseVerdict verdict, ulong epoch)
    {
        switch (verdict.State)
        {
            case RoleLeaseState.Unknown:
                return Answer(RoleHoldOutcome.NoAnswer, "the lease is from the future: a clock is wrong");
            case RoleLeaseState.Contested:
                return Answer(RoleHoldOutcome.NotHeld, "two nodes hold epoch " + Text(verdict.Epoch));
            case RoleLeaseState.Held when verdict.Holder != node:
                return Answer(RoleHoldOutcome.NotHeld, verdict.Holder + " holds the role at epoch " + Text(verdict.Epoch));
        }

        var renewable = verdict.State == RoleLeaseState.Held && verdict.Epoch == epoch;
        return epoch == 0 || renewable ? null : Answer(RoleHoldOutcome.NotHeld, "epoch " + Text(epoch) + " is over");
    }

    // Signs, stores and reads back. Only the lease read back decides: a lost reply to the put may hide a stored lease,
    // and the hub that took it may not be the one that answers next.
    private async Task<RoleHoldResult> PutAsync(string role, ulong epoch, ScopeRoster roster, CancellationToken ct)
    {
        SignedRecord signed;
        try
        {
            signed = signer.Sign(new LeaseRecord { Scope = scope, Role = role, HolderNode = node, Epoch = epoch }, roster);
        }
        catch (LeaseRefusedException e)
        {
            return Answer(RoleHoldOutcome.NoAnswer, "not signed: " + e.Reason);
        }

        var renewedAt = LeaseRecord.Parser.ParseFrom(signed.Record).RenewedAtUnixMs;
        var put = await leases.Hub.PutAsync(signed, ct);
        if (await leases.LookAsync(role, ct) is not { } look)
        {
            return Answer(RoleHoldOutcome.NoAnswer, "the store was not confirmed");
        }

        var now = look.Verdict;
        if (now.Holder == node && now.Epoch == epoch && now.Lease!.RenewedAtMs == renewedAt)
        {
            return new RoleHoldResult { Outcome = RoleHoldOutcome.Held, Epoch = epoch, RenewedAtUnixMs = renewedAt };
        }

        var lost = now.State == RoleLeaseState.Contested || (now.Holder is not null && (now.Holder != node || now.Epoch > epoch));
        return Answer(lost ? RoleHoldOutcome.NotHeld : RoleHoldOutcome.NoAnswer, put is { Ok: false } ? "refused by the hub: " + put.Reason : "the store was not confirmed");
    }
}
