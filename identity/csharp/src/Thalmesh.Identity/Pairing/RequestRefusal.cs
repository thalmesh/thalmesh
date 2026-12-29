namespace Thalmesh.Identity.Pairing;

/// <summary>Why the approver's request check refused a join request; one value per refusing verdict of the shared vectors.</summary>
public enum RequestRefusal
{
    /// <summary>The request is for another scope.</summary>
    OtherScope,

    /// <summary>The node id is already enrolled and re-enrolment was not asked for.</summary>
    NodeExists,

    /// <summary>The identity key, mailbox or NATS user is held by another node or named by a revocation.</summary>
    ClaimTaken,

    /// <summary>A re-enrolment with the identity key already enrolled.</summary>
    SameKey,
}
