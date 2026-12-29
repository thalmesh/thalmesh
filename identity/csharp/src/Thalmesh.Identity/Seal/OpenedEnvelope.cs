using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Seal;

/// <summary>A verified envelope.</summary>
public sealed record OpenedEnvelope(Body Body, byte[] BodyBytes, string SignerNode);
