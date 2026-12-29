using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Seal;

namespace Thalmesh.Identity.AotSmoke;

/// <summary>An <see cref="IEpochKeys"/> holding exactly one key.</summary>
internal sealed class OneKey(EpochKeyPair key) : IEpochKeys
{
    public bool TryGet(KeyId id, out EpochKeyPair found)
    {
        found = key;
        return id == key.Id;
    }
}
