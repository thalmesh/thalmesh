namespace Thalmesh.Identity.Seal;

/// <summary>Why a seal was refused.</summary>
public enum SealRefusal
{
    /// <summary>The Body breaks a sender rule, so no receiver would accept the envelope.</summary>
    Sender,

    /// <summary>No size bucket fits the body exactly (above 64 KiB, or in a gap no padding reaches).</summary>
    TooLarge,
}
