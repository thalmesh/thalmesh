using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Identity;

/// <summary>
/// Seal and open of step 3's identity library (contracts 1.6), behind an interface until it lands.
/// Open runs receiver rules 1 and 3-6 of envelope.proto with the own epoch keys and the scope's roster.
/// </summary>
public interface IEnvelopeCrypto
{
    /// <summary>
    /// Signs, pads and seals a Body. Throws <see cref="SealTooLargeException"/> when no size bucket fits, and an
    /// <see cref="ArgumentException"/> for any other input the seal refuses.
    /// </summary>
    Envelope Seal(SealInput input);

    /// <summary>Opens an envelope that arrived in scope.</summary>
    OpenResult Open(Envelope envelope, string scope);
}
