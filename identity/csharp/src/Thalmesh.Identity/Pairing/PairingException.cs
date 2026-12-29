namespace Thalmesh.Identity.Pairing;

/// <summary>
/// A pairing step was refused: a bad request or challenge, a request that does not open the commitment, or a
/// bundle that does not enrol this device. <see cref="Refusal"/> is set when the approver's request check
/// (<see cref="ApproverRecords.CheckRequest"/>) refused the request.
/// </summary>
public sealed class PairingException(string message, RequestRefusal? refusal = null) : Exception(message)
{
    /// <summary>Why the approver refused the request, or null for any other pairing failure.</summary>
    public RequestRefusal? Refusal { get; } = refusal;
}
