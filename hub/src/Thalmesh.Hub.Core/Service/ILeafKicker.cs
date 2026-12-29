namespace Thalmesh.Hub.Service;

/// <summary>
/// Closes leaf links. nats-server does not re-check leaf links on a config reload, so a revoked node's live link
/// would outlast its user; after a reload that removed users, the hub closes the scope's leaf links and only valid
/// nodes get back in.
/// </summary>
public interface ILeafKicker
{
    /// <summary>Closes every leaf link bound to the scope account; returns how many it closed.</summary>
    Task<int> KickScopeLeafsAsync(string scope, CancellationToken ct = default);
}
