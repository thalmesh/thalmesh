namespace Thalmesh.Identity.Seal;

/// <summary>
/// A Body that must not be sealed: it breaks a sender rule, or fits no size bucket. It is an
/// <see cref="ArgumentException"/> because the Body is the caller's input; <see cref="Reason"/> says which.
/// </summary>
public sealed class SealRefusedException(SealRefusal reason, string message) : ArgumentException(message)
{
    /// <summary>The reason.</summary>
    public SealRefusal Reason { get; } = reason;
}
