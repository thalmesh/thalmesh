using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Epoch;

/// <summary>What one rotation call did.</summary>
/// <param name="Current">The newest key, published.</param>
/// <param name="Deleted">The ids of keys removed by the retention rule.</param>
/// <param name="Unreadable">Key files that could not be loaded; they are left alone and the rest of the rotation went on.</param>
public sealed record RotationResult(EpochKeyPair Current, IReadOnlyList<KeyId> Deleted, IReadOnlyList<string> Unreadable);
