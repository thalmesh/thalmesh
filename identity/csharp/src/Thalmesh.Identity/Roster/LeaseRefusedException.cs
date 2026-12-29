namespace Thalmesh.Identity.Roster;

/// <summary>A <see cref="LeaseSigner"/> refused a lease request.</summary>
public sealed class LeaseRefusedException(LeaseRefusal reason)
    : Exception($"lease refused: {reason}")
{
    /// <summary>Why the request was refused.</summary>
    public LeaseRefusal Reason { get; } = reason;
}
