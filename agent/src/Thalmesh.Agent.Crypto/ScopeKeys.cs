using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// This node's keys of one scope, from the files of contracts 1.2: the identity key (keys/&lt;scope&gt;/identity.key)
/// and the epoch key store (keys/&lt;scope&gt;/epoch/).
/// </summary>
public sealed record ScopeKeys(IIdentitySigner Signer, EpochFileStore EpochKeys)
{
    /// <summary>Loads a scope's keys from the agent's state folder.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public static ScopeKeys Load(string stateDir, string scope) => new(
        IdentityPrivateKey.Load(Path.Combine(stateDir, "keys", scope, "identity.key")),
        new EpochFileStore(Path.Combine(stateDir, "keys", scope, "epoch")));
}
