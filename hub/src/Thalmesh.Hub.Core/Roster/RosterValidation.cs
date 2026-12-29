namespace Thalmesh.Hub.Roster;

/// <summary>Shape checks on a snapshot before it becomes server config.</summary>
public static class RosterValidation
{
    /// <summary>Throws <see cref="InvalidDataException"/> when the snapshot is malformed.</summary>
    public static void Validate(RosterSnapshot s)
    {
        if (!Tokens.IsScope(s.Scope))
        {
            throw new InvalidDataException($"scope id \"{s.Scope}\" is not valid");
        }

        var ids = new HashSet<string>();
        var mailboxes = new HashSet<string>();
        var keys = new HashSet<string>();
        foreach (var n in s.Nodes)
        {
            ValidateNode(s.Scope, n);
            if (!ids.Add(n.Id) || !mailboxes.Add(n.Mailbox) || !keys.Add(n.NKey)
                || (n.PeerNatsUser is not null && (!NKeys.IsUserPublicKey(n.PeerNatsUser) || !keys.Add(n.PeerNatsUser))))
            {
                throw new InvalidDataException(
                    $"scope {s.Scope}: node \"{n.Id}\" repeats an id, mailbox or nkey of another node");
            }
        }

        foreach (var a in s.Admins)
        {
            if (!Tokens.IsKeyId(a.KeyId) || !NKeys.IsUserPublicKey(a.NatsUser) || !keys.Add(a.NatsUser))
            {
                throw new InvalidDataException(
                    $"scope {s.Scope}: admin \"{a.KeyId}\" has a malformed key id or a missing or repeated NATS user");
            }
        }

        var hubs = new HashSet<string>();
        foreach (var h in s.Hubs)
        {
            if (!Tokens.IsToken(h) || !hubs.Add(h))
            {
                throw new InvalidDataException($"scope {s.Scope}: hub list has an invalid or repeated id \"{h}\"");
            }
        }
    }

    private static void ValidateNode(string scope, NodeView n)
    {
        if (!Tokens.IsToken(n.Id))
        {
            throw new InvalidDataException($"scope {scope}: node id \"{n.Id}\" is not valid");
        }

        if (n.Kind is not (DeviceKind.Node or DeviceKind.App))
        {
            throw new InvalidDataException($"scope {scope}: node \"{n.Id}\" has unknown kind \"{n.Kind}\"");
        }

        if (!Tokens.IsMailbox(n.Mailbox))
        {
            throw new InvalidDataException($"scope {scope}: node \"{n.Id}\" has an invalid mailbox id");
        }

        if (!NKeys.IsUserPublicKey(n.NKey))
        {
            throw new InvalidDataException($"scope {scope}: node \"{n.Id}\" has no valid user NKEY");
        }

        foreach (var r in n.Roles)
        {
            if (!Tokens.IsToken(r))
            {
                throw new InvalidDataException($"scope {scope}: node \"{n.Id}\" has an invalid role \"{r}\"");
            }
        }
    }
}
