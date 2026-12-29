namespace Thalmesh.Hub.Records;

/// <summary>
/// The host's users: the hub service keys and, per scope, every nkey its stored roster names. Records that do not count
/// are included, a reissued admin's older and newer ones too: which of them counts can change with the next record.
/// </summary>
public sealed class HostUsers : IHostUsers
{
    private readonly HashSet<string> serviceKeys;
    private readonly Dictionary<string, Func<RosterState>> scopes = new(StringComparer.Ordinal);

    /// <summary>Creates the registry with the hub service's own keys (service, state and system users).</summary>
    public HostUsers(IEnumerable<string> serviceKeys)
    {
        this.serviceKeys = serviceKeys.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>A registry that knows no users: for a single scope in tests.</summary>
    public static IHostUsers None { get; } = new HostUsers([]);

    /// <summary>Adds a scope whose current roster state the function returns.</summary>
    public void Add(string scope, Func<RosterState> state) => scopes[scope] = state;

    /// <inheritdoc />
    public bool UsedElsewhere(string scope, string nkey) =>
        serviceKeys.Contains(nkey)
        || scopes.Where(s => s.Key != scope).Any(s => Uses(s.Value(), nkey));

    private static bool Uses(RosterState s, string nkey) =>
        s.AllNodeRecords.Any(n => n.Record.NatsUser == nkey || n.Record.PeerNatsUser == nkey) || s.IsAdminUser(nkey);
}
