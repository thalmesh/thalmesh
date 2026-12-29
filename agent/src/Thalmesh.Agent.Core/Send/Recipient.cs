using Thalmesh.Agent.Identity;
using Thalmesh.Messaging;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Send;

/// <summary>Where a Body goes: its mailbox subject, who may ack it, and the node whose epoch key it is sealed to.</summary>
public sealed record Recipient(string Subject, string AddressedTo, RosterNode Node)
{
    /// <summary>
    /// The reject reason for a well-formed mailbox that is not in the scope's verified roster: never enrolled, revoked,
    /// or a node of another scope. The send fails at once; nothing is filed to be dropped later (contracts 2.2).
    /// </summary>
    public const string NotInRoster = "destination not in the verified roster";

    /// <summary>Resolves a Body's destination in a scope's roster; returns a reject reason instead when it cannot.</summary>
    public static (Recipient? Recipient, string Reject) Resolve(IScopeRoster roster, Destination? destination)
    {
        switch (destination?.TargetCase)
        {
            case Destination.TargetOneofCase.Mailbox when Subjects.IsValidMailbox(destination.Mailbox):
                var node = roster.ByMailbox(destination.Mailbox);
                return node is null
                    ? (null, NotInRoster)
                    : (new Recipient(Subjects.NodeMailbox(roster.Scope, node.Mailbox), node.Id, node), string.Empty);
            case Destination.TargetOneofCase.Role when Subjects.IsValidRole(destination.Role):
                var holder = roster.RoleHolder(destination.Role);
                return holder is null
                    ? (null, "no holder for role")
                    : (new Recipient(Subjects.RoleMailbox(roster.Scope, destination.Role), "role:" + destination.Role, holder), string.Empty);
            default:
                return (null, "bad destination");
        }
    }
}
