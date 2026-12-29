namespace Thalmesh.Hub.Records;

/// <summary>
/// The NATS users of the whole hub host. nats-server refuses a config with one nkey in two accounts, and a refused
/// reload leaves the old config running, so an nkey that is a user in another scope (or a hub service key) is refused.
/// </summary>
public interface IHostUsers
{
    /// <summary>True when nkey is a user of a scope other than scope, or one of the hub service's own keys.</summary>
    bool UsedElsewhere(string scope, string nkey);
}
