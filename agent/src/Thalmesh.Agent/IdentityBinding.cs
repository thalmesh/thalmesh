using Thalmesh.Agent.Crypto;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;

namespace Thalmesh.Agent.Host;

/// <summary>
/// Binds step 3's identity library: per scope the pinned root key from the config, this node's identity key and
/// epoch key store from keys/&lt;scope&gt;/ (contracts 1.2), and the verified roster, loaded from the records the
/// agent holds for the scope. Without a root key or an identity key for every scope there is no binding, and the
/// agent does not start.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public static class IdentityBinding
{
    /// <summary>The pinned root key of every configured scope, or null with the reason when one is missing.</summary>
    public static IReadOnlyDictionary<string, RootKey>? Roots(AgentConfig config, out string reason)
    {
        var roots = new Dictionary<string, RootKey>(StringComparer.Ordinal);
        foreach (var scope in config.Scopes)
        {
            if (scope.RootPublicKey is null)
            {
                reason = "scope " + scope.Scope + " has no root_public_key in the config";
                return null;
            }

            roots[scope.Scope] = new RootKey(scope.Scope, IdentityPublicKey.Parse(ConfigLoader.RootKeyBytes(scope.RootPublicKey)));
        }

        reason = string.Empty;
        return roots;
    }

    /// <summary>
    /// The rosters, crypto and keys for this node, or null with the reason when something is missing. roleHolder names
    /// the node that holds a role.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public static IdentityParts? TryCreate(AgentConfig config, IRosterSource source, TimeProvider clock, out string reason, Func<ScopeRoster, string, string?>? roleHolder = null)
    {
        var scopes = new List<RosterScope>();
        var keys = new Dictionary<string, ScopeKeys>(StringComparer.Ordinal);
        foreach (var scope in config.Scopes)
        {
            var identityFile = config.Under("keys", scope.Scope, "identity.key");
            if (scope.RootPublicKey is null || !File.Exists(identityFile))
            {
                reason = "scope " + scope.Scope + " has no root_public_key in the config or no " + identityFile;
                return null;
            }

            scopes.Add(new RosterScope(new RootKey(scope.Scope, IdentityPublicKey.Parse(ConfigLoader.RootKeyBytes(scope.RootPublicKey))), config.Node));
            keys[scope.Scope] = ScopeKeys.Load(config.StateDir, scope.Scope);
        }

        var rosters = new IdentityRosters(scopes, source, clock, roleHolder);
        rosters.ReloadAll();
        reason = string.Empty;
        return new IdentityParts(rosters, new IdentityEnvelopeCrypto(rosters, keys), keys);
    }
}
