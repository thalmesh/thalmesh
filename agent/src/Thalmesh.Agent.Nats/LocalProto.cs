using Google.Protobuf;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Send;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Nats;

/// <summary>Maps the agent's own records to the thalmesh.local.v1 wire messages (same values, same meaning).</summary>
public static class LocalProto
{
    /// <summary>A send reply as SendResult.</summary>
    public static Proto.SendResult ToProto(SendReply reply) => new()
    {
        EnvelopeId = ByteString.CopyFrom(reply.EnvelopeId),
        Seq = reply.Seq,
        State = (Proto.SendState)(int)reply.State,
        Reason = reply.Reason,
    };

    /// <summary>A delivery event as EnvelopeState.</summary>
    public static Proto.EnvelopeState ToProto(DeliveryEvent change) => new()
    {
        EnvelopeId = ByteString.CopyFrom(Convert.FromHexString(change.Id)),
        Scope = change.Scope,
        Phase = (Proto.EnvelopePhase)(int)change.Phase,
        AtUnixMs = change.AtMs,
        Attempts = change.Attempts,
        Reason = change.Reason,
    };

    /// <summary>A scope's roster as RosterView; claims_known is false while the roster cannot say whom a host follows.</summary>
    public static Proto.RosterView ToProto(IScopeRoster roster)
    {
        var view = new Proto.RosterView { Scope = roster.Scope };
        view.Hubs.AddRange(roster.Hubs);
        foreach (var node in roster.Nodes)
        {
            var item = new Proto.RosterNode
            {
                Node = node.Id,
                Mailbox = node.Mailbox,
                Kind = node.IsApp ? Proto.RosterNodeKind.App : Proto.RosterNodeKind.Node,
                HasEpochKey = roster.CurrentEpochKey(node.Id) is not null,
                IdentityKeyId = ByteString.CopyFrom(Convert.FromHexString(node.IdentityKeyId)),
            };
            item.Roles.AddRange(node.Roles);
            view.Nodes.Add(item);
        }

        if (roster.Claims is { } claims)
        {
            view.ClaimsKnown = true;
            view.Claims.AddRange(claims.Select(c => new Proto.HostClaim
            {
                HostNode = c.HostNode,
                SchedulerRole = c.SchedulerRole,
                Epoch = c.Epoch,
                Conflict = c.Conflict,
            }));
        }

        return view;
    }
}
