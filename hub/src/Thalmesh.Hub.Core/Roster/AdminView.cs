namespace Thalmesh.Hub.Roster;

/// <summary>The part of a valid AdminRecord the hub uses.</summary>
public sealed record AdminView
{
    /// <summary>The admin key's id, 16 bytes as lowercase hex; it names the admin's reply prefix.</summary>
    public required string KeyId { get; init; }

    /// <summary>The admin's NATS user public NKEY in this scope ("U...").</summary>
    public required string NatsUser { get; init; }
}
