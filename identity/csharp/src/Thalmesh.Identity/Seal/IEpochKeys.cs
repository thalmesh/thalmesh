using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Seal;

/// <summary>
/// Finds the receiver's own epoch key by id (<see cref="EpochFileStore"/> implements it). Keys are found
/// by the id a wrap names, never by trying.
/// </summary>
public interface IEpochKeys
{
    /// <summary>Looks a key up by its epoch_key_id.</summary>
    bool TryGet(KeyId id, out EpochKeyPair key);
}
