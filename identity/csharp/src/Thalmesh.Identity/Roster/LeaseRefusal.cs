namespace Thalmesh.Identity.Roster;

/// <summary>Why a <see cref="LeaseSigner"/> refuses to sign.</summary>
public enum LeaseRefusal
{
    /// <summary>The lease or the roster is for another scope.</summary>
    OtherScope,

    /// <summary>The lease names another holder than this node.</summary>
    OtherHolder,

    /// <summary>The role is not one this node's record allows.</summary>
    RoleNotAllowed,

    /// <summary>This node is not valid in the roster with the signer's key (unenrolled or revoked).</summary>
    NotEnrolled,

    /// <summary>The lease epoch is 0 (the first epoch is 1).</summary>
    BadEpoch,

    /// <summary>The signer's clock gives no positive time.</summary>
    BadClock,

    /// <summary>renewed_at would run more than 2 minutes ahead of the clock (a burst of requests).</summary>
    TooFarAhead,
}
