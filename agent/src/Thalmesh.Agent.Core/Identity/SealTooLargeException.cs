namespace Thalmesh.Agent.Identity;

/// <summary>Thrown by <see cref="IEnvelopeCrypto.Seal"/> when no size bucket fits the Body.</summary>
public sealed class SealTooLargeException(string message, Exception? inner = null) : ArgumentException(message, inner);
